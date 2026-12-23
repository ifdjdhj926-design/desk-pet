using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;
using DeskPet.Loaders;
using SPCR;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace DeskPet.Physics
{
    /// <summary>
    /// WuWa-only 2D skirt cloth solver powered by SPARK-inc/SPCRJointDynamics (MIT).
    /// <para>
    /// Default skirt physics engine for <c>manifest.game == "wuwa"</c> (non-skirt chains stay on SpringBone).
    /// Two-tier rollback switches:
    /// 1) <c>DESKPET_WUWA_ANTICLIP=0</c> (highest priority): full rollback to v22.11 baseline.
    /// 2) <c>DESKPET_WUWA_PHYSICS_ENGINE=spring</c>: switch back to fix4 1D SpringBone for diagnostics.
    /// Zero instantiation, zero components, zero overhead for all other 6 games.
    /// </para>
    /// </summary>
    public sealed class WuWaSpcrSkirtAdapter : IDisposable
    {
        private const string EngineEnvVar = "DESKPET_WUWA_PHYSICS_ENGINE";
        private const string AntiClipEnvVar = "DESKPET_WUWA_ANTICLIP";

        private readonly GameObject _root;
        private readonly PetManifest _manifest;
        private readonly CapsuleColliderBuilder _colliders;

        private readonly HashSet<Transform> _claimedBones = new HashSet<Transform>();
        private readonly List<SPCRJointDynamicsController> _controllers = new List<SPCRJointDynamicsController>();
        private readonly List<bool> _wasScaleHidden = new List<bool>();
        private readonly List<GameObject> _createdObjects = new List<GameObject>();
        private readonly List<Component> _addedComponents = new List<Component>();
        private readonly List<ColliderBinding> _colliderBindings = new List<ColliderBinding>();
        private readonly List<AuditSegment> _auditSegments = new List<AuditSegment>();
        private readonly Stopwatch _sw = new Stopwatch();

        private GameObject _holderRoot;
        private bool _disposed;
        private bool _built;

        public bool IsActive => _built && !_disposed && _controllers.Count > 0;
        public HashSet<Transform> ClaimedBones => _claimedBones;
        public int ControllerCount => _controllers.Count;
        public int ChainCount { get; private set; }
        public int ClosedLoopPanelCount { get; private set; }
        public string PanelTopologySummary { get; private set; } = "";
        public int PointCount { get; private set; }
        public int SurfaceFaceCount { get; private set; }
        public int ColliderCount => _colliderBindings.Count;
        public float LastStepMs { get; private set; }

        private sealed class ColliderBinding
        {
            public SPCRJointDynamicsCollider Collider;
            public Transform StartBone;
            public Transform EndBone;
            public float StartT;
            public float EndT;
            public bool IsSphere;
            public float FallbackLength;
            public Vector3 FallbackDir;
        }

        private sealed class AuditSegment
        {
            public Transform Bone;
            public Transform ParentBone;
            public Transform ChildTarget;
            public Vector3 LocalAxis;
            public Quaternion InitialLocalRot;
            public float BoneLength;
            public bool IsFront;
            public int ParentSegIndex;
            public Vector3 PrevLiveDir;
            public bool HasPrevDir;
            public float LastJitterDeg;
        }

        private sealed class SkirtChainInfo
        {
            public Transform Root;
            public List<Transform> MainSpine = new List<Transform>();
            public List<Transform> AllBones = new List<Transform>();
            public SPCRJointDynamicsPoint RootPoint;
            public Vector3 RootBindPos;
            public bool IsFront;
        }

        public static bool IsEngineRequested()
        {
            try
            {
                // Tier-1 highest-priority rollback switch: DESKPET_WUWA_ANTICLIP=0 reverts to v22.11 baseline.
                string antiClip = Environment.GetEnvironmentVariable(AntiClipEnvVar);
                if (!string.IsNullOrEmpty(antiClip))
                {
                    string ac = antiClip.Trim();
                    if (ac == "0" || ac.Equals("false", StringComparison.OrdinalIgnoreCase) || ac.Equals("off", StringComparison.OrdinalIgnoreCase))
                        return false;
                }

                // Tier-2 diagnostic switch: DESKPET_WUWA_PHYSICS_ENGINE=spring reverts skirt solver to fix4 1D SpringBone.
                // Unset / empty / "spcr" / "default" uses SPCRJointDynamics as the default WuWa skirt engine.
                string engine = Environment.GetEnvironmentVariable(EngineEnvVar);
                if (string.IsNullOrEmpty(engine)) return true;
                string eng = engine.Trim();
                if (eng.Length == 0) return true;
                if (eng.Equals("spring", StringComparison.OrdinalIgnoreCase) ||
                    eng.Equals("springbone", StringComparison.OrdinalIgnoreCase) ||
                    eng.Equals("fix4", StringComparison.OrdinalIgnoreCase) ||
                    eng.Equals("legacy", StringComparison.OrdinalIgnoreCase) ||
                    eng.Equals("1d", StringComparison.OrdinalIgnoreCase) ||
                    eng == "0" ||
                    eng.Equals("false", StringComparison.OrdinalIgnoreCase) ||
                    eng.Equals("off", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
                return true;
            }
            catch
            {
                return true;
            }
        }

        public static bool IsEnabledForManifest(PetManifest manifest)
        {
            if (manifest == null) return false;
            if (!string.Equals(manifest.game, "wuwa", StringComparison.OrdinalIgnoreCase)) return false;
            return IsEngineRequested();
        }

        public WuWaSpcrSkirtAdapter(GameObject root, PetManifest manifest, CapsuleColliderBuilder colliders)
        {
            _root = root;
            _manifest = manifest;
            _colliders = colliders;
        }

        public bool Build(HashSet<Transform> existingClaimedBones)
        {
            if (_disposed || _root == null || _manifest == null || _colliders == null) return false;

            // 1. Discover skirt chain roots from manifest.physics.springChains (group == "skirt").
            List<Transform> rootTransforms = DiscoverSkirtRoots(existingClaimedBones);
            if (rootTransforms.Count == 0)
            {
                Debug.Log("[WuWaSpcrSkirtAdapter] No skirt root chains found; falling back to default rig.");
                return false;
            }

            // Determine character bind-pose forward & pelvis center for panel orientation & audit classification.
            Transform pelvis = _colliders.Pelvis != null ? _colliders.Pelvis : _root.transform;
            Vector3 pelvisPos = pelvis.position;
            Vector3 charUp = Vector3.up;
            if (_colliders.Head != null && (_colliders.Head.position - pelvisPos).sqrMagnitude > 0.04f)
                charUp = (_colliders.Head.position - pelvisPos).normalized;
            Vector3 charFwd = _root.transform.forward;
            if (_colliders.UpperArmL != null && _colliders.UpperArmR != null)
            {
                Vector3 f = Vector3.Cross(charUp, _colliders.UpperArmL.position - _colliders.UpperArmR.position);
                if (f.sqrMagnitude > 1e-6f) charFwd = f.normalized;
            }
            else if (_colliders.ThighL != null && _colliders.ThighR != null)
            {
                Vector3 f = Vector3.Cross(charUp, _colliders.ThighL.position - _colliders.ThighR.position);
                if (f.sqrMagnitude > 1e-6f) charFwd = f.normalized;
            }
            Vector3 charFwdFlat = new Vector3(charFwd.x, 0f, charFwd.z);
            if (charFwdFlat.sqrMagnitude < 1e-6f) charFwdFlat = Vector3.forward;
            charFwdFlat.Normalize();

            // 2. Build chain structures & attach SPCRJointDynamicsPoint components (plus virtual hem tips).
            var chains = new List<SkirtChainInfo>(rootTransforms.Count);
            var boneToChainIdx = new Dictionary<Transform, int>();
            for (int i = 0; i < rootTransforms.Count; i++)
            {
                SkirtChainInfo info = BuildChainPoints(rootTransforms[i], pelvisPos, charFwdFlat);
                if (info == null || info.MainSpine.Count < 2) continue;
                int cIdx = chains.Count;
                chains.Add(info);
                for (int b = 0; b < info.AllBones.Count; b++)
                {
                    Transform bt = info.AllBones[b];
                    _claimedBones.Add(bt);
                    boneToChainIdx[bt] = cIdx;
                }
            }

            if (chains.Count == 0) return false;

            // 3. Build shared-triangle adjacency graph directly from SkinnedMeshRenderers to separate independent
            //    garment panels (e.g. wuwa_1311 front apron vs side+back wrap) and auto-close ring skirts (wuwa_1508).
            List<PanelSpec> panels = BuildClothPanelsFromMesh(chains, boneToChainIdx, pelvisPos);

            // 4. Create holder object & lower-body SPCRJointDynamicsCollider set (Pelvis + Abdomen + Split Thighs/Knees + Calves).
            _holderRoot = new GameObject("__WuWaSpcrSkirtRig");
            _holderRoot.hideFlags = HideFlags.DontSave;
            _holderRoot.transform.SetParent(_root.transform, false);
            _createdObjects.Add(_holderRoot);

            BuildLowerBodyColliders();
            SPCRJointDynamicsCollider[] colliderArray = new SPCRJointDynamicsCollider[_colliderBindings.Count];
            for (int i = 0; i < _colliderBindings.Count; i++)
                colliderArray[i] = _colliderBindings[i].Collider;

            // 5. Instantiate one SPCRJointDynamicsController per connected cloth panel / ring.
            int totalPoints = 0;
            int totalFaces = 0;
            int closedLoops = 0;
            var topoParts = new List<string>(panels.Count);
            float initPelvisY = pelvis.position.y;
            for (int p = 0; p < panels.Count; p++)
            {
                PanelSpec spec = panels[p];
                if (spec.IsClosedLoop) closedLoops++;
                topoParts.Add((spec.IsClosedLoop ? "ring:" : "strip:") + spec.ChainIndices.Count);
                var ctrlGo = new GameObject($"SPCR_Panel_{p}_{(spec.IsClosedLoop ? "Ring" : "Strip")}");
                ctrlGo.SetActive(false);
                ctrlGo.hideFlags = HideFlags.DontSave;
                ctrlGo.transform.SetParent(_holderRoot.transform, false);
                _createdObjects.Add(ctrlGo);

                SPCRJointDynamicsController ctrl = ctrlGo.AddComponent<SPCRJointDynamicsController>();
                ctrl._ManualStepMode = true;
                ctrl.Name = ctrlGo.name;
                ctrl._RootTransform = ResolvePanelRootTransform(spec, chains, pelvis);

                var rootPts = new SPCRJointDynamicsPoint[spec.ChainIndices.Count];
                for (int ci = 0; ci < spec.ChainIndices.Count; ci++)
                    rootPts[ci] = chains[spec.ChainIndices[ci]].RootPoint;

                ctrl._RootPointTbl = rootPts;
                ctrl._ColliderTbl = colliderArray;
                ctrl._PointGrabberTbl = Array.Empty<SPCRJointDynamicsPointGrabber>();
                ctrl._PlaneLimitterTbl = Array.Empty<Transform>();

                // Universal 2D cloth parameters (NO per-action or per-character branching).
                ctrl._IsLoopRootPoints = spec.IsClosedLoop;
                ctrl._IsComputeStructuralVertical = true;
                ctrl._IsComputeStructuralHorizontal = spec.ChainIndices.Count >= 2;
                ctrl._IsComputeShear = spec.ChainIndices.Count >= 2;
                ctrl._IsComputeBendingVertical = true;
                ctrl._IsComputeBendingHorizontal = spec.ChainIndices.Count >= 3;

                ctrl._IsEnableSurfaceCollision = spec.ChainIndices.Count >= 2;
                ctrl._IsCollideStructuralVertical = true;
                ctrl._IsCollideStructuralHorizontal = true;
                ctrl._IsCollideShear = true;

                // 6 sub-interpolation steps + 4 constraint relaxation passes for tight collision & anti-tunnelling.
                ctrl._SubSteps = 6;
                ctrl._Relaxation = 4;
                ctrl._StabilizationFrameRate = 60;
                ctrl._BlendRatio = 0.0f;
                // Generic root inertia limits: natural sway on normal motion, smooth carry on high-speed turns/dashes.
                ctrl._RootSlideLimit = 0.45f;
                ctrl._RootRotateLimit = 90.0f;
                ctrl._Gravity = new Vector3(0.0f, -9.81f, 0.0f);
                ctrl._WindForce = Vector3.zero;
                ctrl._IsFakeWave = false;

                // Generic post-collision anti-lift / anti-kink / teleport inertia protection (0 action/character hardcoding).
                ctrl._AntiLiftConfig = new SPCRJointDynamicsJob.AntiLiftConfig
                {
                    Enabled = true,
                    PelvisY = initPelvisY,
                    MaxAbovePelvisM = 0.165f,
                    RestHeightSlackM = 0.0f,
                    MaxUpwardDeg = 18.0f,
                    RestUpSlackDeg = 0.0f,
                    MaxKinkDeg = 50.0f,
                    MaxPointSpeed = 2.5f,
                    TeleportSlideM = 0.30f,
                    TeleportRotateDeg = 50.0f,
                };

                // Curves (evaluated by normalized chain depth 0..1):
                // - Resistance: crisp damping so cloth settles rapidly without high-frequency whip or jitter.
                // - Hardness: crisp near waist for clean Idle silhouette & <=0.6s Post-Idle recovery, soft at hem to drape over legs.
                ctrl._MassScaleCurve = new AnimationCurve(new Keyframe(0.0f, 1.0f), new Keyframe(1.0f, 1.0f));
                ctrl._GravityScaleCurve = new AnimationCurve(new Keyframe(0.0f, 0.55f), new Keyframe(1.0f, 1.15f));
                ctrl._ResistanceCurve = new AnimationCurve(new Keyframe(0.0f, 18.0f), new Keyframe(1.0f, 22.0f));
                ctrl._HardnessCurve = new AnimationCurve(
                    new Keyframe(0.0f, 12.0f),
                    new Keyframe(0.35f, 7.0f),
                    new Keyframe(0.75f, 3.5f),
                    new Keyframe(1.0f, 2.2f));
                ctrl._FrictionCurve = new AnimationCurve(new Keyframe(0.0f, 0.55f), new Keyframe(1.0f, 0.65f));
                ctrl._SliderJointLengthCurve = new AnimationCurve(new Keyframe(0.0f, 0.0f), new Keyframe(1.0f, 0.0f));

                // Structural & shear/bending stiffness (uniform 2D cloth web).
                ctrl._IsAllStructuralShrinkVertical = false;
                ctrl._IsAllStructuralStretchVertical = false;
                ctrl._IsAllStructuralShrinkHorizontal = false;
                ctrl._IsAllStructuralStretchHorizontal = false;
                ctrl._IsAllShearShrink = false;
                ctrl._IsAllShearStretch = false;
                ctrl._IsAllBendingShrinkVertical = false;
                ctrl._IsAllBendingStretchVertical = false;
                ctrl._IsAllBendingShrinkHorizontal = false;
                ctrl._IsAllBendingStretchHorizontal = false;

                ctrl._StructuralShrinkVertical = 1.0f;
                ctrl._StructuralStretchVertical = 1.0f;
                ctrl._StructuralShrinkHorizontal = 0.85f;
                ctrl._StructuralStretchHorizontal = 0.90f;
                ctrl._ShearShrink = 0.60f;
                ctrl._ShearStretch = 0.65f;
                ctrl._BendingShrinkVertical = 0.40f;
                ctrl._BendingStretchVertical = 0.40f;
                ctrl._BendingShrinkHorizontal = 0.30f;
                ctrl._BendingStretchHorizontal = 0.30f;

                // Native SPCR inter-segment angle lock (applied before final collision pass) curbs extreme >48deg kinks.
                ctrl._UseLimitAngles = true;
                ctrl._LimitAngle = 48;
                ctrl._LimitFromRoot = false;

                ctrlGo.SetActive(true);
                ctrl.UpdateJointConnection();
                ctrl.ManualInitialize();

                _controllers.Add(ctrl);
                _wasScaleHidden.Add(false);
                totalPoints += ctrl.PointTbl != null ? ctrl.PointTbl.Length : 0;
                totalFaces += ctrl.SurfaceFacePoints != null ? ctrl.SurfaceFacePoints.Length : 0;
            }

            ChainCount = chains.Count;
            ClosedLoopPanelCount = closedLoops;
            PanelTopologySummary = topoParts.Count > 0 ? string.Join(",", topoParts) : "";
            PointCount = totalPoints;
            SurfaceFaceCount = totalFaces;

            // 6. Build audit segment list (exact same geometry definitions as SpringBoneRigBuilder).
            BuildAuditSegments(chains);

            _built = true;
            Debug.Log($"[WuWaSpcrSkirtAdapter] Built SPCR skirt rig for '{_manifest.id}': " +
                      $"panels={_controllers.Count} ({PanelTopologySummary}) chains={ChainCount} points={PointCount} " +
                      $"surfaceFaces={SurfaceFaceCount} colliders={ColliderCount} claimedBones={_claimedBones.Count}");
            return true;
        }

        private List<Transform> DiscoverSkirtRoots(HashSet<Transform> existingClaimedBones)
        {
            var matched = new HashSet<Transform>();
            var orderedMatched = new List<Transform>();

            List<PetManifest.SpringChainRule> rules = _manifest?.physics?.springChains;
            if (rules == null || rules.Count == 0) return orderedMatched;

            var regexes = new List<Regex>();
            for (int i = 0; i < rules.Count; i++)
            {
                PetManifest.SpringChainRule r = rules[i];
                if (r == null || string.IsNullOrEmpty(r.rootPattern)) continue;
                if (!string.Equals(r.group, "skirt", StringComparison.OrdinalIgnoreCase)) continue;
                try { regexes.Add(new Regex(r.rootPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)); }
                catch (ArgumentException) { }
            }
            if (regexes.Count == 0) return orderedMatched;

            Transform[] all = _root.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < all.Length; i++)
            {
                Transform t = all[i];
                if (t == null || t.parent == null) continue;
                if (t.GetComponent<Renderer>() != null) continue;
                if (t.name.IndexOf("tail", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                if (existingClaimedBones != null && IsInSet(t, existingClaimedBones)) continue;

                bool hit = false;
                for (int r = 0; r < regexes.Count; r++)
                {
                    if (regexes[r].IsMatch(t.name)) { hit = true; break; }
                }
                if (hit && matched.Add(t))
                {
                    orderedMatched.Add(t);
                }
            }

            // Keep only top-level skirt chain roots (no ancestor in matched, avoiding double-registration across gaps).
            var roots = new List<Transform>();
            for (int i = 0; i < orderedMatched.Count; i++)
            {
                Transform t = orderedMatched[i];
                if (!IsInSet(t.parent, matched))
                {
                    roots.Add(t);
                }
            }
            return roots;
        }

        private SkirtChainInfo BuildChainPoints(Transform rootBone, Vector3 pelvisPos, Vector3 charFwdFlat)
        {
            if (rootBone == null) return null;

            var info = new SkirtChainInfo
            {
                Root = rootBone,
                RootBindPos = rootBone.position,
            };

            // Classify front panel by bind-pose horizontal vector from pelvis (same criterion as SpringBoneRigBuilder).
            Vector3 fromPelvis = rootBone.position - pelvisPos;
            Vector3 fromPelvisFlat = new Vector3(fromPelvis.x, 0f, fromPelvis.z);
            if (fromPelvisFlat.sqrMagnitude > 1e-6f)
            {
                float fwdDot = Vector3.Dot(fromPelvisFlat.normalized, charFwdFlat);
                info.IsFront = fwdDot >= 0.35f;
            }

            // Walk main spine (prefer collinear continuation at branch points; ignore tiny <2.5cm decorative leaves).
            Transform cur = rootBone;
            Vector3 prevDir = Vector3.down;
            bool hasPrevDir = false;
            int guard = 0;
            while (cur != null && guard++ < 64)
            {
                info.MainSpine.Add(cur);
                Transform next = PickDominantChild(cur, hasPrevDir ? prevDir : Vector3.down, hasPrevDir);
                if (next == null) break;
                Vector3 d = next.position - cur.position;
                if (d.sqrMagnitude > 1e-6f)
                {
                    prevDir = d.normalized;
                    hasPrevDir = true;
                }
                cur = next;
            }
            if (info.MainSpine.Count < 2) return null;

            // Attach SPCRJointDynamicsPoint along main spine + significant sub-branches (len >= 0.025m).
            var pointByTransform = new Dictionary<Transform, SPCRJointDynamicsPoint>();
            var branchQueue = new Queue<Transform>();
            branchQueue.Enqueue(rootBone);

            var mainSet = new HashSet<Transform>(info.MainSpine);
            while (branchQueue.Count > 0)
            {
                Transform b = branchQueue.Dequeue();
                if (b == null || pointByTransform.ContainsKey(b)) continue;

                SPCRJointDynamicsPoint pt = b.gameObject.GetComponent<SPCRJointDynamicsPoint>();
                if (pt == null)
                {
                    pt = b.gameObject.AddComponent<SPCRJointDynamicsPoint>();
                    _addedComponents.Add(pt);
                }

                pt._IsFixed = (b == rootBone);
                pt._Mass = 1.0f;
                pt._PointRadius = 0.005f;
                pt._MovableLimitRadius = -1.0f;
                pt._UseForSurfaceCollision = mainSet.Contains(b);
                pt._ApplyInvertCollision = false;
                pt._ForceChildPoint = null;

                pointByTransform[b] = pt;
                info.AllBones.Add(b);

                // Enqueue children (skip tiny 1cm decorative ornament leaves attached to mid-skirt hubs).
                for (int c = 0; c < b.childCount; c++)
                {
                    Transform ch = b.GetChild(c);
                    if (ch == null || ch.GetComponent<Renderer>() != null) continue;
                    float segLen = Vector3.Distance(b.position, ch.position);
                    if (ch.childCount == 0 && segLen < 0.025f && b.childCount > 1)
                        continue;
                    branchQueue.Enqueue(ch);
                }
            }

            // Wire _ForceChildPoint along the main spine so SPCR aims multi-child hubs cleanly down the spine.
            for (int i = 0; i < info.MainSpine.Count - 1; i++)
            {
                Transform parentT = info.MainSpine[i];
                Transform childT = info.MainSpine[i + 1];
                if (pointByTransform.TryGetValue(parentT, out SPCRJointDynamicsPoint pPt) &&
                    pointByTransform.TryGetValue(childT, out SPCRJointDynamicsPoint cPt))
                {
                    if (parentT.childCount > 1)
                        pPt._ForceChildPoint = cPt;
                }
            }

            // Add a virtual hem-tip point at the end of the main spine so the last real skirt bone also rotates
            // smoothly and participates in Surface Collision all the way to the cloth hem.
            Transform leaf = info.MainSpine[info.MainSpine.Count - 1];
            Transform leafParent = info.MainSpine[info.MainSpine.Count - 2];
            Vector3 segDir = leaf.position - leafParent.position;
            float lastLen = segDir.magnitude;
            if (lastLen > 1e-4f)
            {
                float tipLen = Mathf.Clamp(lastLen * 0.55f, 0.04f, 0.075f);
                var tipGo = new GameObject(leaf.name + "__spcr_tip");
                tipGo.hideFlags = HideFlags.DontSave;
                tipGo.transform.SetParent(leaf, true);
                tipGo.transform.position = leaf.position + (segDir / lastLen) * tipLen;
                tipGo.transform.rotation = leaf.rotation;
                tipGo.transform.localScale = Vector3.one;
                _createdObjects.Add(tipGo);

                SPCRJointDynamicsPoint tipPt = tipGo.AddComponent<SPCRJointDynamicsPoint>();
                tipPt._IsFixed = false;
                tipPt._Mass = 1.0f;
                tipPt._PointRadius = 0.005f;
                tipPt._MovableLimitRadius = -1.0f;
                tipPt._UseForSurfaceCollision = true;
                tipPt._ApplyInvertCollision = false;

                if (pointByTransform.TryGetValue(leaf, out SPCRJointDynamicsPoint leafPt))
                    leafPt._ForceChildPoint = tipPt;
            }

            info.RootPoint = pointByTransform[rootBone];
            return info;
        }

        private static Transform PickDominantChild(Transform bone, Vector3 parentDir, bool hasParentDir)
        {
            if (bone == null || bone.childCount == 0) return null;
            if (bone.childCount == 1)
            {
                Transform c0 = bone.GetChild(0);
                return (c0 != null && c0.GetComponent<Renderer>() == null) ? c0 : null;
            }

            Transform best = null;
            float bestScore = float.MinValue;
            for (int i = 0; i < bone.childCount; i++)
            {
                Transform c = bone.GetChild(i);
                if (c == null || c.GetComponent<Renderer>() != null) continue;
                Vector3 delta = c.position - bone.position;
                float len = delta.magnitude;
                if (len < 0.015f && c.childCount == 0) continue; // skip tiny decorative ornament leaves
                int d = MeasureMaxDepth(c, 0);
                float align = (hasParentDir && len > 1e-5f) ? Vector3.Dot(delta / len, parentDir) : (len > 1e-5f ? Vector3.Dot(delta / len, Vector3.down) : 0f);
                // Strongly prefer collinear continuation along the existing skirt spine over 85-deg side flaps.
                float score = align * 4.0f + Mathf.Clamp(len * 6.0f, 0f, 1.5f) + Mathf.Min(d, 4) * 0.25f;
                if (score > bestScore)
                {
                    bestScore = score;
                    best = c;
                }
            }
            return best;
        }

        private static int MeasureMaxDepth(Transform t, int guard)
        {
            if (t == null || guard > 32) return 0;
            int best = 0;
            for (int i = 0; i < t.childCount; i++)
            {
                Transform c = t.GetChild(i);
                if (c == null || c.GetComponent<Renderer>() != null) continue;
                int d = 1 + MeasureMaxDepth(c, guard + 1);
                if (d > best) best = d;
            }
            return best;
        }

        private sealed class PanelSpec
        {
            public List<int> ChainIndices = new List<int>();
            public bool IsClosedLoop;
        }

        private List<PanelSpec> BuildClothPanelsFromMesh(
            List<SkirtChainInfo> chains,
            Dictionary<Transform, int> boneToChainIdx,
            Vector3 pelvisPos)
        {
            int n = chains.Count;
            int[,] sharedTris = new int[n, n];

            // Count skinned mesh triangles connecting distinct skirt chains.
            SkinnedMeshRenderer[] smrs = _root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            for (int si = 0; si < smrs.Length; si++)
            {
                SkinnedMeshRenderer smr = smrs[si];
                if (smr == null || !smr.enabled || smr.sharedMesh == null || smr.bones == null || smr.bones.Length == 0)
                    continue;
                Transform[] bones = smr.bones;
                int[] boneChain = new int[bones.Length];
                bool anySkirt = false;
                for (int bi = 0; bi < bones.Length; bi++)
                {
                    if (bones[bi] != null && boneToChainIdx.TryGetValue(bones[bi], out int cIdx))
                    {
                        boneChain[bi] = cIdx;
                        anySkirt = true;
                    }
                    else
                    {
                        boneChain[bi] = -1;
                    }
                }
                if (!anySkirt) continue;

                Mesh mesh = smr.sharedMesh;
                int vCount = mesh.vertexCount;
                var bonesPerVert = mesh.GetBonesPerVertex();
                if (bonesPerVert.Length != vCount) continue;
                var allWeights = mesh.GetAllBoneWeights();

                int[] vertChain = new int[vCount];
                int cursor = 0;
                for (int vi = 0; vi < vCount; vi++)
                {
                    int nw = bonesPerVert[vi];
                    int bestC = -1;
                    float bestW = 0.25f;
                    for (int wi = 0; wi < nw; wi++)
                    {
                        BoneWeight1 bw = allWeights[cursor++];
                        if ((uint)bw.boneIndex >= (uint)boneChain.Length) continue;
                        int ci = boneChain[bw.boneIndex];
                        if (ci >= 0 && bw.weight > bestW)
                        {
                            bestW = bw.weight;
                            bestC = ci;
                        }
                    }
                    vertChain[vi] = bestC;
                }

                int[] tris = mesh.triangles;
                for (int ti = 0; ti + 2 < tris.Length; ti += 3)
                {
                    int c0 = vertChain[tris[ti]];
                    int c1 = vertChain[tris[ti + 1]];
                    int c2 = vertChain[tris[ti + 2]];
                    AddTriPair(sharedTris, c0, c1);
                    AddTriPair(sharedTris, c1, c2);
                    AddTriPair(sharedTris, c2, c0);
                }
            }

            // Build top-2 symmetric adjacency graph (each cloth chain connects to at most 2 lateral neighbors).
            const int minSharedTris = 4;
            var adj = new List<int>[n];
            for (int i = 0; i < n; i++) adj[i] = new List<int>(2);

            var allEdges = new List<(int a, int b, int tris, float dist)>();
            for (int i = 0; i < n; i++)
            {
                for (int j = i + 1; j < n; j++)
                {
                    int cnt = sharedTris[i, j];
                    if (cnt >= minSharedTris)
                    {
                        float d = Vector3.Distance(chains[i].RootBindPos, chains[j].RootBindPos);
                        allEdges.Add((i, j, cnt, d));
                    }
                }
            }
            allEdges.Sort((x, y) =>
            {
                int c = y.tris.CompareTo(x.tris);
                return c != 0 ? c : x.dist.CompareTo(y.dist);
            });

            for (int e = 0; e < allEdges.Count; e++)
            {
                var edge = allEdges[e];
                if (adj[edge.a].Count < 2 && adj[edge.b].Count < 2)
                {
                    adj[edge.a].Add(edge.b);
                    adj[edge.b].Add(edge.a);
                }
            }

            // Extract connected components as clean open strips or closed rings.
            var visited = new bool[n];
            var panels = new List<PanelSpec>();
            for (int i = 0; i < n; i++)
            {
                if (visited[i]) continue;
                var comp = new List<int>();
                var q = new Queue<int>();
                q.Enqueue(i);
                visited[i] = true;
                while (q.Count > 0)
                {
                    int u = q.Dequeue();
                    comp.Add(u);
                    for (int k = 0; k < adj[u].Count; k++)
                    {
                        int v = adj[u][k];
                        if (!visited[v])
                        {
                            visited[v] = true;
                            q.Enqueue(v);
                        }
                    }
                }

                bool allDeg2 = comp.Count >= 3;
                int startNode = comp[0];
                for (int k = 0; k < comp.Count; k++)
                {
                    int u = comp[k];
                    if (adj[u].Count != 2) allDeg2 = false;
                    if (adj[u].Count <= 1) startNode = u;
                }

                var ordered = new List<int>(comp.Count);
                var used = new HashSet<int>();
                int curr = startNode;
                int prev = -1;
                while (curr >= 0 && used.Add(curr))
                {
                    ordered.Add(curr);
                    int next = -1;
                    for (int k = 0; k < adj[curr].Count; k++)
                    {
                        int cand = adj[curr][k];
                        if (cand != prev && !used.Contains(cand))
                        {
                            next = cand;
                            break;
                        }
                    }
                    prev = curr;
                    curr = next;
                }

                // Ensure consistent winding around pelvis (counter-clockwise in XZ when viewed from +Y)
                // so SPCR SurfaceFace triangle normals consistently point outward.
                if (ordered.Count >= 2)
                {
                    float signedArea = 0f;
                    int segs = allDeg2 ? ordered.Count : ordered.Count - 1;
                    for (int k = 0; k < segs; k++)
                    {
                        Vector3 pa = chains[ordered[k]].RootBindPos - pelvisPos;
                        Vector3 pb = chains[ordered[(k + 1) % ordered.Count]].RootBindPos - pelvisPos;
                        signedArea += pa.x * pb.z - pb.x * pa.z;
                    }
                    if (signedArea < 0f) ordered.Reverse();
                }

                panels.Add(new PanelSpec { ChainIndices = ordered, IsClosedLoop = allDeg2 });
            }

            return panels;
        }

        private static void AddTriPair(int[,] mat, int a, int b)
        {
            if (a < 0 || b < 0 || a == b) return;
            mat[a, b]++;
            mat[b, a]++;
        }

        private static Transform ResolvePanelRootTransform(PanelSpec spec, List<SkirtChainInfo> chains, Transform fallback)
        {
            if (spec.ChainIndices.Count > 0)
            {
                Transform p = chains[spec.ChainIndices[0]].Root.parent;
                if (p != null) return p;
            }
            return fallback;
        }

        private void BuildLowerBodyColliders()
        {
            // Keep Pelvis/Abdomen tight for distortion-free Idle waist while giving Thigh/Knee/Calf a 3mm cloth buffer
            // (paired with 5mm PointRadius) to clear 85th-percentile real skin surfaces during deep kicks/sits.
            const float clothPad = 0.003f;

            float pelvisR = _colliders.FitPelvisRadius * 0.94f;
            float torsoTopR = _colliders.FitTorsoTopRadius * 0.86f;
            float torsoBotR = _colliders.FitTorsoBotRadius * 0.88f;
            float thTopR = _colliders.FitThighTopRadius + clothPad;
            float thBotR = _colliders.FitThighBotRadius + clothPad;
            float thMidR = Mathf.Lerp(thTopR, thBotR, 0.5f);
            float cfTopR = _colliders.FitCalfTopRadius + clothPad;
            float cfBotR = _colliders.FitCalfBotRadius + clothPad;

            if (_colliders.Pelvis != null)
            {
                AddSphereCollider("SPCR_Col_Pelvis", _colliders.Pelvis, pelvisR);
            }

            if (_colliders.Spine != null && _colliders.Pelvis != null)
            {
                AddCapsuleCollider(
                    "SPCR_Col_Abdomen",
                    _colliders.Spine, _colliders.Pelvis,
                    0.35f, 1.0f,
                    Mathf.Lerp(torsoTopR, torsoBotR, 0.35f), torsoBotR,
                    0.20f, Vector3.down);
            }

            // Split each thigh into Upper Thigh (0..55%) + Lower Thigh/Knee (45..100%) so SPCR's Surface Collision
            // has cap coverage at Hip, Mid-Thigh, AND Knee, plus full-length Calf/Shin capsule.
            AddLegColliders("L", _colliders.ThighL, _colliders.CalfL, _colliders.FootL, thTopR, thMidR, thBotR, cfTopR, cfBotR);
            AddLegColliders("R", _colliders.ThighR, _colliders.CalfR, _colliders.FootR, thTopR, thMidR, thBotR, cfTopR, cfBotR);

            SyncColliders();
        }

        private void AddLegColliders(
            string side, Transform thigh, Transform calf, Transform foot,
            float thTopR, float thMidR, float thBotR, float cfTopR, float cfBotR)
        {
            if (thigh != null)
            {
                AddCapsuleCollider($"SPCR_Col_ThighUpper_{side}", thigh, calf, 0.0f, 0.55f, thTopR, thMidR, 0.38f, Vector3.down);
                AddCapsuleCollider($"SPCR_Col_ThighLowerKnee_{side}", thigh, calf, 0.45f, 1.0f, thMidR, thBotR, 0.38f, Vector3.down);
            }
            if (calf != null)
            {
                AddCapsuleCollider($"SPCR_Col_Calf_{side}", calf, foot, 0.0f, 0.95f, cfTopR, cfBotR, 0.38f, Vector3.down);
            }
        }

        private void AddSphereCollider(string name, Transform bone, float radius)
        {
            var go = new GameObject(name);
            go.hideFlags = HideFlags.DontSave;
            go.transform.SetParent(_holderRoot.transform, false);
            go.transform.position = bone.position;
            go.transform.rotation = bone.rotation;
            _createdObjects.Add(go);

            SPCRJointDynamicsCollider col = go.AddComponent<SPCRJointDynamicsCollider>();
            col._Radius = radius;
            col._RadiusTailScale = 1.0f;
            col._Height = 0.0f;
            col._Friction = 0.35f;
            col._IsInverseCollider = false;
            col._SurfaceColliderForce = SPCRJointDynamicsCollider.ColliderForce.Off;

            _colliderBindings.Add(new ColliderBinding
            {
                Collider = col,
                StartBone = bone,
                EndBone = null,
                IsSphere = true,
            });
        }

        private void AddCapsuleCollider(
            string name, Transform startBone, Transform endBone,
            float startT, float endT, float radiusStart, float radiusEnd,
            float fallbackLength, Vector3 fallbackDir)
        {
            var go = new GameObject(name);
            go.hideFlags = HideFlags.DontSave;
            go.transform.SetParent(_holderRoot.transform, false);
            _createdObjects.Add(go);

            Vector3 a, b;
            ComputeSegmentEndpoints(startBone, endBone, startT, endT, fallbackLength, fallbackDir, out a, out b);
            float height = Mathf.Max(0.01f, Vector3.Distance(a, b));

            SPCRJointDynamicsCollider col = go.AddComponent<SPCRJointDynamicsCollider>();
            col._Radius = Mathf.Max(0.01f, radiusStart);
            col._RadiusTailScale = Mathf.Clamp(radiusEnd / Mathf.Max(0.01f, radiusStart), 0.3f, 2.0f);
            col._Height = height;
            col._Friction = 0.35f;
            col._IsInverseCollider = false;
            col._SurfaceColliderForce = SPCRJointDynamicsCollider.ColliderForce.Off;

            _colliderBindings.Add(new ColliderBinding
            {
                Collider = col,
                StartBone = startBone,
                EndBone = endBone,
                StartT = startT,
                EndT = endT,
                IsSphere = false,
                FallbackLength = fallbackLength,
                FallbackDir = fallbackDir,
            });
        }

        private static void ComputeSegmentEndpoints(
            Transform startBone, Transform endBone, float startT, float endT,
            float fallbackLength, Vector3 fallbackDir, out Vector3 a, out Vector3 b)
        {
            Vector3 p0 = startBone.position;
            Vector3 p1 = endBone != null
                ? endBone.position
                : p0 + startBone.TransformDirection(fallbackDir).normalized * fallbackLength;
            a = Vector3.Lerp(p0, p1, startT);
            b = Vector3.Lerp(p0, p1, endT);
        }

        private void SyncColliders()
        {
            for (int i = 0; i < _colliderBindings.Count; i++)
            {
                ColliderBinding bind = _colliderBindings[i];
                if (bind.Collider == null || bind.StartBone == null) continue;
                Transform t = bind.Collider.transform;
                if (bind.IsSphere)
                {
                    t.position = bind.StartBone.position;
                    t.rotation = bind.StartBone.rotation;
                }
                else
                {
                    Vector3 a, b;
                    ComputeSegmentEndpoints(
                        bind.StartBone, bind.EndBone, bind.StartT, bind.EndT,
                        bind.FallbackLength, bind.FallbackDir, out a, out b);
                    Vector3 dir = b - a;
                    float len = dir.magnitude;
                    t.position = (a + b) * 0.5f;
                    if (len > 1e-5f)
                        t.rotation = Quaternion.FromToRotation(Vector3.up, dir / len);
                }
            }
        }

        public void Step(float deltaTime)
        {
            if (!IsActive) return;

            _sw.Restart();
            // Restore clean local poses before PreSimulation so SPCR reads the exact animated/bind target
            // carried by Bip001Spine and NEVER bakes prior-frame physics deflection into the rest pose.
            for (int i = 0; i < _controllers.Count; i++)
                _controllers[i].ManualRestoreInitialLocalPose();

            SyncColliders();

            float pelvisY = _colliders != null && _colliders.Pelvis != null
                ? _colliders.Pelvis.position.y
                : (_root != null ? _root.transform.position.y : 0.85f);

            Vector3 pelvisScale = _colliders != null && _colliders.Pelvis != null
                ? _colliders.Pelvis.lossyScale
                : Vector3.one;
            float minPelvisScale = Mathf.Min(Mathf.Abs(pelvisScale.x), Mathf.Min(Mathf.Abs(pelvisScale.y), Mathf.Abs(pelvisScale.z)));

            for (int i = 0; i < _controllers.Count; i++)
            {
                SPCRJointDynamicsController ctrl = _controllers[i];
                Vector3 rs = ctrl._RootTransform != null ? ctrl._RootTransform.lossyScale : Vector3.one;
                float minScale = Mathf.Min(minPelvisScale, Mathf.Min(Mathf.Abs(rs.x), Mathf.Min(Mathf.Abs(rs.y), Mathf.Abs(rs.z))));
                if (minScale < 0.05f)
                {
                    // Animation scale-hid the skeleton (e.g. cutscene/transformation): hold clean animated pose & reset inertia.
                    ctrl.ManualResetPose();
                    _wasScaleHidden[i] = true;
                    continue;
                }
                if (_wasScaleHidden[i])
                {
                    // First frame back from scale-hide: cleanly snap SPCR state to live animated pose with zero impulse.
                    ctrl.ManualResetPose();
                    _wasScaleHidden[i] = false;
                }
                ctrl._AntiLiftConfig.PelvisY = pelvisY;
                ctrl.ManualStep(deltaTime);
            }

            UpdateAuditJitter();

            _sw.Stop();
            LastStepMs = (float)_sw.Elapsed.TotalMilliseconds;
        }

        public void ResetState()
        {
            if (!IsActive) return;
            SyncColliders();
            for (int i = 0; i < _controllers.Count; i++)
            {
                _controllers[i].ManualResetPose();
                if (i < _wasScaleHidden.Count) _wasScaleHidden[i] = false;
            }

            for (int i = 0; i < _auditSegments.Count; i++)
            {
                _auditSegments[i].HasPrevDir = false;
                _auditSegments[i].LastJitterDeg = 0f;
            }
        }

        // ----------------------------------------------------------------- QA Audit Metrics (1:1 parity with fix4)

        private void BuildAuditSegments(List<SkirtChainInfo> chains)
        {
            _auditSegments.Clear();
            var segIdxByBone = new Dictionary<Transform, int>();
            for (int c = 0; c < chains.Count; c++)
            {
                SkirtChainInfo ch = chains[c];
                for (int i = 0; i < ch.MainSpine.Count; i++)
                {
                    Transform b = ch.MainSpine[i];
                    if (b == null || b.parent == null) continue;
                    Transform childTarget = (i + 1 < ch.MainSpine.Count) ? ch.MainSpine[i + 1] : null;
                    Vector3 tailPos;
                    float len;
                    if (childTarget != null)
                    {
                        tailPos = childTarget.position;
                        len = Vector3.Distance(b.position, tailPos);
                    }
                    else
                    {
                        Vector3 d = b.position - b.parent.position;
                        len = Mathf.Clamp(d.magnitude, 0.03f, 0.12f);
                        tailPos = b.position + (d.sqrMagnitude > 1e-6f ? d.normalized : Vector3.down) * len;
                    }
                    if (len < 0.005f) len = 0.05f;
                    Vector3 axisWorld = (tailPos - b.position).normalized;
                    Vector3 localAxis = b.InverseTransformDirection(axisWorld);
                    if (localAxis.sqrMagnitude < 1e-6f) localAxis = Vector3.down;
                    localAxis.Normalize();

                    int parIdx = -1;
                    if (i > 0 && segIdxByBone.TryGetValue(ch.MainSpine[i - 1], out int pi))
                        parIdx = pi;

                    int myIdx = _auditSegments.Count;
                    segIdxByBone[b] = myIdx;
                    _auditSegments.Add(new AuditSegment
                    {
                        Bone = b,
                        ParentBone = b.parent,
                        ChildTarget = childTarget,
                        LocalAxis = localAxis,
                        InitialLocalRot = b.localRotation,
                        BoneLength = len,
                        IsFront = ch.IsFront,
                        ParentSegIndex = parIdx,
                    });
                }
            }
        }

        private Vector3 GetSegmentLiveDir(AuditSegment seg)
        {
            if (seg.ChildTarget != null)
            {
                Vector3 d = seg.ChildTarget.position - seg.Bone.position;
                if (d.sqrMagnitude > 1e-8f) return d.normalized;
            }
            return (seg.Bone.rotation * seg.LocalAxis).normalized;
        }

        private void UpdateAuditJitter()
        {
            for (int i = 0; i < _auditSegments.Count; i++)
            {
                AuditSegment seg = _auditSegments[i];
                if (seg.Bone == null) continue;
                Vector3 liveDir = GetSegmentLiveDir(seg);
                if (seg.HasPrevDir)
                    seg.LastJitterDeg = Vector3.Angle(seg.PrevLiveDir, liveDir);
                else
                    seg.LastJitterDeg = 0f;
                seg.PrevLiveDir = liveDir;
                seg.HasPrevDir = true;
            }
        }

        public void CollectSkirtBones(HashSet<Transform> skirtBones, HashSet<Transform> clothBones)
        {
            foreach (Transform b in _claimedBones)
            {
                if (b == null) continue;
                skirtBones?.Add(b);
                clothBones?.Add(b);
            }
        }

        public int MeasureFrontSkirtDeviation(out float maxDevDeg, out float meanDevDeg)
        {
            maxDevDeg = 0f;
            meanDevDeg = 0f;
            int count = 0;
            float sum = 0f;
            for (int i = 0; i < _auditSegments.Count; i++)
            {
                AuditSegment seg = _auditSegments[i];
                if (!seg.IsFront || seg.Bone == null || seg.ParentBone == null) continue;
                Vector3 liveDir = GetSegmentLiveDir(seg);
                Quaternion cleanRestWorld = seg.ParentBone.rotation * seg.InitialLocalRot;
                Vector3 cleanRestDir = (cleanRestWorld * seg.LocalAxis).normalized;
                float dev = Vector3.Angle(liveDir, cleanRestDir);
                if (dev > maxDevDeg) maxDevDeg = dev;
                sum += dev;
                count++;
            }
            if (count > 0) meanDevDeg = sum / count;
            return count;
        }

        public void MeasureSkirtGeometryHealth(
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

            for (int i = 0; i < _auditSegments.Count; i++)
            {
                AuditSegment seg = _auditSegments[i];
                if (seg.Bone == null) continue;
                Vector3 head = seg.Bone.position;
                Vector3 liveDir = GetSegmentLiveDir(seg);
                Vector3 tail = seg.ChildTarget != null ? seg.ChildTarget.position : (head + liveDir * seg.BoneLength);

                float aboveCm = (tail.y - pelvisY) * 100f;
                if (aboveCm > maxSkirtTailAbovePelvisCm) maxSkirtTailAbovePelvisCm = aboveCm;
                if (seg.IsFront && aboveCm > maxFrontTailAbovePelvisCm) maxFrontTailAbovePelvisCm = aboveCm;

                float upDeg = Mathf.Asin(Mathf.Clamp(liveDir.y, -1f, 1f)) * Mathf.Rad2Deg;
                if (upDeg > maxUpwardSegmentDeg)
                {
                    maxUpwardSegmentDeg = upDeg;
                    worstUpwardBone = seg.Bone.name;
                }

                if (seg.ParentSegIndex >= 0)
                {
                    AuditSegment par = _auditSegments[seg.ParentSegIndex];
                    if (par.Bone != null)
                    {
                        Vector3 parDir = GetSegmentLiveDir(par);
                        float kink = Vector3.Angle(parDir, liveDir);
                        if (kink > maxChainKinkDeg)
                        {
                            maxChainKinkDeg = kink;
                            worstKinkBone = seg.Bone.name;
                        }
                    }
                }
            }

            if (maxSkirtTailAbovePelvisCm < -900f) maxSkirtTailAbovePelvisCm = 0f;
            if (maxFrontTailAbovePelvisCm < -900f) maxFrontTailAbovePelvisCm = 0f;
        }

        public float MeasureClothJitter(out string worstJitterBone)
        {
            float maxJ = 0f;
            worstJitterBone = "";
            for (int i = 0; i < _auditSegments.Count; i++)
            {
                AuditSegment seg = _auditSegments[i];
                if (seg.Bone == null) continue;
                if (seg.LastJitterDeg > maxJ)
                {
                    maxJ = seg.LastJitterDeg;
                    worstJitterBone = seg.Bone.name;
                }
            }
            return maxJ;
        }

        private static bool IsInSet(Transform node, HashSet<Transform> set)
        {
            Transform cur = node;
            while (cur != null)
            {
                if (set.Contains(cur)) return true;
                cur = cur.parent;
            }
            return false;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _built = false;

            for (int i = 0; i < _controllers.Count; i++)
            {
                if (_controllers[i] != null)
                    _controllers[i].ManualUninitialize();
            }
            _controllers.Clear();
            _wasScaleHidden.Clear();

            for (int i = 0; i < _addedComponents.Count; i++)
            {
                if (_addedComponents[i] != null)
                    UnityEngine.Object.Destroy(_addedComponents[i]);
            }
            _addedComponents.Clear();

            for (int i = 0; i < _createdObjects.Count; i++)
            {
                if (_createdObjects[i] != null)
                    UnityEngine.Object.Destroy(_createdObjects[i]);
            }
            _createdObjects.Clear();

            _colliderBindings.Clear();
            _claimedBones.Clear();
            _auditSegments.Clear();
            _holderRoot = null;
        }
    }
}
