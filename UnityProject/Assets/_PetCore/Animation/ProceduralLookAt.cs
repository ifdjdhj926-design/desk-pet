using System;
using System.Text.RegularExpressions;
using DeskPet.Loaders;
using DeskPet.Physics;
using DeskPet.Platform.Win32;
using UnityEngine;

namespace DeskPet.Animation
{
    /// <summary>
    /// T4.3 头部/颈部平滑鼠标视线跟随：
    /// 待机状态下平滑转向桌面光标（严格限制安全偏航/俯仰角，不扭断脖子），
    /// 播放非待机大动作或物理冻结 QA 模式下自动淡出权重至 0。
    /// </summary>
    [DefaultExecutionOrder(-10)]
    public sealed class ProceduralLookAt : MonoBehaviour
    {
        public bool Enabled { get; set; } = true;

        private PetCharacterManager _manager;
        private Win32WindowController _window;

        private PetCharacterInstance _boundInst;
        private Transform _headBone;
        private Transform _neckBone;

        private float _currentYaw;
        private float _currentPitch;
        private float _weight;
        private Quaternion _neckApplied = Quaternion.identity;
        private Quaternion _headApplied = Quaternion.identity;
        private Quaternion _neckResult = Quaternion.identity;
        private Quaternion _headResult = Quaternion.identity;

        private const float MaxYawDeg = 22f;
        private const float MaxPitchDeg = 13f;
        private const float SmoothSpeed = 6.5f;

        public void Initialize(PetCharacterManager manager, Win32WindowController window, bool defaultEnabled)
        {
            _manager = manager;
            _window = window;
            Enabled = defaultEnabled;
        }

        private void LateUpdate()
        {
            if (_manager == null || _manager.IsPaused || _manager.PhysicsFrozen) return;

            PetCharacterInstance inst = _manager.Current;
            if (inst == null || inst.IsDisposed || inst.Root == null)
            {
                _boundInst = null;
                _headBone = null;
                _neckBone = null;
                return;
            }

            if (_boundInst != inst)
            {
                _boundInst = inst;
                _headBone = FindBone(inst.Root, BoneNameMatcher.HeadRe, HumanBodyBones.Head);
                _neckBone = FindBone(inst.Root, BoneNameMatcher.NeckRe, HumanBodyBones.Neck);
                _currentYaw = 0f;
                _currentPitch = 0f;
                _weight = 0f;
                _neckApplied = Quaternion.identity;
                _headApplied = Quaternion.identity;
                _neckResult = Quaternion.identity;
                _headResult = Quaternion.identity;
            }

            if (_headBone == null) return;

            // LateUpdate runs after the legacy Animation evaluates. If the current clip does not
            // animate the head/neck, last frame's world-space offset persisted: undo it using the
            // exact result we wrote so the offset can never accumulate. If the clip overwrote the
            // bone this frame, its rotation no longer matches the saved result and we leave it intact.
            // Head must be undone before neck: the neck is the head's parent.
            UndoAppliedOffsetIfPersisted(_headBone, _headApplied, _headResult);
            UndoAppliedOffsetIfPersisted(_neckBone, _neckApplied, _neckResult);
            _headApplied = Quaternion.identity;
            _neckApplied = Quaternion.identity;
            _headResult = Quaternion.identity;
            _neckResult = Quaternion.identity;

            float dt = Mathf.Min(Time.deltaTime, 0.05f);
            bool active = Enabled && IsIdleClip(inst);
            float targetWeight = active ? 1f : 0f;
            _weight = Mathf.MoveTowards(_weight, targetWeight, dt * 3.5f);
            if (_weight <= 0.001f)
            {
                _currentYaw = 0f;
                _currentPitch = 0f;
                return;
            }

            float targetYaw = 0f;
            float targetPitch = 0f;

            if (active && TryGetCursorNormalizedOffset(out float nx, out float ny))
            {
                targetYaw = Mathf.Clamp(nx, -1f, 1f) * MaxYawDeg;
                targetPitch = Mathf.Clamp(ny, -1f, 1f) * MaxPitchDeg;
            }

            float blend = 1f - Mathf.Exp(-SmoothSpeed * dt);
            _currentYaw = Mathf.Lerp(_currentYaw, targetYaw, blend);
            _currentPitch = Mathf.Lerp(_currentPitch, targetPitch, blend);

            float appliedYaw = _currentYaw * _weight;
            float appliedPitch = _currentPitch * _weight;

            if (_neckBone != null)
            {
                ApplyWorldOffset(_neckBone, appliedYaw * 0.35f, appliedPitch * 0.35f, out _neckApplied, out _neckResult);
                ApplyWorldOffset(_headBone, appliedYaw * 0.65f, appliedPitch * 0.65f, out _headApplied, out _headResult);
            }
            else
            {
                ApplyWorldOffset(_headBone, appliedYaw, appliedPitch, out _headApplied, out _headResult);
            }
        }

        private static void UndoAppliedOffsetIfPersisted(Transform bone, Quaternion applied, Quaternion result)
        {
            if (bone == null || applied == Quaternion.identity) return;
            if (Quaternion.Angle(bone.rotation, result) > 0.05f) return; // animation rewrote this bone
            bone.rotation = Quaternion.Inverse(applied) * bone.rotation;
        }

        private static void ApplyWorldOffset(Transform bone, float yawDeg, float pitchDeg, out Quaternion applied, out Quaternion result)
        {
            Camera cam = Camera.main;
            Vector3 upAxis = cam != null ? cam.transform.up : Vector3.up;
            Vector3 rightAxis = cam != null ? cam.transform.right : Vector3.right;
            Quaternion delta = Quaternion.AngleAxis(-yawDeg, upAxis) * Quaternion.AngleAxis(pitchDeg, rightAxis);
            bone.rotation = delta * bone.rotation;
            applied = delta;
            result = bone.rotation;
        }

        private bool TryGetCursorNormalizedOffset(out float nx, out float ny)
        {
            nx = 0f;
            ny = 0f;

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            if (!Win32Native.GetCursorPos(out Win32Native.POINT pt)) return false;
            int refX = Screen.currentResolution.width / 2;
            int refY = Screen.currentResolution.height / 2;
            float rangeX = 520f;
            float rangeY = 420f;
            if (_window != null && _window.Hwnd != IntPtr.Zero)
            {
                if (Win32Native.GetWindowRect(_window.Hwnd, out Win32Native.RECT rect))
                {
                    refX = (rect.Left + rect.Right) / 2;
                    refY = rect.Top + (rect.Bottom - rect.Top) / 4;
                }
                Win32Native.RECT work = Win32Native.GetWorkArea(_window.Hwnd);
                if (work.Width > 0 && work.Height > 0)
                {
                    rangeX = Mathf.Max(360f, work.Width * 0.35f);
                    rangeY = Mathf.Max(280f, work.Height * 0.35f);
                }
            }
            nx = Mathf.Clamp((pt.X - refX) / rangeX, -1f, 1f);
            ny = Mathf.Clamp((pt.Y - refY) / rangeY, -1f, 1f);
            return true;
#else
            Vector3 mp = Input.mousePosition;
            nx = Mathf.Clamp((mp.x / Mathf.Max(1f, Screen.width) - 0.5f) * 2f, -1f, 1f);
            ny = Mathf.Clamp((0.75f - mp.y / Mathf.Max(1f, Screen.height)) * 2f, -1f, 1f);
            return true;
#endif
        }

        private static bool IsIdleClip(PetCharacterInstance inst)
        {
            string clip = inst.Animation?.CurrentClip;
            if (string.IsNullOrEmpty(clip)) return true;
            string defIdle = inst.Manifest?.animation?.defaultIdle;
            if (!string.IsNullOrEmpty(defIdle) && string.Equals(clip, defIdle, StringComparison.OrdinalIgnoreCase))
                return true;
            return clip.IndexOf("Idle", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static Transform FindBone(GameObject root, Regex pattern, HumanBodyBones humanFallback)
        {
            Transform[] all = root.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] != null && pattern.IsMatch(all[i].name))
                    return all[i];
            }

            Animator anim = root.GetComponentInChildren<Animator>(true);
            if (anim != null && anim.isHuman)
            {
                Transform hb = anim.GetBoneTransform(humanFallback);
                if (hb != null) return hb;
            }
            return null;
        }
    }
}
