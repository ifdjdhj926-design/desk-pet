using System;
using System.Collections.Generic;
using DeskPet.Loaders;
using UnityEngine;

namespace DeskPet.Animation
{
    /// <summary>
    /// 动画驱动（T1.2）：双槽交叉淡入 + 非循环动作回落 defaultIdle + 确定性 SeekTime。
    /// <para>
    /// **实现选型（实测结论，勿轻易回退）**：使用 legacy <see cref="UnityEngine.Animation"/> 组件而不是 PlayableGraph。
    /// 原因：glTFast 在**运行时**用 <c>AnimationClip.SetCurve</c> 生成曲线，而 Unity 只允许对
    /// legacy 剪辑在运行时调用该 API；若把 ImportSettings.AnimationMethod 设为 Mecanim，
    /// 打包版里所有剪辑都会是 <c>empty=true</c>（0 条曲线），表现为"时间在走、模型不动"，
    /// 且编辑器里完全正常（编辑器允许非 legacy 剪辑 SetCurve）——典型的"编辑器能跑、打包必炸"。
    /// 反之 legacy 剪辑又无法被 AnimationClipPlayable 使用，因此改用 Animation 组件播放。
    /// </para>
    /// </summary>
    public sealed class PlayableAnimDriver : IAnimationDriver
    {
        private const float ClipEndEpsilon = 0.0015f;

        private readonly Dictionary<string, AnimationClip> _clips =
            new Dictionary<string, AnimationClip>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _clipNames = new List<string>();

        private UnityEngine.Animation _animation;
        private PosePostFix _postFix;
        private string _defaultIdle;
        private bool _disposed;
        private bool _paused;
        private bool _seekPaused;
        private bool _frozen;
        private bool _currentLoop = true;
        private float _currentClipLength = 1f;
        private bool _autoReturnToIdle = true;
        private float _returnFadeSec = 0.25f;

        public IReadOnlyList<string> ClipNames => _clipNames;
        public string CurrentClip { get; private set; } = "";
        public float CurrentTime { get; private set; }
        /// <summary>v22.1: 当前 clip 长度（秒），供 /api/play-clip 返回 durationSec，UI 可精确安排非循环动作回落刷新。</summary>
        public float CurrentClipLength => _currentClipLength;
        /// <summary>v21: 非循环动作自然播完后淡回 defaultIdle 的 CrossFade 时长（默认 0.25s）。</summary>
        public float ReturnFadeSec
        {
            get => _returnFadeSec;
            set => _returnFadeSec = Mathf.Max(0f, value);
        }

        public PlayableAnimDriver(GameObject root, PetManifest manifest = null, PosePostFix postFix = null)
        {
            _defaultIdle = manifest?.animation?.defaultIdle ?? "Idle";
            _postFix = postFix;

            if (root == null) return;

            // glTFast 生成的路径包含 glTF 场景根节点名（CreateAnimationPath 一路走到 parentIndex<0），
            // 场景根被 InstantiateMainSceneAsync 挂在本节点下，因此组件就挂在本节点上绑定路径正好对齐。
            _animation = root.GetComponent<UnityEngine.Animation>();
            if (_animation == null) _animation = root.AddComponent<UnityEngine.Animation>();
            _animation.playAutomatically = false;
            _animation.cullingType = UnityEngine.AnimationCullingType.AlwaysAnimate;

            Debug.Log($"[PlayableAnimDriver] legacy Animation host='{root.name}' (children={root.transform.childCount})");
        }

        public void AddClip(string name, AnimationClip clip)
        {
            if (_disposed || clip == null || _animation == null) return;

            string key = string.IsNullOrWhiteSpace(name) ? clip.name : name.Trim();
            if (string.IsNullOrEmpty(key)) return;

            if (_clips.TryGetValue(key, out AnimationClip existing))
            {
                if (existing == clip) return;
                _animation.RemoveClip(key);
                _clips.Remove(key);
                _clipNames.Remove(key);
            }

            // glTFast 在 AnimationMethod.Legacy 下已经置位；这里兜底一次，
            // 保证运行时 AddClip 的剪辑一定是 legacy（否则 Animation 组件不会驱动它）。
            clip.legacy = true;
            clip.wrapMode = UnityEngine.WrapMode.Loop;

            _animation.AddClip(clip, key);
            _clips[key] = clip;
            _clipNames.Add(key);

            Debug.Log($"[PlayableAnimDriver][DIAG] clip='{key}' legacy={clip.legacy} empty={clip.empty} " +
                      $"length={clip.length:F3} wrap={clip.wrapMode}");
        }

        public void AddClips(IEnumerable<AnimationClip> clips)
        {
            if (clips == null) return;
            foreach (AnimationClip clip in clips)
            {
                if (clip != null) AddClip(clip.name, clip);
            }
        }

        public bool PlayDefaultIdle(float fadeSec = 0f)
        {
            if (!string.IsNullOrEmpty(_defaultIdle) && _clips.ContainsKey(_defaultIdle))
            {
                Play(_defaultIdle, true, fadeSec);
                return true;
            }

            // v22.4 (GFL2, legacy viewer.mjs clipStandingScore rationale): defaultIdle is always resolved
            // above in current manifests. If it ever goes missing/unresolved, do NOT let the first idle-ish
            // clip be a Bedroom* lie/sit clip, which would drop the character onto the floor on startup.
            // Prefer a non-Bedroom idle/stand candidate; keep the legacy scan as the final fallback.
            for (int pass = 0; pass < 2; pass++)
            {
                for (int i = 0; i < _clipNames.Count; i++)
                {
                    string n = _clipNames[i];
                    bool isBedroom = n.IndexOf("bedroom", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (pass == 0 && isBedroom) continue;
                    if (pass == 1 && !isBedroom) continue;
                    if (n.IndexOf("idle", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("stand", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        Play(n, true, fadeSec);
                        return true;
                    }
                }
            }

            if (_clipNames.Count > 0)
            {
                Play(_clipNames[0], true, fadeSec);
                return true;
            }

            return false;
        }

        public void Play(string clipName, bool loop, float fadeSec = 0.2f)
        {
            if (_disposed || _animation == null) return;
            if (string.IsNullOrEmpty(clipName) || !_clips.TryGetValue(clipName, out AnimationClip clip) || clip == null)
            {
                Debug.LogWarning($"[PlayableAnimDriver] Clip not found: '{clipName}'");
                return;
            }

            UnityEngine.AnimationState state = _animation[clipName];
            if (state == null)
            {
                Debug.LogWarning($"[PlayableAnimDriver] AnimationState missing: '{clipName}'");
                return;
            }

            bool hadPrevious = !string.IsNullOrEmpty(CurrentClip)
                               && !string.Equals(CurrentClip, clipName, StringComparison.OrdinalIgnoreCase)
                               && _animation.IsPlaying(CurrentClip);

            _autoReturnToIdle = true;
            _seekPaused = false;
            state.wrapMode = loop ? WrapMode.Loop : UnityEngine.WrapMode.ClampForever;
            state.time = 0f;
            state.speed = _paused ? 0f : 1f;
            state.weight = 1f;
            state.enabled = true;

            CurrentClip = clipName;
            CurrentTime = 0f;
            _currentLoop = loop;
            _currentClipLength = Mathf.Max(0.001f, clip.length);

            bool wasDisabled = !_animation.enabled;
            if (wasDisabled) _animation.enabled = true;

            if (!_frozen && hadPrevious && fadeSec > 0.001f)
            {
                _animation.CrossFade(clipName, fadeSec, UnityEngine.PlayMode.StopSameLayer);
            }
            else
            {
                _animation.Stop();
                _animation.Play(clipName, PlayMode.StopSameLayer);
                if (_frozen)
                    _animation.Sample();
            }

            _postFix?.Apply();

            if (_frozen)
                _animation.enabled = false;
        }

        /// <summary>
        /// v21: 带"播完是否回 Idle"与起始时间的一次性播放（/api/play-clip 与点击互动共用）。
        /// loop=true 时永久循环，returnToIdle 不生效。startTimeSec &lt; 0 表示从头播放。
        /// </summary>
        public void PlayEx(string clipName, bool loop, float fadeSec, bool returnToIdle, float startTimeSec = -1f)
        {
            Play(clipName, loop, fadeSec);
            if (_disposed || _animation == null || string.IsNullOrEmpty(CurrentClip)) return;
            _autoReturnToIdle = returnToIdle;

            if (startTimeSec >= 0f)
            {
                AnimationState state = _animation[CurrentClip];
                if (state == null) return;
                float clamped = Mathf.Clamp(startTimeSec, 0f, _currentClipLength);
                state.time = clamped;
                state.speed = _paused ? 0f : 1f;
                CurrentTime = clamped;
                _seekPaused = false;
                _postFix?.Apply();
            }
        }

        /// <summary>大小写无关解析已注册 clip 名，返回驱动内实际拼写；找不到返回 null。</summary>
        public string ResolveClipName(string clipName)
        {
            if (string.IsNullOrEmpty(clipName)) return null;
            for (int i = 0; i < _clipNames.Count; i++)
            {
                if (string.Equals(_clipNames[i], clipName, StringComparison.OrdinalIgnoreCase))
                    return _clipNames[i];
            }
            return null;
        }

        public void SeekTime(float timeSec)
        {
            if (_disposed || _animation == null || string.IsNullOrEmpty(CurrentClip)) return;

            AnimationState state = _animation[CurrentClip];
            if (state == null) return;

            bool wasDisabled = !_animation.enabled;
            if (wasDisabled) _animation.enabled = true;

            float clamped = Mathf.Clamp(timeSec, 0f, _currentClipLength);
            state.time = clamped;
            state.speed = 0f;
            _animation.Sample();
            CurrentTime = clamped;
            _seekPaused = true;

            _postFix?.Apply();

            if (_frozen)
                _animation.enabled = false;
        }

        public void SetPaused(bool paused)
        {
            _paused = paused;
            if (!paused) _seekPaused = false;
            if (_disposed || _animation == null || string.IsNullOrEmpty(CurrentClip)) return;

            AnimationState state = _animation[CurrentClip];
            if (state != null) state.speed = (_paused || _seekPaused) ? 0f : 1f;
        }

        public void SetFrozen(bool frozen)
        {
            _frozen = frozen;
            if (_disposed || _animation == null) return;
            // 物理冻结态禁用 Legacy Animation 每帧自动回写，防止覆盖 StepPhysicsDeterministic 算出的 SpringBone 姿态
            _animation.enabled = !frozen;
        }

        public void Tick(float deltaTime)
        {
            if (_disposed || _animation == null || string.IsNullOrEmpty(CurrentClip)) return;

            AnimationState state = _animation[CurrentClip];
            if (state == null) return;

            // Legacy Animation WrapMode.Loop 下 state.time 会单调无限递增，需按剪辑时长取模，
            // 否则依赖 CurrentTime 采样的循环表情轨在首轮播完后会永远卡死在最后一帧。
            CurrentTime = _currentLoop && _currentClipLength > 1e-4f
                ? Mathf.Repeat(state.time, _currentClipLength)
                : state.time;

            // PosePostFix 必须在动画写入之后再执行，否则会被动画系统覆盖
            _postFix?.Apply();

            if (_paused || _seekPaused || _currentLoop) return;
            if (CurrentTime < _currentClipLength - ClipEndEpsilon) return;

            // 非循环动作播放结束 → 回落 defaultIdle（v21: 用 ReturnFadeSec 平滑淡回；returnToIdle=false 停末帧）
            if (_autoReturnToIdle && PlayDefaultIdle(_returnFadeSec))
            {
                _paused = false;
            }
            else
            {
                state.time = _currentClipLength;
                state.speed = 0f;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            if (_animation != null)
            {
                _animation.Stop();
                for (int i = 0; i < _clipNames.Count; i++)
                {
                    _animation.RemoveClip(_clipNames[i]);
                }
            }

            _clips.Clear();
            _clipNames.Clear();
        }
    }
}
