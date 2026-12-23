#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;
using UnityEngine.Rendering;

namespace DeskPet.Editor
{
    /// <summary>
    /// Phase 0 environment / scaffold verification gate.
    /// CLI: Unity.exe -batchmode -quit -projectPath UnityProject -executeMethod DeskPet.Editor.Phase0Validator.Run -logFile -
    /// Exit code 0 = every hard check passed. Report JSON: UserData/gate-reports/phase0-verify.json
    /// </summary>
    public static class Phase0Validator
    {
        private static readonly string[] ShaderPaths =
        {
            "Assets/Shaders/AnimeToon_Unity.shader",
            "Assets/Shaders/AnimeToon_UE.shader",
            "Assets/Shaders/AnimeToon_ZZZ.shader",
            "Assets/Shaders/AnimeToon_Endfield.shader",
            "Assets/Shaders/AnimeToon_WuWa.shader",
            "Assets/Shaders/AnimeToon_Snowbreak.shader",
            "Assets/Shaders/AnimeToon_SCSP.shader",
        };

        private static readonly string[] ShaderNames =
        {
            "DeskPet/AnimeToon_Unity",
            "DeskPet/AnimeToon_UE",
            "DeskPet/AnimeToon_ZZZ",
            "DeskPet/AnimeToon_Endfield",
            "DeskPet/AnimeToon_WuWa",
            "DeskPet/AnimeToon_Snowbreak",
            "DeskPet/AnimeToon_SCSP",
        };

        // Assemblies our runtime code links against; a missing one means a package did not resolve.
        private static readonly string[] RequiredAssemblies =
        {
            "glTFast",
            "UniGLTF",
            "VRM",
            "VRM10",
            "Unity.Burst",
            "Unity.Collections",
            "Unity.Mathematics",
            "Unity.RenderPipelines.Universal.Runtime",
            "Unity.RenderPipelines.Core.Runtime",
        };

        [Serializable]
        public sealed class CheckResult
        {
            public string name;
            public string status;   // PASS / FAIL / WARN
            public string detail;
        }

        [Serializable]
        public sealed class Report
        {
            public string unityVersion;
            public string generatedUtc;
            public string projectPath;
            public bool success;
            public int failures;
            public int warnings;
            public List<CheckResult> checks = new List<CheckResult>();
        }

        public static void Run()
        {
            var report = new Report
            {
                unityVersion = Application.unityVersion,
                generatedUtc = DateTime.UtcNow.ToString("o"),
                projectPath = Application.dataPath,
            };

            try
            {
                Verify(report);
            }
            catch (Exception ex)
            {
                report.checks.Add(new CheckResult { name = "validator-exception", status = "FAIL", detail = ex.ToString() });
            }

            report.failures = report.checks.Count(c => c.status == "FAIL");
            report.warnings = report.checks.Count(c => c.status == "WARN");
            report.success = report.failures == 0;

            string json = JsonUtility.ToJson(report, true);
            string outDir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "UserData", "gate-reports"));
            Directory.CreateDirectory(outDir);
            string outPath = Path.Combine(outDir, "phase0-verify.json");
            File.WriteAllText(outPath, json);

            var sb = new StringBuilder();
            sb.AppendLine("[Phase0Validator] ===== PHASE 0 VERIFICATION =====");
            foreach (var c in report.checks)
                sb.AppendLine($"[Phase0Validator] [{c.status}] {c.name} :: {c.detail}");
            sb.AppendLine($"[Phase0Validator] RESULT failures={report.failures} warnings={report.warnings} success={report.success}");
            sb.AppendLine($"[Phase0Validator] report -> {outPath}");
            sb.Append("[Phase0Validator] ===============================");

            if (report.success) Debug.Log(sb.ToString());
            else Debug.LogError(sb.ToString());

            EditorApplication.Exit(report.success ? 0 : 1);
        }

        /// <summary>v20.1 CLI 别名：-executeMethod DeskPet.Editor.Phase0Validator.RunFromCli。</summary>
        public static void RunFromCli()
        {
            Run();
        }

        private static void Verify(Report report)
        {
            bool compileFailed = EditorUtility.scriptCompilationFailed;
            Check(report, "script-compilation", !compileFailed,
                compileFailed ? "EditorUtility.scriptCompilationFailed = true" : "Assembly-CSharp compiled with 0 errors");

            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            foreach (string asm in new[] { "Assembly-CSharp.dll", "Assembly-CSharp-Editor.dll" })
            {
                string path = Path.Combine(projectRoot, "Library", "ScriptAssemblies", asm);
                if (!File.Exists(path))
                {
                    Check(report, "assembly:" + asm, false, "missing");
                    continue;
                }

                var info = new FileInfo(path);
                string modified = info.LastWriteTimeUtc.ToString("o");
                Check(report, "assembly:" + asm, true,
                    $"{info.Length} bytes, sha256={Sha256(path)}, modifiedUtc={modified}");
            }

            HashSet<string> available = new HashSet<string>(StringComparer.Ordinal);
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                string n = a.GetName().Name;
                if (n != null) available.Add(n);
            }

            foreach (var a in CompilationPipeline.GetAssemblies(AssembliesType.Editor))
                if (a.name != null) available.Add(a.name);

            foreach (string required in RequiredAssemblies)
            {
                Check(report, "package:" + required, available.Contains(required),
                    available.Contains(required) ? "resolved" : "NOT resolved (missing package or compile reference)");
            }

            foreach (string path in ShaderPaths)
            {
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
                Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
                if (shader == null)
                {
                    Check(report, "shader:" + Path.GetFileName(path), false, "shader asset could not be imported");
                    continue;
                }

                int messageCount = ShaderUtil.GetShaderMessageCount(shader);
                var messages = ShaderUtil.GetShaderMessages(shader);
                bool hasError = false;
                var detail = new StringBuilder();
                detail.Append($"messages={messageCount}");

                foreach (var m in messages)
                {
                    // Avoid naming the severity enum type: it lives in a different namespace across Unity versions.
                    string severity = m.severity.ToString();
                    if (severity.IndexOf("Error", StringComparison.OrdinalIgnoreCase) >= 0) hasError = true;
                    detail.Append($" | {severity}: {m.message} ({m.file}:{m.line})");
                }

                Check(report, "shader:" + Path.GetFileName(path), !hasError, detail.ToString());
            }

            foreach (string shaderName in ShaderNames)
            {
                Shader s = Shader.Find(shaderName);
                Check(report, "shader-find:" + shaderName, s != null,
                    s != null ? $"resolved (supported={s.isSupported})" : "Shader.Find returned null");
            }

            RenderPipelineAsset srp = GraphicsSettings.defaultRenderPipeline;
            if (srp == null) srp = QualitySettings.renderPipeline;
            Check(report, "urp-pipeline-asset", srp != null,
                srp != null ? $"assigned: {srp.GetType().Name}" : "no SRP asset assigned (project renders with built-in pipeline)",
                hard: false);

            string scenesDir = Path.Combine(projectRoot, "Assets", "Scenes");
            string[] scenes = Directory.Exists(scenesDir)
                ? Directory.GetFiles(scenesDir, "*.unity", SearchOption.AllDirectories)
                : Array.Empty<string>();
            Check(report, "scene:MainPet", scenes.Length > 0,
                scenes.Length > 0 ? $"{scenes.Length} scene(s) under Assets/Scenes" : "Assets/Scenes is empty (MainPet.unity not created yet)",
                hard: false);

            Check(report, "userdata:config", File.Exists(Path.Combine(projectRoot, "..", "UserData", "config.json")),
                "UserData/config.json", hard: false);

            string rosterUi = Path.Combine(projectRoot, "Assets", "StreamingAssets", "ui", "roster_ui.html");
            bool rosterUiExists = File.Exists(rosterUi);
            string uiDetail = rosterUiExists ? $"{new FileInfo(rosterUi).Length} bytes, {rosterUi}" : "missing StreamingAssets/ui/roster_ui.html";
            int externalUrls = 0;
            bool hasRosterApi = false;
            if (rosterUiExists)
            {
                string html = File.ReadAllText(rosterUi, Encoding.UTF8);
                externalUrls = Regex.Matches(html, @"https?://", RegexOptions.IgnoreCase).Count;
                hasRosterApi = html.IndexOf("/api/roster", StringComparison.Ordinal) >= 0;
                uiDetail += $", externalHttpUrls={externalUrls}, hasRosterApi={hasRosterApi}";
            }
            Check(report, "roster-ui", rosterUiExists && externalUrls == 0 && hasRosterApi, uiDetail);
        }

        private static void Check(Report report, string name, bool ok, string detail, bool hard = true)
        {
            report.checks.Add(new CheckResult
            {
                name = name,
                status = ok ? "PASS" : (hard ? "FAIL" : "WARN"),
                detail = detail ?? "",
            });
        }

        private static string Sha256(string path)
        {
            using var sha = SHA256.Create();
            using var fs = File.OpenRead(path);
            return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
        }
    }
}
#endif
