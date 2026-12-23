#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using DeskPet.Bootstrap;
using DeskPet.Rendering;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace DeskPet.Editor
{
    /// <summary>
    /// T0.1：URP 管线资产 / 主场景 / PlayerSettings 的程序化幂等生成 + CLI 一键构建。
    /// <para>
    /// CLI：
    ///   -executeMethod DeskPet.Editor.BuildPipeline.EnsureProjectAssets （只生成资产）
    ///   -executeMethod DeskPet.Editor.BuildPipeline.BuildWindows64      （生成 + 构建）
    /// </para>
    /// 产物：&lt;DeskPetUnity&gt;/Builds/DeskPet.exe + build_meta.json（含 SHA256）
    /// </summary>
    public static class BuildPipeline
    {
        private const string SettingsDir = "Assets/Settings";
        private const string PipelineAssetPath = SettingsDir + "/PetURPAsset.asset";
        private const string RendererDataPath = SettingsDir + "/PetURPRenderer.asset";
        private const string ScenesDir = "Assets/Scenes";
        private const string ScenePath = ScenesDir + "/MainPet.unity";

        // ------------------------------------------------------------ 公共入口

        [MenuItem("DeskPet/Setup Project Assets", false, 10)]
        public static void EnsureProjectAssets()
        {
            EnsureProjectAssetsInternal(false);
        }

        [MenuItem("DeskPet/Rebuild Project Assets", false, 11)]
        public static void RebuildProjectAssets()
        {
            EnsureProjectAssetsInternal(true);
        }

        [MenuItem("DeskPet/Build Windows x64", false, 20)]
        public static void BuildWindows64()
        {
            EnsureProjectAssetsInternal(false);
            VerifyPlayerSettings();
            VerifyAlwaysIncludedShaders();
            VerifyRosterUiAsset();

            string outDir = GetBuildOutputDir();
            Directory.CreateDirectory(outDir);
            string exePath = Path.Combine(outDir, "DeskPet.exe");
            string[] scenes = GetScenePaths();

            if (scenes.Length == 0)
                throw new Exception("Build aborted: no scenes in EditorBuildSettings (MainPet.unity missing).");

            var options = new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = exePath,
                target = BuildTarget.StandaloneWindows64,
                options = BuildOptions.None,
            };

            BuildReport report = UnityEditor.BuildPipeline.BuildPlayer(options);
            BuildSummary summary = report.summary;

            if (summary.result != BuildResult.Succeeded)
                throw new Exception($"Build failed: {summary.result}, errors={summary.totalErrors}, output={summary.outputPath}");

            WriteBuildMeta(exePath, summary, scenes);
            Debug.Log($"[BuildPipeline] Succeeded: {exePath} " +
                      $"size={summary.totalSize}B time={summary.totalTime} warnings={summary.totalWarnings}");
        }

        // ------------------------------------------------------------ 资产生成

        private static void VerifyRosterUiAsset()
        {
            string uiPath = Path.Combine(Application.dataPath, "StreamingAssets", "ui", "roster_ui.html");
            if (!File.Exists(uiPath))
                throw new Exception("Build aborted: StreamingAssets/ui/roster_ui.html is missing (v20.1 roster UI).");
            string html = File.ReadAllText(uiPath, Encoding.UTF8);
            bool hasExternalHttp = html.IndexOf("http://", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                   html.IndexOf("https://", StringComparison.OrdinalIgnoreCase) >= 0;
            if (hasExternalHttp || html.IndexOf("/api/roster", StringComparison.Ordinal) < 0)
                throw new Exception("Build aborted: roster_ui.html must be offline (zero external HTTP CDN) and call /api/roster.");
            Debug.Log($"[BuildPipeline] roster UI preflight OK: {new FileInfo(uiPath).Length} bytes, offline single-file");
        }

        private static void EnsureProjectAssetsInternal(bool force)
        {
            EnsureFolders();
            EnsurePlayerSettings();
            EnsureAlwaysIncludedShaders();

            UniversalRenderPipelineAsset pipeline = EnsurePipelineAsset(force);
            EnsureMainScene(force);

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            Debug.Log($"[BuildPipeline] Project assets ready: pipeline='{PipelineAssetPath}', renderer='{RendererDataPath}', scene='{ScenePath}'");
        }

        /// <summary>
        /// 运行时用 Shader.Find 取这些着色器（ShaderProfileRegistry / ControlServer 冒烟主体）。
        /// 打包时未被任何资产引用的 Shader 会被剥离，Shader.Find 返回 null，
        /// 材质回退成品红错误着色器 —— 因此必须写进 Always Included Shaders。
        /// </summary>
        private static readonly string[] RequiredShaders =
        {
            "DeskPet/AnimeToon_UE",
            "DeskPet/AnimeToon_Unity",
            "DeskPet/AnimeToon_ZZZ",
            "DeskPet/AnimeToon_Endfield",
            "DeskPet/AnimeToon_WuWa",
            "DeskPet/AnimeToon_Snowbreak",
            "DeskPet/AnimeToon_SCSP",
        };

        /// <summary>
        /// 绝对不能进 Always Included 的着色器。URP/Lit 的变体空间实测 294,912 个，
        /// 加进去会让每次构建多花数小时（实测 306 秒才编到 3,427 个），因此这里主动清除。
        /// </summary>
        private static readonly string[] ForbiddenAlwaysIncludedShaders =
        {
            "Universal Render Pipeline/Lit",
            "Universal Render Pipeline/Unlit",
        };

        private static void EnsureAlwaysIncludedShaders()
        {
            const string settingsPath = "ProjectSettings/GraphicsSettings.asset";
            UnityEngine.Object[] assets = AssetDatabase.LoadAllAssetsAtPath(settingsPath);
            if (assets == null || assets.Length == 0)
            {
                Debug.LogWarning("[BuildPipeline] GraphicsSettings.asset not found, skip always-included shaders");
                return;
            }

            var serialized = new SerializedObject(assets[0]);
            SerializedProperty list = serialized.FindProperty("m_AlwaysIncludedShaders");
            if (list == null || !list.isArray)
            {
                Debug.LogWarning("[BuildPipeline] m_AlwaysIncludedShaders not found in GraphicsSettings");
                return;
            }

            // 先清除禁止项（自愈：早期版本曾误把 URP/Lit 写进去）
            foreach (string forbiddenName in ForbiddenAlwaysIncludedShaders)
            {
                Shader forbidden = Shader.Find(forbiddenName);
                if (forbidden == null) continue;

                for (int i = list.arraySize - 1; i >= 0; i--)
                {
                    if (list.GetArrayElementAtIndex(i).objectReferenceValue != forbidden) continue;
                    list.DeleteArrayElementAtIndex(i);
                    Debug.Log($"[BuildPipeline] always-included shader removed (variant explosion): {forbiddenName}");
                }
            }

            foreach (string shaderName in RequiredShaders)
            {
                Shader shader = Shader.Find(shaderName);
                if (shader == null)
                {
                    Debug.LogWarning($"[BuildPipeline] required shader missing from project: {shaderName}");
                    continue;
                }

                bool present = false;
                for (int i = 0; i < list.arraySize; i++)
                {
                    if (list.GetArrayElementAtIndex(i).objectReferenceValue == shader)
                    {
                        present = true;
                        break;
                    }
                }
                if (present) continue;

                int index = list.arraySize;
                list.InsertArrayElementAtIndex(index);
                list.GetArrayElementAtIndex(index).objectReferenceValue = shader;
                Debug.Log($"[BuildPipeline] always-included shader added: {shaderName}");
            }

            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void VerifyAlwaysIncludedShaders()
        {
            UnityEngine.Object[] assets = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/GraphicsSettings.asset");
            if (assets == null || assets.Length == 0) return;

            var serialized = new SerializedObject(assets[0]);
            SerializedProperty list = serialized.FindProperty("m_AlwaysIncludedShaders");
            if (list == null || !list.isArray) return;

            var included = new System.Collections.Generic.HashSet<UnityEngine.Object>();
            for (int i = 0; i < list.arraySize; i++)
                included.Add(list.GetArrayElementAtIndex(i).objectReferenceValue);

            var missing = new System.Collections.Generic.List<string>();
            foreach (string shaderName in RequiredShaders)
            {
                Shader shader = Shader.Find(shaderName);
                if (shader == null || !included.Contains(shader)) missing.Add(shaderName);
            }

            foreach (string forbiddenName in ForbiddenAlwaysIncludedShaders)
            {
                Shader forbidden = Shader.Find(forbiddenName);
                if (forbidden != null && included.Contains(forbidden))
                    throw new Exception($"Always Included Shaders 含禁用项 {forbiddenName}（会引发 29 万变体编译），请先执行 EnsureProjectAssets");
            }

            if (missing.Count > 0)
                throw new Exception("Always Included Shaders 缺失（打包后会回退品红错误材质）: " + string.Join(", ", missing));
        }

        private static void EnsureFolders()
        {
            if (!AssetDatabase.IsValidFolder(SettingsDir)) AssetDatabase.CreateFolder("Assets", "Settings");
            if (!AssetDatabase.IsValidFolder(ScenesDir)) AssetDatabase.CreateFolder("Assets", "Scenes");
        }

        private static UniversalRenderPipelineAsset EnsurePipelineAsset(bool force)
        {
            var existingPipeline = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(PipelineAssetPath);
            var existingRenderer = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(RendererDataPath);

            if (!force && existingPipeline != null && existingRenderer != null)
            {
                EnsureRendererFeatures(existingRenderer);
                AssignPipeline(existingPipeline);
                return existingPipeline;
            }

            AssetDatabase.DeleteAsset(PipelineAssetPath);
            AssetDatabase.DeleteAsset(RendererDataPath);

            var rendererData = ScriptableObject.CreateInstance<UniversalRendererData>();
            rendererData.name = "PetURPRenderer";
            // 显式要求中间颜色纹理，确保 HitTestBlitFeature 在 RenderGraph 下始终可读取非 BackBuffer 的颜色目标
            rendererData.intermediateTextureMode = IntermediateTextureMode.Always;
            AssetDatabase.CreateAsset(rendererData, RendererDataPath);

            AttachFeature<HitTestBlitFeature>(rendererData);
            AttachFeature<ZzzHairThroughRenderFeature>(rendererData);
            AttachFeature<OutlineRenderFeature>(rendererData);
            AssetDatabase.SaveAssets();
            SyncRendererFeatureMap(rendererData);

            UniversalRenderPipelineAsset pipeline = UniversalRenderPipelineAsset.Create(rendererData);
            pipeline.name = "PetURPAsset";
            // 透明桌宠高画质基线：关闭 HDR 保护 Alpha 通道，开启 4× MSAA + 1.5× RenderScale + 紧致软阴影
            pipeline.supportsHDR = false;
            pipeline.msaaSampleCount = 4;
            pipeline.renderScale = 1.5f;
            pipeline.shadowDistance = 7.5f;
            pipeline.shadowDepthBias = 0.22f;
            pipeline.shadowNormalBias = 0.28f;
            AssetDatabase.CreateAsset(pipeline, PipelineAssetPath);

            // 透明桌宠只有 1 盏主方向光：单级联 + 关闭未使用的额外灯/额外灯阴影缓冲（省内存，主光软阴影不受影响）
            var pipelineSo = new SerializedObject(pipeline);
            var addLightsMode = pipelineSo.FindProperty("m_AdditionalLightsRenderingMode");
            if (addLightsMode != null) addLightsMode.intValue = 0;
            var addLightShadows = pipelineSo.FindProperty("m_AdditionalLightShadowsSupported");
            if (addLightShadows != null) addLightShadows.boolValue = false;
            var shadowCascadeCount = pipelineSo.FindProperty("m_ShadowCascadeCount");
            if (shadowCascadeCount != null) shadowCascadeCount.intValue = 1;
            pipelineSo.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(pipeline);

            AssetDatabase.SaveAssets();
            AssignPipeline(pipeline);

            Debug.Log($"[BuildPipeline] Created '{PipelineAssetPath}' + '{RendererDataPath}' (RenderGraph 默认开启，features: HitTestBlit + Outline)");
            return pipeline;
        }

        /// <summary>资产已存在时补齐缺失的 RenderFeature 并同步 m_RendererFeatureMap（幂等）。</summary>
        private static void EnsureRendererFeatures(UniversalRendererData rendererData)
        {
            bool changed = false;
            if (rendererData.intermediateTextureMode != IntermediateTextureMode.Always)
            {
                rendererData.intermediateTextureMode = IntermediateTextureMode.Always;
                changed = true;
            }
            changed |= AttachFeatureIfMissing<HitTestBlitFeature>(rendererData);
            changed |= AttachFeatureIfMissing<ZzzHairThroughRenderFeature>(rendererData);
            changed |= AttachFeatureIfMissing<OutlineRenderFeature>(rendererData);
            if (changed)
            {
                EditorUtility.SetDirty(rendererData);
                AssetDatabase.SaveAssets();
            }
            SyncRendererFeatureMap(rendererData);
        }

        private static bool AttachFeatureIfMissing<T>(UniversalRendererData rendererData) where T : ScriptableRendererFeature
        {
            List<ScriptableRendererFeature> features = rendererData.rendererFeatures;
            if (features != null)
            {
                for (int i = 0; i < features.Count; i++)
                    if (features[i] is T) return false;
            }

            AttachFeature<T>(rendererData);
            return true;
        }

        private static void AttachFeature<T>(UniversalRendererData rendererData) where T : ScriptableRendererFeature
        {
            var feature = ScriptableObject.CreateInstance<T>();
            feature.name = typeof(T).Name;
            AssetDatabase.AddObjectToAsset(feature, rendererData);
            rendererData.rendererFeatures.Add(feature);
            EditorUtility.SetDirty(feature);
        }

        /// <summary>
        /// 同步 URP 内部序列化的 m_RendererFeatureMap（子资产 localFileId 列表），
        /// 避免代码挂载 RenderFeature 后在 Inspector 中出现脏差或缺失校验告警。
        /// </summary>
        private static void SyncRendererFeatureMap(UniversalRendererData rendererData)
        {
            var so = new SerializedObject(rendererData);
            SerializedProperty mapProp = so.FindProperty("m_RendererFeatureMap");
            if (mapProp != null && mapProp.isArray)
            {
                List<ScriptableRendererFeature> features = rendererData.rendererFeatures;
                int count = features != null ? features.Count : 0;
                bool needsUpdate = mapProp.arraySize != count;

                var localIds = new long[count];
                for (int i = 0; i < count; i++)
                {
                    long localId = 0;
                    if (features[i] != null)
                        AssetDatabase.TryGetGUIDAndLocalFileIdentifier(features[i], out string guid, out localId);
                    localIds[i] = localId;
                    if (!needsUpdate && mapProp.GetArrayElementAtIndex(i).longValue != localId)
                        needsUpdate = true;
                }

                if (needsUpdate)
                {
                    mapProp.arraySize = count;
                    for (int i = 0; i < count; i++)
                        mapProp.GetArrayElementAtIndex(i).longValue = localIds[i];
                    so.ApplyModifiedPropertiesWithoutUndo();
                    rendererData.SetDirty();
                    EditorUtility.SetDirty(rendererData);
                    AssetDatabase.SaveAssets();
                }
            }
        }

        private static void AssignPipeline(UniversalRenderPipelineAsset pipeline)
        {
            GraphicsSettings.defaultRenderPipeline = pipeline;

            // 每个质量档都显式指定，避免切档时回退内置管线
            int current = QualitySettings.GetQualityLevel();
            string[] levels = QualitySettings.names;
            for (int i = 0; i < levels.Length; i++)
            {
                QualitySettings.SetQualityLevel(i, false);
                QualitySettings.renderPipeline = pipeline;
            }
            QualitySettings.SetQualityLevel(Mathf.Clamp(current, 0, Mathf.Max(0, levels.Length - 1)), false);
        }

        // ------------------------------------------------------------ 主场景

        private static void EnsureMainScene(bool force)
        {
            if (!force && File.Exists(ScenePath))
            {
                EnsureSceneInBuildSettings();
                return;
            }

            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var cameraGo = new GameObject("Main Camera");
            cameraGo.tag = "MainCamera";
            var camera = cameraGo.AddComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0f, 0f, 0f, 0f); // 真透明底
            camera.allowHDR = false;
            camera.allowMSAA = true;
            camera.nearClipPlane = 0.05f;
            camera.farClipPlane = 50f;
            camera.fieldOfView = 30f;
            cameraGo.transform.position = new Vector3(0f, 0.95f, -3f);
            cameraGo.transform.LookAt(new Vector3(0f, 0.95f, 0f));
            cameraGo.AddComponent<AudioListener>();

            // 显式序列化 URP 相机附加组件，锁死关闭后处理与抗锯齿，保护透明 Alpha 通道
            UniversalAdditionalCameraData urpCam = camera.GetUniversalAdditionalCameraData();
            urpCam.renderPostProcessing = false;
            urpCam.antialiasing = AntialiasingMode.None;
            urpCam.requiresColorOption = CameraOverrideOption.Off;
            urpCam.requiresDepthOption = CameraOverrideOption.Off;

            var lightGo = new GameObject("Directional Light");
            var light = lightGo.AddComponent<Light>();
            light.type = LightType.Directional;
            light.color = new Color(1f, 0.985f, 0.96f, 1f);
            light.intensity = 1.06f;
            light.shadows = LightShadows.Soft;
            light.shadowBias = 0.02f;
            light.shadowNormalBias = 0.25f;
            lightGo.transform.rotation = Quaternion.Euler(34f, -26f, 0f);

            var appGo = new GameObject("PetApp");
            var bootstrap = appGo.AddComponent<PetAppBootstrap>();
            var serialized = new SerializedObject(bootstrap);
            SerializedProperty mainCameraProp = serialized.FindProperty("mainCamera");
            if (mainCameraProp != null)
            {
                mainCameraProp.objectReferenceValue = camera;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }

            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene, ScenePath);
            EnsureSceneInBuildSettings();

            Debug.Log($"[BuildPipeline] Created scene '{ScenePath}' (transparent camera + URP camera data + directional light + PetAppBootstrap)");
        }

        private static void EnsureSceneInBuildSettings()
        {
            var scenes = new List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);
            bool present = false;
            for (int i = 0; i < scenes.Count; i++)
                if (scenes[i].path == ScenePath) { present = true; break; }

            if (present) return;

            scenes.Insert(0, new EditorBuildSettingsScene(ScenePath, true));
            EditorBuildSettings.scenes = scenes.ToArray();
            Debug.Log($"[BuildPipeline] Added '{ScenePath}' to EditorBuildSettings.");
        }

        private static string[] GetScenePaths()
        {
            var list = new List<string>();
            EditorBuildSettingsScene[] scenes = EditorBuildSettings.scenes;
            for (int i = 0; i < scenes.Length; i++)
                if (scenes[i].enabled) list.Add(scenes[i].path);
            return list.ToArray();
        }

        // ------------------------------------------------------------ PlayerSettings

        private static void EnsurePlayerSettings()
        {
            PlayerSettings.runInBackground = true;
            PlayerSettings.useFlipModelSwapchain = false; // 红线：开启会导致 DWM 透明失效变黑底
            PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
            PlayerSettings.resizableWindow = false;
            PlayerSettings.allowFullscreenSwitch = false; // 禁止 Alt+Enter 误切全屏破坏 DWM 透明窗口

            // 默认分辨率与 AppConfig 默认值保持单一来源，避免玩家以 1920x1080 起步产生大窗闪烁
            var windowDefaults = new AppConfig();
            PlayerSettings.defaultIsNativeResolution = false;
            PlayerSettings.defaultScreenWidth = windowDefaults.windowWidth;
            PlayerSettings.defaultScreenHeight = windowDefaults.windowHeight;

            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { GraphicsDeviceType.Direct3D11 });

            // v22.8 Fix1：QualitySettings Ultra / Very High 的 antiAliasing 原为 2x。真实桌面窗口路径
            // 用 Screen.msaaSamples 决定 backbuffer import 的采样数，2x 会把 URP Asset 的 4x MSAA 降档
            // （RtCaptureService 的离屏 RT 走 targetTexture.antiAliasing=4，所以此前抓图看不出来）。
            // 把全部质量档对齐到 4x；运行期 PetAppBootstrap 再兜底一次并打印 [AA] 实测值。
            int qCurrent = QualitySettings.GetQualityLevel();
            string[] qNames = QualitySettings.names;
            for (int qi = 0; qi < qNames.Length; qi++)
            {
                QualitySettings.SetQualityLevel(qi, false);
                QualitySettings.antiAliasing = 4;
            }
            QualitySettings.SetQualityLevel(Mathf.Clamp(qCurrent, 0, Mathf.Max(0, qNames.Length - 1)), false);

            Debug.Log($"[BuildPipeline] PlayerSettings applied: runInBackground=true, flipModelSwapchain=false, " +
                      $"fullScreenMode=Windowed, resizableWindow=false, allowFullscreenSwitch=false, " +
                      $"defaultScreen={windowDefaults.windowWidth}x{windowDefaults.windowHeight}, graphicsAPI=D3D11");
        }

        /// <summary>构建前硬断言：任一不符即中止（见 docs/01 §5.1 红线）。</summary>
        public static void VerifyPlayerSettings()
        {
            var problems = new List<string>();

            if (!PlayerSettings.runInBackground)
                problems.Add("Run In Background 必须为 true");

            if (PlayerSettings.useFlipModelSwapchain)
                problems.Add("Use DXGI Flip Model Swapchain for D3D11 必须为 false（否则 DWM 透明失效）");

            if (PlayerSettings.fullScreenMode != FullScreenMode.Windowed)
                problems.Add($"Fullscreen Mode 必须为 Windowed（当前 {PlayerSettings.fullScreenMode}）");

            if (PlayerSettings.resizableWindow)
                problems.Add("Resizable Window 必须为 false");

            if (PlayerSettings.allowFullscreenSwitch)
                problems.Add("Allow Fullscreen Switch 必须为 false（防止 Alt+Enter 破坏透明窗口）");

            var windowDefaults = new AppConfig();
            if (PlayerSettings.defaultIsNativeResolution)
                problems.Add("Default Is Native Resolution 必须为 false");
            if (PlayerSettings.defaultScreenWidth != windowDefaults.windowWidth ||
                PlayerSettings.defaultScreenHeight != windowDefaults.windowHeight)
                problems.Add($"默认窗口尺寸必须为 {windowDefaults.windowWidth}x{windowDefaults.windowHeight}" +
                             $"（当前 {PlayerSettings.defaultScreenWidth}x{PlayerSettings.defaultScreenHeight}）");

            if (PlayerSettings.GetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64))
                problems.Add("Graphics API 不得使用默认列表（必须显式 D3D11）");
            else
            {
                GraphicsDeviceType[] apis = PlayerSettings.GetGraphicsAPIs(BuildTarget.StandaloneWindows64);
                if (apis == null || apis.Length == 0 || apis[0] != GraphicsDeviceType.Direct3D11)
                    problems.Add($"Graphics API 首选必须为 Direct3D11（当前 {(apis == null || apis.Length == 0 ? "empty" : apis[0].ToString())}）");
            }

            if (GraphicsSettings.defaultRenderPipeline == null)
                problems.Add("GraphicsSettings.defaultRenderPipeline 为空（URP 资产未指定）");

            if (QualitySettings.antiAliasing != 4)
                problems.Add($"QualitySettings.antiAliasing 必须为 4（当前 {QualitySettings.antiAliasing}；" +
                             "否则真实桌面窗口 Screen.msaaSamples 与 URP Asset 的 4x MSAA 不一致）");

            // v22.8 Fix1：透明窗口抗锯齿回归护栏。真实桌面锯齿来自 Outline Pass 的硬边/纵横比 bug（见 shader），
            // 但硬件 MSAA 4x 是 Outline 唯一的屏幕覆盖采样来源，必须保证它不会在后续改动中被静默降为 1x/被后处理 AA 替换。
            var urpAsset = GraphicsSettings.defaultRenderPipeline as UniversalRenderPipelineAsset;
            if (urpAsset != null)
            {
                if (urpAsset.msaaSampleCount != 4)
                    problems.Add($"URP MSAA 必须为 4x（当前 {urpAsset.msaaSampleCount}）");
                if (urpAsset.supportsHDR)
                    problems.Add("URP supportsHDR 必须为 false（保护透明 Alpha 通道）");
                if (Mathf.Abs(urpAsset.renderScale - 1.5f) > 0.001f)
                    problems.Add($"URP RenderScale 必须为 1.5（当前 {urpAsset.renderScale}）");
                if (!urpAsset.allowPostProcessAlphaOutput)
                    problems.Add("URP allowPostProcessAlphaOutput 必须为 true");
                if (urpAsset.scriptableRenderer == null || !urpAsset.scriptableRenderer.supportedRenderingFeatures.msaa)
                    problems.Add("当前 URP Renderer 不支持硬件 MSAA（透明窗口 AA 会退化）");
                var urd = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(RendererDataPath);
                if (urd == null)
                    problems.Add("PetURPRenderer.asset 未找到");
                else
                {
                    if (urd.intermediateTextureMode != IntermediateTextureMode.Always)
                        problems.Add("PetURPRenderer.intermediateTextureMode 必须为 Always（RenderGraph 下 MSAA 中间目标）");
                    if (urd.renderingMode != RenderingMode.Forward)
                        problems.Add($"PetURPRenderer 必须为 Forward（当前 {urd.renderingMode}）");
                }
                if (File.Exists(ScenePath))
                {
                    string sceneYaml = File.ReadAllText(ScenePath);
                    if (!sceneYaml.Contains("m_AllowMSAA: 1"))
                        problems.Add("MainPet 主相机 allowMSAA 必须为 1（4x MSAA 才会生效）");
                    if (!sceneYaml.Contains("m_Antialiasing: 0"))
                        problems.Add("MainPet 主相机 URP antialiasing 必须为 None（禁止 FXAA 破坏透明 Alpha）");
                }
            }

            if (problems.Count > 0)
                throw new Exception("[BuildPipeline] PlayerSettings 校验失败：" + Environment.NewLine + " - " + string.Join(Environment.NewLine + " - ", problems));

            Debug.Log("[BuildPipeline] PlayerSettings 校验通过（5 项红线 + 禁全屏切换 + URP 资产）。");
        }

        // ------------------------------------------------------------ 构建产物

        private static string GetBuildOutputDir()
        {
            // <DeskPetUnity>/Builds （UnityProject 的上一级的上一级）
            return Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "Builds"));
        }

        [Serializable]
        private sealed class BuildMeta
        {
            public string exe;
            public string sha256;
            public string contentHash;
            public long sizeBytes;
            public string utc;
            public string unityVersion;
            public string target;
            public string[] scenes;
            public int totalWarnings;
            public string result;
        }

        private static void WriteBuildMeta(string exePath, BuildSummary summary, string[] scenes)
        {
            var meta = new BuildMeta
            {
                exe = Path.GetFileName(exePath),
                sha256 = ComputeSha256(exePath),
                contentHash = ComputeBuildContentHash(Path.GetDirectoryName(exePath)),
                sizeBytes = (long)summary.totalSize,
                utc = DateTime.UtcNow.ToString("o"),
                unityVersion = Application.unityVersion,
                target = summary.platform.ToString(),
                scenes = scenes,
                totalWarnings = summary.totalWarnings,
                result = summary.result.ToString(),
            };

            string metaPath = Path.Combine(Path.GetDirectoryName(exePath) ?? ".", "build_meta.json");
            File.WriteAllText(metaPath, JsonUtility.ToJson(meta, true));
            Debug.Log($"[BuildPipeline] build_meta.json -> {metaPath} (sha256={meta.sha256})");
        }

        /// <summary>
        /// 整包内容哈希：把所有构建产物（排除 Burst 调试目录与 .pdb）按相对路径排序后逐个哈希再汇总。
        /// 仅 hash DeskPet.exe 无法区分新旧构建（exe 是原生 stub，业务代码在 DeskPet_Data/Managed 下）。
        /// </summary>
        private static string ComputeBuildContentHash(string outDir)
        {
            if (string.IsNullOrEmpty(outDir) || !Directory.Exists(outDir)) return string.Empty;

            var relativePaths = new List<string>();
            foreach (string file in Directory.GetFiles(outDir, "*", SearchOption.AllDirectories))
            {
                string relative = file.Substring(outDir.Length + 1).Replace('\\', '/');
                if (relative.StartsWith("UnityProject_BurstDebugInformation_DoNotShip/", StringComparison.OrdinalIgnoreCase)) continue;
                if (relative.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)) continue;
                relativePaths.Add(relative);
            }

            relativePaths.Sort(StringComparer.Ordinal);

            var manifest = new StringBuilder();
            for (int i = 0; i < relativePaths.Count; i++)
            {
                string relative = relativePaths[i];
                manifest.Append(relative).Append(':').Append(ComputeSha256(Path.Combine(outDir, relative))).Append('\n');
            }

            using (var sha = SHA256.Create())
            {
                byte[] bytes = Encoding.UTF8.GetBytes(manifest.ToString());
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", string.Empty).ToLowerInvariant();
            }
        }

        private static string ComputeSha256(string path)
        {
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(path))
            {
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", string.Empty).ToLowerInvariant();
            }
        }
    }
}
#endif
