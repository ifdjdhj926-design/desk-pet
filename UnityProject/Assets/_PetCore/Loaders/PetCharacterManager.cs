using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DeskPet.Bootstrap;
using DeskPet.Rendering;
using UnityEngine;
using UnityEngine.Profiling;

namespace DeskPet.Loaders
{
    /// <summary>角色目录扫描结果（供托盘菜单与 /character/load 使用）。</summary>
    [Serializable]
    public sealed class CharacterSummary
    {
        public string id;
        public string displayName;
        public string game;
        public string loader;
        public string directory;
        public string manifestPath;
        public bool hidden;
        public int sortOrder;
    }

    /// <summary>一次加载/卸载的内存快照，供 memory_staircase.py 门禁对比基线。</summary>
    [Serializable]
    public sealed class CharacterMemoryStats
    {
        public string characterId;
        public int ownedAssets;
        public int ownedBuffers;
        public long managedMb;
        public long totalAllocatedMb;
        public long graphicsDriverMb;
    }

    /// <summary>
    /// T1.1 角色生命周期管理器：扫描 UserData/Characters/ → 按 manifest.loader 路由到对应
    /// ICharacterLoader → 切换前严格 Dispose 旧实例并等待 UnloadUnusedAssets 完成 → 自适应相机。
    /// </summary>
    public sealed class PetCharacterManager : MonoBehaviour
    {
        public PetCharacterInstance Current { get; private set; }
        private bool _userPaused;
        private bool _fullscreenPaused;
        public bool IsPaused => _userPaused || _fullscreenPaused;
        public bool IsUserPaused => _userPaused;
        public bool IsFullscreenPaused => _fullscreenPaused;
        public bool IsBusy { get; private set; }
        public string LastError { get; private set; }
        public IReadOnlyList<CharacterSummary> Catalog => _catalog;
        public CharacterMemoryStats LastUnloadStats { get; private set; }
        public CharacterMemoryStats LastLoadStats { get; private set; }
        /// <summary>每次目录重扫递增，供选角聚合层判断缓存是否失效。</summary>
        public int CatalogRevision { get; private set; }
        /// <summary>真实加载成功后触发（托盘 / HTTP / 启动默认角色共用），用于记录最近使用。</summary>
        public event Action<PetCharacterInstance> CharacterLoaded;

        /// <summary>最近一次 Resources.UnloadUnusedAssets()，门禁脚本可观察其状态。</summary>
        public AsyncOperation LastUnloadOperation { get; private set; }

        public string CharactersRoot =>
            _config == null || string.IsNullOrEmpty(_config.UserDataDir)
                ? string.Empty
                : Path.Combine(_config.UserDataDir, "Characters");

        private readonly List<CharacterSummary> _catalog = new List<CharacterSummary>();
        private readonly List<ICharacterLoader> _loaders = new List<ICharacterLoader>();
        private readonly SemaphoreSlim _loadGate = new SemaphoreSlim(1, 1);

        private AppConfig _config;
        private ShaderProfileRegistry _shaders;
        private CameraFitter _cameraFitter;
        private string _lastCameraClip = string.Empty;
        // P0-fix：Face SDF 光照轴改绑 Head_M 骨朝向（每帧写 shader 全局；无 Head_M 的模型回退 root 轴）
        private Transform _faceSdfHeadBone;
        private CancellationTokenSource _loadCts;
        private bool _isDestroyed;

        public void Initialize(AppConfig config, ShaderProfileRegistry shaders, CameraFitter cameraFitter)
        {
            _config = config;
            _shaders = shaders;
            _cameraFitter = cameraFitter;
            RefreshCatalog();
        }

        public void RegisterLoader(ICharacterLoader loader)
        {
            if (loader == null) return;
            _loaders.Add(loader);
        }

        // ------------------------------------------------------------ catalog

        public IReadOnlyList<CharacterSummary> RefreshCatalog()
        {
            _catalog.Clear();
            CatalogRevision++;

            string root = CharactersRoot;
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
            {
                Debug.LogWarning($"[PetCharacterManager] Characters root not found: {root}");
                return _catalog;
            }

            foreach (string manifestPath in Directory.EnumerateFiles(root, PetManifest.ManifestFileName, SearchOption.AllDirectories))
            {
                string directory = Path.GetDirectoryName(manifestPath);
                PetManifest manifest = PetManifest.LoadFromDir(directory, out string error);

                if (manifest == null)
                {
                    Debug.LogWarning($"[PetCharacterManager] Skip unreadable manifest {manifestPath}: {error}");
                    continue;
                }

                if (!manifest.Validate(out List<string> errors, out List<string> warnings))
                {
                    Debug.LogWarning($"[PetCharacterManager] Manifest contract violation {manifestPath}: {string.Join("; ", errors)}");
                    continue;
                }

                if (warnings.Count > 0)
                    Debug.LogWarning($"[PetCharacterManager] Manifest warnings {manifestPath}: {string.Join("; ", warnings)}");

                _catalog.Add(new CharacterSummary
                {
                    id = manifest.id,
                    displayName = string.IsNullOrEmpty(manifest.displayName) ? manifest.id : manifest.displayName,
                    game = manifest.game,
                    loader = manifest.loader,
                    directory = directory,
                    manifestPath = manifestPath,
                    hidden = manifest.hidden,
                    sortOrder = manifest.sortOrder,
                });
            }

            _catalog.Sort((a, b) =>
            {
                int cmp = a.sortOrder.CompareTo(b.sortOrder);
                return cmp != 0 ? cmp : string.CompareOrdinal(a.id, b.id);
            });
            Debug.Log($"[PetCharacterManager] Catalog refreshed: {_catalog.Count} character(s) under {root}");
            return _catalog;
        }

        public bool TryGetSummary(string characterId, out CharacterSummary summary)
        {
            summary = null;
            if (string.IsNullOrEmpty(characterId)) return false;

            for (int i = 0; i < _catalog.Count; i++)
            {
                if (string.Equals(_catalog[i].id, characterId, StringComparison.OrdinalIgnoreCase))
                {
                    summary = _catalog[i];
                    return true;
                }
            }

            return false;
        }

        // ------------------------------------------------------------ loading

        public async Task<PetCharacterInstance> LoadByIdAsync(string characterId, bool forceReload = false)
        {
            if (string.IsNullOrWhiteSpace(characterId))
                throw new PetLoadException("bad_request", "character id is required");

            if (!forceReload && Current != null && !Current.IsDisposed &&
                string.Equals(Current.Id, characterId, StringComparison.OrdinalIgnoreCase))
                return Current;

            if (!TryGetSummary(characterId, out CharacterSummary summary))
            {
                RefreshCatalog();
                TryGetSummary(characterId, out summary);
            }

            if (summary == null)
                throw new PetLoadException("character_not_found",
                    $"character '{characterId}' not found under {CharactersRoot}");

            PetManifest manifest = PetManifest.LoadFromDir(summary.directory, out string error);
            if (manifest == null)
                throw new PetLoadException("manifest_invalid", $"failed to read manifest for '{characterId}': {error}");

            return await LoadRequestAsync(new CharacterLoadRequest
            {
                CharacterDir = summary.directory,
                ManifestOverride = manifest,
            });
        }

        public async Task<PetCharacterInstance> LoadRequestAsync(CharacterLoadRequest req)
        {
            if (req == null) throw new PetLoadException("bad_request", "load request is null");
            if (_isDestroyed || this == null) throw new OperationCanceledException("PetCharacterManager destroyed");

            await _loadGate.WaitAsync();
            try
            {
                if (_isDestroyed || this == null)
                    throw new OperationCanceledException("PetCharacterManager destroyed");

                IsBusy = true;
                LastError = null;

                _loadCts?.Cancel();
                _loadCts?.Dispose();
                _loadCts = new CancellationTokenSource();
                CancellationToken token = _loadCts.Token;

                ICharacterLoader loader = ResolveLoader(req);

                // 严格生命周期：先完整释放旧实例并等待 UnloadUnusedAssets 完成，再加载新实例（修复 B2）
                await UnloadCurrentAsync(token);

                if (_isDestroyed || this == null)
                    throw new OperationCanceledException("PetCharacterManager destroyed");

                PetCharacterInstance instance;
                try
                {
                    instance = await loader.LoadAsync(req, token);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (PetLoadException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                    Debug.LogError($"[PetCharacterManager] load exception ({loader.LoaderType}):\n{ex}");
                    throw new PetLoadException("load_failed", $"[{loader.LoaderType}] {ex.Message}", ex);
                }

                // 防止 domain reload / 场景卸载后悬挂恢复执行导致实例泄漏（修复 B1）
                if (_isDestroyed || this == null)
                {
                    instance?.Dispose();
                    throw new OperationCanceledException("PetCharacterManager destroyed during load");
                }

                if (instance == null)
                    throw new PetLoadException("load_failed", $"[{loader.LoaderType}] loader returned a null instance");

                Current = instance;
                if (_physicsFrozen) Current.Animation?.SetFrozen(true);
                if (IsPaused) Current.Animation?.SetPaused(true);
                LastLoadStats = CaptureStats(instance);
                _cameraFitter?.FitToInstance(instance);
                _lastCameraClip = instance.Animation?.CurrentClip ?? string.Empty;
                _cameraFitter?.ApplyActionMargin(_lastCameraClip);

                _faceSdfHeadBone = FindFaceSdfHeadBone(instance.Root, instance.Manifest?.game);

                Debug.Log($"[PetCharacterManager] Loaded '{instance.Id}' via '{loader.LoaderType}' " +
                          $"(assets={instance.OwnedAssetCount}, buffers={instance.OwnedBufferCount}, " +
                          $"total={LastLoadStats.totalAllocatedMb}MB, gfx={LastLoadStats.graphicsDriverMb}MB)");
                try { CharacterLoaded?.Invoke(instance); }
                catch (Exception ex) { Debug.LogWarning($"[PetCharacterManager] CharacterLoaded listener failed: {ex.Message}"); }
                return instance;
            }
            finally
            {
                IsBusy = false;
                try { _loadGate.Release(); } catch (ObjectDisposedException) { }
            }
        }

        private ICharacterLoader ResolveLoader(CharacterLoadRequest req)
        {
            for (int i = 0; i < _loaders.Count; i++)
            {
                ICharacterLoader loader = _loaders[i];
                bool canLoad;
                try
                {
                    canLoad = loader.CanLoad(req);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[PetCharacterManager] {loader.LoaderType}.CanLoad threw: {ex.Message}");
                    continue;
                }

                if (canLoad) return loader;
            }

            string target = req.CharacterDir ?? req.DirectFilePath ?? "(null)";
            throw new PetLoadException("no_loader", $"no ICharacterLoader matched request: {target}");
        }

        public void UnloadCurrent()
        {
            PetCharacterInstance previous = Current;
            if (previous == null) return;

            Current = null;
            _faceSdfHeadBone = null;
            Shader.SetGlobalVector("_FaceHeadFwdWS", Vector4.zero);
            Shader.SetGlobalVector("_FaceHeadRightWS", Vector4.zero);
            Shader.SetGlobalVector("_FaceHeadPosWS", Vector4.zero);
            Shader.SetGlobalVector("_FaceHeadUpWS", Vector4.zero);
            LastUnloadStats = CaptureStats(previous);

            try
            {
                previous.Dispose();
            }
            catch (Exception ex)
            {
                Debug.LogError($"[PetCharacterManager] Dispose failed for '{previous.Id}': {ex}");
            }

            LastUnloadOperation = Resources.UnloadUnusedAssets();

            Debug.Log($"[PetCharacterManager] Unloaded '{previous.Id}' " +
                      $"(assets={LastUnloadStats.ownedAssets}, buffers={LastUnloadStats.ownedBuffers}, " +
                      $"total={LastUnloadStats.totalAllocatedMb}MB, gfx={LastUnloadStats.graphicsDriverMb}MB)");
        }

        private async Task UnloadCurrentAsync(CancellationToken ct)
        {
            UnloadCurrent();

            AsyncOperation op = LastUnloadOperation;
            if (op == null || op.isDone) return;

            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            op.completed += _ => tcs.TrySetResult(true);
            if (op.isDone) tcs.TrySetResult(true);

            using (ct.Register(() => tcs.TrySetCanceled(ct)))
            {
                await tcs.Task;
            }
        }

        public void SetPaused(bool paused)
        {
            _userPaused = paused;
            Current?.Animation?.SetPaused(IsPaused);
        }

        public void SetFullscreenPaused(bool paused)
        {
            _fullscreenPaused = paused;
            Current?.Animation?.SetPaused(IsPaused);
        }

        private CharacterMemoryStats CaptureStats(PetCharacterInstance instance)
        {
            return new CharacterMemoryStats
            {
                characterId = instance?.Id ?? string.Empty,
                ownedAssets = instance?.OwnedAssetCount ?? 0,
                ownedBuffers = instance?.OwnedBufferCount ?? 0,
                managedMb = GC.GetTotalMemory(false) / (1024 * 1024),
                totalAllocatedMb = Profiler.GetTotalAllocatedMemoryLong() / (1024 * 1024),
                graphicsDriverMb = Profiler.GetAllocatedMemoryForGraphicsDriver() / (1024 * 1024),
            };
        }

        // ------------------------------------------------------------ ticking

        private void Update()
        {
            if (Current == null) return;
            // Always refresh head globals even while paused so seeked/paused captures see exact head pose.
            UpdateFaceSdfAxes();
            if (IsPaused) return;
            string cameraClip = Current.Animation?.CurrentClip ?? string.Empty;
            if (!string.Equals(cameraClip, _lastCameraClip, StringComparison.Ordinal))
            {
                _lastCameraClip = cameraClip;
                _cameraFitter?.ApplyActionMargin(cameraClip);
                // P6-fix3：切到新的非 Idle 互动动作时，释放一次性手动表情预设覆盖，让该动作的表情轨重新生效
                if (Current.Expression is DeskPet.Animation.HybridExpressionDriver actionFacial
                    && cameraClip.IndexOf("idle", StringComparison.OrdinalIgnoreCase) < 0)
                    actionFacial.ReleasePresetOverride();
            }

            float dt = Time.deltaTime;
            Current.Animation?.Tick(dt);
            Current.SyncAttachmentsForClip(Current.Animation?.CurrentClip);
            // P6-fix2：动作自带 BlendShape 表情轨（anim_expressions.json）→ 驱动脸部（自动眨眼在行动作中避让）
            if (Current.Expression is DeskPet.Animation.HybridExpressionDriver facialDriver)
                facialDriver.ApplyClipTrack(Current.Animation?.CurrentClip, Current.Animation?.CurrentTime ?? 0f);
            Current.Expression?.Tick(dt);
            Current.AutoBlink?.Tick(dt);   // v21: 非 GFL2 通用自动眨眼（在 Expression.Tick 之后做 max 叠加）
        }

        private static Transform FindFaceSdfHeadBone(GameObject root, string game = null)
        {
            if (root == null) return null;
            Transform[] all = root.GetComponentsInChildren<Transform>(true);
            // v22.10 Endfield: Bip001_Head has 3ds Max Biped axes (X=Up, Y=Fwd, Z=Side), whereas child
            // Head_Local has exact anatomical axes (X=Right, Y=Up, Z=Fwd). Scoped strictly to Endfield.
            if (string.Equals(game, "endfield", StringComparison.OrdinalIgnoreCase))
            {
                for (int i = 0; i < all.Length; i++)
                {
                    if (all[i] != null && string.Equals(all[i].name, "Head_Local", StringComparison.OrdinalIgnoreCase))
                        return all[i];
                }
            }
            string[] preferred = { "Head_M", "Head", "Bip001 Head", "Bip001Head", "Bip001_Head", "J_Bip_C_Head" };
            for (int p = 0; p < preferred.Length; p++)
            {
                for (int i = 0; i < all.Length; i++)
                {
                    if (all[i] != null && string.Equals(all[i].name, preferred[p], StringComparison.OrdinalIgnoreCase))
                        return all[i];
                }
            }
            return null;
        }

        private void UpdateFaceSdfAxes()
        {
            Transform head = _faceSdfHeadBone;
            if (head == null)
            {
                Shader.SetGlobalVector("_FaceHeadFwdWS", Vector4.zero);
                Shader.SetGlobalVector("_FaceHeadRightWS", Vector4.zero);
                Shader.SetGlobalVector("_FaceHeadPosWS", Vector4.zero);
                Shader.SetGlobalVector("_FaceHeadUpWS", Vector4.zero);
                return;
            }
            Vector3 fwd = head.forward;
            Vector3 right = head.right;
            Vector3 headPos = head.position;
            // Rig-independent anatomical head-up axis (works on Bip001, Maya, Blender, Humanoid rigs).
            Vector3 headUp = Vector3.up;
            bool isWuWa = string.Equals(Current?.Manifest?.game, "wuwa", StringComparison.OrdinalIgnoreCase);
            if (isWuWa)
            {
                // v22.11 WuWa: Bip001Head / Bip001 Head has 3ds Max Biped axes (local +X=Down/-Up after glTFast X-mirror,
                // local +Z=Backward). Derive exact anatomical Up/Forward/Right strictly for game == "wuwa".
                Vector3 candUp = -head.right;
                if (candUp.y < 0f) candUp = -candUp;
                headUp = candUp.sqrMagnitude > 1e-5f ? candUp.normalized : Vector3.up;
                Vector3 candFwd = -head.forward;
                // Orthogonalize forward against headUp and derive left-handed Unity right = Cross(Up, Fwd).
                candFwd = candFwd - headUp * Vector3.Dot(candFwd, headUp);
                fwd = candFwd.sqrMagnitude > 1e-5f ? candFwd.normalized : -head.forward;
                right = Vector3.Cross(headUp, fwd).normalized;
                // 'Bip001 Head' helper sits 5 cm below geometric face center; offset along headUp for face sphere shading.
                if (string.Equals(head.name, "Bip001 Head", StringComparison.OrdinalIgnoreCase))
                {
                    headPos += headUp * 0.05f;
                }
            }
            else if (string.Equals(head.name, "Head_Local", StringComparison.OrdinalIgnoreCase))
            {
                headUp = head.up;
            }
            else if (head.parent != null)
            {
                Vector3 neckToHead = headPos - head.parent.position;
                if (neckToHead.sqrMagnitude > 1e-5f)
                {
                    Vector3 cand = neckToHead.normalized;
                    if (cand.y > 0.25f) headUp = cand;
                }
            }
            Shader.SetGlobalVector("_FaceHeadFwdWS", new Vector4(fwd.x, fwd.y, fwd.z, 0f));
            Shader.SetGlobalVector("_FaceHeadRightWS", new Vector4(right.x, right.y, right.z, 0f));
            Shader.SetGlobalVector("_FaceHeadPosWS", new Vector4(headPos.x, headPos.y, headPos.z, 1f));
            Shader.SetGlobalVector("_FaceHeadUpWS", new Vector4(headUp.x, headUp.y, headUp.z, 0f));
        }

        /// <summary>
        /// 冻结物理自动步进。QA 需要可复现的 A/B 对比时先打开它，
        /// 再用 <see cref="StepPhysicsDeterministic"/> 以固定步长推进，避免墙钟时间导致两次截图姿势不同。
        /// </summary>
        private bool _physicsFrozen;

        public bool PhysicsFrozen
        {
            get => _physicsFrozen;
            set
            {
                if (_physicsFrozen == value) return;
                _physicsFrozen = value;
                Current?.Animation?.SetFrozen(value);
            }
        }

        /// <summary>以固定步长推进物理 N 步（仅在 <see cref="PhysicsFrozen"/> 下用于确定性 QA）。</summary>
        public int StepPhysicsDeterministic(int steps, float fixedDeltaTime)
        {
            if (!PhysicsFrozen || Current?.Physics == null || steps <= 0 || fixedDeltaTime <= 0f) return 0;
            int done = 0;
            for (int i = 0; i < steps; i++)
            {
                Current.Physics?.Step(fixedDeltaTime);
                done++;
            }
            return done;
        }

        private void LateUpdate()
        {
            if (IsPaused || PhysicsFrozen || Current == null) return;
            Current.Physics?.Step(Time.deltaTime);
        }

        private void OnDestroy()
        {
            _isDestroyed = true;
            _loadCts?.Cancel();
            _loadCts?.Dispose();
            _loadCts = null;
            UnloadCurrent();
            _loadGate.Dispose();
        }
    }
}
