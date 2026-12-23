using System;
using System.IO;
using DeskPet.Animation;
using DeskPet.Automation;
using DeskPet.Loaders;
using DeskPet.Platform.Win32;
using DeskPet.Rendering;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace DeskPet.Bootstrap
{
    public sealed class PetAppBootstrap : MonoBehaviour
    {
        [Header("Scene References")]
        [SerializeField] private Camera mainCamera;

        public AppConfig Config { get; private set; }
        public Win32WindowController WindowController { get; private set; }
        public AlphaHitTestController HitTestController { get; private set; }
        public TrayIconController TrayController { get; private set; }
        public FullscreenGuard FullscreenGuard { get; private set; }
        public ProceduralLookAt LookAtController { get; private set; }
        public PetInteractionController InteractionController { get; private set; }
        public ShaderProfileRegistry ShaderRegistry { get; private set; }
        public CameraFitter CameraFitter { get; private set; }
        public PetCharacterManager CharacterManager { get; private set; }
        public RtCaptureService CaptureService { get; private set; }
        public TelemetryCollector Telemetry { get; private set; }
        public ControlServer ControlServer { get; private set; }
        public RosterService Roster { get; private set; }
        public GroundShadowController GroundShadowController { get; private set; }

        private async void Awake()
        {
            Application.runInBackground = true;
            Config = AppConfig.LoadFromArgsAndDisk();
            // 显式关闭 VSync，避免 Ultra 质量档默认 vSyncCount=1 导致 Application.targetFrameRate（含待机降帧）被忽略
            QualitySettings.vSyncCount = 0;
            // v22.4: 先加载独立桌面体验偏好（desktop_prefs.json），再由 FullscreenGuard 接管帧率调度。
            DesktopPrefs.Initialize(Config);
            // v22.8 Tuner: 独立外观覆盖（appearance_overrides.json）在桌面偏好之后加载，
            // 让描边开关/倍率与按角色丝袜覆盖成为主来源；不改 config.json / manifest。
            AppearanceOverrides.Initialize(Config);
            // v22.15 SCSP: 独立模块化换装配置持久化（scsp_wardrobe_prefs.json），绝不写入 config.json。
            ScspWardrobePrefs.Initialize(Config);

            if (mainCamera == null) mainCamera = Camera.main;
            if (mainCamera != null)
            {
                mainCamera.clearFlags = CameraClearFlags.SolidColor;
                mainCamera.backgroundColor = new Color(0f, 0f, 0f, 0f);
                mainCamera.allowMSAA = true;
            }
            // v22.8 Fix1: QualitySettings Ultra 档曾为 2x MSAA -> Screen.msaaSamples=2，而 URP Asset=4x。
            // 真实桌面窗口路径以 Screen.msaaSamples 导入 backbuffer，故在 Awake 兜底对齐到 4x（不启任何后处理 AA）。
            if (QualitySettings.antiAliasing != 4) QualitySettings.antiAliasing = 4;
            if (Screen.msaaSamples != 4) Screen.SetMSAASamples(4);
            // 记录真实生效的透明窗口 AA 状态（QA 从 Player.log 读取 [AA] 行；不改 DWM 路径）。
            LogMsaaState(mainCamera);

            ShaderRegistry = new ShaderProfileRegistry();
            CameraFitter = new CameraFitter(mainCamera);

            CharacterManager = gameObject.AddComponent<PetCharacterManager>();
            CharacterManager.Initialize(Config, ShaderRegistry, CameraFitter);
            CharacterManager.RegisterLoader(new GltfPackageLoader(ShaderRegistry));
            CharacterManager.RegisterLoader(new VrmLoader());
            CharacterManager.RegisterLoader(new AssetBundleLoader());
            CharacterManager.RegisterLoader(new MmdNativeLoader());

            // v22.4: 可开关的地面软阴影（默认关；由 desktop_prefs.json 的 groundShadow 控制）。
            GroundShadowController = gameObject.AddComponent<GroundShadowController>();
            GroundShadowController.Initialize(CharacterManager);

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            // 注意：不要在这里调 Screen.SetResolution —— Unity 会在帧末按"原始带边框窗口"的
            // 尺寸公式再算一次窗口矩形（实测 520x746 被撑成 536x785），覆盖掉 Win32 精确设值。
            // 初始尺寸由 PlayerSettings.defaultScreenWidth/Height 保证，最终尺寸由 Win32WindowController 接管。
            WindowController = gameObject.AddComponent<Win32WindowController>();
            WindowController.Initialize(Config);

            HitTestController = gameObject.AddComponent<AlphaHitTestController>();
            HitTestController.Initialize(WindowController);

            LookAtController = gameObject.AddComponent<ProceduralLookAt>();
            // 显式 --control-port 是 QA 夹具（默认关闭视线跟随以保确定性）；自动端口/正常双击保持启用。
            LookAtController.Initialize(CharacterManager, WindowController, defaultEnabled: !Config.ControlPortExplicit);

            InteractionController = gameObject.AddComponent<PetInteractionController>();
            InteractionController.Initialize(CharacterManager, mainCamera, WindowController);

            FullscreenGuard = gameObject.AddComponent<FullscreenGuard>();
            FullscreenGuard.Initialize(Config, CharacterManager);
#endif

            CaptureService = new RtCaptureService(mainCamera);
            Telemetry = new TelemetryCollector(CharacterManager);
            Roster = new RosterService(Config, CharacterManager, WindowController, LookAtController);

            // v20.1: 即使正常双击（未传 --control-port）也自动绑定 127.0.0.1 空闲端口；
            // 显式 --control-port 仍严格使用指定端口，完全兼容既有 QA 脚本。
            ControlServer = gameObject.AddComponent<ControlServer>();
            ControlServer.StartServer(Config.ControlPort, CharacterManager, CameraFitter, CaptureService, Telemetry, Roster, Config);
            Config.ControlPort = ControlServer.ListeningPort;

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            if (!Config.NoTray)
            {
                TrayController = gameObject.AddComponent<TrayIconController>();
                TrayController.Initialize(CharacterManager, WindowController, LookAtController, Roster, ControlServer.ListeningPort);
            }
#endif

            if (!string.IsNullOrWhiteSpace(Config.defaultCharacterId))
            {
                try
                {
                    await CharacterManager.LoadByIdAsync(Config.defaultCharacterId);
                }
                catch (Exception ex)
                {
                    Debug.LogError($"[PetAppBootstrap] Default character load failed: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// v22.8 Fix1：透明窗口抗锯齿遥测。URP 17 在 camera.targetTexture==null（真实桌面窗口）时用
        /// asset.msaaSampleCount + camera.allowMSAA 决定 MSAA；RenderScale=1.5 在 1.5x 中间缓冲上再做 MSAA 4x，
        /// FinalBlit 原样保留 _ENABLE_ALPHA_OUTPUT。此日志只读，不触发任何额外密码/资源分配。
        /// </summary>
        private static void LogMsaaState(Camera cam)
        {
            try
            {
                var rp = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
                int assetMsaa = rp != null ? rp.msaaSampleCount : -1;
                float renderScale = rp != null ? rp.renderScale : -1f;
                bool rendererMsaa = rp != null && rp.scriptableRenderer != null && rp.scriptableRenderer.supportedRenderingFeatures.msaa;
                string aaMode = "null";
                if (cam != null)
                {
                    var urpCam = cam.GetUniversalAdditionalCameraData();
                    if (urpCam != null) aaMode = urpCam.antialiasing.ToString();
                }
                Debug.Log($"[AA] assetMsaa={assetMsaa} allowMSAA={(cam != null && cam.allowMSAA)} antialiasing={aaMode} " +
                          $"qualityAA={QualitySettings.antiAliasing} screenMsaa={Screen.msaaSamples} renderScale={renderScale} " +
                          $"rendererSupportsMSAA={rendererMsaa} storeAndResolve={SystemInfo.supportsStoreAndResolveAction} " +
                          $"msaaTextures={SystemInfo.supportsMultisampledTextures} postAA=False");
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AA] state log failed: " + ex.Message);
            }
        }

        private void OnDestroy()
        {
            AppearanceOverrides.FlushPendingSave();
            // v22.1: any quit path (tray Quit already closes first) must not leave a blank roster/browser window.
            RosterUiLauncher.CloseRoster(1000);
            ControlServer?.StopServer();
            Roster?.Dispose();
            CharacterManager?.UnloadCurrent();
        }
    }
}
