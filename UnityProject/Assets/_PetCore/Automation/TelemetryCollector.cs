using System;
using System.Runtime.InteropServices;
using DeskPet.Loaders;
using DeskPet.Physics;
using UnityEngine;
using UnityEngine.Profiling;
using Process = System.Diagnostics.Process;

namespace DeskPet.Automation
{
    [Serializable]
    public sealed class TelemetrySnapshot
    {
        public bool ok = true;

        // 帧率：fps 为瞬时值，fpsAvg 为「距上一次采样」区间的平均值（连续采样断言用后者）
        public float fps;
        public float fpsAvg;
        public float frameTimeMsAvg;
        public int framesSinceLast;
        public float secondsSinceLast;
        public int targetFrameRate;

        // 内存（MB）。memorySource 记录实际取数通道：psapi / process / none
        public long managedMemoryMb;
        public long totalAllocatedMb;
        public long workingSetMb;
        public long privateMemoryMb;
        public long peakWorkingSetMb;
        /// <summary>Unity 图形驱动侧分配（≈ 显存/驱动内存），来自 Profiler.GetAllocatedMemoryForGraphicsDriver。</summary>
        public long graphicsDriverMb;
        /// <summary>Unity 总分配（原生 + 托管），来自 Profiler.GetTotalAllocatedMemoryLong。</summary>
        public long unityAllocatedMb;
        public string memorySource = "none";
        public string memoryError = "";

        // 角色与物理
        public string activeCharacterId;
        public string activeClip;
        public float clipTime;
        public int colliders;
        public int springChains;
        public int springClaimOverlap;
        public int springClaimSkipCount;
        public int clothParticles;
        public int clothSubsteps;
        public System.Collections.Generic.List<ClothAuditReport> clothAudit;
        public int clothMaterialCompatibilityFailures;
        public int clothCollisionHits;
        public float clothStepMs;
        public float springStepMs;
        public float[] clothStepSamplesMs;

        // v21 通用活人感（只增不改；GFL2 的 autoBlinkShapeCount 恒 0，因为眨眼仍由 HybridExpressionDriver 负责）
        public int autoBlinkShapeCount;
        public string autoBlinkShapes = "";
        public int autoBlinkCount;
        public bool autoBlinkActive;
        public bool autoSpringInjected;
        public int autoSpringRules;

        // v22.4 桌面轻量体验（只增不改）：性能档 + 外观开关，供 QA 用 /telemetry 断言。
        public string fpsMode;
        public int fpsCap;
        public bool outlineEnabled;
        public float outlineWidthMultiplier;
        public int appearanceOverrideCount;
        public bool tightsAvailable;
        public bool groundShadowEnabled;
        public bool emissionEnabled;
    }

    /// <summary>
    /// 遥测采集。fpsAvg 依赖两次 Capture() 之间的帧数/时间差，采样间隔越均匀读数越可信。
    /// <para>
    /// 进程内存优先走 psapi!GetProcessMemoryInfo —— System.Diagnostics.Process 在
    /// Unity 玩家进程里可能抛 PlatformNotSupportedException（会静默返回 0），所以只作为兜底。
    /// </para>
    /// </summary>
    public sealed class TelemetryCollector
    {
        private const int Mb = 1024 * 1024;

        private readonly PetCharacterManager _manager;
        private readonly Process _process;
        private bool _psapiFailureLogged;

        private int _lastFrame;
        private float _lastTime;

        public TelemetryCollector(PetCharacterManager manager)
        {
            _manager = manager;
            try { _process = Process.GetCurrentProcess(); }
            catch { _process = null; }

            ResetWindow();
        }

        public void ResetWindow()
        {
            _lastFrame = Time.frameCount;
            _lastTime = Time.unscaledTime;
        }

        public TelemetrySnapshot Capture()
        {
            int frames = Time.frameCount - _lastFrame;
            float seconds = Time.unscaledTime - _lastTime;

            float fpsAvg = seconds > 0.0001f ? frames / seconds : 0f;
            float frameTimeMsAvg = frames > 0 && seconds > 0.0001f ? seconds * 1000f / frames : 0f;

            _lastFrame = Time.frameCount;
            _lastTime = Time.unscaledTime;

            PetCharacterInstance inst = _manager?.Current;

            var snap = new TelemetrySnapshot
            {
                fps = Time.unscaledDeltaTime > 0f ? 1f / Time.unscaledDeltaTime : 0f,
                fpsAvg = fpsAvg,
                frameTimeMsAvg = frameTimeMsAvg,
                framesSinceLast = frames,
                secondsSinceLast = seconds,
                targetFrameRate = Application.targetFrameRate,

                managedMemoryMb = GC.GetTotalMemory(false) / Mb,
                totalAllocatedMb = Profiler.GetTotalAllocatedMemoryLong() / Mb,
                unityAllocatedMb = Profiler.GetTotalAllocatedMemoryLong() / Mb,
                graphicsDriverMb = Profiler.GetAllocatedMemoryForGraphicsDriver() / Mb,

                activeCharacterId = inst?.Id ?? "",
                activeClip = inst?.Animation?.CurrentClip ?? "",
                clipTime = inst?.Animation?.CurrentTime ?? 0f,
                colliders = inst?.Physics?.ColliderCount ?? 0,
                springChains = inst?.Physics?.SpringChainCount ?? 0,
                springClaimOverlap = inst?.Physics?.SpringClaimOverlap ?? 0,
                springClaimSkipCount = inst?.Physics?.SpringClaimSkipCount ?? 0,
                clothParticles = inst?.Physics?.ClothParticleCount ?? 0,
                clothAudit = (inst?.Physics as CompositePhysicsRig)?.RunGeometryAudit(),
                clothSubsteps = (inst?.Physics as CompositePhysicsRig)?.Substeps ?? 0,
                clothMaterialCompatibilityFailures = inst?.Physics?.ClothMaterialCompatibilityFailures ?? 0,
                clothCollisionHits = inst?.Physics?.ClothCollisionHits ?? 0,
                clothStepMs = inst?.Physics?.LastClothStepMs ?? 0f,
                springStepMs = inst?.Physics?.LastSpringStepMs ?? 0f,
                clothStepSamplesMs = (inst?.Physics as CompositePhysicsRig)?.ReadStepSamples(),
                autoBlinkShapeCount = inst?.AutoBlink?.ShapeCount ?? 0,
                autoBlinkShapes = inst?.AutoBlink?.ShapeNamesCsv ?? "",
                autoBlinkCount = inst?.AutoBlink?.BlinkCount ?? 0,
                autoBlinkActive = inst?.AutoBlink?.IsBlinking ?? false,
                autoSpringInjected = inst?.AutoSpring?.Applied ?? false,
                autoSpringRules = inst?.AutoSpring?.RuleCount ?? 0,
                fpsMode = DeskPet.Bootstrap.DesktopPrefs.FpsMode,
                fpsCap = DeskPet.Bootstrap.DesktopPrefs.FpsCap,
                outlineEnabled = DeskPet.Bootstrap.DesktopPrefs.Outline,
                outlineWidthMultiplier = DeskPet.Bootstrap.AppearanceOverrides.OutlineWidthMultiplier,
                appearanceOverrideCount = DeskPet.Bootstrap.AppearanceOverrides.CharacterOverrideCount,
                tightsAvailable = DeskPet.Rendering.TightsTuner.FindTargets(inst).Count > 0,
                groundShadowEnabled = DeskPet.Bootstrap.DesktopPrefs.GroundShadow,
                emissionEnabled = DeskPet.Bootstrap.DesktopPrefs.Emission,
            };

            FillProcessMemory(snap);
            return snap;
        }

        private void FillProcessMemory(TelemetrySnapshot snap)
        {
            if (FillMemoryFromPsapi(snap)) return;
            FillMemoryFromProcess(snap);
        }

        private bool FillMemoryFromPsapi(TelemetrySnapshot snap)
        {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            try
            {
                var counters = new Psapi.PROCESS_MEMORY_COUNTERS
                {
                    cb = (uint)Marshal.SizeOf(typeof(Psapi.PROCESS_MEMORY_COUNTERS)),
                };

                if (Psapi.GetProcessMemoryInfo(Psapi.GetCurrentProcess(), out counters, counters.cb))
                {
                    snap.workingSetMb = ToMb(counters.WorkingSetSize);
                    snap.peakWorkingSetMb = ToMb(counters.PeakWorkingSetSize);
                    // PagefileUsage 即进程提交大小（≈ 私有内存）
                    snap.privateMemoryMb = ToMb(counters.PagefileUsage);
                    snap.memorySource = "psapi";
                    return true;
                }

                if (!_psapiFailureLogged)
                {
                    _psapiFailureLogged = true;
                    Debug.LogWarning("[Telemetry] GetProcessMemoryInfo failed, err=" + Marshal.GetLastWin32Error());
                }
            }
            catch (Exception ex)
            {
                if (!_psapiFailureLogged)
                {
                    _psapiFailureLogged = true;
                    Debug.LogWarning("[Telemetry] psapi unavailable: " + ex.Message);
                }
            }
#endif
            return false;
        }

        private void FillMemoryFromProcess(TelemetrySnapshot snap)
        {
            if (_process == null)
            {
                snap.memoryError = "Process.GetCurrentProcess() unavailable";
                return;
            }

            try
            {
                _process.Refresh();
                snap.workingSetMb = _process.WorkingSet64 / Mb;
                snap.privateMemoryMb = _process.PrivateMemorySize64 / Mb;
                snap.peakWorkingSetMb = _process.PeakWorkingSet64 / Mb;
                snap.memorySource = "process";
            }
            catch (Exception ex)
            {
                snap.memoryError = ex.GetType().Name + ": " + ex.Message;
            }
        }

        private static long ToMb(UIntPtr value) => (long)(value.ToUInt64() / (ulong)Mb);

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        private static class Psapi
        {
            [StructLayout(LayoutKind.Sequential)]
            public struct PROCESS_MEMORY_COUNTERS
            {
                public uint cb;
                public uint PageFaultCount;
                public UIntPtr PeakWorkingSetSize;
                public UIntPtr WorkingSetSize;
                public UIntPtr QuotaPeakPagedPoolUsage;
                public UIntPtr QuotaPagedPoolUsage;
                public UIntPtr QuotaPeakNonPagedPoolUsage;
                public UIntPtr QuotaNonPagedPoolUsage;
                public UIntPtr PagefileUsage;
                public UIntPtr PeakPagefileUsage;
            }

            [DllImport("psapi.dll", SetLastError = true)]
            public static extern bool GetProcessMemoryInfo(IntPtr hProcess,
                out PROCESS_MEMORY_COUNTERS counters, uint size);

            [DllImport("kernel32.dll")]
            public static extern IntPtr GetCurrentProcess();
        }
#endif
    }
}
