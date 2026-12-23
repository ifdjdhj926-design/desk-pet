using System;
using System.Collections.Generic;
using DeskPet.Loaders;
using UnityEngine;
using UniVRM10;

namespace DeskPet.Animation
{
    /// <summary>
    /// 通用 BlendShape 表情与自动眨眼驱动器（T1.2）。
    /// 支持 manifest.expression.presets 映射与平滑自动眨眼曲线。
    /// </summary>
    public sealed class HybridExpressionDriver : IExpressionDriver
    {
        private sealed class ShapeBinding
        {
            public SkinnedMeshRenderer Renderer;
            public int Index;
            public float FullWeight;
        }

        private readonly Dictionary<string, List<ShapeBinding>> _shapeMap =
            new Dictionary<string, List<ShapeBinding>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, PetManifest.ExpressionPreset> _presets =
            new Dictionary<string, PetManifest.ExpressionPreset>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _blinkShapes = new List<string>();
        private readonly Dictionary<string, float> _manualWeights =
            new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        // 上一套预设写过的 BlendShape：切换预设时先清零，避免多个表情权重残留叠加
        private readonly HashSet<string> _activePresetShapes =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private float _blinkTimer;
        private float _nextBlinkInterval = 3.2f;
        private bool _isBlinking;
        private float _blinkPhase;
        private const float BlinkDurationSec = 0.16f;

        // P6-fix2（动作表情）：anim_expressions.json 里的逐 clip BlendShape 轨（typeID==137 原包曲线）。
        // 行动作自带表情时由轨道驱动，不再叠加程序化自动眨眼（idle 轨允许自动眨眼叠在上面）。
        [Serializable]
        private sealed class FacialTrackFile
        {
            public string skinId;
            public float fps;
            public FacialClipTrack[] clips;
        }
        [Serializable]
        private sealed class FacialClipTrack
        {
            public string clip;
            public float duration;
            public float[] times;
            public FacialShapeTrack[] shapes;
        }
        [Serializable]
        private sealed class FacialShapeTrack
        {
            public string name;
            public float[] values;
        }
        private readonly Dictionary<string, FacialClipTrack> _clipTracks =
            new Dictionary<string, FacialClipTrack>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, float> _trackWeights =
            new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _trackAppliedShapes =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _staleScratch = new List<string>(32);
        private bool _presetActive;
        private bool _trackAutoBlinkSuppressed;
        private bool _autoBlinkEnabled = true;
        /// <summary>v22.1: 当前生效的显式表情预设（空=无/已释放；"auto"=交还 clip 表情轨）；供 roster UI 高亮与快照回读。</summary>
        public string CurrentPreset { get; private set; } = "";

        private static readonly string[] FallbackBlinkNames =
        {
            "blink", "Fcl_EYE_Close", "EyeClose", "eye_close", "Blink_L", "Blink_R", "まばたき",
        };

        public HybridExpressionDriver(GameObject root, PetManifest manifest = null)
        {
            if (root == null) return;

            SkinnedMeshRenderer[] renderers = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            for (int r = 0; r < renderers.Length; r++)
            {
                SkinnedMeshRenderer smr = renderers[r];
                if (smr == null || smr.sharedMesh == null) continue;

                Mesh mesh = smr.sharedMesh;
                int count = mesh.blendShapeCount;
                for (int i = 0; i < count; i++)
                {
                    string shapeName = mesh.GetBlendShapeName(i);
                    if (string.IsNullOrEmpty(shapeName)) continue;

                    if (!_shapeMap.TryGetValue(shapeName, out List<ShapeBinding> list))
                    {
                        list = new List<ShapeBinding>();
                        _shapeMap[shapeName] = list;
                    }
                    int frameCount = mesh.GetBlendShapeFrameCount(i);
                    float fullWeight = frameCount > 0 ? mesh.GetBlendShapeFrameWeight(i, frameCount - 1) : 100f;
                    if (fullWeight <= 0.0001f) fullWeight = 100f;
                    list.Add(new ShapeBinding { Renderer = smr, Index = i, FullWeight = fullWeight });
                }
            }

            if (manifest?.expression?.presets != null)
            {
                foreach (KeyValuePair<string, PetManifest.ExpressionPreset> kv in manifest.expression.presets)
                {
                    if (!string.IsNullOrEmpty(kv.Key) && kv.Value != null)
                        _presets[kv.Key] = kv.Value;
                }
            }

            if (manifest?.expression?.blinkShapes != null && manifest.expression.blinkShapes.Count > 0)
            {
                for (int i = 0; i < manifest.expression.blinkShapes.Count; i++)
                {
                    string name = manifest.expression.blinkShapes[i];
                    if (!string.IsNullOrEmpty(name) && _shapeMap.ContainsKey(name))
                        _blinkShapes.Add(name);
                }
            }

            if (_blinkShapes.Count == 0)
            {
                for (int i = 0; i < FallbackBlinkNames.Length; i++)
                {
                    if (_shapeMap.ContainsKey(FallbackBlinkNames[i]))
                        _blinkShapes.Add(FallbackBlinkNames[i]);
                }
            }

            TryLoadClipTracks(manifest);
        }

        public bool HasClipTrack(string clipName)
        {
            return !string.IsNullOrEmpty(clipName) && _clipTracks.ContainsKey(clipName);
        }

        /// <summary>v21: 自动眨眼归属开关。GFL2 保持 true（既有眨眼逻辑完全不动）；
        /// 非 GFL2 由 AutoBlinkController 接管后由加载器置 false，避免同一 shape 被两套曲线互相覆盖。</summary>
        public bool AutoBlinkEnabled
        {
            get => _autoBlinkEnabled;
            set
            {
                if (_autoBlinkEnabled == value) return;
                _autoBlinkEnabled = value;
                if (!value)
                {
                    // 释放旧眨眼可能残留的中间权重，交还 preset/clip track 的基值
                    if (_isBlinking)
                    {
                        _isBlinking = false;
                        _blinkPhase = 0f;
                        _blinkTimer = 0f;
                        for (int i = 0; i < _blinkShapes.Count; i++)
                        {
                            string sName = _blinkShapes[i];
                            float baseW = _manualWeights.TryGetValue(sName, out float mw) ? mw : 0f;
                            if (!_presetActive && _trackWeights.TryGetValue(sName, out float tw) && tw > baseW) baseW = tw;
                            ApplyShapeWeight(sName, baseW);
                        }
                    }
                }
            }
        }

        /// <summary>v21: 供 AutoBlinkController 做 max 叠加的非眨眼基值（手动 preset / 当前 clip 表情轨）。</summary>
        public float GetBaseShapeWeight(string shapeName)
        {
            if (string.IsNullOrEmpty(shapeName)) return 0f;
            float w = _manualWeights.TryGetValue(shapeName, out float mw) ? mw : 0f;
            if (!_presetActive && _trackWeights.TryGetValue(shapeName, out float tw) && tw > w) w = tw;
            return w;
        }

        public void SetPreset(string presetName, float weight = 1f)
        {
            if (string.IsNullOrEmpty(presetName)) return;
            if (string.Equals(presetName, "auto", StringComparison.OrdinalIgnoreCase))
            {
                ReleasePresetOverride();
                CurrentPreset = "auto";
                return;
            }

            bool isNeutral = string.Equals(presetName, "neutral", StringComparison.OrdinalIgnoreCase);
            bool foundPreset = _presets.TryGetValue(presetName, out PetManifest.ExpressionPreset preset) && preset?.blendShapes != null;
            if (!isNeutral && !foundPreset)
            {
                Debug.LogWarning($"[HybridExpressionDriver] Unknown expression preset '{presetName}' ignored.");
                return;
            }

            float clamped = Mathf.Clamp01(weight);

            ClearActivePresetShapes();
            // 显式表情预设接管：暂停 clip 表情轨（含 neutral：保持旧版“归零脸”参考）。
            ClearTrackShapes();
            _presetActive = true;
            CurrentPreset = presetName.Trim();

            if (!foundPreset)
            {
                return;
            }

            // manifest 的 expressionPreset.weight 是预设整体强度系数（schema: 0~1, default 1）
            float gain = preset.weight > 0.0001f ? Mathf.Clamp01(preset.weight) : 1f;
            foreach (KeyValuePair<string, float> kv in preset.blendShapes)
            {
                if (string.IsNullOrEmpty(kv.Key)) continue;
                SetBlendShape(kv.Key, kv.Value * clamped * gain);
                _activePresetShapes.Add(kv.Key);
            }
        }

        /// <summary>
        /// P6-fix3：释放显式表情预设覆盖（含 neutral），交还 clip 表情轨驱动。
        /// 由 SetPreset("auto") 或 PetCharacterManager 在切到新的非 Idle 互动动作时调用。
        /// </summary>
        public void ReleasePresetOverride()
        {
            ClearActivePresetShapes();
            ClearTrackShapes();
            _presetActive = false;
            _trackAutoBlinkSuppressed = false;
            CurrentPreset = "";
        }

        private void ClearActivePresetShapes()
        {
            if (_activePresetShapes.Count == 0) return;
            foreach (string shapeName in _activePresetShapes)
            {
                _manualWeights[shapeName] = 0f;
                ApplyShapeWeight(shapeName, 0f);
            }
            _activePresetShapes.Clear();
        }

        public void SetBlendShape(string shapeName, float weight)
        {
            if (string.IsNullOrEmpty(shapeName)) return;
            float clamped = Mathf.Clamp01(weight);
            _manualWeights[shapeName] = clamped;
            ApplyShapeWeight(shapeName, clamped);
        }

        public void Tick(float deltaTime)
        {
            if (!_autoBlinkEnabled) return;
            if (_blinkShapes.Count == 0 || deltaTime <= 0f) return;
            // 行动作自带表情轨时避让自动眨眼（idle 轨下保留眨眼，取 max 叠加）
            if (_trackAutoBlinkSuppressed && !_presetActive) return;

            if (!_isBlinking)
            {
                _blinkTimer += deltaTime;
                if (_blinkTimer >= _nextBlinkInterval)
                {
                    _blinkTimer = 0f;
                    _isBlinking = true;
                    _blinkPhase = 0f;
                    // 确定性伪随机间隔（2.4s ~ 4.8s），避免全局 Random 状态污染
                    _nextBlinkInterval = 2.4f + ((Time.frameCount * 37) % 24) * 0.1f;
                }
            }

            if (_isBlinking)
            {
                _blinkPhase += deltaTime / BlinkDurationSec;
                float w;
                if (_blinkPhase >= 1f)
                {
                    _isBlinking = false;
                    w = 0f;
                }
                else
                {
                    w = Mathf.Sin(_blinkPhase * Mathf.PI);
                }

                for (int i = 0; i < _blinkShapes.Count; i++)
                {
                    string sName = _blinkShapes[i];
                    float baseW = _manualWeights.TryGetValue(sName, out float mw) ? mw : 0f;
                    if (!_presetActive && _trackWeights.TryGetValue(sName, out float tw) && tw > baseW) baseW = tw;
                    ApplyShapeWeight(sName, Mathf.Max(baseW, w));
                }
            }
        }

        /// <summary>
        /// P6-fix2：采样当前 clip 的 BlendShape 表情轨（anim_expressions.json，随角色目录加载）。
        /// 由 PetCharacterManager.Update 在 Animation.Tick 之后、Expression.Tick 之前调用。
        /// </summary>
        public void ApplyClipTrack(string clipName, float timeSec)
        {
            if (_presetActive) return;
            if (!string.IsNullOrEmpty(clipName) && _clipTracks.TryGetValue(clipName, out FacialClipTrack track))
            {
                bool isIdle = IsIdleLikeClip(clipName);
                _trackAutoBlinkSuppressed = !isIdle;
                float sampleT = timeSec;
                float dur = track.duration > 1e-4f
                    ? track.duration
                    : (track.times != null && track.times.Length > 0 ? track.times[track.times.Length - 1] : 0f);
                if (isIdle && dur > 1e-4f && sampleT > dur)
                    sampleT = Mathf.Repeat(sampleT, dur);
                _trackWeights.Clear();
                if (track.shapes != null)
                {
                    for (int i = 0; i < track.shapes.Length; i++)
                    {
                        FacialShapeTrack sh = track.shapes[i];
                        if (sh == null || string.IsNullOrEmpty(sh.name) || !_shapeMap.ContainsKey(sh.name)) continue;
                        _trackWeights[sh.name] = Mathf.Clamp01(SampleCurve(track.times, sh.values, sampleT));
                    }
                }
                // 上一个 track 有、当前没有的形状清零
                if (_trackAppliedShapes.Count > 0)
                {
                    _staleScratch.Clear();
                    foreach (string nm in _trackAppliedShapes)
                        if (!_trackWeights.ContainsKey(nm)) _staleScratch.Add(nm);
                    for (int i = 0; i < _staleScratch.Count; i++)
                    {
                        ApplyShapeWeight(_staleScratch[i], 0f);
                        _trackAppliedShapes.Remove(_staleScratch[i]);
                    }
                }
                foreach (KeyValuePair<string, float> kv in _trackWeights)
                {
                    ApplyShapeWeight(kv.Key, kv.Value);
                    _trackAppliedShapes.Add(kv.Key);
                }
            }
            else if (_trackAppliedShapes.Count > 0 || _trackAutoBlinkSuppressed)
            {
                ClearTrackShapes();
                _trackAutoBlinkSuppressed = false;
            }
        }

        private static bool IsIdleLikeClip(string clipName)
        {
            return !string.IsNullOrEmpty(clipName) && clipName.IndexOf("idle", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static float SampleCurve(float[] times, float[] values, float t)
        {
            if (times == null || values == null) return 0f;
            int n = Math.Min(times.Length, values.Length);
            if (n <= 0) return 0f;
            if (n == 1 || t <= times[0]) return values[0];
            if (t >= times[n - 1]) return values[n - 1];
            int lo = 0, hi = n - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) >> 1;
                if (times[mid] <= t) lo = mid; else hi = mid;
            }
            float span = times[hi] - times[lo];
            float f = span > 1e-6f ? Mathf.Clamp01((t - times[lo]) / span) : 0f;
            return Mathf.Lerp(values[lo], values[hi], f);
        }

        private void ClearTrackShapes()
        {
            if (_trackAppliedShapes.Count > 0)
            {
                foreach (string nm in _trackAppliedShapes) ApplyShapeWeight(nm, 0f);
                _trackAppliedShapes.Clear();
            }
            _trackWeights.Clear();
        }

        private void TryLoadClipTracks(PetManifest manifest)
        {
            try
            {
                string dir = manifest?.SourceDir;
                if (string.IsNullOrEmpty(dir)) return;
                string path = System.IO.Path.Combine(dir, "anim_expressions.json");
                if (!System.IO.File.Exists(path)) return;
                FacialTrackFile file = UnityEngine.JsonUtility.FromJson<FacialTrackFile>(System.IO.File.ReadAllText(path));
                if (file?.clips == null) return;
                for (int i = 0; i < file.clips.Length; i++)
                {
                    FacialClipTrack t = file.clips[i];
                    if (t == null || string.IsNullOrEmpty(t.clip) || t.times == null || t.times.Length == 0 || t.shapes == null) continue;
                    bool any = false;
                    for (int s = 0; s < t.shapes.Length; s++)
                        if (t.shapes[s] != null && !string.IsNullOrEmpty(t.shapes[s].name) && _shapeMap.ContainsKey(t.shapes[s].name)) any = true;
                    if (any) _clipTracks[t.clip] = t;
                }
                if (_clipTracks.Count > 0)
                    Debug.Log($"[HybridExpressionDriver] loaded clip facial tracks: {_clipTracks.Count} clips");
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[HybridExpressionDriver] anim_expressions.json load failed: {ex.Message}");
            }
        }

        private void ApplyShapeWeight(string shapeName, float normalizedWeight0To1)
        {
            if (!_shapeMap.TryGetValue(shapeName, out List<ShapeBinding> bindings)) return;
            for (int i = 0; i < bindings.Count; i++)
            {
                ShapeBinding b = bindings[i];
                if (b.Renderer != null)
                    b.Renderer.SetBlendShapeWeight(b.Index, normalizedWeight0To1 * b.FullWeight);
            }
        }

        public void Dispose()
        {
            _shapeMap.Clear();
            _presets.Clear();
            _blinkShapes.Clear();
            _manualWeights.Clear();
            _activePresetShapes.Clear();
            _clipTracks.Clear();
            _trackWeights.Clear();
            _trackAppliedShapes.Clear();
            CurrentPreset = "";
        }
    }

    /// <summary>
    /// UniVRM 1.0（含 0.x 自动迁移）表情与自动眨眼驱动器（T1.2）。
    /// </summary>
    public sealed class VrmExpressionDriver : IExpressionDriver
    {
        private readonly Vrm10Instance _vrm;
        private readonly Dictionary<string, float> _activePresetWeights =
            new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);

        private float _blinkTimer;
        private float _nextBlinkInterval = 3.0f;
        private bool _isBlinking;
        private float _blinkPhase;
        private const float BlinkDurationSec = 0.16f;

        public VrmExpressionDriver(Vrm10Instance vrm)
        {
            _vrm = vrm;
        }

        public void SetPreset(string presetName, float weight = 1f)
        {
            if (_vrm == null || _vrm.Runtime == null || string.IsNullOrEmpty(presetName)) return;
            float clamped = Mathf.Clamp01(weight);
            _activePresetWeights[presetName] = clamped;

            ExpressionKey key = ResolveExpressionKey(presetName);
            _vrm.Runtime.Expression.SetWeight(key, clamped);
        }

        public void SetBlendShape(string shapeName, float weight)
        {
            SetPreset(shapeName, weight);
        }

        public void Tick(float deltaTime)
        {
            if (_vrm == null || _vrm.Runtime == null || deltaTime <= 0f) return;

            if (!_isBlinking)
            {
                _blinkTimer += deltaTime;
                if (_blinkTimer >= _nextBlinkInterval)
                {
                    _blinkTimer = 0f;
                    _isBlinking = true;
                    _blinkPhase = 0f;
                    _nextBlinkInterval = 2.6f + ((Time.frameCount * 29) % 22) * 0.1f;
                }
            }

            if (_isBlinking)
            {
                _blinkPhase += deltaTime / BlinkDurationSec;
                float w;
                if (_blinkPhase >= 1f)
                {
                    _isBlinking = false;
                    w = 0f;
                }
                else
                {
                    w = Mathf.Sin(_blinkPhase * Mathf.PI);
                }

                float manualBlink = _activePresetWeights.TryGetValue("blink", out float mb) ? mb : 0f;
                _vrm.Runtime.Expression.SetWeight(
                    ExpressionKey.CreateFromPreset(ExpressionPreset.blink),
                    Mathf.Max(manualBlink, w));
            }
        }

        private static ExpressionKey ResolveExpressionKey(string name)
        {
            switch (name.Trim().ToLowerInvariant())
            {
                case "happy":
                case "joy":
                    return ExpressionKey.CreateFromPreset(ExpressionPreset.happy);
                case "angry":
                    return ExpressionKey.CreateFromPreset(ExpressionPreset.angry);
                case "sad":
                case "sorrow":
                    return ExpressionKey.CreateFromPreset(ExpressionPreset.sad);
                case "relaxed":
                case "fun":
                    return ExpressionKey.CreateFromPreset(ExpressionPreset.relaxed);
                case "surprised":
                case "surprise":
                    return ExpressionKey.CreateFromPreset(ExpressionPreset.surprised);
                case "neutral":
                    return ExpressionKey.CreateFromPreset(ExpressionPreset.neutral);
                case "blink":
                    return ExpressionKey.CreateFromPreset(ExpressionPreset.blink);
                case "blinkleft":
                case "blink_l":
                    return ExpressionKey.CreateFromPreset(ExpressionPreset.blinkLeft);
                case "blinkright":
                case "blink_r":
                    return ExpressionKey.CreateFromPreset(ExpressionPreset.blinkRight);
                case "aa":
                case "a":
                    return ExpressionKey.CreateFromPreset(ExpressionPreset.aa);
                case "ih":
                case "i":
                    return ExpressionKey.CreateFromPreset(ExpressionPreset.ih);
                case "ou":
                case "u":
                    return ExpressionKey.CreateFromPreset(ExpressionPreset.ou);
                case "ee":
                case "e":
                    return ExpressionKey.CreateFromPreset(ExpressionPreset.ee);
                case "oh":
                case "o":
                    return ExpressionKey.CreateFromPreset(ExpressionPreset.oh);
                default:
                    return ExpressionKey.CreateCustom(name);
            }
        }

        public void Dispose()
        {
            _activePresetWeights.Clear();
        }
    }
}
