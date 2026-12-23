using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DeskPet.Animation;
using DeskPet.Physics;
using DeskPet.Rendering;
using UnityEngine;
using UniGLTF;
using UniVRM10;

namespace DeskPet.Loaders
{
    /// <summary>
    /// VRM 1.0 / 0.x（自动迁移）运行时加载器（T1.2）。
    /// 支持目录 pet.manifest.json 或直接拖入 .vrm 文件。
    /// </summary>
    public sealed class VrmLoader : ICharacterLoader
    {
        private const string VrmShaderProfile = "vrm_mtoon";
        private const string SchemaDefaultShaderProfile = "ue_toon_wuwa";

        private readonly ShaderProfileRegistry _shaders;

        /// <summary>
        /// PetAppBootstrap 目前写的是 new VrmLoader()（不传 registry），因此这里用可选参数保持兼容，
        /// 不传时内部自建一个：ShaderProfileRegistry 的 profile 表是硬编码的（含 vrm_mtoon），
        /// 只有 RegisterProfile 的运行时定制会丢，而工程里目前没有任何 RegisterProfile 调用。
        /// </summary>
        public VrmLoader(ShaderProfileRegistry shaders = null)
        {
            _shaders = shaders ?? new ShaderProfileRegistry();
        }

        public string LoaderType => "vrm";

        public bool CanLoad(CharacterLoadRequest req)
        {
            if (req == null) return false;
            if (!string.IsNullOrEmpty(req.DirectFilePath) &&
                req.DirectFilePath.EndsWith(".vrm", StringComparison.OrdinalIgnoreCase))
                return true;

            if (req.ManifestOverride != null &&
                string.Equals(req.ManifestOverride.loader, LoaderType, StringComparison.OrdinalIgnoreCase))
                return true;

            if (!string.IsNullOrEmpty(req.CharacterDir))
            {
                PetManifest m = PetManifest.LoadFromDir(req.CharacterDir);
                if (m != null && string.Equals(m.loader, LoaderType, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        public async Task<PetCharacterInstance> LoadAsync(CharacterLoadRequest req, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            PetManifest manifest = req.ManifestOverride;
            string vrmPath;

            if (!string.IsNullOrEmpty(req.DirectFilePath))
            {
                vrmPath = req.DirectFilePath;
                if (manifest == null)
                {
                    string id = Path.GetFileNameWithoutExtension(vrmPath);
                    manifest = PetManifest.CreateDefault("vrm", LoaderType, id, vrmPath);
                    manifest.SourceDir = Path.GetDirectoryName(vrmPath) ?? "";
                }
            }
            else
            {
                if (manifest == null)
                {
                    manifest = PetManifest.LoadFromDir(req.CharacterDir, out string err);
                    if (manifest == null)
                        throw new PetLoadException("manifest_invalid", $"failed to load VRM manifest: {err}");
                }
                string modelRel = string.IsNullOrEmpty(manifest.entry?.model) ? "model.vrm" : manifest.entry.model;
                vrmPath = Path.IsPathRooted(modelRel) ? modelRel : Path.Combine(req.CharacterDir ?? "", modelRel);
            }

            if (string.IsNullOrEmpty(vrmPath) || !File.Exists(vrmPath))
                throw new PetLoadException("file_not_found", $"VRM file not found: {vrmPath}");

            Vrm10Instance vrmInstance;
            try
            {
                vrmInstance = await Vrm10.LoadPathAsync(
                    vrmPath,
                    canLoadVrm0X: true,
                    // 必须关闭 ControlRig：Generate 时 UniVRM 会把 Root 上 Animator 的 Avatar 换成 ControlRig 的
                    // avatar（Vrm10RuntimeControlRig ctor），并在每帧 Vrm10Instance.Update/LateUpdate 的
                    // Runtime.Process() 里把 ControlRig 姿势写回原始骨骼。那样 PlayableAnimDriver 用
                    // AnimationClipPlayable 按骨骼路径驱动原始骨骼的动画会绑定不到、且每帧被覆盖（表现为 T-Pose）。
                    // 关闭后 Expression / LookAt / SpringBone 仍正常（Vrm10RuntimeLookAt 明确支持 controlRig == null）。
                    controlRigGenerationOption: ControlRigGenerationOption.None,
                    showMeshes: true,
                    ct: ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new PetLoadException("vrm_load_failed", $"UniVRM LoadPathAsync failed for '{vrmPath}': {ex.Message}", ex);
            }

            if (vrmInstance == null)
                throw new PetLoadException("vrm_load_failed", $"UniVRM returned null Vrm10Instance for '{vrmPath}'");

            if (ct.IsCancellationRequested)
            {
                UnityEngine.Object.Destroy(vrmInstance.gameObject);
                ct.ThrowIfCancellationRequested();
            }

            GameObject root = vrmInstance.gameObject;
            root.name = $"PetVRM_{manifest.id}";

            RuntimeGltfInstance runtimeGltf = root.GetComponent<RuntimeGltfInstance>();
            if (runtimeGltf != null)
            {
                runtimeGltf.EnableUpdateWhenOffscreen();
                runtimeGltf.ShowMeshes();
            }

            ApplyTransform(root, manifest);

            var inst = new PetCharacterInstance(manifest.id, manifest, root);
            // 与 gltf / assetbundle 路径同序：材质绑定早于 CompositePhysicsRig。
            // BurstXpbdCloth.BindBufferToMaterials 会直接对 renderer.sharedMaterials 做 SetBuffer/EnableKeyword，
            // 必须保证这里是「每 renderer new Material(src) 独占实例」，否则多角色会互相踩材质。
            ApplyMaterialBinding(root, manifest, inst);
            var postFix = new PosePostFix(root, manifest);
            inst.Animation = new PlayableAnimDriver(root, manifest, postFix);
            inst.Expression = new VrmExpressionDriver(vrmInstance);
            // VRM 自带原生 SpringBone，仅在 manifest 显式开启 xpbdCloth 时挂载附加物理，避免重复驱动
            if (manifest.physics?.xpbdCloth != null && manifest.physics.xpbdCloth.enabled)
            {
                inst.Physics = new CompositePhysicsRig(root, manifest, inst);
            }

            return inst;
        }

        private static void ApplyTransform(GameObject root, PetManifest manifest)
        {
            if (root == null || manifest?.transform == null) return;
            float s = manifest.transform.scale > 0.0001f ? manifest.transform.scale : 1f;
            root.transform.localScale = Vector3.one * s;
            root.transform.localRotation = Quaternion.Euler(0f, manifest.transform.yawOffsetDeg, 0f);
        }

        /// <summary>
        /// VRM 材质绑定（补齐原先缺失的 MaterialBinder 调用）。
        /// VRM 加载后 renderer 上挂的是 UniVRM 生成的 MToon 材质；不绑定的话：
        /// 1) 材质不受 owner 生命周期托管、manifest 的 textureSlots / materialOverrides / hidePatterns 全部失效；
        /// 2) BurstXpbdCloth 往 sharedMaterials 写 _ClothDeltaBuffer 时用的不是独占材质实例。
        /// 默认走 vrm_mtoon profile 保留 MToon（描边/明暗参数不被 AnimeToon 覆盖），
        /// 只有 manifest 显式写了别的 shaderProfile 才尊重 manifest（例如需要布料位移时可选 toon profile）。
        /// </summary>
        private void ApplyMaterialBinding(GameObject root, PetManifest manifest, PetCharacterInstance inst)
        {
            if (root == null || manifest?.rendering == null) return;

            string originalProfile = manifest.rendering.shaderProfile;
            bool forceVrmProfile = string.IsNullOrWhiteSpace(originalProfile) ||
                                  string.Equals(originalProfile, SchemaDefaultShaderProfile, StringComparison.OrdinalIgnoreCase);
            if (forceVrmProfile) manifest.rendering.shaderProfile = VrmShaderProfile;

            try
            {
                MaterialBinder.Apply(root, manifest, _shaders, inst);
            }
            finally
            {
                // 还原调用方数据，避免后续遥测/序列化读到被临时改写的 profile
                if (forceVrmProfile) manifest.rendering.shaderProfile = originalProfile;
            }
        }
    }
}
