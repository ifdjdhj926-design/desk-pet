using System.Collections.Generic;
using DeskPet.Bootstrap;
using DeskPet.Loaders;
using UnityEngine;

namespace DeskPet.Rendering
{
    /// <summary>
    /// v22.8 Phase 1A-Tuner: global outline runtime state.
    /// MaterialBinder records each material's authored outline width/pass state once (at load),
    /// then every global toggle / width change is applied here from that immutable baseline.
    /// No shader file is modified. OutlinePass is disabled via Material.SetShaderPassEnabled;
    /// VRM10 MToon's separate MToonOutline pass + _OutlineWidthMode are handled as well.
    /// </summary>
    public static class OutlineTuner
    {
        public const float DefaultWidthMultiplier = 1f;
        public const float MaxWidthMultiplier = 2f;

        public sealed class Baseline
        {
            public float width;
            public bool passEnabled;
            public bool hasMinPixels;
            public float minPixels;
            public bool isMtoon;
            public float mtoonMode;
            public bool mtoonPassEnabled;
        }

        private sealed class RuntimeStats
        {
            public int trackedMaterials;
            public int activeOutlinePasses;
            public int mtoonMaterials;
            public int mtoonOutlineActive;
        }

        private static readonly Dictionary<int, Baseline> s_baselines = new Dictionary<int, Baseline>();
        private static readonly RuntimeStats s_stats = new RuntimeStats();

        public static int TrackedMaterialCount => s_baselines.Count;

        /// <summary>
        /// Called once per bound material after the manifest outline config has been resolved.
        /// Captures the original (multiplier-free) width and authored pass state, then applies
        /// the currently selected global state immediately.
        /// </summary>
        public static void RegisterBaseline(PetCharacterInstance owner, Material material, float baselineWidth, bool baselinePassEnabled)
        {
            if (material == null) return;

            var b = new Baseline
            {
                width = Mathf.Max(0f, baselineWidth),
                passEnabled = baselinePassEnabled,
            };
            if (material.HasProperty("_OutlineMinPixels"))
            {
                b.hasMinPixels = true;
                b.minPixels = material.GetFloat("_OutlineMinPixels");
            }
            if (material.HasProperty("_OutlineWidthMode"))
            {
                b.isMtoon = true;
                b.mtoonMode = material.GetFloat("_OutlineWidthMode");
                b.mtoonPassEnabled = baselinePassEnabled && b.mtoonMode > 0.5f;
            }

            s_baselines[material.GetInstanceID()] = b;
            ApplyToMaterial(material, b, AppearanceOverrides.OutlineEnabled, AppearanceOverrides.OutlineWidthMultiplier);
        }

        /// <summary>Replace all outline material values from their stored load-time baselines.</summary>
        public static void ApplyToInstance(PetCharacterInstance instance, bool enabled, float widthMultiplier)
        {
            if (instance == null || instance.IsDisposed || instance.Root == null) return;

            float mult = ClampMultiplier(widthMultiplier);
            Renderer[] renderers = instance.Root.GetComponentsInChildren<Renderer>(true);
            var seen = new HashSet<int>();
            var matched = new List<KeyValuePair<Material, Baseline>>();
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null || !instance.IsRendererBound(r)) continue;
                Material[] mats = r.sharedMaterials;
                if (mats == null) continue;
                for (int j = 0; j < mats.Length; j++)
                {
                    Material m = mats[j];
                    if (m == null) continue;
                    int id = m.GetInstanceID();
                    if (!s_baselines.TryGetValue(id, out Baseline b)) continue;
                    if (!seen.Add(id)) continue;
                    ApplyToMaterial(m, b, enabled, mult);
                    matched.Add(new KeyValuePair<Material, Baseline>(m, b));
                }
            }

            // Keep baselines only for currently bound materials. Never prune on an empty scan:
            // ApplyRenderers may be called repeatedly for lazy part bindings during the same load.
            if (seen.Count > 0)
            {
                var stale = new List<int>();
                foreach (int id in s_baselines.Keys)
                {
                    if (!seen.Contains(id)) stale.Add(id);
                }
                for (int i = 0; i < stale.Count; i++) s_baselines.Remove(stale[i]);
            }

            s_stats.trackedMaterials = matched.Count;
            s_stats.activeOutlinePasses = 0;
            s_stats.mtoonMaterials = 0;
            s_stats.mtoonOutlineActive = 0;
            for (int i = 0; i < matched.Count; i++)
            {
                Baseline b = matched[i].Value;
                if (IsEffectivelyEnabled(enabled, b, mult))
                {
                    s_stats.activeOutlinePasses++;
                    if (b.isMtoon) s_stats.mtoonOutlineActive++;
                }
                if (b.isMtoon) s_stats.mtoonMaterials++;
            }
        }

        public static bool HasTrackedInstance(PetCharacterInstance instance)
        {
            return instance != null && !instance.IsDisposed && instance.Root != null && s_stats.trackedMaterials > 0;
        }

        public static void AppendRuntimeJson(System.Text.StringBuilder sb, bool enabled, float widthMultiplier)
        {
            bool active = enabled && ClampMultiplier(widthMultiplier) > 0.0001f;
            sb.Append("{\"trackedMaterials\":").Append(s_stats.trackedMaterials)
              .Append(",\"activeOutlinePasses\":").Append(active ? s_stats.activeOutlinePasses : 0)
              .Append(",\"mtoonMaterials\":").Append(s_stats.mtoonMaterials)
              .Append(",\"mtoonOutlineActive\":").Append(active ? s_stats.mtoonOutlineActive : 0)
              .Append('}');
        }

        public static float ClampMultiplier(float value)
        {
            if (float.IsNaN(value) || float.IsInfinity(value)) return DefaultWidthMultiplier;
            return Mathf.Clamp(value, 0f, MaxWidthMultiplier);
        }

        private static bool IsEffectivelyEnabled(bool enabled, Baseline b, float mult)
        {
            return enabled && b != null && b.passEnabled && mult > 0.0001f;
        }

        private static void ApplyToMaterial(Material m, Baseline b, bool enabled, float mult)
        {
            if (m == null || b == null) return;
            bool on = IsEffectivelyEnabled(enabled, b, mult);
            float effectiveWidth = on ? b.width * mult : 0f;

            if (m.HasProperty("_OutlineWidth")) m.SetFloat("_OutlineWidth", effectiveWidth);
            // ZZZ's v22.8 Fix1 outline has a screen-pixel floor. Scale it with the same
            // multiplier, otherwise 0.35x would still clamp at 0.9px and feel unresponsive.
            if (b.hasMinPixels) m.SetFloat("_OutlineMinPixels", on ? b.minPixels * mult : 0f);

            // Primary pass used by AnimeToon_Unity / AnimeToon_UE / AnimeToon_ZZZ and
            // the global OutlineRenderFeature. This is the authoritative material-level off switch.
            m.SetShaderPassEnabled("OutlinePass", on);

            // VRM10 MToon (UniVRM) has its own MToonOutline pass and _OutlineWidthMode
            // (0 = none, 1 = world, 2 = screen). It is not covered by OutlinePass.
            if (b.isMtoon)
            {
                bool mtoonOn = on && b.mtoonMode > 0.5f;
                if (m.HasProperty("_OutlineWidthMode")) m.SetFloat("_OutlineWidthMode", mtoonOn ? b.mtoonMode : 0f);
                m.SetShaderPassEnabled("MToonOutline", mtoonOn);
            }
        }
    }
}
