using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace DeskPet.Platform.Win32
{
    /// <summary>
    /// Engine v20.1：以无地址栏/无标签页 Edge App 模式打开本机选角面板（/ui）。
    /// 找不到 Edge 或启动失败时自动回退系统默认浏览器；关闭窗口后不保留应用进程。
    /// </summary>
    public static class RosterUiLauncher
    {
        public const string WindowSize = "1120,740";
        private const uint WM_CLOSE = 0x0010;
        private const string RosterTitleMarker = "DeskPet 角色名册";
        private static readonly object s_lock = new object();
        private static readonly List<IntPtr> s_closeHandles = new List<IntPtr>();
        private static readonly List<Process> s_launched = new List<Process>();
        private static readonly EnumWindowsProc s_enumProc = EnumWindowsCallback;

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);
        public const string ProfileFolderName = "DeskPetUIProfile";

        public static string BuildUrl(int port, string panel = null)
        {
            if (port <= 0 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port), "invalid local control port");
            string url = "http://127.0.0.1:" + port + "/ui";
            // v22.8 Tuner: direct entry for the tray's "外观与丝袜调校..." item; the HTML opens
            // its default-collapsed appearance sheet when the hash/fragment is present.
            if (!string.IsNullOrEmpty(panel)) url += "#" + panel;
            return url;
        }

        public static string ProfileDir()
        {
            string temp = Path.GetTempPath();
            return Path.Combine(temp, ProfileFolderName);
        }

        public static string ResolveEdgePath()
        {
            string overridePath = Environment.GetEnvironmentVariable("DESKPET_EDGE_PATH");
            if (!string.IsNullOrEmpty(overridePath) && File.Exists(overridePath)) return overridePath;

            string pf86 = Environment.GetEnvironmentVariable("ProgramFiles(x86)");
            string pf = Environment.GetEnvironmentVariable("ProgramFiles");
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string[] roots = { pf86, pf, local };
            for (int i = 0; i < roots.Length; i++)
            {
                if (string.IsNullOrEmpty(roots[i])) continue;
                string candidate = Path.Combine(roots[i], "Microsoft", "Edge", "Application", "msedge.exe");
                if (File.Exists(candidate)) return candidate;
            }
            return null;
        }

        public static string BuildEdgeArguments(int port, string panel = null)
        {
            string url = BuildUrl(port, panel);
            string profile = ProfileDir();
            // 保留任务要求的 --app / --window-size / --user-data-dir；附加参数避免首次运行弹窗并禁止后台常驻。
            var sb = new StringBuilder();
            sb.Append("--app=").Append(url);
            sb.Append(" --window-size=").Append(WindowSize);
            sb.Append(" --user-data-dir=\"").Append(profile).Append("\"");
            sb.Append(" --no-first-run --no-default-browser-check --disable-background-mode");
            sb.Append(" --disable-features=msEdgeStartupBoost,msEdgeBackgroundMode,msEdgeFirstRunExperience");
            return sb.ToString();
        }

        /// <summary>返回 "edge:&lt;path&gt;" 或 "browser"；启动失败抛异常由托盘记录。</summary>
        public static string OpenRoster(int port, string panel = null)
        {
            string url = BuildUrl(port, panel);
            string edge = ResolveEdgePath();
            string edgeError = null;
            if (!string.IsNullOrEmpty(edge))
            {
                try
                {
                    string profile = ProfileDir();
                    if (!Directory.Exists(profile)) Directory.CreateDirectory(profile);
                    var psi = new ProcessStartInfo
                    {
                        FileName = edge,
                        Arguments = BuildEdgeArguments(port, panel),
                        UseShellExecute = false,
                        CreateNoWindow = true,
                    };
                    TrackProcess(Process.Start(psi));
                    return "edge:" + edge;
                }
                catch (Exception ex)
                {
                    edgeError = ex.Message;
                }
            }

            try
            {
                TrackProcess(Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true }));
                return "browser";
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    "failed to launch roster UI (edge=" + (edge ?? "not found") + (edgeError != null ? ", edgeError=" + edgeError : "") + ", fallback=" + ex.Message + ")", ex);
            }
        }
        private static void TrackProcess(Process p)
        {
            if (p == null) return;
            lock (s_lock)
            {
                s_launched.RemoveAll(x => { try { return x == null || x.HasExited; } catch { return true; } });
                s_launched.Add(p);
            }
        }

        private static bool EnumWindowsCallback(IntPtr hWnd, IntPtr lParam)
        {
            try
            {
                if (!IsWindowVisible(hWnd)) return true;
                int n = GetWindowTextLength(hWnd);
                if (n <= 0) return true;
                var sb = new StringBuilder(n + 1);
                GetWindowText(hWnd, sb, sb.Capacity);
                string title = sb.ToString();
                if (title.IndexOf(RosterTitleMarker, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    (title.IndexOf("DeskPet", StringComparison.OrdinalIgnoreCase) >= 0 && title.IndexOf("Engine v20.1", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    lock (s_lock) { if (!s_closeHandles.Contains(hWnd)) s_closeHandles.Add(hWnd); }
                }
            }
            catch { }
            return true;
        }

        private static List<IntPtr> FindRosterWindows()
        {
            lock (s_lock)
            {
                s_closeHandles.Clear();
                EnumWindows(s_enumProc, IntPtr.Zero);
                return new List<IntPtr>(s_closeHandles);
            }
        }

        /// <summary>v22.1: close all managed roster/Edge app windows before the host process exits (tray Quit).</summary>
        public static string CloseRoster(int waitMs = 2500)
        {
            int posted = 0;
            try
            {
                List<IntPtr> handles = FindRosterWindows();
                for (int i = 0; i < handles.Count; i++)
                    if (PostMessage(handles[i], WM_CLOSE, IntPtr.Zero, IntPtr.Zero)) posted++;
                lock (s_lock)
                {
                    for (int i = 0; i < s_launched.Count; i++)
                    {
                        try
                        {
                            Process p = s_launched[i];
                            if (p != null && !p.HasExited && p.MainWindowHandle != IntPtr.Zero && p.CloseMainWindow()) posted++;
                        }
                        catch { }
                    }
                }
                DateTime deadline = DateTime.UtcNow.AddMilliseconds(Math.Max(0, waitMs));
                while (DateTime.UtcNow < deadline)
                {
                    if (FindRosterWindows().Count == 0) break;
                    Thread.Sleep(80);
                }
                int remaining = FindRosterWindows().Count;
                lock (s_lock)
                {
                    for (int i = 0; i < s_launched.Count; i++)
                    {
                        try { Process p = s_launched[i]; if (p != null && !p.HasExited) p.Kill(); }
                        catch { }
                    }
                    s_launched.Clear();
                }
                if (remaining > 0) { Thread.Sleep(150); remaining = FindRosterWindows().Count; }
                return "posted=" + posted + ",remaining=" + remaining;
            }
            catch (Exception ex) { return "posted=" + posted + ",error=" + ex.Message; }
        }
    }
}
