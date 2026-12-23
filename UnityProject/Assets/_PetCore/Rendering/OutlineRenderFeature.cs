using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace DeskPet.Rendering
{
    /// <summary>
    /// URP 17 描边渲染特性：仅绘制 LightMode="OutlinePass" 的背面外扩 Pass。
    /// 同时实现 RenderGraph (RecordRenderGraph) 与兼容模式回退 (Execute)。
    /// </summary>
    public sealed class OutlineRenderFeature : ScriptableRendererFeature
    {
        public static bool GlobalOutlineEnabled = true;
        private OutlinePass _pass;

        public override void Create()
        {
            _pass = new OutlinePass
            {
                renderPassEvent = RenderPassEvent.AfterRenderingOpaques
            };
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (!GlobalOutlineEnabled) return;
            CameraType camType = renderingData.cameraData.cameraType;
            if (camType == CameraType.Preview || camType == CameraType.Reflection) return;
            renderer.EnqueuePass(_pass);
        }

        private sealed class OutlinePass : ScriptableRenderPass
        {
            private static readonly ShaderTagId OutlineTag = new ShaderTagId("OutlinePass");

            private sealed class PassData
            {
                public RendererListHandle rendererListHandle;
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                UniversalRenderingData renderingData = frameData.Get<UniversalRenderingData>();
                UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();
                UniversalLightData lightData = frameData.Get<UniversalLightData>();
                UniversalResourceData resourceData = frameData.Get<UniversalResourceData>();

                if (!resourceData.activeColorTexture.IsValid()) return;

                DrawingSettings drawSettings = RenderingUtils.CreateDrawingSettings(
                    OutlineTag, renderingData, cameraData, lightData, SortingCriteria.CommonOpaque);
                FilteringSettings filterSettings = new FilteringSettings(RenderQueueRange.opaque);
                RendererListParams rlParams = new RendererListParams(
                    renderingData.cullResults, drawSettings, filterSettings);

                using (var builder = renderGraph.AddRasterRenderPass<PassData>("PetOutlinePass", out var passData))
                {
                    passData.rendererListHandle = renderGraph.CreateRendererList(rlParams);
                    builder.UseRendererList(passData.rendererListHandle);
                    builder.SetRenderAttachment(resourceData.activeColorTexture, 0, AccessFlags.Write);
                    // 仅当当前相机存在有效深度附件时绑定深度，不调用 ConfigureInput(Depth) 以避免额外 CopyDepthPass 开销
                    if (resourceData.activeDepthTexture.IsValid())
                        builder.SetRenderAttachmentDepth(resourceData.activeDepthTexture, AccessFlags.Write);

                    builder.SetRenderFunc((PassData data, RasterGraphContext ctx) =>
                    {
                        ctx.cmd.DrawRendererList(data.rendererListHandle);
                    });
                }
            }

#pragma warning disable 618, 672
            public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
            {
                DrawingSettings drawSettings = CreateDrawingSettings(OutlineTag, ref renderingData, SortingCriteria.CommonOpaque);
                FilteringSettings filterSettings = new FilteringSettings(RenderQueueRange.opaque);
                context.DrawRenderers(renderingData.cullResults, ref drawSettings, ref filterSettings);
            }
#pragma warning restore 618, 672
        }
    }
}
