using System;
using DeskPet.Animation;
using DeskPet.Loaders;
using UnityEngine;

namespace DeskPet.Platform.Win32
{
    /// <summary>
    /// T4.3 桌面轻交互控制器：区分左键短点与窗口拖拽（位移 &lt; 6px 且按住 &lt; 0.25s），
    /// 按点击区域（头部/上身/下身）触发对应互动动作与表情预设，并在回到待机时自动复原表情。
    /// </summary>
    public sealed class PetInteractionController : MonoBehaviour
    {
        private PetCharacterManager _manager;
        private Camera _camera;
        private Win32WindowController _window;

        private bool _pointerDown;
        private float _downTime;
        private Vector2 _downScreenPos;
        private int _bodyCycle;
        private int _lowerCycle;
        private bool _hasTriggeredExpr;
        private string _triggeredClip;

        private const float MaxClickDurationSec = 0.26f;
        private const float MaxClickMovePx = 6f;

        private static readonly string[] BodyClips = { "Stretch", "TouchPocket", "CameraLook", "CameraAround" };
        private static readonly string[] LowerClips = { "TouchGun", "Ending", "NormalSkill" };

        public void Initialize(PetCharacterManager manager, Camera cam, Win32WindowController window = null)
        {
            if (_window != null) _window.OnShortClick -= HandleShortClick;
            _manager = manager;
            _camera = cam;
            _window = window;
            if (_window != null) _window.OnShortClick += HandleShortClick;
        }

        private void OnDestroy()
        {
            if (_window != null) _window.OnShortClick -= HandleShortClick;
            _window = null;
        }

        private void HandleShortClick(Vector2 mousePos)
        {
            if (_manager == null || _manager.IsPaused || _manager.PhysicsFrozen || _manager.Current == null) return;
            TriggerRegionInteraction(mousePos);
        }

        private void Update()
        {
            if (_manager == null || _manager.IsPaused || _manager.PhysicsFrozen || _manager.Current == null) return;

            // 互动动作播完自动回到待机后，释放临时静态表情覆盖（优先交还原生待机表情轨，而非锁死 neutral）
            if (_hasTriggeredExpr)
            {
                string cur = _manager.Current.Animation?.CurrentClip;
                if (!string.IsNullOrEmpty(cur) && !string.Equals(cur, _triggeredClip, StringComparison.OrdinalIgnoreCase))
                {
                    _hasTriggeredExpr = false;
                    _triggeredClip = null;
                    if (_manager.Current.Expression is HybridExpressionDriver hd)
                        hd.ReleasePresetOverride();
                    else
                        _manager.Current.Expression?.SetPreset("neutral", 1f);
                }
            }

            // 有 Win32WindowController 时统一由其物理屏幕坐标死区派发 OnShortClick，避免快速短拖误判为点击
            if (_window != null) return;

            if (Input.GetMouseButtonDown(0))
            {
                _pointerDown = true;
                _downTime = Time.unscaledTime;
                _downScreenPos = Input.mousePosition;
            }
            else if (Input.GetMouseButtonUp(0) && _pointerDown)
            {
                _pointerDown = false;
                float held = Time.unscaledTime - _downTime;
                float moved = Vector2.Distance(_downScreenPos, (Vector2)Input.mousePosition);
                if (held <= MaxClickDurationSec && moved <= MaxClickMovePx)
                {
                    TriggerRegionInteraction(Input.mousePosition);
                }
            }
        }

        private void TriggerRegionInteraction(Vector2 mousePos)
        {
            PetCharacterInstance inst = _manager.Current;
            var driver = inst?.Animation as PlayableAnimDriver;
            if (driver == null) return;

            // v21: 非 GFL2 优先走 manifest 互动动作轮换（trigger:"interaction"，或无任何显式 trigger 时回退到
            // 除 defaultIdle 外的可解析动作 Idle2/Wave/Action01/Happy...）。GFL2 保持 v20 原有分区点击逻辑不变。
            if (!string.Equals(inst.Manifest?.game, "gfl2", StringComparison.OrdinalIgnoreCase) &&
                inst.Interaction != null && inst.Interaction.TryTriggerFromClick())
            {
                inst.Physics?.ResetSpringState();
                inst.SyncAttachmentsForClip(inst.Interaction.LastTriggeredClip);
                return;
            }

            float normY = ComputeCharacterNormalizedHeight(inst, mousePos);
            string clip = null;
            string expr = "smile";

            if (normY >= 0.72f)
            {
                clip = PickExistingClip(driver, "TouchHead", "CameraLook");
                expr = "happy";
            }
            else if (normY >= 0.36f)
            {
                string preferred = BodyClips[_bodyCycle++ % BodyClips.Length];
                clip = PickExistingClip(driver, preferred, "Stretch", "TouchPocket", "TouchHead");
                expr = preferred == "CameraLook" ? "surprised" : "smile";
            }
            else
            {
                string preferred = LowerClips[_lowerCycle++ % LowerClips.Length];
                clip = PickExistingClip(driver, preferred, "TouchGun", "Ending", "TouchHead");
                expr = preferred == "NormalSkill" ? "angry" : "smile";
            }

            if (string.IsNullOrEmpty(clip)) return;

            driver.Play(clip, false, 0.18f);
            inst.Physics?.ResetSpringState();
            inst.SyncAttachmentsForClip(clip);
            // 若该动作自带原生 BlendShape 表情轨（anim_expressions.json），释放静态预设覆盖让原生表情动画自然播放；
            // 仅在无原生表情轨的动作上回退静态表情预设。
            if (inst.Expression is HybridExpressionDriver facial && facial.HasClipTrack(clip))
            {
                facial.ReleasePresetOverride();
                _hasTriggeredExpr = false;
                _triggeredClip = null;
            }
            else
            {
                inst.Expression?.SetPreset(expr, 1f);
                _hasTriggeredExpr = true;
                _triggeredClip = clip;
            }
        }

        private float ComputeCharacterNormalizedHeight(PetCharacterInstance inst, Vector2 mousePos)
        {
            Camera cam = _camera != null ? _camera : Camera.main;
            if (cam == null) return Mathf.Clamp01(mousePos.y / Mathf.Max(1f, Screen.height));

            Bounds b = inst.ComputeBodyBounds();
            Vector3 topScreen = cam.WorldToScreenPoint(new Vector3(b.center.x, b.max.y, b.center.z));
            Vector3 botScreen = cam.WorldToScreenPoint(new Vector3(b.center.x, b.min.y, b.center.z));
            float span = Mathf.Max(20f, topScreen.y - botScreen.y);
            return Mathf.Clamp01((mousePos.y - botScreen.y) / span);
        }

        private static string PickExistingClip(PlayableAnimDriver driver, params string[] candidates)
        {
            var clips = driver.ClipNames;
            if (clips == null || clips.Count == 0) return null;
            for (int c = 0; c < candidates.Length; c++)
            {
                string target = candidates[c];
                if (string.IsNullOrEmpty(target)) continue;
                for (int i = 0; i < clips.Count; i++)
                {
                    if (string.Equals(clips[i], target, StringComparison.OrdinalIgnoreCase))
                        return clips[i];
                }
            }
            return null;
        }
    }
}
