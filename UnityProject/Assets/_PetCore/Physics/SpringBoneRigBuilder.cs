using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using DeskPet.Loaders;
using Unity.Mathematics;
using UnityEngine;

namespace DeskPet.Physics
{
    /// <summary>
    /// 轻量级开源 Verlet SpringBone 骨骼链求解器（T2.2）。
    /// 自动按 manifest.physics.springChains 构建头发/丝带/挂饰/裙摆链条，
    /// 严格跳过所有被 XPBD 认领的骨骼及其子树，保证 SpringClaimOverlap == 0。
    /// </summary>
    public sealed class SpringBoneRigBuilder
    {
        private sealed class SpringJoint
        {
            public Transform Bone;
            public Transform Parent;
            public Vector3 LocalAxis;
            public Quaternion InitialLocalRot;
            public float BoneLength;
            public Vector3 CurrentTailWorld;
            public Vector3 PrevTailWorld;
            public Vector3 PrevHeadWorld;
            public float Stiffness;
            public float Drag;
            public float Gravity;
            public float Radius;
            public bool FollowAnimation;
            public bool UseLowerCapsules;
            // v22.3 WuWa-only bind-aware collision: ColliderMode 0=legacy(auto), 1=upper, 2=lower, 3=none;
            // BindAware joints shrink every capsule radius by the bind-pose penetration so the bind pose is a
            // fixed point (WuWa UE cloth/hair rigs are authored INSIDE the body volume at bind).
            public int ColliderMode;
            public bool BindAware;
            public float BindMidShrink;
            public float BindTailShrink;
            public bool RestShrinkPending;
            // v22.4 WuWa R13-v3 anti-tunnelling state (R13Cloth == true only: WuWa skirt/cloth/ribbon/sleeve/tail chains
            // with a body collider group; colliderGroup "none" keeps the exact v22.3 path). v22.5: hair joins this set
            // (WS6); bind-pose HeadSphere-anchored hair roots are exempt before any R13 collision code runs.
            public bool R13Cloth;
            public float R13MaxDisp;             // charH*(0.08+0.22*t) soft clamp applied BEFORE collision
            public Vector3 R13OutDirLocal;       // bind-pose horizontal outward direction in the PARENT's local space
            public bool IsFrontBang;
            public Quaternion CachedAnimLocalRot;
            public Quaternion LastWrittenLocalRot;
            public bool HasWrittenPose;
            // v22 Snowbreak stable-aim / twist-lock:
            // - StableAim is enabled only for Snowbreak followAnimation joints (manifest.game == "snowbreak").
            // - AnimWorldRot is the pure-animation world rotation of this joint (animated parent * animated local rest),
            //   rebuilt every Step before the solver writes anything. The joint's rest direction and final rotation
            //   both come from this frame and NOT from the solved parent pose, so aim is a shortest-arc swing from
            //   the animated rest pose: no parent-error feedback and no roll accumulation around the bone axis.
            public bool StableAim;
            public Quaternion AnimWorldRot;
            public int AnimWorldStamp;
            // v22.1 Snowbreak front-bang hard limit (game == "snowbreak" only): the strand direction may never deviate
            // more than SnowbreakFrontBangMaxDeg from its bind-pose direction carried by the Head bone; roll is re-based
            // on the bind frame (zero self-rotation) and colliders are excluded for these joints.
            public bool SnowbreakFrontBang;
            public Quaternion FrontBangBindHeadLocalRot;
            // v22.7 ZZZ-only front-bang head-local limit (separate from IsFrontBang so GFL2 is untouched): the strand
            // direction is bounded to ZzzFrontBangMaxDeg from the bind-pose direction carried by the Head bone.
            public bool IsZZZFrontBang;
            // v22.7 Gakumas-only (game == gakumas): RestMid/RestTailClearance bind distance locks are ignored for
            // Kind==1 thigh capsules; the normal capsule radius push + spring physics stay active.
            public bool SkipThighBindLock;
            // 绑定态（T/A-Pose）实测贴身间隙下限：防止紧身连衣裙/睡衣/旗袍与前额刘海在动画中向内穿模，
            // 同时绝不把原本就贴身的蓬蓬短裙或刘海顶成外扩状（-1 表示非贴身骨，仅使用标准胶囊半径）。
            public int RestMidCapIndex;
            public int RestMidCapKind;
            public float RestMidClearance;
            public float RestMidExtraMargin;
            public int RestTailCapIndex;
            public int RestTailCapKind;
            public float RestTailClearance;
            public float RestTailExtraMargin;
            // v22.5 hair-root HeadSphere anchor: set only for the FIRST solved joint of a hair chain whose bind-pose
            // collision envelope overlaps a Kind==3 head capsule (cranium #0 / forehead #1). Such a root sits inside/at
            // the HeadSphere; a radial capsule push would rotate the whole strand about the scalp ("hair fly-off").
            // An anchored joint follows its animated rest direction exactly (zero Verlet lag) and is exempt from ALL
            // capsule collision (legacy mid/tail loops, WuWa R13 maxDisp/outward bias + 2 final passes). Its children
            // still solve normally from this animation-driven parent frame.
            public bool HeadAnchored;
            // v22.6 configurable angle-limit cone + anti-flip half-space (per-chain manifest tuning, see ChainTuning).
            // LimitAngleDeg: 0 = no cone clamp; >0 = max deviation (deg) from the cone axis (restDir, or the head-carried
            // bind dir for Snowbreak front bangs). LimitExplicit: true = manifest limitAngleDeg, false = automatic panel
            // default. AntiFlip: half-space (+Y) normal projection after the capsule push (front skirt panels by default).
            // PanelKind: 0 none, 1 skirt front, 2 skirt side, 3 skirt back, 4 sleeve (bind-pose classification).
            public float LimitAngleDeg;
            public bool LimitExplicit;
            public bool AntiFlip;
            public float AntiFlipMaxUpDeg;
            public float AntiFlipSlackDeg;
            public int PanelKind;
            // v22.12-fix1 WuWa-only anti-clipping physics state (WuwaAntiClip == true only; zero overhead on non-WuWa games).
            public bool WuwaAntiClip;
            public int WuwaColliderMask;         // bitmask of TaperedCapsule.Kind (0..6)
            public bool WuwaIsSkirt;
            public bool WuwaIsClothOrRibbon;     // skirt / cloth / ribbon / sleeve / tail
            public bool WuwaIsFrontCloth;        // FULL-CHAIN (depth 0..N) front skirt/apron/loincloth flag
            public bool WuwaIsShortSkirt;        // short/ring pleated skirt (len < 0.28m or tipBelowPelvis < 0.16m): pure surface contact, no umbrella lift
            public bool WuwaIsSideCloth;         // bind-pose horizontal outward lateral (coat lapels / side skirt panels)
            public Vector3 WuwaPelvisOutLocal;   // bind-pose outward direction in Pelvis bone local space (pure pelvisFwd for front skirts)
            public float[] PerCapQ1Shrink;       // independent per-capsule rest tolerance at 0.35 segment sample
            public float[] PerCapQ2Shrink;       // independent per-capsule rest tolerance at 0.68 segment sample
            public float[] PerCapTailShrink;     // independent per-capsule rest tolerance at 1.00 tail sample
            public bool WuwaIdleShrinkPending;   // captured ONCE in verified upright Idle (NOT reset by ResetState on action clips!)
            public int WuwaDepth;                // chain depth from root
            public int WuwaChainId;              // unique chain root id (for cross-chain sibling coupling)
            public int WuwaSiblingA;             // nearest same-group same-depth sibling joint index (-1 = none)
            public int WuwaSiblingB;             // second nearest sibling joint index (-1 = none)
            public int WuwaFrontPairIdx;         // mirror/adjacent front-skirt sibling index (-1 = none)
            public float WuwaClothHalfWidth;     // equivalent half-width of spanned cloth panel (m)
            public float WuwaWidthMargin;        // equivalent surface thickness/width collision margin (m)
            public float WuwaLastOutwardLift;    // cached outward/forward deflection for sibling smoothness coupling
            // v22.12-fix2/fix3: chain-root reference, parent joint link, live solved direction, and anti-jitter state.
            public Transform WuwaChainRoot;
            public SpringJoint WuwaParentJoint;
            public Vector3 WuwaLastLiveDir;
            public Vector3 WuwaPrevStepDelta;
            public float WuwaLastFrameJitterDeg;
        }

        private struct PrecomputedCapsule
        {
            public float3 A;
            public float3 B;
            public float3 AB;
            public float InvAbLenSq;
            public float RadiusA;
            public float RadiusB;
            public float3 Center;
            public float BoundR;
            public float3 AxisDir;
            public float ThighLift;
            public float LegMotion; // v22.12-fix4: universal 0..1 leg deviation from Idle (0-180 deg, no 39-deg dead-zone!)
            public float ElevDeg;
            public float3 OpenSideDir; // horizontal direction from hip toward pelvis center (open side for high-knee side-drape)
            public int Kind;
        }

        private struct BindClearanceCache
        {
            public bool IsFrontBang;
            public bool SnowbreakFrontBang;
            public bool IsZZZFrontBang;
            public Quaternion FrontBangBindHeadLocalRot;
            public int MidCapIndex;
            public int MidCapKind;
            public float MidClearance;
            public float MidExtraMargin;
            public int TailCapIndex;
            public int TailCapKind;
            public float TailClearance;
            public float TailExtraMargin;
        }

        private readonly List<SpringJoint> _joints = new List<SpringJoint>();
        // v22.6 per-chain tuning (physics.springChains[] optional keys; absent = auto defaults). Loaded from the raw
        // manifest JSON at manifest.SourcePath: PetManifest.SpringChainRule does not carry these yet (WS1 owns only its
        // two physics files; LEAD_PATCH_REQUEST.md proposes the PetManifest.cs + schema additions). The key set is:
        //   limitAngleDeg (number 0..180; absent = auto; 0 = off; >0 = uniform cone half-angle for every joint),
        //   antiFlip (bool; absent = auto), antiFlipMaxUpDeg (0..45, default 8), antiFlipSlackDeg (0..45, default 10),
        //   headAnchor (bool; absent = auto bind-envelope criterion; true = force first joint of a hair chain anchored).
        private sealed class ChainTuning
        {
            public float LimitAngleDeg = -1f;
            public bool HasAntiFlip;
            public bool AntiFlip;
            public float AntiFlipMaxUpDeg = DefaultAntiFlipMaxUpDeg;
            public float AntiFlipSlackDeg = DefaultAntiFlipSlackDeg;
            public bool HasHeadAnchor;
            public bool HeadAnchor;
            public bool HasAny => LimitAngleDeg >= 0f || HasAntiFlip || HasHeadAnchor;
        }
        private static readonly ChainTuning DefaultTuning = new ChainTuning();
        // v22.6 defaults (work order: front skirt 50 deg / side-back skirt 65 deg / sleeve 65 deg).
        private const float SkirtFrontLimitDeg = 50f;
        private const float SkirtSideBackLimitDeg = 65f;
        private const float SleeveLimitDeg = 65f;
        private const float DefaultAntiFlipMaxUpDeg = 8f;
        private const float DefaultAntiFlipSlackDeg = 10f;
        private const float SkirtFrontPanelCos = 0.5f; // bind outward within +-60 deg of anatomical forward => front panel
        private const int PanelNone = 0, PanelSkirtFront = 1, PanelSkirtSide = 2, PanelSkirtBack = 3, PanelSleeve = 4;
        private readonly HashSet<Transform> _springBones = new HashSet<Transform>();
        private readonly HashSet<Transform> _claimSkippedBones = new HashSet<Transform>();
        private readonly Dictionary<Transform, BindClearanceCache> _bindClearanceCache = new Dictionary<Transform, BindClearanceCache>();
        // v22.5: bind-pose HeadSphere anchor decision per bone. Like _bindClearanceCache it must survive Clear() so a
        // SetClothEnabled rebuild (preserveBindClearance=true, no bind head capsules recomputed) replays the decision.
        private readonly Dictionary<Transform, bool> _headAnchorCache = new Dictionary<Transform, bool>();
        private bool _headAnchorActive;
        // v22.6: explicit manifest headAnchor:true can override the gfl2/gakumas game exclusion (still needs Kind3 caps).
        private bool _headAnchorExplicitAllowed;
        // v22.6 GFL2 conservation (Lead 2026-12-20): the IMPLICIT per-joint panel defaults (auto cone 50/65/65 + auto
        // antiFlip on front skirt) apply to non-GFL2 only. Explicit manifest keys (limitAngleDeg / antiFlip /
        // headAnchor) still apply to every game incl. GFL2. Cleared in Clear() and recomputed in every Build.
        private bool _autoPanelDefaults = true;
        private bool _hairBundleTightened;
        private readonly Dictionary<Transform, SpringJoint> _jointByBone = new Dictionary<Transform, SpringJoint>();
        private bool _stableAim;
        private bool _bindAware;
        private readonly Dictionary<Transform, Vector2> _bindShrinkCache = new Dictionary<Transform, Vector2>();
        private int _stepStamp;
        // v22.4 WuWa R13-v3 anti-tunnelling on the ACTIVE SpringBone path (xpbdCloth stays disabled for WuWa).
        // Enable gate: manifest.game == wuwa && _bindAware && colliderMode != 3 (not "none") && rule.group in
        // {skirt, cloth, ribbon, sleeve, tail, hair (v22.5)}. Bypass: set WuwaR13ClothEnabled=false or env
        // DESKPET_WUWA_R13_CLOTH=0/false/off. Per-chain bypass: colliderGroup "none".
        // v22.5: "hair" is now included in this gate as well (WS6 proposal) - hair joints with colliderGroup upper/lower
        // and colliderMode != 3 run the R13 anti-tunnelling kernel; bind-pose HeadSphere-anchored hair roots are exempt.
        public static bool WuwaR13ClothEnabled = true;
        // v22.5 hair-root HeadSphere anchor (first solved joint of a hair chain only; see HeadAnchored). Only games
        // whose runtime capsule set really exists and whose Kind==3 head capsules come from the normal scanner are
        // eligible (SCSP/ZZZ/Endfield/WuWa); GFL2 stays frozen, Snowbreak keeps its dedicated front-bang path and
        // Gakumas has colliders.autoGenerate=false. Rollback switch: set HairHeadAnchorEnabled=false before loading.
        public static bool HairHeadAnchorEnabled = true;
        // v22.5 bundled-child-centroid admission (TryComputeBundledChildTail). Was 25deg for every non-lower group;
        // hair is tightened to 15deg (only nearly collinear forks are bundled as one virtual bone; looser forks are
        // radial hubs -> skipped, each child strand solved independently). Ribbon/tail keep the v16 25deg rule.
        private const float HairBundledMaxSpreadDeg = 15f;
        private const float DefaultBundledMaxSpreadDeg = 25f;
        /// <summary>v22.5: joints anchored to the HeadSphere (hair chain first bones only).</summary>
        public int HeadAnchoredJointCount { get; private set; }
        /// <summary>v22.6: joints with an active angle-limit cone (explicit manifest limitAngleDeg, or a panel default).</summary>
        public int ConeLimitJointCount { get; private set; }
        /// <summary>v22.6: subset of ConeLimitJointCount that came from an explicit manifest limitAngleDeg.</summary>
        public int ExplicitConeLimitJointCount { get; private set; }
        /// <summary>v22.7: ZZZ-only head-carried-bind-frame front-bang joints (25 deg dynamic limit).</summary>
        public int ZzzFrontBangJointCount { get; private set; }
        /// <summary>v22.7: Gakumas joints whose Kind==1 thigh RestMid/RestTail bind distance lock is skipped.</summary>
        public int ThighBindLockSkippedJointCount { get; private set; }
        /// <summary>v22.6: joints under the +Y half-space anti-flip projection after the capsule push.</summary>
        public int AntiFlipJointCount { get; private set; }
        public int SkirtFrontPanelJointCount { get; private set; }
        public int SkirtSideBackPanelJointCount { get; private set; }
        public int SleeveJointCount { get; private set; }
        /// <summary>v22.6: chains that carried explicit manifest tuning keys (limitAngleDeg / antiFlip / headAnchor).</summary>
        public int TunedChainCount { get; private set; }
        private bool _r13Active;
        private const float WuwaR13NominalHeight = 1.6f; // v22.3 rest heights 1.5196..1.6478; maxDisp is a soft limit only
        /// <summary>v22.4: joints currently running the WuWa R13-v3 cloth solver path (0 = gate off).</summary>
        public int R13ClothJointCount { get; private set; }
        // v22.12 WuWa-only anti-clipping physics solver (manifest.game == "wuwa" only; rollback via static flag or env).
        public static bool WuwaAntiClipEnabled = true;
        public int WuwaAntiClipJointCount { get; private set; }
        private bool _wuwaAntiClipActive;
        private List<TaperedCapsule> _wuwaBindFullCapsules;
        private List<TaperedCapsule> _wuwaLiveFullCapsules;
        private Transform _wuwaPelvis;
        private Transform _wuwaSpine;
        private Vector3 _wuwaPelvisUpLocal = Vector3.up;
        private Vector3 _wuwaPelvisFwdLocal = Vector3.forward;
        private Vector3 _wuwaPelvisRightLocal = Vector3.right;
        private bool _wuwaHasPelvisAxes;
        private PrecomputedCapsule[] _preCaps = new PrecomputedCapsule[24];
        private float3[] _wuwaIdleCapMidLocal;
        private bool _wuwaIdleCapBaselineCaptured;
        private int _nextChainId;

        /// <summary>v22.12 WuWa-only: configure bind-pose full-body fitted capsules and pelvis anatomical frame before Build().</summary>
        public void ConfigureWuwaAntiClip(
            List<TaperedCapsule> bindFullBodyCapsules,
            Transform pelvis,
            Transform spine,
            Transform head,
            Transform upperArmL,
            Transform upperArmR)
        {
            _wuwaBindFullCapsules = bindFullBodyCapsules != null ? new List<TaperedCapsule>(bindFullBodyCapsules) : null;
            _wuwaLiveFullCapsules = bindFullBodyCapsules;
            _wuwaPelvis = pelvis;
            _wuwaSpine = spine;
            _wuwaHasPelvisAxes = false;
            if (pelvis != null)
            {
                Vector3 up = Vector3.up;
                if (head != null)
                {
                    Vector3 hp = head.position - pelvis.position;
                    if (hp.sqrMagnitude > 0.04f) up = hp.normalized;
                }
                Vector3 fwd = Vector3.forward;
                if (upperArmL != null && upperArmR != null)
                {
                    Vector3 f = Vector3.Cross(up, upperArmL.position - upperArmR.position);
                    if (f.sqrMagnitude > 1e-6f) fwd = f.normalized;
                }
                Vector3 right = Vector3.Cross(up, fwd);
                if (right.sqrMagnitude > 1e-6f) right.Normalize(); else right = Vector3.right;
                Quaternion invP = Quaternion.Inverse(pelvis.rotation);
                _wuwaPelvisUpLocal = (invP * up).normalized;
                _wuwaPelvisFwdLocal = (invP * fwd).normalized;
                _wuwaPelvisRightLocal = (invP * right).normalized;
                _wuwaHasPelvisAxes = true;
            }
        }

        /// <summary>v22.12 WuWa-only: update live full-body capsule list reference each Step (zero allocation).</summary>
        public void SetWuwaFullBodyCapsules(List<TaperedCapsule> liveFullBodyCapsules)
        {
            _wuwaLiveFullCapsules = liveFullBodyCapsules;
        }

        private static bool WuwaAntiClipEnvAllows()
        {
            string v = Environment.GetEnvironmentVariable("DESKPET_WUWA_ANTICLIP");
            if (string.IsNullOrEmpty(v)) return true;
            v = v.Trim();
            return !(v == "0" || string.Equals(v, "false", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(v, "off", StringComparison.OrdinalIgnoreCase));
        }
        // v22.1 Snowbreak-only front-bang hard limit (game == "snowbreak"). Snowbreak's UE Bip001-* bones use '-'
        // separators, which BoneNameMatcher's [_.:] character classes do not match, so CapsuleColliderBuilder finds no
        // Head bone for Snowbreak (runtime telemetry colliders == 0) and the pre-existing front-bang gate never fired.
        // Resolve the bind head frame locally here (does not alter collider generation or any other game).
        private const float SnowbreakFrontBangMaxDeg = 18f;    // spec: strict maxAngle <= 15-20 deg vs the bind silhouette
        private const float SnowbreakFrontBangMinUp = -0.10f;  // forehead hemisphere: tail not below chin level
        private Transform _snowbreakHead;
        // v22.7 ZZZ-only front-bang head-local limit (game == "zzz"): a separate Head reference (never shared with the
        // Snowbreak one) so GFL2/other games keep their exact v22.6 path.
        private const float ZzzFrontBangMaxDeg = 25f;
        private Transform _frontBangHead;
        private bool _zzzFrontBangActive;
        // v22.7 Gakumas-only (game == "gakumas"): skip the Kind==1 thigh bind distance lock (RestMid/RestTailClearance);
        // the normal capsule radius push and spring physics stay active.
        private bool _gakumasThighBindLockSkip;

        public int ChainCount { get; private set; }
        public int JointCount => _joints.Count;
        public int OverlapCount { get; private set; }
        /// <summary>v22: FollowAnimation joints currently using the Snowbreak stable-aim/twist-lock animation-world rest frame.</summary>
        public int StableAimJointCount { get; private set; }
        /// <summary>v22.1: Snowbreak front-bang joints under the strict 18 deg bind-frame limit + collider exclusion.</summary>
        public int SnowbreakFrontBangJointCount { get; private set; }
        /// <summary>被 XPBD 排除的匹配根或遍历到的分支入口，按 Transform 去重。</summary>
        public int ClaimSkipCount { get; private set; }

        public void Build(
            GameObject root,
            PetManifest manifest,
            HashSet<Transform> claimedBones,
            List<TaperedCapsule> bindLowerCapsules = null,
            bool preserveBindClearance = false,
            List<TaperedCapsule> bindUpperCapsules = null)
        {
            Transform prevSnowbreakHead = _snowbreakHead;
            Transform prevFrontBangHead = _frontBangHead;
            List<TaperedCapsule> prevWuwaBindFull = _wuwaBindFullCapsules;
            List<TaperedCapsule> prevWuwaLiveFull = _wuwaLiveFullCapsules;
            Transform prevWuwaPelvis = _wuwaPelvis;
            Transform prevWuwaSpine = _wuwaSpine;
            Vector3 prevWuwaUpL = _wuwaPelvisUpLocal;
            Vector3 prevWuwaFwdL = _wuwaPelvisFwdLocal;
            Vector3 prevWuwaRightL = _wuwaPelvisRightLocal;
            bool prevWuwaHasAxes = _wuwaHasPelvisAxes;
            Clear();
            // v22 B5: explicit game branch (never GFL2 / never WuWa / ZZZ / SCSP / Gakumas / Endfield).
            // Only Snowbreak explicit followAnimation chains use the animation-world rest frame + twist lock;
            // all other manifests keep the exact v21 code path (restWorldRot = parent.rotation * local).
            _stableAim = manifest != null
                && string.Equals(manifest.game, "snowbreak", StringComparison.OrdinalIgnoreCase);
            // v22.3 WuWa-only bind-aware collider mode (never GFL2 / ZZZ / Snowbreak / SCSP / Gakumas / Endfield).
            _bindAware = manifest != null
                && string.Equals(manifest.game, "wuwa", StringComparison.OrdinalIgnoreCase);
            _r13Active = _bindAware && WuwaR13ClothEnabled && WuwaR13EnvAllows();
            if (_bindAware && prevWuwaBindFull != null && prevWuwaBindFull.Count > 0)
            {
                _wuwaBindFullCapsules = prevWuwaBindFull;
                _wuwaLiveFullCapsules = prevWuwaLiveFull;
                _wuwaPelvis = prevWuwaPelvis;
                _wuwaSpine = prevWuwaSpine;
                _wuwaPelvisUpLocal = prevWuwaUpL;
                _wuwaPelvisFwdLocal = prevWuwaFwdL;
                _wuwaPelvisRightLocal = prevWuwaRightL;
                _wuwaHasPelvisAxes = prevWuwaHasAxes;
            }
            _wuwaAntiClipActive = _bindAware && WuwaAntiClipEnabled && WuwaAntiClipEnvAllows()
                && _wuwaBindFullCapsules != null && _wuwaBindFullCapsules.Count > 0;
            // v22.6 Lead integration: implicit panel defaults are opt-in only for the two games tuned in this release
            // (WuWa sitting/long-skirt + Snowbreak hair); other games keep their proven v22.5 behavior and can still opt in
            // with explicit manifest keys. Phase-2 visual review showed Gakumas skirts exploding under the broad implicit default.
            _autoPanelDefaults = manifest != null && (string.Equals(manifest.game, "wuwa", StringComparison.OrdinalIgnoreCase)
                || string.Equals(manifest.game, "snowbreak", StringComparison.OrdinalIgnoreCase));
            // v22.5: hair bundled-hub tightening is active for every game except the frozen GFL2 baseline.
            _hairBundleTightened = HairHeadAnchorEnabled && manifest != null
                && !string.Equals(manifest.game, "gfl2", StringComparison.OrdinalIgnoreCase);
            // v22.7: ZZZ-only dynamic front-bang head-local limit; Gakumas-only thigh bind-lock skip. Both flags are
            // false for GFL2 (and every other game), so the frozen GFL2 path is untouched.
            _zzzFrontBangActive = manifest != null
                && string.Equals(manifest.game, "zzz", StringComparison.OrdinalIgnoreCase);
            _gakumasThighBindLockSkip = manifest != null
                && string.Equals(manifest.game, "gakumas", StringComparison.OrdinalIgnoreCase);
            if (!preserveBindClearance)
                _bindClearanceCache.Clear();
            if (root == null || manifest?.physics?.springChains == null || manifest.physics.springChains.Count == 0)
                return;

            List<PetManifest.SpringChainRule> rules = manifest.physics.springChains;
            var compiledRules = new List<Tuple<Regex, PetManifest.SpringChainRule, ChainTuning>>();
            List<ChainTuning> chainTunings = LoadChainTunings(manifest, rules);
            TunedChainCount = 0;

            for (int i = 0; i < rules.Count; i++)
            {
                PetManifest.SpringChainRule rule = rules[i];
                if (rule == null || string.IsNullOrWhiteSpace(rule.rootPattern)) continue;
                try
                {
                    var re = new Regex(rule.rootPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                    ChainTuning tuning = chainTunings != null && i < chainTunings.Count && chainTunings[i] != null
                        ? chainTunings[i] : new ChainTuning();
                    if (tuning.HasAny) TunedChainCount++;
                    compiledRules.Add(new Tuple<Regex, PetManifest.SpringChainRule, ChainTuning>(re, rule, tuning));
                }
                catch (ArgumentException ex)
                {
                    Debug.LogWarning($"[SpringBoneRigBuilder] Invalid rootPattern '{rule.rootPattern}': {ex.Message}");
                }
            }

            if (compiledRules.Count == 0) return;

            // 在绑定态获取与 UpperBodyCapsules[0..1] 完全同源的头部/额头碰撞体与解剖朝向，
            // 用于自动识别前额短刘海并建立绑定态间隙下限（无需逐角色改 manifest 正则）
            Transform headBone = null;
            Vector3 bindUp = Vector3.up;
            Vector3 bindFwd = Vector3.forward;
            var bindHeadCapsules = new List<TaperedCapsule>(2);
            if (_bindAware)
            {
                // WuWa: do NOT enable the legacy forehead/head-capsule bind frame. Its hair chains are handled by
                // the bind-gap shrink below; keeping headBone null preserves the v22.2 WuWa spring parameters exactly.
                _snowbreakHead = null;
                _frontBangHead = null;
                // v22.5: hair-root HeadSphere anchoring (HeadAnchored) needs the bind-pose Kind==3 head capsules only;
                // the forehead/bind-clearance classifier below stays gated by !_bindAware, so the v22.3 bind-shrink
                // path and every WuWa spring parameter are otherwise untouched.
                if (!preserveBindClearance)
                    CapsuleColliderBuilder.TryComputeBindHeadCapsules(
                        root, manifest?.physics?.colliders, out headBone, out bindUp, out bindFwd, bindHeadCapsules);
            }
            else if (!preserveBindClearance)
            {
                CapsuleColliderBuilder.TryComputeBindHeadCapsules(
                    root, manifest?.physics?.colliders, out headBone, out bindUp, out bindFwd, bindHeadCapsules);
                // v22.1 Snowbreak-only fallback (never GFL2 / WuWa / ZZZ / SCSP / Gakumas / Endfield): resolve the bind
                // head frame from the hyphenated UE bones (Bip001-Head / Bip001-Pelvis / Bip001-L-UpperArm /
                // Bip001-R-UpperArm) so the front-bang classifier below becomes active for Snowbreak hair chains.
                if (_stableAim && (headBone == null || bindHeadCapsules == null || bindHeadCapsules.Count == 0))
                    TryResolveSnowbreakBindHead(root, manifest, out headBone, out bindUp, out bindFwd, bindHeadCapsules);
                _snowbreakHead = _stableAim ? headBone : null;
                _frontBangHead = _zzzFrontBangActive ? headBone : null;
            }
            else
            {
                // SetClothEnabled rebuild: keep the head binding resolved by the original bind-pose Build.
                _snowbreakHead = prevSnowbreakHead;
                _frontBangHead = prevFrontBangHead;
            }

            // v22.5 flags are computed in the original bind-pose Build only; SetClothEnabled rebuilds (preserve=true)
            // replay the cached anchor decisions and never re-request the SCSP auto-capsule force.
            if (!preserveBindClearance && manifest != null && manifest.physics?.colliders != null)
            {
                // v22.5 SCSP engine auto-chain: AutoSpringBoneHook appends hair/skirt/ribbon/tail rules to the in-memory
                // manifest when springChains is empty, but every SCSP manifest still carries colliders.autoGenerate=false.
                // CompositePhysicsRig's ctor then skips ScanSkeleton/UpdateWorldCapsules, so the auto chains ran with
                // ZERO capsules. Register a bind-pose skeleton snapshot here; the first UpdateWorldCapsules(cfg) for
                // this same ColliderConfig adopts it and builds the normal gentle capsule set instead.
                bool autoCapsulesRequested = false;
                if (string.Equals(manifest.game, "scsp", StringComparison.OrdinalIgnoreCase) && !manifest.physics.colliders.autoGenerate)
                {
                    CapsuleColliderBuilder.RequestAutoCapsulesForAutoChain(root, manifest.physics.colliders);
                    autoCapsulesRequested = true;
                }

                // v22.5 hair-root anchor eligibility: collision must actually run (autoGenerate=true, or the SCSP force
                // above) and a Kind==3 head capsule must really exist in the runtime upper capsule set. GFL2 is excluded
                // to keep its frozen baseline; Gakumas has no capsules at all (autoGenerate=false). Snowbreak (WS3):
                // 13/16 chars resolve HeadRe -> skinned `socket_head` and DO build Kind3 capsules -> eligible. lyfe/
                // lyfe_02/marian resolve no Head -> UpdateWorldCapsules builds no Kind3 capsule (their bind "overlap" is
                // only against the local front-bang fallback frame, not a collider) -> must NOT anchor anything.
                string anchorGame = manifest.game ?? "";
                bool anchorGameEligible = !string.Equals(anchorGame, "gfl2", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(anchorGame, "gakumas", StringComparison.OrdinalIgnoreCase);
                bool runtimeKind3 = false;
                if (bindUpperCapsules != null)
                {
                    for (int c = 0; c < bindUpperCapsules.Count; c++)
                    {
                        if (bindUpperCapsules[c].Kind == 3) { runtimeKind3 = true; break; }
                    }
                }
                bool anchorStructural = HairHeadAnchorEnabled
                    && (manifest.physics.colliders.autoGenerate || autoCapsulesRequested)
                    && (runtimeKind3 || autoCapsulesRequested)
                    && headBone != null && bindHeadCapsules != null && bindHeadCapsules.Count > 0;
                _headAnchorActive = anchorStructural && anchorGameEligible;
                _headAnchorExplicitAllowed = anchorStructural; // explicit headAnchor:true may override the game exclusion
            }

            Transform[] allTransforms = root.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < allTransforms.Length; i++)
            {
                Transform t = allTransforms[i];
                if (t == null || t.parent == null) continue;

                if (_springBones.Contains(t)) continue;

                for (int r = 0; r < compiledRules.Count; r++)
                {
                    if (compiledRules[r].Item1.IsMatch(t.name))
                    {
                        if (IsClaimedSubtreeBone(t, claimedBones))
                        {
                            RecordClaimSkip(t);
                            break;
                        }
                        if (AddChain(
                            t, compiledRules[r].Item2, compiledRules[r].Item3, claimedBones,
                            bindLowerCapsules, headBone, bindUp, bindFwd, bindHeadCapsules,
                            preserveBindClearance, bindUpperCapsules))
                        {
                            ChainCount++;
                        }
                        break;
                    }
                }
            }

            // 红线自检：验证无任何 SpringBone 与 XPBD claimedBones 重叠
            // （构建期已按“认领骨 + 整棵子树”过滤，正常情况下恒为 0；此处保留运行时断言）
            int overlap = 0;
            foreach (Transform sb in _springBones)
            {
                if (IsClaimedSubtreeBone(sb, claimedBones)) overlap++;
            }
            OverlapCount = overlap;

            StableAimJointCount = 0;
            SnowbreakFrontBangJointCount = 0;
            ZzzFrontBangJointCount = 0;
            R13ClothJointCount = 0;
            HeadAnchoredJointCount = 0;
            WuwaAntiClipJointCount = 0;
            for (int i = 0; i < _joints.Count; i++)
            {
                if (_joints[i].StableAim) StableAimJointCount++;
                if (_joints[i].SnowbreakFrontBang) SnowbreakFrontBangJointCount++;
                if (_joints[i].IsZZZFrontBang) ZzzFrontBangJointCount++;
                if (_joints[i].R13Cloth) R13ClothJointCount++;
                if (_joints[i].HeadAnchored) HeadAnchoredJointCount++;
                if (_joints[i].WuwaAntiClip) WuwaAntiClipJointCount++;
            }
            if (_wuwaAntiClipActive && WuwaAntiClipJointCount > 0)
            {
                BuildWuwaSiblingLinks();
                Debug.Log("[SpringBoneRigBuilder] v22.12 WuWa anti-clipping physics active joints=" + WuwaAntiClipJointCount + "/" + _joints.Count +
                          " fullCaps=" + (_wuwaBindFullCapsules != null ? _wuwaBindFullCapsules.Count : 0) +
                          " (per-capsule rest tolerance + 3-sample segment push + thigh-top front-skirt drape + directional anti-inward + sibling skirt coupling)");
            }
            if (StableAimJointCount > 0)
                Debug.Log("[SpringBoneRigBuilder] v22 snowbreak stable-aim/twist-lock joints=" + StableAimJointCount + "/" + _joints.Count + " (animation-world rest frame; solver-parent feedback disabled)");
            if (SnowbreakFrontBangJointCount > 0)
                Debug.Log("[SpringBoneRigBuilder] v22.1 snowbreak front-bang hard limit joints=" + SnowbreakFrontBangJointCount + "/" + _joints.Count + " maxAim=" + SnowbreakFrontBangMaxDeg + "deg (head-bound bind frame; colliderExcluded=true)");
            if (ZzzFrontBangJointCount > 0)
                Debug.Log("[SpringBoneRigBuilder] v22.7 zzz front-bang head-local limit joints=" + ZzzFrontBangJointCount + "/" + _joints.Count + " maxAim=" + ZzzFrontBangMaxDeg + "deg (head-bound bind axis; capsule collision retained)");
            if (R13ClothJointCount > 0)
                Debug.Log("[SpringBoneRigBuilder] v22.4 WuWa R13-v3 cloth joints=" + R13ClothJointCount + "/" + _joints.Count +
                          " (maxDisp clamp before collision + 2-pass final projection + outward normal + 0.90 pushback damping)");
            if (HeadAnchoredJointCount > 0)
                Debug.Log("[SpringBoneRigBuilder] v22.5 hair-root HeadSphere anchor joints=" + HeadAnchoredJointCount + "/" + _joints.Count +
                          " (bind-pose envelope overlap with Kind3 head capsule -> pinned to animated rest + collision-exempt)");
            if (HairHeadAnchorEnabled && !_headAnchorActive && manifest != null && manifest.game != null && manifest.game.Length > 0
                && manifest.physics?.colliders != null && (manifest.physics.colliders.autoGenerate || string.Equals(manifest.game, "scsp", StringComparison.OrdinalIgnoreCase)))
                Debug.Log("[SpringBoneRigBuilder] v22.5 hair-root anchor inactive game=" + manifest.game + " (gate: gfl2/snowbreak/gakumas excluded or no bind Kind3 head capsules)");

            // v22.6 counters + one-shot proof lines for the Lead's final Player.log (cone limit / anti-flip / tuning).
            ConeLimitJointCount = 0;
            ExplicitConeLimitJointCount = 0;
            ThighBindLockSkippedJointCount = 0;
            AntiFlipJointCount = 0;
            SkirtFrontPanelJointCount = 0;
            SkirtSideBackPanelJointCount = 0;
            SleeveJointCount = 0;
            for (int i = 0; i < _joints.Count; i++)
            {
                SpringJoint j = _joints[i];
                if (HasActiveConeLimit(j.LimitAngleDeg, j.SnowbreakFrontBang, j.IsZZZFrontBang))
                {
                    ConeLimitJointCount++;
                    if (j.LimitExplicit) ExplicitConeLimitJointCount++;
                }
                if (j.SkipThighBindLock && ((j.RestMidCapIndex >= 0 && j.RestMidCapKind == 1) || (j.RestTailCapIndex >= 0 && j.RestTailCapKind == 1)))
                    ThighBindLockSkippedJointCount++;
                if (j.AntiFlip) AntiFlipJointCount++;
                if (j.PanelKind == PanelSkirtFront) SkirtFrontPanelJointCount++;
                else if (j.PanelKind == PanelSkirtSide || j.PanelKind == PanelSkirtBack) SkirtSideBackPanelJointCount++;
                else if (j.PanelKind == PanelSleeve) SleeveJointCount++;
            }
            if (ConeLimitJointCount > 0)
                Debug.Log("[SpringBoneRigBuilder] v22.6 angle-limit cone joints=" + ConeLimitJointCount + "/" + _joints.Count +
                          " explicit=" + ExplicitConeLimitJointCount + " auto=" + (ConeLimitJointCount - ExplicitConeLimitJointCount) +
                          " (skirtFront=" + SkirtFrontPanelJointCount + " auto50, skirtSideBack=" + SkirtSideBackPanelJointCount +
                          " auto65, sleeve=" + SleeveJointCount + " auto65, snowbreakHeadLocal=" + SnowbreakFrontBangJointCount +
                          ", zzzHeadLocal=" + ZzzFrontBangJointCount +
                          "; auto includes dynamic head-local; cone-then-cap intersection; clamp after Verlet + after capsule push + finalDir)");
            if (AntiFlipJointCount > 0)
                Debug.Log("[SpringBoneRigBuilder] v22.6 antiFlip +Y half-space joints=" + AntiFlipJointCount + "/" + _joints.Count +
                          " (post-capsule normal projection; maxUpDeg=" + DefaultAntiFlipMaxUpDeg + " slackDeg=" + DefaultAntiFlipSlackDeg + ")");
            if (ThighBindLockSkippedJointCount > 0)
                Debug.Log("[SpringBoneRigBuilder] v22.7 gakumas thigh bind-lock skip joints=" + ThighBindLockSkippedJointCount + "/" + _joints.Count +
                          " (Kind==1 RestMid/RestTailClearance ignored; normal capsule radius push + spring kept)");
            if (TunedChainCount > 0)
                Debug.Log("[SpringBoneRigBuilder] v22.6 manifest springChain tuning chains=" + TunedChainCount + "/" + rules.Count +
                          " (limitAngleDeg/antiFlip/headAnchor)");
        }

        /// <summary>
        /// 骨骼本身或任一祖先属于 XPBD 认领集合（即位于认领骨骼子树内）。
        /// 调用方（CompositePhysicsRig）会展开整棵子树，这里沿父链补一次判断，
        /// 使“跳过认领骨骼及其子树”这条契约不依赖调用方集合是否已做闭包。
        /// </summary>
        private static bool IsClaimedSubtreeBone(Transform bone, HashSet<Transform> claimedBones)
        {
            if (claimedBones == null || claimedBones.Count == 0 || bone == null) return false;
            for (Transform t = bone; t != null; t = t.parent)
            {
                if (claimedBones.Contains(t)) return true;
            }
            return false;
        }

        private static bool IsDescendantOf(Transform bone, Transform ancestor)
        {
            if (bone == null || ancestor == null) return false;
            for (Transform t = bone.parent; t != null; t = t.parent)
            {
                if (t == ancestor) return true;
            }
            return false;
        }

        /// <summary>v22.7 ZZZ-only first-joint front-bang gate. s = |lateral| (left/right symmetric; a signed lateral
        /// would also match the opposite-side locks, e.g. corin Hair_S_10 at s=-0.064).</summary>
        private static bool IsZZZFrontBangFirstJoint(bool isHairGroup, bool isUnderHead, float f, float lateralAbs, float u, float dirF, float upTail)
        {
            if (!isHairGroup || !isUnderHead) return false;
            if (!(upTail > -0.045f)) return false;
            return (f >= 0.03f && lateralAbs <= 0.055f)
                || (f >= 0.04f && lateralAbs <= 0.095f && u >= 0.08f && dirF > 0.05f);
        }

        /// <summary>v22.7: an active angle-limit cone in Step = explicit/auto limitAngleDeg, Snowbreak dynamic 18 deg,
        /// or ZZZ dynamic 25 deg. Used by ConeLimitJointCount so dynamic front-bang limits are included.</summary>
        private static bool HasActiveConeLimit(float limitAngleDeg, bool snowbreakFrontBang, bool zzzFrontBang)
        {
            return limitAngleDeg > 0f || snowbreakFrontBang || zzzFrontBang;
        }

        /// <summary>v22.7: whether a capsule uses the bind-pose distance lock (RestMid/RestTailClearance).
        /// Gakumas skips the lock for Kind==1 thigh capsules only; all other capsules and games are unchanged.</summary>
        private static bool IsBindLockedCapsule(bool skipThighBindLock, int capIndex, int capKind, int restCapIndex, int restCapKind)
        {
            if (skipThighBindLock && capKind == 1) return false;
            return capIndex == restCapIndex && capKind == restCapKind;
        }

        private void RecordClaimSkip(Transform bone)
        {
            if (bone != null && _claimSkippedBones.Add(bone))
                ClaimSkipCount = _claimSkippedBones.Count;
        }

        /// <summary>
        /// v22.1 Snowbreak-only bind head frame fallback. Snowbreak UE skeletons use hyphenated Bip001-* names
        /// (Bip001-Head / Bip001-Pelvis / Bip001-L-UpperArm / Bip001-R-UpperArm) that BoneNameMatcher does not match,
        /// so CapsuleColliderBuilder.Head stays null and the front-bang classifier never activates. Resolve the same
        /// head capsules / anatomical axes locally from those names; never touches the live collider lists.
        /// </summary>
        private static bool TryResolveSnowbreakBindHead(
            GameObject root,
            PetManifest manifest,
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

            // v22.6 unified Snowbreak head recognition (shared with CapsuleColliderBuilder): accept the skinned hair
            // parent `socket_head` or the hyphenated Biped head, plus Bip001-Pelvis / Bip001-L/R-UpperArm.
            Transform head = null, socketHead = null, pelvis = null, upperArmL = null, upperArmR = null;
            Transform[] all = root.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < all.Length; i++)
            {
                Transform t = all[i];
                if (t == null) continue;
                string n = t.name;
                if (socketHead == null && CapsuleColliderBuilder.IsSnowbreakSocketHeadName(n)) { socketHead = t; continue; }
                if (head == null && CapsuleColliderBuilder.IsSnowbreakHeadName(n)) { head = t; continue; }
                if (pelvis == null && CapsuleColliderBuilder.IsSnowbreakPelvisName(n)) { pelvis = t; continue; }
                if (upperArmL == null && CapsuleColliderBuilder.IsSnowbreakUpperArmName(n, true)) { upperArmL = t; continue; }
                if (upperArmR == null && CapsuleColliderBuilder.IsSnowbreakUpperArmName(n, false)) upperArmR = t;
            }
            if (head == null) head = socketHead; // Bip001-Head preferred (all hair is under it); socket_head only as fallback
            if (head == null) return false;

            Vector3 up = Vector3.up;
            if (pelvis != null)
            {
                Vector3 hp = head.position - pelvis.position;
                if (hp.sqrMagnitude > 0.04f) up = hp.normalized;
            }
            Vector3 fwd = Vector3.forward;
            if (upperArmL != null && upperArmR != null)
            {
                Vector3 f = Vector3.Cross(up, upperArmL.position - upperArmR.position);
                if (f.sqrMagnitude > 1e-6f) fwd = f.normalized;
            }

            PetManifest.ColliderConfig cfg = manifest?.physics?.colliders;
            float pelvisRadius = cfg != null ? Mathf.Clamp(cfg.pelvisRadius, 0.02f, 0.25f) : CapsuleColliderBuilder.DefaultPelvisRadius;
            float radiusScale = Mathf.Clamp(pelvisRadius / CapsuleColliderBuilder.DefaultPelvisRadius, 0.5f, 2.5f);
            float upperScale = 0.90f;
            if (upperArmL != null && upperArmR != null)
                upperScale = Mathf.Clamp(Vector3.Distance(upperArmL.position, upperArmR.position) / 0.225f, 0.72f, 1.05f);
            upperScale *= radiusScale;

            CapsuleColliderBuilder.AddHeadCapsules(head.position, up, fwd, upperScale, outHeadCapsules);
            if (outHeadCapsules.Count == 0) return false;
            headBone = head; bindUp = up; bindFwd = fwd;
            return true;
        }

        private bool AddChain(
            Transform chainRoot,
            PetManifest.SpringChainRule rule,
            ChainTuning tuning,
            HashSet<Transform> claimedBones,
            List<TaperedCapsule> bindLowerCapsules,
            Transform headBone,
            Vector3 bindUp,
            Vector3 bindFwd,
            List<TaperedCapsule> bindHeadCapsules,
            bool preserveBindClearance,
            List<TaperedCapsule> bindUpperCapsules)
        {
            int added = 0;
            int chainStartIdx = _joints.Count;
            var queue = new Queue<Transform>();
            queue.Enqueue(chainRoot);
            if (tuning == null) tuning = DefaultTuning;
            bool isSkirtGroup = string.Equals(rule.group, "skirt", StringComparison.OrdinalIgnoreCase);
            string panelGroup = string.IsNullOrEmpty(rule.group) ? "" : rule.group.Trim().ToLowerInvariant();
            bool groupEligibleForSleeve = panelGroup == "ribbon" || panelGroup == "cloth" || panelGroup == "sleeve" || panelGroup == "sleeves";

            float stiffness = Mathf.Clamp(rule.stiffness, 0.01f, 4f);
            float drag = Mathf.Clamp(rule.drag, 0.01f, 1f);
            float gravity = Mathf.Clamp(rule.gravity, 0f, 3f);
            bool useLower = string.Equals(rule.group, "skirt", StringComparison.OrdinalIgnoreCase)
                || string.Equals(rule.group, "cloth", StringComparison.OrdinalIgnoreCase);
            bool isHairGroup = string.Equals(rule.group, "hair", StringComparison.OrdinalIgnoreCase);
            bool followAnim = rule.followAnimation;
            // v22.3 optional per-chain collider-group association (default "auto" = legacy behaviour).
            string colliderGroup = string.IsNullOrEmpty(rule.colliderGroup) ? "auto" : rule.colliderGroup.Trim().ToLowerInvariant();
            int colliderMode = 0;
            if (colliderGroup == "upper") { colliderMode = 1; useLower = false; }
            else if (colliderGroup == "lower") { colliderMode = 2; useLower = true; }
            else if (colliderGroup == "none") { colliderMode = 3; useLower = false; }

            Vector3 headCenterBind = headBone != null && bindHeadCapsules != null && bindHeadCapsules.Count > 0
                ? (Vector3)bindHeadCapsules[0].A
                : (headBone != null ? headBone.position : Vector3.zero);

            while (queue.Count > 0)
            {
                Transform bone = queue.Dequeue();
                if (bone == null || bone.parent == null) continue;
                if (IsClaimedSubtreeBone(bone, claimedBones)) { RecordClaimSkip(bone); continue; }
                if (!_springBones.Add(bone)) continue;

                // 多子分支枢纽骨处理：
                // - 下装/布料（如胸前蝴蝶结总根 Cloth_MF01 分出多条飘带）严格跳过枢纽骨，防止扭歪兄弟链条；
                // - 头发/饰带（!useLower）仅在子分支最大夹角 > 25°（辐射状枢纽）时跳过，
                //   同向成束的分叉刘海/马尾根部则取子骨质心方向参与弹性解算，避免发根僵直。
                Vector3 tailWorld;
                float length;
                if (bone.childCount > 1)
                {
                    for (int c = 0; c < bone.childCount; c++)
                    {
                        queue.Enqueue(bone.GetChild(c));
                    }
                    // v22.12-fix3 WuWa-only skirt spine-hub admission: WuWa side skirts (e.g. wuwa_1311 Bone_Skirt011_L/R,
                    // 012_L/R, 015_L/R) attach tiny 9.8mm leaf ornaments or sub-hem branches onto the main skirt spine.
                    // Skipping those nodes froze the top 150mm of the side skirt rigidly into lifted thighs/calves!
                    // Admit ONLY when a clear dominant spine continuation exists (never radial waist hubs).
                    if (_wuwaAntiClipActive && isSkirtGroup && TryComputeWuwaSkirtSpineTail(bone, bone != chainRoot, out tailWorld, out length))
                    {
                        // Solved as part of the main skirt spine; children still queued above.
                    }
                    else
                    {
                        // v22.5: hair bundled-child-centroid admission tightened 25deg -> 15deg (HairBundledMaxSpreadDeg);
                        // ribbon/tail keep the v16 25deg rule; non-WuWa skirt/cloth skip every multi-child hub as before.
                        float bundledMaxSpread = (isHairGroup && _hairBundleTightened) ? HairBundledMaxSpreadDeg : DefaultBundledMaxSpreadDeg;
                        if (useLower || !TryComputeBundledChildTail(bone, bundledMaxSpread, out tailWorld, out length))
                        {
                            continue;
                        }
                    }
                }
                else if (bone.childCount == 1)
                {
                    Transform child = bone.GetChild(0);
                    tailWorld = child.position;
                    length = Vector3.Distance(bone.position, tailWorld);
                    queue.Enqueue(child);
                }
                else
                {
                    Vector3 dir = bone.position - bone.parent.position;
                    if (dir.sqrMagnitude < 1e-6f) dir = Vector3.down;
                    length = Mathf.Clamp(dir.magnitude, 0.03f, 0.15f);
                    tailWorld = bone.position + dir.normalized * length;
                }

                if (length < 0.005f)
                {
                    // 子骨与当前骨重合：退化为沿父骨方向外推，避免 BoneLength=0 / LocalAxis 归零
                    Vector3 fallbackDir = bone.position - bone.parent.position;
                    if (fallbackDir.sqrMagnitude < 1e-6f) fallbackDir = Vector3.down;
                    length = Mathf.Clamp(fallbackDir.magnitude, 0.03f, 0.15f);
                    tailWorld = bone.position + fallbackDir.normalized * length;
                }

                Vector3 tailDir = tailWorld - bone.position;
                Vector3 localAxis = tailDir.sqrMagnitude > 1e-8f
                    ? bone.InverseTransformDirection(tailDir.normalized)
                    : Vector3.zero;
                if (localAxis.sqrMagnitude < 1e-6f)
                {
                    Vector3 parentDir = bone.position - bone.parent.position;
                    localAxis = parentDir.sqrMagnitude > 1e-8f
                        ? bone.InverseTransformDirection(parentDir.normalized)
                        : Vector3.up;
                }
                if (localAxis.sqrMagnitude < 1e-6f) localAxis = Vector3.up;

                bool isFrontBang = false;
                // v22.1 Snowbreak front-bang state (game == "snowbreak" only; always false for every other game)
                bool snowbreakFrontBang = false;
                // v22.7 ZZZ-only front-bang state (game == "zzz" only; separate from the global isFrontBang).
                bool isZZZFrontBang = false;
                Quaternion frontBangBindHeadLocalRot = Quaternion.identity;
                int restMidCapIdx = -1, restMidCapKind = -1;
                float restMidClearance = 0f, restMidExtraMargin = 0f;
                int restTailCapIdx = -1, restTailCapKind = -1;
                float restTailClearance = 0f, restTailExtraMargin = 0f;

                if (useLower && !_bindAware)
                {
                    if (preserveBindClearance && _bindClearanceCache.TryGetValue(bone, out BindClearanceCache cached))
                    {
                        restMidCapIdx = cached.MidCapIndex;
                        restMidCapKind = cached.MidCapKind;
                        restMidClearance = cached.MidClearance;
                        restMidExtraMargin = cached.MidExtraMargin;
                        restTailCapIdx = cached.TailCapIndex;
                        restTailCapKind = cached.TailCapKind;
                        restTailClearance = cached.TailClearance;
                        restTailExtraMargin = cached.TailExtraMargin;
                    }
                    else if (!preserveBindClearance && bindLowerCapsules != null && bindLowerCapsules.Count > 0)
                    {
                        // 仅在 Bind Pose 初次构建时对紧贴躯干/髋腿表面（距标准胶囊表层 <= 2.5cm）的下装骨骼
                        // 记录实测间隙下限 + 3.5mm 防穿模余量，并缓存以防 SetClothEnabled 重建时被动画姿态污染
                        const float BodyHuggingThreshold = 0.025f;
                        const float AntiPokeMargin = 0.0035f;
                        float3 midWorld = ((float3)bone.position + (float3)tailWorld) * 0.5f;
                        FindClosestBindCapsule(midWorld, bindLowerCapsules, BodyHuggingThreshold, AntiPokeMargin,
                            out restMidCapIdx, out restMidCapKind, out restMidClearance, out restMidExtraMargin);
                        FindClosestBindCapsule((float3)tailWorld, bindLowerCapsules, BodyHuggingThreshold, AntiPokeMargin,
                            out restTailCapIdx, out restTailCapKind, out restTailClearance, out restTailExtraMargin);
                        _bindClearanceCache[bone] = new BindClearanceCache
                        {
                            IsFrontBang = false,
                            MidCapIndex = restMidCapIdx,
                            MidCapKind = restMidCapKind,
                            MidClearance = restMidClearance,
                            MidExtraMargin = restMidExtraMargin,
                            TailCapIndex = restTailCapIdx,
                            TailCapKind = restTailCapKind,
                            TailClearance = restTailClearance,
                            TailExtraMargin = restTailExtraMargin,
                        };
                    }
                }
                else if (isHairGroup && !_bindAware)
                {
                    if (preserveBindClearance && _bindClearanceCache.TryGetValue(bone, out BindClearanceCache cachedHair))
                    {
                        isFrontBang = cachedHair.IsFrontBang;
                        snowbreakFrontBang = cachedHair.SnowbreakFrontBang;
                        isZZZFrontBang = cachedHair.IsZZZFrontBang;
                        frontBangBindHeadLocalRot = cachedHair.FrontBangBindHeadLocalRot;
                        restMidCapIdx = cachedHair.MidCapIndex;
                        restMidCapKind = cachedHair.MidCapKind;
                        restMidClearance = cachedHair.MidClearance;
                        restMidExtraMargin = cachedHair.MidExtraMargin;
                        restTailCapIdx = cachedHair.TailCapIndex;
                        restTailCapKind = cachedHair.TailCapKind;
                        restTailClearance = cachedHair.TailClearance;
                        restTailExtraMargin = cachedHair.TailExtraMargin;
                    }
                    else if (!preserveBindClearance && headBone != null && bindHeadCapsules != null && bindHeadCapsules.Count > 0
                             && IsDescendantOf(bone, headBone))
                    {
                        // 自动识别前额短刘海：位于头部前侧且在下巴以上、绑定态紧贴颅骨/额头表层（<= 3.5cm）
                        Vector3 midPos = (bone.position + tailWorld) * 0.5f;
                        float fwdMid = Vector3.Dot(midPos - headCenterBind, bindFwd);
                        float fwdTail = Vector3.Dot(tailWorld - headCenterBind, bindFwd);
                        float upTail = Vector3.Dot(tailWorld - headBone.position, bindUp);
                        if ((fwdMid > 0.012f || fwdTail > 0.012f) && upTail > -0.045f)
                        {
                            const float ForeheadHuggingThreshold = 0.035f;
                            const float BangAntiPokeMargin = 0.0015f;
                            FindClosestBindCapsule((float3)midPos, bindHeadCapsules, ForeheadHuggingThreshold, BangAntiPokeMargin,
                                out restMidCapIdx, out restMidCapKind, out restMidClearance, out restMidExtraMargin);
                            FindClosestBindCapsule((float3)tailWorld, bindHeadCapsules, ForeheadHuggingThreshold, BangAntiPokeMargin,
                                out restTailCapIdx, out restTailCapKind, out restTailClearance, out restTailExtraMargin);
                            if (restMidCapIdx >= 0 || restTailCapIdx >= 0)
                            {
                                isFrontBang = true;
                                _bindClearanceCache[bone] = new BindClearanceCache
                                {
                                    IsFrontBang = true,
                                    MidCapIndex = restMidCapIdx,
                                    MidCapKind = restMidCapKind,
                                    MidClearance = restMidClearance,
                                    MidExtraMargin = restMidExtraMargin,
                                    TailCapIndex = restTailCapIdx,
                                    TailCapKind = restTailCapKind,
                                    TailClearance = restTailClearance,
                                    TailExtraMargin = restTailExtraMargin,
                                };
                            }
                        }

                        // v22.1 Snowbreak-only strict front-bang classification (never runs for GFL2 / other games).
                        // The existing hugging rule only catches joints <=3.5cm off the skull and missed most of the
                        // forehead-covering bang chains. Extend to the forehead hemisphere: in front of the head centre
                        // and above chin level, then inherit down the chain (so the whole front-bang chain is bounded).
                        if (_stableAim)
                        {
                            bool snowFront = isFrontBang;
                            if ((fwdMid > 0f || fwdTail > 0f) && upTail > SnowbreakFrontBangMinUp) snowFront = true;
                            SpringJoint parentBangJoint;
                            if (!snowFront && _jointByBone.TryGetValue(bone.parent, out parentBangJoint) && parentBangJoint.SnowbreakFrontBang)
                                snowFront = true;
                            if (snowFront)
                            {
                                isFrontBang = true;
                                snowbreakFrontBang = true;
                                // bind bone orientation expressed in the Head bone's frame, so the 18 deg limit follows
                                // the head's animated look-at / turn / bend and is immune to the animated hair flip.
                                frontBangBindHeadLocalRot = Quaternion.Inverse(headBone.rotation) * bone.rotation;
                            }
                            _bindClearanceCache[bone] = new BindClearanceCache
                            {
                                IsFrontBang = isFrontBang,
                                SnowbreakFrontBang = snowbreakFrontBang,
                                IsZZZFrontBang = isZZZFrontBang,
                                FrontBangBindHeadLocalRot = frontBangBindHeadLocalRot,
                                MidCapIndex = restMidCapIdx,
                                MidCapKind = restMidCapKind,
                                MidClearance = restMidClearance,
                                MidExtraMargin = restMidExtraMargin,
                                TailCapIndex = restTailCapIdx,
                                TailCapKind = restTailCapKind,
                                TailClearance = restTailClearance,
                                TailExtraMargin = restTailExtraMargin,
                            };
                        }

                        // v22.7 ZZZ-only front-bang classification. Deliberately separate from the global isFrontBang above
                        // so GFL2 (and every non-ZZZ game) keeps its exact v22.6 classification. Head-local geometry:
                        // f=forward, s=abs(lateral), u=up, dirF=normalised first-segment forward, upTail=tail above the
                        // head bone. Only the first solved joint of a branch is seeded by geometry; every non-first joint
                        // inherits its solved parent's flag (same branch-first rule as hairFirst / HeadAnchored).
                        if (_zzzFrontBangActive)
                        {
                            bool zzzFront = false;
                            bool zzzFirst = added == 0 || !_jointByBone.ContainsKey(bone.parent);
                            if (zzzFirst)
                            {
                                Vector3 zzzRel = bone.position - headBone.position;
                                Vector3 zzzRight = Vector3.Cross(bindUp, bindFwd);
                                if (zzzRight.sqrMagnitude > 1e-8f) zzzRight.Normalize(); else zzzRight = Vector3.right;
                                Vector3 zzzSeg = tailWorld - bone.position;
                                float zzzDirF = zzzSeg.sqrMagnitude > 1e-10f ? Vector3.Dot(zzzSeg.normalized, bindFwd) : 0f;
                                zzzFront = IsZZZFrontBangFirstJoint(isHairGroup, IsDescendantOf(bone, headBone),
                                    Vector3.Dot(zzzRel, bindFwd), Mathf.Abs(Vector3.Dot(zzzRel, zzzRight)),
                                    Vector3.Dot(zzzRel, bindUp), zzzDirF,
                                    Vector3.Dot(tailWorld - headBone.position, bindUp));
                            }
                            else
                            {
                                SpringJoint parentZzzBang;
                                if (_jointByBone.TryGetValue(bone.parent, out parentZzzBang) && parentZzzBang.IsZZZFrontBang)
                                    zzzFront = true;
                            }
                            if (zzzFront)
                            {
                                isZZZFrontBang = true;
                                // Bind bone orientation in the Head bone's frame. The 25 deg cone axis is rebuilt every
                                // Step as _frontBangHead.rotation * FrontBangBindHeadLocalRot, so it follows the head.
                                frontBangBindHeadLocalRot = Quaternion.Inverse(headBone.rotation) * bone.rotation;
                            }
                            _bindClearanceCache[bone] = new BindClearanceCache
                            {
                                IsFrontBang = isFrontBang,
                                SnowbreakFrontBang = false,
                                IsZZZFrontBang = isZZZFrontBang,
                                FrontBangBindHeadLocalRot = frontBangBindHeadLocalRot,
                                MidCapIndex = restMidCapIdx,
                                MidCapKind = restMidCapKind,
                                MidClearance = restMidClearance,
                                MidExtraMargin = restMidExtraMargin,
                                TailCapIndex = restTailCapIdx,
                                TailCapKind = restTailCapKind,
                                TailClearance = restTailClearance,
                                TailExtraMargin = restTailExtraMargin,
                            };
                        }
                    }
                }

                // 前额刘海专用调参：提高刚度与阻尼消除甩头惯性滞后，压低重力防止低头/躺卧时刘海掉进额头
                float jointStiffness = isFrontBang ? Mathf.Max(stiffness, 1.35f) : stiffness;
                float jointDrag = isFrontBang ? Mathf.Max(drag, 0.65f) : drag;
                float jointGravity = isFrontBang ? Mathf.Min(gravity, 0.005f) : gravity;
                float jointRadius;
                if (useLower)
                {
                    // 裙摆碰撞半径（6-12mm）：较 v16 温和 +2mm 减少骨缝弦向穿模，同时不顶伞
                    jointRadius = Mathf.Clamp(length * 0.12f, 0.006f, 0.012f);
                }
                else if (isFrontBang)
                {
                    jointRadius = Mathf.Clamp(length * 0.12f, 0.004f, 0.010f);
                }
                else
                {
                    jointRadius = Mathf.Clamp(length * 0.20f, 0.006f, 0.020f);
                }

                // v22.5 hair-root HeadSphere anchor: the FIRST solved joint of a hair branch only. "first" is NOT
                // "added == 0" (added is per AddChain call and one call can cover a whole hub-skipped subtree, e.g. SCSP
                // HAIR -> all strand children, where only the first child would qualify). It is: no solved joint parent
                // yet — the first joint of a fresh AddChain (added == 0) OR a child whose parent was hub-skipped /
                // never solved (_jointByBone has no entry for bone.parent). Same semantics as the offline probe's
                // "parent not in joint set" (SCSP 467 firsts / 131 HeadSphere-overlap anchors, per WS7 cross-check).
                // Decision is made in the bind pose from the same Kind==3 capsules the runtime collision uses: if the
                // joint's collision envelope overlaps the cranium/forehead capsule at bind (root<=R+jr, mid<=R+0.9jr,
                // tail<=R+jr) a capsule push would eject the root and rotate the whole strand -> anchor + exempt it.
                bool headAnchored = false;
                bool hairFirst = added == 0 || !_jointByBone.ContainsKey(bone.parent);
                if (isHairGroup && hairFirst)
                {
                    if (preserveBindClearance)
                    {
                        // SetClothEnabled rebuild: replay the decision cached by the original bind-pose Build.
                        _headAnchorCache.TryGetValue(bone, out headAnchored);
                    }
                    else
                    {
                        // v22.6: explicit per-chain headAnchor (true = force this first joint anchored, false = disable
                        // the automatic criterion for this chain) wins over the v22.5 bind-envelope auto criterion.
                        // Still gated by _headAnchorActive (real collision + a runtime Kind3 head capsule; gfl2/gakumas excluded).
                        if (tuning.HasHeadAnchor)
                            headAnchored = tuning.HeadAnchor && (_headAnchorActive || _headAnchorExplicitAllowed);
                        else if (_headAnchorActive && bindHeadCapsules != null && bindHeadCapsules.Count > 0)
                            headAnchored = IsBindHeadSphereOverlap(bone.position, tailWorld, jointRadius, bindHeadCapsules);
                        _headAnchorCache[bone] = headAnchored;
                    }
                }

                // v22.6: bind-pose panel classification + per-joint cone limit / anti-flip decision.
                // Panel defaults (only when the chain carries no explicit limitAngleDeg): skirt front 50 deg, skirt
                // side/back 65 deg, sleeve 65 deg; hair/ribbon(non-sleeve)/tail/cloth stay unlimited (0). Explicit
                // limitAngleDeg (>0) is a uniform cone for every joint of the chain; 0 switches the cone off.
                int panelKind = PanelNone;
                if (isSkirtGroup)
                    panelKind = ClassifySkirtPanel(tailWorld, bindLowerCapsules, bindUpperCapsules, headBone, bindUp, bindFwd);
                else if (groupEligibleForSleeve && IsSleeveLike(bone, panelGroup, tailWorld, bindUpperCapsules))
                    panelKind = PanelSleeve;

                float limitDeg = 0f;
                bool limitExplicit = false;
                if (tuning.LimitAngleDeg >= 0f)
                {
                    // explicit manifest value: applies to every game (incl. GFL2)
                    limitDeg = Mathf.Clamp(tuning.LimitAngleDeg, 0f, 180f);
                    limitExplicit = limitDeg > 0f;
                }
                else if (_autoPanelDefaults)
                {
                    // v22.6 implicit per-joint panel defaults: WuWa/Snowbreak only (other games: explicit manifest keys).
                    if (isSkirtGroup)
                        limitDeg = panelKind == PanelSkirtFront ? SkirtFrontLimitDeg : SkirtSideBackLimitDeg;
                    else if (panelKind == PanelSleeve)
                        limitDeg = SleeveLimitDeg;
                }

                bool antiFlip;
                if (tuning.HasAntiFlip) antiFlip = tuning.AntiFlip;
                else antiFlip = _autoPanelDefaults && isSkirtGroup && panelKind == PanelSkirtFront; // implicit: WuWa/Snowbreak only

                // v22.3 WuWa-only bind-aware shrink: at bind pose record the worst capsule penetration (radius+jointRadius-dist)
                // and subtract it from EVERY capsule radius for this joint. WuWa UE cloth/hair rigs (Bone_Skirt*, Bone_Piao*,
                // Bone_Hair*, Bone_Tail*) are authored INSIDE the body volume; without this shrink a fully wired collider
                // set would push them 2-6cm out at rest (the v21 'hair blown sideways' regression). The bind pose becomes
                // a fixed point of the collision response while any motion closer than the bind distance is still resisted.
                float bindMidShrink = 0f, bindTailShrink = 0f;
                if (_bindAware)
                {
                    if (!preserveBindClearance)
                    {
                        List<TaperedCapsule> bindCaps = null;
                        if (colliderMode == 2) bindCaps = bindLowerCapsules;
                        else if (colliderMode == 1) bindCaps = bindUpperCapsules;
                        else if (colliderMode == 0) bindCaps = useLower ? bindLowerCapsules : bindUpperCapsules;
                        if (bindCaps != null && bindCaps.Count > 0)
                        {
                            Vector3 midW = (bone.position + tailWorld) * 0.5f;
                            bindMidShrink = ComputeBindShrink((float3)midW, bindCaps, jointRadius);
                            bindTailShrink = ComputeBindShrink((float3)tailWorld, bindCaps, jointRadius);
                        }
                        _bindShrinkCache[bone] = new Vector2(bindMidShrink, bindTailShrink);
                    }
                    else if (_bindShrinkCache.TryGetValue(bone, out Vector2 cachedShrink))
                    {
                        bindMidShrink = cachedShrink.x;
                        bindTailShrink = cachedShrink.y;
                    }
                }

                // v22.4 WuWa R13-v3 anti-tunnelling state. v22.5: hair is included in the gate too (WS6).
                bool r13Cloth = false;
                float r13MaxDisp = 0f;
                Vector3 r13OutDirLocal = Vector3.zero;
                int chainDepth = 0;
                for (Transform pp = bone; pp != null && pp != chainRoot; pp = pp.parent) chainDepth++;
                if (_r13Active && colliderMode != 3 && IsR13ClothGroup(rule.group))
                {
                    r13Cloth = true;
                    float depthT = Mathf.Clamp01(chainDepth * 0.2f);
                    r13MaxDisp = WuwaR13NominalHeight * (0.08f + 0.22f * depthT);
                    List<TaperedCapsule> r13BindCaps;
                    if (colliderMode == 2) r13BindCaps = bindLowerCapsules;
                    else if (colliderMode == 1) r13BindCaps = bindUpperCapsules;
                    else r13BindCaps = useLower ? bindLowerCapsules : bindUpperCapsules;
                    float3 pelvisCenter;
                    if (TryFindBindPelvisCenter(r13BindCaps, out pelvisCenter))
                    {
                        Vector3 outwardW = tailWorld - (Vector3)pelvisCenter;
                        outwardW.y = 0f;
                        if (outwardW.sqrMagnitude > 1e-8f)
                            r13OutDirLocal = Quaternion.Inverse(bone.parent.rotation) * outwardW.normalized;
                    }
                }

                // v22.12-fix1 WuWa-only anti-clipping per-joint initialization (per-capsule rest shrinks + pelvis outward frame + unified bitmask).
                bool wuwaAntiClip = _wuwaAntiClipActive && colliderMode != 3;
                int wuwaMask = 0;
                bool wuwaIsSkirt = false;
                bool wuwaIsClothOrRibbon = false;
                bool wuwaIsFrontCloth = false;
                bool wuwaIsSideCloth = false;
                Vector3 wuwaPelvisOutLocal = Vector3.zero;
                float[] perCapQ1 = null, perCapQ2 = null, perCapTail = null;
                if (wuwaAntiClip)
                {
                    wuwaIsSkirt = panelGroup == "skirt" || panelGroup == "cloth";
                    wuwaIsClothOrRibbon = wuwaIsSkirt || panelGroup == "ribbon" || panelGroup == "sleeve" || panelGroup == "sleeves" || panelGroup == "tail";
                    wuwaMask = ComputeWuwaColliderMask(panelGroup);
                    // Snug cloth surface half-thickness margin (7..12mm skirts, 7..14mm ribbons); Per-Capsule Idle shrink guarantees 0 Idle flare!
                    if (wuwaIsSkirt)
                        jointRadius = Mathf.Clamp(length * 0.14f, 0.007f, 0.012f);
                    else if (wuwaIsClothOrRibbon)
                        jointRadius = Mathf.Clamp(length * 0.15f, 0.007f, 0.014f);

                    if (_wuwaPelvis != null)
                    {
                        Vector3 centerRef = _wuwaPelvis.position;
                        if (_wuwaSpine != null && !wuwaIsSkirt && bone.position.y > (_wuwaPelvis.position.y + _wuwaSpine.position.y) * 0.5f)
                            centerRef = _wuwaSpine.position;
                        Vector3 outW = tailWorld - centerRef;
                        Vector3 pUpW = _wuwaHasPelvisAxes ? _wuwaPelvis.rotation * _wuwaPelvisUpLocal : Vector3.up;
                        Vector3 pFwdW = _wuwaHasPelvisAxes ? _wuwaPelvis.rotation * _wuwaPelvisFwdLocal : Vector3.forward;
                        Vector3 pRightW = _wuwaHasPelvisAxes ? _wuwaPelvis.rotation * _wuwaPelvisRightLocal : Vector3.right;
                        outW -= pUpW * Vector3.Dot(outW, pUpW);
                        if (outW.sqrMagnitude > 1e-8f)
                        {
                            outW.Normalize();
                            wuwaPelvisOutLocal = Quaternion.Inverse(_wuwaPelvis.rotation) * outW;
                            float fwdDot = Vector3.Dot(outW, pFwdW);
                            float latAbs = Mathf.Abs(Vector3.Dot(outW, pRightW));
                            bool belowChest = _wuwaSpine == null || bone.position.y <= _wuwaSpine.position.y + 0.08f;
                            if (wuwaIsClothOrRibbon && belowChest)
                            {
                                // v22.12-fix1: FULL-CHAIN front-skirt classification (NO chainDepth <= 1 truncation!).
                                // Chain-level finalization below propagates front/short flags uniformly across depth 0..N.
                                if (wuwaIsSkirt && (panelKind == PanelSkirtFront || fwdDot > 0.30f))
                                    wuwaIsFrontCloth = true;
                                else if (latAbs > 0.42f && fwdDot > -0.35f)
                                    wuwaIsSideCloth = true;
                            }
                        }
                    }

                    int capCnt = _wuwaBindFullCapsules.Count;
                    perCapQ1 = new float[capCnt];
                    perCapQ2 = new float[capCnt];
                    perCapTail = new float[capCnt];
                    ComputePerCapsuleShrinks(bone.position, tailWorld, jointRadius, _wuwaBindFullCapsules, perCapQ1, perCapQ2, perCapTail);
                }

                _joints.Add(new SpringJoint
                {
                    Bone = bone,
                    Parent = bone.parent,
                    LocalAxis = localAxis.normalized,
                    InitialLocalRot = bone.localRotation,
                    BoneLength = length,
                    CurrentTailWorld = tailWorld,
                    PrevTailWorld = tailWorld,
                    PrevHeadWorld = bone.position,
                    Stiffness = jointStiffness,
                    Drag = jointDrag,
                    Gravity = jointGravity,
                    Radius = jointRadius,
                    FollowAnimation = followAnim,
                    StableAim = _stableAim && followAnim,
                    UseLowerCapsules = useLower,
                    ColliderMode = colliderMode,
                    BindAware = _bindAware,
                    BindMidShrink = bindMidShrink,
                    BindTailShrink = bindTailShrink,
                    RestShrinkPending = _bindAware && !wuwaAntiClip,
                    R13Cloth = r13Cloth,
                    R13MaxDisp = r13MaxDisp,
                    R13OutDirLocal = r13OutDirLocal,
                    IsFrontBang = isFrontBang,
                    CachedAnimLocalRot = bone.localRotation,
                    LastWrittenLocalRot = bone.localRotation,
                    HasWrittenPose = false,
                    RestMidCapIndex = restMidCapIdx,
                    RestMidCapKind = restMidCapKind,
                    RestMidClearance = restMidClearance,
                    RestMidExtraMargin = restMidExtraMargin,
                    RestTailCapIndex = restTailCapIdx,
                    RestTailCapKind = restTailCapKind,
                    RestTailClearance = restTailClearance,
                    RestTailExtraMargin = restTailExtraMargin,
                    AnimWorldRot = bone.rotation,
                    AnimWorldStamp = -1,
                    SnowbreakFrontBang = snowbreakFrontBang,
                    FrontBangBindHeadLocalRot = frontBangBindHeadLocalRot,
                    IsZZZFrontBang = isZZZFrontBang,
                    HeadAnchored = headAnchored,
                    SkipThighBindLock = _gakumasThighBindLockSkip,
                    LimitAngleDeg = limitDeg,
                    LimitExplicit = limitExplicit,
                    AntiFlip = antiFlip,
                    AntiFlipMaxUpDeg = Mathf.Clamp(tuning.AntiFlipMaxUpDeg, 0f, 45f),
                    AntiFlipSlackDeg = Mathf.Clamp(tuning.AntiFlipSlackDeg, 0f, 45f),
                    PanelKind = panelKind,
                    WuwaAntiClip = wuwaAntiClip,
                    WuwaColliderMask = wuwaMask,
                    WuwaIsSkirt = wuwaIsSkirt,
                    WuwaIsClothOrRibbon = wuwaIsClothOrRibbon,
                    WuwaIsFrontCloth = wuwaIsFrontCloth,
                    WuwaIsShortSkirt = false,
                    WuwaIsSideCloth = wuwaIsSideCloth,
                    WuwaPelvisOutLocal = wuwaPelvisOutLocal,
                    PerCapQ1Shrink = perCapQ1,
                    PerCapQ2Shrink = perCapQ2,
                    PerCapTailShrink = perCapTail,
                    WuwaIdleShrinkPending = wuwaAntiClip,
                    WuwaDepth = chainDepth,
                    WuwaChainId = _nextChainId,
                    WuwaSiblingA = -1,
                    WuwaSiblingB = -1,
                    WuwaFrontPairIdx = -1,
                    WuwaClothHalfWidth = 0f,
                    WuwaWidthMargin = jointRadius,
                    WuwaChainRoot = chainRoot,
                    WuwaParentJoint = _jointByBone.TryGetValue(bone.parent, out SpringJoint wuwaParJ) ? wuwaParJ : null,
                    WuwaLastLiveDir = tailDir.sqrMagnitude > 1e-8f ? tailDir.normalized : Vector3.down,
                });
                _jointByBone[bone] = _joints[_joints.Count - 1];
                added++;
            }

            if (added > 0)
            {
                // v22.12-fix1: Chain-level front-skirt & short-skirt classification across ALL depths 0..N.
                // Guarantees depth 0..N of a front apron share consistent front-top barrier semantics and pure pelvisFwd
                // outward reference (so ClampWuwaInward never fights lateral recovery back to centerline), while short
                // ring pleated skirts (totalLen < 0.28m or tipBelowPelvis < 0.16m) use pure surface contact (no umbrella lift).
                if (_wuwaAntiClipActive && _joints.Count > chainStartIdx)
                {
                    SpringJoint firstJ = _joints[chainStartIdx];
                    if (firstJ.WuwaAntiClip && firstJ.WuwaIsSkirt)
                    {
                        float totalLen = 0f;
                        int frontVotes = 0;
                        float minTipY = float.MaxValue;
                        for (int ci = chainStartIdx; ci < _joints.Count; ci++)
                        {
                            SpringJoint cj = _joints[ci];
                            totalLen += cj.BoneLength;
                            if (cj.WuwaIsFrontCloth || cj.PanelKind == PanelSkirtFront) frontVotes++;
                            if (cj.CurrentTailWorld.y < minTipY) minTipY = cj.CurrentTailWorld.y;
                        }
                        float tipBelowPelvis = _wuwaPelvis != null ? (_wuwaPelvis.position.y - minTipY) : totalLen;
                        bool isShortSkirt = totalLen < 0.28f || tipBelowPelvis < 0.16f;
                        bool isFrontChain = firstJ.WuwaIsFrontCloth || firstJ.PanelKind == PanelSkirtFront
                            || (frontVotes * 2 >= (_joints.Count - chainStartIdx));

                        for (int ci = chainStartIdx; ci < _joints.Count; ci++)
                        {
                            SpringJoint cj = _joints[ci];
                            cj.WuwaIsShortSkirt = isShortSkirt;
                            if (isFrontChain)
                            {
                                cj.WuwaIsFrontCloth = true;
                                cj.WuwaIsSideCloth = false;
                                if (_wuwaHasPelvisAxes)
                                    cj.WuwaPelvisOutLocal = _wuwaPelvisFwdLocal;
                            }
                            else
                            {
                                // v22.12-fix3: Side/back skirt sub-ornaments (e.g. wuwa_1311 9.8mm Bone_Skirt061/063)
                                // inherit their chain's side/back identity so they never pollute front-apron metrics.
                                cj.WuwaIsFrontCloth = false;
                                if (cj.PanelKind == PanelSkirtFront)
                                    cj.PanelKind = PanelSkirtSide;
                            }
                        }
                    }
                }
                _nextChainId++;
            }
            return added > 0;
        }

        /// <summary>v22.3 WuWa-only bind-aware collision: worst bind-pose penetration of a point against the capsule set
        /// (capsule radius + joint radius - distance). Subtracting it from every capsule radius makes the bind pose a
        /// fixed point of the collision response (WuWa cloth/hair bones are authored inside the body volume at bind).</summary>
        private static float ComputeBindShrink(float3 pt, List<TaperedCapsule> capsules, float jointRadius)
        {
            float shrink = 0f;
            for (int c = 0; c < capsules.Count; c++)
            {
                TaperedCapsule cap = capsules[c];
                float3 ab = cap.B - cap.A;
                float abLenSq = math.dot(ab, ab);
                float t = abLenSq > 1e-6f ? math.saturate(math.dot(pt - cap.A, ab) / abLenSq) : 0f;
                float3 closest = cap.A + ab * t;
                float r = math.lerp(cap.RadiusA, cap.RadiusB, t) + jointRadius;
                float depth = r - math.length(pt - closest);
                if (depth > shrink) shrink = depth;
            }
            return shrink;
        }

        /// <summary>v22.4 WuWa R13-v3 gate: only cloth-ish chains with a body collider set opt into the new solver.</summary>
        private static bool IsR13ClothGroup(string group)
        {
            if (string.IsNullOrEmpty(group)) return false;
            string g = group.Trim().ToLowerInvariant();
            // v22.5 (WS6 proposal): hair is in the R13 coverage too. 45/46 WuWa manifests have explicit hair rules
            // (AutoSpring-driven) that colliderGroup upper; the head capsule stays radial (R13 outward bias = Kind 1/4
            // only) and bind-pose HeadSphere-anchored hair roots are skipped before any R13 push/final pass.
            return g == "skirt" || g == "cloth" || g == "ribbon" || g == "sleeve" || g == "tail" || g == "hair";
        }

        private static bool WuwaR13EnvAllows()
        {
            string v = Environment.GetEnvironmentVariable("DESKPET_WUWA_R13_CLOTH");
            if (string.IsNullOrEmpty(v)) return true;
            v = v.Trim();
            return !(v == "0" || string.Equals(v, "false", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(v, "off", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Bind-pose pelvis centre = first Kind==0 capsule of the same collider set the chain uses.</summary>
        private static bool TryFindBindPelvisCenter(List<TaperedCapsule> capsules, out float3 center)
        {
            center = default;
            if (capsules == null) return false;
            for (int i = 0; i < capsules.Count; i++)
            {
                if (capsules[i].Kind == 0) { center = capsules[i].A; return true; }
            }
            return false;
        }

        /// <summary>
        /// v22.12-fix3 WuWa-only: detect a clear main-spine continuation child on a multi-child skirt bone
        /// (e.g. Bone_Skirt011_L with 75mm main child 012_L + 9.8mm leaf ornament 061_L, or mid-chain Bone_Skirt015_L
        /// continuing collinearly into 017_L/031_L) while strictly rejecting radial waist hubs.
        /// </summary>
        private static bool TryComputeWuwaSkirtSpineTail(Transform bone, bool isMidChain, out Vector3 tailWorld, out float length)
        {
            tailWorld = bone.position;
            length = 0f;
            int n = bone.childCount;
            if (n < 2) return false;

            // Case A: exactly 1 major structural child (>= 35mm or has descendants) and all others are tiny leaf ornaments (< 25mm, 0 children).
            int majorIdx = -1;
            int majorCount = 0;
            bool allOthersTinyLeaves = true;
            for (int i = 0; i < n; i++)
            {
                Transform ch = bone.GetChild(i);
                float d = Vector3.Distance(bone.position, ch.position);
                if (d >= 0.035f || ch.childCount > 0)
                {
                    majorIdx = i;
                    majorCount++;
                }
                else if (d >= 0.025f)
                {
                    allOthersTinyLeaves = false;
                }
            }
            if (majorCount == 1 && allOthersTinyLeaves && majorIdx >= 0)
            {
                Transform mainChild = bone.GetChild(majorIdx);
                float d = Vector3.Distance(bone.position, mainChild.position);
                if (d >= 0.020f)
                {
                    tailWorld = mainChild.position;
                    length = d;
                    return true;
                }
            }

            // Case B: mid-chain skirt hub (never chainRoot) with collinear continuation child(ren) within <= 25 deg of parent->bone axis.
            if (isMidChain && bone.parent != null)
            {
                Vector3 parentDir = bone.position - bone.parent.position;
                if (parentDir.sqrMagnitude > 1e-6f)
                {
                    parentDir.Normalize();
                    Vector3 sum = Vector3.zero;
                    int aligned = 0;
                    for (int i = 0; i < n; i++)
                    {
                        Transform ch = bone.GetChild(i);
                        Vector3 cv = ch.position - bone.position;
                        float cl = cv.magnitude;
                        if (cl < 0.040f) continue;
                        if (Vector3.Dot(cv / cl, parentDir) >= 0.906f) // <= 25 deg
                        {
                            sum += ch.position;
                            aligned++;
                        }
                    }
                    if (aligned >= 1)
                    {
                        tailWorld = sum / aligned;
                        length = Vector3.Distance(bone.position, tailWorld);
                        return length >= 0.025f;
                    }
                }
            }
            return false;
        }

        private static bool TryComputeBundledChildTail(
            Transform bone,
            float maxSpreadDeg,
            out Vector3 tailWorld,
            out float length)
        {
            tailWorld = bone.position;
            length = 0f;
            int n = bone.childCount;
            if (n < 2) return false;

            var dirs = new List<Vector3>(n);
            Vector3 sumPos = Vector3.zero;
            int valid = 0;
            for (int i = 0; i < n; i++)
            {
                Vector3 d = bone.GetChild(i).position - bone.position;
                if (d.sqrMagnitude < 1e-6f) continue;
                dirs.Add(d.normalized);
                sumPos += bone.GetChild(i).position;
                valid++;
            }
            if (valid < 2) return false;

            float minDot = Mathf.Cos(maxSpreadDeg * Mathf.Deg2Rad);
            for (int i = 0; i < dirs.Count; i++)
            {
                for (int k = i + 1; k < dirs.Count; k++)
                {
                    if (Vector3.Dot(dirs[i], dirs[k]) < minDot)
                        return false;
                }
            }

            tailWorld = sumPos / valid;
            length = Vector3.Distance(bone.position, tailWorld);
            return length >= 0.005f;
        }

        /// <summary>Distance from a point to a tapered capsule surface (negative = inside). Bind-pose helper.</summary>
        private static float CapsuleSurfaceGap(float3 pt, in TaperedCapsule cap)
        {
            float3 ab = cap.B - cap.A;
            float abLenSq = math.dot(ab, ab);
            float t = abLenSq > 1e-6f ? math.saturate(math.dot(pt - cap.A, ab) / abLenSq) : 0f;
            float3 closest = cap.A + ab * t;
            return math.length(pt - closest) - math.lerp(cap.RadiusA, cap.RadiusB, t);
        }

        /// <summary>
        /// v22.5: true when the bind-pose hair first bone is "inside/at" a Kind==3 head capsule in solver terms: the
        /// joint's collision envelope overlaps the capsule. The exact radii used by Step's capsule push are mirrored
        /// here: root vs R+jointRadius, segment midpoint vs R+0.9*jointRadius, tail vs R+jointRadius. Any overlapping
        /// Kind==3 capsule (cranium #0, forehead #1) qualifies.
        /// </summary>
        private static bool IsBindHeadSphereOverlap(
            Vector3 rootWorld,
            Vector3 tailWorld,
            float jointRadius,
            List<TaperedCapsule> bindHeadCapsules)
        {
            float3 root = rootWorld;
            float3 tail = tailWorld;
            float3 mid = (root + tail) * 0.5f;
            float jr = Mathf.Max(jointRadius, 0.001f);
            for (int c = 0; c < bindHeadCapsules.Count; c++)
            {
                TaperedCapsule cap = bindHeadCapsules[c];
                if (cap.Kind != 3) continue;
                if (CapsuleSurfaceGap(root, cap) <= jr) return true;
                if (CapsuleSurfaceGap(mid, cap) <= jr * 0.9f) return true;
                if (CapsuleSurfaceGap(tail, cap) <= jr) return true;
            }
            return false;
        }

        private static void FindClosestBindCapsule(
            float3 pt,
            List<TaperedCapsule> capsules,
            float maxSurfaceGap,
            float antiPokeMargin,
            out int capIndex,
            out int capKind,
            out float clearance,
            out float extraMargin)
        {
            capIndex = -1;
            capKind = -1;
            clearance = 0f;
            extraMargin = 0f;
            float bestGap = maxSurfaceGap;
            for (int c = 0; c < capsules.Count; c++)
            {
                TaperedCapsule cap = capsules[c];
                float3 ab = cap.B - cap.A;
                float abLenSq = math.dot(ab, ab);
                float t = abLenSq > 1e-6f ? math.saturate(math.dot(pt - cap.A, ab) / abLenSq) : 0f;
                float3 closest = cap.A + ab * t;
                float capR = math.lerp(cap.RadiusA, cap.RadiusB, t);
                float dist = math.length(pt - closest);
                float gap = dist - capR;
                if (gap < bestGap && dist > 0.015f)
                {
                    bestGap = gap;
                    capIndex = c;
                    capKind = cap.Kind;
                    clearance = dist + antiPokeMargin;
                    extraMargin = Mathf.Clamp(Mathf.Max(0f, gap) + antiPokeMargin, 0f, 0.015f);
                }
            }
        }

        /// <summary>计算单根大腿胶囊的抬腿系数：站立（距竖直 &lt; ~23°）恒为 0，跨步/坐卧平滑升至 1。</summary>
        private static float ComputeThighLift(in TaperedCapsule thighCap)
        {
            float3 dir = math.normalizesafe(thighCap.B - thighCap.A, new float3(0f, -1f, 0f));
            float downAlign = -dir.y;
            return downAlign < 0.92f ? math.saturate((0.92f - downAlign) / 0.65f) : 0f;
        }

        /// <summary>按当前父骨姿态与绑定静止旋转重设尾端速度，避免首帧/切动作瞬间甩飞。</summary>
        public void ResetState()
        {
            for (int i = 0; i < _joints.Count; i++)
            {
                SpringJoint j = _joints[i];
                if (j.Bone == null || j.Parent == null) continue;
                Vector3 headPos = j.Bone.position;
                Quaternion targetLocal;
                if (j.StableAim || j.WuwaAntiClip)
                {
                    // v22 Snowbreak stable-aim & v22.12-fix1 WuWa anti-clipping:
                    // CachedAnimLocalRot holds the clean animation/bind rest local rotation. Never adopt a
                    // solver-written (displaced) local rotation of a non-animated skirt/cloth bone as its new
                    // rest pose when /api/play-clip or clip switch triggers ResetState!
                    targetLocal = j.CachedAnimLocalRot;
                }
                else
                {
                    targetLocal = j.FollowAnimation ? j.Bone.localRotation : j.InitialLocalRot;
                    if (j.FollowAnimation)
                        j.CachedAnimLocalRot = targetLocal;
                }
                Quaternion restWorldRot = j.Parent.rotation * targetLocal;
                Vector3 restDir = restWorldRot * j.LocalAxis;
                if (restDir.sqrMagnitude < 1e-8f) restDir = Vector3.down;
                Vector3 restTail = headPos + restDir.normalized * j.BoneLength;
                j.PrevHeadWorld = headPos;
                j.CurrentTailWorld = restTail;
                j.PrevTailWorld = restTail;
                j.WuwaLastLiveDir = restDir.normalized;
                j.WuwaPrevStepDelta = Vector3.zero;
                j.WuwaLastFrameJitterDeg = 0f;
                // v22.3 WuWa: after every reset the bind-aware shrink is re-derived in the next Step from the
                // ACTUAL rest pose. v22.12 WuWa anti-clipping keeps PerCap*Shrink captured ONCE in verified Idle so
                // switching into seated/high-motion action clips NEVER wipes out limb protection!
                j.RestShrinkPending = j.BindAware && !j.WuwaAntiClip;
                if (j.WuwaAntiClip)
                {
                    // Restore clean local rest pose immediately so non-animated cloth bones never stay baked sideways;
                    // keep HasWrittenPose=true & LastWrittenLocalRot=targetLocal so any real animation curve on the
                    // next frame still overrides CachedAnimLocalRot via the >0.02deg delta check.
                    j.Bone.localRotation = targetLocal;
                    j.LastWrittenLocalRot = targetLocal;
                    j.HasWrittenPose = true;
                }
                else
                {
                    if (!j.StableAim)
                        j.HasWrittenPose = false;
                    if (!j.FollowAnimation)
                        j.Bone.rotation = restWorldRot;
                    if (!j.StableAim)
                        j.LastWrittenLocalRot = j.Bone.localRotation;
                }
            }
        }

        public void Step(float deltaTime, List<TaperedCapsule> upperColliders, List<TaperedCapsule> lowerColliders = null)
        {
            if (_joints.Count == 0 || deltaTime <= 0f) return;
            _stepStamp++;
            float dt = Mathf.Min(deltaTime, 0.033f);
            float dtSq = dt * dt;
            Vector3 gravityVec = Vector3.down * 9.81f;

            // 预计算当前帧最大大腿抬起度：站立态恒为 0（零影响待机裙型），跨步/坐姿动态激活裙摆防骨缝穿模
            float maxThighLift = 0f;
            float maxThighElevDeg = -90f;
            if (lowerColliders != null)
            {
                for (int c = 0; c < lowerColliders.Count; c++)
                {
                    if (lowerColliders[c].Kind == 1)
                    {
                        float lift = ComputeThighLift(lowerColliders[c]);
                        if (lift > maxThighLift) maxThighLift = lift;
                    }
                }
            }

            // v22.12 WuWa-only: precompute full-body capsules + pelvis frame ONCE per Step (zero alloc, fast sphere-reject).
            int wuwaCapCount = 0;
            float maxLegMotion = 0f;
            Quaternion wuwaPelvisRot = Quaternion.identity;
            float3 wuwaPelvisUp = new float3(0f, 1f, 0f);
            float3 wuwaPelvisFwd = new float3(0f, 0f, 1f);
            bool wuwaUseAntiClip = _wuwaAntiClipActive && _wuwaLiveFullCapsules != null && _wuwaLiveFullCapsules.Count > 0;
            if (wuwaUseAntiClip)
            {
                wuwaCapCount = _wuwaLiveFullCapsules.Count;
                if (_preCaps == null || _preCaps.Length < wuwaCapCount)
                    _preCaps = new PrecomputedCapsule[wuwaCapCount];
                if (_wuwaPelvis != null)
                {
                    wuwaPelvisRot = _wuwaPelvis.rotation;
                    if (_wuwaHasPelvisAxes)
                    {
                        wuwaPelvisUp = (float3)(wuwaPelvisRot * _wuwaPelvisUpLocal);
                        wuwaPelvisFwd = (float3)(wuwaPelvisRot * _wuwaPelvisFwdLocal);
                    }
                }
                float3 pelvisPosF = _wuwaPelvis != null ? (float3)_wuwaPelvis.position : float3.zero;
                bool hasPelvisPos = _wuwaPelvis != null;
                float3 pFwdH = math.normalizesafe(new float3(wuwaPelvisFwd.x, 0f, wuwaPelvisFwd.z), new float3(0f, 0f, 1f));
                for (int c = 0; c < wuwaCapCount; c++)
                {
                    TaperedCapsule cap = _wuwaLiveFullCapsules[c];
                    float3 ab = cap.B - cap.A;
                    float abLenSq = math.dot(ab, ab);
                    float abLen = abLenSq > 1e-10f ? math.sqrt(abLenSq) : 0f;
                    float3 axisDir = abLen > 1e-5f ? ab / abLen : new float3(0f, -1f, 0f);
                    float lift = cap.Kind == 1 ? ComputeThighLift(cap) : 0f;
                    if (cap.Kind == 2 && c > 0 && _preCaps[c - 1].Kind == 1)
                        lift = _preCaps[c - 1].ThighLift;
                    float elevDeg = cap.Kind == 1 ? Mathf.Asin(Mathf.Clamp(axisDir.y, -1f, 1f)) * Mathf.Rad2Deg : -90f;
                    float3 openSide = float3.zero;
                    if (cap.Kind == 1 && hasPelvisPos)
                    {
                        float3 toCenter = pelvisPosF - cap.A;
                        toCenter.y = 0f;
                        if (math.lengthsq(toCenter) > 1e-6f) openSide = math.normalize(toCenter);
                    }
                    else if (cap.Kind == 2 && c > 0 && _preCaps[c - 1].Kind == 1)
                    {
                        openSide = _preCaps[c - 1].OpenSideDir;
                    }
                    if (lift > maxThighLift) maxThighLift = lift;
                    if (cap.Kind == 1 && elevDeg > maxThighElevDeg) maxThighElevDeg = elevDeg;
                    _preCaps[c] = new PrecomputedCapsule
                    {
                        A = cap.A,
                        B = cap.B,
                        AB = ab,
                        InvAbLenSq = abLenSq > 1e-6f ? 1f / abLenSq : 0f,
                        RadiusA = cap.RadiusA,
                        RadiusB = cap.RadiusB,
                        Center = (cap.A + cap.B) * 0.5f,
                        BoundR = abLen * 0.5f + math.max(cap.RadiusA, cap.RadiusB),
                        AxisDir = axisDir,
                        ThighLift = lift,
                        LegMotion = 0f,
                        ElevDeg = elevDeg,
                        OpenSideDir = openSide,
                        Kind = cap.Kind,
                    };
                }
                // v22.12-fix4: Capture pelvis-local Idle leg baseline ONCE in verified upright standing Idle.
                // Any subsequent leg step/cross/bend >= 1.5cm smoothly activates the full 0-180 deg wide front barrier!
                Quaternion invPelvisRot = hasPelvisPos ? Quaternion.Inverse(wuwaPelvisRot) : Quaternion.identity;
                if (!_wuwaIdleCapBaselineCaptured && hasPelvisPos && maxThighLift < 0.25f && wuwaPelvisUp.y > 0.85f)
                {
                    if (_wuwaIdleCapMidLocal == null || _wuwaIdleCapMidLocal.Length < wuwaCapCount)
                        _wuwaIdleCapMidLocal = new float3[wuwaCapCount];
                    for (int c = 0; c < wuwaCapCount; c++)
                        _wuwaIdleCapMidLocal[c] = (float3)(invPelvisRot * ((Vector3)_preCaps[c].Center - (Vector3)pelvisPosF));
                    _wuwaIdleCapBaselineCaptured = true;
                }
                for (int c = 0; c < wuwaCapCount; c++)
                {
                    int kind = _preCaps[c].Kind;
                    if (kind != 1 && kind != 2) continue;
                    float liftF = math.saturate((_preCaps[c].ThighLift - 0.12f) / 0.20f);
                    float moveF = 0f;
                    if (_wuwaIdleCapBaselineCaptured && hasPelvisPos && c < _wuwaIdleCapMidLocal.Length)
                    {
                        float3 liveLocal = (float3)(invPelvisRot * ((Vector3)_preCaps[c].Center - (Vector3)pelvisPosF));
                        float moved = math.length(liveLocal - _wuwaIdleCapMidLocal[c]);
                        moveF = math.saturate((moved - 0.032f) / 0.045f);
                    }
                    float fwdF = kind == 1
                        ? math.saturate((math.dot(_preCaps[c].AxisDir, pFwdH) - 0.16f) / 0.18f)
                        : 0f;
                    float lm = math.max(liftF, math.max(moveF, fwdF));
                    if (kind == 2 && c > 0 && _preCaps[c - 1].Kind == 1)
                        lm = math.max(lm, _preCaps[c - 1].LegMotion);
                    _preCaps[c].LegMotion = lm;
                    if (lm > maxLegMotion) maxLegMotion = lm;
                }
            }

            for (int i = 0; i < _joints.Count; i++)
            {
                SpringJoint j = _joints[i];
                if (j.Bone == null || j.Parent == null) continue;

                Vector3 headPos = j.Bone.position;
                Quaternion restWorldRot;
                if (j.FollowAnimation)
                {
                    // 在局部空间检测动画本帧是否写回了新姿态，暂停或无曲线时复用缓存姿态避免反馈漂移
                    if (!j.HasWrittenPose || Quaternion.Angle(j.Bone.localRotation, j.LastWrittenLocalRot) > 0.02f)
                        j.CachedAnimLocalRot = j.Bone.localRotation;
                    restWorldRot = j.Parent.rotation * j.CachedAnimLocalRot;
                }
                else
                {
                    restWorldRot = j.Parent.rotation * j.InitialLocalRot;
                }
                if (j.StableAim)
                {
                    // v22 B5 Snowbreak stable-aim / twist-lock (only StableAim joints: game == snowbreak and followAnimation).
                    // Build this joint's PURE-ANIMATION world frame from its animated parent (never from the solved
                    // parent pose): AnimWorldRot = parentAnimWorldRot * CachedAnimLocalRot. Both the rest direction
                    // (restTail target) and the written world rotation come from this frame, so the aim delta is a
                    // shortest-arc swing from the animated rest pose. This removes the parent-aim -> child-rest
                    // feedback loop that made Snowbreak hair accumulate 15-55 deg aim error and spin about its own
                    // axis, and it locks roll to the animated frame (zero twist accumulation).
                    // GFL2 and every other game skip this block entirely (StableAim == false => v21 code path).
                    Quaternion parentAnimWorld;
                    SpringJoint parentJoint;
                    if (_jointByBone.TryGetValue(j.Parent, out parentJoint) && parentJoint.AnimWorldStamp == _stepStamp)
                        parentAnimWorld = parentJoint.AnimWorldRot;
                    else
                        parentAnimWorld = j.Parent.rotation; // non-joint (or not-yet-stepped) parent: its live animated rotation
                    Quaternion animWorldRot = parentAnimWorld * j.CachedAnimLocalRot;
                    j.AnimWorldRot = animWorldRot;
                    j.AnimWorldStamp = _stepStamp;
                    restWorldRot = animWorldRot;
                }
                else if (wuwaUseAntiClip && j.WuwaAntiClip)
                {
                    // v22.12-fix2 WuWa-only: track pure-animation AnimWorldRot (un-polluted by parent collision tilt).
                    // For long skirts at depth >= 1, blend restDir from solver-tilted parent toward gravity-draped
                    // pure-animation rest whenever the parent was lifted/deflected, eliminating rigid plank / sky-sail!
                    // In Idle (parent un-deflected), animRestDir == parentRestDir => 0.00 deg change!
                    Quaternion parentAnimWorld = (j.WuwaParentJoint != null && j.WuwaParentJoint.AnimWorldStamp == _stepStamp)
                        ? j.WuwaParentJoint.AnimWorldRot
                        : j.Parent.rotation;
                    Quaternion localRest = j.FollowAnimation ? j.CachedAnimLocalRot : j.InitialLocalRot;
                    Quaternion animWorldRot = parentAnimWorld * localRest;
                    j.AnimWorldRot = animWorldRot;
                    j.AnimWorldStamp = _stepStamp;

                    if (j.WuwaIsSkirt && !j.WuwaIsShortSkirt && j.WuwaDepth >= 1)
                    {
                        Vector3 parentRestDir = (restWorldRot * j.LocalAxis).normalized;
                        Vector3 animRestDir = (animWorldRot * j.LocalAxis).normalized;
                        if (parentRestDir.sqrMagnitude > 1e-8f && animRestDir.sqrMagnitude > 1e-8f)
                        {
                            float parentDeflectDeg = Vector3.Angle(parentRestDir, animRestDir);
                            if (parentDeflectDeg > 4f || maxThighLift > 0.22f)
                            {
                                float deflectT = Mathf.Clamp01((parentDeflectDeg - 4f) / 36f);
                                float liftT = Mathf.Clamp01((maxThighLift - 0.22f) / 0.30f);
                                float drapeStrength = Mathf.Max(deflectT, liftT * 0.85f);
                                // depth 1 smoothly follows hip drape; depth >= 2 drapes naturally downward under gravity!
                                float baseBlend = j.WuwaDepth == 1 ? 0.42f : (j.WuwaDepth == 2 ? 0.72f : 0.86f);
                                float gravBias = j.WuwaDepth >= 2 ? 0.38f : 0.12f;
                                Vector3 gravTarget = Vector3.Slerp(animRestDir, Vector3.down, gravBias).normalized;
                                Vector3 blendedDir = Vector3.Slerp(parentRestDir, gravTarget, baseBlend * drapeStrength).normalized;
                                restWorldRot = Quaternion.FromToRotation(parentRestDir, blendedDir) * restWorldRot;
                            }
                        }
                    }
                }
                Vector3 restDir = (restWorldRot * j.LocalAxis).normalized;
                if (restDir.sqrMagnitude < 1e-8f) restDir = Vector3.down;
                // v22.6: per-joint cone state for this step. Axis = animated restDir for normal joints; Snowbreak front
                // bangs keep the head-carried bind direction (refDir) as the axis = head-local angle limit. coneDeg is
                // the explicit limitAngleDeg when set (>0), else 18 deg for Snowbreak front bangs, else 0 (= no cone).
                // v22.7: ZZZ dynamic front bangs reuse the same head-carried bind axis with a 25 deg default; capsule
                // collision stays enabled for them (only Snowbreak excludes colliders).
                float coneDeg = j.LimitAngleDeg;
                Vector3 coneAxis = restDir;
                if (j.SnowbreakFrontBang && _snowbreakHead != null)
                {
                    // v22.1 Snowbreak front-bang hard limit (flags are false for every other game).
                    // Source action clips (e.g. fenny Arrogant) contain baked hair curves that sweep the front bangs from
                    // forward/down to backward/up by ~60 deg within 0.1 s (t=2.97-3.07 s) and leave them swept back;
                    // spring lag added up to 124 deg of aim on top (Python FK replica of this solver). Anchor the strand
                    // to the bind silhouette carried by the Head bone: clamp the animated rest direction to
                    // <= SnowbreakFrontBangMaxDeg from the head-bound bind direction and re-base roll on the bind frame
                    // (animated hair roll can no longer spin the strand about its axis -> zero self-rotation).
                    Quaternion refWorldRot = _snowbreakHead.rotation * j.FrontBangBindHeadLocalRot;
                    Vector3 refDir = (refWorldRot * j.LocalAxis).normalized;
                    if (refDir.sqrMagnitude < 1e-8f) refDir = Vector3.down;
                    float bangMaxDeg = j.LimitAngleDeg > 0f ? j.LimitAngleDeg : SnowbreakFrontBangMaxDeg;
                    float dev = Vector3.Angle(refDir, restDir);
                    if (dev > bangMaxDeg)
                        restDir = Vector3.Slerp(refDir, restDir, bangMaxDeg / dev).normalized;
                    restWorldRot = Quaternion.FromToRotation(refDir, restDir) * refWorldRot;
                    coneAxis = refDir;
                    coneDeg = bangMaxDeg;
                }
                else if (j.IsZZZFrontBang && _frontBangHead != null)
                {
                    // v22.7 ZZZ-only front-bang head-local limit (the flag is false for every other game). Reuse the
                    // bind direction carried by the animated Head bone (same representation as Snowbreak) and bound
                    // the animated rest direction to ZzzFrontBangMaxDeg (25) from it. Unlike Snowbreak, capsule
                    // avoidance is NOT excluded for ZZZ: the strand still collides after the cone/Verlet step.
                    Quaternion refWorldRot = _frontBangHead.rotation * j.FrontBangBindHeadLocalRot;
                    Vector3 refDir = (refWorldRot * j.LocalAxis).normalized;
                    if (refDir.sqrMagnitude < 1e-8f) refDir = Vector3.down;
                    float bangMaxDeg = j.LimitAngleDeg > 0f ? j.LimitAngleDeg : ZzzFrontBangMaxDeg;
                    float dev = Vector3.Angle(refDir, restDir);
                    if (dev > bangMaxDeg)
                        restDir = Vector3.Slerp(refDir, restDir, bangMaxDeg / dev).normalized;
                    restWorldRot = Quaternion.FromToRotation(refDir, restDir) * refWorldRot;
                    coneAxis = refDir;
                    coneDeg = bangMaxDeg;
                }
                Vector3 restTail = headPos + restDir * j.BoneLength;

                // v22.5 anchored hair root: pure animated rest, zero Verlet lag, fully exempt from capsule collision.
                // Skips the legacy mid/tail push loops, the WuWa R13 maxDisp clamp / outward bias / 2 final passes and
                // all velocity absorption (the continue happens before any of them). Children still solve normally
                // from this animation-driven parent frame. Removing the radial head-capsule push on a first bone that
                // sits inside/at the HeadSphere is what prevents the whole strand from flipping ("hair fly-off").
                if (j.HeadAnchored)
                {
                    j.PrevHeadWorld = headPos;
                    j.PrevTailWorld = restTail;
                    j.CurrentTailWorld = restTail;
                    j.Bone.rotation = restWorldRot;
                    if (j.FollowAnimation)
                    {
                        j.LastWrittenLocalRot = j.Bone.localRotation;
                        j.HasWrittenPose = true;
                    }
                    continue;
                }

                // 切动作或首帧跳变保护：根部单帧位移过大时重置速度，避免头发/裙摆甩爆
                if ((headPos - j.PrevHeadWorld).sqrMagnitude > 0.0625f)
                {
                    j.CurrentTailWorld = restTail;
                    j.PrevTailWorld = restTail;
                }
                j.PrevHeadWorld = headPos;

                // Verlet 积分 + 阻尼 + 刚度回复 + 重力
                Vector3 vel = (j.CurrentTailWorld - j.PrevTailWorld) * (1f - j.Drag);
                Vector3 nextTail = j.CurrentTailWorld + vel
                    + (restTail - j.CurrentTailWorld) * Mathf.Clamp01(j.Stiffness * dt * 15f)
                    + gravityVec * (j.Gravity * dtSq);

                // 骨骼长度约束
                Vector3 dir = nextTail - headPos;
                if (dir.sqrMagnitude < 1e-8f) dir = restDir;
                nextTail = headPos + dir.normalized * j.BoneLength;

                // v22.4 WuWa R13-v3 (a): soft maxDisp clamp BEFORE collision. R13-v3 clamps |p - animated rest| to
                // charH*(0.08+0.22*t) after the constraint solve and before the hard capsule push, so a lagging spring
                // cannot tunnel through a capsule in one frame. Gated: only R13Cloth joints; Idle displacement ~0.
                if (j.R13Cloth && j.R13MaxDisp > 0f)
                {
                    Vector3 over = nextTail - restTail;
                    float overLen = over.magnitude;
                    if (overLen > j.R13MaxDisp)
                    {
                        nextTail = restTail + over * (j.R13MaxDisp / overLen);
                        Vector3 clampedDir = nextTail - headPos;
                        if (clampedDir.sqrMagnitude > 1e-8f)
                            nextTail = headPos + clampedDir.normalized * j.BoneLength;
                    }
                }

                // v22.12-fix1 WuWa-only anti-clipping solver path (non-WuWa games skip this block 100% -> byte-exact legacy path).
                if (wuwaUseAntiClip && j.WuwaAntiClip && wuwaCapCount > 0)
                {
                    StepWuwaAntiClipJoint(
                        j, headPos, restWorldRot, restDir, restTail,
                        nextTail, coneDeg, maxThighLift, maxLegMotion, maxThighElevDeg,
                        wuwaCapCount, wuwaPelvisRot, wuwaPelvisUp, wuwaPelvisFwd, dt);
                    continue;
                }

                // v22.6: clamp AFTER Verlet integration + length constraint (+ R13 maxDisp) into the cone around restDir.
                if (coneDeg > 0f)
                    nextTail = ClampTailToCone(nextTail, headPos, coneAxis, coneDeg, j.BoneLength);

                // 胶囊避障：裙摆/下装对下半身（骨盆+大腿+小腿）避障，头发/刘海/飘带对上半身+骨盆大腿避障
                // v22.3: optional per-chain collider group (ColliderMode: 0=legacy auto, 1=upper, 2=lower, 3=none).
                List<TaperedCapsule> colliders;
                if (j.ColliderMode == 3) colliders = null;
                else if (j.ColliderMode == 2) colliders = lowerColliders;
                else if (j.ColliderMode == 1) colliders = upperColliders;
                else colliders = j.UseLowerCapsules && lowerColliders != null && lowerColliders.Count > 0
                    ? lowerColliders
                    : upperColliders;
                // v22.3 WuWa: re-derive the per-joint shrink from the CURRENT rest pose on the first Step after ResetState.
                // The GLB bind pose is NOT the Idle pose for WuWa (e.g. 1311 Idle RForearm local = 137 deg from bind), so the
                // bind-pose shrink made Idle collide hard (hair/skirt flare). With the rest-pose shrink the first solved pose
                // is collision-free exactly; later motion closer than the rest distance is still resisted.
                if (j.BindAware && j.RestShrinkPending)
                {
                    j.RestShrinkPending = false;
                    if (colliders != null && colliders.Count > 0)
                    {
                        j.BindMidShrink = ComputeBindShrink(((float3)headPos + (float3)restTail) * 0.5f, colliders, j.Radius * 0.9f);
                        j.BindTailShrink = ComputeBindShrink((float3)restTail, colliders, j.Radius);
                    }
                    else { j.BindMidShrink = 0f; j.BindTailShrink = 0f; }
                }
                // v22.1: Snowbreak front bangs are excluded from ALL capsule colliders (a forehead/head capsule push is the
                // other historical way bangs flip backwards). Their bound is enforced by the head-frame clamp above/below.
                bool r13BigPush = false;
                if (colliders != null && colliders.Count > 0 && !j.SnowbreakFrontBang)
                {
                    float3 headF = headPos;
                    float3 p = nextTail;
                    float3 baseFallbackPush = restDir;
                    int iters = (j.UseLowerCapsules && !j.BindAware && maxThighLift > 0.10f) ? 3 : 2;
                    // v22.4 WuWa R13-v3 (c): bind-pose outward direction (parent-local) carried by the animated parent
                    // rotation; R13-v3's outDirLocal rotated by the pelvis quaternion.
                    float3 r13Outward = j.R13Cloth ? (float3)(j.Parent.rotation * j.R13OutDirLocal) : float3.zero;
                    for (int iter = 0; iter < iters; iter++)
                    {
                        // 1. 先做骨段中点避障（防止长发/裙骨中部斜穿胸口、额头或大腿）并重投影回骨长
                        float3 mid = (headF + p) * 0.5f;
                        float3 midPushed = mid;
                        for (int c = 0; c < colliders.Count; c++)
                        {
                            TaperedCapsule cap = colliders[c];
                            float minClearance = 0f;
                            float extraSurfaceMargin = 0f;
                            float3 fallbackPush = baseFallbackPush;
                            float bindShrink = j.BindAware ? j.BindMidShrink : 0f;
                            // v22.7 Gakumas: Kind==1 thigh capsules skip the RestMidClearance bind distance lock; the
                            // else-if normal surface margin + dynamic thigh-lift terms below still apply (normal radius push).
                            bool bindLocked = IsBindLockedCapsule(j.SkipThighBindLock, c, cap.Kind, j.RestMidCapIndex, j.RestMidCapKind);
                            if (bindLocked)
                            {
                                minClearance = j.RestMidClearance;
                            }
                            else if (!j.BindAware && j.UseLowerCapsules && j.RestMidExtraMargin > 0f &&
                                     (cap.Kind == 0 || cap.Kind == 1 || cap.Kind == 5))
                            {
                                // 极端姿态跨胶囊摆动时的柔和表面余量兜底（避免骤降为 0 穿模，也不致小腿鼓包）
                                extraSurfaceMargin = Mathf.Min(j.RestMidExtraMargin * 0.5f, 0.008f);
                            }
                            else if (!j.BindAware && j.IsFrontBang && cap.Kind == 3 && j.RestMidExtraMargin > 0f)
                            {
                                extraSurfaceMargin = Mathf.Min(j.RestMidExtraMargin * 0.5f, 0.005f);
                            }

                            // 动态抬腿裙摆弦向补偿：仅在大腿前摆/抬高/坐姿时扩大裙骨对大腿的防穿余量并偏向上方掀裙
                            if (!j.BindAware && j.UseLowerCapsules && cap.Kind == 1 && maxThighLift > 0.01f)
                            {
                                float thighLift = ComputeThighLift(cap);
                                if (thighLift > 0.01f)
                                {
                                    extraSurfaceMargin += thighLift * 0.020f;
                                    fallbackPush = math.normalizesafe(
                                        baseFallbackPush + new float3(0f, thighLift * 0.65f, 0f),
                                        baseFallbackPush);
                                }
                            }
                            midPushed = PushOutOfCapsule(midPushed, cap, j.Radius * 0.9f + extraSurfaceMargin, minClearance, fallbackPush, bindShrink);
                        }
                        float3 midDelta = midPushed - mid;
                        if (math.lengthsq(midDelta) > 1e-10f)
                        {
                            // 裙摆与前额刘海不叠加过冲倍率，防止蓬蓬短裙掀成伞状或刘海向外鼓起
                            float midGain = (j.UseLowerCapsules || j.IsFrontBang) ? 1.0f : 1.20f;
                            p += midDelta * midGain;
                            Vector3 midReproj = (Vector3)p - headPos;
                            if (midReproj.sqrMagnitude > 1e-8f)
                                p = headPos + midReproj.normalized * j.BoneLength;
                        }
                        // 2. 再做尾端胶囊避障并重投影回骨长，确保末轮迭代结束后尾端绝不落回相邻胶囊内部
                        for (int c = 0; c < colliders.Count; c++)
                        {
                            TaperedCapsule cap = colliders[c];
                            float minClearance = 0f;
                            float extraSurfaceMargin = 0f;
                            float3 fallbackPush = baseFallbackPush;
                            float bindShrink = j.BindAware ? j.BindTailShrink : 0f;
                            bool bindLocked = IsBindLockedCapsule(j.SkipThighBindLock, c, cap.Kind, j.RestTailCapIndex, j.RestTailCapKind);
                            if (bindLocked)
                            {
                                minClearance = j.RestTailClearance;
                            }
                            else if (!j.BindAware && j.UseLowerCapsules && j.RestTailExtraMargin > 0f &&
                                     (cap.Kind == 0 || cap.Kind == 1 || cap.Kind == 5))
                            {
                                extraSurfaceMargin = Mathf.Min(j.RestTailExtraMargin * 0.5f, 0.008f);
                            }
                            else if (!j.BindAware && j.IsFrontBang && cap.Kind == 3 && j.RestTailExtraMargin > 0f)
                            {
                                extraSurfaceMargin = Mathf.Min(j.RestTailExtraMargin * 0.5f, 0.005f);
                            }

                            if (!j.BindAware && j.UseLowerCapsules && cap.Kind == 1 && maxThighLift > 0.01f)
                            {
                                float thighLift = ComputeThighLift(cap);
                                if (thighLift > 0.01f)
                                {
                                    extraSurfaceMargin += thighLift * 0.022f;
                                    fallbackPush = math.normalizesafe(
                                        baseFallbackPush + new float3(0f, thighLift * 0.65f, 0f),
                                        baseFallbackPush);
                                }
                            }
                            if (j.R13Cloth)
                            {
                                bool bigPush;
                                p = PushOutOfCapsuleR13(p, cap, j.Radius + extraSurfaceMargin, minClearance, fallbackPush, bindShrink,
                                    r13Outward, out bigPush);
                                if (bigPush) r13BigPush = true;
                            }
                            else
                            {
                                p = PushOutOfCapsule(p, cap, j.Radius + extraSurfaceMargin, minClearance, fallbackPush, bindShrink);
                            }
                        }
                        Vector3 pushed = (Vector3)p - headPos;
                        if (pushed.sqrMagnitude > 1e-8f)
                            p = headPos + pushed.normalized * j.BoneLength;
                    }

                    if (j.R13Cloth)
                    {
                        // v22.4 WuWa R13-v3 (b): two tail-only FINAL passes after the loop's last re-projection.
                        // The legacy loop ends with a re-projection to bone length, which can cut the tail back into
                        // the capsule it just left; R13-v3 ends with the collision projection instead.
                        for (int fpass = 0; fpass < 2; fpass++)
                        {
                            float3 beforeFinal = p;
                            for (int c = 0; c < colliders.Count; c++)
                            {
                                TaperedCapsule cap = colliders[c];
                                float minClearance = 0f;
                                if (IsBindLockedCapsule(j.SkipThighBindLock, c, cap.Kind, j.RestTailCapIndex, j.RestTailCapKind))
                                    minClearance = j.RestTailClearance;
                                bool bigPush;
                                p = PushOutOfCapsuleR13(p, cap, j.Radius, minClearance, baseFallbackPush, j.BindTailShrink,
                                    r13Outward, out bigPush);
                                if (bigPush) r13BigPush = true;
                            }
                            Vector3 fdir = (Vector3)p - headPos;
                            if (fdir.sqrMagnitude > 1e-8f)
                                p = headPos + fdir.normalized * j.BoneLength;
                            if (math.lengthsq(p - beforeFinal) < 1e-12f) break;
                        }
                    }
                    nextTail = p;
                }

                // v22.6: after the whole capsule push block (all iterations + R13 final passes): first the anti-flip
                // half-space projection (+Y normal; front skirt panels by default, opt-in on other chains), then the
                // restDir-axis cone clamp. cap >= restDir elevation, so the cone clamp never lifts back over the cap.
                if (!IsFinite(nextTail)) nextTail = restTail;
                // v22.7: resolve the anti-flip half-space and the cone TOGETHER. v22.6 applied antiFlip first, then
                // ClampToCone, which could lift the tail back above the elevation cap in the reverse-azimuth case
                // (restElev 30 / cap 40 / cone 65 -> 85.0 deg > cap 40). ResolveConeAndAntiFlip clamps to the cone
                // first, then the cap, and intersects the cap circle with the cone boundary when the cap projection
                // leaves the cone. If neither is active the post-capsule tail is untouched (GFL2 / every untuned
                // non-panel chain -> exact v22.6 path).
                if (!IsFinite(nextTail)) nextTail = restTail;
                if (j.AntiFlip || coneDeg > 0f)
                    nextTail = ResolveConeAndAntiFlipTail(nextTail, headPos, restDir, coneAxis, coneDeg, j.BoneLength,
                        j.AntiFlip, j.AntiFlipMaxUpDeg, j.AntiFlipSlackDeg);
                if (!IsFinite(nextTail)) nextTail = restTail;

                j.PrevTailWorld = j.CurrentTailWorld;
                j.CurrentTailWorld = nextTail;
                // v22.4 WuWa R13-v3 (d): 0.90 velocity absorption after a large pushback (pushDist > r*0.35 or a deep
                // normal correction). Same as cloth-xpbd R13-v3 hitLevel>=2 damping; small contact keeps legacy velocity.
                if (j.R13Cloth && r13BigPush)
                    j.PrevTailWorld = Vector3.Lerp(j.PrevTailWorld, nextTail, 0.90f);

                // 将世界尾部方向写回骨骼旋转
                Vector3 finalDir = nextTail - headPos;
                if (finalDir.sqrMagnitude < 1e-8f) finalDir = restDir;
                finalDir.Normalize();
                if (coneDeg > 0f || j.AntiFlip)
                {
                    // Hard cap on the FINAL world direction (v22.7: cone and anti-flip half-space resolved together
                    // with the same function as the post-capsule tail so the written direction obeys BOTH the cone
                    // half-angle and the elevation cap; Snowbreak/ZZZ front bangs use the head-carried coneAxis).
                    // The resolved finalDir is the exact direction written into Bone.rotation below -> skinning,
                    // child bones and rendering all consume it (no later writer in Step).
                    Vector3 resolvedFinalDir = ResolveConeAndAntiFlip(finalDir, restDir, coneAxis, coneDeg,
                        j.AntiFlip, j.AntiFlipMaxUpDeg, j.AntiFlipSlackDeg);
                    if ((resolvedFinalDir - finalDir).sqrMagnitude > 1e-12f)
                    {
                        finalDir = resolvedFinalDir;
                        nextTail = headPos + finalDir * j.BoneLength;
                        j.CurrentTailWorld = nextTail; // project the verlet state into the allowed cone/cap
                    }
                }
                Quaternion aimDelta = Quaternion.FromToRotation(restDir, finalDir);
                j.Bone.rotation = aimDelta * restWorldRot;
                if (j.FollowAnimation)
                {
                    j.LastWrittenLocalRot = j.Bone.localRotation;
                    j.HasWrittenPose = true;
                }
            }

            // v22.12-fix1 WuWa-only: wide long front-apron rail cohesion coupling (ONLY long front aprons during leg motion;
            // NEVER lifts short pleated ring skirts into an umbrella!).
            if (wuwaUseAntiClip && wuwaCapCount > 0 && (maxThighLift > 0.22f || maxLegMotion > 0.22f))
            {
                ApplyWuwaSiblingSkirtCoupling(wuwaCapCount, wuwaPelvisRot, wuwaPelvisUp, wuwaPelvisFwd, Mathf.Max(maxThighLift, maxLegMotion));
            }
        }

        private static float3 PushOutOfCapsule(
            float3 p,
            TaperedCapsule cap,
            float jointRadius,
            float minClearance,
            float3 fallbackPush,
            float bindShrink = 0f)
        {
            float3 ab = cap.B - cap.A;
            float abLenSq = math.dot(ab, ab);
            float t = abLenSq > 1e-6f ? math.saturate(math.dot(p - cap.A, ab) / abLenSq) : 0f;
            float3 closest = cap.A + ab * t;
            float r = math.max(math.lerp(cap.RadiusA, cap.RadiusB, t) + jointRadius - bindShrink, minClearance);
            float3 diff = p - closest;
            float d = math.length(diff);
            if (d < r)
            {
                float3 pushDir = d > 1e-6f ? diff / d : fallbackPush;
                return closest + pushDir * r;
            }
            return p;
        }

        /// <summary>v22.4 WuWa R13-v3: capsule projection with a bind-pose outward-normal bias for thigh (Kind 1)
        /// and arm/cuff (Kind 4) capsules. The radial normal is the reference; when it disagrees with the outward
        /// hint it is blended toward the hint with the exact R13-v3 ramp (align<0.35 -> w=(0.35-align)/0.55).
        /// bigPush = pushDist > r*0.35 or a deep correction (w>0.5) -> caller applies the 0.90 velocity absorption.</summary>
        private static float3 PushOutOfCapsuleR13(
            float3 p,
            TaperedCapsule cap,
            float jointRadius,
            float minClearance,
            float3 fallbackPush,
            float bindShrink,
            float3 outwardHint,
            out bool bigPush)
        {
            bigPush = false;
            float3 ab = cap.B - cap.A;
            float abLenSq = math.dot(ab, ab);
            float t = abLenSq > 1e-6f ? math.saturate(math.dot(p - cap.A, ab) / abLenSq) : 0f;
            float3 closest = cap.A + ab * t;
            float r = math.max(math.lerp(cap.RadiusA, cap.RadiusB, t) + jointRadius - bindShrink, minClearance);
            float3 diff = p - closest;
            float d = math.length(diff);
            if (d >= r) return p;

            float3 radial = d > 1e-6f ? diff / d : math.normalizesafe(fallbackPush, new float3(0f, 0f, 1f));
            float3 pushDir = radial;
            bool deepCorrection = false;

            if ((cap.Kind == 1 || cap.Kind == 4) && math.lengthsq(outwardHint) > 1e-6f)
            {
                float3 ow = math.normalize(outwardHint);
                float3 u = math.normalizesafe(ab, new float3(0f, -1f, 0f));
                float legLift = 1f - math.abs(u.y);
                float frontDot = ow.x * u.x + ow.z * u.z;
                // High leg lift: back / off-side skirt particles keep pure radial push (never flip above the thigh).
                if (!(cap.Kind == 1 && legLift > 0.25f && frontDot <= 0.15f))
                {
                    float frontFactor = frontDot > 0.15f ? math.saturate((frontDot - 0.15f) / 0.45f) : 0f;
                    float3 pref = ow;
                    if (cap.Kind == 1) pref.y += 0.55f * legLift * frontFactor; // R13-v3 same-side front-skirt lift
                    pref -= u * math.dot(pref, u);                              // perpendicular to the capsule axis
                    float pl = math.length(pref);
                    if (pl > 1e-4f)
                    {
                        pref /= pl;
                        float align = math.dot(radial, pref);
                        if (align < 0.35f)
                        {
                            float w = math.min(1f, (0.35f - align) / 0.55f);
                            if (w > 0.5f) deepCorrection = true;
                            pushDir = math.normalizesafe(math.lerp(radial, pref, w), pref);
                        }
                    }
                }
            }

            float3 newP = closest + pushDir * r;
            float pushDist = math.length(newP - p);
            if (deepCorrection || pushDist > r * 0.35f) bigPush = true;
            return newP;
        }


        // =============================================================================================
        // v22.12 WuWa-only anti-clipping physics solver (per-capsule rest tolerance + 3-sample segment +
        // thigh-top front-skirt drape + directional anti-inward + dynamic elevation anti-flip + sibling coupling)
        // =============================================================================================

        /// <summary>v22.12: per-group unified full-body collider kind bitmask (Kind: 0=Pelvis, 1=Thigh, 2=Calf, 3=Head, 4=UpperArm/Shoulder, 5=Torso/Neck, 6=Forearm/Wrist).</summary>
        private static int ComputeWuwaColliderMask(string panelGroup)
        {
            // Skirt/cloth/tail collide against Pelvis(0)+Thigh(1)+Calf(2)+UpperArm(4)+Torso(5)+Forearm(6); exclude Head(3).
            if (panelGroup == "skirt" || panelGroup == "cloth" || panelGroup == "tail")
                return (1 << 0) | (1 << 1) | (1 << 2) | (1 << 4) | (1 << 5) | (1 << 6);
            // Hair collides gently with Pelvis(0)+Thigh(1)+Head(3)+UpperArm/Shoulder(4)+Torso/Neck(5);
            // excludes Forearm/Wrist(6) and Calf(2) so raised hands never sweep hair locks across the face!
            if (panelGroup == "hair")
                return (1 << 0) | (1 << 1) | (1 << 3) | (1 << 4) | (1 << 5);
            // Ribbon/sleeve collide against ALL 7 body capsule kinds (including calves & forearms!).
            return (1 << 0) | (1 << 1) | (1 << 2) | (1 << 3) | (1 << 4) | (1 << 5) | (1 << 6);
        }

        private static void ComputePerCapsuleShrinks(
            Vector3 headPos,
            Vector3 tailPos,
            float jointRadius,
            List<TaperedCapsule> caps,
            float[] outQ1,
            float[] outQ2,
            float[] outTail)
        {
            if (caps == null || outQ1 == null || outQ2 == null || outTail == null) return;
            float3 h = headPos;
            float3 t = tailPos;
            float3 q1 = math.lerp(h, t, 0.35f);
            float3 q2 = math.lerp(h, t, 0.68f);
            int n = Math.Min(caps.Count, outTail.Length);
            for (int c = 0; c < n; c++)
            {
                TaperedCapsule cap = caps[c];
                outQ1[c] = ComputeSingleCapShrink(q1, cap, jointRadius * 0.85f);
                outQ2[c] = ComputeSingleCapShrink(q2, cap, jointRadius * 0.92f);
                outTail[c] = ComputeSingleCapShrink(t, cap, jointRadius);
            }
        }

        private static float ComputeSingleCapShrink(float3 pt, in TaperedCapsule cap, float jr)
        {
            float3 ab = cap.B - cap.A;
            float abLenSq = math.dot(ab, ab);
            float u = abLenSq > 1e-6f ? math.saturate(math.dot(pt - cap.A, ab) / abLenSq) : 0f;
            float3 closest = cap.A + ab * u;
            float capR = math.lerp(cap.RadiusA, cap.RadiusB, u);
            float depth = (capR + jr) - math.length(pt - closest);
            if (depth <= 0f) return 0f;
            // v22.12-fix1: allow up to 90% in Idle so standing Idle has EXACT 0mm flare/push;
            // shrinkFade automatically fades Thigh/Calf shrink to 0% as soon as the leg lifts!
            return Mathf.Min(depth, capR * 0.90f + jr);
        }

        private static float ComputeSinglePreCapShrink(float3 pt, in PrecomputedCapsule pc, float jr)
        {
            float u = pc.InvAbLenSq > 0f ? math.saturate(math.dot(pt - pc.A, pc.AB) * pc.InvAbLenSq) : 0f;
            float3 closest = pc.A + pc.AB * u;
            float capR = math.lerp(pc.RadiusA, pc.RadiusB, u);
            float depth = (capR + jr) - math.length(pt - closest);
            if (depth <= 0f) return 0f;
            return Mathf.Min(depth, capR * 0.90f + jr);
        }

        /// <summary>v22.12-fix1: directional anti-inward clamp (pure managed math, unit-testable).
        /// Clamps ONLY the inward component along -outwardW past maxInwardDeg from restDir, so outward swing AND
        /// lateral/tangential swing (including lateral recovery back to centerline) are 100% unimpeded.</summary>
        private static Vector3 ClampWuwaInward(Vector3 dir, Vector3 restDir, Vector3 outwardW, float maxInwardDeg)
        {
            if (outwardW.sqrMagnitude < 1e-6f || maxInwardDeg >= 180f) return dir;
            Vector3 ow = outwardW.normalized;
            float dOut = Vector3.Dot(dir, ow);
            float rOut = Vector3.Dot(restDir, ow);
            if (dOut >= rOut) return dir; // moving outward or neutral: completely free!
            float restSin = Mathf.Clamp(rOut, -1f, 1f);
            float restAng = Mathf.Asin(restSin);
            float minOut = Mathf.Sin(Mathf.Max(-Mathf.PI * 0.5f, restAng - maxInwardDeg * Mathf.Deg2Rad));
            if (dOut >= minOut) return dir; // lateral swing / lateral return to center: completely free!
            // Project ONLY the inward (-ow) component back to the minOut boundary while preserving lateral/vertical direction.
            Vector3 tang = dir - ow * dOut;
            float tangSq = tang.sqrMagnitude;
            float tangLen = Mathf.Sqrt(Mathf.Max(0f, 1f - minOut * minOut));
            if (tangSq < 1e-8f)
            {
                Vector3 restTang = restDir - ow * rOut;
                if (restTang.sqrMagnitude > 1e-8f)
                    return (ow * minOut + restTang.normalized * tangLen).normalized;
                return restDir;
            }
            return (ow * minOut + (tang / Mathf.Sqrt(tangSq)) * tangLen).normalized;
        }

        /// <summary>
        /// v22.12-fix2: One-sided directional Front-Skirt Barrier for WuWa front skirts (ALL depths 0..N) with
        /// anti-sky-flip &amp; high-knee forward-drape protection:
        /// - Horizontal / sitting / floating extended leg (axis.y &lt;= +0.10): smooth front-top normal with nBarrier.y &lt;= 0.55
        ///   (never shoots vertically into the sky!).
        /// - High-knee / steeply raised thigh (axis.y &gt; +0.10, e.g. wuwa_1311 Action04 Stand2): smoothly fades out thighTop
        ///   (which pointed BACKWARD-UP toward the chest/face!) and transitions to pure FORWARD-OUTWARD (pFwdHoriz, nBarrier.y &lt;= 0.18),
        ///   keeping the front apron in front of the knee/shin and strictly below waist/chest height!
        /// - Lifted Calf/Shin (Kind=2): pushes consistently FORWARD in front of the knee &amp; shin (zero tug-of-war with Thigh!).
        /// - Short pleated ring skirts (isShortSkirt): pure geometric surface contact only (zero umbrella launch).
        /// </summary>
        private static float3 ProjectFrontSkirtBarrier(
            float3 pt,
            in PrecomputedCapsule pc,
            float surfaceMargin,
            float clothHalfWidth,
            float3 pelvisFwd,
            float3 pelvisUp,
            bool isShortSkirt,
            out bool hit,
            out float pushDist)
        {
            hit = false;
            pushDist = 0f;

            // Cover bent kneecap slightly past Thigh.B (tRaw up to 1.18) and Calf.A (tRaw down to -0.18).
            float tMin = pc.Kind == 2 ? -0.18f : -0.14f;
            float tMax = pc.Kind == 1 ? 1.18f : 1.14f;
            float tRaw = pc.InvAbLenSq > 0f ? math.dot(pt - pc.A, pc.AB) * pc.InvAbLenSq : 0f;
            if (tRaw < tMin || tRaw > tMax) return pt;
            float u = math.saturate(tRaw);
            float axialFade = 1f;
            if (tRaw < 0f) axialFade = 1f - math.saturate(-tRaw / (-tMin));
            else if (tRaw > 1f) axialFade = 1f - math.saturate((tRaw - 1f) / (tMax - 1f));
            if (axialFade <= 1e-4f) return pt;

            float3 closest = pc.A + pc.AB * u;
            float effR = math.lerp(pc.RadiusA, pc.RadiusB, u) + surfaceMargin;
            if (effR <= 1e-4f) return pt;

            // Horizontal-dominant pelvis forward so tilted torsos never launch cloth straight up into the face.
            float3 pUp = math.normalizesafe(pelvisUp, new float3(0f, 1f, 0f));
            float3 pFwd = math.normalizesafe(pelvisFwd, new float3(0f, 0f, 1f));
            float3 pFwdHoriz = math.normalizesafe(new float3(pFwd.x, math.clamp(pFwd.y, -0.22f, 0.22f), pFwd.z), new float3(0f, 0f, 1f));
            float3 axis = pc.AxisDir;

            float3 thighFwdRaw = pFwdHoriz - axis * math.dot(pFwdHoriz, axis);
            float3 thighTopRaw = pUp - axis * math.dot(pUp, axis);
            float3 thighFwd = math.lengthsq(thighFwdRaw) > 1e-6f ? math.normalize(thighFwdRaw) : thighTopRaw;
            float3 thighTop = math.lengthsq(thighTopRaw) > 1e-6f ? math.normalize(thighTopRaw) : thighFwd;
            if (math.lengthsq(thighFwd) < 1e-6f) thighFwd = pFwdHoriz;
            if (math.lengthsq(thighTop) < 1e-6f) thighTop = pUp;

            float3 nBarrier;
            if (pc.Kind == 2)
            {
                // Calf/Shin (Kind=2): ALWAYS push strictly perpendicular to calf axis & forward in front of knee/shin.
                nBarrier = thighFwd;
                if (math.dot(nBarrier, pFwdHoriz) < 0f) nBarrier = -nBarrier;
            }
            else
            {
                float legFwd = math.dot(axis, pFwdHoriz);
                float liftW = legFwd > 0f ? math.saturate(legFwd * 1.4f) : 0f;
                // v22.12-fix3: Raise steepLeg threshold from 0.12 (+7 deg) to 0.36 (+21 deg -> full at +34 deg).
                // Gently elevated floating legs (Action03 t=6..24s, elev +8..+18 deg) keep steepLeg == 0 so the front
                // apron stays smoothly draped OVER BOTH thighs (never dropping between scissored legs!), while true
                // high-knee-to-chest poses (Action04 Stand2, elev ~ +40 deg) transition cleanly into lateral side-drape!
                float steepLeg = math.saturate((axis.y - 0.36f) / 0.20f);
                if (legFwd >= 0f)
                {
                    float topWeight = isShortSkirt ? (0.18f + 0.72f * liftW) : (0.25f + 0.75f * liftW);
                    float fwdWeight = 1f - 0.72f * liftW;
                    float3 baseNorm = math.normalizesafe(thighFwd * fwdWeight + thighTop * topWeight, thighTop);
                    if (steepLeg > 1e-3f && !isShortSkirt)
                    {
                        float3 sideAxisRaw = math.cross(pUp, axis);
                        float3 sideAxis = math.lengthsq(sideAxisRaw) > 1e-6f
                            ? math.normalize(sideAxisRaw)
                            : math.normalizesafe(math.cross(pUp, pFwdHoriz), new float3(1f, 0f, 0f));
                        // Orient consistently toward pelvis open-center side so wide 2-rail aprons slide TOGETHER!
                        if (math.lengthsq(pc.OpenSideDir) > 1e-6f && math.dot(sideAxis, pc.OpenSideDir) < 0f)
                            sideAxis = -sideAxis;
                        nBarrier = math.normalizesafe(baseNorm * (1f - steepLeg) + sideAxis * steepLeg, sideAxis);
                    }
                    else
                    {
                        nBarrier = baseNorm;
                    }
                }
                else
                {
                    nBarrier = thighFwd;
                }
                // Keep nBarrier strictly perpendicular to axis for exact cylindrical cross-section math.
                nBarrier = math.normalizesafe(nBarrier - axis * math.dot(nBarrier, axis), thighTop);
            }

            float3 diff = pt - closest;
            float signedH = math.dot(diff, nBarrier);
            float3 perpDiff = diff - axis * math.dot(diff, axis);
            float3 latVec = perpDiff - nBarrier * signedH;
            float latDist = math.length(latVec);

            if (isShortSkirt)
            {
                // Short pleated skirt: pure geometric surface contact only (zero upward hover, zero umbrella launch).
                if (latDist >= effR) return pt;
                if (signedH < -effR * 1.45f) return pt;
                float reqH = math.sqrt(math.max(0f, effR * effR - latDist * latDist)) * axialFade;
                if (signedH >= reqH) return pt;
                float push = reqH - signedH;
                hit = true;
                pushDist = push;
                return pt + nBarrier * push;
            }
            else
            {
                // Long front apron/skirt (ALL depths 0..N): one-sided forward/front-top barrier with cloth width span.
                float hw = math.max(0f, clothHalfWidth);
                float maxLat = effR + hw;
                if (latDist >= maxLat) return pt;

                // Pure Idle standing (ThighLift <= 0.22 AND LegMotion <= 0.08): resolve true capsule interior penetration only.
                // Any active leg step, knee bend, cross-leg, crouch, float or lift (LegMotion > 0.08) enforces the full
                // one-sided wide-panel barrier across 0..180 deg!
                if (pc.ThighLift <= 0.22f && pc.LegMotion <= 0.08f)
                {
                    if (signedH * signedH + latDist * latDist >= effR * effR) return pt;
                }

                float reqH;
                float edgeFade = 1f;
                if (latDist <= hw)
                {
                    reqH = effR;
                }
                else
                {
                    float ex = latDist - hw;
                    reqH = math.sqrt(math.max(0f, effR * effR - ex * ex));
                    // v22.12-fix3: C0/C1-continuous lateral feather at the outer edge (latDist -> maxLat) when cloth
                    // is below the thigh axis (signedH < 0), eliminating the 60mm / 25-deg step-function cliff jitter!
                    if (signedH < 0f)
                        edgeFade = math.saturate((maxLat - latDist) / math.max(0.018f, effR * 0.38f));
                }
                reqH *= axialFade;
                if (signedH >= reqH) return pt;
                float push = (reqH - signedH) * edgeFade;
                if (push <= 1e-5f) return pt;
                hit = true;
                pushDist = push;
                return pt + nBarrier * push;
            }
        }

        /// <summary>
        /// v22.12-fix2: Un-overridable geometric health bounds for WuWa skirts (pure managed math, unit-testable).
        /// Simultaneously enforces: (1) world height ceiling maxTailY (never blocks chest/face),
        /// (2) world-horizontal upward elevation cap maxUpDeg (never forms sky-pointing sailboard),
        /// (3) adjacent-segment kink cap maxKinkDeg (eliminates sharp V-fold creases).
        /// </summary>
        private static Vector3 EnforceWuwaSkirtHardBounds(
            Vector3 tail,
            Vector3 headPos,
            float boneLength,
            float maxTailY,
            float maxUpDeg,
            Vector3 parentLiveDir,
            float maxKinkDeg,
            Vector3 fallbackDir)
        {
            if (boneLength <= 1e-5f) return tail;
            Vector3 d = tail - headPos;
            Vector3 dir = d.sqrMagnitude > 1e-10f ? d.normalized : (fallbackDir.sqrMagnitude > 1e-8f ? fallbackDir.normalized : Vector3.down);

            // Effective y-cap is the tighter of world-elevation cap and absolute height ceiling maxTailY.
            float elevCapSin = Mathf.Sin(Mathf.Clamp(maxUpDeg, -70f, 45f) * Mathf.Deg2Rad);
            float heightCapSin = Mathf.Clamp((maxTailY - headPos.y) / boneLength, -0.98f, 1f);
            float effMaxY = Mathf.Min(elevCapSin, heightCapSin);

            // 1. Adjacent-segment kink cap first (smooth fabric curvature, no acute V-fold).
            bool hasKink = parentLiveDir.sqrMagnitude > 0.25f && maxKinkDeg > 1f && maxKinkDeg < 179f;
            Vector3 pAxis = hasKink ? parentLiveDir.normalized : Vector3.down;
            if (hasKink)
                dir = ClampToCone(dir, pAxis, maxKinkDeg).normalized;

            // 2. Hard y-cap (height ceiling + upward elevation ceiling).
            if (dir.y > effMaxY)
            {
                Vector3 capped = ProjectAntiFlipCap(dir, fallbackDir, effMaxY);
                if (hasKink && !ConeContains(capped, pAxis, maxKinkDeg))
                {
                    Vector3 inter;
                    if (TryIntersectConeCapBoundary(pAxis, maxKinkDeg, effMaxY, capped, out inter))
                        capped = inter;
                }
                dir = capped;
            }

            return headPos + dir * boneLength;
        }

        /// <summary>
        /// v22.12-fix3: Non-upward (dy &lt;= 0) final safety capsule projection after hard bounds.
        /// - Front skirts: slides strictly horizontally (dy == 0) forward/outward around the knee/shin.
        /// - Side/back skirts: allows radial-downward (pushDir.y &lt;= 0) escape perpendicular to the capsule axis
        ///   so horizontal extended legs (Action03) never trap side skirts along their length while STILL guaranteeing
        ///   tail.y NEVER rises above maxTailY or maxUpDeg!
        /// </summary>
        private static float3 PushOutOfPreCapHorizontalOnly(
            float3 pt,
            in PrecomputedCapsule pc,
            float effRadiusOffset,
            float3 forwardHint,
            bool preferForward,
            out bool hit)
        {
            hit = false;
            float3 dc = pt - pc.Center;
            float bound = pc.BoundR + math.max(effRadiusOffset, 0f) + 0.04f;
            if (math.dot(dc, dc) >= bound * bound) return pt;

            float u = pc.InvAbLenSq > 0f ? math.saturate(math.dot(pt - pc.A, pc.AB) * pc.InvAbLenSq) : 0f;
            float3 closest = pc.A + pc.AB * u;
            float effR = math.lerp(pc.RadiusA, pc.RadiusB, u) + effRadiusOffset;
            if (effR <= 1e-4f) return pt;

            float3 diff = pt - closest;
            float dSq = math.dot(diff, diff);
            if (dSq >= effR * effR) return pt;

            float3 fwdH = math.normalizesafe(new float3(forwardHint.x, 0f, forwardHint.z), new float3(0f, 0f, 1f));
            float3 horizDiff = new float3(diff.x, 0f, diff.z);
            float hLen = math.length(horizDiff);
            float3 pushDir;
            if (preferForward)
            {
                // Front skirts: push cleanly horizontally (dy == 0) forward (never backward into body, never upward into face!).
                if (hLen > 1e-5f && math.dot(horizDiff / hLen, fwdH) > 0.25f)
                    pushDir = math.normalizesafe(horizDiff / hLen * 0.55f + fwdH * 0.45f, fwdH);
                else
                    pushDir = fwdH;
            }
            else
            {
                // Side/back skirts: perpendicular radial escape with dy <= 0 (never lifts upward into sky-sail,
                // cleanly escapes underneath or horizontally around extended legs!).
                float d = math.sqrt(dSq);
                float3 radial = d > 1e-5f ? diff / d : fwdH;
                if (radial.y <= 0.0f)
                {
                    pushDir = radial;
                }
                else
                {
                    // Project outward hint perpendicular to horizontal leg axis so we never push parallel along a horizontal leg!
                    float3 perpOut = fwdH - pc.AxisDir * math.dot(fwdH, pc.AxisDir);
                    perpOut.y = math.min(perpOut.y, -0.25f);
                    if (math.lengthsq(perpOut) > 1e-5f)
                        pushDir = math.normalize(perpOut);
                    else if (hLen > 1e-5f)
                        pushDir = horizDiff / hLen;
                    else
                        pushDir = new float3(0f, -1f, 0f);
                }
            }
            // Solve exact escape distance along pushDir to the capsule surface: |(diff + s * pushDir)| = effR.
            float b = math.dot(diff, pushDir);
            float c = dSq - effR * effR;
            float disc = b * b - c;
            float s = disc >= 0f ? (-b + math.sqrt(disc)) : (effR - math.sqrt(dSq));
            if (s <= 1e-5f) return pt;
            hit = true;
            return pt + pushDir * s;
        }

        /// <summary>v22.12-fix2: precomputed per-capsule push for non-front-skirt cloth/hair/ribbons with fast
        /// bounding-sphere reject and non-upward side-skirt parting (zero 90-deg horizontal wing or upward cyan sail!).</summary>
        private static float3 PushOutOfPreCapWuwa(
            float3 pt,
            in PrecomputedCapsule pc,
            float effRadiusOffset,
            float3 fallbackPush,
            float3 outwardW,
            float3 pelvisUp,
            bool isSideCloth,
            bool isShortSkirt,
            out bool hit,
            out float pushDist)
        {
            hit = false;
            pushDist = 0f;
            // Fast bounding-sphere reject (skips ~80% of non-nearby capsules in 4 FLOPs, zero sqrt).
            float3 dc = pt - pc.Center;
            float bound = pc.BoundR + math.max(effRadiusOffset, 0f);
            if (math.dot(dc, dc) >= bound * bound) return pt;

            float u = pc.InvAbLenSq > 0f ? math.saturate(math.dot(pt - pc.A, pc.AB) * pc.InvAbLenSq) : 0f;
            float3 closest = pc.A + pc.AB * u;
            float effR = math.lerp(pc.RadiusA, pc.RadiusB, u) + effRadiusOffset;
            if (effR <= 1e-4f) return pt;

            float3 diff = pt - closest;
            float dSq = math.dot(diff, diff);
            if (dSq >= effR * effR) return pt;

            float d = math.sqrt(dSq);
            float3 radial = d > 1e-5f ? diff / d : math.normalizesafe(math.lengthsq(outwardW) > 1e-6f ? outwardW : fallbackPush, new float3(0f, 0f, 1f));
            float3 pushDir = radial;

            if ((pc.Kind == 1 || pc.Kind == 2) && pc.ThighLift > 0.15f && isSideCloth && !isShortSkirt)
            {
                // v22.12-fix2: Side skirts NEVER get pushed upward over lifted legs into a vertical sail!
                // If radial push points upward (y > 0.08), redirect gently downward/laterally so side panels drape
                // gracefully beside or beneath extended floating legs (matching natural silk drape).
                if (pushDir.y > 0.08f)
                {
                    float3 pref = math.lengthsq(outwardW) > 1e-6f ? outwardW : radial;
                    pref.y = math.min(pref.y, -0.18f);
                    pref -= pc.AxisDir * math.dot(pref, pc.AxisDir);
                    if (math.lengthsq(pref) > 1e-5f)
                    {
                        pref = math.normalize(pref);
                        pushDir = math.normalizesafe(math.lerp(radial, pref, 0.70f), pref);
                    }
                    else
                    {
                        pushDir = math.normalizesafe(new float3(radial.x, 0.05f, radial.z), new float3(0f, -1f, 0f));
                    }
                }
            }

            float3 newP = closest + pushDir * effR;
            hit = true;
            pushDist = math.length(newP - pt);
            return newP;
        }

        private void StepWuwaAntiClipJoint(
            SpringJoint j,
            Vector3 headPos,
            Quaternion restWorldRot,
            Vector3 restDir,
            Vector3 restTail,
            Vector3 nextTail,
            float coneDeg,
            float maxThighLift,
            float maxLegMotion,
            float maxThighElevDeg,
            int capCount,
            Quaternion pelvisRot,
            float3 pelvisUp,
            float3 pelvisFwd,
            float dt)
        {
            // v22.12-fix1: Capture per-capsule Idle tolerance ONLY in a verified upright standing Idle pose
            // (maxThighLift < 0.25 && pelvisUp.y > 0.85, accommodating relaxed contrapposto Idle stances like wuwa_1311
            // Team_Stand1 while strictly rejecting sitting/high-knee/floating actions where maxThighLift >= 0.45!).
            if (j.WuwaIdleShrinkPending && maxThighLift < 0.25f && pelvisUp.y > 0.85f)
            {
                j.WuwaIdleShrinkPending = false;
                if (j.PerCapTailShrink == null || j.PerCapTailShrink.Length != capCount)
                {
                    j.PerCapQ1Shrink = new float[capCount];
                    j.PerCapQ2Shrink = new float[capCount];
                    j.PerCapTailShrink = new float[capCount];
                }
                float3 h0 = headPos;
                float3 t0 = restTail;
                float3 q1_0 = math.lerp(h0, t0, 0.35f);
                float3 q2_0 = math.lerp(h0, t0, 0.68f);
                for (int c = 0; c < capCount; c++)
                {
                    j.PerCapQ1Shrink[c] = ComputeSinglePreCapShrink(q1_0, _preCaps[c], j.Radius * 0.85f);
                    j.PerCapQ2Shrink[c] = ComputeSinglePreCapShrink(q2_0, _preCaps[c], j.Radius * 0.92f);
                    j.PerCapTailShrink[c] = ComputeSinglePreCapShrink(t0, _preCaps[c], j.Radius);
                }
            }

            Vector3 outwardW = j.WuwaIsFrontCloth
                ? (Vector3)pelvisFwd
                : (j.WuwaPelvisOutLocal.sqrMagnitude > 1e-6f ? (pelvisRot * j.WuwaPelvisOutLocal).normalized : Vector3.zero);
            float3 outwardF = outwardW;
            float activeMotion = Mathf.Max(maxThighLift, maxLegMotion);

            // v22.12-fix4: Smooth Idle recovery assist for front skirts ONLY when legs have returned to Idle
            // (activeMotion < 0.20f) so it never fights gentle forward steps/dances while still settling Idle <= 0.6s!
            if (j.WuwaIsFrontCloth && activeMotion < 0.20f)
            {
                float returnAlpha = Mathf.Clamp01(dt * 8.5f);
                Vector3 blended = Vector3.Lerp(nextTail, restTail, returnAlpha);
                Vector3 bDir = blended - headPos;
                if (bDir.sqrMagnitude > 1e-8f)
                    nextTail = headPos + bDir.normalized * j.BoneLength;
            }

            // 1. Pre-collision directional anti-inward clamp (ONLY clamps backward into body along -outwardW;
            // NEVER blocks lateral recovery back toward body centerline!).
            if (j.WuwaIsClothOrRibbon && outwardW.sqrMagnitude > 1e-6f)
            {
                Vector3 preDir = nextTail - headPos;
                if (preDir.sqrMagnitude > 1e-8f)
                {
                    float maxInward = j.WuwaIsSkirt ? 16f : 22f;
                    Vector3 clampedIn = ClampWuwaInward(preDir.normalized, restDir, outwardW, maxInward);
                    nextTail = headPos + clampedIn * j.BoneLength;
                }
            }
            if (coneDeg > 0f && activeMotion < 0.20f)
            {
                nextTail = ClampTailToCone(nextTail, headPos, restDir, coneDeg, j.BoneLength);
            }

            // 2. Multi-sample (0.35, 0.68, 1.0) Per-Capsule Collision & Universal 0-180 deg Front Barrier!
            float3 headF = headPos;
            float3 p = nextTail;
            float3 restDirF = restDir;
            int mask = j.WuwaColliderMask;
            if (j.WuwaIsSkirt)
                mask &= ~((1 << 4) | (1 << 6));

            float maxPushDist = 0f;
            bool hadCollision = false;
            bool hadFrontLegBarrier = false;
            int iters = activeMotion > 0.10f ? 4 : 3;
            int nCaps = Math.Min(capCount, j.PerCapTailShrink != null ? j.PerCapTailShrink.Length : 0);

            // v22.12-fix4: Preserve true per-depth cloth half-width all the way down to knee/hem (pairSpacing already tapers
            // naturally per depth in BuildWuwaSiblingLinks; depth 0 keeps 0.78 gentle root transition -> 0 waist bulge!).
            float depthWidthScale = j.WuwaDepth == 0 ? 0.78f : 1.0f;
            float frontHalfWidth = (j.WuwaIsFrontCloth && !j.WuwaIsShortSkirt)
                ? (j.WuwaClothHalfWidth * depthWidthScale)
                : 0f;
            float activeRadius = j.WuwaIsFrontCloth
                ? Mathf.Lerp(j.Radius, j.WuwaWidthMargin, depthWidthScale)
                : j.Radius;

            if (mask != 0 && nCaps > 0)
            {
                float segGain = j.WuwaIsSkirt ? 1.0f : 1.08f;
                for (int iter = 0; iter < iters; iter++)
                {
                    bool iterHit = false;

                    // Sample 1 (0.35) & Sample 2 (0.68) prevent chord-clipping through stepping/raised thighs, knees, and calves.
                    for (int sIdx = 0; sIdx < 2; sIdx++)
                    {
                        float frac = sIdx == 0 ? 0.35f : 0.68f;
                        float rScale = sIdx == 0 ? 0.85f : 0.92f;
                        float[] shArr = sIdx == 0 ? j.PerCapQ1Shrink : j.PerCapQ2Shrink;
                        float3 spt = math.lerp(headF, p, frac);
                        float3 sp = spt;
                        for (int c = 0; c < nCaps; c++)
                        {
                            ref readonly PrecomputedCapsule pc = ref _preCaps[c];
                            if ((mask & (1 << pc.Kind)) == 0) continue;
                            float legM = (pc.Kind == 1 || pc.Kind == 2)
                                ? math.max(pc.LegMotion, math.saturate((pc.ThighLift - 0.22f) / 0.22f))
                                : 0f;
                            float shrinkFade = (pc.Kind == 1 || pc.Kind == 2) ? (1f - legM) : 1f;
                            float liftWidthFactor = legM;
                            float capMargin = Mathf.Lerp(j.Radius, activeRadius, liftWidthFactor);
                            float capHalfWidth = frontHalfWidth * liftWidthFactor;
                            float effOffset = capMargin * rScale - shArr[c] * shrinkFade;
                            bool h; float pd;
                            bool useFrontBarrier = j.WuwaIsFrontCloth && legM > 0.08f &&
                                (pc.Kind == 1 || (pc.Kind == 2 && !j.WuwaIsShortSkirt));
                            if (useFrontBarrier)
                            {
                                sp = ProjectFrontSkirtBarrier(sp, pc, effOffset, capHalfWidth, pelvisFwd, pelvisUp,
                                    j.WuwaIsShortSkirt, out h, out pd);
                                if (h) hadFrontLegBarrier = true;
                            }
                            else
                            {
                                sp = PushOutOfPreCapWuwa(sp, pc, effOffset, restDirF, outwardF, pelvisUp,
                                    j.WuwaIsSideCloth, j.WuwaIsShortSkirt, out h, out pd);
                            }
                            if (h) { iterHit = true; hadCollision = true; if (pd > maxPushDist) maxPushDist = pd; }
                        }
                        float3 sDelta = sp - spt;
                        if (math.lengthsq(sDelta) > 1e-10f)
                        {
                            p += sDelta * segGain;
                            Vector3 rp = (Vector3)p - headPos;
                            if (rp.sqrMagnitude > 1e-8f) p = headPos + rp.normalized * j.BoneLength;
                        }
                    }

                    // Sample 3: Tail (1.0)
                    for (int c = 0; c < nCaps; c++)
                    {
                        ref readonly PrecomputedCapsule pc = ref _preCaps[c];
                        if ((mask & (1 << pc.Kind)) == 0) continue;
                        float legM = (pc.Kind == 1 || pc.Kind == 2)
                            ? math.max(pc.LegMotion, math.saturate((pc.ThighLift - 0.22f) / 0.22f))
                            : 0f;
                        float shrinkFade = (pc.Kind == 1 || pc.Kind == 2) ? (1f - legM) : 1f;
                        float liftWidthFactor = legM;
                        float capMargin = Mathf.Lerp(j.Radius, activeRadius, liftWidthFactor);
                        float capHalfWidth = frontHalfWidth * liftWidthFactor;
                        float effOffset = capMargin - j.PerCapTailShrink[c] * shrinkFade;
                        bool h; float pd;
                        bool useFrontBarrier = j.WuwaIsFrontCloth && legM > 0.08f &&
                            (pc.Kind == 1 || (pc.Kind == 2 && !j.WuwaIsShortSkirt));
                        if (useFrontBarrier)
                        {
                            p = ProjectFrontSkirtBarrier(p, pc, effOffset, capHalfWidth, pelvisFwd, pelvisUp,
                                j.WuwaIsShortSkirt, out h, out pd);
                            if (h) hadFrontLegBarrier = true;
                        }
                        else
                        {
                            p = PushOutOfPreCapWuwa(p, pc, effOffset, restDirF, outwardF, pelvisUp,
                                j.WuwaIsSideCloth, j.WuwaIsShortSkirt, out h, out pd);
                        }
                        if (h) { iterHit = true; hadCollision = true; if (pd > maxPushDist) maxPushDist = pd; }
                    }
                    Vector3 pushed = (Vector3)p - headPos;
                    if (pushed.sqrMagnitude > 1e-8f) p = headPos + pushed.normalized * j.BoneLength;

                    if (!iterHit) break;
                }

                // 2 tail-only convergence passes BEFORE hard anti-sky-flip ceiling.
                for (int fp = 0; fp < 2; fp++)
                {
                    float3 beforeF = p;
                    for (int c = 0; c < nCaps; c++)
                    {
                        ref readonly PrecomputedCapsule pc = ref _preCaps[c];
                        if ((mask & (1 << pc.Kind)) == 0) continue;
                        float legM = (pc.Kind == 1 || pc.Kind == 2)
                            ? math.max(pc.LegMotion, math.saturate((pc.ThighLift - 0.22f) / 0.22f))
                            : 0f;
                        float shrinkFade = (pc.Kind == 1 || pc.Kind == 2) ? (1f - legM) : 1f;
                        float liftWidthFactor = legM;
                        float capMargin = Mathf.Lerp(j.Radius, activeRadius, liftWidthFactor);
                        float capHalfWidth = frontHalfWidth * liftWidthFactor;
                        float effOffset = capMargin - j.PerCapTailShrink[c] * shrinkFade;
                        bool h; float pd;
                        bool useFrontBarrier = j.WuwaIsFrontCloth && legM > 0.08f &&
                            (pc.Kind == 1 || (pc.Kind == 2 && !j.WuwaIsShortSkirt));
                        if (useFrontBarrier)
                        {
                            p = ProjectFrontSkirtBarrier(p, pc, effOffset, capHalfWidth, pelvisFwd, pelvisUp,
                                j.WuwaIsShortSkirt, out h, out pd);
                            if (h) hadFrontLegBarrier = true;
                        }
                        else
                        {
                            p = PushOutOfPreCapWuwa(p, pc, effOffset, restDirF, outwardF, pelvisUp,
                                j.WuwaIsSideCloth, j.WuwaIsShortSkirt, out h, out pd);
                        }
                        if (h) { hadCollision = true; if (pd > maxPushDist) maxPushDist = pd; }
                    }
                    Vector3 fdir = (Vector3)p - headPos;
                    if (fdir.sqrMagnitude > 1e-8f) p = headPos + fdir.normalized * j.BoneLength;
                    if (math.lengthsq(p - beforeF) < 1e-12f) break;
                }
            }
            nextTail = p;
            if (!IsFinite(nextTail)) nextTail = restTail;

            // 3. v22.12-fix2 Un-overridable Post Constraints + Anti-Sky-Flip / Anti-Face-Block / Anti-Kink Hard Bounds!
            // Uses pure-animation animRestDir for reference elevation so a tilted parent can NEVER lift child caps to 85 deg!
            Vector3 animRestDir = j.AnimWorldStamp == _stepStamp ? (j.AnimWorldRot * j.LocalAxis).normalized : restDir;
            if (animRestDir.sqrMagnitude < 1e-8f) animRestDir = restDir;
            Vector3 parentLiveDir = (j.WuwaParentJoint != null && j.WuwaDepth >= 1) ? j.WuwaParentJoint.WuwaLastLiveDir : Vector3.zero;
            float pelvisY = _wuwaPelvis != null ? _wuwaPelvis.position.y : headPos.y;
            float chainRootY = j.WuwaChainRoot != null ? j.WuwaChainRoot.position.y : headPos.y;

            bool postModified = false;
            float hardMaxTailY = float.PositiveInfinity;
            float hardMaxUpDeg = 85f;
            float hardMaxKinkDeg = 180f;

            if (!j.WuwaIsClothOrRibbon)
            {
                // Hair chain: gentle max 42 deg cap (never flies horizontally across face/chin).
                float hairCap = coneDeg > 0f ? Mathf.Min(coneDeg, 42f) : 42f;
                nextTail = ClampTailToCone(nextTail, headPos, restDir, hairCap, j.BoneLength);
            }
            else if (j.WuwaIsSkirt)
            {
                Vector3 beforePost = nextTail;
                if (j.WuwaIsShortSkirt)
                {
                    // Short pleated ring skirt (e.g. wuwa_1508): pure surface hug, <= 10 deg above horizontal, never umbrella!
                    float effectiveCone = Mathf.Max(coneDeg, 62f);
                    hardMaxUpDeg = maxThighLift >= 0.22f ? Mathf.Clamp(maxThighElevDeg + 4f, 0f, 10f) : 4f;
                    hardMaxTailY = Mathf.Min(pelvisY + 0.175f, chainRootY + 0.025f);
                    hardMaxKinkDeg = 42f;
                    nextTail = ClampTailToCone(nextTail, headPos, animRestDir, effectiveCone, j.BoneLength);
                    nextTail = EnforceWuwaSkirtHardBounds(nextTail, headPos, j.BoneLength, hardMaxTailY, hardMaxUpDeg,
                        parentLiveDir, hardMaxKinkDeg, animRestDir);
                }
                else if (j.WuwaIsFrontCloth)
                {
                    // Long front skirt/apron (depth 0..N):
                    // - NEVER climb above waist/navel (pelvisY + 16.5cm or chainRootY + 2cm; depth >= 2 <= chainRootY - 1cm).
                    // - NEVER point steeply up into sky/face (depth 0 <= 20 deg, depth 1 <= 12 deg, depth >= 2 <= 4 deg!).
                    // - Smooth curvature across depth 0..N (adjacent kink <= 42 deg, zero triangular sailboard!).
                    float effectiveCone = Mathf.Max(coneDeg, hadFrontLegBarrier ? 95f : 72f);
                    if (maxThighLift >= 0.22f)
                    {
                        hardMaxUpDeg = j.WuwaDepth == 0
                            ? Mathf.Clamp(maxThighElevDeg * 0.45f + 6f, 8f, 20f)
                            : (j.WuwaDepth == 1 ? 12f : 4f);
                    }
                    else
                    {
                        hardMaxUpDeg = j.WuwaDepth == 0 ? 6f : 0f;
                    }
                    float rootSlack = j.WuwaDepth == 0 ? 0.020f : (j.WuwaDepth == 1 ? 0.005f : -0.015f);
                    hardMaxTailY = Mathf.Min(pelvisY + 0.165f, chainRootY + rootSlack);
                    hardMaxKinkDeg = 42f;
                    nextTail = ClampTailToCone(nextTail, headPos, animRestDir, effectiveCone, j.BoneLength);
                    nextTail = EnforceWuwaSkirtHardBounds(nextTail, headPos, j.BoneLength, hardMaxTailY, hardMaxUpDeg,
                        parentLiveDir, hardMaxKinkDeg, animRestDir);
                }
                else
                {
                    // Long side/back skirts (e.g. wuwa_1311 Bone_Skirt011_L/R, Bone_Skirt051_L/R):
                    // Allow clean outward/downward swing around lifted thighs (82 deg under active collision) while
                    // STRICTLY capping upward elevation (<= 10 / 2 deg) & height ceiling so side panels never sail or wing!
                    float baseSideCone = coneDeg > 0f ? Mathf.Max(coneDeg, 62f) : 65f;
                    float effectiveCone = (hadCollision && maxThighLift > 0.22f) ? Mathf.Max(baseSideCone, 82f) : baseSideCone;
                    hardMaxUpDeg = j.WuwaDepth <= 1 ? 10f : 2f;
                    float rootSlack = j.WuwaDepth == 0 ? 0.020f : (j.WuwaDepth == 1 ? 0.005f : -0.015f);
                    hardMaxTailY = Mathf.Min(pelvisY + 0.165f, chainRootY + rootSlack);
                    hardMaxKinkDeg = 44f;
                    nextTail = ClampTailToCone(nextTail, headPos, animRestDir, effectiveCone, j.BoneLength);
                    nextTail = EnforceWuwaSkirtHardBounds(nextTail, headPos, j.BoneLength, hardMaxTailY, hardMaxUpDeg,
                        parentLiveDir, hardMaxKinkDeg, animRestDir);
                }
                postModified = (nextTail - beforePost).sqrMagnitude > 1e-10f;
            }
            else
            {
                // Ribbons, sleeves, tails: NEVER force an arm-attached sleeve below its own animated arm elevation
                // (that caused 60Hz arm-capsule vs antiFlip jitter when hands rose near face/chest!).
                float effectiveCone = coneDeg > 0f ? Mathf.Max(coneDeg, 70f) : 70f;
                if (j.AntiFlip)
                {
                    float baseCap = GetAntiFlipCapDeg(animRestDir, j.AntiFlipMaxUpDeg, j.AntiFlipSlackDeg);
                    float dynMaxUp = maxThighLift >= 0.15f
                        ? Mathf.Max(baseCap, Mathf.Clamp(maxThighElevDeg + 8f, baseCap, 22f))
                        : baseCap;
                    nextTail = ResolveConeAndAntiFlipTail(nextTail, headPos, animRestDir, animRestDir, effectiveCone, j.BoneLength,
                        true, dynMaxUp, j.AntiFlipSlackDeg);
                }
                else
                {
                    bool guardDeepFlip = j.WuwaDepth >= 2 && animRestDir.y < -0.25f;
                    nextTail = ResolveConeAndAntiFlipTail(nextTail, headPos, animRestDir, animRestDir, effectiveCone, j.BoneLength,
                        guardDeepFlip, 14f, 10f);
                }
            }

            // v22.12-fix2: Horizontal-ONLY (dy <= 0) final safety slide for skirts if hard bounds pushed cloth back into a leg!
            // Slides the skirt forward/laterally around the knee/shin while MATHEMATICALLY PRESERVING maxTailY & maxUpDeg!
            if (postModified && j.WuwaIsSkirt && mask != 0 && nCaps > 0)
            {
                float3 sp = nextTail;
                float3 hint = j.WuwaIsFrontCloth ? pelvisFwd : outwardF;
                for (int c = 0; c < nCaps; c++)
                {
                    ref readonly PrecomputedCapsule pc = ref _preCaps[c];
                    if ((mask & (1 << pc.Kind)) == 0) continue;
                    float legM = (pc.Kind == 1 || pc.Kind == 2)
                        ? math.max(pc.LegMotion, math.saturate((pc.ThighLift - 0.22f) / 0.22f))
                        : 0f;
                    float shrinkFade = (pc.Kind == 1 || pc.Kind == 2) ? (1f - legM) : 1f;
                    float capMargin = Mathf.Lerp(j.Radius, activeRadius, legM);
                    float effOffset = capMargin - j.PerCapTailShrink[c] * shrinkFade;
                    bool h;
                    sp = PushOutOfPreCapHorizontalOnly(sp, pc, effOffset, hint, j.WuwaIsFrontCloth, out h);
                }
                Vector3 sd = (Vector3)sp - headPos;
                if (sd.sqrMagnitude > 1e-8f)
                {
                    nextTail = headPos + sd.normalized * j.BoneLength;
                    // Re-verify hard bounds (guaranteed zero sky-flip / zero face-block / zero acute kink!).
                    nextTail = EnforceWuwaSkirtHardBounds(nextTail, headPos, j.BoneLength, hardMaxTailY, hardMaxUpDeg,
                        parentLiveDir, hardMaxKinkDeg, animRestDir);
                }
            }
            if (!IsFinite(nextTail)) nextTail = restTail;

            // 4. v22.12-fix3: Anti-jitter velocity-reversal suppression + strong active-collision contact damping
            // (keeps Idle front-skirt damping low 0.08..0.18 for <=0.6s recovery while eliminating 60Hz cloth flutter!).
            Vector3 prevLiveDir = j.WuwaLastLiveDir.sqrMagnitude > 0.25f ? j.WuwaLastLiveDir.normalized : restDir;
            Vector3 candDir = nextTail - headPos;
            if (candDir.sqrMagnitude < 1e-8f) candDir = restDir;
            candDir.Normalize();

            Vector3 stepDelta = candDir - prevLiveDir;
            float jitterDeg = Vector3.Angle(prevLiveDir, candDir);
            bool oscillating = hadCollision && j.WuwaPrevStepDelta.sqrMagnitude > 1e-6f
                && Vector3.Dot(stepDelta, j.WuwaPrevStepDelta) < -0.0001f;
            bool snapClamp = hadCollision && (activeMotion >= 0.20f || !j.WuwaIsFrontCloth) && jitterDeg > 4.5f;
            if ((oscillating && jitterDeg > 0.7f) || snapClamp)
            {
                // 60Hz ping-pong or harsh single-frame contact snap detected: damp smoothly toward equilibrium!
                // (Idle front-skirt return activeMotion < 0.20 stays completely unthrottled for <=0.6s recovery.)
                float smoothAlpha = oscillating
                    ? (jitterDeg > 4f ? 0.22f : 0.38f)
                    : Mathf.Clamp(4.5f / jitterDeg, 0.22f, 0.55f);
                candDir = Vector3.Slerp(prevLiveDir, candDir, smoothAlpha).normalized;
                nextTail = headPos + candDir * j.BoneLength;
                if (j.WuwaIsSkirt)
                {
                    nextTail = EnforceWuwaSkirtHardBounds(nextTail, headPos, j.BoneLength, hardMaxTailY, hardMaxUpDeg,
                        parentLiveDir, hardMaxKinkDeg, animRestDir);
                    candDir = (nextTail - headPos).normalized;
                }
                jitterDeg = Vector3.Angle(prevLiveDir, candDir);
                stepDelta = candDir - prevLiveDir;
            }

            j.PrevTailWorld = j.CurrentTailWorld;
            j.CurrentTailWorld = nextTail;
            if (hadCollision && maxPushDist > 0.0003f)
            {
                float maxDamp = (j.WuwaIsFrontCloth && activeMotion < 0.20f) ? 0.18f
                    : (oscillating ? 0.90f : 0.84f);
                float minDamp = (j.WuwaIsFrontCloth && activeMotion < 0.20f) ? 0.08f
                    : (oscillating ? 0.72f : 0.55f);
                float damp = Mathf.Clamp(minDamp + (maxPushDist / 0.012f) * (maxDamp - minDamp), minDamp, maxDamp);
                j.PrevTailWorld = Vector3.Lerp(j.PrevTailWorld, nextTail, damp);
            }

            Vector3 finalDir = candDir;
            j.WuwaPrevStepDelta = stepDelta;
            j.WuwaLastFrameJitterDeg = jitterDeg;
            j.WuwaLastLiveDir = finalDir;

            // Cache horizontal-forward deflection (NEVER upward!) for long front-apron rail cohesion coupling.
            if (j.WuwaIsFrontCloth && !j.WuwaIsShortSkirt)
            {
                Vector3 fwdH = new Vector3(pelvisFwd.x, 0f, pelvisFwd.z);
                if (fwdH.sqrMagnitude > 1e-6f) fwdH.Normalize(); else fwdH = Vector3.forward;
                j.WuwaLastOutwardLift = Mathf.Max(0f, Vector3.Dot(finalDir - animRestDir, fwdH));
            }
            else
            {
                j.WuwaLastOutwardLift = 0f;
            }

            Quaternion aimDelta = Quaternion.FromToRotation(restDir, finalDir);
            j.Bone.rotation = aimDelta * restWorldRot;
            if (j.FollowAnimation)
            {
                j.LastWrittenLocalRot = j.Bone.localRotation;
                j.HasWrittenPose = true;
            }
        }

        private void BuildWuwaSiblingLinks()
        {
            for (int i = 0; i < _joints.Count; i++)
            {
                SpringJoint a = _joints[i];
                if (!a.WuwaAntiClip || !a.WuwaIsSkirt || a.Bone == null) continue;
                int best1 = -1, best2 = -1, bestFront = -1;
                float dist1 = 0.24f, dist2 = 0.24f, distFront = 0.28f;
                Vector3 aHead = a.Bone.position;
                Vector3 aDir = (a.CurrentTailWorld - aHead).normalized;
                for (int k = 0; k < _joints.Count; k++)
                {
                    if (k == i) continue;
                    SpringJoint b = _joints[k];
                    if (!b.WuwaAntiClip || !b.WuwaIsSkirt || b.WuwaChainId == a.WuwaChainId || b.WuwaDepth != a.WuwaDepth || b.Bone == null)
                        continue;
                    float hd = Vector3.Distance(aHead, b.Bone.position);
                    Vector3 bDir = (b.CurrentTailWorld - b.Bone.position).normalized;
                    if (Vector3.Dot(aDir, bDir) < 0.60f) continue;

                    if (a.WuwaIsFrontCloth && b.WuwaIsFrontCloth && hd < distFront)
                    {
                        bestFront = k;
                        distFront = hd;
                    }
                    if (hd >= dist2) continue;
                    if (hd < dist1)
                    {
                        best2 = best1; dist2 = dist1;
                        best1 = k; dist1 = hd;
                    }
                    else
                    {
                        best2 = k; dist2 = hd;
                    }
                }
                a.WuwaSiblingA = best1;
                a.WuwaSiblingB = best2;
                a.WuwaFrontPairIdx = bestFront;

                // v22.12-fix4: Full per-depth cloth panel half-width (pairSpacing already tapers per depth from waist to hem!).
                if (a.WuwaIsFrontCloth && !a.WuwaIsShortSkirt)
                {
                    float pairSpacing = bestFront >= 0 ? distFront : (best1 >= 0 ? dist1 : 0.12f);
                    a.WuwaClothHalfWidth = Mathf.Clamp(pairSpacing * 0.52f, 0.022f, 0.075f);
                    a.WuwaWidthMargin = Mathf.Clamp(pairSpacing * 0.11f, 0.012f, 0.018f);
                }
                else
                {
                    a.WuwaClothHalfWidth = 0f;
                    a.WuwaWidthMargin = a.Radius;
                }
            }
        }

        private void ApplyWuwaSiblingSkirtCoupling(int capCount, Quaternion pelvisRot, float3 pelvisUp, float3 pelvisFwd, float maxThighLift)
        {
            // v22.12-fix2: Couple paired rails of LONG front aprons strictly along HORIZONTAL FORWARD (NEVER upward!)
            // and enforce the exact same hard height/upward/kink ceilings so coupling can never cause sky-flip!
            Vector3 fwdH = new Vector3(pelvisFwd.x, 0f, pelvisFwd.z);
            if (fwdH.sqrMagnitude > 1e-6f) fwdH.Normalize(); else fwdH = Vector3.forward;
            float pelvisY = _wuwaPelvis != null ? _wuwaPelvis.position.y : 0f;
            bool hasPelvis = _wuwaPelvis != null;

            for (int i = 0; i < _joints.Count; i++)
            {
                SpringJoint j = _joints[i];
                if (!j.WuwaAntiClip || !j.WuwaIsFrontCloth || j.WuwaIsShortSkirt || j.HeadAnchored || j.Bone == null || j.Parent == null) continue;
                int pairIdx = j.WuwaFrontPairIdx;
                if (pairIdx < 0 || pairIdx >= _joints.Count) continue;

                float pairLift = _joints[pairIdx].WuwaLastOutwardLift;
                float diff = pairLift - j.WuwaLastOutwardLift;
                if (diff <= 0.14f) continue;

                Vector3 headPos = j.Bone.position;
                Vector3 curDir = (j.CurrentTailWorld - headPos).normalized;
                Vector3 nudgedDir = (curDir + fwdH * (diff * 0.055f)).normalized;
                Vector3 newTailV = headPos + nudgedDir * j.BoneLength;

                // Enforce hard anti-sky-flip / anti-kink bounds + horizontal-only safety slide.
                float pY = hasPelvis ? pelvisY : headPos.y;
                float chainRootY = j.WuwaChainRoot != null ? j.WuwaChainRoot.position.y : headPos.y;
                float rootSlack = j.WuwaDepth == 0 ? 0.020f : (j.WuwaDepth == 1 ? 0.005f : -0.015f);
                float hardMaxTailY = Mathf.Min(pY + 0.165f, chainRootY + rootSlack);
                float hardMaxUpDeg = j.WuwaDepth == 0 ? 20f : (j.WuwaDepth == 1 ? 12f : 4f);
                Vector3 parentLiveDir = (j.WuwaParentJoint != null && j.WuwaDepth >= 1) ? j.WuwaParentJoint.WuwaLastLiveDir : Vector3.zero;
                Vector3 animRestDir = j.AnimWorldStamp == _stepStamp ? (j.AnimWorldRot * j.LocalAxis).normalized : curDir;

                newTailV = EnforceWuwaSkirtHardBounds(newTailV, headPos, j.BoneLength, hardMaxTailY, hardMaxUpDeg,
                    parentLiveDir, 42f, animRestDir);

                int mask = j.WuwaColliderMask & ~((1 << 4) | (1 << 6));
                float depthWidthScale = j.WuwaDepth == 0 ? 0.68f : (j.WuwaDepth == 1 ? 0.90f : (j.WuwaDepth == 2 ? 0.78f : 0.55f));
                float activeRadius = Mathf.Lerp(j.Radius, j.WuwaWidthMargin, depthWidthScale);
                int nCaps = Math.Min(capCount, j.PerCapTailShrink != null ? j.PerCapTailShrink.Length : 0);
                float3 sp = newTailV;
                for (int c = 0; c < nCaps; c++)
                {
                    ref readonly PrecomputedCapsule pc = ref _preCaps[c];
                    if ((mask & (1 << pc.Kind)) == 0) continue;
                    float shrinkFade = (pc.Kind == 1 || pc.Kind == 2)
                        ? (1f - math.saturate((pc.ThighLift - 0.22f) / 0.22f))
                        : 1f;
                    float liftWidthFactor = (pc.Kind == 1 || pc.Kind == 2)
                        ? math.saturate((pc.ThighLift - 0.22f) / 0.24f)
                        : 0f;
                    float capMargin = Mathf.Lerp(j.Radius, activeRadius, liftWidthFactor);
                    float effOffset = capMargin - j.PerCapTailShrink[c] * shrinkFade;
                    bool h;
                    sp = PushOutOfPreCapHorizontalOnly(sp, pc, effOffset, pelvisFwd, true, out h);
                }
                Vector3 finalTail = headPos + ((Vector3)sp - headPos).normalized * j.BoneLength;
                finalTail = EnforceWuwaSkirtHardBounds(finalTail, headPos, j.BoneLength, hardMaxTailY, hardMaxUpDeg,
                    parentLiveDir, 42f, animRestDir);

                Vector3 finalDir = (finalTail - headPos).normalized;
                Vector3 prevBeforeCoup = j.WuwaLastLiveDir;
                j.CurrentTailWorld = finalTail;
                j.PrevTailWorld = Vector3.Lerp(j.PrevTailWorld, finalTail, 0.55f);
                j.WuwaPrevStepDelta = finalDir - prevBeforeCoup;
                j.WuwaLastLiveDir = finalDir;

                Quaternion restWorldRot = j.Parent.rotation * (j.FollowAnimation ? j.CachedAnimLocalRot : j.InitialLocalRot);
                Vector3 restDir = (restWorldRot * j.LocalAxis).normalized;
                j.Bone.rotation = Quaternion.FromToRotation(restDir, finalDir) * restWorldRot;
                if (j.FollowAnimation)
                {
                    j.LastWrittenLocalRot = j.Bone.localRotation;
                    j.HasWrittenPose = true;
                }
            }
        }

        /// <summary>
        /// v22.12-fix2 QA audit helper: measure anti-sky-flip, anti-face-block &amp; anti-kink geometric health across
        /// all WuWa skirt chains (0 runtime cost unless /physics/mesh-audit is called).
        /// Works identically under both DESKPET_WUWA_ANTICLIP=0 and 1!
        /// </summary>
        public void MeasureWuwaSkirtGeometryHealth(
            float pelvisY,
            out float maxSkirtTailAbovePelvisCm,
            out float maxFrontTailAbovePelvisCm,
            out float maxUpwardSegmentDeg,
            out string worstUpwardBone,
            out float maxChainKinkDeg,
            out string worstKinkBone)
        {
            maxSkirtTailAbovePelvisCm = -999f;
            maxFrontTailAbovePelvisCm = -999f;
            maxUpwardSegmentDeg = 0f;
            worstUpwardBone = "";
            maxChainKinkDeg = 0f;
            worstKinkBone = "";

            for (int i = 0; i < _joints.Count; i++)
            {
                SpringJoint j = _joints[i];
                if (j.Bone == null || j.Parent == null) continue;
                bool isTail = j.Bone.name.IndexOf("tail", StringComparison.OrdinalIgnoreCase) >= 0;
                bool isSkirt = !isTail && (j.WuwaIsSkirt || j.PanelKind == PanelSkirtFront
                    || j.PanelKind == PanelSkirtSide || j.PanelKind == PanelSkirtBack
                    || j.Bone.name.IndexOf("skirt", StringComparison.OrdinalIgnoreCase) >= 0);
                if (!isSkirt) continue;

                Vector3 head = j.Bone.position;
                Vector3 liveDir = (j.Bone.rotation * j.LocalAxis).normalized;
                Vector3 tail = head + liveDir * j.BoneLength;
                float aboveCm = (tail.y - pelvisY) * 100f;
                if (aboveCm > maxSkirtTailAbovePelvisCm) maxSkirtTailAbovePelvisCm = aboveCm;

                bool isFront = j.WuwaIsFrontCloth || j.PanelKind == PanelSkirtFront;
                if (isFront && aboveCm > maxFrontTailAbovePelvisCm) maxFrontTailAbovePelvisCm = aboveCm;

                float upDeg = Mathf.Asin(Mathf.Clamp(liveDir.y, -1f, 1f)) * Mathf.Rad2Deg;
                if (upDeg > maxUpwardSegmentDeg)
                {
                    maxUpwardSegmentDeg = upDeg;
                    worstUpwardBone = j.Bone.name;
                }

                SpringJoint parJ = j.WuwaParentJoint;
                if (parJ == null) _jointByBone.TryGetValue(j.Parent, out parJ);
                if (parJ != null && parJ.Bone != null)
                {
                    Vector3 parDir = (parJ.Bone.rotation * parJ.LocalAxis).normalized;
                    float kink = Vector3.Angle(parDir, liveDir);
                    if (kink > maxChainKinkDeg)
                    {
                        maxChainKinkDeg = kink;
                        worstKinkBone = j.Bone.name;
                    }
                }
            }
            if (maxSkirtTailAbovePelvisCm < -900f) maxSkirtTailAbovePelvisCm = 0f;
            if (maxFrontTailAbovePelvisCm < -900f) maxFrontTailAbovePelvisCm = 0f;
        }

        /// <summary>v22.12-fix3 QA audit helper: report max single-frame cloth/skirt angular jitter (deg) across all WuWa cloth joints.</summary>
        public float MeasureWuwaClothJitter(out string worstJitterBone)
        {
            float maxJ = 0f;
            worstJitterBone = "";
            for (int i = 0; i < _joints.Count; i++)
            {
                SpringJoint j = _joints[i];
                if (!j.WuwaAntiClip || !j.WuwaIsClothOrRibbon || j.Bone == null) continue;
                if (j.WuwaLastFrameJitterDeg > maxJ)
                {
                    maxJ = j.WuwaLastFrameJitterDeg;
                    worstJitterBone = j.Bone.name;
                }
            }
            return maxJ;
        }

        /// <summary>v22.12-fix1 QA audit helper: collect skirt and cloth/ribbon spring bones (0 cost unless /physics/mesh-audit is called).</summary>
        public void CollectWuwaSkirtAndClothBones(HashSet<Transform> skirtBones, HashSet<Transform> clothBones)
        {
            for (int i = 0; i < _joints.Count; i++)
            {
                SpringJoint j = _joints[i];
                if (j.Bone == null) continue;
                bool isTail = j.Bone.name.IndexOf("tail", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!isTail && (j.WuwaIsSkirt || j.UseLowerCapsules))
                {
                    skirtBones?.Add(j.Bone);
                    clothBones?.Add(j.Bone);
                }
                else if (j.WuwaIsClothOrRibbon && !isTail)
                {
                    clothBones?.Add(j.Bone);
                }
            }
        }

        /// <summary>v22.12-fix1 QA audit helper: measure live angular deviation (deg) of front-skirt joints from their clean
        /// rest direction (catches Post-Action Idle lateral stuck or flipped front panels).</summary>
        public int MeasureWuwaFrontSkirtDeviation(out float maxDevDeg, out float meanDevDeg)
        {
            maxDevDeg = 0f;
            meanDevDeg = 0f;
            int count = 0;
            float sum = 0f;
            for (int i = 0; i < _joints.Count; i++)
            {
                SpringJoint j = _joints[i];
                if (j.Bone == null || j.Parent == null) continue;
                bool isFront = j.WuwaIsFrontCloth || j.PanelKind == PanelSkirtFront;
                if (!isFront) continue;
                Vector3 liveDir = (j.Bone.rotation * j.LocalAxis).normalized;
                Quaternion cleanRestWorld = j.Parent.rotation * j.InitialLocalRot;
                Vector3 cleanRestDir = (cleanRestWorld * j.LocalAxis).normalized;
                float dev = Vector3.Angle(liveDir, cleanRestDir);
                if (dev > maxDevDeg) maxDevDeg = dev;
                sum += dev;
                count++;
            }
            if (count > 0) meanDevDeg = sum / count;
            return count;
        }

        // =============================================================================================
        // v22.6 cone limit + anti-flip helpers / bind-pose panel classification / per-chain manifest tuning
        // =============================================================================================

        /// <summary>Clamp a direction into the cone of half-angle maxDeg around the axis (shortest arc, pure managed
        /// math: no Unity native Slerp -> deterministic and directly unit-testable outside the editor).</summary>
        private static Vector3 ClampToCone(Vector3 dir, Vector3 axis, float maxDeg)
        {
            if (maxDeg >= 180f) return dir;
            float axisLen = axis.magnitude;
            if (axisLen < 1e-8f) return dir;
            Vector3 ax = axis / axisLen;
            float maxRad = Mathf.Clamp(maxDeg, 0f, 180f) * Mathf.Deg2Rad;
            float cosLimit = Mathf.Cos(maxRad);
            float d = Vector3.Dot(dir, ax);
            if (d >= cosLimit) return dir;
            // shortest-arc limit: ax*cos(maxRad) + tangent*sin(maxRad); tangent = normalized perpendicular part of dir.
            Vector3 perp = dir - ax * d;
            float perpLen = perp.magnitude;
            if (perpLen < 1e-6f) return ax; // dir parallel/antiparallel: stay on the axis
            Vector3 tangent = perp / perpLen;
            return ax * cosLimit + tangent * Mathf.Sin(maxRad);
        }

        /// <summary>Clamp the tail point to the cone around axis, preserving bone length from headPos.</summary>
        private static Vector3 ClampTailToCone(Vector3 tail, Vector3 headPos, Vector3 axis, float maxDeg, float boneLength)
        {
            Vector3 d = tail - headPos;
            if (d.sqrMagnitude < 1e-10f) return tail;
            Vector3 n = d.normalized;
            Vector3 c = ClampToCone(n, axis, maxDeg);
            if ((c - n).sqrMagnitude < 1e-12f) return tail;
            return headPos + c * boneLength;
        }

        /// <summary>v22.6/v22.7: anti-flip half-space cap elevation in degrees:
        /// capDeg = clamp(max(antiFlipMaxUpDeg, restDirElevation + antiFlipSlackDeg), 0, 85).</summary>
        private static float GetAntiFlipCapDeg(Vector3 restDir, float antiFlipMaxUpDeg, float antiFlipSlackDeg)
        {
            float restElevDeg = Mathf.Asin(Mathf.Clamp(restDir.y, -1f, 1f)) * Mathf.Rad2Deg;
            return Mathf.Clamp(Mathf.Max(antiFlipMaxUpDeg, restElevDeg + antiFlipSlackDeg), 0f, 85f);
        }

        /// <summary>v22.6 anti-flip cap projection of a unit direction onto { d : d.y &lt;= cap }: preserves the
        /// horizontal azimuth and returns d unchanged when already inside the cap (cap = sin(capDeg)).</summary>
        private static Vector3 ProjectAntiFlipCap(Vector3 d, Vector3 restDir, float cap)
        {
            if (d.y <= cap) return d;
            Vector3 h = new Vector3(d.x, 0f, d.z);
            if (h.sqrMagnitude < 1e-8f) h = new Vector3(restDir.x, 0f, restDir.z);
            if (h.sqrMagnitude < 1e-8f) h = Vector3.forward;
            h.Normalize();
            float hmag = Mathf.Sqrt(Mathf.Max(0f, 1f - cap * cap));
            return new Vector3(h.x * hmag, cap, h.z * hmag);
        }

        /// <summary>v22.6 anti-flip half-space projection for skirt joints after the capsule push. Half-space:
        /// { d : d.y &lt;= sin(capDeg) } with the +Y normal; capDeg = max(antiFlipMaxUpDeg, restDir elevation +
        /// antiFlipSlackDeg). Project the direction onto the boundary plane, re-normalise at that elevation and
        /// re-project to bone length. A front skirt panel can therefore never be pushed over the top of the thigh
        /// toward the head (+Y); its horizontal (left/right/front) azimuth is preserved.</summary>
        private static Vector3 ApplyAntiFlipHalfSpace(Vector3 tail, Vector3 headPos, Vector3 restDir, SpringJoint j)
        {
            Vector3 d = tail - headPos;
            float len = d.magnitude;
            if (len < 1e-6f) return tail;
            d /= len;
            float capDeg = GetAntiFlipCapDeg(restDir, j.AntiFlipMaxUpDeg, j.AntiFlipSlackDeg);
            float cap = Mathf.Sin(capDeg * Mathf.Deg2Rad);
            if (d.y <= cap) return tail;
            Vector3 proj = ProjectAntiFlipCap(d, restDir, cap);
            return headPos + proj * len;
        }

        private static bool ConeContains(Vector3 dir, Vector3 axis, float maxDeg)
        {
            if (maxDeg >= 180f) return true;
            float axisLen = axis.magnitude;
            if (axisLen < 1e-8f) return true;
            return Vector3.Dot(dir, axis / axisLen) >= Mathf.Cos(Mathf.Clamp(maxDeg, 0f, 180f) * Mathf.Deg2Rad) - 1e-5f;
        }

        /// <summary>v22.7: boundary intersection of the anti-flip cap circle (y = cap) with the cone boundary
        /// (dot(d, axis) = cos(coneDeg)). Returns the candidate closest to reference; false when the boundaries do
        /// not meet (caller falls back). Pure managed math, deterministic.</summary>
        private static bool TryIntersectConeCapBoundary(Vector3 axis, float coneDeg, float cap, Vector3 reference, out Vector3 result)
        {
            result = Vector3.zero;
            if (axis.sqrMagnitude < 1e-12f) return false;
            Vector3 a = axis.normalized;
            float k = Mathf.Cos(Mathf.Clamp(coneDeg, 0f, 180f) * Mathf.Deg2Rad);
            float h2 = 1f - cap * cap;
            if (h2 < 1e-10f) return false;
            float h = Mathf.Sqrt(h2);
            float r = Mathf.Sqrt(a.x * a.x + a.z * a.z);
            if (r < 1e-6f) return false; // vertical cone axis: the cap circle has a single polar angle
            float m = (k - a.y * cap) / h;
            float t = m / r;
            if (t < -1f || t > 1f) return false;
            float asin = Mathf.Asin(Mathf.Clamp(t, -1f, 1f));
            float delta = Mathf.Atan2(a.z, a.x);
            bool found = false;
            float bestDot = float.NegativeInfinity;
            for (int sol = 0; sol < 2; sol++)
            {
                float phi = (sol == 0 ? asin : Mathf.PI - asin) - delta;
                Vector3 cand = new Vector3(h * Mathf.Sin(phi), cap, h * Mathf.Cos(phi));
                if (Vector3.Dot(cand, a) < k - 2e-4f) continue;
                if (cand.y > cap + 1e-5f) continue;
                float dotRef = Vector3.Dot(cand, reference);
                if (!found || dotRef > bestDot + 1e-9f)
                {
                    found = true;
                    bestDot = dotRef;
                    result = cand;
                }
            }
            if (found) result.Normalize();
            return found;
        }

        /// <summary>v22.7: single resolver for the cone limit + anti-flip half-space (replaces the order-dependent
        /// antiFlip-then-ClampToCone pair). Applies the cone first, then the elevation cap; when the cap projection
        /// leaves the cone (reverse-azimuth case: restElev 30 / cap 40 / cone 65 -&gt; the old order produced 85.0 deg,
        /// above the 40 deg cap) it returns the cap-circle ∩ cone-boundary direction. Guarantees both constraints
        /// whenever their intersection is non-empty; when only one constraint is active the legacy projection is used.
        /// Pure managed math, deterministic.</summary>
        private static Vector3 ResolveConeAndAntiFlip(Vector3 dir, Vector3 restDir, Vector3 coneAxis, float coneDeg,
            bool antiFlip, float antiFlipMaxUpDeg, float antiFlipSlackDeg)
        {
            float len = dir.magnitude;
            if (len < 1e-8f) return dir;
            dir /= len;
            bool hasCone = coneDeg > 0f;
            if (hasCone) dir = ClampToCone(dir, coneAxis, coneDeg).normalized;
            if (!antiFlip) return dir;

            float capDeg = GetAntiFlipCapDeg(restDir, antiFlipMaxUpDeg, antiFlipSlackDeg);
            float cap = Mathf.Sin(capDeg * Mathf.Deg2Rad);
            if (dir.y <= cap) return dir;

            Vector3 capped = ProjectAntiFlipCap(dir, restDir, cap);
            if (!hasCone) return capped;
            if (ConeContains(capped, coneAxis, coneDeg)) return capped;

            Vector3 inter;
            if (TryIntersectConeCapBoundary(coneAxis, coneDeg, cap, capped, out inter)) return inter;

            // Degenerate boundary (vertical cone axis / no cap-circle intersection): restDir is feasible whenever
            // restElevation <= 85; otherwise keep a projection that still satisfies both, and prefer the cap last.
            Vector3 restUnit = restDir.sqrMagnitude > 1e-12f ? restDir.normalized : Vector3.down;
            if (restUnit.y <= cap + 1e-5f && ConeContains(restUnit, coneAxis, coneDeg)) return restUnit;
            Vector3 cappedInCone = ClampToCone(capped, coneAxis, coneDeg).normalized;
            if (cappedInCone.y <= cap + 1e-5f) return cappedInCone;
            return capped;
        }

        /// <summary>v22.7: point-level wrapper for ResolveConeAndAntiFlip; preserves bone length from headPos.
        /// When neither constraint is active it returns tail unchanged (GFL2 / every untuned non-panel chain).</summary>
        private static Vector3 ResolveConeAndAntiFlipTail(Vector3 tail, Vector3 headPos, Vector3 restDir, Vector3 coneAxis,
            float coneDeg, float boneLength, bool antiFlip, float antiFlipMaxUpDeg, float antiFlipSlackDeg)
        {
            if (!antiFlip && !(coneDeg > 0f)) return tail;
            Vector3 d = tail - headPos;
            if (d.sqrMagnitude < 1e-10f) return tail;
            Vector3 n = d.normalized;
            Vector3 resolved = ResolveConeAndAntiFlip(n, restDir, coneAxis, coneDeg, antiFlip, antiFlipMaxUpDeg, antiFlipSlackDeg);
            if ((resolved - n).sqrMagnitude < 1e-12f) return tail;
            return headPos + resolved * boneLength;
        }

        /// <summary>v22.6 bind-pose panel frame: pelvis centre (Kind==0 capsule A) + horizontal anatomical forward.
        /// Forward = head-frame bindFwd (from pelvis + upper arms); if the head frame is unavailable, fall back to
        /// Cross(up, thighL - thighR) from the two Kind==1 thigh capsules (AddSkirtLegCapsules adds L then R).</summary>
        private static bool TryGetBindPanelFrame(
            List<TaperedCapsule> bindLowerCapsules,
            List<TaperedCapsule> bindUpperCapsules,
            Transform headBone,
            Vector3 bindUp,
            Vector3 bindFwd,
            out Vector3 pelvisCenter,
            out Vector3 forward)
        {
            pelvisCenter = Vector3.zero;
            forward = Vector3.forward;
            bool havePelvis = false;
            if (bindLowerCapsules != null)
            {
                for (int c = 0; c < bindLowerCapsules.Count; c++)
                {
                    if (bindLowerCapsules[c].Kind == 0) { pelvisCenter = bindLowerCapsules[c].A; havePelvis = true; break; }
                }
            }
            if (!havePelvis && bindUpperCapsules != null)
            {
                for (int c = 0; c < bindUpperCapsules.Count; c++)
                {
                    if (bindUpperCapsules[c].Kind == 0) { pelvisCenter = bindUpperCapsules[c].A; havePelvis = true; break; }
                }
            }
            if (!havePelvis && bindLowerCapsules != null)
            {
                Vector3 sum = Vector3.zero; int n = 0;
                for (int c = 0; c < bindLowerCapsules.Count && n < 2; c++)
                {
                    if (bindLowerCapsules[c].Kind == 1) { sum += (Vector3)bindLowerCapsules[c].A; n++; }
                }
                if (n > 0) { pelvisCenter = sum / n; havePelvis = true; }
            }
            if (!havePelvis) return false;

            Vector3 f = new Vector3(bindFwd.x, 0f, bindFwd.z);
            if (headBone == null || f.sqrMagnitude < 1e-6f)
            {
                Vector3 thighL = Vector3.zero, thighR = Vector3.zero; int n = 0;
                if (bindLowerCapsules != null)
                {
                    for (int c = 0; c < bindLowerCapsules.Count && n < 2; c++)
                    {
                        if (bindLowerCapsules[c].Kind != 1) continue;
                        if (n == 0) thighL = bindLowerCapsules[c].A; else thighR = bindLowerCapsules[c].A;
                        n++;
                    }
                }
                if (n >= 2)
                {
                    Vector3 up = bindUp.sqrMagnitude > 0.04f ? bindUp.normalized : Vector3.up;
                    Vector3 tf = Vector3.Cross(up, thighL - thighR);
                    if (tf.sqrMagnitude > 1e-6f) f = tf;
                }
            }
            f.y = 0f;
            if (f.sqrMagnitude < 1e-6f) return false;
            forward = f.normalized;
            return true;
        }

        /// <summary>v22.6: classify a skirt joint at bind as front / side / back by the horizontal outward direction
        /// from the pelvis centre to the joint's bind tail: within +-60 deg of anatomical forward = front, within
        /// +-60 deg of backward = back, otherwise side. Pure bind-pose geometry (no per-character hardcoding).</summary>
        private static int ClassifySkirtPanel(
            Vector3 tailWorld,
            List<TaperedCapsule> bindLowerCapsules,
            List<TaperedCapsule> bindUpperCapsules,
            Transform headBone,
            Vector3 bindUp,
            Vector3 bindFwd)
        {
            Vector3 pelvisCenter, forward;
            if (!TryGetBindPanelFrame(bindLowerCapsules, bindUpperCapsules, headBone, bindUp, bindFwd, out pelvisCenter, out forward))
                return PanelNone;
            Vector3 outward = tailWorld - pelvisCenter;
            outward.y = 0f;
            if (outward.sqrMagnitude < 1e-8f) return PanelNone;
            float cos = Vector3.Dot(outward.normalized, forward);
            if (cos >= SkirtFrontPanelCos) return PanelSkirtFront;
            if (cos <= -SkirtFrontPanelCos) return PanelSkirtBack;
            return PanelSkirtSide;
        }

        /// <summary>v22.6: "飘袖" recognition from EXISTING manifest/bone naming + bind geometry: group sleeve*, or a
        /// bone/ancestor name carrying sleeve/cuff/sode/袖, or a ribbon/cloth chain hanging from an arm bone
        /// (UpperArm/ForeArm/ArmTwist/UpArm/ForeTwist/LowerArm - WuWa arm-attached Bone_Piao*), or a bind tail on a
        /// Kind==4 arm capsule. Only called for ribbon/cloth/sleeve groups (hair/tail/skirt are never sleeves).</summary>
        private static bool IsSleeveLike(Transform bone, string panelGroup, Vector3 tailWorld, List<TaperedCapsule> bindUpperCapsules)
        {
            if (panelGroup == "sleeve" || panelGroup == "sleeves") return true;
            Transform t = bone;
            bool armAncestor = false;
            for (int depth = 0; t != null && depth < 12; depth++, t = t.parent)
            {
                string n = t.name.ToLowerInvariant();
                if (n.IndexOf("sleeve", StringComparison.Ordinal) >= 0 ||
                    n.IndexOf("cuff", StringComparison.Ordinal) >= 0 ||
                    n.IndexOf("sode", StringComparison.Ordinal) >= 0 ||
                    n.IndexOf("袖", StringComparison.Ordinal) >= 0)
                    return true;
                if (n.IndexOf("upperarm", StringComparison.Ordinal) >= 0 ||
                    n.IndexOf("forearm", StringComparison.Ordinal) >= 0 ||
                    n.IndexOf("armtwist", StringComparison.Ordinal) >= 0 ||
                    n.IndexOf("uparm", StringComparison.Ordinal) >= 0 ||
                    n.IndexOf("foretwist", StringComparison.Ordinal) >= 0 ||
                    n.IndexOf("lowerarm", StringComparison.Ordinal) >= 0)
                    armAncestor = true;
            }
            if (armAncestor) return true;
            if (bindUpperCapsules != null)
            {
                for (int c = 0; c < bindUpperCapsules.Count; c++)
                {
                    TaperedCapsule cap = bindUpperCapsules[c];
                    if (cap.Kind != 4) continue;
                    if (CapsuleSurfaceGap(tailWorld, cap) <= 0.035f) return true;
                }
            }
            return false;
        }

        // ---------------------------------------------------------------- v22.6 manifest tuning (raw JSON)
        private static List<ChainTuning> LoadChainTunings(PetManifest manifest, List<PetManifest.SpringChainRule> rules)
        {
            var result = new List<ChainTuning>(rules.Count);
            for (int i = 0; i < rules.Count; i++) result.Add(new ChainTuning());
            if (manifest == null || rules.Count == 0) return result;

            string path = manifest.SourcePath;
            if (string.IsNullOrEmpty(path)) return result;
            List<object> rawChains = null;
            try
            {
                if (System.IO.File.Exists(path))
                {
                    object rootObj = MiniJson.Parse(System.IO.File.ReadAllText(path, System.Text.Encoding.UTF8));
                    var rootMap = rootObj as Dictionary<string, object>;
                    object pv; var physics = rootMap != null && rootMap.TryGetValue("physics", out pv) ? pv as Dictionary<string, object> : null;
                    object scv; if (physics != null && physics.TryGetValue("springChains", out scv)) rawChains = scv as List<object>;
                }
            }
            catch (Exception ex)
            {
                try { Debug.LogWarning("[SpringBoneRigBuilder] v22.6 springChain tuning read failed (" + ex.Message + "); auto defaults used"); }
                catch (Exception) { } // logging must never break physics
            }
            if (rawChains != null)
            {
                for (int i = 0; i < rules.Count; i++)
                {
                    PetManifest.SpringChainRule rule = rules[i];
                    if (rule == null) continue;
                    Dictionary<string, object> raw = null;
                    if (i < rawChains.Count) raw = rawChains[i] as Dictionary<string, object>;
                    if (raw != null)
                    {
                        object rp; string rps = raw.TryGetValue("rootPattern", out rp) ? rp as string : null;
                        if (!string.Equals(rps, rule.rootPattern, StringComparison.Ordinal))
                        {
                            raw = null; // raw order differs from the parsed list: look the rule up by rootPattern
                            for (int k = 0; k < rawChains.Count; k++)
                            {
                                var cand = rawChains[k] as Dictionary<string, object>;
                                if (cand == null) continue;
                                object cp; string cps = cand.TryGetValue("rootPattern", out cp) ? cp as string : null;
                                if (string.Equals(cps, rule.rootPattern, StringComparison.Ordinal)) { raw = cand; break; }
                            }
                        }
                    }
                    if (raw != null) ApplyRawTuning(raw, result[i]);
                }
            }
            MergeReflectionTunings(rules, result);
            return result;
        }

        private static void ApplyRawTuning(Dictionary<string, object> raw, ChainTuning t)
        {
            if (raw == null || t == null) return;
            object v; double d;
            if (raw.TryGetValue("limitAngleDeg", out v) && TryToDouble(v, out d) && d >= 0.0)
                t.LimitAngleDeg = Mathf.Clamp((float)d, 0f, 180f);
            if (raw.TryGetValue("antiFlip", out v) && v is bool) { t.HasAntiFlip = true; t.AntiFlip = (bool)v; }
            if (raw.TryGetValue("antiFlipMaxUpDeg", out v) && TryToDouble(v, out d))
                t.AntiFlipMaxUpDeg = Mathf.Clamp((float)d, 0f, 45f);
            if (raw.TryGetValue("antiFlipSlackDeg", out v) && TryToDouble(v, out d))
                t.AntiFlipSlackDeg = Mathf.Clamp((float)d, 0f, 45f);
            if (raw.TryGetValue("headAnchor", out v) && v is bool) { t.HasHeadAnchor = true; t.HeadAnchor = (bool)v; }
        }

        /// <summary>v22.6: optional compatibility path if the Lead applies the proposed PetManifest.SpringChainRule
        /// additions (limitAngleDeg / hasAntiFlip+antiFlip / hasHeadAnchor+headAnchor / antiFlipMaxUpDeg /
        /// antiFlipSlackDeg). Raw-JSON tuning above is authoritative; reflection only fills fields still absent.</summary>
        private static void MergeReflectionTunings(List<PetManifest.SpringChainRule> rules, List<ChainTuning> tuning)
        {
            if (rules == null || tuning == null) return;
            for (int i = 0; i < rules.Count && i < tuning.Count; i++)
            {
                object rule = rules[i];
                if (rule == null) continue;
                ChainTuning t = tuning[i];
                try
                {
                    Type ty = rule.GetType();
                    FieldInfo fLimit = ty.GetField("limitAngleDeg");
                    if (t.LimitAngleDeg < 0f && fLimit != null && fLimit.FieldType == typeof(float))
                    {
                        float lv = (float)fLimit.GetValue(rule);
                        if (lv >= 0f) t.LimitAngleDeg = Mathf.Clamp(lv, 0f, 180f);
                    }
                    FieldInfo fHasAnti = ty.GetField("hasAntiFlip");
                    FieldInfo fAnti = ty.GetField("antiFlip");
                    if (!t.HasAntiFlip && fHasAnti != null && fHasAnti.FieldType == typeof(bool) &&
                        fAnti != null && fAnti.FieldType == typeof(bool) && (bool)fHasAnti.GetValue(rule))
                    { t.HasAntiFlip = true; t.AntiFlip = (bool)fAnti.GetValue(rule); }
                    FieldInfo fHasAnchor = ty.GetField("hasHeadAnchor");
                    FieldInfo fAnchor = ty.GetField("headAnchor");
                    if (!t.HasHeadAnchor && fHasAnchor != null && fHasAnchor.FieldType == typeof(bool) &&
                        fAnchor != null && fAnchor.FieldType == typeof(bool) && (bool)fHasAnchor.GetValue(rule))
                    { t.HasHeadAnchor = true; t.HeadAnchor = (bool)fAnchor.GetValue(rule); }
                    FieldInfo fMax = ty.GetField("antiFlipMaxUpDeg");
                    if (fMax != null && fMax.FieldType == typeof(float))
                    {
                        float mv = (float)fMax.GetValue(rule);
                        if (mv > 0f) t.AntiFlipMaxUpDeg = Mathf.Clamp(mv, 0f, 45f);
                    }
                    FieldInfo fSlack = ty.GetField("antiFlipSlackDeg");
                    if (fSlack != null && fSlack.FieldType == typeof(float))
                    {
                        float sv = (float)fSlack.GetValue(rule);
                        if (sv > 0f) t.AntiFlipSlackDeg = Mathf.Clamp(sv, 0f, 45f);
                    }
                }
                catch (Exception) { }
            }
        }

        private static bool TryToDouble(object v, out double d)
        {
            if (v is double) { d = (double)v; return true; }
            if (v is float) { d = (float)v; return true; }
            if (v is int) { d = (int)v; return true; }
            if (v is long) { d = (long)v; return true; }
            if (v is string) return double.TryParse((string)v, NumberStyles.Float, CultureInfo.InvariantCulture, out d);
            d = 0.0;
            return false;
        }

        /// <summary>Tiny JSON reader for the v22.6 optional springChains[] tuning keys (the manifest is read from
        /// manifest.SourcePath; PetManifest's JsonParser is private and its SpringChainRule does not carry the keys).
        /// Returns Dictionary&lt;string,object&gt; / List&lt;object&gt; / string / double / bool / null. Malformed JSON
        /// throws; LoadChainTunings catches and falls back to the automatic defaults.</summary>
        private sealed class MiniJson
        {
            private readonly string _s;
            private int _i;
            private MiniJson(string s) { _s = s ?? string.Empty; }
            public static object Parse(string text)
            {
                var p = new MiniJson(text);
                p.SkipWs();
                return p.ReadValue(0);
            }
            private void SkipWs()
            {
                while (_i < _s.Length)
                {
                    char c = _s[_i];
                    if (c == ' ' || c == '\t' || c == '\n' || c == '\r' || c == '\uFEFF') { _i++; continue; }
                    break;
                }
            }
            private object ReadValue(int depth)
            {
                SkipWs();
                if (_i >= _s.Length) throw new FormatException("unexpected end of JSON");
                char c = _s[_i];
                if (c == '{') return ReadObject(depth + 1);
                if (c == '[') return ReadArray(depth + 1);
                if (c == '"') return ReadString();
                if (c == 't') { Expect("true"); return true; }
                if (c == 'f') { Expect("false"); return false; }
                if (c == 'n') { Expect("null"); return null; }
                return ReadNumber();
            }
            private void Expect(string lit)
            {
                if (_i + lit.Length > _s.Length || string.CompareOrdinal(_s, _i, lit, 0, lit.Length) != 0)
                    throw new FormatException("bad JSON literal");
                _i += lit.Length;
            }
            private Dictionary<string, object> ReadObject(int depth)
            {
                if (depth > 96) throw new FormatException("JSON nesting too deep");
                var d = new Dictionary<string, object>(StringComparer.Ordinal);
                _i++;
                SkipWs();
                if (_i < _s.Length && _s[_i] == '}') { _i++; return d; }
                while (true)
                {
                    SkipWs();
                    if (_i >= _s.Length || _s[_i] != '"') throw new FormatException("expected object key");
                    string k = ReadString();
                    SkipWs();
                    if (_i >= _s.Length || _s[_i] != ':') throw new FormatException("expected ':'");
                    _i++;
                    d[k] = ReadValue(depth + 1);
                    SkipWs();
                    if (_i >= _s.Length) throw new FormatException("unterminated object");
                    if (_s[_i] == ',') { _i++; continue; }
                    if (_s[_i] == '}') { _i++; return d; }
                    throw new FormatException("expected ',' or '}'");
                }
            }
            private List<object> ReadArray(int depth)
            {
                if (depth > 96) throw new FormatException("JSON nesting too deep");
                var a = new List<object>();
                _i++;
                SkipWs();
                if (_i < _s.Length && _s[_i] == ']') { _i++; return a; }
                while (true)
                {
                    a.Add(ReadValue(depth + 1));
                    SkipWs();
                    if (_i >= _s.Length) throw new FormatException("unterminated array");
                    if (_s[_i] == ',') { _i++; continue; }
                    if (_s[_i] == ']') { _i++; return a; }
                    throw new FormatException("expected ',' or ']'");
                }
            }
            private string ReadString()
            {
                var sb = new System.Text.StringBuilder();
                _i++;
                while (_i < _s.Length)
                {
                    char c = _s[_i++];
                    if (c == '"') return sb.ToString();
                    if (c != '\\') { sb.Append(c); continue; }
                    if (_i >= _s.Length) throw new FormatException("unterminated escape");
                    char e = _s[_i++];
                    switch (e)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (_i + 4 > _s.Length) throw new FormatException("bad \\u escape");
                            sb.Append((char)int.Parse(_s.Substring(_i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                            _i += 4;
                            break;
                        default: throw new FormatException("bad escape");
                    }
                }
                throw new FormatException("unterminated string");
            }
            private object ReadNumber()
            {
                int start = _i;
                while (_i < _s.Length)
                {
                    char c = _s[_i];
                    if ((c >= '0' && c <= '9') || c == '-' || c == '+' || c == '.' || c == 'e' || c == 'E') { _i++; continue; }
                    break;
                }
                if (_i == start) throw new FormatException("bad JSON value");
                return double.Parse(_s.Substring(start, _i - start), NumberStyles.Float, CultureInfo.InvariantCulture);
            }
        }

        private static bool IsFinite(Vector3 v)
        {
            return !(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z) ||
                     float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z));
        }

        public void Clear()
        {
            _joints.Clear();
            _springBones.Clear();
            _claimSkippedBones.Clear();
            _jointByBone.Clear();
            _stableAim = false;
            StableAimJointCount = 0;
            SnowbreakFrontBangJointCount = 0;
            ZzzFrontBangJointCount = 0;
            _stepStamp = 0;
            ChainCount = 0;
            OverlapCount = 0;
            ClaimSkipCount = 0;
            R13ClothJointCount = 0;
            HeadAnchoredJointCount = 0;
            ConeLimitJointCount = 0;
            ExplicitConeLimitJointCount = 0;
            ThighBindLockSkippedJointCount = 0;
            AntiFlipJointCount = 0;
            SkirtFrontPanelJointCount = 0;
            SkirtSideBackPanelJointCount = 0;
            SleeveJointCount = 0;
            TunedChainCount = 0;
            _headAnchorActive = false;
            _headAnchorExplicitAllowed = false;
            _autoPanelDefaults = true;
            _r13Active = false;
            _wuwaAntiClipActive = false;
            WuwaAntiClipJointCount = 0;
            _wuwaBindFullCapsules = null;
            _wuwaLiveFullCapsules = null;
            _wuwaPelvis = null;
            _wuwaSpine = null;
            _wuwaHasPelvisAxes = false;
            _wuwaIdleCapBaselineCaptured = false;
            _nextChainId = 0;
            _zzzFrontBangActive = false;
            _gakumasThighBindLockSkip = false;
        }
    }
}
