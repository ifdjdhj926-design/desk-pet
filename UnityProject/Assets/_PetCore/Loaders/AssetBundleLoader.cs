using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DeskPet.Animation;
using DeskPet.Physics;
using DeskPet.Rendering;
using UnityEngine;

namespace DeskPet.Loaders
{
    /// <summary>
    /// Unity AssetBundle 原生角色包加载器（T3.1）。
    /// 支持加载打包后的 .bundle / Prefab（如 VRChat / Unity 原生角色包），
    /// 并在切换/取消/出错时严格调用 AssetBundle.Unload(true) 防止显存泄漏。
    /// </summary>
    public sealed class AssetBundleLoader : ICharacterLoader
    {
        /// <summary>
        /// manifest.loader 的合法写法：
        /// docs/01-ARCHITECTURE-SPEC.md §4 + pet_manifest.schema.json + PetManifest.ValidLoaders 用 "bundle"；
        /// Tools/asset-compiler/cli.py 历史上校验的是 "assetbundle"。
        /// 两种都必须能路由到本加载器，否则 AssetBundle 角色在 PetCharacterManager.ResolveLoader 直接 no_loader。
        /// </summary>
        private static readonly string[] ManifestLoaderIds = { "assetbundle", "bundle" };

        /// <summary>日志/错误码里使用的实现名（保持既有可观测性口径）。</summary>
        public string LoaderType => "assetbundle";

        private static ShaderProfileRegistry _sharedRegistry;
        private readonly ShaderProfileRegistry _shaders;

        public AssetBundleLoader(ShaderProfileRegistry shaders = null)
        {
            // PetAppBootstrap 注册的是 new AssetBundleLoader()（未传 registry）。
            // 若 _shaders 为 null，MaterialBinder 不会执行，AssetBundle 内材质会保留原 shader
            // （URP/Lit 不在 Always Included，打包后 Shader.Find 为 null -> 品红），
            // 违反"统一兜底到 DeskPet/AnimeToon_UE"红线，因此这里补默认注册表。
            _shaders = shaders ?? (_sharedRegistry ?? (_sharedRegistry = new ShaderProfileRegistry()));
        }

        public bool CanLoad(CharacterLoadRequest req)
        {
            if (req == null) return false;
            if (req.ManifestOverride != null && IsBundleManifest(req.ManifestOverride.loader)) return true;

            if (!string.IsNullOrEmpty(req.CharacterDir))
            {
                PetManifest m = PetManifest.LoadFromDir(req.CharacterDir);
                if (m != null && IsBundleManifest(m.loader)) return true;
            }
            return false;
        }

        private static bool IsBundleManifest(string loader)
        {
            if (string.IsNullOrWhiteSpace(loader)) return false;
            string value = loader.Trim();
            for (int i = 0; i < ManifestLoaderIds.Length; i++)
            {
                if (string.Equals(value, ManifestLoaderIds[i], StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        public async Task<PetCharacterInstance> LoadAsync(CharacterLoadRequest req, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (req == null) throw new PetLoadException("bad_request", "character load request is null");

            string baseDir = req.CharacterDir ?? "";
            PetManifest manifest = req.ManifestOverride ?? PetManifest.LoadFromDir(baseDir, out _);
            if (manifest == null)
                throw new PetLoadException("manifest_invalid", "failed to load AssetBundle manifest");

            string bundleRel = manifest.entry?.bundleFile;
            if (string.IsNullOrWhiteSpace(bundleRel))
                throw new PetLoadException("manifest_invalid", "entry.bundleFile is required for assetbundle loader");

            string bundlePath = Path.IsPathRooted(bundleRel) ? bundleRel : Path.Combine(baseDir, bundleRel);
            if (!File.Exists(bundlePath))
                throw new PetLoadException("file_not_found", $"AssetBundle not found: {bundlePath}");

            // 所有权守卫：Unload(true) 只由它负责一次；成功时通过 Detach() 移交给 PetCharacterInstance。
            var lifetime = new BundleLifetime();

            PetCharacterInstance instance = null;
            GameObject createdRoot = null;
            try
            {
                AssetBundle bundle = await LoadBundleAsync(bundlePath, lifetime, ct);
                if (bundle == null)
                    throw new PetLoadException("assetbundle_load_failed", $"AssetBundle.LoadFromFileAsync returned null: {bundlePath}");

                ct.ThrowIfCancellationRequested();

                GameObject prefab = null;
                string prefabPath = manifest.entry?.prefabAssetPath;
                if (!string.IsNullOrWhiteSpace(prefabPath))
                {
                    prefab = await LoadAssetAsync<GameObject>(lifetime, prefabPath, ct);
                }

                if (prefab == null)
                {
                    // 回退：扫描 bundle 内首个 GameObject Prefab
                    string[] allNames = bundle.GetAllAssetNames();
                    for (int i = 0; i < allNames.Length; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (!allNames[i].EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)) continue;
                        prefab = await LoadAssetAsync<GameObject>(lifetime, allNames[i], ct);
                        if (prefab != null) break;
                    }
                }

                if (prefab == null)
                    throw new PetLoadException("assetbundle_prefab_missing",
                        $"No GameObject prefab found in AssetBundle '{bundlePath}' (prefabAssetPath='{prefabPath}')");

                ct.ThrowIfCancellationRequested();

                createdRoot = UnityEngine.Object.Instantiate(prefab);
                createdRoot.name = $"PetAB_{manifest.id}";

                SkinnedMeshRenderer[] smrs = createdRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                for (int i = 0; i < smrs.Length; i++)
                {
                    if (smrs[i] != null) smrs[i].updateWhenOffscreen = true;
                }

                if (manifest.transform != null)
                {
                    float s = manifest.transform.scale > 0.0001f ? manifest.transform.scale : 1f;
                    createdRoot.transform.localScale = Vector3.one * s;
                    createdRoot.transform.localRotation = Quaternion.Euler(0f, manifest.transform.yawOffsetDeg, 0f);
                }

                instance = new PetCharacterInstance(manifest.id, manifest, createdRoot);
                // 移交 bundle 所有权：此后 instance.Dispose() 负责 Unload(true)
                instance.TrackBundle(lifetime.Detach());

                MaterialBinder.Apply(createdRoot, manifest, _shaders, instance);

                var postFix = new PosePostFix(createdRoot, manifest);
                var animDriver = new PlayableAnimDriver(createdRoot, manifest, postFix);
                AnimationClip[] clips = bundle.LoadAllAssets<AnimationClip>();
                if (clips != null && clips.Length > 0)
                {
                    animDriver.AddClips(clips);
                    animDriver.PlayDefaultIdle();
                }

                instance.Animation = animDriver;
                var hybridExpression = new HybridExpressionDriver(createdRoot, manifest);
                instance.Expression = hybridExpression;
                instance.AutoBlink = AutoBlinkController.Create(createdRoot, manifest, hybridExpression);
                instance.Interaction = InteractionMotionController.Create(manifest, animDriver);
                instance.AutoSpring = AutoSpringBoneHook.TryAttach(createdRoot, manifest);
                instance.Physics = new CompositePhysicsRig(createdRoot, manifest, instance);
                return instance;
            }
            catch
            {
                // 取消 / 失败路径：销毁已实例化对象（含已 Track 的 Material/Texture），并确保 bundle 最终被 Unload(true)。
                if (instance != null)
                {
                    try
                    {
                        instance.Dispose();
                    }
                    catch (Exception disposeEx)
                    {
                        Debug.LogError($"[AssetBundleLoader] cleanup Dispose failed: {disposeEx}");
                    }
                }
                else if (createdRoot != null)
                {
                    UnityEngine.Object.Destroy(createdRoot);
                }

                lifetime.RequestUnload();
                throw;
            }
        }

        private static async Task<AssetBundle> LoadBundleAsync(string path, BundleLifetime lifetime, CancellationToken ct)
        {
            // Unity 6000.0.8f1 只有 3 个重载：LoadFromFileAsync(string) / (string,uint crc) / (string,uint crc,ulong offset)，
            // 不存在 createInfo 参数重载。
            AssetBundleCreateRequest request = AssetBundle.LoadFromFileAsync(path);
            if (request == null) return null;

            var tcs = new TaskCompletionSource<AssetBundle>(TaskCreationOptions.RunContinuationsAsynchronously);
            int completed = 0;
            Action<AsyncOperation> onCompleted = op =>
            {
                if (Interlocked.Exchange(ref completed, 1) != 0) return;

                AssetBundleCreateRequest createRequest = op as AssetBundleCreateRequest;
                AssetBundle loaded = createRequest != null ? createRequest.assetBundle : null;
                // 取消后请求仍在后台跑：由 lifetime 在完成时立即 Unload(true)，避免 bundle 悬挂泄漏。
                lifetime.Attach(loaded);
                tcs.TrySetResult(loaded);
            };

            request.completed += onCompleted;
            if (request.isDone) onCompleted(request);

            try
            {
                using (ct.Register(() => tcs.TrySetCanceled(ct)))
                {
                    return await tcs.Task;
                }
            }
            catch (OperationCanceledException)
            {
                lifetime.RequestUnload();
                throw;
            }
        }

        private static async Task<T> LoadAssetAsync<T>(BundleLifetime lifetime, string assetName, CancellationToken ct)
            where T : UnityEngine.Object
        {
            AssetBundle bundle = lifetime.Bundle;
            if (bundle == null) return null;

            lifetime.BeginRequest();
            AssetBundleRequest request = bundle.LoadAssetAsync<T>(assetName);
            if (request == null)
            {
                lifetime.EndRequest();
                return null;
            }

            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            int completed = 0;
            Action<AsyncOperation> onCompleted = op =>
            {
                if (Interlocked.Exchange(ref completed, 1) != 0) return;

                AssetBundleRequest assetRequest = op as AssetBundleRequest;
                tcs.TrySetResult(assetRequest != null ? assetRequest.asset as T : null);
                // 必须等这个异步请求真正结束，bundle 才允许 Unload（否则会拆掉还在读的 bundle）
                lifetime.EndRequest();
            };

            request.completed += onCompleted;
            if (request.isDone) onCompleted(request);

            try
            {
                using (ct.Register(() => tcs.TrySetCanceled(ct)))
                {
                    return await tcs.Task;
                }
            }
            catch (OperationCanceledException)
            {
                lifetime.RequestUnload();
                throw;
            }
        }

        /// <summary>
        /// AssetBundle 生命周期守卫：保证「取消 / 加载失败 / 成功移交」三条路径上 Unload(true) 恰好一次，
        /// 且绝不在仍有 AssetBundleRequest 在飞时卸载（Unity 不允许拆掉正在被异步请求读取的 bundle）。
        /// </summary>
        private sealed class BundleLifetime
        {
            private AssetBundle _bundle;
            private int _pendingRequests;
            private bool _unloadRequested;
            private bool _released;

            public AssetBundle Bundle => _bundle;

            public void Attach(AssetBundle bundle)
            {
                _bundle = bundle;
                TryUnload();
            }

            public void BeginRequest()
            {
                _pendingRequests++;
            }

            public void EndRequest()
            {
                if (_pendingRequests > 0) _pendingRequests--;
                TryUnload();
            }

            public void RequestUnload()
            {
                _unloadRequested = true;
                TryUnload();
            }

            /// <summary>成功移交所有权给 PetCharacterInstance；本守卫此后不再负责卸载。</summary>
            public AssetBundle Detach()
            {
                AssetBundle bundle = _bundle;
                _bundle = null;
                _unloadRequested = false;
                _released = true;
                return bundle;
            }

            private void TryUnload()
            {
                if (_released || !_unloadRequested || _pendingRequests > 0 || _bundle == null) return;

                _released = true;
                AssetBundle bundle = _bundle;
                _bundle = null;
                try
                {
                    bundle.Unload(true);
                }
                catch (Exception ex)
                {
                    Debug.LogError($"[AssetBundleLoader] AssetBundle.Unload(true) failed: {ex}");
                }
            }
        }
    }
}
