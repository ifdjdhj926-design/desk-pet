using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using DeskPet.Loaders;
using UnityEngine;

namespace DeskPet.Animation
{
    /// <summary>
    /// 姿势后处理修正（T1.2）：处理 manifest.animation.postFixes 中的
    /// hideBonePatterns / scaleZeroBonePatterns / auxArmScale / fingerCurl。
    /// 在动画采样后的 LateUpdate 或 Tick 末尾调用 Apply()。
    /// </summary>
    public sealed class PosePostFix
    {
        private sealed class FingerBoneEntry
        {
            public Transform Bone;
            public Quaternion LastAnimatedLocalRot;
            public bool HasLastRot;
            public float CurlDeg;
        }

        private readonly List<Transform> _scaleZeroBones = new List<Transform>();
        private readonly List<Renderer> _hiddenRenderers = new List<Renderer>();
        private readonly List<Transform> _auxArmBones = new List<Transform>();
        private readonly List<FingerBoneEntry> _fingerBones = new List<FingerBoneEntry>();

        private readonly float _auxArmScale;
        private readonly bool _fingerCurlEnabled;
        private readonly float _fingerStaticThresholdDeg;

        private static readonly Regex DefaultAuxArmRe = new Regex(
            @"(^|_)(Aux|Prop|Weapon|Attach|SubArm|MechArm|Gun|Sword)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex DefaultFingerRe = new Regex(
            @"(Thumb|Index|Middle|Ring|Pinky|Little|Finger)[_\-]?(0?[123]|Proximal|Intermediate|Distal)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public PosePostFix(GameObject root, PetManifest manifest)
        {
            PetManifest.PostFixSection cfg = manifest?.animation?.postFixes;
            _auxArmScale = cfg != null ? cfg.auxArmScale : 1f;
            _fingerCurlEnabled = cfg?.fingerCurl != null && cfg.fingerCurl.enabled;
            _fingerStaticThresholdDeg = cfg?.fingerCurl != null ? Mathf.Max(0.01f, cfg.fingerCurl.staticThresholdDeg) : 1f;

            if (root == null || cfg == null) return;

            List<Regex> hideRe = CompilePatterns(cfg.hideBonePatterns);
            List<Regex> scaleZeroRe = CompilePatterns(cfg.scaleZeroBonePatterns);
            List<Regex> fingerRe = CompilePatterns(cfg.fingerCurl?.bonePatterns);

            float curlDeg = cfg.fingerCurl != null ? cfg.fingerCurl.curlDeg : 8f;
            bool checkAuxArm = !Mathf.Approximately(_auxArmScale, 1f);

            var protectedBones = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (manifest?.entry?.attachments != null)
            {
                for (int a = 0; a < manifest.entry.attachments.Count; a++)
                {
                    string ab = manifest.entry.attachments[a]?.attachBone;
                    if (!string.IsNullOrEmpty(ab)) protectedBones.Add(ab);
                }
            }

            Transform[] transforms = root.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < transforms.Length; i++)
            {
                Transform t = transforms[i];
                if (t == null) continue;

                if (!protectedBones.Contains(t.name) && MatchesAny(t.name, hideRe))
                {
                    _scaleZeroBones.Add(t);
                    Renderer[] childRenderers = t.GetComponentsInChildren<Renderer>(true);
                    for (int r = 0; r < childRenderers.Length; r++)
                    {
                        if (childRenderers[r] != null)
                        {
                            childRenderers[r].enabled = false;
                            _hiddenRenderers.Add(childRenderers[r]);
                        }
                    }
                    continue;
                }

                if (MatchesAny(t.name, scaleZeroRe))
                {
                    _scaleZeroBones.Add(t);
                }

                if (checkAuxArm && DefaultAuxArmRe.IsMatch(t.name))
                {
                    _auxArmBones.Add(t);
                }

                if (_fingerCurlEnabled)
                {
                    bool isFinger = fingerRe.Count > 0 ? MatchesAny(t.name, fingerRe) : DefaultFingerRe.IsMatch(t.name);
                    if (isFinger)
                    {
                        _fingerBones.Add(new FingerBoneEntry
                        {
                            Bone = t,
                            CurlDeg = curlDeg,
                            HasLastRot = false,
                        });
                    }
                }
            }
        }

        public void Apply()
        {
            for (int i = 0; i < _scaleZeroBones.Count; i++)
            {
                Transform t = _scaleZeroBones[i];
                if (t != null) t.localScale = Vector3.zero;
            }

            if (!Mathf.Approximately(_auxArmScale, 1f))
            {
                Vector3 s = Vector3.one * Mathf.Max(0f, _auxArmScale);
                for (int i = 0; i < _auxArmBones.Count; i++)
                {
                    Transform t = _auxArmBones[i];
                    if (t != null) t.localScale = s;
                }
            }

            if (_fingerCurlEnabled && _fingerBones.Count > 0)
            {
                for (int i = 0; i < _fingerBones.Count; i++)
                {
                    FingerBoneEntry entry = _fingerBones[i];
                    if (entry.Bone == null) continue;

                    Quaternion animRot = entry.Bone.localRotation;
                    bool isStatic = !entry.HasLastRot || Quaternion.Angle(entry.LastAnimatedLocalRot, animRot) <= _fingerStaticThresholdDeg;
                    entry.LastAnimatedLocalRot = animRot;
                    entry.HasLastRot = true;

                    if (isStatic)
                    {
                        // 仅对未受动画驱动的僵直手指施加轻量自然弯曲（Z 轴内扣）
                        entry.Bone.localRotation = animRot * Quaternion.Euler(0f, 0f, entry.CurlDeg);
                    }
                }
            }
        }

        private static List<Regex> CompilePatterns(List<string> patterns)
        {
            var list = new List<Regex>();
            if (patterns == null) return list;

            for (int i = 0; i < patterns.Count; i++)
            {
                string pat = patterns[i];
                if (string.IsNullOrEmpty(pat)) continue;
                try
                {
                    list.Add(new Regex(pat, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
                }
                catch (ArgumentException ex)
                {
                    Debug.LogWarning($"[PosePostFix] Invalid regex '{pat}': {ex.Message}");
                }
            }
            return list;
        }

        private static bool MatchesAny(string name, List<Regex> regexes)
        {
            if (string.IsNullOrEmpty(name) || regexes == null || regexes.Count == 0) return false;
            for (int i = 0; i < regexes.Count; i++)
            {
                if (regexes[i].IsMatch(name)) return true;
            }
            return false;
        }
    }
}
