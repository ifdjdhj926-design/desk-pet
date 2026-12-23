using System;
using System.Collections.Generic;
using UnityEngine;

namespace DeskPet.Rendering
{
    /// <summary>
    /// 着色器配置注册表（T1.3）。
    /// 红线约束（T0.4 实测）：严禁依赖 URP/Lit（29 万变体且不在 Always Included），
    /// 所有未知/缺失 profile 统一回退到已锁进 Always Included 的工程自带 AnimeToon 着色器。
    /// </summary>
    public sealed class ShaderProfileRegistry
    {
        public const string UeToonShaderName = "DeskPet/AnimeToon_UE";
        public const string UnityToonShaderName = "DeskPet/AnimeToon_Unity";
        public const string ZzzToonShaderName = "DeskPet/AnimeToon_ZZZ";
        public const string EndfieldToonShaderName = "DeskPet/AnimeToon_Endfield";
        public const string WuWaToonShaderName = "DeskPet/AnimeToon_WuWa";
        public const string SnowbreakToonShaderName = "DeskPet/AnimeToon_Snowbreak";
        public const string ScspToonShaderName = "DeskPet/AnimeToon_SCSP";
        public const string VrmMToonShaderName = "VRM10/Universal Render Pipeline/MToon10";

        /// <summary>URP 默认 Lit：29.4 万变体，被 BuildPipeline 主动排除出 Always Included，打包后 Shader.Find 必为 null。</summary>
        public const string UrpLitShaderName = "Universal Render Pipeline/Lit";
        /// <summary>URP 默认 Unlit：与 Lit 同样禁止进入 Always Included。</summary>
        public const string UrpUnlitShaderName = "Universal Render Pipeline/Unlit";

        /// <summary>
        /// 禁止解析的着色器（与 Assets/Editor/BuildPipeline.cs 的 ForbiddenAlwaysIncludedShaders 保持一致）。
        /// 即使 manifest 的 shaderProfile / materialOverride.shaderVariant 直接写了 URP/Lit 名字，也必须拒绝，
        /// 否则编辑器内能解析成功（Editor 全量 shader 可见），打包后却是 null → 品红材质，属于"隐性 URP/Lit 回退"。
        /// </summary>
        private static readonly HashSet<string> ForbiddenShaderNames =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                UrpLitShaderName,
                UrpUnlitShaderName,
            };

        private readonly Dictionary<string, string> _profileToShader =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "ue_toon_wuwa", UeToonShaderName },
                { "ue_toon_snowbreak", UeToonShaderName },
                { "ue_toon_endfield", UeToonShaderName },
                { "ue_toon", UeToonShaderName },
                { "unity_toon_gfl2", UnityToonShaderName },
                { "unity_npr_gfl2", UnityToonShaderName },
                { "unity_toon_zzz", ZzzToonShaderName },
                { "endfield_toon", EndfieldToonShaderName },
                { "unity_toon_endfield", EndfieldToonShaderName },
                { "wuwa_toon", WuWaToonShaderName },
                { "snowbreak_toon", SnowbreakToonShaderName },
                { "scsp_toon", ScspToonShaderName },
                { "unity_toon", UnityToonShaderName },
                { "vrm_mtoon", VrmMToonShaderName },
            };

        // Shader.Find 每个材质都会调用一次，命中/未命中都缓存，避免逐材质重复全局查找。
        private readonly Dictionary<string, Shader> _shaderCache =
            new Dictionary<string, Shader>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _unresolvable = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private bool _forbiddenWarned;

        public void RegisterProfile(string profileName, string shaderName)
        {
            if (string.IsNullOrWhiteSpace(profileName) || string.IsNullOrWhiteSpace(shaderName)) return;
            _profileToShader[profileName.Trim()] = shaderName.Trim();
        }

        /// <summary>该着色器名是否属于明确禁止回退的 URP 默认着色器。</summary>
        public static bool IsForbiddenShaderName(string shaderName)
        {
            if (string.IsNullOrWhiteSpace(shaderName)) return false;
            return ForbiddenShaderNames.Contains(shaderName.Trim());
        }

        public Shader Resolve(string profileName)
        {
            Shader shader = null;
            if (!string.IsNullOrWhiteSpace(profileName))
            {
                string key = profileName.Trim();
                if (_profileToShader.TryGetValue(key, out string mappedName))
                    shader = FindShader(mappedName);
                else
                    // 允许直接传入 shader 全名（FindShader 内部会拦截 URP/Lit 等禁用项）
                    shader = FindShader(key);
            }

            // 统一兜底：UE Toon 优先，其次 Unity Toon；两者都已写进 Always Included。
            if (shader == null) shader = FindShader(UeToonShaderName);
            if (shader == null) shader = FindShader(UnityToonShaderName);

            if (shader == null)
            {
                Debug.LogError("[ShaderProfileRegistry] Failed to resolve DeskPet built-in toon shaders. " +
                               "Check ProjectSettings/GraphicsSettings Always Included Shaders.");
            }
            return shader;
        }

        private Shader FindShader(string shaderName)
        {
            if (string.IsNullOrWhiteSpace(shaderName)) return null;
            string key = shaderName.Trim();

            if (_shaderCache.TryGetValue(key, out Shader cached)) return cached;
            if (_unresolvable.Contains(key)) return null;

            if (ForbiddenShaderNames.Contains(key))
            {
                // 只提示一次，避免逐材质刷屏；绝不允许 URP/Lit 成为实际渲染路径。
                if (!_forbiddenWarned)
                {
                    _forbiddenWarned = true;
                    Debug.LogWarning($"[ShaderProfileRegistry] Rejected forbidden shader '{key}' " +
                                     $"(variant explosion / stripped at build). Fallback: {UeToonShaderName}.");
                }
                _unresolvable.Add(key);
                return null;
            }

            Shader shader = Shader.Find(key);
            if (shader == null) _unresolvable.Add(key);
            else _shaderCache[key] = shader;
            return shader;
        }
    }
}