using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using DeskPet.Loaders;
using UnityEngine;
using TightsProfile = DeskPet.Loaders.PetManifest.TightsProfile;

namespace DeskPet.Rendering
{
    /// <summary>
    /// v22.8 / v22.13 Phase 1A-Tuner: designer-facing hosiery presets and live material mapping
    /// (ZZZ + Endfield via unified _TightsEnabled / tightsProfile contract).
    /// Independently authored; no third-party shader/source code is copied. The mapping
    /// constants mirror the UI sliders in roster_ui.html (thickness / temperature / gloss).
    /// </summary>
    public static class TightsTuner
    {
        public sealed class PaletteEntry
        {
            public string id;
            public string label;
            public float[] color;
        }

        public sealed class PresetEntry
        {
            public string id;
            public string label;
            public string tag;
            public bool recommended;
        }

        public sealed class TightsTarget
        {
            public Material material;
            public string materialName;
            public TightsProfile baseline;
        }

        // Linear RGB, matching the shader's _Tights*Color inputs.
        public static readonly PaletteEntry[] Palette =
        {
            new PaletteEntry { id = "black", label = "纯黑", color = new[] { 0.006f, 0.007f, 0.010f } },
            new PaletteEntry { id = "charcoal", label = "炭灰", color = new[] { 0.035f, 0.038f, 0.046f } },
            new PaletteEntry { id = "caramel", label = "焦糖棕", color = new[] { 0.110f, 0.056f, 0.028f } },
            new PaletteEntry { id = "purpleGrey", label = "深紫灰", color = new[] { 0.050f, 0.042f, 0.078f } },
            new PaletteEntry { id = "milkWhite", label = "奶白", color = new[] { 0.500f, 0.480f, 0.430f } },
        };

        public static readonly PresetEntry[] Presets =
        {
            new PresetEntry { id = "manifest", label = "角色原版", tag = "" },
            new PresetEntry { id = "cool", label = "清透冷黑", tag = "推荐", recommended = true },
            new PresetEntry { id = "15d", label = "超薄透肉", tag = "15D" },
            new PresetEntry { id = "40d", label = "经典半透", tag = "40D" },
            new PresetEntry { id = "80d", label = "厚哑光", tag = "80D" },
        };

        // Cold-pink / natural / warm-skin transmission stops (linear RGB).
        public static readonly float[][] TransmitStops =
        {
            new[] { 0.46f, 0.36f, 0.35f },
            new[] { 0.49f, 0.32f, 0.27f },
            new[] { 0.52f, 0.27f, 0.18f },
        };

        public static bool IsValidPresetId(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            for (int i = 0; i < Presets.Length; i++)
                if (string.Equals(Presets[i].id, id, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public static TightsProfile CloneProfile(TightsProfile source)
        {
            var src = source ?? new TightsProfile();
            return new TightsProfile
            {
                enabled = src.enabled,
                regionIds = src.regionIds != null ? new List<int>(src.regionIds) : new List<int>(),
                uvSet = src.uvSet,
                transmitStrength = src.transmitStrength,
                transmitPower = src.transmitPower,
                transmitColor = CloneColor(src.transmitColor, new[] { 0.36f, 0.22f, 0.18f }),
                edgeStrength = src.edgeStrength,
                edgePower = src.edgePower,
                edgeColor = CloneColor(src.edgeColor, new[] { 0.018f, 0.022f, 0.032f }),
                sheenStrength = src.sheenStrength,
                sheenColor = CloneColor(src.sheenColor, new[] { 0.45f, 0.49f, 0.58f }),
                sheenCenter = src.sheenCenter,
                sheenWidth = src.sheenWidth,
                basePreserve = src.basePreserve,
            };
        }

        private static float[] CloneColor(float[] source, float[] fallback)
        {
            if (source == null || source.Length < 3) return new[] { fallback[0], fallback[1], fallback[2] };
            return new[] { source[0], source[1], source[2] };
        }

        /// <summary>Build a complete profile from the character's manifest baseline plus the named aesthetic.</summary>
        public static TightsProfile BuildPreset(string presetId, TightsProfile baseline)
        {
            TightsProfile baseProfile = baseline ?? new TightsProfile();
            string id = (presetId ?? "").Trim().ToLowerInvariant();
            if (id == "manifest")
            {
                return CloneProfile(baseProfile);
            }

            TightsProfile p = CloneProfile(baseProfile);
            p.enabled = true;
            p.uvSet = 0;

            switch (id)
            {
                case "cool":
                    // Clear cool-black: cooler pink-white transmitted skin, lighter dark edge,
                    // soft cool fiber sheen. Deliberately neutralises the old warm/yellow cast.
                    p.transmitStrength = 0.56f;
                    p.transmitPower = 1.25f;
                    p.transmitColor = new[] { 0.46f, 0.36f, 0.35f };
                    p.edgeStrength = 0.60f;
                    p.edgePower = 3.05f;
                    p.edgeColor = new[] { 0.006f, 0.007f, 0.010f };
                    p.sheenStrength = 0.080f;
                    p.sheenColor = new[] { 0.50f, 0.54f, 0.64f };
                    p.sheenWidth = 0.34f;
                    p.basePreserve = 0.72f;
                    break;
                case "15d":
                    p.transmitStrength = 0.70f;
                    p.transmitPower = 1.10f;
                    p.transmitColor = new[] { 0.48f, 0.35f, 0.31f };
                    p.edgeStrength = 0.42f;
                    p.edgePower = 3.50f;
                    p.edgeColor = new[] { 0.007f, 0.008f, 0.012f };
                    p.sheenStrength = 0.045f;
                    p.sheenWidth = 0.46f;
                    p.basePreserve = 0.78f;
                    break;
                case "40d":
                    // 40D sits slightly toward the 15D end of a convex denier/depth curve (see ref_design_notes.md).
                    p.transmitStrength = 0.42f;
                    p.transmitPower = 1.42f;
                    p.transmitColor = new[] { 0.46f, 0.32f, 0.27f };
                    p.edgeStrength = 0.72f;
                    p.edgePower = 2.85f;
                    p.edgeColor = new[] { 0.008f, 0.009f, 0.014f };
                    p.sheenStrength = 0.065f;
                    p.sheenWidth = 0.38f;
                    p.basePreserve = 0.74f;
                    break;
                case "80d":
                    p.transmitStrength = 0.12f;
                    p.transmitPower = 1.75f;
                    p.transmitColor = new[] { 0.43f, 0.29f, 0.24f };
                    p.edgeStrength = 0.92f;
                    p.edgePower = 2.15f;
                    p.edgeColor = new[] { 0.010f, 0.010f, 0.015f };
                    p.sheenStrength = 0.020f;
                    p.sheenWidth = 0.50f;
                    p.basePreserve = 0.68f;
                    break;
                default:
                    return null;
            }
            return SanitizeProfile(p, baseProfile, true);
        }

        /// <summary>
        /// Clamp untrusted input to the shader's declared ranges and pin structural fields
        /// (regionIds / uvSet / enabled) to the character's manifest baseline.
        /// </summary>
        public static TightsProfile SanitizeProfile(TightsProfile candidate, TightsProfile baseline, bool forceEnabled)
        {
            TightsProfile b = baseline ?? new TightsProfile();
            TightsProfile c = candidate ?? b;
            return new TightsProfile
            {
                enabled = forceEnabled || c.enabled,
                regionIds = b.regionIds != null ? new List<int>(b.regionIds) : new List<int>(),
                uvSet = 0,
                transmitStrength = Round4(ClampFloat(c.transmitStrength, 0f, 1f, b.transmitStrength)),
                transmitPower = Round4(ClampFloat(c.transmitPower, 0.25f, 8f, b.transmitPower)),
                transmitColor = RoundColor(ClampColor(c.transmitColor, b.transmitColor)),
                edgeStrength = Round4(ClampFloat(c.edgeStrength, 0f, 1f, b.edgeStrength)),
                edgePower = Round4(ClampFloat(c.edgePower, 0.25f, 8f, b.edgePower)),
                edgeColor = RoundColor(ClampColor(c.edgeColor, b.edgeColor)),
                sheenStrength = Round4(ClampFloat(c.sheenStrength, 0f, 1f, b.sheenStrength)),
                sheenColor = RoundColor(ClampColor(c.sheenColor, b.sheenColor)),
                sheenCenter = Round4(ClampFloat(c.sheenCenter, 0f, 1f, b.sheenCenter)),
                sheenWidth = Round4(ClampFloat(c.sheenWidth, 0.05f, 1f, b.sheenWidth)),
                basePreserve = Round4(ClampFloat(c.basePreserve, 0f, 1f, b.basePreserve)),
            };
        }

        private static float Round4(float value) => Mathf.Round(value * 10000f) / 10000f;

        private static float[] RoundColor(float[] color)
        {
            return new[] { Round4(color[0]), Round4(color[1]), Round4(color[2]) };
        }

        public static TightsProfile SanitizeStoredProfile(TightsProfile stored)
        {
            if (stored == null) return null;
            TightsProfile frame = CloneProfile(stored);
            if (frame.enabled == false) frame.enabled = true;
            return SanitizeProfile(stored, frame, true);
        }

        private static float ClampFloat(float value, float min, float max, float fallback)
        {
            if (float.IsNaN(value) || float.IsInfinity(value)) return fallback;
            return Mathf.Clamp(value, min, max);
        }

        private static float[] ClampColor(float[] color, float[] fallback)
        {
            float[] src = color != null && color.Length >= 3 ? color : fallback;
            if (src == null || src.Length < 3) return new[] { 0.5f, 0.5f, 0.5f };
            return new[]
            {
                ClampFloat(src[0], 0f, 1f, 0.5f),
                ClampFloat(src[1], 0f, 1f, 0.5f),
                ClampFloat(src[2], 0f, 1f, 0.5f),
            };
        }

        /// <summary>Enumerate all currently bound materials that have a manifest tightsProfile baseline.</summary>
        public static List<TightsTarget> FindTargets(PetCharacterInstance instance)
        {
            var targets = new List<TightsTarget>();
            if (instance == null || instance.IsDisposed || instance.Root == null || instance.Manifest?.rendering?.materialOverrides == null)
                return targets;

            var seen = new HashSet<int>();
            Renderer[] renderers = instance.Root.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null || !instance.IsRendererBound(r)) continue;
                Material[] mats = r.sharedMaterials;
                if (mats == null) continue;
                for (int j = 0; j < mats.Length; j++)
                {
                    Material m = mats[j];
                    if (m == null || !m.HasProperty("_TightsEnabled")) continue;
                    int id = m.GetInstanceID();
                    if (!seen.Add(id)) continue;
                    TightsProfile baseline = MaterialBinder.FindTightsBaseline(instance.Manifest, m.name, r.name);
                    if (baseline == null || !baseline.enabled) continue;
                    targets.Add(new TightsTarget { material = m, materialName = m.name, baseline = baseline });
                }
            }
            return targets;
        }

        public static void ApplyProfile(Material material, TightsProfile profile)
        {
            if (material == null || profile == null) return;
            MaterialBinder.ApplyTightsProfile(material, profile);
        }

        public static bool ProfilesEquivalent(TightsProfile a, TightsProfile b)
        {
            if (a == null || b == null) return ReferenceEquals(a, b);
            if (a.enabled != b.enabled || a.uvSet != b.uvSet) return false;
            if (!IntListsEqual(a.regionIds, b.regionIds)) return false;
            const float eps = 0.0015f;
            if (!Near(a.transmitStrength, b.transmitStrength, eps)) return false;
            if (!Near(a.transmitPower, b.transmitPower, eps)) return false;
            if (!Near(a.edgeStrength, b.edgeStrength, eps)) return false;
            if (!Near(a.edgePower, b.edgePower, eps)) return false;
            if (!Near(a.sheenStrength, b.sheenStrength, eps)) return false;
            if (!Near(a.sheenCenter, b.sheenCenter, eps)) return false;
            if (!Near(a.sheenWidth, b.sheenWidth, eps)) return false;
            if (!Near(a.basePreserve, b.basePreserve, eps)) return false;
            return ColorsNear(a.transmitColor, b.transmitColor, eps)
                && ColorsNear(a.edgeColor, b.edgeColor, eps)
                && ColorsNear(a.sheenColor, b.sheenColor, eps);
        }

        public static string IdentifyPreset(TightsProfile effective, TightsProfile baseline)
        {
            if (ProfilesEquivalent(effective, baseline)) return "manifest";
            for (int i = 0; i < Presets.Length; i++)
            {
                if (Presets[i].id == "manifest") continue;
                TightsProfile preset = BuildPreset(Presets[i].id, baseline);
                if (ProfilesEquivalent(effective, preset)) return Presets[i].id;
            }
            return "custom";
        }

        private static bool Near(float a, float b, float eps) => Math.Abs(a - b) <= eps;

        private static bool ColorsNear(float[] a, float[] b, float eps)
        {
            if (a == null || b == null || a.Length < 3 || b.Length < 3) return ReferenceEquals(a, b);
            return Near(a[0], b[0], eps) && Near(a[1], b[1], eps) && Near(a[2], b[2], eps);
        }

        private static bool IntListsEqual(List<int> a, List<int> b)
        {
            int na = a != null ? a.Count : 0;
            int nb = b != null ? b.Count : 0;
            if (na != nb) return false;
            for (int i = 0; i < na; i++) if (a[i] != b[i]) return false;
            return true;
        }

        // ------------------------------------------------------------ JSON helpers

        public static void AppendProfileJson(StringBuilder sb, TightsProfile p)
        {
            TightsProfile q = p ?? new TightsProfile();
            sb.Append("{\"enabled\":").Append(q.enabled ? "true" : "false");
            sb.Append(",\"regionIds\":[");
            if (q.regionIds != null)
                for (int i = 0; i < q.regionIds.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(q.regionIds[i].ToString(CultureInfo.InvariantCulture));
                }
            sb.Append("]");
            sb.Append(",\"uvSet\":").Append(q.uvSet.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"transmitStrength\":").Append(F(q.transmitStrength));
            sb.Append(",\"transmitPower\":").Append(F(q.transmitPower));
            sb.Append(",\"transmitColor\":").Append(ColorJson(q.transmitColor));
            sb.Append(",\"edgeStrength\":").Append(F(q.edgeStrength));
            sb.Append(",\"edgePower\":").Append(F(q.edgePower));
            sb.Append(",\"edgeColor\":").Append(ColorJson(q.edgeColor));
            sb.Append(",\"sheenStrength\":").Append(F(q.sheenStrength));
            sb.Append(",\"sheenColor\":").Append(ColorJson(q.sheenColor));
            sb.Append(",\"sheenCenter\":").Append(F(q.sheenCenter));
            sb.Append(",\"sheenWidth\":").Append(F(q.sheenWidth));
            sb.Append(",\"basePreserve\":").Append(F(q.basePreserve));
            sb.Append('}');
        }

        public static string ToPrettyProfileJson(TightsProfile p)
        {
            TightsProfile q = p ?? new TightsProfile();
            var sb = new StringBuilder();
            sb.Append("{\n");
            sb.Append("  \"enabled\": ").Append(q.enabled ? "true" : "false").Append(",\n");
            sb.Append("  \"regionIds\": [");
            if (q.regionIds != null)
                for (int i = 0; i < q.regionIds.Count; i++) { if (i > 0) sb.Append(", "); sb.Append(q.regionIds[i].ToString(CultureInfo.InvariantCulture)); }
            sb.Append("],\n");
            sb.Append("  \"uvSet\": ").Append(q.uvSet.ToString(CultureInfo.InvariantCulture)).Append(",\n");
            sb.Append("  \"transmitStrength\": ").Append(F(q.transmitStrength)).Append(",\n");
            sb.Append("  \"transmitPower\": ").Append(F(q.transmitPower)).Append(",\n");
            sb.Append("  \"transmitColor\": ").Append(ColorPretty(q.transmitColor)).Append(",\n");
            sb.Append("  \"edgeStrength\": ").Append(F(q.edgeStrength)).Append(",\n");
            sb.Append("  \"edgePower\": ").Append(F(q.edgePower)).Append(",\n");
            sb.Append("  \"edgeColor\": ").Append(ColorPretty(q.edgeColor)).Append(",\n");
            sb.Append("  \"sheenStrength\": ").Append(F(q.sheenStrength)).Append(",\n");
            sb.Append("  \"sheenColor\": ").Append(ColorPretty(q.sheenColor)).Append(",\n");
            sb.Append("  \"sheenCenter\": ").Append(F(q.sheenCenter)).Append(",\n");
            sb.Append("  \"sheenWidth\": ").Append(F(q.sheenWidth)).Append(",\n");
            sb.Append("  \"basePreserve\": ").Append(F(q.basePreserve)).Append("\n");
            sb.Append('}');
            return sb.ToString();
        }

        private static string F(float v)
        {
            if (float.IsNaN(v) || float.IsInfinity(v)) v = 0f;
            return v.ToString("0.#####", CultureInfo.InvariantCulture);
        }

        private static string ColorJson(float[] c)
        {
            float[] q = c ?? new[] { 0f, 0f, 0f };
            return "[" + F(q.Length > 0 ? q[0] : 0f) + "," + F(q.Length > 1 ? q[1] : 0f) + "," + F(q.Length > 2 ? q[2] : 0f) + "]";
        }

        private static string ColorPretty(float[] c)
        {
            float[] q = c ?? new[] { 0f, 0f, 0f };
            return "[" + F(q.Length > 0 ? q[0] : 0f) + ", " + F(q.Length > 1 ? q[1] : 0f) + ", " + F(q.Length > 2 ? q[2] : 0f) + "]";
        }
    }
}
