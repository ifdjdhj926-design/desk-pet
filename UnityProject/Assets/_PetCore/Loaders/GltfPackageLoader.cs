using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DeskPet.Animation;
using DeskPet.Bootstrap;
using DeskPet.Physics;
using DeskPet.Rendering;
using GLTFast;
using UnityEngine;

namespace DeskPet.Loaders
{
    /// <summary>
    /// 绑定在角色 Root 上的生命周期组件：Root 被 Destroy 时自动释放 GltfImport 持有的原生/纹理资源。
    /// </summary>
    internal sealed class GltfLifetimeHolder : MonoBehaviour
    {
        private readonly List<GltfImport> _imports = new List<GltfImport>();

        public void Track(GltfImport import)
        {
            if (import != null) _imports.Add(import);
        }

        private void OnDestroy()
        {
            for (int i = 0; i < _imports.Count; i++)
            {
                try { _imports[i]?.Dispose(); }
                catch (Exception ex) { Debug.LogWarning($"[GltfLifetimeHolder] Dispose failed: {ex.Message}"); }
            }
            _imports.Clear();
        }
    }

    /// <summary>
    /// 基于 com.unity.cloud.gltfast 6.10.x 的离线编译角色包（model.glb + anims/*.glb）加载器（T1.4）。
    /// </summary>
    public sealed class GltfPackageLoader : ICharacterLoader
    {
        public string LoaderType => "gltf";
        private readonly ShaderProfileRegistry _shaders;

        public GltfPackageLoader(ShaderProfileRegistry shaders)
        {
            _shaders = shaders;
        }

        public bool CanLoad(CharacterLoadRequest req)
        {
            if (req == null) return false;
            if (!string.IsNullOrEmpty(req.DirectFilePath) &&
                (req.DirectFilePath.EndsWith(".glb", StringComparison.OrdinalIgnoreCase) ||
                 req.DirectFilePath.EndsWith(".gltf", StringComparison.OrdinalIgnoreCase)))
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
            string modelPath;
            string baseDir;

            if (!string.IsNullOrEmpty(req.DirectFilePath))
            {
                modelPath = req.DirectFilePath;
                baseDir = Path.GetDirectoryName(modelPath) ?? "";
                if (manifest == null)
                {
                    string id = Path.GetFileNameWithoutExtension(modelPath);
                    manifest = PetManifest.CreateDefault("custom", LoaderType, id, modelPath);
                    manifest.SourceDir = baseDir;
                }
            }
            else
            {
                baseDir = req.CharacterDir ?? "";
                if (manifest == null)
                {
                    manifest = PetManifest.LoadFromDir(baseDir, out string err);
                    if (manifest == null)
                        throw new PetLoadException("manifest_invalid", $"failed to load GLB manifest: {err}");
                }
                string modelRel = !string.IsNullOrWhiteSpace(manifest.entry?.modularParts?.bodyModel)
                    ? manifest.entry.modularParts.bodyModel
                    : (string.IsNullOrEmpty(manifest.entry?.model) ? "model.glb" : manifest.entry.model);
                modelPath = Path.IsPathRooted(modelRel) ? modelRel : Path.Combine(baseDir, modelRel);
            }

            if (string.IsNullOrEmpty(modelPath) || !File.Exists(modelPath))
                throw new PetLoadException("file_not_found", $"GLB model file not found: {modelPath}");

            // 注入自有材质生成器：否则打包版里 glTFast 会产出 null 材质（URP/Lit 被剥离）
            var gltf = new GltfImport(null, null, new DeskPetMaterialGenerator(_shaders, manifest.rendering?.shaderProfile));
            string modelFullPath = SafeFullPath(modelPath);
            bool loaded = await gltf.LoadFile(modelFullPath, ToFileUri(modelFullPath), CreateImportSettings(), ct);
            if (!loaded)
            {
                gltf.Dispose();
                throw new PetLoadException("gltf_load_failed", $"glTFast LoadFile failed: {modelPath}");
            }

            if (ct.IsCancellationRequested)
            {
                gltf.Dispose();
                ct.ThrowIfCancellationRequested();
            }

            var root = new GameObject($"PetGLB_{manifest.id}");
            PetCharacterInstance inst = null;
            try
            {
                GltfLifetimeHolder holder = root.AddComponent<GltfLifetimeHolder>();
                holder.Track(gltf);

                bool instantiated = await gltf.InstantiateMainSceneAsync(root.transform, ct);
                if (!instantiated)
                {
                    throw new PetLoadException("gltf_instantiate_failed", $"glTFast InstantiateMainSceneAsync failed: {modelPath}");
                }

                if (ct.IsCancellationRequested)
                {
                    ct.ThrowIfCancellationRequested();
                }

                // 防止蒙皮网格因视锥裁剪在近景/旋转时消失
                SkinnedMeshRenderer[] smrs = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                for (int i = 0; i < smrs.Length; i++)
                {
                    if (smrs[i] != null) smrs[i].updateWhenOffscreen = true;
                }
                ApplyGfl2DefaultParts(smrs, manifest);

                ApplyTransform(root, manifest);

                inst = new PetCharacterInstance(manifest.id, manifest, root);
                // v22.15 SCSP: 若 manifest 声明 modularParts，先拼装 head/hair/初始可见饰品并应用 bodyMorphs，
                // 使后续 MaterialBinder / Physics / Expression / AutoBlink 一次性覆盖完整拼装后的角色树。
                if (manifest.entry?.modularParts != null && manifest.entry.modularParts.HasAnyPart)
                {
                    await AssembleModularPartsAsync(root, baseDir, manifest, holder, inst, ct);
                }

                // 先执行 hidePatterns 与 partGroups 默认选项显隐，使 MaterialBinder 跳过未激活配件档位（如 P2/P3），
                // 仅在切换档位时按需延迟绑定贴图，显著降低多形态付费皮肤启动内存。
                MaterialBinder.ApplyHidePatterns(root, manifest);
                inst.InitializePartGroups(
                    subset => MaterialBinder.ApplyRenderers(root, subset, manifest, _shaders, inst),
                    () => MaterialBinder.ApplyPartMaterialStates(root, manifest, inst));
                RestorePersistedScspPartGroups(inst, manifest);
                MaterialBinder.Apply(root, manifest, _shaders, inst);

                var postFix = new PosePostFix(root, manifest);
                var animDriver = new PlayableAnimDriver(root, manifest, postFix);

                // 1. 注册主模型内嵌动画片段
                AnimationClip[] mainClips = gltf.GetAnimationClips();
                if (mainClips != null && mainClips.Length > 0)
                {
                    animDriver.AddClips(mainClips);
                }

                // 2. 加载独立 animBundles（如 anims/*.glb）
                if (manifest.entry?.animBundles != null && manifest.entry.animBundles.Count > 0)
                {
                    for (int i = 0; i < manifest.entry.animBundles.Count; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        string rel = manifest.entry.animBundles[i];
                        if (string.IsNullOrWhiteSpace(rel)) continue;

                        string bundlePath = Path.IsPathRooted(rel) ? rel : Path.Combine(baseDir, rel);
                        if (!File.Exists(bundlePath))
                        {
                            Debug.LogWarning($"[GltfPackageLoader] Animation bundle not found, skipped: {bundlePath}");
                            continue;
                        }

                        var animGltf = new GltfImport(null, null, new DeskPetMaterialGenerator(_shaders, manifest.rendering?.shaderProfile));
                        string bundleFullPath = SafeFullPath(bundlePath);
                        bool animOk = await animGltf.LoadFile(bundleFullPath, ToFileUri(bundleFullPath), CreateImportSettings(), ct);
                        if (!animOk)
                        {
                            animGltf.Dispose();
                            Debug.LogWarning($"[GltfPackageLoader] Failed to load animation bundle: {bundlePath}");
                            continue;
                        }

                        holder.Track(animGltf);
                        AnimationClip[] bundleClips = animGltf.GetAnimationClips();
                        if (bundleClips != null && bundleClips.Length > 0)
                        {
                            string fallbackName = Path.GetFileNameWithoutExtension(bundlePath);
                            for (int c = 0; c < bundleClips.Length; c++)
                            {
                                AnimationClip clip = bundleClips[c];
                                if (clip == null) continue;
                                string clipKey = bundleClips.Length == 1 && !string.IsNullOrEmpty(fallbackName)
                                    ? fallbackName
                                    : clip.name;
                                animDriver.AddClip(clipKey, clip);
                                if (!string.Equals(clipKey, clip.name, StringComparison.OrdinalIgnoreCase))
                                    animDriver.AddClip(clip.name, clip);
                            }
                        }
                    }
                }

                // 2.5 必须在播放首帧默认待机之前构建物理骨架，使 SpringBone 捕获干净的绑定静止旋转，
                //     避免某些导出动画在首帧把头发烘焙在歪斜/横吹姿态而锁死为 restPose。
                // v21: 非 GFL2 且 manifest 无显式 springChains 时，AutoSpringBoneHook 在内存 manifest 里
                // 追加安全前缀规则（hair/skirt/ribbon/tail）；之后仍由既有 CompositePhysicsRig/SpringBoneRigBuilder 构建。
                inst.AutoSpring = AutoSpringBoneHook.TryAttach(root, manifest);
                var physicsRig = new CompositePhysicsRig(root, manifest, inst);
                inst.Physics = physicsRig;

                animDriver.PlayDefaultIdle();
                UnityEngine.Animation legacyAnim = root.GetComponent<UnityEngine.Animation>();
                if (legacyAnim != null) legacyAnim.Sample();
                ApplyBindPoseUpAxisFix(root, manifest);
                AlignDisplacedFaces(root, inst);
                physicsRig.ResetSpringState();

                // 3. 加载可选附件/武器（entry.attachments）
                await LoadAttachmentsAsync(root, baseDir, manifest, holder, inst, ct);
                physicsRig.ResetSpringState();

                inst.Animation = animDriver;
                var hybridExpression = new HybridExpressionDriver(root, manifest);
                inst.Expression = hybridExpression;
                // v21: 非 GFL2 的自动眨眼交给 AutoBlinkController（成功后会把 Hybrid 的内置眨眼关掉，避免重复驱动）；
                // GFL2 返回 null，既有 HybridExpressionDriver 眨眼逻辑保持原样。
                inst.AutoBlink = AutoBlinkController.Create(root, manifest, hybridExpression);
                inst.Interaction = InteractionMotionController.Create(manifest, animDriver);
                return inst;
            }
            catch
            {
                if (inst != null) inst.Dispose();
                else if (root != null) UnityEngine.Object.Destroy(root);
                throw;
            }
        }

        private sealed class ModularSlotBundle : IDisposable
        {
            public GameObject Container;
            public GltfImport Import;
            public readonly List<Material> LocalMaterials = new List<Material>();

            public void Clear(PetCharacterInstance inst)
            {
                if (Container != null)
                {
                    inst?.UnmarkSubtreeRenderers(Container);
                    UnityEngine.Object.Destroy(Container);
                    Container = null;
                }
                for (int i = 0; i < LocalMaterials.Count; i++)
                {
                    if (LocalMaterials[i] != null)
                    {
                        if (inst != null) inst.UntrackAndDisposeAsset(LocalMaterials[i]);
                        else UnityEngine.Object.Destroy(LocalMaterials[i]);
                    }
                }
                LocalMaterials.Clear();
                if (Import != null)
                {
                    try { Import.Dispose(); } catch { }
                    Import = null;
                }
            }

            public void Dispose() => Clear(null);
        }

        private static void RestorePersistedScspPartGroups(PetCharacterInstance inst, PetManifest manifest)
        {
            if (inst == null || manifest == null || !string.Equals(manifest.game, "scsp", StringComparison.OrdinalIgnoreCase))
                return;
            string key = ScspWardrobePrefs.ResolveCharacterKey(manifest);
            ScspWardrobePrefs.CharacterWardrobeRecord rec = ScspWardrobePrefs.GetRecord(key);
            if (rec == null || rec.partGroups == null || rec.partGroups.Count == 0) return;
            for (int i = 0; i < rec.partGroups.Count; i++)
            {
                var pg = rec.partGroups[i];
                if (pg != null && !string.IsNullOrEmpty(pg.groupId) && !string.IsNullOrEmpty(pg.optionId))
                    inst.SetPartOption(pg.groupId, pg.optionId);
            }
        }

        private async Task AssembleModularPartsAsync(
            GameObject root,
            string baseDir,
            PetManifest manifest,
            GltfLifetimeHolder holder,
            PetCharacterInstance inst,
            CancellationToken ct)
        {
            PetManifest.ModularPartsSection mp = manifest.entry.modularParts;
            if (mp == null) return;

            // 1. Apply bodyMorphs (e.g. bust_up) onto body SkinnedMeshRenderers
            // Respect actual BlendShape frameWeight (glTFast uses 1.0, legacy FBX uses 100.0) to avoid 100x explosion!
            if (mp.bodyMorphs != null && mp.bodyMorphs.Count > 0)
            {
                SkinnedMeshRenderer[] bodySmrs = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                for (int i = 0; i < bodySmrs.Length; i++)
                {
                    SkinnedMeshRenderer smr = bodySmrs[i];
                    if (smr == null || smr.sharedMesh == null || smr.sharedMesh.blendShapeCount <= 0) continue;
                    foreach (KeyValuePair<string, float> kv in mp.bodyMorphs)
                    {
                        int idx = smr.sharedMesh.GetBlendShapeIndex(kv.Key);
                        if (idx >= 0)
                        {
                            int fc = smr.sharedMesh.GetBlendShapeFrameCount(idx);
                            float fw = fc > 0 ? smr.sharedMesh.GetBlendShapeFrameWeight(idx, fc - 1) : 100f;
                            if (fw <= 0.0001f) fw = 1f;
                            smr.SetBlendShapeWeight(idx, Mathf.Clamp(kv.Value * fw, 0f, fw * 1.5f));
                        }
                    }
                }
            }

            string charKey = ScspWardrobePrefs.ResolveCharacterKey(manifest);
            ScspWardrobePrefs.CharacterWardrobeRecord saved = ScspWardrobePrefs.GetRecord(charKey);

            // 2. Create world-upright bind-pose socket under Head bone so modular head/accessories inherit
            //    animated Head rotation/position without inheriting SCSP's sideways internal bone-axis orientation!
            Transform headBone = FindBoneByName(root.transform, string.IsNullOrWhiteSpace(mp.headAttachBone) ? "Head" : mp.headAttachBone)
                ?? root.transform;
            Transform headSocket = CreateUprightSocket("ModularHeadSocket", headBone, root.transform);
            GameObject headContainer = null;
            if (!string.IsNullOrWhiteSpace(mp.headModel))
            {
                string headPath = Path.IsPathRooted(mp.headModel) ? mp.headModel : Path.Combine(baseDir, mp.headModel);
                if (File.Exists(headPath))
                {
                    headContainer = new GameObject("ModularHead");
                    headContainer.transform.SetParent(headSocket, false);
                    headContainer.transform.localPosition = Vector3.zero;
                    headContainer.transform.localRotation = Quaternion.identity;
                    headContainer.transform.localScale = Vector3.one;

                    var headGltf = new GltfImport(null, null, new DeskPetMaterialGenerator(_shaders, manifest.rendering?.shaderProfile));
                    string headFull = SafeFullPath(headPath);
                    if (await headGltf.LoadFile(headFull, ToFileUri(headFull), CreateImportSettings(), ct))
                    {
                        holder.Track(headGltf);
                        await headGltf.InstantiateMainSceneAsync(headContainer.transform, ct);
                        EnableOffscreenSkinnedMeshes(headContainer);
                    }
                    else
                    {
                        headGltf.Dispose();
                        Debug.LogWarning($"[GltfPackageLoader] Modular headModel load failed: {headPath}");
                    }
                }
                else
                {
                    Debug.LogWarning($"[GltfPackageLoader] Modular headModel not found: {headPath}");
                }
            }

            // 3. Resolve HAIR anchor and create world-upright bind-pose socket for zero-drift hair hot-swap
            string hairBoneName = string.IsNullOrWhiteSpace(mp.hairAttachBone) ? "HAIR" : mp.hairAttachBone;
            Transform hairBone = (headContainer != null ? FindBoneByName(headContainer.transform, hairBoneName) : null)
                ?? FindBoneByName(root.transform, hairBoneName)
                ?? headBone;
            Transform hairSocket = CreateUprightSocket("ModularHairSocket", hairBone, root.transform);

            var hairSlot = new ModularSlotBundle();
            inst.TrackDisposable(hairSlot);

            // Resolve initial hair option (persisted hairId > hairOptions[0] > hairModel)
            string activeHairId = "";
            string initialHairModel = mp.hairModel;
            if (mp.hairOptions != null && mp.hairOptions.Count > 0)
            {
                PetManifest.ModularHairOption chosen = null;
                if (saved != null && !string.IsNullOrEmpty(saved.hairId))
                {
                    for (int i = 0; i < mp.hairOptions.Count; i++)
                        if (string.Equals(mp.hairOptions[i].id, saved.hairId, StringComparison.OrdinalIgnoreCase))
                        { chosen = mp.hairOptions[i]; break; }
                }
                if (chosen == null) chosen = mp.hairOptions[0];
                activeHairId = chosen.id;
                initialHairModel = chosen.model;
            }
            else if (!string.IsNullOrWhiteSpace(initialHairModel))
            {
                activeHairId = "default";
            }

            if (!string.IsNullOrWhiteSpace(initialHairModel))
            {
                await LoadModularSlotIntoAsync(hairSlot, "ModularHair", hairSocket, baseDir, initialHairModel, manifest, inst, bindNow: false, ct: ct);
            }

            // 4. Mount modular accessories (respecting persisted visibility; lazy/zero-leak toggleable)
            var accSlots = new Dictionary<string, ModularSlotBundle>(StringComparer.OrdinalIgnoreCase);
            var accStates = new List<PetCharacterInstance.ModularAccessoryRuntimeState>();
            var accSpecs = new Dictionary<string, PetManifest.ModularAccessoryEntry>(StringComparer.OrdinalIgnoreCase);

            if (mp.accessories != null)
            {
                for (int i = 0; i < mp.accessories.Count; i++)
                {
                    PetManifest.ModularAccessoryEntry acc = mp.accessories[i];
                    if (acc == null || string.IsNullOrWhiteSpace(acc.id) || string.IsNullOrWhiteSpace(acc.model)) continue;
                    bool vis = acc.visible;
                    if (saved != null && saved.accessories != null)
                    {
                        for (int k = 0; k < saved.accessories.Count; k++)
                        {
                            if (string.Equals(saved.accessories[k].id, acc.id, StringComparison.OrdinalIgnoreCase))
                            { vis = saved.accessories[k].visible; break; }
                        }
                    }
                    var bundle = new ModularSlotBundle();
                    inst.TrackDisposable(bundle);
                    accSlots[acc.id] = bundle;
                    accSpecs[acc.id] = acc;
                    accStates.Add(new PetCharacterInstance.ModularAccessoryRuntimeState
                    {
                        id = acc.id,
                        slot = acc.slot ?? "headwear",
                        label = string.IsNullOrWhiteSpace(acc.label) ? acc.id : acc.label,
                        visible = vis,
                    });
                    if (vis)
                    {
                        Transform attachT = ResolveModularSocket(acc.attachBone, headSocket, hairSocket, root.transform, headContainer != null ? headContainer.transform : null);
                        await LoadModularSlotIntoAsync(bundle, "ModularAcc_" + acc.id, attachT, baseDir, acc.model, manifest, inst, bindNow: false,
                            posOffset: acc.positionOffset, rotEuler: acc.rotationEuler, scale: acc.scale, ct: ct);
                    }
                }
            }

            // 5. Wire runtime zero-leak hot-swap delegates onto PetCharacterInstance
            inst.ConfigureModularControllers(
                activeHairId,
                async (string requestedHairId) =>
                {
                    if (inst.IsDisposed || mp.hairOptions == null || mp.hairOptions.Count == 0) return false;
                    PetManifest.ModularHairOption opt = null;
                    for (int i = 0; i < mp.hairOptions.Count; i++)
                        if (string.Equals(mp.hairOptions[i].id, requestedHairId, StringComparison.OrdinalIgnoreCase))
                        { opt = mp.hairOptions[i]; break; }
                    if (opt == null) return false;

                    hairSlot.Clear(inst);
                    bool ok = await LoadModularSlotIntoAsync(hairSlot, "ModularHair", hairSocket, baseDir, opt.model, manifest, inst, bindNow: true, ct: CancellationToken.None);
                    if (!ok) return false;

                    inst.SetActiveModularHairIdInternal(opt.id);
                    // Rebuild physics rig so new hair spring chains bind cleanly without stale transforms
                    if (inst.Physics != null)
                    {
                        try { inst.Physics.Dispose(); } catch { }
                        var rebuilt = new CompositePhysicsRig(root, manifest, inst);
                        inst.Physics = rebuilt;
                        rebuilt.ResetSpringState();
                    }
                    Resources.UnloadUnusedAssets();
                    return true;
                },
                async (string accId, bool visible) =>
                {
                    if (inst.IsDisposed || !accSpecs.TryGetValue(accId, out PetManifest.ModularAccessoryEntry spec)) return false;
                    ModularSlotBundle bundle = accSlots[accId];
                    if (!visible)
                    {
                        bundle.Clear(inst);
                        Resources.UnloadUnusedAssets();
                    }
                    else
                    {
                        if (bundle.Container == null)
                        {
                            Transform attachT = ResolveModularSocket(spec.attachBone, headSocket, hairSocket, root.transform, headContainer != null ? headContainer.transform : null);
                            bool ok = await LoadModularSlotIntoAsync(bundle, "ModularAcc_" + spec.id, attachT, baseDir, spec.model, manifest, inst, bindNow: true,
                                posOffset: spec.positionOffset, rotEuler: spec.rotationEuler, scale: spec.scale, ct: CancellationToken.None);
                            if (!ok) return false;
                        }
                    }
                    for (int i = 0; i < accStates.Count; i++)
                        if (string.Equals(accStates[i].id, accId, StringComparison.OrdinalIgnoreCase))
                        { accStates[i].visible = visible; break; }
                    return true;
                },
                () =>
                {
                    var copy = new List<PetCharacterInstance.ModularAccessoryRuntimeState>(accStates.Count);
                    for (int i = 0; i < accStates.Count; i++)
                        copy.Add(new PetCharacterInstance.ModularAccessoryRuntimeState
                        {
                            id = accStates[i].id,
                            slot = accStates[i].slot,
                            label = accStates[i].label,
                            visible = accStates[i].visible,
                        });
                    return copy;
                });
        }

        private static Transform CreateUprightSocket(string name, Transform targetBone, Transform characterRoot)
        {
            var go = new GameObject(name);
            go.transform.position = targetBone != null ? targetBone.position : characterRoot.position;
            go.transform.rotation = characterRoot != null ? characterRoot.rotation : Quaternion.identity;
            go.transform.localScale = characterRoot != null ? characterRoot.lossyScale : Vector3.one;
            if (targetBone != null)
                go.transform.SetParent(targetBone, worldPositionStays: true);
            else if (characterRoot != null)
                go.transform.SetParent(characterRoot, worldPositionStays: true);
            return go.transform;
        }

        private static Transform ResolveModularSocket(string boneName, Transform headSocket, Transform hairSocket, Transform root, Transform headRoot)
        {
            if (string.IsNullOrWhiteSpace(boneName) || string.Equals(boneName, "Head", StringComparison.OrdinalIgnoreCase))
                return headSocket;
            if (string.Equals(boneName, "HAIR", StringComparison.OrdinalIgnoreCase))
                return hairSocket;
            Transform found = (headRoot != null ? FindBoneByName(headRoot, boneName) : null) ?? FindBoneByName(root, boneName);
            return found != null ? CreateUprightSocket("ModularCustomSocket_" + boneName, found, root) : headSocket;
        }

        private static void EnableOffscreenSkinnedMeshes(GameObject go)
        {
            if (go == null) return;
            SkinnedMeshRenderer[] smrs = go.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            for (int i = 0; i < smrs.Length; i++)
                if (smrs[i] != null) smrs[i].updateWhenOffscreen = true;
        }

        private async Task<bool> LoadModularSlotIntoAsync(
            ModularSlotBundle slot,
            string containerName,
            Transform parentBone,
            string baseDir,
            string modelRel,
            PetManifest manifest,
            PetCharacterInstance inst,
            bool bindNow,
            float[] posOffset = null,
            float[] rotEuler = null,
            float scale = 1f,
            CancellationToken ct = default)
        {
            string modelPath = Path.IsPathRooted(modelRel) ? modelRel : Path.Combine(baseDir, modelRel);
            if (!File.Exists(modelPath))
            {
                Debug.LogWarning($"[GltfPackageLoader] Modular slot '{containerName}' file not found: {modelPath}");
                return false;
            }
            var subGltf = new GltfImport(null, null, new DeskPetMaterialGenerator(_shaders, manifest.rendering?.shaderProfile));
            string fullPath = SafeFullPath(modelPath);
            bool ok = await subGltf.LoadFile(fullPath, ToFileUri(fullPath), CreateImportSettings(), ct);
            if (!ok || inst.IsDisposed)
            {
                subGltf.Dispose();
                Debug.LogWarning($"[GltfPackageLoader] Failed to load modular slot '{containerName}': {modelPath}");
                return false;
            }

            var container = new GameObject(containerName);
            container.transform.SetParent(parentBone, false);
            container.transform.localPosition = (posOffset != null && posOffset.Length == 3)
                ? new Vector3(posOffset[0], posOffset[1], posOffset[2])
                : Vector3.zero;
            container.transform.localRotation = (rotEuler != null && rotEuler.Length == 3)
                ? Quaternion.Euler(rotEuler[0], rotEuler[1], rotEuler[2])
                : Quaternion.identity;
            float sc = scale > 0.0001f ? scale : 1f;
            container.transform.localScale = Vector3.one * sc;

            bool instOk = await subGltf.InstantiateMainSceneAsync(container.transform, ct);
            if (!instOk || inst.IsDisposed)
            {
                UnityEngine.Object.Destroy(container);
                subGltf.Dispose();
                return false;
            }

            EnableOffscreenSkinnedMeshes(container);
            slot.Container = container;
            slot.Import = subGltf;

            if (bindNow)
            {
                MaterialBinder.ApplyHidePatterns(container, manifest);
                MaterialBinder.Apply(container, manifest, _shaders, inst);
                Renderer[] rs = container.GetComponentsInChildren<Renderer>(true);
                for (int i = 0; i < rs.Length; i++)
                {
                    if (rs[i] == null || rs[i].sharedMaterials == null) continue;
                    Material[] mats = rs[i].sharedMaterials;
                    for (int m = 0; m < mats.Length; m++)
                        if (mats[m] != null && !slot.LocalMaterials.Contains(mats[m]))
                            slot.LocalMaterials.Add(mats[m]);
                }
            }
            return true;
        }

        private async Task LoadAttachmentsAsync(
            GameObject root,
            string baseDir,
            PetManifest manifest,
            GltfLifetimeHolder holder,
            PetCharacterInstance inst,
            CancellationToken ct)
        {
            var attachments = manifest?.entry?.attachments;
            if (attachments == null || attachments.Count == 0) return;

            for (int i = 0; i < attachments.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                PetManifest.AttachmentEntry att = attachments[i];
                if (att == null || string.IsNullOrWhiteSpace(att.model)) continue;

                string attPath = Path.IsPathRooted(att.model) ? att.model : Path.Combine(baseDir, att.model);
                if (!File.Exists(attPath))
                {
                    Debug.LogWarning($"[GltfPackageLoader] Attachment '{att.id}' not found: {attPath}");
                    continue;
                }

                Transform parent = FindBoneByName(root.transform, att.attachBone) ?? root.transform;
                var container = new GameObject($"Attachment_{att.id}");
                container.transform.SetParent(parent, false);
                if (att.positionOffset != null && att.positionOffset.Length == 3)
                    container.transform.localPosition = new Vector3(att.positionOffset[0], att.positionOffset[1], att.positionOffset[2]);
                if (att.rotationEuler != null && att.rotationEuler.Length == 3)
                    container.transform.localRotation = Quaternion.Euler(att.rotationEuler[0], att.rotationEuler[1], att.rotationEuler[2]);
                float sc = att.scale > 0.0001f ? att.scale : 1f;
                container.transform.localScale = Vector3.one * sc;

                // 默认不可见的挂件（如未激活的专武）真正延迟到首次显示时再载入 GLB 与贴图，
                // 避免启动期为隐藏武器解码内嵌 2K PNG 与外部贴图浪费 ~30MB Working Set。
                if (att.visible)
                {
                    bool loadedAtt = await LoadAttachmentModelAsync(att, attPath, container, manifest, holder, inst, ct);
                    if (!loadedAtt)
                    {
                        UnityEngine.Object.Destroy(container);
                        continue;
                    }
                    inst.RegisterAttachment(att.id, container, true, att.showOnClips, null);
                }
                else
                {
                    PetManifest.AttachmentEntry capturedAtt = att;
                    string capturedPath = attPath;
                    inst.RegisterAttachment(
                        att.id,
                        container,
                        false,
                        att.showOnClips,
                        () => LoadAttachmentModelAsync(capturedAtt, capturedPath, container, manifest, holder, inst, CancellationToken.None));
                }
            }
        }

        private async Task<bool> LoadAttachmentModelAsync(
            PetManifest.AttachmentEntry att,
            string attPath,
            GameObject container,
            PetManifest manifest,
            GltfLifetimeHolder holder,
            PetCharacterInstance inst,
            CancellationToken ct)
        {
            if (inst == null || inst.IsDisposed || container == null || holder == null) return false;
            var attGltf = new GltfImport(null, null, new DeskPetMaterialGenerator(_shaders, manifest.rendering?.shaderProfile));
            string attFullPath = SafeFullPath(attPath);
            bool ok = await attGltf.LoadFile(attFullPath, ToFileUri(attFullPath), CreateImportSettings(), ct);
            if (!ok || inst.IsDisposed || container == null || holder == null)
            {
                attGltf.Dispose();
                if (!ok) Debug.LogWarning($"[GltfPackageLoader] Failed to load attachment '{att.id}': {attPath}");
                return false;
            }

            holder.Track(attGltf);
            bool prevActive = container.activeSelf;
            container.SetActive(true);
            bool instOk = await attGltf.InstantiateMainSceneAsync(container.transform, ct);
            if (!instOk || inst.IsDisposed || container == null)
            {
                return false;
            }

            SkinnedMeshRenderer[] attSmrs = container.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            for (int s = 0; s < attSmrs.Length; s++)
                if (attSmrs[s] != null) attSmrs[s].updateWhenOffscreen = true;

            MaterialBinder.Apply(container, manifest, _shaders, inst);
            if (!prevActive && !inst.IsAttachmentVisible(att.id))
                container.SetActive(false);
            return true;
        }

        private static Transform FindBoneByName(Transform root, string boneName)
        {
            if (root == null || string.IsNullOrWhiteSpace(boneName)) return null;
            Transform[] all = root.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] != null && string.Equals(all[i].name, boneName, StringComparison.OrdinalIgnoreCase))
                    return all[i];
            }
            return null;
        }

        // GFL2 skin packages may contain several replacement outfits and Dorm/Fight
        // variants in one GLB. Keep the first outfit tier and Fight state visible.
        private static void ApplyGfl2DefaultParts(SkinnedMeshRenderer[] renderers, PetManifest manifest)
        {
            if (!string.Equals(manifest?.game, "gfl2", StringComparison.OrdinalIgnoreCase)) return;
            // 若 manifest 已声明 hidePatterns，则完全由 manifest 驱动显隐，避免运行期硬编码重复介入
            var hidePatterns = manifest?.rendering?.meshRules?.hidePatterns;
            if (hidePatterns != null && hidePatterns.Count > 0) return;
            var tier = new System.Text.RegularExpressions.Regex(
                @"_p([123])_(head|cloth|coat|body|hip|hand|glass|foot|hair|ear|tail|wing)");
            var selected = new Dictionary<string, int>();
            bool hasFight = false;
            foreach (var smr in renderers)
            {
                string name = (smr.name + " " + (smr.sharedMesh != null ? smr.sharedMesh.name : "")).ToLowerInvariant();
                hasFight |= name.Contains("_fight");
                var match = tier.Match(name);
                if (!match.Success) continue;
                string slot = match.Groups[2].Value;
                int level = match.Groups[1].Value[0] - '0';
                if (!selected.TryGetValue(slot, out int old) || level < old)
                    selected[slot] = level;
            }
            foreach (var smr in renderers)
            {
                string name = (smr.name + " " + (smr.sharedMesh != null ? smr.sharedMesh.name : "")).ToLowerInvariant();
                var match = tier.Match(name);
                if (name.Contains("_vfx") || (hasFight && name.Contains("_dorm")) ||
                    (match.Success && selected[match.Groups[2].Value] != match.Groups[1].Value[0] - '0'))
                    smr.enabled = false;
            }
        }

        private static void ApplyTransform(GameObject root, PetManifest manifest)
        {
            if (root == null || manifest?.transform == null) return;
            float s = manifest.transform.scale > 0.0001f ? manifest.transform.scale : 1f;
            root.transform.localScale = Vector3.one * s;
            root.transform.localRotation = Quaternion.Euler(0f, manifest.transform.yawOffsetDeg, 0f);
        }

        /// <summary>
        /// 顶层刚性扶正：当 manifest.transform.fixBindPoseUpAxis 为 true 且角色首帧呈卧倒/侧躺姿态时，
        /// 整体旋转顶层 root 节点将身体与脸部逆绑定矩阵刚性同步扶正至 +Y，再按左/右肩方向朝向镜头。
        /// </summary>
        private static void ApplyBindPoseUpAxisFix(GameObject root, PetManifest manifest)
        {
            if (root == null || manifest?.transform == null || !manifest.transform.fixBindPoseUpAxis) return;

            Transform head = null, pelvis = null, shoulderL = null, shoulderR = null;
            Transform[] all = root.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < all.Length; i++)
            {
                Transform t = all[i];
                if (t == null) continue;
                string n = t.name;
                if (head == null && (string.Equals(n, "Head_M", StringComparison.OrdinalIgnoreCase) || string.Equals(n, "Head", StringComparison.OrdinalIgnoreCase)))
                    head = t;
                else if (pelvis == null && (string.Equals(n, "Root_M", StringComparison.OrdinalIgnoreCase) || string.Equals(n, "Hips", StringComparison.OrdinalIgnoreCase)))
                    pelvis = t;
                else if (shoulderL == null && (string.Equals(n, "Shoulder_L", StringComparison.OrdinalIgnoreCase) || string.Equals(n, "UpperArm_L", StringComparison.OrdinalIgnoreCase)))
                    shoulderL = t;
                else if (shoulderR == null && (string.Equals(n, "Shoulder_R", StringComparison.OrdinalIgnoreCase) || string.Equals(n, "UpperArm_R", StringComparison.OrdinalIgnoreCase)))
                    shoulderR = t;
            }

            if (head == null || pelvis == null) return;
            Vector3 upDir = head.position - pelvis.position;
            if (upDir.sqrMagnitude < 0.01f) return;
            upDir.Normalize();

            if (upDir.y < 0.85f)
            {
                Quaternion standQ = Quaternion.FromToRotation(upDir, Vector3.up);
                root.transform.rotation = standQ * root.transform.rotation;
            }

            // 根据左右肩连线与上向量叉乘自动朝向相机（-Z）
            if (shoulderL != null && shoulderR != null)
            {
                Vector3 leftToRight = shoulderR.position - shoulderL.position;
                leftToRight.y = 0f;
                if (leftToRight.sqrMagnitude > 1e-4f)
                {
                    // Unity 左手系：角色面向 -Z 时 leftToRight = R - L ≈ -X，Cross(-X, +Y) = (0, 0, -1) 即角色正面朝向
                    Vector3 faceFwd = Vector3.Cross(leftToRight.normalized, Vector3.up);
                    faceFwd.y = 0f;
                    if (faceFwd.sqrMagnitude > 1e-4f)
                    {
                        faceFwd.Normalize();
                        float yawErr = Vector3.SignedAngle(faceFwd, Vector3.back, Vector3.up);
                        if (Mathf.Abs(yawErr) > 15f)
                        {
                            root.transform.rotation = Quaternion.Euler(0f, yawErr, 0f) * root.transform.rotation;
                        }
                    }
                }
            }
        }

        /// <summary>
        /// 通用脸部离群守护：若个别皮肤（如威玛西娜 1106602 机甲高度脸、樱花 1106801 60m 偏移脸）
        /// 的 face_lod0 蒙皮后质心偏离 Head_M 超过 0.22m，则通过平移克隆网格的 bindposes
        /// 将脸部刚性复位至 Head_M 头骨处（不改动顶点与 BlendShape 增量）。
        /// </summary>
        private static void AlignDisplacedFaces(GameObject root, PetCharacterInstance inst)
        {
            if (root == null || inst == null) return;

            Transform headBone = null;
            Transform[] allT = root.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < allT.Length; i++)
            {
                if (allT[i] == null) continue;
                string n = allT[i].name;
                if (string.Equals(n, "Head_M", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(n, "Head", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(n, "Bip001 Head", StringComparison.OrdinalIgnoreCase))
                {
                    headBone = allT[i];
                    break;
                }
            }
            if (headBone == null) return;

            SkinnedMeshRenderer[] smrs = root.GetComponentsInChildren<SkinnedMeshRenderer>(false);
            Mesh bakeTemp = new Mesh();
            try
            {
                for (int i = 0; i < smrs.Length; i++)
                {
                    SkinnedMeshRenderer smr = smrs[i];
                    if (smr == null || !smr.enabled || smr.sharedMesh == null) continue;
                    string sname = (smr.name + " " + smr.sharedMesh.name).ToLowerInvariant();
                    if (!sname.Contains("face_lod0") && !sname.Contains("_face")) continue;

                    bakeTemp.Clear();
                    smr.BakeMesh(bakeTemp, true);
                    Vector3[] verts = bakeTemp.vertices;
                    if (verts == null || verts.Length == 0) continue;

                    Vector3 sum = Vector3.zero;
                    int cnt = 0;
                    int step = Mathf.Max(1, verts.Length / 128);
                    // BakeMesh(bakeTemp, true) 输出顶点已除以 smr.lossyScale，必须乘以完整 localToWorldMatrix 才能还原世界坐标
                    Matrix4x4 tr = smr.transform.localToWorldMatrix;
                    for (int v = 0; v < verts.Length; v += step)
                    {
                        Vector3 wp = tr.MultiplyPoint3x4(verts[v]);
                        if (float.IsFinite(wp.x) && float.IsFinite(wp.y) && float.IsFinite(wp.z))
                        {
                            sum += wp;
                            cnt++;
                        }
                    }
                    if (cnt == 0) continue;

                    Vector3 faceCenter = sum / cnt;
                    float dist = Vector3.Distance(faceCenter, headBone.position);
                    if (dist <= 0.40f) continue;

                    // 目标：贴合 Head_M 略偏上 3.5cm、略朝前（面向相机方向）2.5cm
                    Vector3 target = headBone.position + Vector3.up * 0.035f + root.transform.forward * 0.025f;
                    Vector3 deltaWorld = target - faceCenter;
                    Matrix4x4 shiftWorld = Matrix4x4.Translate(deltaWorld);

                    Transform[] bones = smr.bones;
                    Matrix4x4[] origBind = smr.sharedMesh.bindposes;
                    if (bones == null || origBind == null || bones.Length != origBind.Length) continue;

                    Mesh cloned = UnityEngine.Object.Instantiate(smr.sharedMesh);
                    cloned.name = smr.sharedMesh.name + "_Aligned";
                    inst.TrackAsset(cloned);

                    var newBind = new Matrix4x4[origBind.Length];
                    for (int b = 0; b < origBind.Length; b++)
                    {
                        Transform bone = bones[b];
                        if (bone != null)
                        {
                            newBind[b] = bone.worldToLocalMatrix * shiftWorld * bone.localToWorldMatrix * origBind[b];
                        }
                        else
                        {
                            newBind[b] = origBind[b];
                        }
                    }
                    cloned.bindposes = newBind;
                    cloned.RecalculateBounds();
                    smr.sharedMesh = cloned;
                    Debug.Log($"[GltfPackageLoader] AlignDisplacedFaces: '{smr.name}' dist={dist:F3}m shifted by {deltaWorld}");
                }
            }
            finally
            {
                UnityEngine.Object.Destroy(bakeTemp);
            }
        }

        /// <summary>
        /// glTFast 6.x 的 <see cref="ImportSettings.AnimationMethod"/> **必须**是 Legacy。
        /// <para>
        /// 实测结论（改动前请先读）：glTFast 在运行时用 <c>AnimationClip.SetCurve</c> 生成曲线，
        /// 而 Unity 只允许对 **legacy** 剪辑在运行时调用该 API。若设为 Mecanim，
        /// 打包版里所有剪辑都会是 <c>empty == true</c>（0 条曲线、length 退化为 1.000），
        /// 表现为"动画时间在走、模型纹丝不动"；而编辑器内由于允许非 legacy 剪辑 SetCurve，
        /// 一切正常 —— 典型的"编辑器能跑、打包必炸"。
        /// </para>
        /// <para>
        /// 代价：legacy 剪辑不能用于 <c>AnimationClipPlayable</c>，因此
        /// <see cref="DeskPet.Animation.PlayableAnimDriver"/> 用的是 legacy <c>Animation</c> 组件
        /// 而不是 PlayableGraph（该类名保留历史命名，勿据名改回 Playables）。
        /// </para>
        /// </summary>
        private static ImportSettings CreateImportSettings()
        {
            return new ImportSettings { AnimationMethod = GLTFast.AnimationMethod.Legacy };
        }

        /// <summary>统一取绝对路径，供 file URI 构造使用（相对路径直接 new Uri 会抛 UriFormatException）。</summary>
        private static string SafeFullPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return path;
            try { return Path.GetFullPath(path); }
            catch (Exception) { return path; }
        }

        /// <summary>
        /// 构造 glTF 资源解析用的 file URI（glTFast 用它推导外部 buffer / 贴图的 base URI）。
        /// 极端路径（含 '#'、'%' 等）构造成立失败时退回 null：.glb 为自包含文件，仍可正常加载。
        /// </summary>
        private static Uri ToFileUri(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath)) return null;
            try { return new Uri(fullPath); }
            catch (Exception ex)
            {
                Debug.LogWarning($"[GltfPackageLoader] Failed to build file URI for '{fullPath}': {ex.Message}");
                return null;
            }
        }
    }
}
