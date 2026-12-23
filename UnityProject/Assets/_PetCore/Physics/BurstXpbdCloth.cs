using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;
using DeskPet.Loaders;
using DeskPet.Rendering;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace DeskPet.Physics
{
    /// <summary>
    /// 单个蒙皮布料网格的 XPBD 实例（持有 NativeArray 与 ComputeBuffer，Dispose 严格释放）。
    /// </summary>
    internal sealed class XpbdClothMeshSolver : IDisposable
    {
        private static readonly int ClothDeltaBufferId = Shader.PropertyToID("_ClothDeltaBuffer");
        private const string ClothDeltaKeyword = "USE_CLOTH_DELTA";
        private const string ClothShaderUeToon = ShaderProfileRegistry.UeToonShaderName;
        private const string ClothShaderUnityToon = ShaderProfileRegistry.UnityToonShaderName;

        private readonly SkinnedMeshRenderer _smr;
        private readonly Mesh _bakedMesh;
        private readonly HashSet<int> _incompatibleMaterials = new HashSet<int>();
        private readonly ComputeBuffer _deltaBuffer;
        private readonly int _vertexCount;

        private NativeArray<Vector3> _bakedLocalVerts;
        private NativeArray<float3> _uploadDeltas;
        private NativeArray<int> _particleRepVert;
        private NativeArray<int2> _activeVertToParticle;
        private NativeArray<float3> _positions;
        private NativeArray<float3> _prevPositions;
        private NativeArray<float3> _targetPositions;
        private NativeArray<float> _invMass;
        private NativeArray<int2> _edges;
        private NativeArray<float> _edgeRestLengths;
        private NativeArray<float3> _outParticleDeltas;
        private NativeReference<int> _outHits;

        private bool _initialized;
        private bool _disposed;

        private NativeArray<int> _active;
        private NativeArray<byte> _contact;
        private int _stretchCount;
        private readonly float _maxDisp;
        private readonly bool _protectHem;

        public int ParticleCount => _active.IsCreated ? _active.Length : 0;
        public int MaterialCompatibilityFailures => _incompatibleMaterials.Count;

        // Read every skin influence, including meshes with more than four weights.
        public static float[] ReadMasses(SkinnedMeshRenderer smr, HashSet<Transform> claims)
        {
            Mesh mesh = smr.sharedMesh;
            var counts = mesh.GetBonesPerVertex();
            if (counts.Length != mesh.vertexCount) return null;
            var weights = mesh.GetAllBoneWeights();
            Transform[] bones = smr.bones;
            var claimed = Array.ConvertAll(bones, b => b != null && claims.Contains(b));
            float[] masses = new float[mesh.vertexCount];
            int cursor = 0;
            bool any = false;
            for (int i = 0; i < counts.Length; i++)
            {
                float wSum = 0f;
                for (int j = 0; j < counts[i]; j++)
                {
                    BoneWeight1 w = weights[cursor++];
                    if ((uint)w.boneIndex < (uint)claimed.Length && claimed[w.boneIndex])
                        wSum += w.weight;
                }
                if (wSum > 0f)
                {
                    masses[i] = Mathf.Clamp01(wSum);
                    any = true;
                }
            }
            return any ? masses : null;
        }

        public XpbdClothMeshSolver(SkinnedMeshRenderer smr, PetCharacterInstance owner, float[] masses, float maxDisp)
        {
            _smr = smr;
            _maxDisp = maxDisp;
            _protectHem = owner?.Manifest?.game == "gfl2";
            Mesh shared = smr.sharedMesh;
            _vertexCount = shared.vertexCount;
            _bakedMesh = new Mesh { name = $"BakedCloth_{smr.name}" };
            owner?.TrackAsset(_bakedMesh);

            try
            {
                _bakedLocalVerts = new NativeArray<Vector3>(_vertexCount, Allocator.Persistent);
                _uploadDeltas = new NativeArray<float3>(_vertexCount, Allocator.Persistent);
                _outHits = new NativeReference<int>(Allocator.Persistent);

                _deltaBuffer = new ComputeBuffer(_vertexCount, sizeof(float) * 3, ComputeBufferType.Structured);
                owner?.TrackBuffer(_deltaBuffer);

                BuildWeldedTopology(shared, masses);
                _deltaBuffer.SetData(_uploadDeltas);
                BindBufferToMaterials(true);
                // 构造阶段预热一次 BakeMesh，消除首帧冷启动分配毛刺（对应 deepseek1214 §5.2）
                _smr.BakeMesh(_bakedMesh, false);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private void BuildWeldedTopology(Mesh shared, float[] vertMasses)
        {
            Vector3[] rawVerts = shared.vertices;
            Matrix4x4 toWorld = _smr.transform.localToWorldMatrix;
            Vector3[] worldVerts = new Vector3[rawVerts.Length];
            for (int i = 0; i < rawVerts.Length; i++)
                worldVerts[i] = toWorld.MultiplyPoint3x4(rawVerts[i]);

            // 1. 自适应空间焊接（仅对高密布料 >2400 活动顶点启用 1e-4m 焊接以压进 2.5ms 预算；
            //    中低密布料保留原拓扑 + L1 紧凑粒子数组，避免误焊双层口袋/硬边接缝）
            int rawFreeCount = 0;
            for (int i = 0; i < vertMasses.Length; i++)
                if (vertMasses[i] > 0f) rawFreeCount++;
            bool weldSeams = rawFreeCount > 2400;

            int[] vertToWeld = new int[rawVerts.Length];
            var weldRepVert = new List<int>();
            var weldMass = new List<float>();
            if (weldSeams)
            {
                var posKeyToWeld = new Dictionary<(int, int, int, int), int>(rawVerts.Length);
                for (int i = 0; i < rawVerts.Length; i++)
                {
                    Vector3 v = rawVerts[i];
                    int isFree = vertMasses[i] > 0f ? 1 : 0;
                    var key = (Mathf.RoundToInt(v.x * 10000f), Mathf.RoundToInt(v.y * 10000f), Mathf.RoundToInt(v.z * 10000f), isFree);
                    if (!posKeyToWeld.TryGetValue(key, out int wid))
                    {
                        wid = weldRepVert.Count;
                        posKeyToWeld.Add(key, wid);
                        weldRepVert.Add(i);
                        weldMass.Add(vertMasses[i]);
                    }
                    else
                    {
                        weldMass[wid] = Mathf.Min(weldMass[wid], vertMasses[i]);
                    }
                    vertToWeld[i] = wid;
                }
            }
            else
            {
                weldRepVert.Capacity = rawVerts.Length;
                weldMass.Capacity = rawVerts.Length;
                for (int i = 0; i < rawVerts.Length; i++)
                {
                    vertToWeld[i] = i;
                    weldRepVert.Add(i);
                    weldMass.Add(vertMasses[i]);
                }
            }

            // 2. 在焊接拓扑上构建去重拉伸边 + 跨边弯曲约束
            var rawEdges = new List<int2>();
            var rawBends = new List<int2>();
            var opposite = new Dictionary<long, int>();
            void Visit(int a, int b, int c)
            {
                if (a == b || b == c || c == a) return;
                long key = ((long)Math.Min(a, b) << 32) | (uint)Math.Max(a, b);
                if (!opposite.TryGetValue(key, out int other))
                {
                    opposite.Add(key, c);
                    if (weldMass[a] + weldMass[b] > 0f) rawEdges.Add(new int2(a, b));
                }
                else if (other >= 0 && other != c)
                {
                    opposite[key] = -1;
                    if (weldMass[other] + weldMass[c] > 0f) rawBends.Add(new int2(other, c));
                }
            }

            int[] tris = shared.triangles;
            for (int t = 0; t + 2 < tris.Length; t += 3)
            {
                int a = vertToWeld[tris[t]], b = vertToWeld[tris[t + 1]], c = vertToWeld[tris[t + 2]];
                Visit(a, b, c);
                Visit(b, c, a);
                Visit(c, a, b);
            }

            // 3. 压缩为仅包含「活动粒子 + 锚点邻居」的 L1 紧凑粒子数组 [0..P-1]
            var weldToCompact = new Dictionary<int, int>();
            var repVertList = new List<int>();
            var massList = new List<float>();
            var activeList = new List<int>();

            int EnsureCompact(int wid)
            {
                if (weldToCompact.TryGetValue(wid, out int cid)) return cid;
                cid = repVertList.Count;
                weldToCompact.Add(wid, cid);
                repVertList.Add(weldRepVert[wid]);
                float m = weldMass[wid];
                massList.Add(m);
                if (m > 0f) activeList.Add(cid);
                return cid;
            }

            for (int wid = 0; wid < weldMass.Count; wid++)
            {
                if (weldMass[wid] > 0f) EnsureCompact(wid);
            }

            var compactEdges = new List<int2>(rawEdges.Count + rawBends.Count);
            for (int i = 0; i < rawEdges.Count; i++)
                compactEdges.Add(new int2(EnsureCompact(rawEdges[i].x), EnsureCompact(rawEdges[i].y)));
            _stretchCount = compactEdges.Count;
            for (int i = 0; i < rawBends.Count; i++)
                compactEdges.Add(new int2(EnsureCompact(rawBends[i].x), EnsureCompact(rawBends[i].y)));

            var vertMap = new List<int2>();
            for (int v = 0; v < rawVerts.Length; v++)
            {
                int wid = vertToWeld[v];
                if (weldMass[wid] > 0f && weldToCompact.TryGetValue(wid, out int cid))
                    vertMap.Add(new int2(v, cid));
            }

            int pCount = repVertList.Count;
            _particleRepVert = new NativeArray<int>(repVertList.ToArray(), Allocator.Persistent);
            _invMass = new NativeArray<float>(massList.ToArray(), Allocator.Persistent);
            _active = new NativeArray<int>(activeList.ToArray(), Allocator.Persistent);
            _activeVertToParticle = new NativeArray<int2>(vertMap.ToArray(), Allocator.Persistent);
            _positions = new NativeArray<float3>(pCount, Allocator.Persistent);
            _prevPositions = new NativeArray<float3>(pCount, Allocator.Persistent);
            _targetPositions = new NativeArray<float3>(pCount, Allocator.Persistent);
            _contact = new NativeArray<byte>(pCount, Allocator.Persistent);
            _outParticleDeltas = new NativeArray<float3>(pCount, Allocator.Persistent);

            _edges = new NativeArray<int2>(compactEdges.ToArray(), Allocator.Persistent);
            _edgeRestLengths = new NativeArray<float>(compactEdges.Count, Allocator.Persistent);
            for (int i = 0; i < compactEdges.Count; i++)
            {
                Vector3 pa = worldVerts[repVertList[compactEdges[i].x]];
                Vector3 pb = worldVerts[repVertList[compactEdges[i].y]];
                _edgeRestLengths[i] = Vector3.Distance(pa, pb);
            }
        }

        public void SetKeywordEnabled(bool enabled)
        {
            if (_disposed || _smr == null) return;
            BindBufferToMaterials(enabled);
        }

        /// <summary>切动作时复位布料惯性状态，避免旧动作姿态带入单帧速度尖峰。</summary>
        public void ResetState()
        {
            if (_disposed) return;
            _initialized = false;
            if (_uploadDeltas.IsCreated)
            {
                for (int i = 0; i < _uploadDeltas.Length; i++) _uploadDeltas[i] = float3.zero;
                _deltaBuffer?.SetData(_uploadDeltas);
            }
        }

        private void BindBufferToMaterials(bool enableKeyword)
        {
            Material[] mats = _smr.sharedMaterials;
            _incompatibleMaterials.Clear();
            if (mats.Length == 0) _incompatibleMaterials.Add(-1);

            for (int i = 0; i < mats.Length; i++)
            {
                Material m = mats[i];
                if (m == null) { _incompatibleMaterials.Add(i); continue; }
                if (!SupportsClothDelta(m.shader))
                {
                    if (_incompatibleMaterials.Add(i))
                        Debug.LogError($"[XPBD] Renderer '{_smr.name}' material '{m.name}' uses shader '" +
                                       $"{(m.shader == null ? "<null>" : m.shader.name)}' without the required " +
                                       $"'{ClothDeltaKeyword}' / _ClothDeltaBuffer support. Use a cloth-capable " +
                                       "shaderVariant such as ue_toon or unity_toon.");
                    continue;
                }
                m.SetBuffer(ClothDeltaBufferId, _deltaBuffer);
                if (enableKeyword) m.EnableKeyword(ClothDeltaKeyword);
                else m.DisableKeyword(ClothDeltaKeyword);
            }
        }

        private static bool SupportsClothDelta(Shader shader)
        {
            if (shader == null) return false;
            return string.Equals(shader.name, ClothShaderUeToon, StringComparison.Ordinal) ||
                   string.Equals(shader.name, ClothShaderUnityToon, StringComparison.Ordinal);
        }

        public int Step(
            float dt,
            float thickness,
            int substeps,
            NativeArray<TaperedCapsule> colliders,
            Vector3 characterForward)
        {
            if (_disposed || _smr == null || !_smr.enabled) return 0;

            _smr.BakeMesh(_bakedMesh, false);
            using (Mesh.MeshDataArray meshDataArray = Mesh.AcquireReadOnlyMeshData(_bakedMesh))
            {
                Mesh.MeshData meshData = meshDataArray[0];
                if (meshData.vertexCount != _vertexCount) return 0;
                meshData.GetVertices(_bakedLocalVerts);
            }

            float4x4 l2w = _smr.transform.localToWorldMatrix;
            float4x4 w2l = _smr.transform.worldToLocalMatrix;

            var job = new XpbdClothStepJob
            {
                Dt = Mathf.Min(dt, 0.033f),
                Thickness = Mathf.Clamp(thickness, 0.002f, 0.05f),
                MaxDisp = _maxDisp,
                Initialized = _initialized,
                ProtectHem = _protectHem,
                LocalToWorld = l2w,
                WorldToLocal = w2l,
                BakedLocalVerts = _bakedLocalVerts.Reinterpret<float3>(),
                ParticleRepVert = _particleRepVert,
                Active = _active,
                ActiveVertToParticle = _activeVertToParticle,
                Contact = _contact,
                StretchCount = _stretchCount,
                EdgeCompliance = 0.000000001f,
                PoseStiffness = 0.14f,
                Damping = 0.94f,
                Substeps = Mathf.Clamp(substeps, 1, 8),
                Gravity = new float3(0f, -9.81f, 0f),
                ForwardDir = math.normalizesafe(characterForward, new float3(0f, 0f, 1f)),
                Positions = _positions,
                PrevPositions = _prevPositions,
                TargetPositions = _targetPositions,
                InvMass = _invMass,
                EdgeIndices = _edges,
                EdgeRestLengths = _edgeRestLengths,
                Colliders = colliders,
                OutParticleDeltas = _outParticleDeltas,
                OutUploadDeltas = _uploadDeltas,
                OutCollisionHits = _outHits,
            };

            job.Run();
            _initialized = true;
            _deltaBuffer.SetData(_uploadDeltas);

            return _outHits.Value;
        }

        public ClothAuditReport Audit(List<TaperedCapsule> colliders, float thickness, Vector3 forward)
        {
            var report = ClothGeometryAuditor.Audit(_positions, _invMass, _edges.GetSubArray(0, _stretchCount),
                _edgeRestLengths.GetSubArray(0, _stretchCount), colliders, Mathf.Clamp(thickness, 0.002f, 0.05f));
            ClothGeometryAuditor.CheckThighs(report, _positions, _targetPositions, _active, colliders, forward);
            report.freeVertices = ParticleCount;
            report.bendConstraints = _edges.Length - _stretchCount;
            report.stretchConstraints = _stretchCount;
            report.maxDisp = _maxDisp;
            report.passed &= _initialized;
            return report;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            if (_smr != null) BindBufferToMaterials(false);

            if (_bakedLocalVerts.IsCreated) _bakedLocalVerts.Dispose();
            if (_uploadDeltas.IsCreated) _uploadDeltas.Dispose();
            if (_particleRepVert.IsCreated) _particleRepVert.Dispose();
            if (_activeVertToParticle.IsCreated) _activeVertToParticle.Dispose();
            if (_active.IsCreated) _active.Dispose();
            if (_contact.IsCreated) _contact.Dispose();
            if (_positions.IsCreated) _positions.Dispose();
            if (_prevPositions.IsCreated) _prevPositions.Dispose();
            if (_targetPositions.IsCreated) _targetPositions.Dispose();
            if (_invMass.IsCreated) _invMass.Dispose();
            if (_edges.IsCreated) _edges.Dispose();
            if (_edgeRestLengths.IsCreated) _edgeRestLengths.Dispose();
            if (_outParticleDeltas.IsCreated) _outParticleDeltas.Dispose();
            if (_outHits.IsCreated) _outHits.Dispose();
        }
    }

    /// <summary>
    /// 复合开源物理骨架（T2.1–T2.4）：
    /// 1) 自动扫描骨骼并生成锥形胶囊碰撞体；
    /// 2) 优先认领 XPBD 裙摆骨骼及其子树；
    /// 3) 构建 SpringBone（跳过所有认领骨骼，保证 SpringClaimOverlap == 0）；
    /// 4) 每帧在 LateUpdate 推进 SpringBone + Burst XPBD 并上报遥测。
    /// </summary>
    public sealed class CompositePhysicsRig : IPhysicsRig
    {
        // Store real timings for the most recent steps, including skinning and upload.
        private readonly float[] _samples = new float[90];
        private int _sampleCursor;
        private int _sampleCount;
        public float[] ReadStepSamples()
        {
            var samples = new float[_sampleCount];
            for (int i = 0; i < samples.Length; i++)
                samples[i] = _samples[(_sampleCursor - samples.Length + i + _samples.Length) % _samples.Length];
            return samples;
        }

        public int Substeps => Mathf.Clamp(_manifest?.physics?.xpbdCloth?.substeps ?? 4, 1, 8);
        public int ColliderCount => _colliders.ActiveCapsules.Count;
        public int SpringChainCount => _springRig.ChainCount;
        public int SpringClaimOverlap => _springRig.OverlapCount;
        public int SpringClaimSkipCount => _springRig.ClaimSkipCount;
        public int ClothParticleCount { get; private set; }
        public int ClothMaterialCompatibilityFailures
        {
            get
            {
                int total = 0;
                for (int i = 0; i < _clothSolvers.Count; i++)
                    total += _clothSolvers[i].MaterialCompatibilityFailures;
                return total;
            }
        }
        public int ClothCollisionHits { get; private set; }
        public float LastClothStepMs { get; private set; }
        public float LastSpringStepMs { get; private set; }

        private static bool _burstWarmedUp;

        private readonly GameObject _root;
        private readonly PetManifest _manifest;
        private readonly PetCharacterInstance _owner;
        private readonly CapsuleColliderBuilder _colliders = new CapsuleColliderBuilder();
        private readonly SpringBoneRigBuilder _springRig = new SpringBoneRigBuilder();
        private WuWaSpcrSkirtAdapter _wuwaSpcrSkirt;
        private readonly List<TaperedCapsule> _bindSkirtCapsules = new List<TaperedCapsule>();

        public bool IsWuwaSpcrActive => _wuwaSpcrSkirt != null && _wuwaSpcrSkirt.IsActive;
        public float LastSpcrStepMs => _wuwaSpcrSkirt != null ? _wuwaSpcrSkirt.LastStepMs : 0f;
        private readonly List<TaperedCapsule> _bindUpperCapsules = new List<TaperedCapsule>();
        private readonly HashSet<Transform> _claimedBones = new HashSet<Transform>();
        private readonly List<XpbdClothMeshSolver> _clothSolvers = new List<XpbdClothMeshSolver>();
        private readonly Stopwatch _sw = new Stopwatch();

        private bool _clothEnabled;
        private bool _disposed;

        public CompositePhysicsRig(GameObject root, PetManifest manifest, PetCharacterInstance owner)
        {
            _root = root;
            _manifest = manifest;
            _owner = owner;
            _clothEnabled = manifest?.physics?.xpbdCloth != null && manifest.physics.xpbdCloth.enabled;

            if (root == null) return;

            // 1. 扫描骨骼并生成胶囊碰撞体（T2.1）
            bool isWuwa = manifest != null && string.Equals(manifest.game, "wuwa", StringComparison.OrdinalIgnoreCase);
            if (manifest?.physics?.colliders == null || manifest.physics.colliders.autoGenerate)
            {
                _colliders.ScanSkeleton(root);
                // v22.4 WuWa-only golden body colliders by measured height (CapsuleColliderBuilder.WuwaCharHeight).
                // v22.12 WuWa-only: enable bind-pose mesh-fitted unified full-body capsules (0 impact on non-WuWa).
                if (isWuwa && _owner != null)
                {
                    _colliders.WuwaCharHeight = _owner.ComputeBodyBounds().size.y;
                    _colliders.WuwaAntiClipEnabled = true;
                    _colliders.FitWuwaBodyCapsulesFromMesh(root);
                }
                _colliders.UpdateWorldCapsules(manifest?.physics?.colliders);
                _bindSkirtCapsules.Clear();
                _bindSkirtCapsules.AddRange(_colliders.SkirtCapsules);
                _bindUpperCapsules.Clear();
                _bindUpperCapsules.AddRange(_colliders.UpperBodyCapsules);
            }

            // 2. 优先收集 XPBD 认领骨骼及其整棵子树（根骨互斥红线）
            CollectClaimedBones();

            // 2b. WuWa-only default SPCRJointDynamics 2D skirt cloth (ONLY when game=="wuwa"; rollback via ANTICLIP=0 or ENGINE=spring).
            HashSet<Transform> springClaimed = _claimedBones;
            if (isWuwa && WuWaSpcrSkirtAdapter.IsEnabledForManifest(manifest))
            {
                var spcr = new WuWaSpcrSkirtAdapter(root, manifest, _colliders);
                if (spcr.Build(_claimedBones))
                {
                    _wuwaSpcrSkirt = spcr;
                    springClaimed = new HashSet<Transform>(_claimedBones);
                    foreach (Transform sb in spcr.ClaimedBones) springClaimed.Add(sb);
                }
                else
                {
                    spcr.Dispose();
                }
            }

            // 3. 构建 SpringBone（严格跳过 _claimedBones 与 SPCR 接管的裙摆骨，保证 SpringClaimOverlap == 0）（T2.2）
            if (isWuwa && _colliders.WuwaAntiClipEnabled && _colliders.WuwaFullBodyCapsules.Count > 0)
            {
                _springRig.ConfigureWuwaAntiClip(
                    _colliders.WuwaFullBodyCapsules,
                    _colliders.Pelvis,
                    _colliders.Spine,
                    _colliders.Head,
                    _colliders.UpperArmL,
                    _colliders.UpperArmR);
            }
            _springRig.Build(root, manifest, springClaimed, _bindSkirtCapsules, false, _bindUpperCapsules);

            // 4. 构建匹配 meshPatterns 的 XPBD 布料解算器（T2.3）
            BuildClothSolvers();
        }

        private void MarkSubtreeClaimed(Transform node)
        {
            if (node == null) return;
            _claimedBones.Add(node);
            for (int i = 0; i < node.childCount; i++)
            {
                MarkSubtreeClaimed(node.GetChild(i));
            }
        }

        /// <summary>按 xpbdCloth.claimBonePatterns 收集认领骨骼及其整棵子树（根骨互斥红线）。</summary>
        private void CollectClaimedBones()
        {
            _claimedBones.Clear();
            if (_root == null || !_clothEnabled) return;

            PetManifest.XpbdClothConfig cfg = _manifest?.physics?.xpbdCloth;
            if (cfg == null || cfg.claimBonePatterns == null || cfg.claimBonePatterns.Count == 0) return;

            List<Regex> claimRegexes = CompilePatterns(cfg.claimBonePatterns);
            Transform[] all = _root.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] != null && MatchesAny(all[i].name, claimRegexes))
                {
                    MarkSubtreeClaimed(all[i]);
                }
            }
        }

        /// <summary>按 xpbdCloth.meshPatterns 构建 XPBD 布料解算器（T2.3）。调用方需保证列表为空。</summary>
        private void BuildClothSolvers()
        {
            ClothParticleCount = 0;
            if (_root == null || !_clothEnabled) return;

            PetManifest.XpbdClothConfig cfg = _manifest?.physics?.xpbdCloth;
            if (cfg == null || cfg.meshPatterns == null || cfg.meshPatterns.Count == 0) return;

            List<Regex> meshRegexes = CompilePatterns(cfg.meshPatterns);
            SkinnedMeshRenderer[] smrs = _root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            int totalParticles = 0;
            float height = _owner?.ComputeBodyBounds().size.y ?? 1.7f;
            float maxDisp = height * Mathf.Clamp(cfg.maxDispHeightRatio, 0.01f, 0.30f);

            for (int i = 0; i < smrs.Length; i++)
            {
                SkinnedMeshRenderer smr = smrs[i];
                if (smr == null || smr.sharedMesh == null || smr.sharedMesh.vertexCount == 0) continue;
                if (!MatchesAny(smr.name, meshRegexes)) continue;

                if (!smr.enabled) continue;
                float[] masses = XpbdClothMeshSolver.ReadMasses(smr, _claimedBones);
                if (masses == null) continue;
                var solver = new XpbdClothMeshSolver(smr, _owner, masses, maxDisp);
                _clothSolvers.Add(solver);
                totalParticles += solver.ParticleCount;
            }

            ClothParticleCount = totalParticles;
            if (totalParticles == 0)
            {
                Debug.LogWarning("[XPBD] No weighted cloth vertices. Check meshPatterns and claimBonePatterns.");
            }
            else
            {
                WarmupBurstJobOnce();
            }
        }

        /// <summary>
        /// 进程级单次 1 粒子哑 Job 预热，提前触发 Burst JIT 编译（不计入 _samples），
        /// 消除高粒子角色（如女仆 4,944 粒子）首帧 7ms+ 冷启动尖峰对 P95 遥测的污染。
        /// </summary>
        private static void WarmupBurstJobOnce()
        {
            if (_burstWarmedUp) return;
            _burstWarmedUp = true;

            var baked = new NativeArray<float3>(1, Allocator.TempJob);
            var repVert = new NativeArray<int>(1, Allocator.TempJob);
            var active = new NativeArray<int>(1, Allocator.TempJob);
            var vertToP = new NativeArray<int2>(1, Allocator.TempJob);
            var contact = new NativeArray<byte>(1, Allocator.TempJob);
            var pos = new NativeArray<float3>(1, Allocator.TempJob);
            var prev = new NativeArray<float3>(1, Allocator.TempJob);
            var target = new NativeArray<float3>(1, Allocator.TempJob);
            var invMass = new NativeArray<float>(1, Allocator.TempJob);
            var edges = new NativeArray<int2>(0, Allocator.TempJob);
            var restLen = new NativeArray<float>(0, Allocator.TempJob);
            var caps = new NativeArray<TaperedCapsule>(0, Allocator.TempJob);
            var outP = new NativeArray<float3>(1, Allocator.TempJob);
            var outU = new NativeArray<float3>(1, Allocator.TempJob);
            var outHits = new NativeReference<int>(Allocator.TempJob);
            try
            {
                invMass[0] = 1f;
                var job = new XpbdClothStepJob
                {
                    Dt = 1f / 60f,
                    Thickness = 0.01f,
                    MaxDisp = 0.1f,
                    EdgeCompliance = 1e-4f,
                    StretchCount = 0,
                    Initialized = false,
                    ProtectHem = false,
                    LocalToWorld = float4x4.identity,
                    WorldToLocal = float4x4.identity,
                    BakedLocalVerts = baked,
                    ParticleRepVert = repVert,
                    Active = active,
                    ActiveVertToParticle = vertToP,
                    Contact = contact,
                    PoseStiffness = 0.1f,
                    Damping = 0.9f,
                    Substeps = 1,
                    Gravity = new float3(0f, -9.81f, 0f),
                    ForwardDir = new float3(0f, 0f, 1f),
                    Positions = pos,
                    PrevPositions = prev,
                    TargetPositions = target,
                    InvMass = invMass,
                    EdgeIndices = edges,
                    EdgeRestLengths = restLen,
                    Colliders = caps,
                    OutParticleDeltas = outP,
                    OutUploadDeltas = outU,
                    OutCollisionHits = outHits,
                };
                job.Run();
            }
            finally
            {
                baked.Dispose();
                repVert.Dispose();
                active.Dispose();
                vertToP.Dispose();
                contact.Dispose();
                pos.Dispose();
                prev.Dispose();
                target.Dispose();
                invMass.Dispose();
                edges.Dispose();
                restLen.Dispose();
                caps.Dispose();
                outP.Dispose();
                outU.Dispose();
                outHits.Dispose();
            }
        }

        public void ResetSpringState()
        {
            if (_disposed) return;
            _springRig.ResetState();
            _wuwaSpcrSkirt?.ResetState();
            for (int i = 0; i < _clothSolvers.Count; i++)
                _clothSolvers[i]?.ResetState();
        }

        public void SetClothEnabled(bool enabled)
        {
            if (_disposed) return;

            // 运行期 false -> true 补建：构造期若 xpbdCloth.enabled=false，则一个解算器都没建，
            // 此前该开关是单向的（只能关不能开）。补建前先重算认领骨骼并重建 SpringBone，
            // 否则裙摆骨骼会同时被 SpringBone 与 XPBD 驱动，破坏「根骨互斥」红线。
            // 注意：true -> false 不重建 SpringBone，保持 A/B 对比只差布料一项。
            if (enabled && _clothSolvers.Count == 0 && _root != null)
            {
                _clothEnabled = true;
                CollectClaimedBones();
                HashSet<Transform> springClaimed = _claimedBones;
                if (_wuwaSpcrSkirt != null && _wuwaSpcrSkirt.IsActive)
                {
                    springClaimed = new HashSet<Transform>(_claimedBones);
                    foreach (Transform sb in _wuwaSpcrSkirt.ClaimedBones) springClaimed.Add(sb);
                }
                _springRig.Build(_root, _manifest, springClaimed, _bindSkirtCapsules, preserveBindClearance: true, bindUpperCapsules: _bindUpperCapsules);
                BuildClothSolvers();
            }

            _clothEnabled = enabled;
            for (int i = 0; i < _clothSolvers.Count; i++)
            {
                _clothSolvers[i].SetKeywordEnabled(enabled);
            }
        }

        public void Step(float deltaTime)
        {
            if (_disposed || _root == null) return;

            _sw.Restart();
            _colliders.UpdateWorldCapsules(_manifest?.physics?.colliders);

            // 推进头发/飘带/裙摆 SpringBone（上半身胶囊给头发/飘带，按真实髋宽自适应的贴身下肢胶囊给裙摆）
            if (_colliders.WuwaAntiClipEnabled)
                _springRig.SetWuwaFullBodyCapsules(_colliders.WuwaFullBodyCapsules);
            _springRig.Step(deltaTime, _colliders.UpperBodyCapsules, _colliders.SkirtCapsules);
            if (_wuwaSpcrSkirt != null && _wuwaSpcrSkirt.IsActive)
                _wuwaSpcrSkirt.Step(deltaTime);
            _sw.Stop();
            LastSpringStepMs = (float)_sw.Elapsed.TotalMilliseconds;

            // 推进 Burst XPBD 布料（独立计时，精准对应 2.5ms XPBD 布料步进预算）
            int totalHits = 0;
            if (_clothEnabled && _clothSolvers.Count > 0)
            {
                _sw.Restart();
                List<TaperedCapsule> caps = _colliders.ActiveCapsules;
                // 不可用 using (var nativeCaps = ...)：C# 8 起 using 声明变量是只读的，
                // 而 NativeArray<T>.this[int] 的 setter 需要写 this，索引器赋值会报 CS1654。
                // 改用 try/finally 显式释放，保持 TempJob 语义、无托管分配。
                NativeArray<TaperedCapsule> nativeCaps = new NativeArray<TaperedCapsule>(caps.Count, Allocator.TempJob);
                try
                {
                    for (int i = 0; i < caps.Count; i++) nativeCaps[i] = caps[i];

                    float thickness = _manifest?.physics?.xpbdCloth?.thickness ?? 0.011f;
                    int substeps = _manifest?.physics?.xpbdCloth?.substeps ?? 4;
                    Vector3 forward = _root.transform.forward;

                    for (int i = 0; i < _clothSolvers.Count; i++)
                    {
                        totalHits += _clothSolvers[i].Step(deltaTime, thickness, substeps, nativeCaps, forward);
                    }
                }
                finally
                {
                    if (nativeCaps.IsCreated) nativeCaps.Dispose();
                }
                _sw.Stop();
                LastClothStepMs = (float)_sw.Elapsed.TotalMilliseconds;
                _samples[_sampleCursor] = LastClothStepMs;
                _sampleCursor = (_sampleCursor + 1) % _samples.Length;
                _sampleCount = Math.Min(_sampleCount + 1, _samples.Length);
            }
            else
            {
                LastClothStepMs = 0f;
            }

            ClothCollisionHits = totalHits;
        }

        public List<ClothAuditReport> RunGeometryAudit()
        {
            var reports = new List<ClothAuditReport>(_clothSolvers.Count);
            float thickness = _manifest?.physics?.xpbdCloth?.thickness ?? 0.011f;
            for (int i = 0; i < _clothSolvers.Count; i++)
            {
                reports.Add(_clothSolvers[i].Audit(_colliders.ActiveCapsules, thickness, _root.transform.forward));
            }
            return reports;
        }

        /// <summary>
        /// v22.12-fix1 QA-only real skinned-mesh vertex penetration audit (0 runtime cost unless /physics/mesh-audit is called).
        /// Bakes live SkinnedMeshRenderer vertices after SpringBone solve and tests cloth/skirt vertices against
        /// real un-shrunk Pelvis/Thigh/Calf surface capsules (85th-percentile fitted body mesh, 0 fake shrink).
        /// </summary>
        public string AuditWuwaSkinnedMeshPenetrationJson()
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            if (_disposed || _root == null)
                return "{\"ok\":false,\"error\":\"no_root\"}";

            var auditCaps = new List<TaperedCapsule>(6);
            _colliders.BuildWuwaAuditBodyCapsules(auditCaps);
            float pelvisY = _colliders.Pelvis != null
                ? _colliders.Pelvis.position.y
                : (auditCaps.Count > 0 ? auditCaps[0].A.y : 0.85f);

            var skirtBones = new HashSet<Transform>();
            var clothBones = new HashSet<Transform>();
            _springRig.CollectWuwaSkirtAndClothBones(skirtBones, clothBones);
            bool spcrActive = _wuwaSpcrSkirt != null && _wuwaSpcrSkirt.IsActive;
            if (spcrActive)
                _wuwaSpcrSkirt.CollectSkirtBones(skirtBones, clothBones);

            int skirtTotal = 0, skirtPen = 0, skirtThighPen = 0, skirtCalfPen = 0;
            float skirtMaxMm = 0f, skirtSumMm = 0f;
            float skirtThighMaxMm = 0f, skirtCalfMaxMm = 0f;
            float maxSkirtVertAbovePelvisCm = -999f;
            int clothTotal = 0, clothPen = 0;
            float clothMaxMm = 0f, clothSumMm = 0f;
            var bonePenCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            var bonePenMaxMm = new Dictionary<string, float>(StringComparer.Ordinal);

            // Threshold > 2.0mm avoids sub-millimeter numerical grazing.
            const float penThresholdM = 0.002f;

            SkinnedMeshRenderer[] smrs = _root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            Mesh baked = new Mesh();
            try
            {
                for (int si = 0; si < smrs.Length; si++)
                {
                    SkinnedMeshRenderer smr = smrs[si];
                    if (smr == null || !smr.enabled || !smr.gameObject.activeInHierarchy || smr.sharedMesh == null) continue;
                    Transform[] bones = smr.bones;
                    if (bones == null || bones.Length == 0) continue;

                    bool[] isSkirtB = new bool[bones.Length];
                    bool[] isClothB = new bool[bones.Length];
                    bool anyTarget = false;
                    for (int bi = 0; bi < bones.Length; bi++)
                    {
                        Transform b = bones[bi];
                        if (b == null) continue;
                        if (skirtBones.Contains(b)) { isSkirtB[bi] = true; isClothB[bi] = true; anyTarget = true; }
                        else if (clothBones.Contains(b)) { isClothB[bi] = true; anyTarget = true; }
                        else
                        {
                            // Fallback by bone name when DESKPET_WUWA_ANTICLIP=0 (so Before vs After audit evaluates the exact same vertex set!)
                            string bl = b.name.ToLowerInvariant();
                            if (bl.IndexOf("skirt", StringComparison.Ordinal) >= 0)
                            {
                                isSkirtB[bi] = true; isClothB[bi] = true; anyTarget = true;
                            }
                            else if (bl.IndexOf("piao", StringComparison.Ordinal) >= 0 || bl.IndexOf("cloth", StringComparison.Ordinal) >= 0)
                            {
                                isClothB[bi] = true; anyTarget = true;
                            }
                        }
                    }
                    if (!anyTarget) continue;

                    Mesh srcMesh = smr.sharedMesh;
                    int vCount = srcMesh.vertexCount;
                    var bonesPerVert = srcMesh.GetBonesPerVertex();
                    if (bonesPerVert.Length != vCount) continue;
                    var allWeights = srcMesh.GetAllBoneWeights();

                    baked.Clear();
                    smr.BakeMesh(baked, false);
                    Vector3[] verts = baked.vertices;
                    if (verts == null || verts.Length != vCount) continue;
                    Matrix4x4 l2w = smr.transform.localToWorldMatrix;

                    int cursor = 0;
                    for (int vi = 0; vi < vCount; vi++)
                    {
                        int nW = bonesPerVert[vi];
                        float wSkirt = 0f, wCloth = 0f;
                        int domBone = -1;
                        float domW = 0f;
                        for (int wi = 0; wi < nW; wi++)
                        {
                            BoneWeight1 bw = allWeights[cursor++];
                            if ((uint)bw.boneIndex >= (uint)bones.Length) continue;
                            if (isSkirtB[bw.boneIndex]) wSkirt += bw.weight;
                            if (isClothB[bw.boneIndex])
                            {
                                wCloth += bw.weight;
                                if (bw.weight > domW) { domW = bw.weight; domBone = bw.boneIndex; }
                            }
                        }
                        if (wCloth < 0.35f) continue;

                        float3 wp = l2w.MultiplyPoint3x4(verts[vi]);
                        float bestDepth = 0f;
                        float bestThighDepth = 0f;
                        float bestCalfDepth = 0f;
                        for (int c = 0; c < auditCaps.Count; c++)
                        {
                            TaperedCapsule cap = auditCaps[c];
                            float3 ab = cap.B - cap.A;
                            float abLenSq = math.dot(ab, ab);
                            float u = abLenSq > 1e-6f ? math.saturate(math.dot(wp - cap.A, ab) / abLenSq) : 0f;
                            float3 closest = cap.A + ab * u;
                            float capR = math.lerp(cap.RadiusA, cap.RadiusB, u);
                            float depth = capR - math.length(wp - closest);
                            if (depth > bestDepth) bestDepth = depth;
                            if (cap.Kind == 1 && depth > bestThighDepth) bestThighDepth = depth;
                            if (cap.Kind == 2 && depth > bestCalfDepth) bestCalfDepth = depth;
                        }

                        clothTotal++;
                        if (bestDepth > penThresholdM)
                        {
                            clothPen++;
                            float mm = bestDepth * 1000f;
                            clothSumMm += mm;
                            if (mm > clothMaxMm) clothMaxMm = mm;
                        }
                        if (wSkirt >= 0.35f)
                        {
                            skirtTotal++;
                            float vertAboveCm = (wp.y - pelvisY) * 100f;
                            if (vertAboveCm > maxSkirtVertAbovePelvisCm) maxSkirtVertAbovePelvisCm = vertAboveCm;
                            if (bestDepth > penThresholdM)
                            {
                                skirtPen++;
                                float mm = bestDepth * 1000f;
                                skirtSumMm += mm;
                                if (mm > skirtMaxMm) skirtMaxMm = mm;
                                if (domBone >= 0 && bones[domBone] != null)
                                {
                                    string bn = bones[domBone].name;
                                    bonePenCounts.TryGetValue(bn, out int cnt);
                                    bonePenCounts[bn] = cnt + 1;
                                    bonePenMaxMm.TryGetValue(bn, out float mx);
                                    if (mm > mx) bonePenMaxMm[bn] = mm;
                                }
                            }
                            if (bestThighDepth > penThresholdM)
                            {
                                skirtThighPen++;
                                float tmm = bestThighDepth * 1000f;
                                if (tmm > skirtThighMaxMm) skirtThighMaxMm = tmm;
                            }
                            if (bestCalfDepth > penThresholdM)
                            {
                                skirtCalfPen++;
                                float cmm = bestCalfDepth * 1000f;
                                if (cmm > skirtCalfMaxMm) skirtCalfMaxMm = cmm;
                            }
                        }
                    }
                }
            }
            finally
            {
                UnityEngine.Object.Destroy(baked);
            }
            if (maxSkirtVertAbovePelvisCm < -900f) maxSkirtVertAbovePelvisCm = 0f;

            float frontMaxDevDeg, frontMeanDevDeg;
            int frontJointCount;
            float maxSkirtTailAbovePelvisCm, maxFrontTailAbovePelvisCm, maxUpwardSegmentDeg, maxChainKinkDeg;
            string worstUpwardBone, worstKinkBone;
            string worstJitterBone;
            float maxClothJitterDeg;
            if (spcrActive)
            {
                frontJointCount = _wuwaSpcrSkirt.MeasureFrontSkirtDeviation(out frontMaxDevDeg, out frontMeanDevDeg);
                _wuwaSpcrSkirt.MeasureSkirtGeometryHealth(
                    pelvisY,
                    out maxSkirtTailAbovePelvisCm,
                    out maxFrontTailAbovePelvisCm,
                    out maxUpwardSegmentDeg,
                    out worstUpwardBone,
                    out maxChainKinkDeg,
                    out worstKinkBone);
                string spcrJitterBone;
                float spcrJitter = _wuwaSpcrSkirt.MeasureClothJitter(out spcrJitterBone);
                string springJitterBone;
                float springJitter = _springRig.MeasureWuwaClothJitter(out springJitterBone);
                if (spcrJitter >= springJitter)
                {
                    maxClothJitterDeg = spcrJitter;
                    worstJitterBone = spcrJitterBone;
                }
                else
                {
                    maxClothJitterDeg = springJitter;
                    worstJitterBone = springJitterBone;
                }
            }
            else
            {
                frontJointCount = _springRig.MeasureWuwaFrontSkirtDeviation(out frontMaxDevDeg, out frontMeanDevDeg);
                _springRig.MeasureWuwaSkirtGeometryHealth(
                    pelvisY,
                    out maxSkirtTailAbovePelvisCm,
                    out maxFrontTailAbovePelvisCm,
                    out maxUpwardSegmentDeg,
                    out worstUpwardBone,
                    out maxChainKinkDeg,
                    out worstKinkBone);
                maxClothJitterDeg = _springRig.MeasureWuwaClothJitter(out worstJitterBone);
            }
            float maxClothAbovePelvisCm = Mathf.Max(maxSkirtTailAbovePelvisCm, maxSkirtVertAbovePelvisCm);

            float skirtRate = skirtTotal > 0 ? (100f * skirtPen / skirtTotal) : 0f;
            float skirtMeanMm = skirtPen > 0 ? (skirtSumMm / skirtPen) : 0f;
            float clothRate = clothTotal > 0 ? (100f * clothPen / clothTotal) : 0f;
            float clothMeanMm = clothPen > 0 ? (clothSumMm / clothPen) : 0f;

            var topBones = new List<KeyValuePair<string, int>>(bonePenCounts);
            topBones.Sort((a, b) => b.Value.CompareTo(a.Value));
            var sbTop = new System.Text.StringBuilder();
            for (int ti = 0; ti < Math.Min(6, topBones.Count); ti++)
            {
                if (ti > 0) sbTop.Append(", ");
                string bn = topBones[ti].Key;
                sbTop.Append(bn).Append(':').Append(topBones[ti].Value)
                     .Append('(').Append(bonePenMaxMm[bn].ToString("F0", inv)).Append("mm)");
            }

            // Scan all skeleton transforms for NaN/Infinity coordinates (QA safety check, 0 runtime cost outside audit).
            int nonFiniteBoneCount = 0;
            Transform[] allAuditBones = _root.GetComponentsInChildren<Transform>(true);
            for (int bi = 0; bi < allAuditBones.Length; bi++)
            {
                Transform bt = allAuditBones[bi];
                if (bt == null) continue;
                Vector3 bp = bt.position;
                Quaternion br = bt.rotation;
                if (float.IsNaN(bp.x) || float.IsNaN(bp.y) || float.IsNaN(bp.z) ||
                    float.IsInfinity(bp.x) || float.IsInfinity(bp.y) || float.IsInfinity(bp.z) ||
                    float.IsNaN(br.x) || float.IsNaN(br.y) || float.IsNaN(br.z) || float.IsNaN(br.w) ||
                    float.IsInfinity(br.x) || float.IsInfinity(br.y) || float.IsInfinity(br.z) || float.IsInfinity(br.w))
                {
                    nonFiniteBoneCount++;
                }
            }

            string engineLabel = spcrActive ? "spcr" : (_springRig.WuwaAntiClipJointCount > 0 ? "spring" : "default");

            return string.Format(inv,
                "{{\"ok\":true,\"wuwaAntiClipActive\":{0},\"auditCapsuleCount\":{1}," +
                "\"skirtVertexTotal\":{2},\"skirtPenetratingVerts\":{3},\"skirtPenetrationRatePct\":{4:F2}," +
                "\"skirtMaxPenetrationMm\":{5:F2},\"skirtMeanPenetrationMm\":{6:F2}," +
                "\"skirtThighPenetratingVerts\":{7},\"skirtThighMaxPenetrationMm\":{8:F2}," +
                "\"skirtCalfPenetratingVerts\":{9},\"skirtCalfMaxPenetrationMm\":{10:F2}," +
                "\"clothVertexTotal\":{11},\"clothPenetratingVerts\":{12},\"clothPenetrationRatePct\":{13:F2}," +
                "\"clothMaxPenetrationMm\":{14:F2},\"clothMeanPenetrationMm\":{15:F2}," +
                "\"frontSkirtJointCount\":{16},\"frontSkirtMaxDevDeg\":{17:F2},\"frontSkirtMeanDevDeg\":{18:F2}," +
                "\"maxClothAbovePelvisCm\":{19:F2},\"maxSkirtTailAbovePelvisCm\":{20:F2}," +
                "\"maxFrontTailAbovePelvisCm\":{21:F2},\"maxSkirtVertAbovePelvisCm\":{22:F2}," +
                "\"maxUpwardSegmentDeg\":{23:F2},\"worstUpwardBone\":\"{24}\"," +
                "\"maxChainKinkDeg\":{25:F2},\"worstKinkBone\":\"{26}\"," +
                "\"maxClothJitterDeg\":{27:F2},\"worstJitterBone\":\"{28}\"," +
                "\"topSkirtPenBones\":\"{29}\"," +
                "\"physicsEngine\":\"{30}\",\"spcrActive\":{31}," +
                "\"spcrControllerCount\":{32},\"spcrPointCount\":{33},\"spcrSurfaceFaceCount\":{34}," +
                "\"spcrColliderCount\":{35},\"spcrStepMs\":{36:F3},\"springStepMs\":{37:F3}," +
                "\"spcrChainCount\":{38},\"spcrClosedLoopCount\":{39},\"spcrPanelSummary\":\"{40}\"," +
                "\"nonFiniteBoneCount\":{41}",
                _springRig.WuwaAntiClipJointCount > 0 ? "true" : "false",
                auditCaps.Count,
                skirtTotal, skirtPen, skirtRate,
                skirtMaxMm, skirtMeanMm,
                skirtThighPen, skirtThighMaxMm,
                skirtCalfPen, skirtCalfMaxMm,
                clothTotal, clothPen, clothRate,
                clothMaxMm, clothMeanMm,
                frontJointCount, frontMaxDevDeg, frontMeanDevDeg,
                maxClothAbovePelvisCm, maxSkirtTailAbovePelvisCm,
                maxFrontTailAbovePelvisCm, maxSkirtVertAbovePelvisCm,
                maxUpwardSegmentDeg, worstUpwardBone ?? "",
                maxChainKinkDeg, worstKinkBone ?? "",
                maxClothJitterDeg, worstJitterBone ?? "",
                sbTop.ToString(),
                engineLabel,
                spcrActive ? "true" : "false",
                spcrActive ? _wuwaSpcrSkirt.ControllerCount : 0,
                spcrActive ? _wuwaSpcrSkirt.PointCount : 0,
                spcrActive ? _wuwaSpcrSkirt.SurfaceFaceCount : 0,
                spcrActive ? _wuwaSpcrSkirt.ColliderCount : 0,
                spcrActive ? _wuwaSpcrSkirt.LastStepMs : 0f,
                LastSpringStepMs,
                spcrActive ? _wuwaSpcrSkirt.ChainCount : 0,
                spcrActive ? _wuwaSpcrSkirt.ClosedLoopPanelCount : 0,
                spcrActive ? (_wuwaSpcrSkirt.PanelTopologySummary ?? "") : "",
                nonFiniteBoneCount) + "}";
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            for (int i = 0; i < _clothSolvers.Count; i++)
            {
                _clothSolvers[i]?.Dispose();
            }
            _clothSolvers.Clear();
            _wuwaSpcrSkirt?.Dispose();
            _wuwaSpcrSkirt = null;
            _springRig.Clear();
            _claimedBones.Clear();
        }

        private static List<Regex> CompilePatterns(List<string> patterns)
        {
            var list = new List<Regex>();
            if (patterns == null) return list;
            for (int i = 0; i < patterns.Count; i++)
            {
                string p = patterns[i];
                if (string.IsNullOrEmpty(p)) continue;
                try { list.Add(new Regex(p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)); }
                catch (ArgumentException ex) { Debug.LogWarning($"[CompositePhysicsRig] Invalid regex '{p}': {ex.Message}"); }
            }
            return list;
        }

        private static bool MatchesAny(string input, List<Regex> regexes)
        {
            if (string.IsNullOrEmpty(input) || regexes == null) return false;
            for (int i = 0; i < regexes.Count; i++)
                if (regexes[i].IsMatch(input)) return true;
            return false;
        }
    }
}
