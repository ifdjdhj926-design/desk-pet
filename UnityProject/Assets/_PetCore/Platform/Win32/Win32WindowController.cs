using System;
using System.Runtime.InteropServices;
using AOT;
using DeskPet.Bootstrap;
using UnityEngine;

namespace DeskPet.Platform.Win32
{
    /// <summary>
    /// T0.2：透明无边框置顶窗口 + 左键拖拽 + 滚轮缩放（含未聚焦悬停 WM_MOUSEWHEEL 子类化）+ 托盘缩放。
    /// 所有尺寸/坐标为 Win32 物理像素，因此天然兼容 Windows DPI 缩放（不做任何逻辑像素换算）。
    /// </summary>
    public sealed class Win32WindowController : MonoBehaviour
    {
        public const int BaseWindowWidth = 520;
        public const int BaseWindowHeight = 746;
        public const int MinWindowWidth = 240;
        public const int MaxWindowWidth = 1200;
        public const int MinWindowHeight = 344;
        public const int MaxWindowHeight = 1600;
        public const float ZoomStep = 1.10f;
        public const float DragThresholdPx = 6f;
        public const float MaxClickDurationSec = 0.26f;

        private const int MaxResolveAttempts = 300;
        private const float SaveDelaySeconds = 0.35f;

        /// <summary>左键在 6px 物理屏幕死区与 0.26s 内松手时触发短点事件（参数为 Unity 客户区鼠标位置）。</summary>
        public event Action<Vector2> OnShortClick;

        public IntPtr Hwnd { get; private set; }
        public bool IsDragging { get; private set; }
        public bool IsClickThrough { get; private set; }
        public bool IsInitialized { get; private set; }
        public int WindowWidth { get; private set; }
        public int WindowHeight { get; private set; }
        public int CurrentScalePercent => Mathf.RoundToInt(Mathf.Max(MinWindowHeight, WindowHeight) * 100f / BaseWindowHeight);

        private static readonly Win32Native.WndProcDelegate s_wndProcDelegate = StaticSubclassWndProc;
        private static volatile Win32WindowController s_activeInstance;

        private AppConfig _config;
        private Win32Native.POINT _dragStartCursor;
        private Win32Native.RECT _dragStartRect;
        private bool _pointerDownPending;
        private float _pointerDownTime;
        private int _resolveAttempts;
        private int _rectCheckFrames = 90;
        private float _pendingSaveAt = -1f;
        private IntPtr _origWndProc = IntPtr.Zero;
        private float _pendingWheelSteps;

        public void Initialize(AppConfig config)
        {
            _config = config;
            TryInitialize();
        }

        private void TryInitialize()
        {
            if (IsInitialized || _config == null) return;

            Hwnd = Win32Native.FindUnityWindowHandle();
            if (Hwnd == IntPtr.Zero) return;

            ApplyStyles();

            Vector2Int size = Win32Native.SanitizeSize(_config.windowWidth, _config.windowHeight);
            Vector2Int position = ClampPositionToWorkArea(
                new Vector2Int(_config.windowX, _config.windowY), size.x, size.y, Win32Native.GetWorkArea(Hwnd));

            ApplyWindowRect(position, size);
            InstallWheelHook();
            IsInitialized = true;

            Debug.Log($"[Win32WindowController] HWND=0x{Hwnd.ToInt64():X} applied: popup+layered+toolwindow" +
                      (_config.alwaysOnTop ? "+topmost" : string.Empty) +
                      $", rect=({position.x},{position.y}) {size.x}x{size.y}");
        }

        private void OnDestroy()
        {
            UninstallWheelHook();
        }

        private void InstallWheelHook()
        {
            if (_origWndProc != IntPtr.Zero || Hwnd == IntPtr.Zero) return;
            s_activeInstance = this;
            IntPtr fnPtr = Marshal.GetFunctionPointerForDelegate(s_wndProcDelegate);
            _origWndProc = Win32Native.SetWindowLongPtr(Hwnd, Win32Native.GWLP_WNDPROC, fnPtr);
        }

        private void UninstallWheelHook()
        {
            if (_origWndProc == IntPtr.Zero || Hwnd == IntPtr.Zero) return;
            if (Win32Native.IsWindow(Hwnd))
            {
                Win32Native.SetWindowLongPtr(Hwnd, Win32Native.GWLP_WNDPROC, _origWndProc);
            }
            _origWndProc = IntPtr.Zero;
            if (s_activeInstance == this) s_activeInstance = null;
        }

        [MonoPInvokeCallback(typeof(Win32Native.WndProcDelegate))]
        private static IntPtr StaticSubclassWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            Win32WindowController inst = s_activeInstance;
            return inst != null ? inst.SubclassWndProc(hWnd, msg, wParam, lParam) : IntPtr.Zero;
        }

        private IntPtr SubclassWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == Win32Native.WM_MOUSEWHEEL)
            {
                short wheelDelta = unchecked((short)((wParam.ToInt64() >> 16) & 0xFFFF));
                if (wheelDelta != 0)
                {
                    _pendingWheelSteps += wheelDelta / 120f;
                    return IntPtr.Zero;
                }
            }
            return _origWndProc != IntPtr.Zero
                ? Win32Native.CallWindowProc(_origWndProc, hWnd, msg, wParam, lParam)
                : IntPtr.Zero;
        }

        // ------------------------------------------------------------ 样式

        private void ApplyStyles()
        {
            // 无边框弹窗：去掉标题栏/边框
            long style = (long)(Win32Native.WS_POPUP | Win32Native.WS_VISIBLE);
            Win32Native.SetWindowLongPtr(Hwnd, Win32Native.GWL_STYLE, new IntPtr(style));

            // 分层 + 工具窗口（任务栏与 Alt+Tab 不可见）+ 置顶
            long exStyle = (long)(Win32Native.WS_EX_LAYERED | Win32Native.WS_EX_TOOLWINDOW);
            if (_config.alwaysOnTop) exStyle |= (long)Win32Native.WS_EX_TOPMOST;
            Win32Native.SetWindowLongPtr(Hwnd, Win32Native.GWL_EXSTYLE, new IntPtr(exStyle));

            // 整窗玻璃化：四个边都要 -1，只写一个边只会扩展那一条边
            var margins = new Win32Native.MARGINS
            {
                cxLeftWidth = -1,
                cxRightWidth = -1,
                cyTopHeight = -1,
                cyBottomHeight = -1,
            };
            Win32Native.DwmExtendFrameIntoClientArea(Hwnd, ref margins);

            Win32Native.SetWindowPos(Hwnd, IntPtr.Zero, 0, 0, 0, 0,
                Win32Native.SWP_NOMOVE | Win32Native.SWP_NOSIZE | Win32Native.SWP_NOZORDER |
                Win32Native.SWP_NOACTIVATE | Win32Native.SWP_FRAMECHANGED);

            IsClickThrough = false;
        }

        private void ApplyWindowRect(Vector2Int topLeft, Vector2Int size)
        {
            IntPtr insertAfter = _config.alwaysOnTop ? Win32Native.HWND_TOPMOST : Win32Native.HWND_NOTOPMOST;
            Win32Native.SetWindowPos(Hwnd, insertAfter, topLeft.x, topLeft.y, size.x, size.y,
                Win32Native.SWP_NOACTIVATE | Win32Native.SWP_SHOWWINDOW);

            WindowWidth = size.x;
            WindowHeight = size.y;
        }

        // ------------------------------------------------------------ 每帧

        private void Update()
        {
            if (!IsInitialized)
            {
                if (_resolveAttempts++ < MaxResolveAttempts) TryInitialize();
                return;
            }

            EnforceWindowRect();
            UpdateDrag();
            UpdateZoom();
            FlushPendingSave();
        }

        /// <summary>
        /// 启动后的前 ~1.5 秒持续校验窗口尺寸：Unity 可能在样式切换后按旧框体再算一次窗口矩形，
        /// 导致 GetWindowRect 与期望尺寸不符（实测差 16x39）。此处只纠正尺寸，不动位置与 Z 序。
        /// </summary>
        private void EnforceWindowRect()
        {
            if (_rectCheckFrames <= 0 || IsDragging) return;
            _rectCheckFrames--;

            if (!Win32Native.GetWindowRect(Hwnd, out Win32Native.RECT rect)) return;
            if (rect.Width == WindowWidth && rect.Height == WindowHeight) return;

            Win32Native.SetWindowPos(Hwnd, IntPtr.Zero, rect.Left, rect.Top, WindowWidth, WindowHeight,
                Win32Native.SWP_NOACTIVATE | Win32Native.SWP_NOZORDER | Win32Native.SWP_SHOWWINDOW);
            Debug.Log($"[Win32WindowController] 纠正窗口尺寸 {rect.Width}x{rect.Height} -> {WindowWidth}x{WindowHeight}");
        }

        private void UpdateDrag()
        {
            if (!IsDragging)
            {
                if (!_pointerDownPending)
                {
                    if (Input.GetMouseButtonDown(0) && !IsClickThrough) BeginPointerDown();
                    return;
                }

                if (!Win32Native.GetCursorPos(out Win32Native.POINT pendingCursor))
                {
                    if (!Input.GetMouseButton(0)) _pointerDownPending = false;
                    return;
                }

                float dx = pendingCursor.X - _dragStartCursor.X;
                float dy = pendingCursor.Y - _dragStartCursor.Y;
                float distSq = dx * dx + dy * dy;

                if (!Input.GetMouseButton(0))
                {
                    _pointerDownPending = false;
                    float held = Time.unscaledTime - _pointerDownTime;
                    if (held <= MaxClickDurationSec && distSq <= DragThresholdPx * DragThresholdPx)
                    {
                        OnShortClick?.Invoke(Input.mousePosition);
                    }
                    return;
                }

                if (distSq <= DragThresholdPx * DragThresholdPx) return;

                // 物理屏幕光标移动超过 6px 死区后正式进入窗口拖拽
                _pointerDownPending = false;
                IsDragging = true;
            }

            if (!Input.GetMouseButton(0))
            {
                EndDrag();
                return;
            }

            if (!Win32Native.GetCursorPos(out Win32Native.POINT cursor)) return;

            Vector2Int target = ComputeDragPosition(_dragStartRect, _dragStartCursor, cursor);
            Vector2Int clamped = ClampPositionToWorkArea(target, WindowWidth, WindowHeight, Win32Native.GetWorkArea(Hwnd));

            // 关键：带 SWP_NOZORDER，否则 insertAfter = IntPtr.Zero 会把窗口顶到最前并抖 Z 序
            Win32Native.SetWindowPos(Hwnd, IntPtr.Zero, clamped.x, clamped.y, 0, 0,
                Win32Native.SWP_NOSIZE | Win32Native.SWP_NOACTIVATE | Win32Native.SWP_NOZORDER);
        }

        private void BeginPointerDown()
        {
            if (!Win32Native.GetCursorPos(out _dragStartCursor)) return;
            if (!Win32Native.GetWindowRect(Hwnd, out _dragStartRect)) return;
            _pointerDownTime = Time.unscaledTime;
            _pointerDownPending = true;
        }

        private void EndDrag()
        {
            IsDragging = false;
            if (!Win32Native.GetWindowRect(Hwnd, out Win32Native.RECT rect)) return;

            _config.windowX = rect.Left;
            _config.windowY = rect.Top;
            ScheduleSave();
        }

        private void UpdateZoom()
        {
            float scroll = _pendingWheelSteps;
            _pendingWheelSteps = 0f;
            if (Mathf.Abs(scroll) < 0.01f && _origWndProc == IntPtr.Zero)
            {
                scroll = Input.mouseScrollDelta.y;
            }
            if (Mathf.Abs(scroll) < 0.01f) return;
            if (IsDragging) return;

            float factor = Mathf.Pow(ZoomStep, scroll);
            ApplyZoomToSize(ComputeZoomedSize(WindowWidth, WindowHeight, factor));
        }

        private void ApplyZoomToSize(Vector2Int size, bool persist = true)
        {
            if (!IsInitialized || Hwnd == IntPtr.Zero) return;
            Win32Native.RECT workArea = Win32Native.GetWorkArea(Hwnd);
            // 不超过当前显示器工作区高度/宽度，同时保持人物纵横比
            int maxW = Mathf.Min(MaxWindowWidth, Mathf.Max(MinWindowWidth, workArea.Width - 16));
            int maxH = Mathf.Min(MaxWindowHeight, Mathf.Max(MinWindowHeight, workArea.Height - 16));
            float aspect = BaseWindowWidth / (float)BaseWindowHeight;
            int clampedH = Mathf.Clamp(size.y, MinWindowHeight, maxH);
            int clampedW = Mathf.RoundToInt(clampedH * aspect);
            if (clampedW > maxW)
            {
                clampedW = maxW;
                clampedH = Mathf.RoundToInt(clampedW / aspect);
            }
            size = new Vector2Int(clampedW, clampedH);
            if (size.x == WindowWidth && size.y == WindowHeight) return;

            if (!Win32Native.GetWindowRect(Hwnd, out Win32Native.RECT rect)) return;

            // 以窗口中心为锚点缩放，视觉上不跑位
            int centerX = rect.Left + rect.Width / 2;
            int centerY = rect.Top + rect.Height / 2;
            var targetTopLeft = new Vector2Int(centerX - size.x / 2, centerY - size.y / 2);
            Vector2Int clamped = ClampPositionToWorkArea(targetTopLeft, size.x, size.y, workArea);

            ApplyWindowRect(clamped, size);

            if (persist)
            {
                _config.windowX = clamped.x;
                _config.windowY = clamped.y;
                _config.windowWidth = size.x;
                _config.windowHeight = size.y;
                ScheduleSave();
            }
        }

        /// <summary>persist=false 用于选角 UI / 托盘的瞬态缩放，不写回 config.json。</summary>
        public void SetScalePercent(int percent, bool persist = true)
        {
            float scale = Mathf.Clamp(percent, 45, 220) / 100f;
            int h = Mathf.RoundToInt(BaseWindowHeight * scale);
            int w = Mathf.RoundToInt(BaseWindowWidth * scale);
            ApplyZoomToSize(new Vector2Int(w, h), persist);
        }

        public void StepZoom(int steps, bool persist = true)
        {
            if (steps == 0) return;
            float factor = Mathf.Pow(ZoomStep, steps);
            ApplyZoomToSize(ComputeZoomedSize(WindowWidth, WindowHeight, factor), persist);
        }

        private void ScheduleSave()
        {
            _pendingSaveAt = Time.unscaledTime + SaveDelaySeconds;
        }

        private void FlushPendingSave()
        {
            if (_pendingSaveAt < 0f || Time.unscaledTime < _pendingSaveAt) return;
            _pendingSaveAt = -1f;
            _config.Save();
        }

        // ------------------------------------------------------------ 对外

        public void SetClickThrough(bool clickThrough)
        {
            if (!IsInitialized || Hwnd == IntPtr.Zero || IsDragging || _pointerDownPending || IsClickThrough == clickThrough) return;

            long ex = Win32Native.GetWindowLongPtr(Hwnd, Win32Native.GWL_EXSTYLE).ToInt64();
            ex = clickThrough ? (ex | (long)Win32Native.WS_EX_TRANSPARENT) : (ex & ~(long)Win32Native.WS_EX_TRANSPARENT);

            Win32Native.SetWindowLongPtr(Hwnd, Win32Native.GWL_EXSTYLE, new IntPtr(ex));
            IsClickThrough = clickThrough;
        }

        public void SetAlwaysOnTop(bool topmost, bool persist = true)
        {
            if (!IsInitialized || Hwnd == IntPtr.Zero) return;

            if (persist) _config.alwaysOnTop = topmost;

            long ex = Win32Native.GetWindowLongPtr(Hwnd, Win32Native.GWL_EXSTYLE).ToInt64();
            ex = topmost ? (ex | (long)Win32Native.WS_EX_TOPMOST) : (ex & ~(long)Win32Native.WS_EX_TOPMOST);
            Win32Native.SetWindowLongPtr(Hwnd, Win32Native.GWL_EXSTYLE, new IntPtr(ex));

            IntPtr insertAfter = topmost ? Win32Native.HWND_TOPMOST : Win32Native.HWND_NOTOPMOST;
            Win32Native.SetWindowPos(Hwnd, insertAfter, 0, 0, 0, 0,
                Win32Native.SWP_NOMOVE | Win32Native.SWP_NOSIZE | Win32Native.SWP_NOACTIVATE);

            if (persist) ScheduleSave();
        }

        public void ResetZoom()
        {
            if (!IsInitialized || Hwnd == IntPtr.Zero) return;
            ApplyZoomToSize(new Vector2Int(BaseWindowWidth, BaseWindowHeight));
        }

        // ------------------------------------------------------------ 纯函数（可单测）

        /// <summary>拖拽位移 = 光标位移（物理像素，DPI 无关）。</summary>
        public static Vector2Int ComputeDragPosition(
            Win32Native.RECT startRect, Win32Native.POINT startCursor, Win32Native.POINT currentCursor)
        {
            return new Vector2Int(
                startRect.Left + (currentCursor.X - startCursor.X),
                startRect.Top + (currentCursor.Y - startCursor.Y));
        }

        /// <summary>按比例缩放并夹在允许区间内。</summary>
        public static Vector2Int ComputeZoomedSize(int width, int height, float factor)
        {
            int w = Mathf.RoundToInt(Mathf.Clamp(width * factor, MinWindowWidth, MaxWindowWidth));
            int h = Mathf.RoundToInt(Mathf.Clamp(height * factor, MinWindowHeight, MaxWindowHeight));
            return new Vector2Int(w, h);
        }

        /// <summary>把窗口左上角钳制在显示器工作区内（任务栏之外）。</summary>
        public static Vector2Int ClampPositionToWorkArea(Vector2Int topLeft, int width, int height, Win32Native.RECT workArea)
        {
            int maxX = Mathf.Max(workArea.Left, workArea.Right - width);
            int maxY = Mathf.Max(workArea.Top, workArea.Bottom - height);
            return new Vector2Int(
                Mathf.Clamp(topLeft.x, workArea.Left, maxX),
                Mathf.Clamp(topLeft.y, workArea.Top, maxY));
        }
    }
}
