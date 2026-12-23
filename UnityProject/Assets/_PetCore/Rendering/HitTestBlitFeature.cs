using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace DeskPet.Rendering
{
    /// <summary>
    /// 将主相机 RGBA 颜色缓冲降采样至 1/4 分辨率 RenderTexture，供 AsyncGPUReadback 像素级鼠标穿透使用。
    /// 同时实现 URP 17 RenderGraph (RecordRenderGraph) 与兼容模式回退 (Execute)。
    /// </summary>
    public sealed class HitTestBlitFeature : ScriptableRendererFeature
    {
        public static RenderTexture CurrentHitTestRt { get; private set; }
        [Range(1, 8)] public int downsample = 4;

        private HitTestPass _pass;

        public override void Create()
        {
            _pass = new HitTestPass(downsample)
            {
                // 本框架禁用后处理，放在 BeforeRenderingPostProcessing 可确保严格位于 Opaque/Outline/Transparent 之后、
                // FinalBlitPass 切换回 BackBuffer 之前执行，避免 isActiveTargetBackBuffer 提前为 true 导致整帧跳过。
                renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing
            };
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (renderingData.cameraData.cameraType != CameraType.Game || renderingData.cameraData.isPreviewCamera) return;
            // 跳过离屏抓图相机（RtCaptureService.CapturePng 会临时挂载 targetTexture），避免重建 CurrentHitTestRt 打断在途 AsyncGPUReadback
            if (renderingData.cameraData.camera != null && renderingData.cameraData.camera.targetTexture != null) return;
            renderer.EnqueuePass(_pass);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            ReleaseHitTestRt();
        }

        private static void EnsureHitTestRt(int width, int height)
        {
            if (CurrentHitTestRt != null && CurrentHitTestRt.width == width && CurrentHitTestRt.height == height)
                return;

            ReleaseHitTestRt();
            CurrentHitTestRt = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32)
            {
                name = "PetHitTestRT"
            };
            CurrentHitTestRt.Create();
        }

        private static void ReleaseHitTestRt()
        {
            if (CurrentHitTestRt == null) return;
            CurrentHitTestRt.Release();
            DestroyImmediate(CurrentHitTestRt);
            CurrentHitTestRt = null;
        }

        private sealed class HitTestPass : ScriptableRenderPass
        {
            private readonly int _ds;

            private sealed class PassData
            {
                public TextureHandle sourceColor;
                public RenderTexture targetRt;
            }

            public HitTestPass(int ds)
            {
                _ds = Mathf.Max(1, ds);
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();
                UniversalResourceData resourceData = frameData.Get<UniversalResourceData>();
                if (resourceData.isActiveTargetBackBuffer || !resourceData.activeColorTexture.IsValid()) return;

                RenderTextureDescriptor desc = cameraData.cameraTargetDescriptor;
                int w = Mathf.Max(16, desc.width / _ds);
                int h = Mathf.Max(16, desc.height / _ds);
                EnsureHitTestRt(w, h);

                using (var builder = renderGraph.AddUnsafePass<PassData>("PetHitTestBlit", out var passData))
                {
                    passData.sourceColor = resourceData.activeColorTexture;
                    passData.targetRt = CurrentHitTestRt;

                    builder.UseTexture(passData.sourceColor, AccessFlags.Read);
                    // 输出写入外部非托管 RenderTexture，必须禁止 RenderGraph 裁剪本 Pass
                    builder.AllowPassCulling(false);

                    builder.SetRenderFunc((PassData data, UnsafeGraphContext ctx) =>
                    {
                        if (data.targetRt == null || !data.targetRt.IsCreated()) return;
                        CommandBuffer cmd = CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd);
                        cmd.Blit((RenderTargetIdentifier)data.sourceColor, data.targetRt);
                    });
                }
            }

#pragma warning disable 618, 672
            public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
            {
                RenderTextureDescriptor desc = renderingData.cameraData.cameraTargetDescriptor;
                int w = Mathf.Max(16, desc.width / _ds);
                int h = Mathf.Max(16, desc.height / _ds);
                EnsureHitTestRt(w, h);

                CommandBuffer cmd = CommandBufferPool.Get("PetHitTestBlit");
                cmd.Blit(renderingData.cameraData.renderer.cameraColorTargetHandle, CurrentHitTestRt);
                context.ExecuteCommandBuffer(cmd);
                CommandBufferPool.Release(cmd);
            }
#pragma warning restore 618, 672
        }
    }
}
