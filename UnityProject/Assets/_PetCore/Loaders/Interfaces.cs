using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DeskPet.Animation;
using DeskPet.Physics;
using UnityEngine;

namespace DeskPet.Loaders
{
    /// <summary>
    /// 带稳定错误码的加载异常。ControlServer 会把它转成
    /// { "ok": false, "error": "...", "code": "..." }（01-ARCHITECTURE-SPEC.md §5.6）。
    /// </summary>
    public sealed class PetLoadException : Exception
    {
        public string Code { get; }

        public PetLoadException(string code, string message, Exception inner = null) : base(message, inner)
        {
            Code = string.IsNullOrEmpty(code) ? "load_failed" : code;
        }
    }

    public sealed class CharacterLoadRequest
    {
        public string CharacterDir;
        public string DirectFilePath;
        public PetManifest ManifestOverride;
    }

    public interface ICharacterLoader
    {
        string LoaderType { get; }
        bool CanLoad(CharacterLoadRequest req);
        Task<PetCharacterInstance> LoadAsync(CharacterLoadRequest req, CancellationToken ct);
    }

    public interface IAnimationDriver : IDisposable
    {
        IReadOnlyList<string> ClipNames { get; }
        string CurrentClip { get; }
        float CurrentTime { get; }
        void Play(string clipName, bool loop, float fadeSec = 0.2f);
        void SeekTime(float timeSec);
        void SetPaused(bool paused);
        void SetFrozen(bool frozen);
        void Tick(float deltaTime);
    }

    public interface IExpressionDriver : IDisposable
    {
        void SetPreset(string presetName, float weight = 1f);
        void SetBlendShape(string shapeName, float weight);
        void Tick(float deltaTime);
    }

    public interface IPhysicsRig : IDisposable
    {
        int ColliderCount { get; }
        int SpringChainCount { get; }
        int SpringClaimOverlap { get; }
        int SpringClaimSkipCount { get; }
        int ClothParticleCount { get; }
        int ClothMaterialCompatibilityFailures { get; }
        int ClothCollisionHits { get; }
        float LastClothStepMs { get; }
        float LastSpringStepMs { get; }
        void SetClothEnabled(bool enabled);
        void ResetSpringState();
        void Step(float deltaTime);
    }

    /// <summary>
    /// 一次角色加载的完整产物。严格持有所有动态资产，Dispose() 必须释放
    /// PlayableGraph / ComputeBuffer / Material / Texture2D / Mesh / GameObject / AssetBundle
    /// （01-ARCHITECTURE-SPEC.md §5.2 显存回收契约）。
    /// </summary>
    public sealed class PetCharacterInstance : IDisposable
    {
        public string Id { get; }
        public PetManifest Manifest { get; }
        public GameObject Root { get; }
        public IAnimationDriver Animation { get; set; }
        public IExpressionDriver Expression { get; set; }
        public IPhysicsRig Physics { get; set; }
        /// <summary>v21: 非 GFL2 通用自动眨眼控制器（null = 无 shape 或 GFL2 走既有 Hybrid 眨眼）。</summary>
        public AutoBlinkController AutoBlink { get; set; }
        /// <summary>v21: 点击互动动作轮换控制器（null = 未创建）。</summary>
        public InteractionMotionController Interaction { get; set; }
        /// <summary>v21: 自动 SpringBone 挂载钩子（仅记录，显式 springChains 时为跳过态）。</summary>
        public AutoSpringBoneHook AutoSpring { get; set; }

        public bool IsDisposed => _disposed;
        public int OwnedAssetCount => _ownedAssets.Count;
        public int OwnedBufferCount => _ownedBuffers.Count;
        public bool HasBundle => _ownedBundle != null;
        public int AttachmentCount => _attachments.Count;

        private sealed class AttachmentState
        {
            public GameObject Obj;
            public bool DefaultVisible;
            public bool DesiredVisible;
            public HashSet<string> ShowOnClips;
            public Func<Task> LazyLoader;
            public Task LoadTask;
        }

        private sealed class PartGroupRuntime
        {
            public PetManifest.PartGroupEntry Spec;
            public string ActiveOptionId;
            public bool HasMaterialOverrides;
            public readonly List<Renderer> AllGroupRenderers = new List<Renderer>();
            public readonly HashSet<Renderer> AllGroupSet = new HashSet<Renderer>();
            public readonly Dictionary<string, List<Renderer>> OptionRenderers =
                new Dictionary<string, List<Renderer>>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, HashSet<Renderer>> OptionRendererSets =
                new Dictionary<string, HashSet<Renderer>>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, Dictionary<string, PetManifest.MaterialOverride>> OptionMaterialOverrides =
                new Dictionary<string, Dictionary<string, PetManifest.MaterialOverride>>(StringComparer.OrdinalIgnoreCase);
        }

        private readonly List<UnityEngine.Object> _ownedAssets = new List<UnityEngine.Object>();
        private readonly List<ComputeBuffer> _ownedBuffers = new List<ComputeBuffer>();
        private readonly Dictionary<string, AttachmentState> _attachments =
            new Dictionary<string, AttachmentState>(StringComparer.OrdinalIgnoreCase);
        private readonly List<PartGroupRuntime> _partGroups = new List<PartGroupRuntime>();
        private readonly Dictionary<string, PartGroupRuntime> _partGroupById =
            new Dictionary<string, PartGroupRuntime>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<Renderer> _boundRenderers = new HashSet<Renderer>();
        private readonly Dictionary<string, Texture2D> _sharedTextureCache =
            new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        private Action<IReadOnlyList<Renderer>> _partGroupLazyBinder;
        private Action _partMaterialStateApplier;
        private string _lastSyncedClip;
        private string _lastPoseSyncedClip;
        private bool _autoDormPoseActive;
        private string _preAutoDormPoseOption;

        public bool IsRendererBound(Renderer r) => r != null && _boundRenderers.Contains(r);
        public void MarkRendererBound(Renderer r) { if (r != null) _boundRenderers.Add(r); }
        public void UnmarkSubtreeRenderers(GameObject subtree)
        {
            if (subtree == null) return;
            Renderer[] rs = subtree.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < rs.Length; i++)
            {
                if (rs[i] != null) _boundRenderers.Remove(rs[i]);
            }
        }
        public Dictionary<string, Texture2D> SharedTextureCache => _sharedTextureCache;

        // ---- v22.15 Modular Dress-Up (SCSP Head/Hair/Accessory hot-swap with strict zero-leak cleanup) ----
        public sealed class ModularAccessoryRuntimeState
        {
            public string id = "";
            public string slot = "";
            public string label = "";
            public bool visible;
        }

        private Func<string, Task<bool>> _modularHairSwapper;
        private Func<string, bool, Task<bool>> _modularAccessorySetter;
        private Func<List<ModularAccessoryRuntimeState>> _modularAccessoryReader;
        private string _activeModularHairId = "";
        private readonly List<IDisposable> _ownedDisposables = new List<IDisposable>();

        public bool HasModularParts => Manifest?.entry?.modularParts != null && Manifest.entry.modularParts.HasAnyPart;
        public string ActiveModularHairId => _activeModularHairId;

        public void TrackDisposable(IDisposable d)
        {
            if (d != null && !_ownedDisposables.Contains(d)) _ownedDisposables.Add(d);
        }

        public void UntrackAndDisposeAsset(UnityEngine.Object asset)
        {
            if (asset == null) return;
            _ownedAssets.Remove(asset);
            UnityEngine.Object.Destroy(asset);
        }

        public void ConfigureModularControllers(
            string activeHairId,
            Func<string, Task<bool>> hairSwapper,
            Func<string, bool, Task<bool>> accessorySetter,
            Func<List<ModularAccessoryRuntimeState>> accessoryReader)
        {
            _activeModularHairId = activeHairId ?? "";
            _modularHairSwapper = hairSwapper;
            _modularAccessorySetter = accessorySetter;
            _modularAccessoryReader = accessoryReader;
        }

        public void SetActiveModularHairIdInternal(string hairId)
        {
            _activeModularHairId = hairId ?? "";
        }

        public List<ModularAccessoryRuntimeState> GetModularAccessoryStates()
        {
            return _modularAccessoryReader != null ? _modularAccessoryReader() : new List<ModularAccessoryRuntimeState>();
        }

        public async Task<bool> SwapModularHairAsync(string hairId)
        {
            if (_disposed || _modularHairSwapper == null || string.IsNullOrWhiteSpace(hairId)) return false;
            return await _modularHairSwapper(hairId.Trim());
        }

        public async Task<bool> SetModularAccessoryAsync(string accessoryId, bool visible)
        {
            if (_disposed || _modularAccessorySetter == null || string.IsNullOrWhiteSpace(accessoryId)) return false;
            return await _modularAccessorySetter(accessoryId.Trim(), visible);
        }
        private AssetBundle _ownedBundle;
        private bool _disposed;

        public IReadOnlyList<PetManifest.PartGroupEntry> PartGroups =>
            Manifest?.rendering?.partGroups ?? (IReadOnlyList<PetManifest.PartGroupEntry>)Array.Empty<PetManifest.PartGroupEntry>();

        /// <summary>
        /// 在 MaterialBinder.ApplyHidePatterns 之后初始化可切换服装/配件分组：
        /// 仅收录未被 hidePatterns 永久禁用的渲染器，立即应用每组的 defaultOption；
        /// 非默认档位留待 SetPartOption 切换时按需通过 lazyBinder 绑定外部贴图，避免启动期加载闲置 P2/P3 贴图。
        /// </summary>
        public void InitializePartGroups(
            Action<IReadOnlyList<Renderer>> lazyBinder = null,
            Action materialStateApplier = null)
        {
            _partGroups.Clear();
            _partGroupById.Clear();
            _partGroupLazyBinder = null;
            _partMaterialStateApplier = null;
            var specs = Manifest?.rendering?.partGroups;
            if (Root == null || specs == null || specs.Count == 0) return;

            Renderer[] allRenderers = Root.GetComponentsInChildren<Renderer>(true);
            var eligible = new List<Renderer>(allRenderers.Length);
            for (int i = 0; i < allRenderers.Length; i++)
            {
                if (allRenderers[i] != null && allRenderers[i].enabled)
                    eligible.Add(allRenderers[i]);
            }

            for (int g = 0; g < specs.Count; g++)
            {
                PetManifest.PartGroupEntry spec = specs[g];
                if (spec == null || string.IsNullOrEmpty(spec.id) || spec.options == null || spec.options.Count == 0)
                    continue;

                var rt = new PartGroupRuntime { Spec = spec };
                var seenInGroup = new HashSet<Renderer>();

                for (int o = 0; o < spec.options.Count; o++)
                {
                    PetManifest.PartOptionEntry opt = spec.options[o];
                    if (opt == null || string.IsNullOrEmpty(opt.id)) continue;

                    var optList = new List<Renderer>();
                    var optSet = new HashSet<Renderer>();
                    if (opt.meshPatterns != null && opt.meshPatterns.Count > 0)
                    {
                        var regexes = new List<Regex>(opt.meshPatterns.Count);
                        for (int p = 0; p < opt.meshPatterns.Count; p++)
                        {
                            string pat = opt.meshPatterns[p];
                            if (string.IsNullOrEmpty(pat)) continue;
                            try { regexes.Add(new Regex(pat, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)); }
                            catch (ArgumentException) { }
                        }

                        for (int rIdx = 0; rIdx < eligible.Count; rIdx++)
                        {
                            Renderer r = eligible[rIdx];
                            bool matched = false;
                            for (int p = 0; p < regexes.Count; p++)
                            {
                                if (regexes[p].IsMatch(r.name)) { matched = true; break; }
                            }
                            if (matched)
                            {
                                if (optSet.Add(r)) optList.Add(r);
                                if (seenInGroup.Add(r))
                                {
                                    rt.AllGroupRenderers.Add(r);
                                    rt.AllGroupSet.Add(r);
                                }
                            }
                        }
                    }
                    rt.OptionRenderers[opt.id] = optList;
                    rt.OptionRendererSets[opt.id] = optSet;
                    if (opt.materialOverrides != null && opt.materialOverrides.Count > 0)
                    {
                        rt.HasMaterialOverrides = true;
                        rt.OptionMaterialOverrides[opt.id] = opt.materialOverrides;
                    }
                }

                if (rt.AllGroupRenderers.Count == 0 && !rt.HasMaterialOverrides) continue;

                string defId = !string.IsNullOrEmpty(spec.defaultOption) && rt.OptionRenderers.ContainsKey(spec.defaultOption)
                    ? spec.defaultOption
                    : spec.options[0].id;
                rt.ActiveOptionId = defId;

                _partGroups.Add(rt);
                _partGroupById[spec.id] = rt;
            }

            // 一次性按所有分组默认档位的交集设置初始显隐，避免启动期绑定非默认或 _Dorm 贴图
            if (_partGroups.Count > 0)
            {
                var allManaged = new List<Renderer>();
                var seenAll = new HashSet<Renderer>();
                for (int g = 0; g < _partGroups.Count; g++)
                {
                    List<Renderer> list = _partGroups[g].AllGroupRenderers;
                    for (int i = 0; i < list.Count; i++)
                    {
                        if (list[i] != null && seenAll.Add(list[i])) allManaged.Add(list[i]);
                    }
                }
                RefreshPartGroupRenderers(allManaged, allowLazyBind: false);
            }
            _partGroupLazyBinder = lazyBinder;
            _partMaterialStateApplier = materialStateApplier;
        }

        private void RefreshPartGroupRenderers(IReadOnlyList<Renderer> candidates, bool allowLazyBind)
        {
            if (candidates == null || candidates.Count == 0) return;
            List<Renderer> needBind = null;
            for (int i = 0; i < candidates.Count; i++)
            {
                Renderer r = candidates[i];
                if (r == null) continue;

                // 多分组交集语义：当一个渲染器同时属于 P1/P2/P3 与 pose_mode（barrack/dorm）等多个分组时，
                // 仅当它在每一个所属分组的当前激活选项中均被允许时才启用，彻底避免形态与配件切换互相覆盖或 Z-fighting。
                bool shouldEnable = true;
                for (int g = 0; g < _partGroups.Count; g++)
                {
                    PartGroupRuntime grp = _partGroups[g];
                    if (!grp.AllGroupSet.Contains(r)) continue;
                    if (string.IsNullOrEmpty(grp.ActiveOptionId) ||
                        !grp.OptionRendererSets.TryGetValue(grp.ActiveOptionId, out HashSet<Renderer> activeSet) ||
                        !activeSet.Contains(r))
                    {
                        shouldEnable = false;
                        break;
                    }
                }

                r.enabled = shouldEnable;
                if (allowLazyBind && shouldEnable && _partGroupLazyBinder != null && !_boundRenderers.Contains(r))
                {
                    if (needBind == null) needBind = new List<Renderer>();
                    needBind.Add(r);
                }
            }
            if (needBind != null && _partGroupLazyBinder != null)
            {
                _partGroupLazyBinder(needBind);
            }
        }

        public bool SetPartOption(string groupId, string optionId)
        {
            if (string.IsNullOrEmpty(groupId) || string.IsNullOrEmpty(optionId)) return false;
            if (!_partGroupById.TryGetValue(groupId, out PartGroupRuntime rt)) return false;
            if (!rt.OptionRenderers.ContainsKey(optionId)) return false;

            rt.ActiveOptionId = optionId;
            if (rt.AllGroupRenderers.Count > 0)
            {
                RefreshPartGroupRenderers(rt.AllGroupRenderers, allowLazyBind: true);
            }
            if (rt.HasMaterialOverrides)
            {
                _partMaterialStateApplier?.Invoke();
            }
            return true;
        }

        /// <summary>收集当前所有激活 partGroup 选项上的材质状态覆写（如 ClukaySSR0103 涉水/涂油）。无覆写时返回 null。</summary>
        public Dictionary<string, PetManifest.MaterialOverride> GetActivePartMaterialOverrides()
        {
            Dictionary<string, PetManifest.MaterialOverride> merged = null;
            for (int g = 0; g < _partGroups.Count; g++)
            {
                PartGroupRuntime grp = _partGroups[g];
                if (!grp.HasMaterialOverrides || string.IsNullOrEmpty(grp.ActiveOptionId)) continue;
                if (!grp.OptionMaterialOverrides.TryGetValue(grp.ActiveOptionId, out var dict) || dict == null || dict.Count == 0)
                    continue;
                if (merged == null)
                    merged = new Dictionary<string, PetManifest.MaterialOverride>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in dict)
                {
                    merged[kv.Key] = kv.Value;
                }
            }
            return merged;
        }

        /// <summary>收集所有带 materialOverrides 的 partGroup 涉及到的材质名集合（切回 dry 默认态时精准恢复）。</summary>
        public HashSet<string> GetManagedMaterialStateNames()
        {
            HashSet<string> names = null;
            for (int g = 0; g < _partGroups.Count; g++)
            {
                PartGroupRuntime grp = _partGroups[g];
                if (!grp.HasMaterialOverrides) continue;
                foreach (var optDict in grp.OptionMaterialOverrides.Values)
                {
                    if (optDict == null) continue;
                    if (names == null) names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (string k in optDict.Keys) names.Add(k);
                }
            }
            return names;
        }

        public string GetActivePartOption(string groupId)
        {
            if (string.IsNullOrEmpty(groupId)) return string.Empty;
            return _partGroupById.TryGetValue(groupId, out PartGroupRuntime rt) ? (rt.ActiveOptionId ?? string.Empty) : string.Empty;
        }

        public PetCharacterInstance(string id, PetManifest manifest, GameObject root)
        {
            Id = id;
            Manifest = manifest;
            Root = root;
        }

        public void RegisterAttachment(string id, GameObject obj, bool visible, List<string> showOnClips = null, Func<Task> lazyLoader = null)
        {
            if (string.IsNullOrEmpty(id) || obj == null) return;
            HashSet<string> clips = null;
            if (showOnClips != null && showOnClips.Count > 0)
            {
                clips = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < showOnClips.Count; i++)
                {
                    if (!string.IsNullOrWhiteSpace(showOnClips[i])) clips.Add(showOnClips[i]);
                }
            }
            var st = new AttachmentState
            {
                Obj = obj,
                DefaultVisible = visible,
                DesiredVisible = visible,
                ShowOnClips = clips,
                LazyLoader = lazyLoader,
            };
            _attachments[id] = st;
            _ = ApplyAttachmentVisibilityAsync(st, visible);
        }

        private async Task ApplyAttachmentVisibilityAsync(AttachmentState st, bool visible)
        {
            if (st?.Obj == null) return;
            st.DesiredVisible = visible;
            if (!visible)
            {
                st.Obj.SetActive(false);
                return;
            }
            if (st.LazyLoader != null)
            {
                if (st.LoadTask == null)
                {
                    Func<Task> loader = st.LazyLoader;
                    st.LoadTask = loader();
                }
                try
                {
                    await st.LoadTask;
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[PetCharacterInstance] Lazy attachment load failed: {ex.Message}");
                    st.LoadTask = null;
                    return;
                }
                st.LazyLoader = null;
                if (_disposed || st.Obj == null) return;
                st.Obj.SetActive(st.DesiredVisible);
                return;
            }
            st.Obj.SetActive(true);
        }

        public bool SetAttachmentVisible(string id, bool visible)
        {
            if (string.IsNullOrEmpty(id))
            {
                bool any = false;
                foreach (var kv in _attachments)
                {
                    if (kv.Value?.Obj != null) { _ = ApplyAttachmentVisibilityAsync(kv.Value, visible); any = true; }
                }
                return any;
            }
            if (_attachments.TryGetValue(id, out AttachmentState st) && st?.Obj != null)
            {
                _ = ApplyAttachmentVisibilityAsync(st, visible);
                return true;
            }
            return false;
        }

        public async Task<bool> SetAttachmentVisibleAsync(string id, bool visible)
        {
            if (string.IsNullOrEmpty(id))
            {
                bool any = false;
                foreach (var kv in _attachments)
                {
                    if (kv.Value?.Obj != null)
                    {
                        await ApplyAttachmentVisibilityAsync(kv.Value, visible);
                        any = true;
                    }
                }
                return any;
            }
            if (_attachments.TryGetValue(id, out AttachmentState st) && st?.Obj != null)
            {
                await ApplyAttachmentVisibilityAsync(st, visible);
                return true;
            }
            return false;
        }

        public bool IsAttachmentVisible(string id = "weapon")
        {
            if (string.IsNullOrEmpty(id))
            {
                foreach (var kv in _attachments)
                    if (kv.Value?.Obj != null && kv.Value.DesiredVisible) return true;
                return false;
            }
            return _attachments.TryGetValue(id, out AttachmentState st) && st?.Obj != null && st.DesiredVisible;
        }

        public void SyncAttachmentsForClip(string clipName)
        {
            SyncPoseModeForClip(clipName);
            if (_attachments.Count == 0 || string.IsNullOrEmpty(clipName)) return;
            if (string.Equals(_lastSyncedClip, clipName, StringComparison.OrdinalIgnoreCase)) return;
            _lastSyncedClip = clipName;

            foreach (var kv in _attachments)
            {
                AttachmentState st = kv.Value;
                if (st?.Obj == null || st.ShowOnClips == null || st.ShowOnClips.Count == 0) continue;
                bool shouldShow = st.ShowOnClips.Contains(clipName) || st.DefaultVisible;
                _ = ApplyAttachmentVisibilityAsync(st, shouldShow);
            }
        }

        private static bool IsDormActionClip(string clipName)
        {
            if (string.IsNullOrEmpty(clipName)) return false;
            return clipName.StartsWith("Dorm", StringComparison.OrdinalIgnoreCase)
                || clipName.StartsWith("Bedroom", StringComparison.OrdinalIgnoreCase);
        }

        private void SyncPoseModeForClip(string clipName)
        {
            if (string.IsNullOrEmpty(clipName) || string.Equals(_lastPoseSyncedClip, clipName, StringComparison.OrdinalIgnoreCase)) return;
            _lastPoseSyncedClip = clipName;

            if (!_partGroupById.TryGetValue("pose_mode", out PartGroupRuntime rt)) return;
            bool wantsDorm = IsDormActionClip(clipName);
            if (wantsDorm)
            {
                if (!string.Equals(rt.ActiveOptionId, "dorm", StringComparison.OrdinalIgnoreCase)
                    && rt.OptionRenderers.ContainsKey("dorm"))
                {
                    _preAutoDormPoseOption = rt.ActiveOptionId;
                    if (SetPartOption("pose_mode", "dorm"))
                        _autoDormPoseActive = true;
                }
            }
            else if (_autoDormPoseActive)
            {
                _autoDormPoseActive = false;
                string restore = !string.IsNullOrEmpty(_preAutoDormPoseOption) ? _preAutoDormPoseOption : "barrack";
                _preAutoDormPoseOption = null;
                if (rt.OptionRenderers.ContainsKey(restore))
                    SetPartOption("pose_mode", restore);
            }
        }

        public void TrackAsset(UnityEngine.Object obj)
        {
            if (obj != null) _ownedAssets.Add(obj);
        }

        public void TrackBuffer(ComputeBuffer buf)
        {
            if (buf != null) _ownedBuffers.Add(buf);
        }

        public void TrackBundle(AssetBundle bundle)
        {
            _ownedBundle = bundle;
        }

        /// <summary>
        /// 基于实际渲染器世界包围盒计算身体尺寸。
        /// 刚实例化的 SkinnedMeshRenderer 在首帧渲染前 bounds 可能为零，此时回退到
        /// sharedMesh.bounds 经 localToWorld 变换，保证相机自适应与遥测不会拿到空盒。
        /// </summary>
        public Bounds ComputeBodyBounds()
        {
            if (Root == null) return new Bounds(Vector3.zero, Vector3.one);

            // 定位角色骨架中心（Root_M / Hips），用于过滤 10m+ 外的异常离群部件
            Vector3 anchor = Root.transform.position + Vector3.up * 0.85f;
            bool hasAnchor = false;
            Transform[] allT = Root.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < allT.Length; i++)
            {
                if (allT[i] == null) continue;
                string n = allT[i].name;
                if (string.Equals(n, "Root_M", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(n, "Hips", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(n, "Bip001 Pelvis", StringComparison.OrdinalIgnoreCase))
                {
                    anchor = allT[i].position;
                    hasAnchor = true;
                    break;
                }
            }

            Renderer[] renderers = Root.GetComponentsInChildren<Renderer>(false);
            bool hasBounds = false;
            Bounds bounds = default;
            Mesh bakeTemp = new Mesh();
            try
            {
                for (int i = 0; i < renderers.Length; i++)
                {
                    Renderer renderer = renderers[i];
                    if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;

                    if (!TryGetUsableBounds(renderer, bakeTemp, out Bounds candidate)) continue;
                    if (hasAnchor && Vector3.Distance(candidate.center, anchor) > 2.2f) continue;
                    if (candidate.size.magnitude > 4.5f) continue;

                    if (!hasBounds)
                    {
                        bounds = candidate;
                        hasBounds = true;
                    }
                    else
                    {
                        bounds.Encapsulate(candidate);
                    }
                }
            }
            finally
            {
                UnityEngine.Object.Destroy(bakeTemp);
            }

            if (hasBounds) return bounds;

            Vector3 origin = Root.transform.position;
            return new Bounds(origin + Vector3.up * 0.8f, new Vector3(0.6f, 1.6f, 0.6f));
        }

        private static bool TryGetUsableBounds(Renderer renderer, Mesh bakeTemp, out Bounds bounds)
        {
            if (renderer is SkinnedMeshRenderer skinned && skinned.sharedMesh != null)
            {
                // 对蒙皮网格实时 Bake 获取当前姿势真实世界包围盒，避免未渲染首帧退化到偏移几十米的绑定姿势盒
                bakeTemp.Clear();
                skinned.BakeMesh(bakeTemp, true);
                if (bakeTemp.vertexCount > 0)
                {
                    bakeTemp.RecalculateBounds();
                    Bounds lb = bakeTemp.bounds;
                    if (lb.size.sqrMagnitude > 1e-8f)
                    {
                        // BakeMesh(bakeTemp, true) 输出处于 skinned 局部缩放空间，需用完整 localToWorldMatrix 还原世界包围盒
                        Matrix4x4 tr = skinned.transform.localToWorldMatrix;
                        bounds = TransformBounds(lb, tr);
                        return true;
                    }
                }
            }

            bounds = renderer.bounds;
            if (bounds.size.sqrMagnitude > 1e-8f) return true;

            Mesh mesh = null;
            Matrix4x4 matrix = renderer.transform.localToWorldMatrix;
            if (renderer is SkinnedMeshRenderer smrFallback)
            {
                mesh = smrFallback.sharedMesh;
            }
            else
            {
                var filter = renderer.GetComponent<MeshFilter>();
                if (filter != null)
                {
                    mesh = filter.sharedMesh;
                    matrix = filter.transform.localToWorldMatrix;
                }
            }

            if (mesh == null) return false;

            bounds = TransformBounds(mesh.bounds, matrix);
            return bounds.size.sqrMagnitude > 1e-8f;
        }

        private static Bounds TransformBounds(Bounds local, Matrix4x4 matrix)
        {
            Vector3 center = local.center;
            Vector3 extents = local.extents;

            Vector3 min = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            Vector3 max = new Vector3(float.MinValue, float.MinValue, float.MinValue);

            for (int i = 0; i < 8; i++)
            {
                var corner = new Vector3(
                    center.x + ((i & 1) == 0 ? -extents.x : extents.x),
                    center.y + ((i & 2) == 0 ? -extents.y : extents.y),
                    center.z + ((i & 4) == 0 ? -extents.z : extents.z));

                Vector3 world = matrix.MultiplyPoint3x4(corner);
                min = Vector3.Min(min, world);
                max = Vector3.Max(max, world);
            }

            var bounds = new Bounds();
            bounds.SetMinMax(min, max);
            return bounds;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            SafeDispose(Physics, "Physics");
            SafeDispose(AutoBlink, "AutoBlink");
            SafeDispose(Interaction, "Interaction");
            SafeDispose(Expression, "Expression");
            SafeDispose(Animation, "Animation");

            Physics = null;
            AutoBlink = null;
            Interaction = null;
            AutoSpring = null;
            Expression = null;
            Animation = null;

            for (int i = 0; i < _ownedBuffers.Count; i++)
            {
                ComputeBuffer buffer = _ownedBuffers[i];
                if (buffer != null) buffer.Release();
            }
            _ownedBuffers.Clear();

            for (int i = 0; i < _ownedDisposables.Count; i++)
                SafeDispose(_ownedDisposables[i], "ModularSlot");
            _ownedDisposables.Clear();

            if (Root != null) UnityEngine.Object.Destroy(Root);

            for (int i = 0; i < _ownedAssets.Count; i++)
            {
                UnityEngine.Object asset = _ownedAssets[i];
                if (asset != null) UnityEngine.Object.Destroy(asset);
            }
            _ownedAssets.Clear();

            if (_ownedBundle != null)
            {
                _ownedBundle.Unload(true);
                _ownedBundle = null;
            }
        }

        private static void SafeDispose(IDisposable disposable, string label)
        {
            if (disposable == null) return;
            try
            {
                disposable.Dispose();
            }
            catch (Exception ex)
            {
                Debug.LogError($"[PetCharacterInstance] {label}.Dispose() threw: {ex}");
            }
        }
    }
}
