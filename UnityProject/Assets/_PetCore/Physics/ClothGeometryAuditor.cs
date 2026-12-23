using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;

namespace DeskPet.Physics
{
    [Serializable]
    public sealed class ClothAuditReport
    {
        public int vertexCount;
        public int freeVertices;
        public int stretchConstraints;
        public int bendConstraints;
        public float maxDisp;
        public int overStretchCount;
        public int overStretchAtAnchor;
        public int frontVertices;
        public int rearVertices;
        public int rearFlipCount;
        public int frontThighUnder9cm;
        public float minFrontThighDistance = -1f;
        public int penetrationCount;
        public float maxPenetrationMm;
        public float maxEdgeStretchRatio;
        public bool passed;
    }

    /// <summary>
    /// 布料几何离线/运行时审计器（T2.4）：检查解算后顶点的胶囊穿模数、最大穿透深度与边拉伸比。
    /// </summary>
    public static class ClothGeometryAuditor
    {
        // The unmodified skinned pose defines front/back, even after a vertex crosses the plane.
        public static void CheckThighs(ClothAuditReport report, NativeArray<float3> positions,
            NativeArray<float3> targets, NativeArray<int> active, List<TaperedCapsule> caps, float3 forward)
        {
            float3 center = float3.zero;
            int thighs = 0;
            foreach (var cap in caps)
                if (cap.Kind == 1) { center += cap.A; thighs++; }
            if (thighs != 2) return;
            center *= 0.5f;
            foreach (int i in active)
            {
                float3 p = positions[i];
                if (math.dot(targets[i] - center, forward) < 0f)
                {
                    report.rearVertices++;
                    if (math.dot(p - center, forward) > 0f) report.rearFlipCount++;
                    continue;
                }
                report.frontVertices++;
                float nearest = float.MaxValue;
                float underThresholdDepth = 0f;
                foreach (var cap in caps)
                {
                    if (cap.Kind != 1) continue;
                    float3 axis = cap.B - cap.A;
                    float t = math.saturate(math.dot(p - cap.A, axis) / math.max(1e-8f, math.lengthsq(axis)));
                    nearest = math.min(nearest, math.distance(p, cap.A + t * axis));
                }
                if (nearest < 0.09f)
                {
                    report.frontThighUnder9cm++;
                    underThresholdDepth = math.max(underThresholdDepth, 0.09f - nearest);
                }
                report.maxPenetrationMm = math.max(report.maxPenetrationMm, underThresholdDepth * 1000f);
                if (report.minFrontThighDistance < 0 || nearest < report.minFrontThighDistance)
                    report.minFrontThighDistance = nearest;
            }
            report.passed &= report.rearFlipCount == 0 && report.frontThighUnder9cm == 0;
        }

        public static ClothAuditReport Audit(
            NativeArray<float3> positions,
            NativeArray<float> invMass,
            NativeArray<int2> edges,
            NativeArray<float> restLengths,
            List<TaperedCapsule> colliders,
            float thickness)
        {
            var report = new ClothAuditReport
            {
                vertexCount = positions.IsCreated ? positions.Length : 0,
                maxEdgeStretchRatio = 1f,
            };

            if (!positions.IsCreated || positions.Length == 0)
            {
                report.passed = true;
                return report;
            }

            float maxPen = 0f;
            int penCount = 0;

            if (colliders != null && colliders.Count > 0)
            {
                for (int i = 0; i < positions.Length; i++)
                {
                    if (invMass.IsCreated && invMass[i] <= 0f) continue;
                    float3 p = positions[i];
                    bool penetrated = false;
                    for (int c = 0; c < colliders.Count; c++)
                    {
                        TaperedCapsule cap = colliders[c];
                        float3 ab = cap.B - cap.A;
                        float abLenSq = math.dot(ab, ab);
                        float t = abLenSq > 1e-6f ? math.saturate(math.dot(p - cap.A, ab) / abLenSq) : 0f;
                        float3 closest = cap.A + ab * t;
                        // 必须与 XpbdClothStepJob 的投影半径完全一致（lerp(RadiusA,RadiusB,t) + Thickness），
                        // 否则审计半径比真实解算小一半，穿模会被漏报（假绿）。
                        float r = math.lerp(cap.RadiusA, cap.RadiusB, t) + thickness;
                        float d = math.length(p - closest);
                        if (d < r - 1e-6f)
                        {
                            if (!penetrated) penCount++;
                            penetrated = true;
                            float depth = r - d;
                            if (depth > maxPen) maxPen = depth;
                        }
                    }
                }
            }

            float maxStretch = 1f;
            if (edges.IsCreated && restLengths.IsCreated)
            {
                for (int e = 0; e < edges.Length; e++)
                {
                    float rest = restLengths[e];
                    if (rest <= 1e-5f) continue;
                    int2 pair = edges[e];
                    float dist = math.length(positions[pair.x] - positions[pair.y]);
                    float ratio = dist / rest;
                    if (ratio > 2f)
                    {
                        report.overStretchCount++;
                        if (invMass.IsCreated && (invMass[pair.x] <= 0 || invMass[pair.y] <= 0))
                            report.overStretchAtAnchor++;
                    }
                    if (ratio > maxStretch) maxStretch = ratio;
                }
            }

            report.penetrationCount = penCount;
            report.maxPenetrationMm = maxPen * 1000f;
            report.maxEdgeStretchRatio = maxStretch;
            report.passed = (penCount == 0 && maxStretch <= 2.0f);
            return report;
        }
    }
}
