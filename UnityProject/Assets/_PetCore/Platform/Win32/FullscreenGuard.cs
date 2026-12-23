using DeskPet.Bootstrap;
using DeskPet.Loaders;
using UnityEngine;

namespace DeskPet.Platform.Win32
{
    /// <summary>
    /// 全屏守卫 + 闲置降帧。每 1 秒检测一次前台窗口是否覆盖其所在显示器（rcMonitor），
    /// 命中则暂停动画/物理并把目标帧率降到 5；恢复后按输入闲置时长在 activeFps / idleFps 之间切换。
    /// </summary>
    public sealed class FullscreenGuard : MonoBehaviour
    {
        private const float CheckIntervalSec = 1.0f;
        private const int FullscreenConfirmSamples = 2;
        private const int FullscreenReleaseSamples = 2;
        private const int FpsWhenFullscreen = 5;

        private AppConfig _config;
        private PetCharacterManager _manager;
        private Win32WindowController _win32Window;
        private float _nextCheckTime;
        private float _lastInputTime;
        private Win32Native.POINT _lastCursor;
        private bool _pausedByFullscreen;
        private int _positiveStreak;
        private int _negativeStreak;

        public bool IsFullscreenAppActive => _pausedByFullscreen;
        public int CurrentTargetFps { get; private set; }

        public void Initialize(AppConfig config, PetCharacterManager manager)
        {
            _config = config;
            _manager = manager;
            _win32Window = GetComponent<Win32WindowController>();
            _lastInputTime = Time.unscaledTime;
            CurrentTargetFps = config != null ? config.activeFps : 60;
            // v22.4: 性能设置（desktop_prefs.json）热切换；切换视为一次活动，立刻按新档位重算。
            DesktopPrefs.FpsModeChanged -= HandleFpsModeChanged;
            DesktopPrefs.FpsModeChanged += HandleFpsModeChanged;
            ApplyFpsPreferenceNow();
        }

        private void OnDestroy()
        {
            DesktopPrefs.FpsModeChanged -= HandleFpsModeChanged;
        }

        private void HandleFpsModeChanged()
        {
            ApplyFpsPreferenceNow();
        }

        /// <summary>性能档位切换后立即生效（重置空闲计时，使 smooth60 从 active 档开始）。</summary>
        public void ApplyFpsPreferenceNow()
        {
            if (_config == null) return;
            _lastInputTime = Time.unscaledTime;
            _nextCheckTime = 0f;
            UpdateTargetFps();
        }

        private void Update()
        {
            if (_config == null) return;

            TrackInput();

            if (Time.unscaledTime < _nextCheckTime) return;
            _nextCheckTime = Time.unscaledTime + CheckIntervalSec;

            UpdateFullscreenState();
            UpdateTargetFps();
        }

        private void TrackInput()
        {
            if (!Win32Native.GetCursorPos(out Win32Native.POINT cur)) return;
            if (cur.X == _lastCursor.X && cur.Y == _lastCursor.Y) return;

            _lastCursor = cur;
            _lastInputTime = Time.unscaledTime;
        }

        private void UpdateFullscreenState()
        {
            bool detected = _config.pauseOnFullscreenApp && DetectFullscreenForeground();

            // 连续 N 次一致才切换，避免最大化的窗口/全屏瞬间抖动导致误暂停
            if (detected)
            {
                _positiveStreak++;
                _negativeStreak = 0;
            }
            else
            {
                _negativeStreak++;
                _positiveStreak = 0;
            }

            if (!_pausedByFullscreen && _positiveStreak >= FullscreenConfirmSamples)
            {
                _pausedByFullscreen = true;
                _manager?.SetFullscreenPaused(true);
                Debug.Log("[FullscreenGuard] fullscreen app detected -> paused");
            }
            else if (_pausedByFullscreen && _negativeStreak >= FullscreenReleaseSamples)
            {
                _pausedByFullscreen = false;
                _manager?.SetFullscreenPaused(false);
                _lastInputTime = Time.unscaledTime;
                Debug.Log("[FullscreenGuard] fullscreen app released -> resumed");
            }
        }

        private void UpdateTargetFps()
        {
            int target;
            if (_pausedByFullscreen)
            {
                target = FpsWhenFullscreen;
            }
            else
            {
                // v22.4 性能档：saver30=恒 30；unlimited=-1（Unity 不设上限，且不做空闲降帧）；
                // smooth60=旧行为（activeFps → 空闲后 idleFps），默认档，保证 smoke_test 的 idle 30 门禁不变。
                switch (DesktopPrefs.FpsMode)
                {
                    case DesktopPrefs.FpsSaver30:
                        target = 30;
                        break;
                    case DesktopPrefs.FpsUnlimited:
                        target = -1;
                        break;
                    default:
                        bool idle = (Time.unscaledTime - _lastInputTime) >= _config.idleTimeoutSec;
                        target = idle ? _config.idleFps : _config.activeFps;
                        break;
                }
            }

            if (target == CurrentTargetFps) return;

            CurrentTargetFps = target;
            Application.targetFrameRate = target;
        }

        /// <summary>
        /// 检测真正的独占/无边框全屏应用（如全屏游戏或 F11 全屏视频）。
        /// 显式排除桌面外壳（Progman/WorkerW）与常规最大化桌面窗口（含 WS_CAPTION/WS_THICKFRAME 或 IsZoomed，
        /// 避免自动隐藏任务栏下的浏览器/IDE/Electron 窗口误触发暂停导致桌宠冻结）。
        /// </summary>
        private bool DetectFullscreenForeground()
        {
            // 1. 优先查询 Windows 官方全屏通知状态（精准识别 DirectX 独占全屏游戏）
            try
            {
                if (Win32Native.SHQueryUserNotificationState(out int quns) == 0 &&
                    quns == Win32Native.QUNS_RUNNING_D3D_FULL_SCREEN)
                {
                    return true;
                }
            }
            catch
            {
                // 忽略个别环境缺失 shell32 接口的情况，继续走窗口矩形检测
            }

            System.IntPtr fg = Win32Native.GetForegroundWindow();
            if (fg == System.IntPtr.Zero || !Win32Native.IsWindowVisible(fg)) return false;

            if (_win32Window == null) _win32Window = GetComponent<Win32WindowController>();
            if (_win32Window != null && _win32Window.Hwnd == fg) return false;

            Win32Native.GetWindowThreadProcessId(fg, out uint pid);
            if (pid == Win32Native.GetCurrentProcessId()) return false;

            // 排除桌面壁纸与任务栏外壳窗口
            var clsBuf = new System.Text.StringBuilder(64);
            if (Win32Native.GetClassName(fg, clsBuf, clsBuf.Capacity) > 0)
            {
                string cls = clsBuf.ToString();
                if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd")
                    return false;
            }

            // 排除带标题栏/可调边框的常规最大化窗口（浏览器、IDE、聊天/Electron 应用等）
            uint style = unchecked((uint)Win32Native.GetWindowLongPtr(fg, Win32Native.GWL_STYLE).ToInt64());
            if ((style & Win32Native.WS_CAPTION) != 0 || (style & Win32Native.WS_THICKFRAME) != 0)
                return false;
            if (Win32Native.IsZoomed(fg))
                return false;

            if (!Win32Native.GetWindowRect(fg, out Win32Native.RECT rect)) return false;
            if (rect.Width <= 0 || rect.Height <= 0) return false;

            Win32Native.RECT monitor = Win32Native.GetMonitorRect(fg);
            if (monitor.Width <= 0 || monitor.Height <= 0) return false;

            // 允许 2px 误差（部分无边框全屏游戏窗口会有 1~2px 偏移）
            const int tolerance = 2;
            return rect.Left <= monitor.Left + tolerance
                && rect.Top <= monitor.Top + tolerance
                && rect.Right >= monitor.Right - tolerance
                && rect.Bottom >= monitor.Bottom - tolerance;
        }
    }
}
