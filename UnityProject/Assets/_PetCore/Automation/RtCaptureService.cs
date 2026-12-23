using UnityEngine;

namespace DeskPet.Automation
{
    /// <summary>
    /// 直接将主相机渲染到临时透明 RenderTexture 并编码 PNG（不依赖操作系统截屏）。
    /// 渲染期间临时把相机 aspect 调整为 width/height，保证任意请求尺寸下几何不失真。
    /// </summary>
    public sealed class RtCaptureService
    {
        private const int MinSize = 16;
        private const int MaxSize = 4096;

        private readonly Camera _cam;

        public RtCaptureService(Camera cam) => _cam = cam;

        public Camera Camera => _cam;

        public byte[] CapturePng(int width = 520, int height = 746)
        {
            if (_cam == null) return System.Array.Empty<byte>();

            width = Mathf.Clamp(width, MinSize, MaxSize);
            height = Mathf.Clamp(height, MinSize, MaxSize);

            RenderTexture prevTarget = _cam.targetTexture;
            RenderTexture prevActive = RenderTexture.active;
            float prevAspect = _cam.aspect;

            var desc = new RenderTextureDescriptor(width, height, RenderTextureFormat.ARGB32, 24)
            {
                depthStencilFormat = UnityEngine.Experimental.Rendering.GraphicsFormat.D24_UNorm_S8_UInt,
                msaaSamples = 4,
                sRGB = true,
                useMipMap = false,
                autoGenerateMips = false,
            };
            var rt = RenderTexture.GetTemporary(desc);
            var resolvedDesc = new RenderTextureDescriptor(width, height, RenderTextureFormat.ARGB32, 0)
            {
                msaaSamples = 1,
                sRGB = true,
                useMipMap = false,
                autoGenerateMips = false,
            };
            var resolved = RenderTexture.GetTemporary(resolvedDesc);
            var tex = new Texture2D(width, height, TextureFormat.RGBA32, false);
            try
            {
                _cam.aspect = width / (float)height;
                _cam.targetTexture = rt;
                _cam.Render();

                Graphics.Blit(rt, resolved);
                RenderTexture.active = resolved;
                tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                tex.Apply();
                return tex.EncodeToPNG();
            }
            finally
            {
                _cam.aspect = prevAspect;
                _cam.targetTexture = prevTarget;
                RenderTexture.active = prevActive;
                RenderTexture.ReleaseTemporary(rt);
                RenderTexture.ReleaseTemporary(resolved);
                Object.Destroy(tex);
            }
        }
    }
}
