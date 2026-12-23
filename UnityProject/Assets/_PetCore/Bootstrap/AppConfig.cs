using System;
using System.IO;
using UnityEngine;

namespace DeskPet.Bootstrap
{
    [Serializable]
    public sealed class AppConfig
    {
        public int windowWidth = 520;
        public int windowHeight = 746;
        public int windowX = 1350;
        public int windowY = 250;
        public bool alwaysOnTop = true;
        public int activeFps = 60;
        public int idleFps = 30;
        public float idleTimeoutSec = 10f;
        public bool pauseOnFullscreenApp = true;
        public string defaultCharacterId = "";

        [NonSerialized] public int ControlPort = 0;
        [NonSerialized] public bool ControlPortExplicit = false;
        [NonSerialized] public bool NoTray = false;
        [NonSerialized] public string UserDataDir = "";

        public static AppConfig LoadFromArgsAndDisk()
        {
            var cfg = new AppConfig();
            string userData = ResolveDefaultUserDataDir();
            int controlPort = 0;
            bool noTray = false;

            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--control-port" && i + 1 < args.Length && int.TryParse(args[i + 1], out int p))
                    controlPort = p;
                else if (args[i] == "--userdata" && i + 1 < args.Length)
                    userData = Path.GetFullPath(args[i + 1]);
                else if (args[i] == "--no-tray")
                    noTray = true;
            }

            string cfgPath = Path.Combine(userData, "config.json");
            if (File.Exists(cfgPath))
            {
                try
                {
                    JsonUtility.FromJsonOverwrite(File.ReadAllText(cfgPath), cfg);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[AppConfig] Failed to parse {cfgPath}: {ex.Message}");
                }
            }

            cfg.UserDataDir = userData;
            cfg.ControlPort = controlPort;
            cfg.ControlPortExplicit = controlPort > 0;
            cfg.NoTray = noTray;
            return cfg;
        }

        /// <summary>
        /// 解析默认 UserData 目录：
        /// 1. 优先检查 ../UserData（独立分发包：DeskPet.exe 同级放置 UserData/）；
        /// 2. 否则回退到 ../../UserData（仓库布局 Builds/DeskPet.exe 与 Editor UnityProject/Assets 均落回 &lt;DeskPetUnity&gt;/UserData）。
        /// </summary>
        private static string ResolveDefaultUserDataDir()
        {
            string sibling = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "UserData"));
            if (Directory.Exists(sibling))
                return sibling;

            string repoRoot = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "UserData"));
            return repoRoot;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(UserDataDir);
                string cfgPath = Path.Combine(UserDataDir, "config.json");
                File.WriteAllText(cfgPath, JsonUtility.ToJson(this, true));
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[AppConfig] Save failed: {ex.Message}");
            }
        }
    }
}
