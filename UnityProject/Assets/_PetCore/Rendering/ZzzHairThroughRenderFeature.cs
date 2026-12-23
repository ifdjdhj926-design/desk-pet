using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace DeskPet.Rendering
{
    /// <summary>
    /// v22.9 ZZZ 刘海眉眼透发（Eye-Through-Hair）URP 17 渲染特性：
    /// 仅绘制 LightMode="ZzzEyeThroughHair" 的 Pass（仅 DeskPet/AnimeToon_ZZZ 声明，对 GFL2 零影响）。
    /// 在不透明 Pass 之后执行：头发在前向 Pass 写入 Stencil bit 16，眉眼在被头发遮挡处（ZTest Greater + Stencil Equal 16）
    /// 以柔和半透明 RGB 叠在刘海上，且 Alpha 通道严格 Zero One（100% 保护透明桌宠背景 Alpha 通道）。
    /// </summary>
    public sealed class ZzzHairThroughRenderFeature : ScriptableRendererFeature
    {
        private ZzzHairThroughPass _pass;

        public override void Create()
        {
            _pass = new ZzzHairThroughPass
            {
                // 紧随不透明 Pass 之后、在描边或透明之前绘制；只测试 Stencil=16 且 ZTest Greater
                renderPassEvent = RenderPassEvent.AfterRenderingOpaques
            };
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            CameraType camType = renderingData.cameraData.cameraType;
            if (camType == CameraType.Preview || camType == CameraType.Reflection) return;
            renderer.EnqueuePass(_pass);
        }

        private sealed class ZzzHairThroughPass : ScriptableRenderPass
        {
            private static readonly ShaderTagId HairThroughTag = new ShaderTagId("ZzzEyeThroughHair");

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

                if (!resourceData.activeColorTexture.IsValid() || !resourceData.activeDepthTexture.IsValid())
                    return;

                DrawingSettings drawSettings = RenderingUtils.CreateDrawingSettings(
                    HairThroughTag, renderingData, cameraData, lightData, SortingCriteria.CommonOpaque);
                // 覆盖 Opaque + Geometry+20/21/Transparent 中的 ZZZ 眉眼材质（如 _ZWrite=0 的 EyeNewAdd 也在 2000..3000 区间）
                FilteringSettings filterSettings = new FilteringSettings(RenderQueueRange.all);
                RendererListParams rlParams = new RendererListParams(
                    renderingData.cullResults, drawSettings, filterSettings);

                using (var builder = renderGraph.AddRasterRenderPass<PassData>("ZzzEyeThroughHairPass", out var passData))
                {
                    passData.rendererListHandle = renderGraph.CreateRendererList(rlParams);
                    builder.UseRendererList(passData.rendererListHandle);
                    builder.SetRenderAttachment(resourceData.activeColorTexture, 0, AccessFlags.Write);
                    // Read-only depth/stencil attachment for ZTest Greater + Stencil Equal 16 (ZWrite Off).
                    builder.SetRenderAttachmentDepth(resourceData.activeDepthTexture, AccessFlags.Read);

                    builder.SetRenderFunc((PassData data, RasterGraphContext ctx) =>
                    {
                        ctx.cmd.DrawRendererList(data.rendererListHandle);
                    });
                }
            }

#pragma warning disable 618, 672
            public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
            {
                DrawingSettings drawSettings = CreateDrawingSettings(HairThroughTag, ref renderingData, SortingCriteria.CommonOpaque);
                FilteringSettings filterSettings = new FilteringSettings(RenderQueueRange.all);
                context.DrawRenderers(renderingData.cullResults, ref drawSettings, ref filterSettings);
            }
#pragma warning restore 618, 672
        }
    }
}
