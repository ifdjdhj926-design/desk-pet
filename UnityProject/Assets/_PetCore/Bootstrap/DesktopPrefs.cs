using System;
using System.IO;
using System.Text;
using DeskPet.Rendering;
using UnityEngine;

namespace DeskPet.Bootstrap
{
    /// <summary>v22.4 桌面轻量体验偏好：独立 UserData/desktop_prefs.json，不改 config.json。</summary>
    [Serializable]
    public sealed class DesktopPrefsData
    {
        public int schemaVersion = 1;
        public string fpsMode = DesktopPrefs.FpsSmooth60;
        public bool outline = true;
        public bool groundShadow = false;
        public bool emission = true;
    }

    /// <summary>
    /// v22.4 桌面轻量体验：帧率省电档 + 描边 / 地面阴影 / 自发光开关。
    /// 独立持久化到 UserData/desktop_prefs.json（绝不写 config.json，也不复用 ui_prefs.json）。
    /// 默认值 = 旧行为：smooth60 仍沿用 AppConfig.activeFps / idleFps 的空闲降帧调度，
    /// 描边开、自发光开；地面阴影此前不存在，默认关。所有 setter 立即应用并原子写盘。
    /// 只在主线程调用（ControlServer 经 RunOnMainThreadAsync，托盘经 _actions 队列）。
    /// </summary>
    public static class DesktopPrefs
    {
        public const string FileName = "desktop_prefs.json";
        public const string FpsSaver30 = "saver30";
        public const string FpsSmooth60 = "smooth60";
        public const string FpsUnlimited = "unlimited";
        /// <summary>传给 AnimeToon shader 的全局自发光关闭标记（0=正常，1=关闭；默认 0，不影响未初始化场景）。</summary>
        public const string PetEmissionOffGlobal = "_PetEmissionOff";

        private static DesktopPrefsData _data = new DesktopPrefsData();
        private static string _filePath = "";
        private static bool _initialized;

        /// <summary>fpsMode 变更（已写盘并更新 _data）；FullscreenGuard 订阅后立即重算目标帧率。</summary>
        public static event Action FpsModeChanged;

        public static bool IsInitialized => _initialized;
        public static string FilePath => _filePath;
        public static string FpsMode => _data.fpsMode;
        public static bool Outline => _data.outline;
        public static bool GroundShadow => _data.groundShadow;
        public static bool Emission => _data.emission;
        public static int FpsCap => FpsCapOf(_data.fpsMode);

        /// <summary>由 PetAppBootstrap.Awake 在创建 FullscreenGuard 之前调用一次。</summary>
        public static void Initialize(AppConfig config)
        {
            string dir = config != null && !string.IsNullOrEmpty(config.UserDataDir)
                ? config.UserDataDir
                : Application.persistentDataPath;
            _filePath = Path.Combine(dir, FileName);
            Load();
            _initialized = true;
            OutlineRenderFeature.GlobalOutlineEnabled = _data.outline;
            Shader.SetGlobalFloat(PetEmissionOffGlobal, _data.emission ? 0f : 1f);
            // 首帧兜底：FullscreenGuard 尚未创建时也先按所选性能档设置目标帧率。
            if (_data.fpsMode == FpsSaver30) Application.targetFrameRate = 30;
            else if (_data.fpsMode == FpsUnlimited) Application.targetFrameRate = -1;
            else if (config != null) Application.targetFrameRate = config.activeFps;
            Debug.Log("[DesktopPrefs] loaded " + _filePath + ": fpsMode=" + _data.fpsMode +
                      " outline=" + _data.outline + " groundShadow=" + _data.groundShadow +
                      " emission=" + _data.emission);
        }

        public static int FpsCapOf(string mode)
        {
            if (mode == FpsSaver30) return 30;
            if (mode == FpsUnlimited) return -1;
            return 60;
        }

        /// <summary>把外部输入归一为三种合法 fpsMode 之一；无法识别时返回 null。</summary>
        public static string NormalizeFpsMode(string value)
        {
            if (string.IsNullOrEmpty(value)) return null;
            string v = value.Trim().ToLowerInvariant();
            switch (v)
            {
                case "saver30":
                case "saver":
                case "30":
                case "30fps":
                case "30 fps":
                    return FpsSaver30;
                case "smooth60":
                case "smooth":
                case "60":
                case "60fps":
                case "60 fps":
                    return FpsSmooth60;
                case "unlimited":
                case "0":
                case "none":
                case "off":
                    return FpsUnlimited;
                default:
                    return null;
            }
        }

        public static bool TrySetFpsMode(string mode, out string error)
        {
            error = "";
            string normalized = NormalizeFpsMode(mode);
            if (normalized == null)
            {
                error = "fpsMode must be one of: saver30, smooth60, unlimited";
                return false;
            }
            bool changed = !string.Equals(_data.fpsMode, normalized, StringComparison.Ordinal);
            _data.fpsMode = normalized;
            if (changed) Save();
            Action handler = FpsModeChanged;
            if (handler != null) handler();
            Debug.Log("[DesktopPrefs] fpsMode=" + normalized + " (cap=" + FpsCapOf(normalized) + ")");
            return true;
        }

        public static bool SetFpsMode(string mode)
        {
            string ignored;
            return TrySetFpsMode(mode, out ignored);
        }

        public static void SetOutline(bool enabled)
        {
            // v22.8 Tuner: appearance_overrides.json is the primary outline store; legacy
            // desktop_prefs.json is mirrored so /api/preferences, tray menus and telemetry agree.
            AppearanceOverrides.SetOutlineEnabled(enabled);
        }

        /// <summary>Internal mirror used by AppearanceOverrides without recursing back through SetOutline.</summary>
        internal static void SyncOutlineFromAppearance(bool enabled)
        {
            OutlineRenderFeature.GlobalOutlineEnabled = enabled;
            if (_data.outline == enabled) return;
            _data.outline = enabled;
            Save();
        }

        public static void SetGroundShadow(bool enabled)
        {
            if (_data.groundShadow == enabled) return;
            _data.groundShadow = enabled;
            Save();
        }

        public static void SetEmission(bool enabled)
        {
            Shader.SetGlobalFloat(PetEmissionOffGlobal, enabled ? 0f : 1f);
            if (_data.emission == enabled) return;
            _data.emission = enabled;
            Save();
        }

        private static void Load()
        {
            _data = new DesktopPrefsData();
            try
            {
                if (File.Exists(_filePath))
                {
                    string raw = File.ReadAllText(_filePath, Encoding.UTF8);
                    DesktopPrefsData loaded = JsonUtility.FromJson<DesktopPrefsData>(raw);
                    // 只有带 schemaVersion 的文件才视为有效用户偏好；旧/空文件回退默认值。
                    if (loaded != null && loaded.schemaVersion >= 1)
                    {
                        string mode = NormalizeFpsMode(loaded.fpsMode);
                        _data.fpsMode = mode ?? FpsSmooth60;
                        _data.outline = loaded.outline;
                        _data.groundShadow = loaded.groundShadow;
                        _data.emission = loaded.emission;
                        _data.schemaVersion = loaded.schemaVersion;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[DesktopPrefs] unreadable desktop_prefs.json, using defaults: " + ex.Message);
                _data = new DesktopPrefsData();
            }
        }

        private static void Save()
        {
            if (string.IsNullOrEmpty(_filePath)) return;
            try
            {
                string dir = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string json = JsonUtility.ToJson(_data, true);
                string tmp = _filePath + ".tmp." + Guid.NewGuid().ToString("N").Substring(0, 8);
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                if (File.Exists(_filePath))
                {
                    try { File.Replace(tmp, _filePath, null); }
                    catch
                    {
                        File.Copy(tmp, _filePath, true);
                        try { File.Delete(tmp); } catch { }
                    }
                }
                else
                {
                    File.Move(tmp, _filePath);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[DesktopPrefs] save failed: " + ex.Message);
            }
        }
    }
}
