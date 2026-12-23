// WS4 v22.7 offline physics-geometry tests.
// Compiles the LIVE PetCore C# sources and invokes SpringBoneRigBuilder's private pure-math helpers by
// reflection. No Unity editor / scene / Transform is needed: every tested helper is managed Vector3/Mathf math.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using DeskPet.Loaders;
using DeskPet.Physics;
using SPCR;
using Unity.Mathematics;
using UnityEngine;

internal static class Program
{
    private static int _pass;
    private static int _fail;
    private static readonly List<string> Failures = new List<string>();
    private static readonly Type RigType = typeof(SpringBoneRigBuilder);
    private const BindingFlags StaticAny = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;
    private const BindingFlags InstanceAny = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;
    private static string _repoRoot = "";

    private static void Check(string name, bool ok, string detail = "")
    {
        if (ok) { _pass++; Console.WriteLine("PASS " + name + (detail.Length > 0 ? " :: " + detail : "")); }
        else { _fail++; Failures.Add(name + (detail.Length > 0 ? " :: " + detail : "")); Console.WriteLine("FAIL " + name + (detail.Length > 0 ? " :: " + detail : "")); }
    }

    private static void Near(string name, float actual, float expected, float tol)
    {
        bool ok = !float.IsNaN(actual) && Math.Abs(actual - expected) <= tol;
        Check(name, ok, "actual=" + actual.ToString("F4") + " expected=" + expected.ToString("F4") + " tol=" + tol);
    }

    private static MethodInfo StaticMethod(string name)
    {
        MethodInfo m = RigType.GetMethod(name, StaticAny);
        if (m == null) throw new Exception("SpringBoneRigBuilder helper not found: " + name);
        return m;
    }

    private static bool IsFinite(Vector3 v)
    {
        return !(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z) ||
                 float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z));
    }

    private static float Angle(Vector3 a, Vector3 b)
    {
        return Vector3.Angle(a.normalized, b.normalized);
    }

    private static float Elev(Vector3 d)
    {
        return Mathf.Asin(Mathf.Clamp(d.normalized.y, -1f, 1f)) * Mathf.Rad2Deg;
    }

    // elevation (deg above horizontal) + azimuth (deg from +Z toward +X).
    private static Vector3 Dir(float elevDeg, float azDeg)
    {
        float e = elevDeg * Mathf.Deg2Rad;
        float a = azDeg * Mathf.Deg2Rad;
        return new Vector3(Mathf.Cos(e) * Mathf.Sin(a), Mathf.Sin(e), Mathf.Cos(e) * Mathf.Cos(a));
    }

    private static float Range(System.Random rng, float lo, float hi)
    {
        return lo + (float)rng.NextDouble() * (hi - lo);
    }

    private static object MakeJoint(float maxUpDeg, float slackDeg)
    {
        Type jt = RigType.GetNestedType("SpringJoint", BindingFlags.NonPublic);
        if (jt == null) throw new Exception("SpringJoint nested type not found");
        object j = Activator.CreateInstance(jt, true);
        jt.GetField("AntiFlipMaxUpDeg", InstanceAny).SetValue(j, maxUpDeg);
        jt.GetField("AntiFlipSlackDeg", InstanceAny).SetValue(j, slackDeg);
        return j;
    }

    private static Vector3 Resolve(Vector3 dir, Vector3 restDir, Vector3 axis, float coneDeg, bool antiFlip, float maxUp, float slack)
    {
        return (Vector3)StaticMethod("ResolveConeAndAntiFlip").Invoke(null, new object[] { dir, restDir, axis, coneDeg, antiFlip, maxUp, slack });
    }

    private static Vector3 ResolveTail(Vector3 tail, Vector3 head, Vector3 restDir, Vector3 axis, float coneDeg, float boneLen, bool antiFlip, float maxUp, float slack)
    {
        return (Vector3)StaticMethod("ResolveConeAndAntiFlipTail").Invoke(null, new object[] { tail, head, restDir, axis, coneDeg, boneLen, antiFlip, maxUp, slack });
    }

    private static Vector3 ClampCone(Vector3 dir, Vector3 axis, float coneDeg)
    {
        return (Vector3)StaticMethod("ClampToCone").Invoke(null, new object[] { dir, axis, coneDeg });
    }

    private static Vector3 ClampTailCone(Vector3 tail, Vector3 head, Vector3 axis, float coneDeg, float boneLen)
    {
        return (Vector3)StaticMethod("ClampTailToCone").Invoke(null, new object[] { tail, head, axis, coneDeg, boneLen });
    }

    private static Vector3 ApplyLegacyAntiFlip(Vector3 tail, Vector3 head, Vector3 restDir, object joint)
    {
        return (Vector3)StaticMethod("ApplyAntiFlipHalfSpace").Invoke(null, new object[] { tail, head, restDir, joint });
    }

    private static float CapDeg(Vector3 restDir, float maxUp, float slack)
    {
        return (float)StaticMethod("GetAntiFlipCapDeg").Invoke(null, new object[] { restDir, maxUp, slack });
    }

    private static bool ZZZFirst(bool hair, bool underHead, float f, float lat, float u, float dirF, float upTail)
    {
        return (bool)StaticMethod("IsZZZFrontBangFirstJoint").Invoke(null, new object[] { hair, underHead, f, lat, u, dirF, upTail });
    }

    private static bool ActiveCone(float limitDeg, bool snowbreak, bool zzz)
    {
        return (bool)StaticMethod("HasActiveConeLimit").Invoke(null, new object[] { limitDeg, snowbreak, zzz });
    }

    private static bool BindLocked(bool skip, int capIndex, int capKind, int restIndex, int restKind)
    {
        return (bool)StaticMethod("IsBindLockedCapsule").Invoke(null, new object[] { skip, capIndex, capKind, restIndex, restKind });
    }

    // ---------------------------------------------------------------- cone / antiFlip order bug

    private static void TestConeCapOrderBug()
    {
        Vector3 restDir = Dir(30f, 0f);
        Vector3 axis = restDir;
        const float coneDeg = 65f, maxUp = 8f, slack = 10f; // cap = max(8, 30 + 10) = 40 deg
        Vector3 input = Dir(85f, 180f); // reverse azimuth, pushed above the cap
        object joint = MakeJoint(maxUp, slack);

        Near("order-bug capDeg(restElev30,maxUp8,slack10)==40", CapDeg(restDir, maxUp, slack), 40f, 1e-4f);

        // Replicate the v22.6 order with the REAL legacy helpers: antiFlip first, then ClampToCone.
        Vector3 legacyTail = ApplyLegacyAntiFlip(input, Vector3.zero, restDir, joint);
        legacyTail = ClampTailCone(legacyTail, Vector3.zero, axis, coneDeg, 1f);
        float legacyElev = Elev(legacyTail);
        Check("order-bug: legacy antiFlip->cone lifts tail above cap", legacyElev > 80f,
            "legacyElev=" + legacyElev.ToString("F3") + "deg (cap=40)");

        Vector3 resolved = Resolve(input, restDir, axis, coneDeg, true, maxUp, slack);
        float outElev = Elev(resolved);
        float outAngle = Angle(resolved, axis);
        Check("order-bug: resolved is unit + finite", IsFinite(resolved) && Math.Abs(resolved.magnitude - 1f) < 1e-4f,
            "|d|=" + resolved.magnitude.ToString("F6"));
        Check("order-bug: result elevation <= cap 40", outElev <= 40f + 0.05f, "elev=" + outElev.ToString("F3"));
        Check("order-bug: result angle to cone axis <= cone 65", outAngle <= coneDeg + 0.05f, "angle=" + outAngle.ToString("F3"));
        Near("order-bug: result sits on the cap boundary (elev 40)", outElev, 40f, 0.1f);
        Near("order-bug: result sits on the cone boundary (65)", outAngle, 65f, 0.1f);
        float az = Mathf.Atan2(resolved.x, resolved.z) * Mathf.Rad2Deg;
        Check("order-bug: intersection keeps the forward hemisphere (+Z) and reverse-azimuth boundary",
            resolved.z > 0f && Math.Abs(Math.Abs(az) - 81.23f) < 0.5f, "az=" + az.ToString("F2"));

        Vector3 again = Resolve(resolved, restDir, axis, coneDeg, true, maxUp, slack);
        Check("order-bug: resolver is idempotent on its own result", (again - resolved).magnitude < 1e-4f,
            "delta=" + (again - resolved).magnitude.ToString("E3"));

        // Point-level wrapper: tail length preserved, both constraints hold for the tail direction.
        Vector3 head = new Vector3(0f, 1f, 0f);
        const float boneLen = 0.1f;
        Vector3 tailIn = head + input * boneLen;
        Vector3 tailOut = ResolveTail(tailIn, head, restDir, axis, coneDeg, boneLen, true, maxUp, slack);
        Vector3 outDir = tailOut - head;
        Near("order-bug tail wrapper preserves bone length", outDir.magnitude, boneLen, 1e-4f);
        Check("order-bug tail wrapper respects cap + cone", Elev(outDir) <= 40f + 0.05f && Angle(outDir, axis) <= coneDeg + 0.05f,
            "elev=" + Elev(outDir).ToString("F3") + " angle=" + Angle(outDir, axis).ToString("F3"));

        // Several reverse-azimuth inputs must all end inside BOTH constraints (old order failed each of them).
        float[] inAz = { 180f, 179f, -179f, 150f, -150f, 120f, -120f };
        int bad = 0;
        string firstBad = "";
        foreach (float a in inAz)
        {
            Vector3 d = Dir(85f, a);
            Vector3 r = Resolve(d, restDir, axis, coneDeg, true, maxUp, slack);
            bool ok = Elev(r) <= 40f + 0.05f && Angle(r, axis) <= coneDeg + 0.05f;
            if (!ok) { bad++; if (firstBad.Length == 0) firstBad = "az=" + a + " elev=" + Elev(r).ToString("F2") + " angle=" + Angle(r, axis).ToString("F2"); }
        }
        Check("order-bug: reverse-azimuth sweep satisfies cap and cone", bad == 0, bad == 0 ? "7/7" : firstBad);
    }

    // ---------------------------------------------------------------- legacy single-constraint compatibility

    private static void TestLegacySingleConstraintCompatibility()
    {
        System.Random rng = new System.Random(20261220);
        int coneBad = 0;
        int antiBad = 0;
        for (int i = 0; i < 300; i++)
        {
            Vector3 restDir = Dir(Range(rng, -60f, 60f), Range(rng, -180f, 180f));
            Vector3 input = Dir(Range(rng, -89f, 89f), Range(rng, -180f, 180f));
            float coneDeg = (i % 3 == 0) ? 25f : 65f;
            // cone only: must be exactly the legacy ClampToCone / ClampTailToCone path
            Vector3 expectedCone = ClampCone(input, restDir, coneDeg).normalized;
            Vector3 actualCone = Resolve(input, restDir, restDir, coneDeg, false, 8f, 10f);
            if ((expectedCone - actualCone).magnitude > 1e-5f) coneBad++;
            Vector3 tail = new Vector3(0.1f, 1.1f, 0f) + input * 0.12f;
            Vector3 expectedTail = ClampTailCone(tail, new Vector3(0.1f, 1.1f, 0f), restDir, coneDeg, 0.12f);
            Vector3 actualTail = ResolveTail(tail, new Vector3(0.1f, 1.1f, 0f), restDir, restDir, coneDeg, 0.12f, false, 8f, 10f);
            if ((expectedTail - actualTail).magnitude > 1e-5f) coneBad++;
        }
        Check("cone-only path is byte-equivalent to legacy ClampToCone/ClampTailToCone (600 cases)", coneBad == 0, "mismatches=" + coneBad);

        object joint = MakeJoint(8f, 10f);
        for (int i = 0; i < 300; i++)
        {
            Vector3 restDir = Dir(Range(rng, -60f, 60f), Range(rng, -180f, 180f));
            Vector3 input = Dir(Range(rng, -89f, 89f), Range(rng, -180f, 180f));
            Vector3 head = new Vector3(Range(rng, -1f, 1f), 1f, Range(rng, -1f, 1f));
            float len = Range(rng, 0.05f, 0.2f);
            Vector3 tail = head + input * len;
            // antiFlip only (coneDeg = 0): must equal the legacy ApplyAntiFlipHalfSpace result
            Vector3 expected = ApplyLegacyAntiFlip(tail, head, restDir, joint);
            Vector3 actual = ResolveTail(tail, head, restDir, restDir, 0f, len, true, 8f, 10f);
            if ((expected - actual).magnitude > 1e-4f) antiBad++;
        }
        Check("antiFlip-only path matches legacy ApplyAntiFlipHalfSpace (300 cases)", antiBad == 0, "mismatches=" + antiBad);

        // neither constraint active: identity (the GFL2 / untuned path).
        Vector3 idIn = Dir(55f, 123f);
        Vector3 idOut = Resolve(idIn, Dir(30f, 0f), Dir(30f, 0f), 0f, false, 8f, 10f);
        Check("no cone + no antiFlip returns the input direction unchanged", (idOut - idIn).magnitude < 1e-6f);
        Vector3 tailId = new Vector3(0.2f, 1.3f, -0.1f);
        Vector3 tailIdOut = ResolveTail(tailId, new Vector3(0.1f, 1.1f, 0f), Dir(30f, 0f), Dir(30f, 0f), 0f, 0.25f, false, 8f, 10f);
        Check("no cone + no antiFlip returns the tail object unchanged", (tailIdOut - tailId).magnitude < 1e-8f);
    }

    // ---------------------------------------------------------------- randomized constraint satisfaction

    private static void TestConeCapFuzz()
    {
        System.Random rng = new System.Random(20261220);
        float[] coneDegs = { 10f, 20f, 25f, 40f, 50f, 65f, 80f, 90f, 120f, 179f, 180f };
        float[] maxUps = { 0f, 8f, 20f, 45f };
        int bad = 0, unitBad = 0, nan = 0;
        string firstBad = "";
        for (int i = 0; i < 1500; i++)
        {
            float restElev = Range(rng, -80f, 80f);
            Vector3 restDir = Dir(restElev, Range(rng, -180f, 180f));
            float coneDeg = coneDegs[rng.Next(coneDegs.Length)];
            float maxUp = maxUps[rng.Next(maxUps.Length)];
            float slack = Range(rng, 0f, 45f);
            float capDeg = CapDeg(restDir, maxUp, slack);
            Vector3 input = Dir(Range(rng, -89f, 89f), Range(rng, -180f, 180f));
            Vector3 outDir = Resolve(input, restDir, restDir, coneDeg, true, maxUp, slack);
            if (!IsFinite(outDir)) { nan++; continue; }
            if (Math.Abs(outDir.magnitude - 1f) > 1e-3f) unitBad++;
            float e = Elev(outDir);
            float a = Angle(outDir, restDir);
            bool ok = e <= capDeg + 0.1f && (coneDeg >= 179.9f || a <= coneDeg + 0.1f);
            if (!ok)
            {
                bad++;
                if (firstBad.Length == 0)
                    firstBad = "i=" + i + " restElev=" + restElev.ToString("F1") + " cap=" + capDeg.ToString("F1") + " cone=" + coneDeg + " => elev=" + e.ToString("F2") + " angle=" + a.ToString("F2");
            }
        }
        Check("fuzz A (axis=restDir, restElev -80..80, cap/cone both active): 1500 cases satisfy BOTH constraints", bad == 0,
            bad == 0 ? "0 violations" : ("violations=" + bad + " first: " + firstBad));
        Check("fuzz A: all results finite + unit", nan == 0 && unitBad == 0, "nan=" + nan + " unitBad=" + unitBad);

        // Head-local cone axis: restDir is clamped into the cone around an arbitrary axis (Snowbreak/ZZZ pattern).
        bad = 0; unitBad = 0; nan = 0; firstBad = "";
        int cases = 0;
        for (int i = 0; i < 800; i++)
        {
            Vector3 axis = Dir(Range(rng, -70f, 70f), Range(rng, -180f, 180f));
            float coneDeg = Range(rng, 15f, 80f);
            // rotate axis by a random angle inside the cone (Rodrigues) to get a feasible restDir.
            float tilt = Range(rng, 0f, coneDeg * 0.95f);
            Vector3 perp = Vector3.Cross(axis, Dir(Range(rng, -60f, 60f), Range(rng, -180f, 180f)));
            if (perp.sqrMagnitude < 1e-6f) perp = Vector3.Cross(axis, Vector3.right);
            perp.Normalize();
            Vector3 restDir = (axis * Mathf.Cos(tilt * Mathf.Deg2Rad) + perp * Mathf.Sin(tilt * Mathf.Deg2Rad)).normalized;
            float restElev = Elev(restDir);
            if (restElev > 84f) continue; // skip the rare degraded cap clamp case (cap clamped to 85)
            cases++;
            float maxUp = maxUps[rng.Next(maxUps.Length)];
            float slack = Range(rng, 0f, 45f);
            float capDeg = CapDeg(restDir, maxUp, slack);
            Vector3 input = Dir(Range(rng, -89f, 89f), Range(rng, -180f, 180f));
            Vector3 outDir = Resolve(input, restDir, axis, coneDeg, true, maxUp, slack);
            if (!IsFinite(outDir)) { nan++; continue; }
            if (Math.Abs(outDir.magnitude - 1f) > 1e-3f) unitBad++;
            float e = Elev(outDir);
            float a = Angle(outDir, axis);
            bool ok = e <= capDeg + 0.1f && a <= coneDeg + 0.1f;
            if (!ok)
            {
                bad++;
                if (firstBad.Length == 0)
                    firstBad = "i=" + i + " restElev=" + restElev.ToString("F1") + " cap=" + capDeg.ToString("F1") + " cone=" + coneDeg.ToString("F1") + " => elev=" + e.ToString("F2") + " angle=" + a.ToString("F2");
            }
        }
        Check("fuzz B (head-local axis, restDir inside cone): all " + cases + " cases satisfy BOTH constraints", bad == 0 && cases > 700,
            bad == 0 ? ("0 violations, cases=" + cases) : ("violations=" + bad + " first: " + firstBad));
        Check("fuzz B: all results finite + unit", nan == 0 && unitBad == 0, "nan=" + nan + " unitBad=" + unitBad);
    }

    // ---------------------------------------------------------------- ZZZ front-bang classifier

    private static void TestZZZFrontBangClassifier()
    {
        // centre rule: f >= 0.03 && |s| <= 0.055, upTail > -0.045
        Check("zzz: f=0.030, |s|=0.055, upTail=0 accepted (inclusive boundary)", ZZZFirst(true, true, 0.03f, 0.055f, 0f, 0f, 0f));
        Check("zzz: lateral=0.0551 at f=0.030 rejected", !ZZZFirst(true, true, 0.03f, 0.0551f, 0f, 0f, 0f));
        Check("zzz: f=0.0299 rejected", !ZZZFirst(true, true, 0.0299f, 0f, 0f, 0f, 0f));
        Check("zzz: upTail=-0.045 exactly rejected (strict >)", !ZZZFirst(true, true, 0.06f, 0.02f, 0.17f, 0.2f, -0.045f));
        Check("zzz: upTail=-0.0449 accepted", ZZZFirst(true, true, 0.06f, 0.02f, 0.17f, 0.2f, -0.0449f));
        // wedge rule: f >= 0.04 && |s| <= 0.095 && u >= 0.08 && dirF > 0.05
        Check("zzz: wedge f=.04 |s|=.095 u=.08 dirF=.0501 accepted", ZZZFirst(true, true, 0.04f, 0.095f, 0.08f, 0.0501f, 0f));
        Check("zzz: wedge requires dirF > 0.05", !ZZZFirst(true, true, 0.04f, 0.09f, 0.09f, 0.05f, 0f));
        Check("zzz: wedge requires u >= 0.08", !ZZZFirst(true, true, 0.045f, 0.09f, 0.0799f, 0.2f, 0f));
        Check("zzz: wedge requires |s| <= 0.095", !ZZZFirst(true, true, 0.045f, 0.0951f, 0.09f, 0.2f, 0f));
        Check("zzz: wedge requires f >= 0.04", !ZZZFirst(true, true, 0.0399f, 0.06f, 0.09f, 0.2f, 0f));
        // real bind values: corin Hair_F_01 accepted, side lock Hair_S_10 rejected (s=-0.064 -> abs).
        Check("zzz: corin Hair_F_01 (f=.093,|s|=.023,u=.169,dirF=.22) accepted", ZZZFirst(true, true, 0.093f, 0.023f, 0.169f, 0.22f, 0.05f));
        Check("zzz: corin Hair_S_10 (f=.061,|s|=.064,u=.178,dirF=-.05) rejected", !ZZZFirst(true, true, 0.061f, 0.064f, 0.178f, -0.05f, 0.05f));
        Check("zzz: non-hair group rejected", !ZZZFirst(false, true, 0.093f, 0.023f, 0.169f, 0.22f, 0.05f));
        Check("zzz: bone outside Head descendant tree rejected", !ZZZFirst(true, false, 0.093f, 0.023f, 0.169f, 0.22f, 0.05f));
        // source must pass absolute lateral distance (left/right symmetry), never signed lateral.
        string src = ReadSource();
        Check("zzz: AddChain passes Mathf.Abs(lateral dot) to the classifier",
            src.Contains("Mathf.Abs(Vector3.Dot(zzzRel, zzzRight))"), "signed lateral would match negative-side locks");
        Check("zzz: classifier gates upTail and uses >= / <= thresholds exactly as specified",
            src.Contains("if (!(upTail > -0.045f)) return false;") &&
            src.Contains("return (f >= 0.03f && lateralAbs <= 0.055f)") &&
            src.Contains("|| (f >= 0.04f && lateralAbs <= 0.095f && u >= 0.08f && dirF > 0.05f);"));
    }

    // ---------------------------------------------------------------- game gates / flags / Clear / counters

    private static void TestGameGatesAndFlags()
    {
        string[] games = { "zzz", "gakumas", "gfl2", "wuwa", "snowbreak", "scsp", "endfield" };
        FieldInfo fZzz = RigType.GetField("_zzzFrontBangActive", InstanceAny);
        FieldInfo fGak = RigType.GetField("_gakumasThighBindLockSkip", InstanceAny);
        FieldInfo fHead = RigType.GetField("_frontBangHead", InstanceAny);
        foreach (string g in games)
        {
            var b = new SpringBoneRigBuilder();
            b.Build(null, new PetManifest { game = g }, new HashSet<Transform>());
            bool zzz = (bool)fZzz.GetValue(b);
            bool gak = (bool)fGak.GetValue(b);
            Check("game gate '" + g + "': zzzFrontBangActive=" + (g == "zzz") + ", gakumasThighBindLockSkip=" + (g == "gakumas"),
                zzz == (g == "zzz") && gak == (g == "gakumas") && fHead.GetValue(b) == null);
        }
        // case-insensitive game match (same StringComparison.OrdinalIgnoreCase as every other game gate).
        var bz = new SpringBoneRigBuilder();
        bz.Build(null, new PetManifest { game = "ZZZ" }, new HashSet<Transform>());
        Check("game gate is OrdinalIgnoreCase ('ZZZ')", (bool)fZzz.GetValue(bz) && !(bool)fGak.GetValue(bz));
        var bg = new SpringBoneRigBuilder();
        bg.Build(null, new PetManifest { game = "Gakumas" }, new HashSet<Transform>());
        Check("game gate is OrdinalIgnoreCase ('Gakumas')", !(bool)fZzz.GetValue(bg) && (bool)fGak.GetValue(bg));

        // Clear() must reset the new flags + counters.
        var bc = new SpringBoneRigBuilder();
        fZzz.SetValue(bc, true);
        fGak.SetValue(bc, true);
        RigType.GetProperty("ZzzFrontBangJointCount", InstanceAny).SetValue(bc, 11);
        RigType.GetProperty("ThighBindLockSkippedJointCount", InstanceAny).SetValue(bc, 7);
        RigType.GetProperty("ConeLimitJointCount", InstanceAny).SetValue(bc, 5);
        bc.Clear();
        Check("Clear() resets new flags/counters (zzz, gakumas, counts)",
            !(bool)fZzz.GetValue(bc) && !(bool)fGak.GetValue(bc) &&
            (int)RigType.GetProperty("ZzzFrontBangJointCount", InstanceAny).GetValue(bc) == 0 &&
            (int)RigType.GetProperty("ThighBindLockSkippedJointCount", InstanceAny).GetValue(bc) == 0 &&
            (int)RigType.GetProperty("ConeLimitJointCount", InstanceAny).GetValue(bc) == 0);
    }

    private static void TestConeLimitCountPredicate()
    {
        Check("cone count predicate: (0,false,false) inactive", !ActiveCone(0f, false, false));
        Check("cone count predicate: explicit/auto limit (50,false,false) active", ActiveCone(50f, false, false));
        Check("cone count predicate: snowbreak dynamic (0,true,false) active", ActiveCone(0f, true, false));
        Check("cone count predicate: zzz dynamic (0,false,true) active", ActiveCone(0f, false, true));
        Check("cone count predicate: (180,false,false) active", ActiveCone(180f, false, false));
        string src = ReadSource();
        Check("Build counts cones through HasActiveConeLimit(limit, snowbreak, zzz)",
            src.Contains("if (HasActiveConeLimit(j.LimitAngleDeg, j.SnowbreakFrontBang, j.IsZZZFrontBang))"));
        Check("Build increments ConeLimitJointCount for dynamic front bangs (counter loop + zzz counter)",
            src.Contains("if (_joints[i].IsZZZFrontBang) ZzzFrontBangJointCount++;") &&
            src.Contains("ConeLimitJointCount++;"));
        Check("ExplicitConeLimitJointCount only counts LimitExplicit joints inside the active-cone branch",
            Regex.IsMatch(src, @"HasActiveConeLimit\(j\.LimitAngleDeg, j\.SnowbreakFrontBang, j\.IsZZZFrontBang\)\)\s*\{\s*ConeLimitJointCount\+\+;\s*if \(j\.LimitExplicit\) ExplicitConeLimitJointCount\+\+;"));
    }

    // ---------------------------------------------------------------- Gakumas thigh bind-lock skip

    private static void TestGakumasThighLockHelper()
    {
        Check("bind lock: skip=false, Kind==1 matching rest capsule => locked (legacy)", BindLocked(false, 3, 1, 3, 1));
        Check("bind lock: skip=true, Kind==1 matching rest capsule => skipped", !BindLocked(true, 3, 1, 3, 1));
        Check("bind lock: skip=true, Kind==0 pelvis lock still locked", BindLocked(true, 0, 0, 0, 0));
        Check("bind lock: skip=true, Kind==5 lock still locked", BindLocked(true, 2, 5, 2, 5));
        Check("bind lock: skip=true, Kind==4 still locked", BindLocked(true, 1, 4, 1, 4));
        Check("bind lock: skip=true, non-matching Kind==1 capsule returns false", !BindLocked(true, 4, 1, 3, 1));
        Check("bind lock: skip=false, non-matching index returns false", !BindLocked(false, 4, 1, 3, 1));
        Check("bind lock: restIndex -1 returns false", !BindLocked(true, 0, 1, -1, 1) && !BindLocked(false, 0, 1, -1, -1));
        Check("bind lock: kind mismatch returns false", !BindLocked(false, 3, 1, 3, 0));

        string src = ReadSource();
        Check("gakumas skip is wired to both mid and tail capsule loops + R13 final pass",
            Regex.Matches(src, @"IsBindLockedCapsule\(j\.SkipThighBindLock,").Count >= 3);
        Check("kind==1 thigh lock skip keeps normal capsule radius push call",
            src.Contains("p = PushOutOfCapsule(p, cap, j.Radius + extraSurfaceMargin, minClearance, fallbackPush, bindShrink);"));
        Check("gakumas skip keeps dynamic thigh-lift surface margins (0.020 / 0.022)",
            src.Contains("extraSurfaceMargin += thighLift * 0.020f;") && src.Contains("extraSurfaceMargin += thighLift * 0.022f;"));
        Check("SkipThighBindLock is assigned only from _gakumasThighBindLockSkip",
            src.Contains("SkipThighBindLock = _gakumasThighBindLockSkip,") && !src.Contains("SkipThighBindLock = true"));
        Check("Gakumas gate is exactly game=='gakumas' (OrdinalIgnoreCase), never gfl2",
            Regex.IsMatch(src, @"_gakumasThighBindLockSkip\s*=\s*manifest != null\s*&&\s*string\.Equals\(manifest\.game, ""gakumas"", StringComparison\.OrdinalIgnoreCase\);"));
    }

    // ---------------------------------------------------------------- source / schema / GFL2 invariants

    private static string ReadSource()
    {
        return File.ReadAllText(Path.Combine(_repoRoot, "UnityProject", "Assets", "_PetCore", "Physics", "SpringBoneRigBuilder.cs"));
    }

    private static void TestSourceInvariants()
    {
        string src = ReadSource();
        Check("zzz gate is exactly game=='zzz' (OrdinalIgnoreCase), never gfl2",
            Regex.IsMatch(src, @"_zzzFrontBangActive\s*=\s*manifest != null\s*&&\s*string\.Equals\(manifest\.game, ""zzz"", StringComparison\.OrdinalIgnoreCase\);"));
        Check("ZZZ dynamic default is 25 deg", src.Contains("private const float ZzzFrontBangMaxDeg = 25f;"));
        Check("ZZZ branch uses the head-carried bind axis (_frontBangHead.rotation * FrontBangBindHeadLocalRot)",
            src.Contains("Quaternion refWorldRot = _frontBangHead.rotation * j.FrontBangBindHeadLocalRot;"));
        Check("ZZZ branch sets coneAxis=refDir + coneDeg=bangMaxDeg (restDir clamped to the same 25 deg)",
            Regex.IsMatch(src, @"else if \(j\.IsZZZFrontBang && _frontBangHead != null\)[\s\S]{0,1400}?coneAxis = refDir;\s*coneDeg = bangMaxDeg;") &&
            Regex.IsMatch(src, @"else if \(j\.IsZZZFrontBang && _frontBangHead != null\)[\s\S]{0,1400}?Vector3\.Angle\(refDir, restDir\)"));
        Check("ZZZ front bangs stay in capsule collision (only Snowbreak is collider-excluded)",
            src.Contains("colliders != null && colliders.Count > 0 && !j.SnowbreakFrontBang)") && !src.Contains("!j.IsZZZFrontBang"));
        Check("ZZZ flag is separate from the global isFrontBang (no assignment isFrontBang = ...zzz...)",
            !Regex.IsMatch(src, @"isFrontBang\s*=\s*[^;]*isZZZFrontBang|isFrontBang\s*=\s*[^;]*zzzFront"));
        Check("ZZZ non-first joints inherit the solved parent's flag",
            src.Contains("parentZzzBang.IsZZZFrontBang") && src.Contains("bool zzzFirst = added == 0 || !_jointByBone.ContainsKey(bone.parent);"));
        Check("ZZZ flag + bind rot are cached/replayed for SetClothEnabled rebuilds",
            src.Contains("isZZZFrontBang = cachedHair.IsZZZFrontBang;") && src.Contains("IsZZZFrontBang = isZZZFrontBang,"));
        Check("joint initializer stores IsZZZFrontBang", src.Contains("IsZZZFrontBang = isZZZFrontBang,"));
        Check("Step cone+cap resolution is ordered cone-first and used for tail + finalDir",
            src.Contains("if (j.AntiFlip || coneDeg > 0f)") && src.Contains("if (coneDeg > 0f || j.AntiFlip)") &&
            src.Contains("ResolveConeAndAntiFlipTail(nextTail, headPos, restDir, coneAxis, coneDeg, j.BoneLength,") &&
            src.Contains("Vector3 resolvedFinalDir = ResolveConeAndAntiFlip(finalDir, restDir, coneAxis, coneDeg,"));
        Check("panel auto defaults remain wuwa/snowbreak only (no gfl2/zzz/gakumas widening)",
            Regex.IsMatch(src, @"_autoPanelDefaults = manifest != null && \(string\.Equals\(manifest\.game, ""wuwa"",[\s\S]{0,160}?""snowbreak"", StringComparison\.OrdinalIgnoreCase\)\);"));
        Check("GFL2 frozen gates still present (stableAim=snowbreak, bindAware=wuwa, autoPanel=wuwa/snowbreak, anchor excludes gfl2)",
            src.Contains("string.Equals(manifest.game, \"snowbreak\", StringComparison.OrdinalIgnoreCase);") &&
            src.Contains("string.Equals(manifest.game, \"wuwa\", StringComparison.OrdinalIgnoreCase);") &&
            src.Contains("!string.Equals(anchorGame, \"gfl2\", StringComparison.OrdinalIgnoreCase)"));
    }

    private static void TestSchema()
    {
        string path = Path.Combine(_repoRoot, "Tools", "asset-compiler", "schema", "pet_manifest.schema.json");
        string text = File.ReadAllText(path);
        JsonDocument doc;
        try { doc = JsonDocument.Parse(text); }
        catch (Exception ex) { Check("schema: valid JSON", false, ex.Message); return; }
        using (doc)
        {
            Check("schema: valid JSON", true, "bytes=" + text.Length);
            JsonElement chain = doc.RootElement.GetProperty("$defs").GetProperty("springChain");
            Check("schema: springChain additionalProperties=false unchanged", chain.GetProperty("additionalProperties").GetBoolean() == false);
            JsonElement props = chain.GetProperty("properties");
            string limit = props.GetProperty("limitAngleDeg").GetProperty("description").GetString();
            string anti = props.GetProperty("antiFlip").GetProperty("description").GetString();
            string head = props.GetProperty("headAnchor").GetProperty("description").GetString();
            Check("schema: limitAngleDeg type/min/max unchanged",
                props.GetProperty("limitAngleDeg").GetProperty("type").GetString() == "number" &&
                props.GetProperty("limitAngleDeg").GetProperty("minimum").GetDouble() == 0 &&
                props.GetProperty("limitAngleDeg").GetProperty("maximum").GetDouble() == 180);
            Check("schema: limitAngleDeg description matches code (wuwa/snowbreak auto, 18/25 dynamic head-local, cone->cap, counter)",
                limit.Contains("wuwa/snowbreak") && limit.Contains("Snowbreak") && limit.Contains("ZZZ") &&
                limit.Contains("25") && limit.Contains("ConeLimitJointCount") && limit.Contains("capsule push") &&
                limit.Contains("boundary intersection") && limit.Contains("gfl2"));
            Check("schema: antiFlip description matches code (wuwa/snowbreak front-panel auto, cap formula, cone-first intersection)",
                anti.Contains("wuwa/snowbreak") && anti.Contains("skirt-front") && anti.Contains("+Y") &&
                anti.Contains("capDeg") && anti.Contains("intersection") && anti.Contains("gfl2"));
            Check("schema: headAnchor description matches code (branch-first, HairHeadAnchorEnabled + Kind3 gating, cached replay)",
                head.Contains("first solved joint of each hair branch") && head.Contains("HairHeadAnchorEnabled") &&
                head.Contains("Kind==3") && head.Contains("gfl2/gakumas") && head.Contains("SetClothEnabled"));
            Check("schema: antiFlipMaxUpDeg / antiFlipSlackDeg untouched numbers",
                props.GetProperty("antiFlipMaxUpDeg").GetProperty("maximum").GetDouble() == 45 &&
                props.GetProperty("antiFlipSlackDeg").GetProperty("maximum").GetDouble() == 45);
        }
    }

    private static void TestGfl2ManifestsFrozen()
    {
        string dir = Path.Combine(_repoRoot, "UserData", "Characters");
        string[] gfl2 = Directory.GetDirectories(dir, "gfl2_*");
        int tuned = 0;
        int missing = 0;
        foreach (string d in gfl2)
        {
            string p = Path.Combine(d, "pet.manifest.json");
            if (!File.Exists(p)) { missing++; continue; }
            string t = File.ReadAllText(p);
            if (Regex.IsMatch(t, "\"(limitAngleDeg|antiFlip|headAnchor)\"\\s*:")) tuned++;
        }
        Check("gfl2 manifests present", gfl2.Length >= 140 && missing == 0, "dirs=" + gfl2.Length + " missing=" + missing);
        Check("gfl2 manifests carry zero v22.6/v22.7 springChain tuning keys (auto/default path only)", tuned == 0, "tuned=" + tuned);

        int zzz = 0, gak = 0, zzzTuned = 0, gakTuned = 0;
        foreach (string d in Directory.GetDirectories(dir, "zzz_*"))
        {
            string p = Path.Combine(d, "pet.manifest.json");
            if (!File.Exists(p)) continue;
            zzz++;
            if (Regex.IsMatch(File.ReadAllText(p), "\"(limitAngleDeg|antiFlip|headAnchor)\"\\s*:")) zzzTuned++;
        }
        foreach (string d in Directory.GetDirectories(dir, "gakumas_*"))
        {
            string p = Path.Combine(d, "pet.manifest.json");
            if (!File.Exists(p)) continue;
            gak++;
            if (Regex.IsMatch(File.ReadAllText(p), "\"(limitAngleDeg|antiFlip|headAnchor)\"\\s*:")) gakTuned++;
        }
        Check("zzz + gakumas manifests present (dynamic code paths, no manifest tuning needed)", zzz >= 50 && gak >= 20,
            "zzz=" + zzz + " (tuned=" + zzzTuned + "), gakumas=" + gak + " (tuned=" + gakTuned + ")");
    }

    // ---------------------------------------------------------------- v22.12 WuWa anti-clipping tests

    private static void TestWuwaAntiClipV2212()
    {
        MethodInfo mMask = StaticMethod("ComputeWuwaColliderMask");
        int maskSkirt = (int)mMask.Invoke(null, new object[] { "skirt" });
        int maskRibbon = (int)mMask.Invoke(null, new object[] { "ribbon" });
        int maskHair = (int)mMask.Invoke(null, new object[] { "hair" });
        Check("v22.12 mask skirt includes Pelvis/Thigh/Calf/UpperArm/Torso/Forearm and excludes Head",
            (maskSkirt & (1 << 0)) != 0 && (maskSkirt & (1 << 1)) != 0 && (maskSkirt & (1 << 2)) != 0 &&
            (maskSkirt & (1 << 4)) != 0 && (maskSkirt & (1 << 5)) != 0 && (maskSkirt & (1 << 6)) != 0 &&
            (maskSkirt & (1 << 3)) == 0);
        Check("v22.12 mask ribbon includes all 7 body kinds (incl. Calf & Forearm)",
            (maskRibbon & (1 << 2)) != 0 && (maskRibbon & (1 << 6)) != 0 && (maskRibbon & (1 << 1)) != 0);
        Check("v22.12 mask hair includes Head/Torso/UpperArm/Thigh and excludes Forearm(6)/Calf(2)",
            (maskHair & (1 << 3)) != 0 && (maskHair & (1 << 4)) != 0 &&
            (maskHair & (1 << 6)) == 0 && (maskHair & (1 << 2)) == 0);

        MethodInfo mInward = StaticMethod("ClampWuwaInward");
        Vector3 restDown = Vector3.down;
        Vector3 outwardFwd = Vector3.forward;
        // Swinging OUTWARD (+Z) by 50 deg must NOT be clamped
        Vector3 out50 = Dir(-40f, 0f);
        Vector3 resOut = (Vector3)mInward.Invoke(null, new object[] { out50, restDown, outwardFwd, 16f });
        Near("v22.12 inward clamp leaves outward 50deg swing untouched", Angle(resOut, out50), 0f, 0.05f);
        // Swinging INWARD (-Z) by 50 deg must be clamped to <= 16 deg
        Vector3 in50 = Dir(-40f, 180f);
        Vector3 resIn = (Vector3)mInward.Invoke(null, new object[] { in50, restDown, outwardFwd, 16f });
        Near("v22.12 inward clamp limits inward 50deg swing to 16deg", Angle(resIn, restDown), 16f, 0.1f);
        // v22.12-fix1: Swinging LATERALLY (+X / -X) by 50 deg must NOT be clamped (never blocks lateral recovery to center!)
        Vector3 lat50L = Dir(-40f, 90f);
        Vector3 resLatL = (Vector3)mInward.Invoke(null, new object[] { lat50L, restDown, outwardFwd, 16f });
        Near("v22.12-fix1 inward clamp leaves lateral +X 50deg swing untouched", Angle(resLatL, lat50L), 0f, 0.05f);
        Vector3 lat50R = Dir(-40f, -90f);
        Vector3 resLatR = (Vector3)mInward.Invoke(null, new object[] { lat50R, restDown, outwardFwd, 16f });
        Near("v22.12-fix1 inward clamp leaves lateral -X 50deg swing untouched", Angle(resLatR, lat50R), 0f, 0.05f);

        // v22.12-fix1: One-sided Front-Top Half-Space Barrier unit tests (long front apron vs short pleated skirt vs standing)
        Type preCapType = RigType.GetNestedType("PrecomputedCapsule", BindingFlags.NonPublic);
        MethodInfo mBarrier = StaticMethod("ProjectFrontSkirtBarrier");
        object MakePreCap(float3 a, float3 b, float rA, float rB, float lift, int kind)
        {
            object pc = Activator.CreateInstance(preCapType);
            float3 ab = b - a;
            float lenSq = math.dot(ab, ab);
            float len = lenSq > 1e-10f ? math.sqrt(lenSq) : 0f;
            float3 axisDir = len > 1e-5f ? ab / len : new float3(0f, -1f, 0f);
            preCapType.GetField("A").SetValue(pc, a);
            preCapType.GetField("B").SetValue(pc, b);
            preCapType.GetField("AB").SetValue(pc, ab);
            preCapType.GetField("InvAbLenSq").SetValue(pc, lenSq > 1e-6f ? 1f / lenSq : 0f);
            preCapType.GetField("RadiusA").SetValue(pc, rA);
            preCapType.GetField("RadiusB").SetValue(pc, rB);
            preCapType.GetField("Center").SetValue(pc, (a + b) * 0.5f);
            preCapType.GetField("BoundR").SetValue(pc, len * 0.5f + math.max(rA, rB));
            preCapType.GetField("AxisDir").SetValue(pc, axisDir);
            preCapType.GetField("ThighLift").SetValue(pc, lift);
            preCapType.GetField("ElevDeg").SetValue(pc, 0f);
            preCapType.GetField("Kind").SetValue(pc, kind);
            return pc;
        }
        float3 pFwd = new float3(0f, 0f, 1f);
        float3 pUp = new float3(0f, 1f, 0f);
        object horizThigh = MakePreCap(new float3(0f, 0.80f, 0f), new float3(0f, 0.80f, 0.40f), 0.070f, 0.070f, 1.0f, 1);

        // Long front skirt point starting 100mm BELOW horizontal thigh MUST be lifted ABOVE thigh (never pushed further down!)
        object[] argsBelow = { new float3(0f, 0.70f, 0.20f), horizThigh, 0.015f, 0.060f, pFwd, pUp, false, false, 0f };
        float3 resBelow = (float3)mBarrier.Invoke(null, argsBelow);
        Check("v22.12-fix1 barrier lifts long front skirt from below thigh strictly onto top surface",
            (bool)argsBelow[7] && resBelow.y >= 0.884f, "y=" + resBelow.y.ToString("F4"));

        // Wide 2-rail front apron rail at lateral x=+55mm (inside clothHalfWidth=60mm) MUST clear full top height so center fabric clears skin!
        object[] argsRail = { new float3(0.055f, 0.82f, 0.20f), horizThigh, 0.015f, 0.060f, pFwd, pUp, false, false, 0f };
        float3 resRail = (float3)mBarrier.Invoke(null, argsRail);
        Check("v22.12-fix1 barrier lifts wide front apron rail across clothHalfWidth to full cylinder clearance",
            (bool)argsRail[7] && resRail.y >= 0.884f, "y=" + resRail.y.ToString("F4"));

        // Short pleated skirt: pure geometric surface contact (zero hover when outside, flush on surface when penetrating)
        object[] argsShortOut = { new float3(0f, 0.882f, 0.20f), horizThigh, 0.008f, 0f, pFwd, pUp, true, false, 0f };
        float3 resShortOut = (float3)mBarrier.Invoke(null, argsShortOut);
        Check("v22.12-fix1 short pleated skirt outside surface stays untouched (0 upward launch)",
            !(bool)argsShortOut[7] && math.distance(resShortOut, new float3(0f, 0.882f, 0.20f)) < 1e-5f);
        object[] argsShortIn = { new float3(0f, 0.850f, 0.20f), horizThigh, 0.008f, 0f, pFwd, pUp, true, false, 0f };
        float3 resShortIn = (float3)mBarrier.Invoke(null, argsShortIn);
        Near("v22.12-fix1 short pleated skirt penetrating projects flush onto exact thigh surface", resShortIn.y, 0.878f, 0.002f);

        // Standing vertical thigh: front skirt behind leg pushes cleanly FORWARD (+Z), zero lateral bias
        object vertThigh = MakePreCap(new float3(0f, 0.80f, 0f), new float3(0f, 0.40f, 0f), 0.070f, 0.070f, 0f, 1);
        object[] argsStand = { new float3(0f, 0.60f, -0.02f), vertThigh, 0.015f, 0.050f, pFwd, pUp, false, false, 0f };
        float3 resStand = (float3)mBarrier.Invoke(null, argsStand);
        Check("v22.12-fix1 standing vertical thigh pushes front skirt strictly forward (+Z)",
            (bool)argsStand[7] && resStand.z >= 0.084f && math.abs(resStand.x) < 1e-4f,
            "pos=(" + resStand.x.ToString("F3") + "," + resStand.y.ToString("F3") + "," + resStand.z.ToString("F3") + ")");

        // v22.12-fix4: Gentle 12-deg stepping thigh (ThighLift == 0, LegMotion == 1.0, Action02 step/cross!) MUST clear wide front apron across clothHalfWidth!
        object stepLeg12 = MakePreCap(new float3(0f, 0.85f, 0f), new float3(0f, 0.46f, 0.085f), 0.068f, 0.052f, 0f, 1);
        preCapType.GetField("LegMotion").SetValue(stepLeg12, 1.0f);
        object[] argsStep12 = { new float3(0.060f, 0.66f, 0.040f), stepLeg12, 0.015f, 0.070f, pFwd, pUp, false, false, 0f };
        float3 resStep12 = (float3)mBarrier.Invoke(null, argsStep12);
        Check("v22.12-fix4 gentle 12-deg stepping thigh (ThighLift==0, LegMotion==1) clears wide front apron forward (+Z)",
            (bool)argsStep12[7] && resStep12.z > 0.105f,
            "pos=(" + resStep12.x.ToString("F3") + "," + resStep12.y.ToString("F3") + "," + resStep12.z.ToString("F3") + ")");

        // v22.12-fix3: Gently elevated floating leg (+14 deg, Action03 t=20s) MUST stay on top of thigh (steepLeg==0, never drop between thighs!)
        object floatLeg14 = MakePreCap(new float3(-0.08f, 0.85f, 0.02f), new float3(-0.08f, 0.94f, 0.38f), 0.070f, 0.052f, 1.0f, 1);
        preCapType.GetField("OpenSideDir").SetValue(floatLeg14, new float3(1f, 0f, 0f));
        object[] argsFloat14 = { new float3(-0.08f, 0.86f, 0.20f), floatLeg14, 0.014f, 0.045f, pFwd, pUp, false, false, 0f };
        float3 resFloat14 = (float3)mBarrier.Invoke(null, argsFloat14);
        Check("v22.12-fix3 floating leg (+14 deg) keeps front skirt smoothly ON TOP of thigh (never drops sideways)",
            (bool)argsFloat14[7] && resFloat14.y > 0.96f && math.abs(resFloat14.x - (-0.08f)) < 0.01f,
            "pos=(" + resFloat14.x.ToString("F3") + "," + resFloat14.y.ToString("F3") + "," + resFloat14.z.ToString("F3") + ")");

        // v22.12-fix2: High-knee steeply elevated thigh (Stand2, elev ~ +40 deg) MUST slide laterally toward OpenSideDir
        // (horizontal side-drape, y ~= 0) instead of pushing BACKWARD-UP into the character's chest/face!
        object steepThigh = MakePreCap(new float3(-0.08f, 0.85f, 0.02f), new float3(-0.08f, 1.09f, 0.30f), 0.070f, 0.052f, 1.0f, 1);
        preCapType.GetField("OpenSideDir").SetValue(steepThigh, new float3(1f, 0f, 0f));
        object[] argsSteep = { new float3(-0.08f, 0.96f, 0.16f), steepThigh, 0.014f, 0.045f, pFwd, pUp, false, false, 0f };
        float3 resSteep = (float3)mBarrier.Invoke(null, argsSteep);
        Check("v22.12-fix2 high-knee thigh slides front skirt laterally (+X open side), NOT up-backward into face",
            (bool)argsSteep[7] && resSteep.x > -0.01f && resSteep.y < 0.99f && resSteep.z >= 0.155f,
            "pos=(" + resSteep.x.ToString("F3") + "," + resSteep.y.ToString("F3") + "," + resSteep.z.ToString("F3") + ")");

        // v22.12-fix2: Lifted Calf/Shin (Kind=2) hanging down from high knee pushes cleanly FORWARD (+Z) in front of knee/shin
        object bentCalf = MakePreCap(new float3(-0.05f, 1.05f, 0.32f), new float3(-0.05f, 0.70f, 0.22f), 0.052f, 0.044f, 1.0f, 2);
        object[] argsCalf = { new float3(-0.05f, 0.92f, 0.28f), bentCalf, 0.014f, 0.045f, pFwd, pUp, false, false, 0f };
        float3 resCalf = (float3)mBarrier.Invoke(null, argsCalf);
        Check("v22.12-fix2 bent calf/shin pushes front skirt strictly forward (+Z) in front of knee/shin",
            (bool)argsCalf[7] && resCalf.z > 0.335f && resCalf.y <= 0.95f,
            "pos=(" + resCalf.x.ToString("F3") + "," + resCalf.y.ToString("F3") + "," + resCalf.z.ToString("F3") + ")");

        // v22.12-fix2: EnforceWuwaSkirtHardBounds simultaneously enforces maxTailY, maxUpDeg, and maxChainKinkDeg!
        MethodInfo mHardBounds = StaticMethod("EnforceWuwaSkirtHardBounds");
        Vector3 headHB = new Vector3(0f, 0.98f, 0.05f);
        Vector3 skyTail = headHB + new Vector3(0f, 0.95f, 0.31f).normalized * 0.12f; // trying to shoot 72 deg UP into face!
        Vector3 clampedHB = (Vector3)mHardBounds.Invoke(null, new object[] {
            skyTail, headHB, 0.12f, 1.02f, 15f, new Vector3(0f, -0.5f, 0.866f).normalized, 42f, Vector3.down
        });
        Vector3 hbDir = (clampedHB - headHB).normalized;
        float hbElev = Mathf.Asin(Mathf.Clamp(hbDir.y, -1f, 1f)) * Mathf.Rad2Deg;
        float hbKink = Vector3.Angle(new Vector3(0f, -0.5f, 0.866f).normalized, hbDir);
        Check("v22.12-fix2 EnforceWuwaSkirtHardBounds enforces maxTailY, maxUpDeg <= 15, and kink <= 42 simultaneously",
            clampedHB.y <= 1.021f && hbElev <= 15.2f && hbKink <= 42.5f,
            "tailY=" + clampedHB.y.ToString("F3") + " elev=" + hbElev.ToString("F1") + " kink=" + hbKink.ToString("F1"));

        // v22.12-fix2: PushOutOfPreCapHorizontalOnly resolves leg penetration with ZERO upward Y lift (dy == 0)
        MethodInfo mHorizPush = StaticMethod("PushOutOfPreCapHorizontalOnly");
        object[] argsHoriz = { new float3(-0.05f, 0.92f, 0.28f), bentCalf, 0.012f, pFwd, true, false };
        float3 resHoriz = (float3)mHorizPush.Invoke(null, argsHoriz);
        Check("v22.12-fix2 PushOutOfPreCapHorizontalOnly clears calf strictly horizontally (dy == 0, +Z forward)",
            (bool)argsHoriz[5] && math.abs(resHoriz.y - 0.92f) < 1e-5f && resHoriz.z > 0.335f,
            "pos=(" + resHoriz.x.ToString("F3") + "," + resHoriz.y.ToString("F3") + "," + resHoriz.z.ToString("F3") + ")");

        // v22.12-fix2: Side skirt PushOutOfPreCapWuwa NEVER flips upward over a lifted leg (no cyan sky-sail!)
        MethodInfo mSidePush = StaticMethod("PushOutOfPreCapWuwa");
        object[] argsSide = { new float3(0f, 0.83f, 0.20f), horizThigh, 0.010f, new float3(0f, -1f, 0f), new float3(-1f, 0f, 0f), pUp, true, false, false, 0f };
        float3 resSide = (float3)mSidePush.Invoke(null, argsSide);
        float3 sidePushVec = resSide - new float3(0f, 0.80f, 0.20f);
        Check("v22.12-fix2 side skirt push redirects away from upward sky-flip (lateral/downward drape)",
            (bool)argsSide[8] && sidePushVec.x < -0.03f && sidePushVec.y < 0.04f,
            "pushVec=(" + sidePushVec.x.ToString("F3") + "," + sidePushVec.y.ToString("F3") + "," + sidePushVec.z.ToString("F3") + ")");

        // Source invariants for Fix-1 & Fix-2 architecture
        string src = ReadSource();
        Check("v22.12-fix1 source: no chainDepth <= 1 truncation on wuwaIsFrontCloth",
            !src.Contains("wuwaIsSkirt && chainDepth <= 1"));
        Check("v22.12-fix1 source: ResetState preserves CachedAnimLocalRot for WuwaAntiClip",
            src.Contains("if (j.StableAim || j.WuwaAntiClip)"));
        Check("v22.12-fix1 source: WuwaIdleShrinkPending gated on upright standing pose",
            src.Contains("j.WuwaIdleShrinkPending && maxThighLift < 0.25f && pelvisUp.y > 0.85f"));
        Check("v22.12-fix2 source: EnforceWuwaSkirtHardBounds and PushOutOfPreCapHorizontalOnly enforce un-overridable anti-sky-flip",
            src.Contains("EnforceWuwaSkirtHardBounds(") && src.Contains("PushOutOfPreCapHorizontalOnly("));
        Check("v22.12-fix2 source: MeasureWuwaSkirtGeometryHealth exposes anti-sky-flip/anti-kink audit metrics",
            src.Contains("MeasureWuwaSkirtGeometryHealth("));

        // Env rollback switch DESKPET_WUWA_ANTICLIP=0 MUST disable _wuwaAntiClipActive even for wuwa
        string prevEnv = Environment.GetEnvironmentVariable("DESKPET_WUWA_ANTICLIP");
        try
        {
            Environment.SetEnvironmentVariable("DESKPET_WUWA_ANTICLIP", "0");
            var envRig = new SpringBoneRigBuilder();
            envRig.ConfigureWuwaAntiClip(new List<TaperedCapsule> { new TaperedCapsule { A = default, B = default, RadiusA = 0.05f, RadiusB = 0.05f, Kind = 0 } }, null, null, null, null, null);
            envRig.Build(null, new PetManifest { game = "wuwa" }, null);
            Check("v22.12-fix1 rollback switch DESKPET_WUWA_ANTICLIP=0 disables _wuwaAntiClipActive",
                !(bool)RigType.GetField("_wuwaAntiClipActive", InstanceAny).GetValue(envRig));
        }
        finally
        {
            Environment.SetEnvironmentVariable("DESKPET_WUWA_ANTICLIP", prevEnv);
        }

        // Game isolation: non-WuWa games must NEVER activate _wuwaAntiClipActive even if capsules were passed
        FieldInfo fWuwaAct = RigType.GetField("_wuwaAntiClipActive", InstanceAny);
        var dummyCaps = new List<TaperedCapsule> { new TaperedCapsule { A = default, B = default, RadiusA = 0.05f, RadiusB = 0.05f, Kind = 0 } };
        foreach (string g in new[] { "gfl2", "zzz", "endfield", "snowbreak", "scsp", "gakumas" })
        {
            var rig = new SpringBoneRigBuilder();
            rig.ConfigureWuwaAntiClip(dummyCaps, null, null, null, null, null);
            rig.Build(null, new PetManifest { game = g }, null);
            bool act = (bool)fWuwaAct.GetValue(rig);
            Check("v22.12 strict isolation: game='" + g + "' has _wuwaAntiClipActive==false", !act);
        }
        var wRig = new SpringBoneRigBuilder();
        wRig.ConfigureWuwaAntiClip(dummyCaps, null, null, null, null, null);
        wRig.Build(null, new PetManifest { game = "wuwa" }, null);
        Check("v22.12 strict isolation: game='wuwa' activates _wuwaAntiClipActive==true", (bool)fWuwaAct.GetValue(wRig));
        wRig.Clear();
        Check("v22.12 Clear() resets _wuwaAntiClipActive==false", !(bool)fWuwaAct.GetValue(wRig));
    }

    private static void TestWuwaSpcrDefaultAndAntiLift()
    {
        string prevEngine = Environment.GetEnvironmentVariable("DESKPET_WUWA_PHYSICS_ENGINE");
        string prevAntiClip = Environment.GetEnvironmentVariable("DESKPET_WUWA_ANTICLIP");
        try
        {
            // 1. Default engine promotion: unset env enables SPCR for wuwa, strictly disabled for other 6 games.
            Environment.SetEnvironmentVariable("DESKPET_WUWA_PHYSICS_ENGINE", null);
            Environment.SetEnvironmentVariable("DESKPET_WUWA_ANTICLIP", null);
            Check("spcr final: default (unset env) enables SPCR for wuwa",
                WuWaSpcrSkirtAdapter.IsEnabledForManifest(new PetManifest { game = "wuwa" }));

            string[] otherGames = { "gfl2", "zzz", "endfield", "snowbreak", "scsp", "gakumas" };
            foreach (string g in otherGames)
            {
                Check($"spcr final strict isolation: game='{g}' stays disabled under default (unset env)",
                    !WuWaSpcrSkirtAdapter.IsEnabledForManifest(new PetManifest { game = g }));
            }

            // 2. Tier-2 fallback switch: DESKPET_WUWA_PHYSICS_ENGINE=spring reverts wuwa to fix4 1D SpringBone.
            Environment.SetEnvironmentVariable("DESKPET_WUWA_PHYSICS_ENGINE", "spring");
            Check("spcr final fallback: DESKPET_WUWA_PHYSICS_ENGINE=spring disables SPCR for wuwa",
                !WuWaSpcrSkirtAdapter.IsEnabledForManifest(new PetManifest { game = "wuwa" }));

            Environment.SetEnvironmentVariable("DESKPET_WUWA_PHYSICS_ENGINE", "fix4");
            Check("spcr final fallback: DESKPET_WUWA_PHYSICS_ENGINE=fix4 disables SPCR for wuwa",
                !WuWaSpcrSkirtAdapter.IsEnabledForManifest(new PetManifest { game = "wuwa" }));

            // Explicit spcr still enables for wuwa and stays isolated for other games.
            Environment.SetEnvironmentVariable("DESKPET_WUWA_PHYSICS_ENGINE", "spcr");
            Check("spcr final explicit: DESKPET_WUWA_PHYSICS_ENGINE=spcr enables SPCR for wuwa",
                WuWaSpcrSkirtAdapter.IsEnabledForManifest(new PetManifest { game = "wuwa" }));
            foreach (string g in otherGames)
            {
                Check($"spcr final strict isolation: game='{g}' stays disabled even with ENGINE=spcr",
                    !WuWaSpcrSkirtAdapter.IsEnabledForManifest(new PetManifest { game = g }));
            }

            // 3. Tier-1 highest-priority rollback switch: DESKPET_WUWA_ANTICLIP=0 disables SPCR under both default and ENGINE=spcr.
            Environment.SetEnvironmentVariable("DESKPET_WUWA_ANTICLIP", "0");
            Check("spcr final rollback: DESKPET_WUWA_ANTICLIP=0 disables SPCR even with ENGINE=spcr",
                !WuWaSpcrSkirtAdapter.IsEnabledForManifest(new PetManifest { game = "wuwa" }));
            Environment.SetEnvironmentVariable("DESKPET_WUWA_PHYSICS_ENGINE", null);
            Check("spcr final rollback: DESKPET_WUWA_ANTICLIP=0 disables SPCR under default (unset engine)",
                !WuWaSpcrSkirtAdapter.IsEnabledForManifest(new PetManifest { game = "wuwa" }));
        }
        finally
        {
            Environment.SetEnvironmentVariable("DESKPET_WUWA_PHYSICS_ENGINE", prevEngine);
            Environment.SetEnvironmentVariable("DESKPET_WUWA_ANTICLIP", prevAntiClip);
        }

        // 4. Generic anti-lift & anti-kink pure-math unit tests (SPCRJointDynamicsJob.ClampSegmentAntiLift).
        // Case A: Extreme sky-flip (+85 deg up, trying to rise 66cm above pelvis) -> clamped to <= 18 deg AND <= ceilingY.
        Vector3 parentPos = new Vector3(0.0f, 0.96f, 0.05f);
        float segLen = 0.14f;
        Vector3 skyChild = parentPos + Dir(85.0f, 35.0f) * segLen;
        float ceilingY = 0.85f + 0.16f; // pelvisY=0.85 -> ceiling=1.01
        Vector3 clampedSky = SPCRJointDynamicsJob.ClampSegmentAntiLift(
            parentPos, skyChild, Vector3.down, Dir(-60.0f, 35.0f), true,
            segLen, ceilingY, 18.0f, 52.0f);
        Vector3 skyDir = (clampedSky - parentPos).normalized;
        float skyElev = Elev(skyDir);
        Check("spcr anti-lift: extreme +85deg sky-flip clamped to <= ceilingY and <= 18deg, finite & preserves length",
            IsFinite(clampedSky) &&
            Math.Abs((clampedSky - parentPos).magnitude - segLen) < 1e-4f &&
            clampedSky.y <= ceilingY + 1e-3f &&
            skyElev <= 18.2f,
            $"y={clampedSky.y:F4} (ceil={ceilingY:F4}) elev={skyElev:F2}deg");

        // Case B: Extreme 132deg kink fold clamped to <= 52deg while respecting ceiling.
        Vector3 pSegDir = Dir(-55.0f, 0.0f);
        Vector3 kinkChild = parentPos + Dir(77.0f, 180.0f) * segLen;
        Vector3 clampedKink = SPCRJointDynamicsJob.ClampSegmentAntiLift(
            parentPos, kinkChild, Vector3.down, pSegDir, true,
            segLen, 1.20f, 18.0f, 52.0f);
        Vector3 kinkDir = (clampedKink - parentPos).normalized;
        float kinkDeg = Angle(pSegDir, kinkDir);
        Check("spcr anti-lift: 132deg inter-segment fold clamped to <= 52deg and <= 18deg up",
            IsFinite(clampedKink) && kinkDeg <= 52.5f && Elev(kinkDir) <= 18.2f,
            $"kink={kinkDeg:F2}deg elev={Elev(kinkDir):F2}deg");

        // Case C: Natural side-drape (Action02/04: -45deg downward-lateral, kink 28deg) MUST remain untouched.
        Vector3 drapeDir = Dir(-45.0f, 55.0f);
        Vector3 drapeChild = parentPos + drapeDir * segLen;
        Vector3 clampedDrape = SPCRJointDynamicsJob.ClampSegmentAntiLift(
            parentPos, drapeChild, Vector3.down, Dir(-60.0f, 40.0f), true,
            segLen, ceilingY, 18.0f, 52.0f);
        Check("spcr anti-lift: natural downward side-drape is 100% untouched",
            (clampedDrape - drapeChild).magnitude < 1e-5f,
            $"delta={(clampedDrape - drapeChild).magnitude:E2}");

        // Case D: Degenerate vertical-up (+90deg), zero-length, and blown-up (1e12m) inputs remain finite & clamped to segLen.
        Vector3 degVert = SPCRJointDynamicsJob.ClampSegmentAntiLift(
            parentPos, parentPos + Vector3.up * segLen, Dir(-70.0f, 20.0f), Vector3.down, false,
            segLen, ceilingY, 18.0f, 52.0f);
        Vector3 degZero = SPCRJointDynamicsJob.ClampSegmentAntiLift(
            parentPos, parentPos, Vector3.down, Vector3.down, true,
            segLen, ceilingY, 18.0f, 52.0f);
        Vector3 degBlowup = SPCRJointDynamicsJob.ClampSegmentAntiLift(
            parentPos, parentPos + new Vector3(0f, 1e12f, 0f), Vector3.down, Vector3.down, true,
            segLen, ceilingY, 18.0f, 52.0f);
        Check("spcr anti-lift: degenerate +90deg, zero-length, and 1e12m blowup inputs stay finite, segLen-clamped, and below ceiling",
            IsFinite(degVert) && IsFinite(degZero) && IsFinite(degBlowup) &&
            degVert.y <= ceilingY + 1e-3f && degZero.y <= ceilingY + 1e-3f &&
            degBlowup.y <= ceilingY + 1e-3f &&
            Math.Abs((degBlowup - parentPos).magnitude - segLen) < 1e-4f);

        // 5. Generic root inertia compensation & shortest-arc / teleport auto-warp tests.
        // Case E: Negative-w double-cover quaternion (same 40deg Y rotation) must NOT flip rotation direction.
        Quaternion MakeAxisYQuat(float deg)
        {
            float half = deg * 0.5f * Mathf.Deg2Rad;
            return new Quaternion(0f, Mathf.Sin(half), 0f, Mathf.Cos(half));
        }
        float QuatAngleDeg(Quaternion a, Quaternion b)
        {
            float dot = Math.Abs(a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w);
            return Mathf.Acos(Mathf.Clamp(dot, 0f, 1f)) * 2f * Mathf.Rad2Deg;
        }
        Quaternion prevRot = Quaternion.identity;
        Quaternion rot40 = MakeAxisYQuat(40.0f);
        Quaternion negWRot40 = new Quaternion(-rot40.x, -rot40.y, -rot40.z, -rot40.w);
        Vector3 sOff1, sOff2;
        Quaternion rOff1, rOff2;
        bool td1, td2;
        SPCRJointDynamicsJob.ComputeRootInertiaCompensation(
            Vector3.zero, Vector3.zero, rot40, prevRot, 0.45f / 60f, 90f / 60f, 0.30f, 50.0f, true, 6, false,
            out sOff1, out rOff1, out td1);
        SPCRJointDynamicsJob.ComputeRootInertiaCompensation(
            Vector3.zero, Vector3.zero, negWRot40, prevRot, 0.45f / 60f, 90f / 60f, 0.30f, 50.0f, true, 6, false,
            out sOff2, out rOff2, out td2);
        Check("spcr inertia: shortest-arc quaternion compensation is invariant to w<0 double-cover sign",
            QuatAngleDeg(rOff1, rOff2) < 0.05f && !td1 && !td2,
            $"angleDiff={QuatAngleDeg(rOff1, rOff2):F4}deg");

        // Case F: Single-frame teleport (> 0.30m slide or > 50deg snap) engages full rigid carry + teleportDamp.
        Vector3 sOffTp;
        Quaternion rOffTp;
        bool tdTp;
        SPCRJointDynamicsJob.ComputeRootInertiaCompensation(
            new Vector3(1.2f, 0f, 0f), Vector3.zero, MakeAxisYQuat(120.0f), prevRot,
            0.45f / 60f, 90f / 60f, 0.30f, 50.0f, true, 6, false,
            out sOffTp, out rOffTp, out tdTp);
        Near("spcr inertia: teleport slide auto-warps full 1.2m / 6 substeps = 0.2m", sOffTp.x, 0.2f, 1e-4f);
        Check("spcr inertia: teleport engages teleportDamp and carries full 120deg / 6 = 20deg per substep",
            tdTp && Math.Abs(QuatAngleDeg(Quaternion.identity, rOffTp) - 20.0f) < 0.1f,
            $"stepRot={QuatAngleDeg(Quaternion.identity, rOffTp):F2}deg td={tdTp}");
    }

    // ---------------------------------------------------------------- entry point

    private static string FindRepoRoot()
    {
        string env = Environment.GetEnvironmentVariable("DESKPET_REPO_ROOT");
        if (!string.IsNullOrEmpty(env) && File.Exists(Path.Combine(env, "UnityProject", "Assets", "_PetCore", "Physics", "SpringBoneRigBuilder.cs")))
            return env;
        foreach (string start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            DirectoryInfo d = new DirectoryInfo(start);
            while (d != null)
            {
                if (File.Exists(Path.Combine(d.FullName, "UnityProject", "Assets", "_PetCore", "Physics", "SpringBoneRigBuilder.cs")))
                    return d.FullName;
                d = d.Parent;
            }
        }
        throw new Exception("cannot locate DeskPetUnity repo root (set DESKPET_REPO_ROOT)");
    }

    private static int Main(string[] args)
    {
        _repoRoot = FindRepoRoot();
        Console.WriteLine("== WS4 v22.7 physics_geometry_tests (offline, live PetCore sources) ==");
        Console.WriteLine("repoRoot=" + _repoRoot);
        Console.WriteLine("SpringBoneRigBuilder assembly=" + RigType.Assembly.GetName().Name);
        // no crypto dependency: report source length + first line count as traceability
        string src = ReadSource();
        Console.WriteLine("sourceLength=" + src.Length + " sourceLines=" + src.Split('\n').Length);
        Console.WriteLine("schemaLength=" + new FileInfo(Path.Combine(_repoRoot, "Tools", "asset-compiler", "schema", "pet_manifest.schema.json")).Length);

        TestConeCapOrderBug();
        TestLegacySingleConstraintCompatibility();
        TestConeCapFuzz();
        TestZZZFrontBangClassifier();
        TestGameGatesAndFlags();
        TestConeLimitCountPredicate();
        TestGakumasThighLockHelper();
        TestSourceInvariants();
        TestSchema();
        TestGfl2ManifestsFrozen();
        TestWuwaAntiClipV2212();
        TestWuwaSpcrDefaultAndAntiLift();

        Console.WriteLine();
        Console.WriteLine("TOTAL pass=" + _pass + " fail=" + _fail);
        if (_fail > 0)
        {
            Console.WriteLine("FAILURES:");
            foreach (string f in Failures) Console.WriteLine("  - " + f);
            return 1;
        }
        Console.WriteLine("RESULT: PASS");
        return 0;
    }
}
