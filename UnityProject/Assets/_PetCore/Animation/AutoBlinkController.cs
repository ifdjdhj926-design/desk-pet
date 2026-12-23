using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using DeskPet.Loaders;
using UnityEngine;

namespace DeskPet.Animation
{
    /// <summary>
    /// Engine v21 — 通用活人感：非 GFL2 角色的程序化自动眨眼。
    /// <para>
    /// 与旧 HybridExpressionDriver 的内置眨眼完全隔离：GFL2 保持旧逻辑且本控制器不会创建；
    /// 非 GFL2 由加载器调用 <see cref="Create"/> 后接管眨眼，并把旧驱动的 AutoBlinkEnabled 置 false，
    /// 保证同一个 BlendShape 永远不会被两套曲线同时写（不重复驱动）。
    /// </para>
    /// <para>
    /// 扫描范围：当前角色全部 SkinnedMeshRenderer（含未激活子对象）的 BlendShape。
    /// 说明：Unity 只有 SkinnedMeshRenderer 暴露 SetBlendShapeWeight（MeshRenderer 没有该 API）；
    /// glTFast 对带 morph target 的网格会自动改用 SkinnedMeshRenderer（GameObjectInstantiator.cs
    /// hasMorphTargets 分支），因此 Gakumas 静态脸部加 morph 后也会被这里扫到。
    /// 选名优先级：manifest 顶层 blinkBlendShapes → manifest.expression.blinkShapes →
    /// 内置常见名 → 名称模式自动识别（SCSP eye_L_close/eye_R_close、ZZZ Fac_Eye_Close /
    /// Eye_Close_Unagi、WuWa E_Close 等）。显式名单里不存在的名字被忽略；找不到可用 shape 时静默跳过。
    /// </para>
    /// <para>
    /// 时间全部按 deltaTime 积分（不依赖帧计数），间隔 2.5–6.0s 随机、每次 0.12–0.20s，
    /// 偶发双眨（两次之间 50–120ms 闭眼间歇），包络是 sin 的 smoothstep（非瞬切）。
    /// </para>
    /// </summary>
    public sealed class AutoBlinkController : IDisposable
    {
        private sealed class ShapeBinding
        {
            public SkinnedMeshRenderer Skinned;
            public int Index;
            public float FullWeight;
        }

        private sealed class BlinkShape
        {
            public string Name;
            public readonly List<ShapeBinding> Bindings = new List<ShapeBinding>();
        }

        public const float MinIntervalSec = 2.5f;
        public const float MaxIntervalSec = 6.0f;
        public const float MinBlinkDurationSec = 0.12f;
        public const float MaxBlinkDurationSec = 0.20f;
        public const float DoubleBlinkChance = 0.18f;

        private static readonly string[] FallbackBlinkNames =
        {
            "blink", "Fcl_EYE_Close", "EyeClose", "eye_close", "Blink_L", "Blink_R", "まばたき",
        };

        private static readonly string[] AutoRejectTokens =
        {
            "half", "wink", "smile", "happy", "angry", "sad", "surprise", "squint", "sleep",
            "pain", "yell", "laugh", "grin",
        };

        // 覆盖 SCSP eye_L_close / eye_R_close、ZZZ Fac_Eye_Close / Eye_Close_Unagi、WuWa E_Close / E_Close_L
        private static readonly Regex EyeCloseRegex = new Regex(
            @"(?:^|[_\- ])(?:eye|eyes|e)[_\- ]?(?:(?:l|r|left|right)[_\- ]?)?(?:close|closed|shut)(?=$|[_\- ])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex SideTokenRegex = new Regex(
            @"(?:^|[_\- ])(?:l|r|left|right)(?=$|[_\- ])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private readonly List<BlinkShape> _shapes = new List<BlinkShape>();
        private readonly HybridExpressionDriver _expression;
        private readonly System.Random _rng;
        private readonly string _source;
        private readonly string _shapeNamesCsv;

        private bool _disposed;
        private bool _isBlinking;
        private float _phase;                 // 当前这次眨眼的 0..1 进度
        private float _blinkDuration = 0.16f;
        private float _currentWeight;
        private int _queuedBlinks;            // 当前序列里排队的后续眨眼（双眨=1，结束时减）
        private float _gapRemaining;           // 双眨之间的闭眼间隔
        private float _untilNextBlink;
        private float _forcedDuration;         // >0 时使用确定性时长（调试钩子）
        private int _blinkCount;

        /// <summary>已选中的 shape 数（0 表示禁用/无 shape）。</summary>
        public int ShapeCount => _shapes.Count;
        /// <summary>已选中的 BlendShape 名（与 manifest / mesh 实际拼写一致）。</summary>
        public IReadOnlyList<string> ShapeNames
        {
            get
            {
                var names = new List<string>(_shapes.Count);
                for (int i = 0; i < _shapes.Count; i++) names.Add(_shapes[i].Name);
                return names;
            }
        }
        public string ShapeNamesCsv => _shapeNamesCsv;
        public string SelectionSource => _source;
        public bool IsBlinking => _isBlinking;
        public float CurrentWeight => _currentWeight;
        public int BlinkCount => _blinkCount;

        private AutoBlinkController(GameObject root, PetManifest manifest, HybridExpressionDriver expression)
        {
            _expression = expression;
            _rng = new System.Random(MakeSeed());

            var map = new Dictionary<string, BlinkShape>(StringComparer.OrdinalIgnoreCase);
            ScanMeshes(root, map);
            string source;
            List<BlinkShape> selected = SelectShapes(map, manifest, out source);
            _source = source;
            if (selected != null) _shapes.AddRange(selected);

            var names = new List<string>(_shapes.Count);
            for (int i = 0; i < _shapes.Count; i++) names.Add(_shapes[i].Name);
            _shapeNamesCsv = string.Join(",", names.ToArray());

            _untilNextBlink = NextInterval();
        }

        /// <summary>
        /// 仅当 manifest.game != "gfl2"（且不是 VRM / VrmExpressionDriver 管线）且有可用眨眼 shape 时返回实例。
        /// 成功时把旧 HybridExpressionDriver 的自动眨眼关掉，避免重复驱动。
        /// </summary>
        public static AutoBlinkController Create(GameObject root, PetManifest manifest, HybridExpressionDriver expression)
        {
            if (root == null || manifest == null) return null;
            if (string.Equals(manifest.game, "gfl2", StringComparison.OrdinalIgnoreCase)) return null;
            if (string.Equals(manifest.loader, "vrm", StringComparison.OrdinalIgnoreCase)) return null;

            var controller = new AutoBlinkController(root, manifest, expression);
            if (controller._shapes.Count == 0)
            {
                // 无 shape：静默跳过（保留 GFL2 以外无 morph 角色如 snowbreak/endfield 的原样）
                return null;
            }

            if (expression != null) expression.AutoBlinkEnabled = false;
            Debug.Log("[AutoBlink] enabled game=" + manifest.game + " source=" + controller._source +
                      " shapes=[" + controller._shapeNamesCsv + "] interval=" + MinIntervalSec + "-" + MaxIntervalSec +
                      "s duration=" + MinBlinkDurationSec + "-" + MaxBlinkDurationSec + "s");
            return controller;
        }

        // ------------------------------------------------------------ scan + selection

        private static void ScanMeshes(GameObject root, Dictionary<string, BlinkShape> map)
        {
            SkinnedMeshRenderer[] skinned = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            for (int i = 0; i < skinned.Length; i++)
            {
                SkinnedMeshRenderer smr = skinned[i];
                if (smr == null || smr.sharedMesh == null) continue;
                AddMesh(map, smr.sharedMesh, smr);
            }
        }

        private static void AddMesh(Dictionary<string, BlinkShape> map, Mesh mesh, SkinnedMeshRenderer skinned)
        {
            if (mesh == null) return;
            int count = mesh.blendShapeCount;
            for (int i = 0; i < count; i++)
            {
                string nm = mesh.GetBlendShapeName(i);
                if (string.IsNullOrEmpty(nm)) continue;

                if (!map.TryGetValue(nm, out BlinkShape shape))
                {
                    shape = new BlinkShape { Name = nm };
                    map[nm] = shape;
                }

                int frameCount = mesh.GetBlendShapeFrameCount(i);
                float fullWeight = frameCount > 0 ? mesh.GetBlendShapeFrameWeight(i, frameCount - 1) : 100f;
                if (fullWeight <= 0.0001f) fullWeight = 100f;
                shape.Bindings.Add(new ShapeBinding
                {
                    Skinned = skinned,
                    Index = i,
                    FullWeight = fullWeight,
                });
            }
        }

        private static List<BlinkShape> SelectShapes(Dictionary<string, BlinkShape> map, PetManifest manifest, out string source)
        {
            source = "none";
            if (map.Count == 0) return null;

            List<BlinkShape> explicitTop = MatchNames(map, manifest != null ? manifest.blinkBlendShapes : null);
            if (explicitTop.Count > 0)
            {
                source = "blinkBlendShapes";
                return explicitTop;
            }

            List<BlinkShape> legacy = MatchNames(map, manifest != null && manifest.expression != null
                ? manifest.expression.blinkShapes : null);
            if (legacy.Count > 0)
            {
                source = "expression.blinkShapes";
                return legacy;
            }

            if (manifest != null && manifest.blinkBlendShapes != null && manifest.blinkBlendShapes.Count > 0)
                Debug.LogWarning("[AutoBlink] blinkBlendShapes had no matching shape on this model, falling back to name detection.");

            var fallback = new List<BlinkShape>();
            for (int i = 0; i < FallbackBlinkNames.Length; i++)
            {
                if (map.TryGetValue(FallbackBlinkNames[i], out BlinkShape b) && !fallback.Contains(b)) fallback.Add(b);
            }
            if (fallback.Count > 0)
            {
                source = "fallbackNames";
                return NarrowToSingleBlink(fallback);
            }

            // 按名称模式自动识别（覆盖 SCSP / ZZZ / WuWa 等实际导出的命名）
            var candidates = new List<BlinkShape>();
            foreach (KeyValuePair<string, BlinkShape> kv in map)
            {
                string lower = kv.Key.ToLowerInvariant();
                bool rejected = false;
                for (int t = 0; t < AutoRejectTokens.Length; t++)
                {
                    if (lower.IndexOf(AutoRejectTokens[t], StringComparison.Ordinal) >= 0) { rejected = true; break; }
                }
                if (rejected) continue;
                if (EyeCloseRegex.IsMatch(kv.Key)) candidates.Add(kv.Value);
            }

            if (candidates.Count == 0) return null;
            source = "autoNameMatch";
            return NarrowToSingleBlink(candidates);
        }

        private static List<BlinkShape> MatchNames(Dictionary<string, BlinkShape> map, List<string> names)
        {
            var result = new List<BlinkShape>();
            if (names == null) return result;
            for (int i = 0; i < names.Count; i++)
            {
                string nm = names[i];
                if (string.IsNullOrWhiteSpace(nm)) continue;
                if (map.TryGetValue(nm.Trim(), out BlinkShape shape) && !result.Contains(shape)) result.Add(shape);
            }
            return result;
        }

        /// <summary>若同时有“双眼合一”的 close shape（Fac_Eye_Close / E_Close）则只用它，否则用左右成对 shape。</summary>
        private static List<BlinkShape> NarrowToSingleBlink(List<BlinkShape> candidates)
        {
            candidates.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
            var combined = new List<BlinkShape>();
            for (int i = 0; i < candidates.Count; i++)
                if (!SideTokenRegex.IsMatch(candidates[i].Name)) combined.Add(candidates[i]);
            return combined.Count > 0 ? combined : candidates;
        }

        // ------------------------------------------------------------ timing

        private static int MakeSeed()
        {
            return unchecked(Environment.TickCount * 397) ^ Guid.NewGuid().GetHashCode();
        }

        private float NextInterval()
        {
            return MinIntervalSec + (float)_rng.NextDouble() * (MaxIntervalSec - MinIntervalSec);
        }

        private float NextBlinkDuration()
        {
            return MinBlinkDurationSec + (float)_rng.NextDouble() * (MaxBlinkDurationSec - MinBlinkDurationSec);
        }

        private float NextGap()
        {
            return 0.05f + (float)_rng.NextDouble() * 0.07f;
        }

        /// <summary>由 PetCharacterManager.Update 每帧调用（在 Expression.Tick 之后）。</summary>
        public void Tick(float deltaTime)
        {
            if (_disposed || _shapes.Count == 0 || deltaTime <= 0f) return;

            if (!_isBlinking)
            {
                if (_queuedBlinks > 0)
                {
                    _gapRemaining -= deltaTime;
                    if (_gapRemaining <= 0f)
                    {
                        _queuedBlinks--;
                        StartNextBlink();
                    }
                }
                else
                {
                    _untilNextBlink -= deltaTime;
                    if (_untilNextBlink <= 0f)
                    {
                        _queuedBlinks = _rng.NextDouble() < DoubleBlinkChance ? 1 : 0;
                        StartNextBlink();
                    }
                }
            }

            if (_isBlinking)
            {
                _phase += deltaTime / Mathf.Max(0.001f, _blinkDuration);
                if (_phase >= 1f)
                {
                    EndBlink();
                }
                else
                {
                    float s = Mathf.Sin(_phase * Mathf.PI);
                    _currentWeight = s * s * (3f - 2f * s);   // smoothstep(sin)：两端导数为 0，非瞬切
                    ApplyWeight(_currentWeight);
                }
            }
        }

        private void StartNextBlink()
        {
            _isBlinking = true;
            _phase = 0f;
            _blinkDuration = _forcedDuration > 0f ? _forcedDuration : NextBlinkDuration();
            _blinkCount++;
        }

        private void EndBlink()
        {
            _isBlinking = false;
            _phase = 0f;
            _currentWeight = 0f;
            ApplyWeight(0f);

            if (_queuedBlinks > 0)
            {
                _gapRemaining = NextGap();
            }
            else
            {
                _forcedDuration = 0f;
                _untilNextBlink = NextInterval();
            }
        }

        /// <summary>
        /// QA 确定性钩子：立即播放 times 次眨眼（1..2），每次 durationSec（钳制 0.12–0.20s）。
        /// 不改写自然随机的调度器状态；序列结束后的下一次间隔仍按自然分布重新抽取。
        /// </summary>
        public void ForceBlink(int times = 1, float durationSec = 0.16f)
        {
            if (_disposed || _shapes.Count == 0) return;
            times = Mathf.Clamp(times, 1, 2);
            _forcedDuration = Mathf.Clamp(durationSec, MinBlinkDurationSec, MaxBlinkDurationSec);
            _queuedBlinks = times - 1;
            _isBlinking = false;
            _phase = 0f;
            _gapRemaining = 0f;
            StartNextBlink();
        }

        private void ApplyWeight(float normalized)
        {
            for (int s = 0; s < _shapes.Count; s++)
            {
                BlinkShape shape = _shapes[s];
                float baseWeight = _expression != null ? _expression.GetBaseShapeWeight(shape.Name) : 0f;
                float w = normalized > baseWeight ? normalized : baseWeight;
                for (int b = 0; b < shape.Bindings.Count; b++)
                {
                    ShapeBinding bind = shape.Bindings[b];
                    float value = w * bind.FullWeight;
                    if (bind.Skinned != null)
                        bind.Skinned.SetBlendShapeWeight(bind.Index, value);
                }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _shapes.Clear();
            _isBlinking = false;
            _currentWeight = 0f;
        }
    }
}
