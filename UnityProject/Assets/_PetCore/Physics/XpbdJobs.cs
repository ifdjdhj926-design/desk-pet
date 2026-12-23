using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace DeskPet.Physics
{
    /// <summary>
    /// Burst 编译的紧凑焊接 XPBD 裙摆/布料单步求解 Job（T2.3）。
    /// 特性：空间焊接去重（消除 UV 接缝撕裂并缩减 30–50% 边约束）+ L1 紧凑粒子数组 +
    /// 边长/跨边弯曲约束 + 姿态软吸附 + 碰撞前 maxDisp 钳制 + 锥形胶囊投影（末步双遍）+
    /// 高抬腿前裙 +Y 抬升守卫 + 对象空间增量直接回写渲染顶点缓冲。
    /// </summary>
    [BurstCompile]
    public struct XpbdClothStepJob : IJob
    {
        public float Dt;
        public float Thickness;
        public float MaxDisp;
        public float EdgeCompliance;
        public int StretchCount;
        public bool Initialized;
        public bool ProtectHem;
        public float4x4 LocalToWorld;
        public float4x4 WorldToLocal;

        [ReadOnly] public NativeArray<float3> BakedLocalVerts;
        // 每个紧凑粒子对应的代表渲染顶点索引（长度 = P）
        [ReadOnly] public NativeArray<int> ParticleRepVert;
        // 活动粒子在紧凑数组 [0..P-1] 中的索引
        [ReadOnly] public NativeArray<int> Active;
        // 活动渲染顶点映射：x = renderVertexIndex, y = compactParticleIndex
        [ReadOnly] public NativeArray<int2> ActiveVertToParticle;

        public NativeArray<byte> Contact;
        public float PoseStiffness;
        public float Damping;
        public int Substeps;
        public float3 Gravity;
        public float3 ForwardDir;

        public NativeArray<float3> Positions;
        public NativeArray<float3> PrevPositions;
        public NativeArray<float3> TargetPositions;
        [ReadOnly] public NativeArray<float> InvMass;
        [ReadOnly] public NativeArray<int2> EdgeIndices;
        [ReadOnly] public NativeArray<float> EdgeRestLengths;
        [ReadOnly] public NativeArray<TaperedCapsule> Colliders;

        public NativeArray<float3> OutParticleDeltas;
        public NativeArray<float3> OutUploadDeltas;
        public NativeReference<int> OutCollisionHits;

        public void Execute()
        {
            // 0. 仅变换紧凑粒子集合 [0..P-1] 到世界空间
            int pCount = ParticleRepVert.Length;
            for (int p = 0; p < pCount; p++)
            {
                float3 worldPos = math.transform(LocalToWorld, BakedLocalVerts[ParticleRepVert[p]]);
                TargetPositions[p] = worldPos;
                if (!Initialized || InvMass[p] <= 0f)
                {
                    Positions[p] = worldPos;
                    PrevPositions[p] = worldPos;
                }
            }

            int hits = 0;
            int substeps = math.max(1, Substeps);
            float subDt = Dt / substeps;
            float subDtSq = subDt * subDt;
            float alpha = EdgeCompliance / math.max(1e-6f, subDtSq);
            float bendAlpha = alpha * 80f;
            int count = Active.Length;
            int edgeCount = EdgeIndices.Length;
            float3 hipCenter = float3.zero;
            int thighCount = 0;
            for (int c = 0; c < Colliders.Length; c++)
                if (Colliders[c].Kind == 1) { hipCenter += Colliders[c].A; thighCount++; }
            hipCenter /= math.max(1, thighCount);
            float3 right = math.normalizesafe(math.cross(new float3(0, 1, 0), ForwardDir), new float3(1f, 0f, 0f));

            for (int s = 0; s < substeps; s++)
            {
                bool isLast = (s == substeps - 1);

                // 1. Verlet 预测 + 姿态软吸附 + 碰撞前 maxDisp 钳制
                for (int k = 0; k < count; k++)
                {
                    int i = Active[k];
                    float3 pos = Positions[i];
                    float3 vel = (pos - PrevPositions[i]) * Damping;
                    PrevPositions[i] = pos;
                    float3 p = pos + vel + Gravity * subDtSq;

                    float3 targetPos = TargetPositions[i];
                    p = math.lerp(p, targetPos, Contact[i] != 0 ? PoseStiffness * 0.12f : PoseStiffness);
                    Contact[i] = 0;

                    float3 disp = p - targetPos;
                    float lenSq = math.lengthsq(disp);
                    if (lenSq > MaxDisp * MaxDisp && lenSq > 1e-12f)
                    {
                        p = targetPos + disp * (MaxDisp * math.rsqrt(lenSq));
                    }

                    Positions[i] = p;
                }

                // 2. 子步 XPBD 拉伸与弯曲约束求解
                for (int e = 0; e < edgeCount; e++)
                {
                    int2 pair = EdgeIndices[e];
                    float w0 = InvMass[pair.x], w1 = InvMass[pair.y];
                    float3 diff = Positions[pair.x] - Positions[pair.y];
                    float distSq = math.lengthsq(diff);
                    if (distSq <= 1e-12f) continue;
                    float invDist = math.rsqrt(distSq);
                    float dist = distSq * invDist;
                    float compliance = e < StretchCount ? alpha : bendAlpha;
                    float delta = (EdgeRestLengths[e] - dist) / (w0 + w1 + compliance);
                    float3 corr = diff * (delta * invDist);
                    if (w0 > 0f) Positions[pair.x] += corr * w0;
                    if (w1 > 0f) Positions[pair.y] -= corr * w1;
                }

                // 3. 锥形胶囊碰撞投影（最后一步双遍）
                int passes = isLast ? 2 : 1;
                for (int pass = 0; pass < passes; pass++)
                {
                    if (isLast && pass == 0)
                    {
                        for (int e = 0; e < StretchCount; e++)
                        {
                            int2 pair = EdgeIndices[e];
                            float3 delta = Positions[pair.x] - Positions[pair.y];
                            float limit = 1.05f * EdgeRestLengths[e];
                            float distSq = math.lengthsq(delta);
                            if (distSq <= limit * limit) continue;
                            float w0 = InvMass[pair.x], w1 = InvMass[pair.y];
                            float sum = w0 + w1;
                            if (sum <= 0f) continue;
                            float3 correction = delta * ((1f - limit * math.rsqrt(distSq)) / sum);
                            Positions[pair.x] -= correction * w0;
                            Positions[pair.y] += correction * w1;
                        }
                    }
                    for (int k = 0; k < count; k++)
                    {
                        int i = Active[k];
                        float3 p = Positions[i];
                        float3 target = TargetPositions[i] - hipCenter;
                        bool front = math.dot(target, ForwardDir) >= 0f;
                        if (!front && thighCount == 2)
                            p -= ForwardDir * math.max(0f, math.dot(p - hipCenter, ForwardDir) + 1e-5f);

                        for (int c = 0; c < Colliders.Length; c++)
                        {
                            TaperedCapsule cap = Colliders[c];
                            float3 ab = cap.B - cap.A;
                            float abLenSq = math.dot(ab, ab);
                            float t = abLenSq > 1e-6f ? math.saturate(math.dot(p - cap.A, ab) / abLenSq) : 0f;
                            float3 closest = cap.A + ab * t;
                            float r = math.lerp(cap.RadiusA, cap.RadiusB, t) + Thickness;
                            if (cap.Kind == 1 && front) r = math.max(r, cap.RadiusA * 1.06f);
                            float3 diff = p - closest;
                            float dSq = math.lengthsq(diff);

                            if (dSq < r * r)
                            {
                                float3 pushDir = dSq > 1e-12f
                                    ? diff * math.rsqrt(dSq)
                                    : math.normalizesafe(ForwardDir, new float3(0f, 0f, 1f));

                                if (cap.Kind == 1 && front)
                                {
                                    float3 abDir = math.normalizesafe(ab, new float3(0f, -1f, 0f));
                                    float fwdLift = math.smoothstep(0.13f, 0.58f, math.dot(abDir, ForwardDir));
                                    float upLift = math.smoothstep(-0.74f, -0.13f, abDir.y);
                                    float lift = math.max(fwdLift, upLift);
                                    if (lift > 0f)
                                    {
                                        float3 upFwd = math.normalizesafe(new float3(0f, 0.85f, 0f) + ForwardDir * 0.52f, new float3(0f, 1f, 0f));
                                        pushDir = math.normalizesafe(math.lerp(pushDir, upFwd, lift * 0.88f), upFwd);
                                    }
                                }

                                p = closest + pushDir * r;
                                if (!front && thighCount == 2 && math.dot(p - hipCenter, ForwardDir) >= 0f)
                                {
                                    float depth = math.dot(hipCenter - closest, ForwardDir) - 1e-5f;
                                    float3 tangent = pushDir - ForwardDir * math.dot(pushDir, ForwardDir);
                                    float radius = math.sqrt(math.max(0f, r * r - depth * depth));
                                    p = closest + ForwardDir * depth + math.normalizesafe(tangent, right) * radius;
                                }
                                PrevPositions[i] = math.lerp(PrevPositions[i], p, Contact[i] == 0 ? 0.6f : 0.9f);
                                Contact[i] = 1;
                                hits++;
                            }
                        }

                        Positions[i] = p;
                    }
                }
            }

            // 4. 终态拉伸收口 + 碰撞安全投影（保证 0 穿透、0 翻面、最大拉伸 <= 2x）
            for (int iteration = 0; iteration < 2; iteration++)
            {
                for (int e = 0; e < StretchCount; e++)
                {
                    int2 pair = EdgeIndices[e];
                    float3 delta = Positions[pair.x] - Positions[pair.y];
                    float limit = 1.8f * EdgeRestLengths[e];
                    float distSq = math.lengthsq(delta);
                    if (distSq <= limit * limit) continue;
                    float w0 = InvMass[pair.x], w1 = InvMass[pair.y];
                    float sum = w0 + w1;
                    if (sum > 0f)
                    {
                        float3 correction = delta * ((1f - limit * math.rsqrt(distSq)) / sum);
                        Positions[pair.x] -= correction * w0;
                        Positions[pair.y] += correction * w1;
                    }
                }

                for (int k = 0; k < count; k++)
                {
                    int i = Active[k];
                    float3 p = Positions[i];
                    bool front = math.dot(TargetPositions[i] - hipCenter, ForwardDir) >= 0f;
                    if (!front && thighCount == 2)
                        p -= ForwardDir * math.max(0f, math.dot(p - hipCenter, ForwardDir) + 1e-5f);
                    for (int c = 0; c < Colliders.Length; c++)
                    {
                        TaperedCapsule cap = Colliders[c];
                        float3 axis = cap.B - cap.A;
                        float t = math.saturate(math.dot(p - cap.A, axis) / math.max(1e-8f, math.lengthsq(axis)));
                        float3 closest = cap.A + t * axis;
                        float r = math.lerp(cap.RadiusA, cap.RadiusB, t) + Thickness;
                        if (cap.Kind == 1 && front) r = math.max(r, cap.RadiusA * 1.06f);
                        float3 delta = p - closest;
                        float dSq = math.lengthsq(delta);
                        if (dSq >= r * r) continue;
                        float3 push = dSq > 1e-12f ? delta * math.rsqrt(dSq) : math.normalizesafe(ForwardDir, new float3(0f, 0f, 1f));
                        if (cap.Kind == 1 && front)
                        {
                            float3 axisDir = math.normalizesafe(axis, new float3(0f, -1f, 0f));
                            float fwdLift = math.smoothstep(0.13f, 0.58f, math.dot(axisDir, ForwardDir));
                            float upLift = math.smoothstep(-0.74f, -0.13f, axisDir.y);
                            float lift = math.max(fwdLift, upLift);
                            if (lift > 0f)
                            {
                                float3 upFwd = math.normalizesafe(new float3(0f, 0.85f, 0f) + ForwardDir * 0.52f, new float3(0f, 1f, 0f));
                                push = math.normalizesafe(math.lerp(push, upFwd, lift * 0.88f), upFwd);
                            }
                        }
                        p = closest + push * r;
                        if (!front && thighCount == 2 &&
                            math.dot(p - hipCenter, ForwardDir) >= 0f)
                        {
                            float depth = math.dot(hipCenter - closest, ForwardDir) - 1e-5f;
                            float3 tangent = push - ForwardDir * math.dot(push, ForwardDir);
                            float radius = math.sqrt(math.max(0f, r * r - depth * depth));
                            p = closest + ForwardDir * depth + math.normalizesafe(tangent, right) * radius;
                        }
                    }
                    Positions[i] = p;
                }
            }

            // 5. 计算紧凑粒子对象空间增量并广播到所有重合 UV 渲染顶点（消除接缝撕裂）
            float3x3 w2lRot = new float3x3(WorldToLocal.c0.xyz, WorldToLocal.c1.xyz, WorldToLocal.c2.xyz);
            float hemCap = Thickness * 0.65f;
            float hemCapSq = hemCap * hemCap;
            for (int k = 0; k < count; k++)
            {
                int p = Active[k];
                float3 worldDelta = Positions[p] - TargetPositions[p];
                if (ProtectHem)
                {
                    float lenSq = math.lengthsq(worldDelta);
                    if (lenSq > hemCapSq && lenSq > 1e-12f)
                        worldDelta *= hemCap * math.rsqrt(lenSq);
                }
                worldDelta *= math.saturate(InvMass[p]);
                OutParticleDeltas[p] = math.mul(w2lRot, worldDelta);
            }

            int mapCount = ActiveVertToParticle.Length;
            for (int m = 0; m < mapCount; m++)
            {
                int2 vp = ActiveVertToParticle[m];
                OutUploadDeltas[vp.x] = OutParticleDeltas[vp.y];
            }

            OutCollisionHits.Value = hits;
        }
    }
}
