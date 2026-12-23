using DeskPet.Rendering;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace DeskPet.Platform.Win32
{
    /// <summary>
    /// 像素级穿透：以 30Hz 节流对 1/4 分辨率命中测试 RT 做单像素 AsyncGPUReadback，
    /// alpha > 12 视为实体（清除 WS_EX_TRANSPARENT），否则视为空白（置位穿透）。
    /// 拖拽期间锁定为不穿透，避免甩鼠标丢焦点。
    /// </summary>
    public sealed class AlphaHitTestController : MonoBehaviour
    {
        private const float PollIntervalSec = 1f / 30f;
        private const byte AlphaThreshold = 12;
        private const float InFlightTimeoutSec = 0.5f;

        private Win32WindowController _window;
        private float _nextPollTime;
        private bool _requestInFlight;
        private float _requestStartTime;

        /// <summary>最近一次读回的中心像素 alpha（0–255），供遥测/自检使用。</summary>
        public byte LastAlpha { get; private set; }

        /// <summary>最近一次采样是否判定为实体。</summary>
        public bool LastSampleOpaque { get; private set; }

        /// <summary>累计发起的读回次数。</summary>
        public int PollCount { get; private set; }

        public void Initialize(Win32WindowController window)
        {
            _window = window;
        }

        private void OnDisable()
        {
            // 重载/禁用时清掉在途标记，否则复用时永远卡在"请求中"
            _requestInFlight = false;
        }

        private void Update()
        {
            if (_window == null || _window.Hwnd == System.IntPtr.Zero) return;

            if (_requestInFlight && Time.unscaledTime - _requestStartTime > InFlightTimeoutSec)
            {
                _requestInFlight = false;
                Debug.LogWarning("[AlphaHitTest] readback timeout, resetting in-flight flag");
            }

            // 拖拽期间锁定穿透状态，不再采样
            if (_window.IsDragging) return;

            if (_requestInFlight || Time.unscaledTime < _nextPollTime) return;

            RenderTexture hitRt = HitTestBlitFeature.CurrentHitTestRt;
            if (hitRt == null || !hitRt.IsCreated()) return;

            if (!Win32Native.GetCursorPos(out Win32Native.POINT pt)) return;
            if (!Win32Native.GetWindowRect(_window.Hwnd, out Win32Native.RECT rect)) return;

            if (pt.X < rect.Left || pt.X >= rect.Right || pt.Y < rect.Top || pt.Y >= rect.Bottom)
            {
                _window.SetClickThrough(true);
                return;
            }

            _nextPollTime = Time.unscaledTime + PollIntervalSec;

            float u = Mathf.Clamp01((pt.X - rect.Left) / (float)Mathf.Max(1, rect.Width));
            // Win32 客户区 Y 轴向下，RenderTexture 在 D3D 下第 0 行对应屏幕底部，故需要翻转。
            // 该方向由 T0.3 的"上半区立方体 + 上下对称探测点"实测确认（见 docs/04-STATUS.md §7）。
            float v = 1f - Mathf.Clamp01((pt.Y - rect.Top) / (float)Mathf.Max(1, rect.Height));

            int px = Mathf.Clamp(Mathf.FloorToInt(u * hitRt.width), 0, hitRt.width - 1);
            int py = Mathf.Clamp(Mathf.FloorToInt(v * hitRt.height), 0, hitRt.height - 1);

            _requestInFlight = true;
            _requestStartTime = Time.unscaledTime;
            PollCount++;
            AsyncGPUReadback.Request(hitRt, 0, px, 1, py, 1, 0, 1, OnReadbackComplete);
        }

        private void OnReadbackComplete(AsyncGPUReadbackRequest req)
        {
            _requestInFlight = false;
            if (_window == null) return;

            if (req.hasError)
            {
                // 读回失败时保守处理：让窗口可交互，避免永久穿透
                _window.SetClickThrough(false);
                return;
            }

            NativeArray<Color32> data = req.GetData<Color32>();
            if (data.Length == 0) return;

            LastAlpha = data[0].a;
            LastSampleOpaque = LastAlpha > AlphaThreshold;
            _window.SetClickThrough(!LastSampleOpaque);
        }
    }
}
