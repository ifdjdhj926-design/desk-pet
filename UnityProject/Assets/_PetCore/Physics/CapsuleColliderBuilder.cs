using System;
using System.Collections.Generic;
using DeskPet.Loaders;
using Unity.Mathematics;
using UnityEngine;

namespace DeskPet.Physics
{
    public struct TaperedCapsule
    {
        public float3 A;
        public float3 B;
        public float RadiusA;
        public float RadiusB;
        /// <summary>0=PelvisSphere, 1=Thigh, 2=Calf, 3=HeadSphere, 4=UpperArm, 5=ChestSphere</summary>
        public int Kind;
    }

    /// <summary>
    /// 自动从角色骨骼扫描并生成身体锥形胶囊碰撞体（T2.1）。
    /// 下半身（骨盆+双大腿+双小腿）与上半身（头+额头+胸+双上臂）分离标识，
    /// 供 XPBD 裙摆与 SpringBone 头发/飘带/裙摆共用。
    /// <para>
    /// 候选优先级：SkinnedMeshRenderer.bones 里的真实形变骨骼 &gt; 层级中其余同名 Transform &gt;
    /// Humanoid Avatar（Animator.GetBoneTransform / HumanBodyBones）。
    /// 骨盆、腿骨缺失时按双大腿中点 / 父骨方向外推兜底，保证标准角色 colliders &gt;= 5 不漏配。
    /// </para>
    /// </summary>
    public sealed class CapsuleColliderBuilder
    {
        /// <summary>manifest 未给出 pelvisRadius 时的默认值，同时作为其余半径/偏移的缩放基准。</summary>
        public const float DefaultPelvisRadius = 0.075f;

        public Transform Pelvis, Spine, Neck, Head;
        public Transform ThighL, CalfL, FootL;
        public Transform ThighR, CalfR, FootR;
        public Transform UpperArmL, ForearmL, UpperArmR, ForearmR;
        // v22.4 WuWa golden-body forearm/cuff capsule far endpoint.
        public Transform HandL, HandR;
        /// <summary>v22.4 WuWa-only: measured body height H in metres. 0 = disabled (legacy radii, every other game).</summary>
        public float WuwaCharHeight;
        /// <summary>v22.12 WuWa-only: opt-in mesh-fitted unified full-body capsule set (0 impact on non-WuWa games).</summary>
        public bool WuwaAntiClipEnabled;
        // Derived from WuwaCharHeight at the top of UpdateWorldCapsules; 0 = legacy radius formulas below are unchanged.
        private float _goldH;
        private const float GoldClothThickness = 0.006f;

        // v22.12 WuWa-only bind-pose mesh-fitted anatomical radii (computed once at load; 0 allocation per frame).
        private bool _wuwaMeshFitted;
        private float _fitPelvisR;
        private float _fitTorsoTopR, _fitTorsoBotR;
        private float _fitThighTopR, _fitThighBotR;
        private float _fitCalfTopR, _fitCalfBotR;
        private float _fitUpperArmTopR, _fitUpperArmBotR;
        private float _fitForearmTopR, _fitForearmBotR;
        // v22.12-fix1: real un-shrunk skin-surface radii (85th percentile, 0 shrink) for QA skinned-mesh penetration audit.
        private float _auditPelvisR;
        private float _auditThighTopR, _auditThighBotR;
        private float _auditCalfTopR, _auditCalfBotR;

        internal float FitPelvisRadius => _wuwaMeshFitted ? _fitPelvisR : 0.072f;
        internal float FitTorsoTopRadius => _wuwaMeshFitted ? _fitTorsoTopR : 0.078f;
        internal float FitTorsoBotRadius => _wuwaMeshFitted ? _fitTorsoBotR : 0.068f;
        internal float FitThighTopRadius => _wuwaMeshFitted ? _fitThighTopR : 0.062f;
        internal float FitThighBotRadius => _wuwaMeshFitted ? _fitThighBotR : 0.048f;
        internal float FitCalfTopRadius => _wuwaMeshFitted ? _fitCalfTopR : 0.045f;
        internal float FitCalfBotRadius => _wuwaMeshFitted ? _fitCalfBotR : 0.032f;

        public readonly List<TaperedCapsule> ActiveCapsules = new List<TaperedCapsule>();
        public readonly List<TaperedCapsule> UpperBodyCapsules = new List<TaperedCapsule>();
        public readonly List<TaperedCapsule> SkirtCapsules = new List<TaperedCapsule>();
        /// <summary>v22.12 WuWa-only: deterministic fixed-order full-body capsule set (head/neck/torso/pelvis/thighs/calves/shoulders/arms/forearms).</summary>
        public readonly List<TaperedCapsule> WuwaFullBodyCapsules = new List<TaperedCapsule>();

        // Root_M 等弱骨盆候选：仅在其他骨盆候选全缺失时才启用。
        private Transform _pelvisFallbackCandidate;
        private bool _pelvisFromFallback;
        private Transform _upperArmLFallback;
        private Transform _upperArmRFallback;
        private float _cachedHipHalf = 0.0625f;
        private float _cachedUpperScale = 0.90f;
        // v22.5: true once ScanSkeleton() really scanned this instance's skeleton (false = ctor skipped it because
        // manifest.physics.colliders.autoGenerate was false).
        private bool _skeletonScanned;
        // v22.5 SCSP engine auto-chain handshake: SpringBoneRigBuilder.Build (called from the CompositePhysicsRig ctor
        // right after the autoGenerate-gated scan block) registers a bind-pose snapshot; the FIRST UpdateWorldCapsules
        // for the SAME ColliderConfig object adopts it and builds the gentle capsule set instead of staying empty.
        private static CapsuleColliderBuilder _pendingAutoChainSnapshot;
        private static PetManifest.ColliderConfig _pendingAutoChainCfg;
        private static GameObject _pendingAutoChainRoot;
        private bool _autoChainForceLogged;

        // 绑定态缓存的 Head 局部解剖朝向（严格跟头骨旋转，避免低头/歪头/躺卧时头球错位导致刘海穿脑）
        private Vector3 _headUpLocal = Vector3.up;
        private Vector3 _headFwdLocal = Vector3.forward;
        private bool _hasHeadAxes;

        public void ScanSkeleton(GameObject root)
        {
            ResetSkeleton();
            _skeletonScanned = false;
            if (root == null) return;
            _skeletonScanned = true;

            Transform[] transforms = root.GetComponentsInChildren<Transform>(true);
            // Renderer.bones（SkinnedMeshRenderer.bones）里登记过的才是真正驱动蒙皮的骨骼，
            // 优先在其中匹配；道具骨、挂点、UniVRM 生成的 ControlRig 骨都不在此集合里。
            HashSet<Transform> deformBones = CollectDeformBones(root);

            ScanPass(transforms, deformBones, false);
            if (deformBones.Count > 0) ScanPass(transforms, deformBones, true);

            if (Pelvis == null && _pelvisFallbackCandidate != null)
            {
                Pelvis = _pelvisFallbackCandidate;
                _pelvisFromFallback = true;
            }
            if (UpperArmL == null && _upperArmLFallback != null) UpperArmL = _upperArmLFallback;
            if (UpperArmR == null && _upperArmRFallback != null) UpperArmR = _upperArmRFallback;

            ApplyHumanoidFallback(root, deformBones);

            // 缓存角色骨架的真实髋宽与肩宽比例（结构常量，无需每帧重算 Transform 距离）
            float hipDist = (ThighL != null && ThighR != null)
                ? Vector3.Distance(ThighL.position, ThighR.position)
                : 0.125f;
            _cachedHipHalf = Mathf.Clamp(hipDist * 0.5f, 0.045f, 0.085f);
            float shoulderDist = (UpperArmL != null && UpperArmR != null)
                ? Vector3.Distance(UpperArmL.position, UpperArmR.position)
                : 0.20f;
            _cachedUpperScale = Mathf.Clamp(shoulderDist / 0.225f, 0.72f, 1.05f);

            CacheHeadLocalAxes(root);
            // v22.6: Snowbreak unified head recognition (`socket_head` / hyphenated Bip001-Head) + anatomical head
            // frame / shoulder scale from Bip001-Pelvis + Bip001-L/R-UpperArm (fixes Head=null fallback and the
            // socket_head bindFwd=root.forward mis-classification of front bangs). Only head frame/scale change;
            // Pelvis/arms/thighs stay null so capsule generation is still head-only for Snowbreak.
            AugmentSnowbreakHeadFrame(root, deformBones);
        }

        /// <summary>v22.6: unified Snowbreak head recognition + head-frame fallback. Snowbreak UE Biped bones are
        /// hyphenated (Bip001-Head / Bip001-Pelvis / Bip001-L-UpperArm) so BoneNameMatcher never matches them; 13/16
        /// models only resolve the skinned hair parent `socket_head` via HeadRe (Pelvis/arms stay null -> bindUp=+Y,
        /// bindFwd=root.forward; but these GLBs are authored with the anatomical forward on a different axis, so the
        /// v22.1 front-bang classifier mis-fires); lyfe / lyfe_02 / marian resolve no Head at all. This augmentation:
        ///   - Head null -> Bip001-Head (runtime Kind3 head capsules now exist -> HeadAnchored + front-bang limit work);
        ///   - derives the anatomical head frame (bindUp = Head-Pelvis, bindFwd = Cross(up, LUpperArm-RUpperArm)) and the
        ///     upper scale from the real shoulder distance, converted into the Head bone's local space so
        ///     UpdateWorldCapsules follows the animated head;
        ///   - deliberately does NOT populate Pelvis/Spine/arms/thighs (capsule generation stays head-only for Snowbreak,
        ///     exactly like the 13 socket_head chars before -> no new body-capsule collisions).</summary>
        private void AugmentSnowbreakHeadFrame(GameObject root, HashSet<Transform> deformBones)
        {
            if (root == null) return;
            Transform sPelvis = null, sHead = null, sUpperL = null, sUpperR = null;
            bool sawSnowbreakNaming = false; // hyphenated Bip001-* / socket_head only (wuwa/zzz/endfield use other separators)
            Transform[] all = root.GetComponentsInChildren<Transform>(true);
            for (int pass = 0; pass < 2; pass++)
            {
                bool onlyDeform = pass == 0 && deformBones != null && deformBones.Count > 0;
                for (int i = 0; i < all.Length; i++)
                {
                    Transform t = all[i];
                    if (t == null || (onlyDeform && !deformBones.Contains(t))) continue;
                    if (!sawSnowbreakNaming)
                    {
                        string rawName = t.name ?? "";
                        if (rawName.IndexOf("Bip001-", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            rawName.IndexOf("Bip01-", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            IsSnowbreakSocketHeadName(rawName))
                            sawSnowbreakNaming = true;
                    }
                    string norm = NormalizeBoneName(t.name);
                    if (sPelvis == null && (norm == "bip001pelvis" || norm == "bip01pelvis" || norm == "bip001hips" || norm == "bip01hips")) sPelvis = t;
                    else if (sHead == null && (norm == "bip001head" || norm == "bip01head" || norm == "sockethead")) sHead = t;
                    else if (sUpperL == null && (norm == "bip001lupperarm" || norm == "bip01lupperarm")) sUpperL = t;
                    else if (sUpperR == null && (norm == "bip001rupperarm" || norm == "bip01rupperarm")) sUpperR = t;
                }
            }
            if (sPelvis == null || sHead == null || sUpperL == null || sUpperR == null) return; // not a Snowbreak Biped skeleton
            if (!sawSnowbreakNaming) return; // v22.6: never touch non-Snowbreak Biped skeletons (wuwa/zzz/endfield already resolve normally)

            bool headResolvedByFallback = false;
            bool headReplacedSocket = false;
            if (Head == null)
            {
                Head = sHead; // lyfe / lyfe_02 / marian: HeadRe was null -> Bip001-Head fallback
                headResolvedByFallback = true;
            }
            else if (IsSnowbreakSocketHeadName(Head.name) && !IsSnowbreakSocketHeadName(sHead.name))
            {
                // HeadRe matched the skinned hair attach joint `socket_head` (a rotated child of Bip001-Head: its local
                // rotation differs from the real head by ~120 deg on several models) while the hair chains of 6/16 are
                // parented to Bip001-Head directly (siblings of socket_head). IsDescendantOf(bone, socket_head) then
                // missed them -> no Snowbreak front-bang / head-local limit. Use the anatomical Bip001-Head uniformly
                // as Head (same position as socket_head) for the capsule frame and the front-bang descendant gate.
                Head = sHead;
                headReplacedSocket = true;
            }
            Vector3 up = Head.position - sPelvis.position;
            if (up.sqrMagnitude < 0.04f) up = Vector3.up;
            up.Normalize();
            Vector3 fwd = Vector3.Cross(up, sUpperL.position - sUpperR.position);
            if (fwd.sqrMagnitude < 1e-6f) fwd = Vector3.forward;
            fwd.Normalize();
            Vector3 hu = Head.InverseTransformDirection(up);
            Vector3 hf = Head.InverseTransformDirection(fwd);
            if (hu.sqrMagnitude > 1e-6f && hf.sqrMagnitude > 1e-6f)
            {
                _headUpLocal = hu.normalized;
                _headFwdLocal = hf.normalized;
                _hasHeadAxes = true;
            }
            float shoulderDist = Vector3.Distance(sUpperL.position, sUpperR.position);
            _cachedUpperScale = Mathf.Clamp(shoulderDist / 0.225f, 0.72f, 1.05f);
            Debug.Log("[CapsuleColliderBuilder] v22.6 snowbreak head frame unified: head=" + Head.name +
                      (headResolvedByFallback ? " (Bip001-Head fallback; HeadRe was null)" :
                       headReplacedSocket ? " (socket_head -> Bip001-Head unified head)" : " (socket_head)") +
                      " pelvis=" + sPelvis.name + " shoulderDist=" + shoulderDist.ToString("F3") +
                      " upperScale=" + _cachedUpperScale.ToString("F3") + " (bindUp=Head-Pelvis, bindFwd=Cross(up, L-R) -> Head local)");
        }

        /// <summary>v22.6: lowercase bone name without separator characters (Bip001-L-UpperArm -> bip001lupperarm).</summary>
        internal static string NormalizeBoneName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            var sb = new System.Text.StringBuilder(name.Length);
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (c == ' ' || c == '-' || c == '_' || c == '.' || c == ':') continue;
                sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        /// <summary>v22.6 unified Snowbreak head names: skinned hair parent `socket_head` or the UE Biped head bones.</summary>
        internal static bool IsSnowbreakHeadName(string n)
        {
            string norm = NormalizeBoneName(n);
            return norm == "sockethead" || norm == "bip001head" || norm == "bip01head";
        }

        internal static bool IsSnowbreakSocketHeadName(string n)
        {
            return NormalizeBoneName(n) == "sockethead";
        }

        internal static bool IsSnowbreakPelvisName(string n)
        {
            string norm = NormalizeBoneName(n);
            return norm == "bip001pelvis" || norm == "bip01pelvis" || norm == "bip001hips" || norm == "bip01hips";
        }

        internal static bool IsSnowbreakUpperArmName(string n, bool left)
        {
            string norm = NormalizeBoneName(n);
            return left ? (norm == "bip001lupperarm" || norm == "bip01lupperarm")
                        : (norm == "bip001rupperarm" || norm == "bip01rupperarm");
        }

        private void CacheHeadLocalAxes(GameObject root)
        {
            _headUpLocal = Vector3.up;
            _headFwdLocal = Vector3.forward;
            _hasHeadAxes = false;
            if (Head == null) return;

            Vector3 bindUp = ComputeBindUp();
            Vector3 bindFwd = ComputeBindForward(root, bindUp);
            Vector3 hu = Head.InverseTransformDirection(bindUp);
            Vector3 hf = Head.InverseTransformDirection(bindFwd);
            if (hu.sqrMagnitude > 1e-6f && hf.sqrMagnitude > 1e-6f)
            {
                _headUpLocal = hu.normalized;
                _headFwdLocal = hf.normalized;
                _hasHeadAxes = true;
            }
        }

        private Vector3 ComputeBindUp()
        {
            if (Head != null && Pelvis != null)
            {
                Vector3 hp = Head.position - Pelvis.position;
                if (hp.sqrMagnitude > 0.04f) return hp.normalized;
            }
            return Vector3.up;
        }

        private Vector3 ComputeBindForward(GameObject root, Vector3 bindUp)
        {
            // Unity 左手坐标系中 Cross(up, left - right) 恒指向角色解剖正前方（与模型朝 +Z 或 -Z 无关）
            if (UpperArmL != null && UpperArmR != null)
            {
                Vector3 f = Vector3.Cross(bindUp, UpperArmL.position - UpperArmR.position);
                if (f.sqrMagnitude > 1e-6f) return f.normalized;
            }
            if (ThighL != null && ThighR != null)
            {
                Vector3 f = Vector3.Cross(bindUp, ThighL.position - ThighR.position);
                if (f.sqrMagnitude > 1e-6f) return f.normalized;
            }
            return root != null ? root.transform.forward : Vector3.forward;
        }

        private void ResetSkeleton()
        {
            Pelvis = Spine = Neck = Head = null;
            ThighL = CalfL = FootL = null;
            ThighR = CalfR = FootR = null;
            UpperArmL = ForearmL = UpperArmR = ForearmR = null;
            HandL = HandR = null;
            _pelvisFallbackCandidate = null;
            _pelvisFromFallback = false;
            _upperArmLFallback = null;
            _upperArmRFallback = null;
            _headUpLocal = Vector3.up;
            _headFwdLocal = Vector3.forward;
            _hasHeadAxes = false;
        }

        /// <summary>按名字扫描骨骼；allowNonDeform == false 时只接受 bones[] 里的形变骨骼。</summary>
        private void ScanPass(Transform[] transforms, HashSet<Transform> deformBones, bool allowNonDeform)
        {
            for (int i = 0; i < transforms.Length; i++)
            {
                Transform t = transforms[i];
                if (t == null) continue;
                if (!allowNonDeform && deformBones.Count > 0 && !deformBones.Contains(t)) continue;

                string n = t.name;
                if (Pelvis == null && BoneNameMatcher.PelvisRe.IsMatch(n)) { Pelvis = t; continue; }
                if (_pelvisFallbackCandidate == null && BoneNameMatcher.PelvisFallbackRe.IsMatch(n)) { _pelvisFallbackCandidate = t; continue; }
                if (Spine == null && BoneNameMatcher.SpineRe.IsMatch(n)) { Spine = t; continue; }
                if (Neck == null && BoneNameMatcher.NeckRe.IsMatch(n)) { Neck = t; continue; }
                if (Head == null && BoneNameMatcher.HeadRe.IsMatch(n)) { Head = t; continue; }
                if (ThighL == null && BoneNameMatcher.ThighLRe.IsMatch(n)) { ThighL = t; continue; }
                if (ThighR == null && BoneNameMatcher.ThighRRe.IsMatch(n)) { ThighR = t; continue; }
                if (CalfL == null && BoneNameMatcher.CalfLRe.IsMatch(n)) { CalfL = t; continue; }
                if (CalfR == null && BoneNameMatcher.CalfRRe.IsMatch(n)) { CalfR = t; continue; }
                if (FootL == null && BoneNameMatcher.FootLRe.IsMatch(n)) { FootL = t; continue; }
                if (FootR == null && BoneNameMatcher.FootRRe.IsMatch(n)) { FootR = t; continue; }
                if (UpperArmL == null && BoneNameMatcher.UpperArmLRe.IsMatch(n)) { UpperArmL = t; continue; }
                if (UpperArmR == null && BoneNameMatcher.UpperArmRRe.IsMatch(n)) { UpperArmR = t; continue; }
                if (_upperArmLFallback == null && BoneNameMatcher.UpperArmLFallbackRe.IsMatch(n)) { _upperArmLFallback = t; continue; }
                if (_upperArmRFallback == null && BoneNameMatcher.UpperArmRFallbackRe.IsMatch(n)) { _upperArmRFallback = t; continue; }
                if (ForearmL == null && BoneNameMatcher.ForearmLRe.IsMatch(n)) { ForearmL = t; continue; }
                if (ForearmR == null && BoneNameMatcher.ForearmRRe.IsMatch(n)) { ForearmR = t; continue; }
                if (HandL == null && BoneNameMatcher.HandLRe.IsMatch(n)) { HandL = t; continue; }
                if (HandR == null && BoneNameMatcher.HandRRe.IsMatch(n)) HandR = t;
            }
        }

        private static HashSet<Transform> CollectDeformBones(GameObject root)
        {
            var set = new HashSet<Transform>();
            SkinnedMeshRenderer[] smrs = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            for (int i = 0; i < smrs.Length; i++)
            {
                SkinnedMeshRenderer smr = smrs[i];
                if (smr == null) continue;
                Transform[] bones = smr.bones;
                if (bones == null) continue;
                for (int b = 0; b < bones.Length; b++)
                {
                    if (bones[b] != null) set.Add(bones[b]);
                }
            }
            return set;
        }

        /// <summary>
        /// Humanoid Avatar 回退：UniVRM / Unity Humanoid 资产在骨骼名不规则时唯一可靠的映射来源。
        /// 只接受同时出现在 Renderer.bones 中的骨骼，避免拿到 UniVRM ControlRig 的镜像骨。
        /// </summary>
        private void ApplyHumanoidFallback(GameObject root, HashSet<Transform> deformBones)
        {
            if (root == null) return;
            if (Pelvis != null && Spine != null && Head != null &&
                ThighL != null && CalfL != null && FootL != null &&
                ThighR != null && CalfR != null && FootR != null &&
                UpperArmL != null && ForearmL != null && UpperArmR != null && ForearmR != null &&
                HandL != null && HandR != null)
            {
                return;
            }

            Animator animator = FindHumanoidAnimator(root, deformBones);
            if (animator == null) return;

            if (Pelvis == null || _pelvisFromFallback)
            {
                Transform hips = PickHumanoidBone(animator, deformBones, HumanBodyBones.Hips);
                if (hips != null)
                {
                    Pelvis = hips;
                    _pelvisFromFallback = false;
                }
            }

            if (Spine == null) Spine = PickHumanoidBone(animator, deformBones, HumanBodyBones.Chest, HumanBodyBones.UpperChest, HumanBodyBones.Spine);
            if (Head == null) Head = PickHumanoidBone(animator, deformBones, HumanBodyBones.Head);

            if (ThighL == null) ThighL = PickHumanoidBone(animator, deformBones, HumanBodyBones.LeftUpperLeg);
            if (CalfL == null) CalfL = PickHumanoidBone(animator, deformBones, HumanBodyBones.LeftLowerLeg);
            if (FootL == null) FootL = PickHumanoidBone(animator, deformBones, HumanBodyBones.LeftFoot);
            if (ThighR == null) ThighR = PickHumanoidBone(animator, deformBones, HumanBodyBones.RightUpperLeg);
            if (CalfR == null) CalfR = PickHumanoidBone(animator, deformBones, HumanBodyBones.RightLowerLeg);
            if (FootR == null) FootR = PickHumanoidBone(animator, deformBones, HumanBodyBones.RightFoot);

            if (UpperArmL == null) UpperArmL = PickHumanoidBone(animator, deformBones, HumanBodyBones.LeftUpperArm);
            if (ForearmL == null) ForearmL = PickHumanoidBone(animator, deformBones, HumanBodyBones.LeftLowerArm);
            if (UpperArmR == null) UpperArmR = PickHumanoidBone(animator, deformBones, HumanBodyBones.RightUpperArm);
            if (ForearmR == null) ForearmR = PickHumanoidBone(animator, deformBones, HumanBodyBones.RightLowerArm);
            if (HandL == null) HandL = PickHumanoidBone(animator, deformBones, HumanBodyBones.LeftHand);
            if (HandR == null) HandR = PickHumanoidBone(animator, deformBones, HumanBodyBones.RightHand);
        }

        private static Animator FindHumanoidAnimator(GameObject root, HashSet<Transform> deformBones)
        {
            Animator[] animators = root.GetComponentsInChildren<Animator>(true);
            Animator firstHumanoid = null;
            for (int i = 0; i < animators.Length; i++)
            {
                Animator a = animators[i];
                if (a == null || a.avatar == null || !a.avatar.isHuman) continue;
                if (firstHumanoid == null) firstHumanoid = a;

                Transform hips = a.GetBoneTransform(HumanBodyBones.Hips);
                if (hips != null && (deformBones.Count == 0 || deformBones.Contains(hips))) return a;
            }
            return firstHumanoid;
        }

        private static Transform PickHumanoidBone(Animator animator, HashSet<Transform> deformBones, params HumanBodyBones[] candidates)
        {
            if (animator == null || candidates == null) return null;
            for (int i = 0; i < candidates.Length; i++)
            {
                Transform bone = animator.GetBoneTransform(candidates[i]);
                if (bone == null) continue;
                if (deformBones.Count > 0 && !deformBones.Contains(bone)) continue;
                return bone;
            }
            return null;
        }

        /// <summary>
        /// 供 SpringBoneRigBuilder 在绑定态获取与 UpperBodyCapsules[0..1] 完全同源的头部/额头碰撞体，
        /// 无需改动 BurstXpbdCloth.cs 既有 Build 调用签名。
        /// </summary>
        /// <summary>v22.4: GFL2清单的 DarKovClothProfile 5 胶囊 profile（其余游戏一律 false，零回归）。</summary>
        internal static bool IsDarKov5(PetManifest.ColliderConfig cfg)
        {
            return cfg != null && string.Equals(cfg.capsuleProfile, "darkov5", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool TryComputeBindHeadCapsules(
            GameObject root,
            PetManifest.ColliderConfig cfg,
            out Transform headBone,
            out Vector3 bindUp,
            out Vector3 bindFwd,
            List<TaperedCapsule> outHeadCapsules)
        {
            headBone = null;
            bindUp = Vector3.up;
            bindFwd = Vector3.forward;
            if (outHeadCapsules != null) outHeadCapsules.Clear();
            if (root == null || outHeadCapsules == null) return false;

            var tmp = new CapsuleColliderBuilder();
            tmp.ScanSkeleton(root);
            if (tmp.Head == null) return false;

            float pelvisRadius = cfg != null ? Mathf.Clamp(cfg.pelvisRadius, 0.02f, 0.25f) : DefaultPelvisRadius;
            // v22.4: darkov5 的 pelvisRadius 只用于 Hip_M 球半径（0.10），不参与其它胶囊的体型缩放，
            // 否则会把 SpringBone 头部/额头胶囊按 0.10/0.075 意外放大（GFL2 原 radiusScale=1.0 必须保持）。
            float radiusScale = IsDarKov5(cfg) ? 1.0f : Mathf.Clamp(pelvisRadius / DefaultPelvisRadius, 0.5f, 2.5f);
            float upperScale = tmp._cachedUpperScale * radiusScale;

            headBone = tmp.Head;
            bindUp = tmp._hasHeadAxes ? tmp.Head.TransformDirection(tmp._headUpLocal).normalized : Vector3.up;
            bindFwd = tmp._hasHeadAxes ? tmp.Head.TransformDirection(tmp._headFwdLocal).normalized : Vector3.forward;
            AddHeadCapsules(tmp.Head.position, bindUp, bindFwd, upperScale, outHeadCapsules);
            return outHeadCapsules.Count > 0;
        }

        internal static void AddHeadCapsules(
            Vector3 headPos,
            Vector3 headUpWS,
            Vector3 headFwdWS,
            float upperScale,
            List<TaperedCapsule> target)
        {
            // 0: 颅骨主球（严格随 Head 局部上轴旋转，修复低头/歪头/躺卧时头球滞留在世界 +Y 导致刘海穿脑）
            float3 craniumCenter = (float3)(headPos + headUpWS * (0.055f * upperScale));
            target.Add(new TaperedCapsule
            {
                A = craniumCenter, B = craniumCenter,
                RadiusA = 0.080f * upperScale, RadiusB = 0.080f * upperScale, Kind = 3,
            });
            // 1: 前额至眉弓贴合胶囊（保守半径避免待机顶飞刘海，配合 SpringBone 绑定态间隙下限彻底挡住前额穿模）
            float3 foreheadTop = (float3)(headPos + headUpWS * (0.074f * upperScale) + headFwdWS * (0.014f * upperScale));
            float3 browBridge = (float3)(headPos + headUpWS * (0.032f * upperScale) + headFwdWS * (0.013f * upperScale));
            target.Add(new TaperedCapsule
            {
                A = foreheadTop, B = browBridge,
                RadiusA = 0.066f * upperScale, RadiusB = 0.058f * upperScale, Kind = 3,
            });
        }

        /// <summary>
        /// v22.5 SCSP: called from SpringBoneRigBuilder.Build when the engine auto-chain (AutoSpringBoneHook appended
        /// rules in memory: springChains empty in the manifest) is about to drive a character whose manifest still has
        /// colliders.autoGenerate=false. The ctor's autoGenerate-gated block (BurstXpbdCloth.cs L472) has already been
        /// skipped by then, leaving every auto chain collision-less. This captures the bind-pose skeleton (clean head
        /// local axes + hip/shoulder scales, exactly what a ctor-time ScanSkeleton would have captured); the owning
        /// CapsuleColliderBuilder adopts it on its first UpdateWorldCapsules(cfg) with the same cfg reference.
        /// </summary>
        public static void RequestAutoCapsulesForAutoChain(GameObject root, PetManifest.ColliderConfig cfg)
        {
            if (root == null || cfg == null || cfg.autoGenerate) return;
            var snapshot = new CapsuleColliderBuilder();
            snapshot.ScanSkeleton(root);
            if (snapshot.Pelvis == null && snapshot.Head == null && snapshot.Spine == null)
            {
                Debug.LogWarning("[CapsuleColliderBuilder] v22.5 auto-chain auto-capsule request skipped: no skeleton matched");
                return;
            }
            _pendingAutoChainSnapshot = snapshot;
            _pendingAutoChainCfg = cfg;
            _pendingAutoChainRoot = root;
            Debug.Log("[CapsuleColliderBuilder] v22.5 auto-chain auto-capsule request queued (manifest autoGenerate=false; bind-pose snapshot head=" +
                      (snapshot.Head != null ? snapshot.Head.name : "null") + " pelvis=" + (snapshot.Pelvis != null ? snapshot.Pelvis.name : "null") + ")");
        }

        private static void ClearPendingAutoChain()
        {
            _pendingAutoChainSnapshot = null;
            _pendingAutoChainCfg = null;
            _pendingAutoChainRoot = null;
        }

        private void AdoptSkeleton(CapsuleColliderBuilder s)
        {
            Pelvis = s.Pelvis; Spine = s.Spine; Neck = s.Neck; Head = s.Head;
            ThighL = s.ThighL; CalfL = s.CalfL; FootL = s.FootL;
            ThighR = s.ThighR; CalfR = s.CalfR; FootR = s.FootR;
            UpperArmL = s.UpperArmL; ForearmL = s.ForearmL; UpperArmR = s.UpperArmR; ForearmR = s.ForearmR;
            HandL = s.HandL; HandR = s.HandR;
            _pelvisFallbackCandidate = s._pelvisFallbackCandidate;
            _pelvisFromFallback = s._pelvisFromFallback;
            _upperArmLFallback = s._upperArmLFallback;
            _upperArmRFallback = s._upperArmRFallback;
            _cachedHipHalf = s._cachedHipHalf;
            _cachedUpperScale = s._cachedUpperScale;
            _headUpLocal = s._headUpLocal;
            _headFwdLocal = s._headFwdLocal;
            _hasHeadAxes = s._hasHeadAxes;
            _skeletonScanned = true;
        }

        /// <summary>v22.5: adopt the queued bind-pose snapshot for this exact manifest cfg if the ctor skipped the scan.</summary>
        private void EnsureAutoChainCapsules(PetManifest.ColliderConfig cfg)
        {
            if (_skeletonScanned) return;
            if (_pendingAutoChainSnapshot == null || _pendingAutoChainCfg == null) return;
            if (!ReferenceEquals(_pendingAutoChainCfg, cfg)) return;
            if (_pendingAutoChainRoot == null) { ClearPendingAutoChain(); return; }
            AdoptSkeleton(_pendingAutoChainSnapshot);
            ClearPendingAutoChain();
            _autoChainForceLogged = false;
            Debug.Log("[CapsuleColliderBuilder] v22.5 auto-chain forced auto body capsules ON (manifest colliders.autoGenerate=false; bind-pose skeleton adopted)");
        }

        public void UpdateWorldCapsules(PetManifest.ColliderConfig cfg = null)
        {
            // v22.5 SCSP: the ctor skipped ScanSkeleton because autoGenerate=false; adopt the bind-pose snapshot queued
            // by SpringBoneRigBuilder.Build so auto-chain hair/skirt get the same gentle capsule set as manual configs.
            EnsureAutoChainCapsules(cfg);
            float pelvisRadius = cfg != null ? Mathf.Clamp(cfg.pelvisRadius, 0.02f, 0.25f) : DefaultPelvisRadius;
            bool includeThighs = cfg == null || cfg.thighCapsule;
            bool includeShoulders = cfg == null || cfg.shoulderCapsules;
            // pelvisRadius 是 manifest 暴露的唯一体型旋钮：其余半径与头球偏移按比例缩放。
            // v22.4: GFL2 清单 capsuleProfile=darkov5 对齐 DarKovClothProfile 的 5 胶囊
            // (Hip_M 球 0.10 + 2 x Hip->Knee 0.07 + 2 x Knee->Ankle 0.05)，只改 XPBD ActiveCapsules；
            // SpringBone 的 Skirt/Upper 胶囊保持既有比例（radiusScale 固定 1.0）。
            bool darkov5 = IsDarKov5(cfg);
            float radiusScale = darkov5 ? 1.0f : Mathf.Clamp(pelvisRadius / DefaultPelvisRadius, 0.5f, 2.5f);

            // v22.4 WuWa-only golden body radii by measured height H (ported from R13-v3 cloth-xpbd):
            //   pelvis 0.056H, thigh 0.052H->0.040H, calf 0.038H->0.026H, plus a 0.006 m cloth shell.
            // WuwaCharHeight is 0 for every other game, so all legacy radius formulas below stay intact.
            _goldH = (WuwaCharHeight >= 0.80f && WuwaCharHeight <= 2.5f) ? WuwaCharHeight : 0f;

            ActiveCapsules.Clear();
            UpperBodyCapsules.Clear();
            SkirtCapsules.Clear();
            WuwaFullBodyCapsules.Clear();

            float3 pelvisPos;
            bool hasPelvis = TryGetPelvisPosition(out pelvisPos);

            // 按 ScanSkeleton 缓存的真实骨架髋宽与肩宽自适应缩放，零每帧额外 Transform 查询开销
            float hipHalf = _cachedHipHalf;
            float upperScale = _cachedUpperScale * radiusScale;

            // 下半身主碰撞体（裙摆 XPBD 核心，保持与可露凯 XPBD 门禁完全兼容，标准角色 >= 5 个）
            if (hasPelvis)
            {
                float goldPelvisR = _goldH > 0f ? _goldH * 0.056f + GoldClothThickness : pelvisRadius;
                ActiveCapsules.Add(new TaperedCapsule
                {
                    A = pelvisPos, B = pelvisPos, RadiusA = goldPelvisR, RadiusB = goldPelvisR, Kind = 0,
                });
                float skirtPelvisR = _goldH > 0f ? goldPelvisR : Mathf.Clamp(hipHalf * 1.12f, 0.050f, 0.074f);
                SkirtCapsules.Add(new TaperedCapsule
                {
                    A = pelvisPos, B = pelvisPos, RadiusA = skirtPelvisR, RadiusB = skirtPelvisR, Kind = 0,
                });
                // 腰腹贴身胶囊（Spine -> Pelvis，Kind=5）：护住扎根在 Spine1_M/Spine2_M 上的紧身连衣裙/睡衣前片与腰带，
                // 防止角色挺胸/后仰动画（如罗蕾莱 EndingIdle）时小腹皮肤顶穿贴身布料；Kind=5 不重复加入 UpperBodyCapsules。
                if (Spine != null)
                {
                    float abdomenTopR = _goldH > 0f ? _goldH * 0.050f + GoldClothThickness : Mathf.Clamp(hipHalf * 1.06f, 0.048f, 0.070f);
                    SkirtCapsules.Add(new TaperedCapsule
                    {
                        A = Spine.position, B = pelvisPos,
                        RadiusA = abdomenTopR, RadiusB = skirtPelvisR, Kind = 5,
                    });
                }
            }

            if (includeThighs)
            {
                float hipKneeR = darkov5 ? Mathf.Clamp(cfg.hipKneeRadius, 0.01f, 0.2f) : 0f;
                float kneeAnkleR = darkov5 ? Mathf.Clamp(cfg.kneeAnkleRadius, 0.01f, 0.2f) : 0f;
                AddLegCapsules(ThighL, CalfL, FootL, pelvisPos, hasPelvis, radiusScale, darkov5, hipKneeR, kneeAnkleR);
                AddLegCapsules(ThighR, CalfR, FootR, pelvisPos, hasPelvis, radiusScale, darkov5, hipKneeR, kneeAnkleR);
                AddSkirtLegCapsules(ThighL, CalfL, FootL, pelvisPos, hasPelvis, hipHalf);
                AddSkirtLegCapsules(ThighR, CalfR, FootR, pelvisPos, hasPelvis, hipHalf);
            }

            // 上半身+躯干避障碰撞体（供长发/刘海/飘带 SpringBone 避障，按真实肩宽缩放防止娇小角色长发横飘）
            // 注意：Kind=3 头部/额头胶囊固定位于 UpperBodyCapsules[0..1]，与 SpringBoneRigBuilder 绑定态索引严格对齐
            if (Head != null)
            {
                Vector3 headUpWS = _hasHeadAxes ? Head.TransformDirection(_headUpLocal).normalized : Vector3.up;
                Vector3 headFwdWS = _hasHeadAxes ? Head.TransformDirection(_headFwdLocal).normalized : Vector3.forward;
                AddHeadCapsules(Head.position, headUpWS, headFwdWS, upperScale, UpperBodyCapsules);
            }

            // 颈部到上胸胶囊：堵住 Head 与 Chest 之间的空隙
            if (Neck != null && Spine != null)
            {
                UpperBodyCapsules.Add(new TaperedCapsule
                {
                    A = Neck.position, B = Spine.position,
                    RadiusA = 0.052f * upperScale, RadiusB = 0.094f * upperScale, Kind = 5,
                });
            }
            else if (Head != null && Spine != null)
            {
                float3 neckApprox = math.lerp((float3)Head.position, (float3)Spine.position, 0.35f);
                UpperBodyCapsules.Add(new TaperedCapsule
                {
                    A = neckApprox, B = Spine.position,
                    RadiusA = 0.054f * upperScale, RadiusB = 0.094f * upperScale, Kind = 5,
                });
            }

            // 胸腔到骨盆整段躯干锥形胶囊：按肩宽自适应覆盖前胸、后背与腰腹
            if (Spine != null && hasPelvis)
            {
                UpperBodyCapsules.Add(new TaperedCapsule
                {
                    A = Spine.position, B = pelvisPos,
                    RadiusA = 0.096f * upperScale, RadiusB = 0.080f * upperScale, Kind = 5,
                });
            }
            else if (Spine != null)
            {
                float3 sPos = Spine.position;
                UpperBodyCapsules.Add(new TaperedCapsule
                {
                    A = sPos, B = sPos,
                    RadiusA = 0.094f * upperScale, RadiusB = 0.094f * upperScale, Kind = 5,
                });
            }

            if (includeShoulders)
            {
                AddArmCapsule(UpperArmL, ForearmL, HandL, upperScale);
                AddArmCapsule(UpperArmR, ForearmR, HandR, upperScale);
            }

            // 长发下摆延伸至臀部与大腿：纳入贴身比例的 SkirtCapsules 骨盆球与双大腿防穿模
            for (int i = 0; i < SkirtCapsules.Count; i++)
            {
                TaperedCapsule cap = SkirtCapsules[i];
                if (cap.Kind == 0 || cap.Kind == 1)
                    UpperBodyCapsules.Add(cap);
            }

            // v22.12 WuWa-only: build deterministic fixed-slot full-body capsule list using mesh-fitted anatomical radii.
            // Every non-WuWa game keeps WuwaAntiClipEnabled == false => zero overhead, zero change.
            if (WuwaAntiClipEnabled)
            {
                BuildWuwaFullBodyCapsules(pelvisPos, hasPelvis, upperScale, includeThighs, includeShoulders);
            }

            // v22.5: one-shot proof line that the auto-chain forced capsule path actually produced colliders.
            if (_skeletonScanned && cfg != null && !cfg.autoGenerate && !_autoChainForceLogged
                && (UpperBodyCapsules.Count > 0 || SkirtCapsules.Count > 0 || ActiveCapsules.Count > 0))
            {
                _autoChainForceLogged = true;
                Debug.Log("[CapsuleColliderBuilder] v22.5 auto-chain capsules built: upper=" + UpperBodyCapsules.Count +
                          " skirt=" + SkirtCapsules.Count + " active=" + ActiveCapsules.Count + " (head=" + (Head != null ? Head.name : "null") + ")");
            }
        }

        /// <summary>骨盆球心：优先真实 Hips 骨骼；弱候选（Root_M）或缺失时用双大腿中点替代。</summary>
        private bool TryGetPelvisPosition(out float3 position)
        {
            if (Pelvis != null && !(_pelvisFromFallback && ThighL != null && ThighR != null))
            {
                position = Pelvis.position;
                return true;
            }
            if (ThighL != null && ThighR != null)
            {
                position = ((float3)ThighL.position + (float3)ThighR.position) * 0.5f;
                return true;
            }
            if (Pelvis != null)
            {
                position = Pelvis.position;
                return true;
            }
            position = default;
            return false;
        }

        /// <summary>大腿/小腿胶囊；小腿或脚骨缺失时沿父骨方向外推端点，保证 2 腿 4 胶囊形态稳定。</summary>
        private void AddLegCapsules(Transform thigh, Transform calf, Transform foot, float3 pelvisPos, bool hasPelvis, float radiusScale, bool darkov5 = false, float hipKneeRadius = 0f, float kneeAnkleRadius = 0f)
        {
            if (thigh == null) return;

            float3 a = thigh.position;
            float3 b;
            if (calf != null)
            {
                b = calf.position;
            }
            else if (hasPelvis)
            {
                b = a + math.normalizesafe(a - pelvisPos, new float3(0f, -1f, 0f)) * 0.40f;
            }
            else
            {
                b = a + new float3(0f, -0.40f, 0f);
            }

            ActiveCapsules.Add(new TaperedCapsule
            {
                A = a, B = b,
                RadiusA = darkov5 ? hipKneeRadius : (_goldH > 0f ? _goldH * 0.052f + GoldClothThickness : 0.085f * radiusScale),
                RadiusB = darkov5 ? hipKneeRadius : (_goldH > 0f ? _goldH * 0.040f + GoldClothThickness : 0.062f * radiusScale),
                Kind = 1,
            });

            if (calf == null) return;

            float3 c = calf.position;
            float3 d;
            if (foot != null)
            {
                d = foot.position;
            }
            else
            {
                d = c + math.normalizesafe(c - a, new float3(0f, -1f, 0f)) * 0.40f;
            }

            ActiveCapsules.Add(new TaperedCapsule
            {
                A = c, B = d,
                RadiusA = darkov5 ? kneeAnkleRadius : (_goldH > 0f ? _goldH * 0.038f + GoldClothThickness : 0.058f * radiusScale),
                RadiusB = darkov5 ? kneeAnkleRadius : (_goldH > 0f ? _goldH * 0.026f + GoldClothThickness : 0.042f * radiusScale),
                Kind = 2,
            });
        }

        /// <summary>按角色真实髋宽生成的贴身下肢胶囊（专供 SpringBone 裙摆防穿模，避免硬编码偏胖半径把短裙顶成伞状）。</summary>
        private void AddSkirtLegCapsules(Transform thigh, Transform calf, Transform foot, float3 pelvisPos, bool hasPelvis, float hipHalf)
        {
            if (thigh == null) return;

            float3 a = thigh.position;
            float3 b;
            if (calf != null)
                b = calf.position;
            else if (hasPelvis)
                b = a + math.normalizesafe(a - pelvisPos, new float3(0f, -1f, 0f)) * 0.38f;
            else
                b = a + new float3(0f, -0.38f, 0f);

            // 较 v16 温和上调 ~6% 以更好贴合真实大腿网格与丝袜/毛绒袜口轮廓，同时远低于 XPBD ActiveCapsules 避免待机顶伞
            SkirtCapsules.Add(new TaperedCapsule
            {
                A = a, B = b,
                RadiusA = _goldH > 0f ? _goldH * 0.052f + GoldClothThickness : Mathf.Clamp(hipHalf * 1.10f, 0.052f, 0.072f),
                RadiusB = _goldH > 0f ? _goldH * 0.040f + GoldClothThickness : Mathf.Clamp(hipHalf * 0.78f, 0.039f, 0.052f),
                Kind = 1,
            });

            if (calf == null) return;

            float3 c = calf.position;
            float3 d = foot != null ? (float3)foot.position : c + math.normalizesafe(c - a, new float3(0f, -1f, 0f)) * 0.38f;
            SkirtCapsules.Add(new TaperedCapsule
            {
                A = c, B = d,
                RadiusA = _goldH > 0f ? _goldH * 0.038f + GoldClothThickness : Mathf.Clamp(hipHalf * 0.68f, 0.035f, 0.046f),
                RadiusB = _goldH > 0f ? _goldH * 0.026f + GoldClothThickness : Mathf.Clamp(hipHalf * 0.48f, 0.025f, 0.034f),
                Kind = 2,
            });
        }

        private void AddArmCapsule(Transform upperArm, Transform forearm, Transform hand, float radiusScale)
        {
            if (upperArm == null || forearm == null) return;
            // 肩关节到上胸桥接球，防止长发从肩窝斜穿腋下（按肩宽自适应）
            if (Spine != null)
            {
                float3 shoulderBridge = math.lerp((float3)Spine.position, (float3)upperArm.position, 0.72f);
                UpperBodyCapsules.Add(new TaperedCapsule
                {
                    A = shoulderBridge, B = upperArm.position,
                    RadiusA = 0.062f * radiusScale, RadiusB = 0.054f * radiusScale, Kind = 4,
                });
            }
            UpperBodyCapsules.Add(new TaperedCapsule
            {
                A = upperArm.position, B = forearm.position,
                RadiusA = 0.052f * radiusScale, RadiusB = 0.040f * radiusScale, Kind = 4,
            });

            // v22.4 WuWa-only forearm / cuff capsule (Forearm -> Hand): sleeve + cuff ribbon chains
            // (ribbon group uses the upper collider set) now collide against the lower arm instead of passing through it.
            if (_goldH > 0f && forearm != null)
            {
                float3 fa = forearm.position;
                float3 fb;
                if (hand != null) fb = hand.position;
                else fb = fa + math.normalizesafe(fa - (float3)upperArm.position, new float3(0f, -0.2f, 1f)) * 0.22f;
                UpperBodyCapsules.Add(new TaperedCapsule
                {
                    A = fa, B = fb,
                    RadiusA = 0.038f * radiusScale, RadiusB = 0.026f * radiusScale, Kind = 4,
                });
            }
        }

        // =============================================================================================
        // v22.12 WuWa-only bind-pose mesh-fitted anatomical body capsules + deterministic full-body set
        // =============================================================================================

        /// <summary>
        /// v22.12 WuWa-only: fit tight anatomical body capsule radii directly from skinned body mesh vertices at bind pose
        /// (filtering out cloth/hair/piao/skirt/weapon weights; using 75th-percentile radial distance + 3mm skin shell).
        /// Called ONCE at character load; zero allocations during UpdateWorldCapsules.
        /// </summary>
        public void FitWuwaBodyCapsulesFromMesh(GameObject root)
        {
            _wuwaMeshFitted = false;
            if (!WuwaAntiClipEnabled || root == null) return;

            // Anatomical skeleton height (Head to Foot * 1.13), immune to tall horns/ears/halos/heels.
            float skelH = (WuwaCharHeight >= 0.80f && WuwaCharHeight <= 2.5f) ? WuwaCharHeight : 1.50f;
            if (Head != null && (FootL != null || FootR != null))
            {
                float footY = FootL != null ? FootL.position.y : FootR.position.y;
                float est = (Head.position.y - footY) * 1.13f;
                if (est >= 0.90f && est <= 2.10f) skelH = est;
            }

            // Nominal anatomical defaults (metres) + 3mm skin shell.
            const float shell = 0.003f;
            _fitPelvisR = Mathf.Clamp(skelH * 0.054f, 0.055f, 0.092f) + shell;
            _fitTorsoTopR = Mathf.Clamp(skelH * 0.058f, 0.055f, 0.096f) + shell;
            _fitTorsoBotR = Mathf.Clamp(skelH * 0.050f, 0.048f, 0.086f) + shell;
            _fitThighTopR = Mathf.Clamp(skelH * 0.045f, 0.042f, 0.080f) + shell;
            _fitThighBotR = Mathf.Clamp(skelH * 0.033f, 0.032f, 0.064f) + shell;
            _fitCalfTopR = Mathf.Clamp(skelH * 0.033f, 0.030f, 0.058f) + shell;
            _fitCalfBotR = Mathf.Clamp(skelH * 0.023f, 0.022f, 0.044f) + shell;
            _fitUpperArmTopR = Mathf.Clamp(skelH * 0.027f, 0.024f, 0.046f) + shell;
            _fitUpperArmBotR = Mathf.Clamp(skelH * 0.022f, 0.020f, 0.038f) + shell;
            _fitForearmTopR = Mathf.Clamp(skelH * 0.021f, 0.020f, 0.036f) + shell;
            _fitForearmBotR = Mathf.Clamp(skelH * 0.015f, 0.015f, 0.028f) + shell;

            float3 pelvisPos;
            bool hasPelvis = TryGetPelvisPosition(out pelvisPos);
            if (!hasPelvis) { _wuwaMeshFitted = true; return; }

            // Segment endpoints in bind pose: 1=Pelvis, 2=Torso, 3=ThighL, 4=ThighR, 5=CalfL, 6=CalfR, 7=UpperArmL, 8=UpperArmR, 9=ForearmL, 10=ForearmR
            var segA = new float3[11];
            var segB = new float3[11];
            var segValid = new bool[11];

            segA[1] = pelvisPos; segB[1] = pelvisPos; segValid[1] = true;
            if (Spine != null) { segA[2] = Spine.position; segB[2] = pelvisPos; segValid[2] = true; }
            if (ThighL != null && CalfL != null) { segA[3] = ThighL.position; segB[3] = CalfL.position; segValid[3] = true; }
            if (ThighR != null && CalfR != null) { segA[4] = ThighR.position; segB[4] = CalfR.position; segValid[4] = true; }
            if (CalfL != null && FootL != null) { segA[5] = CalfL.position; segB[5] = FootL.position; segValid[5] = true; }
            if (CalfR != null && FootR != null) { segA[6] = CalfR.position; segB[6] = FootR.position; segValid[6] = true; }
            if (UpperArmL != null && ForearmL != null) { segA[7] = UpperArmL.position; segB[7] = ForearmL.position; segValid[7] = true; }
            if (UpperArmR != null && ForearmR != null) { segA[8] = UpperArmR.position; segB[8] = ForearmR.position; segValid[8] = true; }
            if (ForearmL != null && HandL != null) { segA[9] = ForearmL.position; segB[9] = HandL.position; segValid[9] = true; }
            if (ForearmR != null && HandR != null) { segA[10] = ForearmR.position; segB[10] = HandR.position; segValid[10] = true; }

            // Collect radial distances grouped symmetrically: 0=Pelvis, 1=TorsoA, 2=TorsoB, 3=ThighA, 4=ThighB, 5=CalfA, 6=CalfB, 7=UArmA, 8=UArmB, 9=FArmA, 10=FArmB
            var buckets = new List<float>[11];
            for (int i = 0; i < buckets.Length; i++) buckets[i] = new List<float>(128);

            SkinnedMeshRenderer[] smrs = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            float[] segWeightAccum = new float[11];

            for (int si = 0; si < smrs.Length; si++)
            {
                SkinnedMeshRenderer smr = smrs[si];
                if (smr == null || !smr.enabled || smr.sharedMesh == null || smr.bones == null || smr.bones.Length == 0) continue;
                Mesh mesh = smr.sharedMesh;
                int vCount = mesh.vertexCount;
                if (vCount == 0) continue;

                Transform[] bones = smr.bones;
                int[] boneSeg = new int[bones.Length];
                bool anyBodyBone = false;
                for (int bi = 0; bi < bones.Length; bi++)
                {
                    if (bones[bi] == null) continue;
                    int seg = ClassifyWuwaBodySegment(bones[bi].name);
                    boneSeg[bi] = seg;
                    if (seg > 0) anyBodyBone = true;
                }
                if (!anyBodyBone) continue;

                var bonesPerVert = mesh.GetBonesPerVertex();
                if (bonesPerVert.Length != vCount) continue;
                var allWeights = mesh.GetAllBoneWeights();
                Vector3[] verts = mesh.vertices;
                Matrix4x4 l2w = smr.transform.localToWorldMatrix;

                int cursor = 0;
                for (int vi = 0; vi < vCount; vi++)
                {
                    int nW = bonesPerVert[vi];
                    if ((vi & 1) != 0) { cursor += nW; continue; } // sample every 2nd vertex for <1.5ms load

                    for (int k = 1; k <= 10; k++) segWeightAccum[k] = 0f;
                    int bestSeg = 0;
                    float bestW = 0f;
                    for (int wi = 0; wi < nW; wi++)
                    {
                        BoneWeight1 bw = allWeights[cursor++];
                        if ((uint)bw.boneIndex >= (uint)boneSeg.Length) continue;
                        int seg = boneSeg[bw.boneIndex];
                        if (seg <= 0) continue;
                        float nw = segWeightAccum[seg] + bw.weight;
                        segWeightAccum[seg] = nw;
                        if (nw > bestW) { bestW = nw; bestSeg = seg; }
                    }

                    if (bestSeg <= 0 || bestW < 0.75f || !segValid[bestSeg]) continue;

                    float3 pt = l2w.MultiplyPoint3x4(verts[vi]);
                    float3 a = segA[bestSeg];
                    float3 b = segB[bestSeg];
                    float3 ab = b - a;
                    float abLenSq = math.dot(ab, ab);
                    float t = abLenSq > 1e-6f ? math.saturate(math.dot(pt - a, ab) / abLenSq) : 0f;
                    float3 closest = a + ab * t;
                    float d = math.length(pt - closest);
                    if (d >= 0.22f) continue;

                    if (bestSeg == 1)
                    {
                        buckets[0].Add(d);
                    }
                    else
                    {
                        int pairBase = bestSeg == 2 ? 1 : (bestSeg <= 4 ? 3 : (bestSeg <= 6 ? 5 : (bestSeg <= 8 ? 7 : 9)));
                        if (t >= 0.08f && t <= 0.45f) buckets[pairBase].Add(d);
                        else if (t >= 0.55f && t <= 0.92f) buckets[pairBase + 1].Add(d);
                    }
                }
            }

            _fitPelvisR = FitBucketPercentile(buckets[0], 0.75f, _fitPelvisR - shell, 0.055f, 0.094f) + shell;
            _fitTorsoTopR = FitBucketPercentile(buckets[1], 0.75f, _fitTorsoTopR - shell, 0.055f, 0.098f) + shell;
            _fitTorsoBotR = FitBucketPercentile(buckets[2], 0.75f, _fitTorsoBotR - shell, 0.048f, 0.088f) + shell;
            _fitThighTopR = FitBucketPercentile(buckets[3], 0.75f, _fitThighTopR - shell, 0.042f, 0.082f) + shell;
            _fitThighBotR = FitBucketPercentile(buckets[4], 0.75f, _fitThighBotR - shell, 0.032f, 0.065f) + shell;
            if (_fitThighBotR > _fitThighTopR) _fitThighBotR = _fitThighTopR;
            _fitCalfTopR = FitBucketPercentile(buckets[5], 0.75f, _fitCalfTopR - shell, 0.030f, 0.060f) + shell;
            _fitCalfBotR = FitBucketPercentile(buckets[6], 0.75f, _fitCalfBotR - shell, 0.022f, 0.046f) + shell;
            if (_fitCalfBotR > _fitCalfTopR) _fitCalfBotR = _fitCalfTopR;
            _fitUpperArmTopR = FitBucketPercentile(buckets[7], 0.75f, _fitUpperArmTopR - shell, 0.024f, 0.046f) + shell;
            _fitUpperArmBotR = FitBucketPercentile(buckets[8], 0.75f, _fitUpperArmBotR - shell, 0.020f, 0.038f) + shell;
            if (_fitUpperArmBotR > _fitUpperArmTopR) _fitUpperArmBotR = _fitUpperArmTopR;
            _fitForearmTopR = FitBucketPercentile(buckets[9], 0.75f, _fitForearmTopR - shell, 0.020f, 0.036f) + shell;
            _fitForearmBotR = FitBucketPercentile(buckets[10], 0.75f, _fitForearmBotR - shell, 0.015f, 0.028f) + shell;
            if (_fitForearmBotR > _fitForearmTopR) _fitForearmBotR = _fitForearmTopR;

            // Real skin-surface radii (85th percentile, 0 shrink) for honest skinned-mesh penetration audit.
            _auditPelvisR = FitBucketPercentile(buckets[0], 0.85f, _fitPelvisR - shell, 0.055f, 0.098f);
            _auditThighTopR = FitBucketPercentile(buckets[3], 0.85f, _fitThighTopR - shell, 0.044f, 0.086f);
            _auditThighBotR = FitBucketPercentile(buckets[4], 0.85f, _fitThighBotR - shell, 0.034f, 0.068f);
            if (_auditThighBotR > _auditThighTopR) _auditThighBotR = _auditThighTopR;
            _auditCalfTopR = FitBucketPercentile(buckets[5], 0.85f, _fitCalfTopR - shell, 0.032f, 0.062f);
            _auditCalfBotR = FitBucketPercentile(buckets[6], 0.85f, _fitCalfBotR - shell, 0.022f, 0.048f);
            if (_auditCalfBotR > _auditCalfTopR) _auditCalfBotR = _auditCalfTopR;

            _wuwaMeshFitted = true;
            Debug.Log($"[CapsuleColliderBuilder] v22.12 WuWa mesh-fit skelH={skelH:F2}m " +
                      $"pelvis={_fitPelvisR * 1000f:F0}mm torso={_fitTorsoTopR * 1000f:F0}->{_fitTorsoBotR * 1000f:F0}mm " +
                      $"thigh={_fitThighTopR * 1000f:F0}->{_fitThighBotR * 1000f:F0}mm " +
                      $"calf={_fitCalfTopR * 1000f:F0}->{_fitCalfBotR * 1000f:F0}mm " +
                      $"uArm={_fitUpperArmTopR * 1000f:F0}->{_fitUpperArmBotR * 1000f:F0}mm " +
                      $"fArm={_fitForearmTopR * 1000f:F0}->{_fitForearmBotR * 1000f:F0}mm");
        }

        private static float FitBucketPercentile(List<float> vals, float pct, float fallback, float lo, float hi)
        {
            if (vals == null || vals.Count < 10) return Mathf.Clamp(fallback, lo, hi);
            vals.Sort();
            int idx = Mathf.Clamp((int)(vals.Count * pct), 0, vals.Count - 1);
            return Mathf.Clamp(vals[idx], lo, hi);
        }

        private static int ClassifyWuwaBodySegment(string boneName)
        {
            if (string.IsNullOrEmpty(boneName)) return 0;
            string bl = boneName.ToLowerInvariant();
            if (bl.IndexOf("piao", StringComparison.Ordinal) >= 0 ||
                bl.IndexOf("skirt", StringComparison.Ordinal) >= 0 ||
                bl.IndexOf("hair", StringComparison.Ordinal) >= 0 ||
                bl.IndexOf("cloth", StringComparison.Ordinal) >= 0 ||
                bl.IndexOf("tail", StringComparison.Ordinal) >= 0 ||
                bl.IndexOf("ribbon", StringComparison.Ordinal) >= 0 ||
                bl.IndexOf("sleeve", StringComparison.Ordinal) >= 0 ||
                bl.IndexOf("breast", StringComparison.Ordinal) >= 0 ||
                bl.IndexOf("boob", StringComparison.Ordinal) >= 0 ||
                bl.IndexOf("cape", StringComparison.Ordinal) >= 0 ||
                bl.IndexOf("coat", StringComparison.Ordinal) >= 0 ||
                bl.IndexOf("belt", StringComparison.Ordinal) >= 0 ||
                bl.IndexOf("weapon", StringComparison.Ordinal) >= 0 ||
                bl.IndexOf("wpn", StringComparison.Ordinal) >= 0 ||
                bl.IndexOf("prop", StringComparison.Ordinal) >= 0)
                return 0;

            if (bl.IndexOf("pelvis", StringComparison.Ordinal) >= 0) return 1;
            if (bl.IndexOf("spine", StringComparison.Ordinal) >= 0) return 2;
            if (bl.IndexOf("thigh", StringComparison.Ordinal) >= 0)
                return IsLeftBoneName(bl, "thigh") ? 3 : 4;
            if (bl.IndexOf("calf", StringComparison.Ordinal) >= 0)
                return IsLeftBoneName(bl, "calf") ? 5 : 6;
            if (bl.IndexOf("upperarm", StringComparison.Ordinal) >= 0)
                return IsLeftBoneName(bl, "upperarm") ? 7 : 8;
            if (bl.IndexOf("forearm", StringComparison.Ordinal) >= 0 || bl.IndexOf("lowerarm", StringComparison.Ordinal) >= 0)
                return (IsLeftBoneName(bl, "forearm") || IsLeftBoneName(bl, "lowerarm")) ? 9 : 10;
            return 0;
        }

        private static bool IsLeftBoneName(string lower, string token)
        {
            return lower.IndexOf("l" + token, StringComparison.Ordinal) >= 0 ||
                   lower.IndexOf("l_" + token, StringComparison.Ordinal) >= 0 ||
                   lower.IndexOf(" l " + token, StringComparison.Ordinal) >= 0 ||
                   lower.IndexOf(token + "_l", StringComparison.Ordinal) >= 0 ||
                   lower.IndexOf("left", StringComparison.Ordinal) >= 0;
        }

        private void BuildWuwaFullBodyCapsules(float3 pelvisPos, bool hasPelvis, float upperScale, bool includeThighs, bool includeShoulders)
        {
            if (!_wuwaMeshFitted)
            {
                float h = _goldH > 0f ? _goldH : 1.50f;
                _fitPelvisR = Mathf.Clamp(h * 0.054f, 0.055f, 0.092f) + 0.003f;
                _fitTorsoTopR = Mathf.Clamp(h * 0.058f, 0.055f, 0.096f) + 0.003f;
                _fitTorsoBotR = Mathf.Clamp(h * 0.050f, 0.048f, 0.086f) + 0.003f;
                _fitThighTopR = Mathf.Clamp(h * 0.045f, 0.042f, 0.080f) + 0.003f;
                _fitThighBotR = Mathf.Clamp(h * 0.033f, 0.032f, 0.064f) + 0.003f;
                _fitCalfTopR = Mathf.Clamp(h * 0.033f, 0.030f, 0.058f) + 0.003f;
                _fitCalfBotR = Mathf.Clamp(h * 0.023f, 0.022f, 0.044f) + 0.003f;
                _fitUpperArmTopR = Mathf.Clamp(h * 0.027f, 0.024f, 0.046f) + 0.003f;
                _fitUpperArmBotR = Mathf.Clamp(h * 0.022f, 0.020f, 0.038f) + 0.003f;
                _fitForearmTopR = Mathf.Clamp(h * 0.021f, 0.020f, 0.036f) + 0.003f;
                _fitForearmBotR = Mathf.Clamp(h * 0.015f, 0.015f, 0.028f) + 0.003f;
            }

            // 1. Head capsules (Kind 3)
            if (Head != null)
            {
                Vector3 headUpWS = _hasHeadAxes ? Head.TransformDirection(_headUpLocal).normalized : Vector3.up;
                Vector3 headFwdWS = _hasHeadAxes ? Head.TransformDirection(_headFwdLocal).normalized : Vector3.forward;
                AddHeadCapsules(Head.position, headUpWS, headFwdWS, upperScale, WuwaFullBodyCapsules);
            }

            // 2. Neck -> Chest (Kind 5)
            if (Neck != null && Spine != null)
            {
                WuwaFullBodyCapsules.Add(new TaperedCapsule
                {
                    A = Neck.position, B = Spine.position,
                    RadiusA = 0.050f * upperScale, RadiusB = _fitTorsoTopR, Kind = 5,
                });
            }

            // 3. Chest/Spine -> Pelvis Torso (Kind 5)
            if (Spine != null && hasPelvis)
            {
                WuwaFullBodyCapsules.Add(new TaperedCapsule
                {
                    A = Spine.position, B = pelvisPos,
                    RadiusA = _fitTorsoTopR, RadiusB = _fitTorsoBotR, Kind = 5,
                });
            }

            // 4. Pelvis (Kind 0)
            if (hasPelvis)
            {
                WuwaFullBodyCapsules.Add(new TaperedCapsule
                {
                    A = pelvisPos, B = pelvisPos,
                    RadiusA = _fitPelvisR, RadiusB = _fitPelvisR, Kind = 0,
                });
            }

            // 5. Legs: ThighL/CalfL, ThighR/CalfR (Kind 1 & Kind 2)
            if (includeThighs)
            {
                AddWuwaFullLeg(ThighL, CalfL, FootL, pelvisPos, hasPelvis);
                AddWuwaFullLeg(ThighR, CalfR, FootR, pelvisPos, hasPelvis);
            }

            // 6. Arms: ShoulderBridge + UpperArm + Forearm->Hand (Kind 4)
            if (includeShoulders)
            {
                AddWuwaFullArm(UpperArmL, ForearmL, HandL, upperScale);
                AddWuwaFullArm(UpperArmR, ForearmR, HandR, upperScale);
            }
        }

        private void AddWuwaFullLeg(Transform thigh, Transform calf, Transform foot, float3 pelvisPos, bool hasPelvis)
        {
            if (thigh == null) return;
            float3 a = thigh.position;
            float3 b = calf != null
                ? (float3)calf.position
                : (hasPelvis ? a + math.normalizesafe(a - pelvisPos, new float3(0f, -1f, 0f)) * 0.38f : a + new float3(0f, -0.38f, 0f));
            WuwaFullBodyCapsules.Add(new TaperedCapsule
            {
                A = a, B = b, RadiusA = _fitThighTopR, RadiusB = _fitThighBotR, Kind = 1,
            });
            if (calf == null) return;
            float3 c = calf.position;
            float3 d = foot != null ? (float3)foot.position : c + math.normalizesafe(c - a, new float3(0f, -1f, 0f)) * 0.38f;
            WuwaFullBodyCapsules.Add(new TaperedCapsule
            {
                A = c, B = d, RadiusA = _fitCalfTopR, RadiusB = _fitCalfBotR, Kind = 2,
            });
        }

        private void AddWuwaFullArm(Transform upperArm, Transform forearm, Transform hand, float upperScale)
        {
            if (upperArm == null || forearm == null) return;
            if (Spine != null)
            {
                float3 sb = math.lerp((float3)Spine.position, (float3)upperArm.position, 0.72f);
                WuwaFullBodyCapsules.Add(new TaperedCapsule
                {
                    A = sb, B = upperArm.position, RadiusA = 0.056f * upperScale, RadiusB = _fitUpperArmTopR, Kind = 4,
                });
            }
            WuwaFullBodyCapsules.Add(new TaperedCapsule
            {
                A = upperArm.position, B = forearm.position, RadiusA = _fitUpperArmTopR, RadiusB = _fitUpperArmBotR, Kind = 4,
            });
            float3 fa = forearm.position;
            float3 fb = hand != null
                ? (float3)hand.position
                : fa + math.normalizesafe(fa - (float3)upperArm.position, new float3(0f, -0.2f, 1f)) * 0.22f;
            // v22.12 WuWaFullBodyCapsules only: Kind=6 distinguishes Forearm/Wrist from UpperArm/Shoulder (Kind=4)
            // so skirts/ribbons/sleeves collide with forearms while hair is protected from raised-hand hair sweeps.
            WuwaFullBodyCapsules.Add(new TaperedCapsule
            {
                A = fa, B = fb, RadiusA = _fitForearmTopR, RadiusB = _fitForearmBotR, Kind = 6,
            });
        }

        /// <summary>
        /// v22.12-fix1 QA audit only (0 runtime cost unless /physics/mesh-audit is called):
        /// emits real un-shrunk Pelvis/Thigh/Calf surface capsules (85th-percentile fitted body mesh surface).
        /// </summary>
        public void BuildWuwaAuditBodyCapsules(List<TaperedCapsule> outCaps)
        {
            if (outCaps == null) return;
            outCaps.Clear();
            float pelR = _auditPelvisR > 0.01f ? _auditPelvisR : (_fitPelvisR > 0.01f ? _fitPelvisR : 0.072f);
            float thTopR = _auditThighTopR > 0.01f ? _auditThighTopR : (_fitThighTopR > 0.01f ? _fitThighTopR : 0.068f);
            float thBotR = _auditThighBotR > 0.01f ? _auditThighBotR : (_fitThighBotR > 0.01f ? _fitThighBotR : 0.050f);
            float cfTopR = _auditCalfTopR > 0.01f ? _auditCalfTopR : (_fitCalfTopR > 0.01f ? _fitCalfTopR : 0.048f);
            float cfBotR = _auditCalfBotR > 0.01f ? _auditCalfBotR : (_fitCalfBotR > 0.01f ? _fitCalfBotR : 0.034f);

            float3 pelvisPos;
            bool hasPelvis = TryGetPelvisPosition(out pelvisPos);
            if (hasPelvis)
            {
                outCaps.Add(new TaperedCapsule { A = pelvisPos, B = pelvisPos, RadiusA = pelR, RadiusB = pelR, Kind = 0 });
            }
            AddAuditLeg(outCaps, ThighL, CalfL, FootL, pelvisPos, hasPelvis, thTopR, thBotR, cfTopR, cfBotR);
            AddAuditLeg(outCaps, ThighR, CalfR, FootR, pelvisPos, hasPelvis, thTopR, thBotR, cfTopR, cfBotR);
        }

        private static void AddAuditLeg(
            List<TaperedCapsule> outCaps, Transform thigh, Transform calf, Transform foot,
            float3 pelvisPos, bool hasPelvis, float thTopR, float thBotR, float cfTopR, float cfBotR)
        {
            if (thigh == null) return;
            float3 a = thigh.position;
            float3 b = calf != null
                ? (float3)calf.position
                : (hasPelvis ? a + math.normalizesafe(a - pelvisPos, new float3(0f, -1f, 0f)) * 0.38f : a + new float3(0f, -0.38f, 0f));
            outCaps.Add(new TaperedCapsule { A = a, B = b, RadiusA = thTopR, RadiusB = thBotR, Kind = 1 });
            if (calf == null) return;
            float3 c = calf.position;
            float3 d = foot != null ? (float3)foot.position : c + math.normalizesafe(c - a, new float3(0f, -1f, 0f)) * 0.38f;
            outCaps.Add(new TaperedCapsule { A = c, B = d, RadiusA = cfTopR, RadiusB = cfBotR, Kind = 2 });
        }
    }
}
