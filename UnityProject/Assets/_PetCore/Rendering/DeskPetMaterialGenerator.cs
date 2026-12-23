using DeskPet.Rendering;
using GLTFast;
using GLTFast.Logging;
using GLTFast.Materials;
using UnityEngine;

namespace DeskPet.Loaders
{
    /// <summary>
    /// 注入给 glTFast 的材质生成器。
    /// <para>
    /// 背景（实测缺陷）：glTFast 默认生成器按 Shader.Find("Universal Render Pipeline/Lit") 取 shader，
    /// 而 URP/Lit 被 BuildPipeline 主动排除出 Always Included（29 万变体，会让构建数小时），
    /// 打包后该调用必为 null → glTFast 为**所有**图元返回 null 材质 →
    /// ① 渲染器落到内置错误材质（纯品红）；② 材质名丢失，manifest 的 materialOverrides 全部匹配不上。
    /// </para>
    /// <para>
    /// 本生成器负责两件事：
    /// 1. 用工程自带着色器创建一个**同名**材质占位（供 MaterialBinder 按名匹配 materialOverrides）；
    /// 2. **搬运 glTF 自带的基础材质数据** —— pbrMetallicRoughness.baseColorFactor → _BaseColor、
    ///    baseColorTexture → _BaseMap。缺了第 2 步，任何"manifest 没有完整材质覆盖"的 GLB
    ///    （裸拖入的 GLB / 其他适配器产物 / 只写了模型的包）都会变成白模或颜色错误。
    /// </para>
    /// </summary>
    public sealed class DeskPetMaterialGenerator : IMaterialGenerator
    {
        private readonly ShaderProfileRegistry _registry;
        private readonly string _profileName;

        public DeskPetMaterialGenerator(ShaderProfileRegistry registry, string profileName)
        {
            _registry = registry;
            _profileName = profileName;
        }

        public void SetLogger(ICodeLogger logger)
        {
            // 生成阶段不产出日志；真问题的诊断由 MaterialBinder 汇总输出。
        }

        public UnityEngine.Material GetDefaultMaterial(bool pointsSupport = false)
        {
            return Create("DeskPet_DefaultMaterial");
        }

        public UnityEngine.Material GenerateMaterial(GLTFast.Schema.MaterialBase gltfMaterial, IGltfReadable gltf,
            bool pointsSupport = false)
        {
            string materialName = gltfMaterial != null && !string.IsNullOrWhiteSpace(gltfMaterial.name)
                ? gltfMaterial.name
                : "DeskPet_Material";

            UnityEngine.Material material = Create(materialName);
            if (material != null && gltfMaterial != null)
            {
                ApplyGltfBaseMaterial(material, gltfMaterial, gltf);
            }

            return material;
        }

        /// <summary>
        /// 把 glTF 自带的基础色与底图搬到目标材质上。
        /// 只用两个所有 toon shader 都保证存在的属性（_BaseColor / _BaseMap），
        /// 其余 PBR 参数（金属度/粗糙度/法线）留给 manifest 的 materialOverrides 决定。
        /// </summary>
        private static void ApplyGltfBaseMaterial(UnityEngine.Material material,
            GLTFast.Schema.MaterialBase gltfMaterial, IGltfReadable gltf)
        {
            GLTFast.Schema.PbrMetallicRoughnessBase pbr = gltfMaterial.PbrMetallicRoughness;
            if (pbr == null) return;

            float[] factor = pbr.baseColorFactor;
            if (factor != null && factor.Length >= 4 && material.HasProperty("_BaseColor"))
            {
                var color = new Color(factor[0], factor[1], factor[2], factor[3]);
                // glTF 允许 alpha 为 0 表示"未指定"，此时按不透明处理，否则整只角色会全透明
                if (color.a <= 0.001f) color.a = 1f;
                material.SetColor("_BaseColor", color);
            }

            GLTFast.Schema.TextureInfoBase baseColorTexture = pbr.BaseColorTexture;
            if (baseColorTexture != null && baseColorTexture.index >= 0 && material.HasProperty("_BaseMap"))
            {
                Texture2D texture = gltf != null ? gltf.GetTexture(baseColorTexture.index) : null;
                if (texture != null) material.SetTexture("_BaseMap", texture);
            }

            // 透明/裁剪模式：glTF 的 MASK 对应 _Cutoff，BLEND 对应透明队列
            var alphaMode = gltfMaterial.GetAlphaMode();
            if (alphaMode == GLTFast.Schema.MaterialBase.AlphaMode.Mask)
            {
                if (material.HasProperty("_Cutoff")) material.SetFloat("_Cutoff", gltfMaterial.alphaCutoff);
                material.renderQueue = (int)UnityEngine.Rendering.RenderQueue.AlphaTest;
            }
            else if (alphaMode == GLTFast.Schema.MaterialBase.AlphaMode.Blend)
            {
                material.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
                if (material.HasProperty("_ZWrite")) material.SetFloat("_ZWrite", 0f);
            }

            if (gltfMaterial.doubleSided && material.HasProperty("_Cull"))
            {
                material.SetFloat("_Cull", (float)UnityEngine.Rendering.CullMode.Off);
            }
        }

        private UnityEngine.Material Create(string name)
        {
            Shader shader = _registry != null
                ? _registry.Resolve(_profileName)
                : Shader.Find(ShaderProfileRegistry.UeToonShaderName);

            if (shader == null)
            {
                Debug.LogError("[DeskPetMaterialGenerator] no usable DeskPet toon shader resolved; " +
                               "glTF materials will render with the error shader.");
                return null;
            }

            var material = new UnityEngine.Material(shader) { name = name };
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", Color.white);
            if (material.HasProperty("_ShadowColor"))
                material.SetColor("_ShadowColor", new Color(0.72f, 0.70f, 0.78f, 1f));
            return material;
        }
    }
}
