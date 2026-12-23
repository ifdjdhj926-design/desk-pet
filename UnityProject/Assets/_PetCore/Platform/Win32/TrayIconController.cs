using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using AOT;
using DeskPet.Animation;
using DeskPet.Automation;
using DeskPet.Bootstrap;
using DeskPet.Loaders;
using UnityEngine;

namespace DeskPet.Platform.Win32
{
    /// <summary>
    /// Engine v20.1 瘦身托盘：只保留「打开角色与皮肤库 / 最近使用 / 按游戏切换(7 游戏三级)」
    /// + 视线跟随、窗口大小、暂停、置顶、重新扫描、退出；彻底移除旧的 211 项平铺瀑布。
    /// 窗口与消息循环跑独立线程，所有 Unity API 通过动作队列回主线程。
    /// </summary>
    public sealed class TrayIconController : MonoBehaviour
    {
        private const string WindowClassName = "DeskPetTrayWindow";
        private const string WindowTitle = "DeskPet Tray";
        private const string ToolTip = "DeskPet 桌宠 · 双击打开角色库";
        private const uint TrayIconId = 1;

        private const int IdOpenRoster = 1000;
        private const int IdTogglePause = 1001;
        private const int IdToggleTopMost = 1002;
        private const int IdReloadCatalog = 1003;
        private const int IdQuit = 1004;
        private const int IdToggleLookAt = 1006;
        private const int IdZoomIn = 1007;
        private const int IdZoomOut = 1008;
        // v22.4 桌面轻量体验：性能设置 / 外观开关。
        private const int IdFpsSaver30 = 1010;
        private const int IdFpsSmooth60 = 1011;
        private const int IdFpsUnlimited = 1012;
        private const int IdToggleOutline = 1013;
        private const int IdToggleGroundShadow = 1014;
        private const int IdToggleEmission = 1015;
        private const int IdOpenAppearanceTuner = 1016;
        private const int IdOutlineWidthBase = 11000;
        private const int IdScaleBase = 12000;
        private const int IdRecentBase = 20000;
        private const int IdSkinBase = 30000;
        private const int MaxRecentMenuItems = 5;

        private static readonly int[] ScalePresets = { 60, 80, 100, 125, 150, 180 };
        private static readonly float[] OutlineWidthPresets = { 0f, 0.5f, 1f, 1.5f, 2f };

        private PetCharacterManager _manager;
        private Win32WindowController _window;
        private ProceduralLookAt _lookAt;
        private RosterService _roster;
        private int _uiPort;

        private readonly ConcurrentQueue<Action> _actions = new ConcurrentQueue<Action>();
        private Thread _thread;
        private volatile bool _running;
        private volatile IntPtr _hwnd;
        private volatile MenuState _state = new MenuState();
        private float _nextStateRefresh;
        private static readonly Native.WndProcDelegate s_windowProcDelegate = StaticWindowProc;
        private static volatile TrayIconController s_activeInstance;

        public bool IsRunning => _running;
        public IntPtr TrayHwnd => _hwnd;
        public string LastError { get; private set; }

        public void Initialize(PetCharacterManager manager, Win32WindowController window, ProceduralLookAt lookAt,
            RosterService roster = null, int uiPort = 0)
        {
            _manager = manager;
            _window = window;
            _lookAt = lookAt;
            _roster = roster;
            _uiPort = uiPort;

            if (_running) return;
            _running = true;

            RefreshState();
            _thread = new Thread(ThreadMain)
            {
                IsBackground = true,
                Name = "DeskPetTray",
            };
            _thread.Start();
        }

        // ------------------------------------------------------------ main thread

        private void Update()
        {
            while (_actions.TryDequeue(out Action action))
            {
                try { action(); }
                catch (Exception ex) { Debug.LogError($"[TrayIconController] action failed: {ex}"); }
            }

            if (Time.unscaledTime >= _nextStateRefresh)
            {
                _nextStateRefresh = Time.unscaledTime + 0.5f;
                RefreshState();
            }
        }

        private void RefreshState()
        {
            if (_roster == null)
            {
                _state = new MenuState
                {
                    ActiveId = _manager?.Current?.Id ?? "",
                    Paused = _manager != null && _manager.IsPaused,
                    TopMost = _roster != null ? _roster.GetTopMost() : true,
                    LookAtEnabled = _lookAt != null && _lookAt.Enabled,
                    ScalePercent = _window != null ? _window.CurrentScalePercent : 100,
                    FpsMode = DesktopPrefs.FpsMode,
                    OutlineEnabled = DesktopPrefs.Outline,
                    OutlineWidthMultiplier = AppearanceOverrides.OutlineWidthMultiplier,
                    GroundShadowEnabled = DesktopPrefs.GroundShadow,
                    EmissionEnabled = DesktopPrefs.Emission,
                };
                return;
            }

            string activeId = _manager?.Current?.Id ?? "";
            string activeCharId = _roster.ActiveCharacterId;
            var targets = new Dictionary<int, string>();

            var recent = new List<MenuRecentEntry>();
            IReadOnlyList<string> recentIds = _roster.RecentIds;
            int recentCount = Mathf.Min(recentIds.Count, MaxRecentMenuItems);
            int targetRecent = 0;
            for (int i = 0; i < recentIds.Count && targetRecent < recentCount; i++)
            {
                string charId = recentIds[i];
                string skinId = _roster.GetRecentTargetSkin(charId);
                RosterCharacterInfo ch = _roster.FindCharacter(charId);
                RosterSkinInfo sk = _roster.FindSkin(skinId);
                if (ch == null || sk == null) continue;
                int cmd = IdRecentBase + targetRecent;
                targets[cmd] = skinId;
                string label = ch.name;
                if (ch.skinCount > 1 && !string.IsNullOrEmpty(sk.label)) label += " · " + sk.label;
                recent.Add(new MenuRecentEntry
                {
                    CommandId = cmd,
                    CharacterId = charId,
                    Label = label,
                    IsActive = string.Equals(skinId, activeId, StringComparison.OrdinalIgnoreCase),
                });
                targetRecent++;
            }

            var games = new List<MenuGameEntry>();
            int nextSkinCommand = IdSkinBase;
            IReadOnlyList<RosterGameInfo> rosterGames = _roster.Games;
            for (int gi = 0; gi < rosterGames.Count; gi++)
            {
                RosterGameInfo g = rosterGames[gi];
                var chars = new List<MenuCharacterEntry>();
                for (int ci = 0; ci < g.characters.Count; ci++)
                {
                    RosterCharacterInfo ch = g.characters[ci];
                    var skins = new List<MenuSkinEntry>();
                    for (int si = 0; si < ch.skins.Count; si++)
                    {
                        RosterSkinInfo sk = ch.skins[si];
                        int cmd = nextSkinCommand++;
                        targets[cmd] = sk.id;
                        skins.Add(new MenuSkinEntry
                        {
                            Id = sk.id,
                            Label = sk.label,
                            CommandId = cmd,
                            IsActive = string.Equals(sk.id, activeId, StringComparison.OrdinalIgnoreCase),
                        });
                    }
                    chars.Add(new MenuCharacterEntry
                    {
                        Id = ch.id,
                        Name = ch.name,
                        SkinCount = skins.Count,
                        Skins = skins.ToArray(),
                        IsActive = string.Equals(ch.id, activeCharId, StringComparison.OrdinalIgnoreCase),
                    });
                }
                games.Add(new MenuGameEntry
                {
                    Id = g.id,
                    Name = g.name,
                    Characters = chars.ToArray(),
                });
            }

            _state = new MenuState
            {
                Paused = _manager != null && _manager.IsPaused,
                TopMost = _roster.GetTopMost(),
                LookAtEnabled = _roster.GetEyeFollow(),
                ScalePercent = _window != null ? _window.CurrentScalePercent : _roster.GetWindowScale(),
                ActiveId = activeId,
                ActiveCharacterId = activeCharId,
                Recent = recent.ToArray(),
                Games = games.ToArray(),
                Targets = targets,
                FpsMode = DesktopPrefs.FpsMode,
                OutlineEnabled = DesktopPrefs.Outline,
                OutlineWidthMultiplier = AppearanceOverrides.OutlineWidthMultiplier,
                GroundShadowEnabled = DesktopPrefs.GroundShadow,
                EmissionEnabled = DesktopPrefs.Emission,
            };
        }

        private void OnDestroy()
        {
            Stop();
        }

        public void Stop()
        {
            if (!_running) return;
            _running = false;

            IntPtr hwnd = TrayHwnd;
            if (hwnd != IntPtr.Zero) Native.PostMessage(hwnd, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);

            try { _thread?.Join(2000); }
            catch (Exception ex) { Debug.LogWarning($"[TrayIconController] thread join failed: {ex.Message}"); }

            _thread = null;
        }

        // ------------------------------------------------------------ commands (main thread)

        private void ExecuteCommand(int commandId, MenuState state)
        {
            if (state == null) state = _state;
            if (state.Targets != null && state.Targets.TryGetValue(commandId, out string targetSkinId))
            {
                Enqueue(() => LoadCharacterSkin(targetSkinId));
                return;
            }
            if (commandId >= IdScaleBase && commandId < IdScaleBase + ScalePresets.Length)
            {
                int pct = ScalePresets[commandId - IdScaleBase];
                Enqueue(() => _window?.SetScalePercent(pct, false));
                return;
            }
            if (commandId >= IdOutlineWidthBase && commandId < IdOutlineWidthBase + OutlineWidthPresets.Length)
            {
                float mult = OutlineWidthPresets[commandId - IdOutlineWidthBase];
                Enqueue(() => ApplyOutlineWidth(mult));
                return;
            }

            switch (commandId)
            {
                case IdOpenRoster:
                    Enqueue(OpenRoster);
                    break;
                case IdTogglePause:
                    Enqueue(TogglePause);
                    break;
                case IdToggleTopMost:
                    Enqueue(ToggleTopMost);
                    break;
                case IdToggleLookAt:
                    Enqueue(ToggleLookAt);
                    break;
                case IdZoomIn:
                    Enqueue(() => _window?.StepZoom(1, false));
                    break;
                case IdZoomOut:
                    Enqueue(() => _window?.StepZoom(-1, false));
                    break;
                // v22.4: 性能设置（targetFrameRate）+ 外观开关（desktop_prefs.json 持久化）。
                case IdFpsSaver30:
                    Enqueue(() => ApplyFpsMode(DesktopPrefs.FpsSaver30));
                    break;
                case IdFpsSmooth60:
                    Enqueue(() => ApplyFpsMode(DesktopPrefs.FpsSmooth60));
                    break;
                case IdFpsUnlimited:
                    Enqueue(() => ApplyFpsMode(DesktopPrefs.FpsUnlimited));
                    break;
                case IdToggleOutline:
                    Enqueue(ToggleOutline);
                    break;
                case IdOpenAppearanceTuner:
                    Enqueue(OpenAppearanceTuner);
                    break;
                case IdToggleGroundShadow:
                    Enqueue(ToggleGroundShadow);
                    break;
                case IdToggleEmission:
                    Enqueue(ToggleEmission);
                    break;
                case IdReloadCatalog:
                    Enqueue(ReloadCatalog);
                    break;
                case IdQuit:
                    Enqueue(Quit);
                    break;
            }
        }

        private void Enqueue(Action action)
        {
            if (action != null) _actions.Enqueue(action);
        }

        private void OpenRoster()
        {
            try
            {
                if (_uiPort <= 0) throw new InvalidOperationException("local control server is not ready");
                string mode = RosterUiLauncher.OpenRoster(_uiPort);
                Debug.Log($"[TrayIconController] roster UI opened via {mode} (port={_uiPort})");
            }
            catch (Exception ex)
            {
                Debug.LogError($"[TrayIconController] open roster UI failed: {ex.Message}");
            }
        }

        private void OpenAppearanceTuner()
        {
            try
            {
                if (_uiPort <= 0) throw new InvalidOperationException("local control server is not ready");
                string mode = RosterUiLauncher.OpenRoster(_uiPort, "appearance");
                Debug.Log($"[TrayIconController] appearance tuner opened via {mode} (port={_uiPort})");
            }
            catch (Exception ex)
            {
                Debug.LogError($"[TrayIconController] open appearance tuner failed: {ex.Message}");
            }
        }

        private void TogglePause()
        {
            if (_manager == null) return;
            _manager.SetPaused(!_manager.IsPaused);
            Debug.Log($"[TrayIconController] paused={_manager.IsPaused}");
        }

        private void ToggleTopMost()
        {
            if (_window == null) return;
            bool next = !ReadTopMost();
            _window.SetAlwaysOnTop(next, false);
            Debug.Log($"[TrayIconController] alwaysOnTop={next}");
        }

        private void ToggleLookAt()
        {
            if (_lookAt == null) return;
            bool next = !_lookAt.Enabled;
            if (_roster != null) _roster.SetEyeFollow(next);
            else _lookAt.Enabled = next;
            Debug.Log($"[TrayIconController] eyeFollow={_lookAt.Enabled}");
        }

        private void ApplyFpsMode(string mode)
        {
            if (!DesktopPrefs.SetFpsMode(mode)) return;
            Debug.Log("[TrayIconController] fpsMode=" + DesktopPrefs.FpsMode);
            RefreshState();
        }

        private void ToggleOutline()
        {
            DesktopPrefs.SetOutline(!DesktopPrefs.Outline);
            Debug.Log($"[TrayIconController] outline={DesktopPrefs.Outline}");
            RefreshState();
        }

        private void ApplyOutlineWidth(float widthMultiplier)
        {
            AppearanceOverrides.SetOutlineWidthMultiplier(widthMultiplier);
            Debug.Log($"[TrayIconController] outlineWidthMultiplier={AppearanceOverrides.OutlineWidthMultiplier}");
            RefreshState();
        }

        private void ToggleGroundShadow()
        {
            DesktopPrefs.SetGroundShadow(!DesktopPrefs.GroundShadow);
            Debug.Log($"[TrayIconController] groundShadow={DesktopPrefs.GroundShadow}");
            RefreshState();
        }

        private void ToggleEmission()
        {
            DesktopPrefs.SetEmission(!DesktopPrefs.Emission);
            Debug.Log($"[TrayIconController] emission={DesktopPrefs.Emission}");
            RefreshState();
        }

        private void ReloadCatalog()
        {
            try
            {
                _manager?.RefreshCatalog();
                _roster?.Invalidate();
                RefreshState();
            }
            catch (Exception ex) { Debug.LogError($"[TrayIconController] rescan failed: {ex.Message}"); }
        }

        private async void LoadCharacterSkin(string skinId)
        {
            if (_manager == null) return;
            try
            {
                await _manager.LoadByIdAsync(skinId);
                _roster?.RecordUsageBySkinId(skinId);
                Debug.Log($"[TrayIconController] switched skin {skinId}");
            }
            catch (Exception ex)
            {
                Debug.LogError($"[TrayIconController] load failed ({skinId}): {ex.Message}");
            }
            RefreshState();
        }

        private void Quit()
        {
            Debug.Log("[TrayIconController] quit requested");
            string rosterClose = RosterUiLauncher.CloseRoster(2500);
            Debug.Log($"[TrayIconController] roster UI shutdown: {rosterClose}");
            Application.Quit();
        }

        private bool ReadTopMost()
        {
            if (_window == null || _window.Hwnd == IntPtr.Zero) return _roster != null && _roster.GetTopMost();
            long ex = Win32Native.GetWindowLongPtr(_window.Hwnd, Win32Native.GWL_EXSTYLE).ToInt64();
            return (ex & (long)Win32Native.WS_EX_TOPMOST) != 0;
        }

        // ------------------------------------------------------------ tray thread

        private void ThreadMain()
        {
            IntPtr hInstance = Native.GetModuleHandle(null);
            s_activeInstance = this;
            IntPtr wndProcPtr = Marshal.GetFunctionPointerForDelegate(s_windowProcDelegate);

            var wc = new Native.WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf(typeof(Native.WNDCLASSEX)),
                style = 0,
                lpfnWndProc = wndProcPtr,
                cbClsExtra = 0,
                cbWndExtra = 0,
                hInstance = hInstance,
                hIcon = IntPtr.Zero,
                hCursor = IntPtr.Zero,
                hbrBackground = IntPtr.Zero,
                lpszMenuName = null,
                lpszClassName = WindowClassName,
                hIconSm = IntPtr.Zero,
            };

            ushort atom = Native.RegisterClassEx(ref wc);
            if (atom == 0)
            {
                Fail("RegisterClassEx failed: " + Marshal.GetLastWin32Error());
                return;
            }

            IntPtr hwnd = Native.CreateWindowEx(0, WindowClassName, WindowTitle, 0, 0, 0, 0, 0,
                IntPtr.Zero, IntPtr.Zero, hInstance, IntPtr.Zero);
            if (hwnd == IntPtr.Zero)
            {
                Fail("CreateWindowEx failed: " + Marshal.GetLastWin32Error());
                Native.UnregisterClass(WindowClassName, hInstance);
                return;
            }

            _hwnd = hwnd;
            IntPtr icon = LoadTrayIcon(out bool ownsIcon);

            var nid = new Native.NOTIFYICONDATA
            {
                cbSize = (uint)Marshal.SizeOf(typeof(Native.NOTIFYICONDATA)),
                hWnd = hwnd,
                uID = TrayIconId,
                uFlags = Native.NIF_MESSAGE | Native.NIF_ICON | Native.NIF_TIP,
                uCallbackMessage = Native.WM_TRAYICON,
                hIcon = icon,
                szTip = ToolTip,
            };

            if (!Native.Shell_NotifyIcon(Native.NIM_ADD, ref nid))
                Fail("Shell_NotifyIcon(NIM_ADD) failed: " + Marshal.GetLastWin32Error());
            else
                Debug.Log("[TrayIconController] tray icon added, hwnd=0x" + hwnd.ToInt64().ToString("X") + ", menu=v20.1-slim");

            while (_running)
            {
                int result = Native.GetMessage(out Native.MSG msg, IntPtr.Zero, 0, 0);
                if (result <= 0) break;
                Native.TranslateMessage(ref msg);
                Native.DispatchMessage(ref msg);
            }

            Native.Shell_NotifyIcon(Native.NIM_DELETE, ref nid);
            if (ownsIcon && icon != IntPtr.Zero) Native.DestroyIcon(icon);
            Native.DestroyWindow(hwnd);
            Native.UnregisterClass(WindowClassName, hInstance);
            _hwnd = IntPtr.Zero;
            if (s_activeInstance == this) s_activeInstance = null;
            Debug.Log("[TrayIconController] tray thread exited");
        }

        private void Fail(string message)
        {
            LastError = message;
            Debug.LogError("[TrayIconController] " + message);
        }

        private IntPtr LoadTrayIcon(out bool ownsIcon)
        {
            ownsIcon = false;
            try
            {
                if (!Application.isEditor)
                {
                    string exePath = Application.dataPath + "/../DeskPet.exe";
                    if (System.IO.File.Exists(exePath))
                    {
                        uint extracted = Native.ExtractIconEx(exePath, 0, out IntPtr large, out IntPtr small, 1);
                        if (extracted > 0)
                        {
                            if (small != IntPtr.Zero)
                            {
                                if (large != IntPtr.Zero) Native.DestroyIcon(large);
                                ownsIcon = true;
                                return small;
                            }
                            if (large != IntPtr.Zero)
                            {
                                ownsIcon = true;
                                return large;
                            }
                        }
                    }
                }
            }
            catch
            {
                // fall through to system icon
            }
            return Native.LoadIcon(IntPtr.Zero, new IntPtr(Native.IDI_APPLICATION));
        }

        [MonoPInvokeCallback(typeof(Native.WndProcDelegate))]
        private static IntPtr StaticWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            TrayIconController inst = s_activeInstance;
            return inst != null
                ? inst.WindowProc(hWnd, msg, wParam, lParam)
                : Native.DefWindowProc(hWnd, msg, wParam, lParam);
        }

        private IntPtr WindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            switch (msg)
            {
                case Native.WM_TRAYICON:
                {
                    int mouseMessage = (int)(lParam.ToInt64() & 0xFFFF);
                    if (mouseMessage == Native.WM_RBUTTONUP)
                    {
                        ShowMenu(hWnd);
                        return IntPtr.Zero;
                    }
                    if (mouseMessage == Native.WM_LBUTTONDBLCLK)
                    {
                        // v20.1: 双击托盘图标 = 打开现代三栏角色与皮肤库（旧版为暂停）。
                        Enqueue(OpenRoster);
                        return IntPtr.Zero;
                    }
                    return IntPtr.Zero;
                }

                case Native.WM_COMMAND:
                {
                    ExecuteCommand((int)(wParam.ToInt64() & 0xFFFF), _state);
                    return IntPtr.Zero;
                }

                case Native.WM_CLOSE:
                    Native.DestroyWindow(hWnd);
                    return IntPtr.Zero;

                case Native.WM_DESTROY:
                    Native.PostQuitMessage(0);
                    return IntPtr.Zero;
            }

            return Native.DefWindowProc(hWnd, msg, wParam, lParam);
        }

        private void ShowMenu(IntPtr hWnd)
        {
            MenuState state = _state;
            IntPtr menu = Native.CreatePopupMenu();
            if (menu == IntPtr.Zero) return;

            try
            {
                // 1. 粗体默认项：打开现代选角面板
                Native.AppendMenu(menu, Native.MF_STRING | Native.MF_DEFAULT, new IntPtr(IdOpenRoster), "打开角色与皮肤库...");

                // 2. 最近使用（最多 5 个角色，一键切到该角色最近皮肤）
                IntPtr recentMenu = Native.CreatePopupMenu();
                if (state.Recent == null || state.Recent.Length == 0)
                {
                    Native.AppendMenu(recentMenu, Native.MF_STRING | Native.MF_GRAYED, IntPtr.Zero, "（暂无最近使用）");
                }
                else
                {
                    for (int i = 0; i < state.Recent.Length; i++)
                    {
                        MenuRecentEntry r = state.Recent[i];
                        Native.AppendMenu(recentMenu, Native.MF_STRING | (r.IsActive ? Native.MF_CHECKED : 0u),
                            new IntPtr(r.CommandId), r.Label);
                    }
                }
                Native.AppendMenu(menu, Native.MF_POPUP, recentMenu, "最近使用");

                // 3. 按游戏切换：7 游戏 → 角色（单皮肤直接切；多皮肤再展开皮肤子菜单）
                IntPtr gamesRoot = Native.CreatePopupMenu();
                if (state.Games == null || state.Games.Length == 0)
                {
                    Native.AppendMenu(gamesRoot, Native.MF_STRING | Native.MF_GRAYED, IntPtr.Zero, "（暂无角色）");
                }
                else
                {
                    for (int gi = 0; gi < state.Games.Length; gi++)
                    {
                        MenuGameEntry game = state.Games[gi];
                        IntPtr gameMenu = Native.CreatePopupMenu();
                        for (int ci = 0; ci < game.Characters.Length; ci++)
                        {
                            MenuCharacterEntry ch = game.Characters[ci];
                            if (ch.Skins.Length <= 1)
                            {
                                MenuSkinEntry only = ch.Skins.Length == 1 ? ch.Skins[0] : null;
                                uint flags = Native.MF_STRING | (only != null && only.IsActive ? Native.MF_CHECKED : 0u);
                                Native.AppendMenu(gameMenu, flags, new IntPtr(only != null ? only.CommandId : 0), ch.Name);
                            }
                            else
                            {
                                IntPtr skinMenu = Native.CreatePopupMenu();
                                for (int si = 0; si < ch.Skins.Length; si++)
                                {
                                    MenuSkinEntry sk = ch.Skins[si];
                                    string skinLabel = string.IsNullOrEmpty(sk.Label) ? sk.Id : sk.Label;
                                    Native.AppendMenu(skinMenu, Native.MF_STRING | (sk.IsActive ? Native.MF_CHECKED : 0u),
                                        new IntPtr(sk.CommandId), skinLabel);
                                }
                                string charLabel = ch.Name + " (" + ch.Skins.Length + " 套)";
                                Native.AppendMenu(gameMenu, Native.MF_POPUP, skinMenu, charLabel);
                            }
                        }
                        Native.AppendMenu(gamesRoot, Native.MF_POPUP, gameMenu, game.Name);
                    }
                }
                Native.AppendMenu(menu, Native.MF_POPUP, gamesRoot, "按游戏切换");

                // 4. 分隔线 + 精简快捷项
                Native.AppendMenu(menu, Native.MF_SEPARATOR, IntPtr.Zero, null);
                if (_lookAt != null)
                {
                    Native.AppendMenu(menu, Native.MF_STRING | (state.LookAtEnabled ? Native.MF_CHECKED : 0u),
                        new IntPtr(IdToggleLookAt), "视线跟随");
                }

                // v22.4: 性能设置（Application.targetFrameRate）——三档单选，设置即持久化 + 立即生效。
                IntPtr fpsMenu = Native.CreatePopupMenu();
                Native.AppendMenu(fpsMenu,
                    Native.MF_STRING | (state.FpsMode == DesktopPrefs.FpsSaver30 ? Native.MF_CHECKED : 0u),
                    new IntPtr(IdFpsSaver30), "30 FPS (省电推荐)");
                Native.AppendMenu(fpsMenu,
                    Native.MF_STRING | (state.FpsMode == DesktopPrefs.FpsSmooth60 ? Native.MF_CHECKED : 0u),
                    new IntPtr(IdFpsSmooth60), "60 FPS (流畅)");
                Native.AppendMenu(fpsMenu,
                    Native.MF_STRING | (state.FpsMode == DesktopPrefs.FpsUnlimited ? Native.MF_CHECKED : 0u),
                    new IntPtr(IdFpsUnlimited), "不限制");
                Native.AppendMenu(menu, Native.MF_POPUP, fpsMenu, "性能设置");

                // v22.4: 外观开关（描边 / 地面阴影 / 自发光），勾选态来自 DesktopPrefs。
                IntPtr appearanceMenu = Native.CreatePopupMenu();
                Native.AppendMenu(appearanceMenu, Native.MF_STRING, new IntPtr(IdOpenAppearanceTuner), "外观与丝袜调校...");
                Native.AppendMenu(appearanceMenu, Native.MF_SEPARATOR, IntPtr.Zero, null);
                Native.AppendMenu(appearanceMenu,
                    Native.MF_STRING | (state.OutlineEnabled ? Native.MF_CHECKED : 0u),
                    new IntPtr(IdToggleOutline), "描边");
                IntPtr outlineWidthMenu = Native.CreatePopupMenu();
                for (int i = 0; i < OutlineWidthPresets.Length; i++)
                {
                    float mult = OutlineWidthPresets[i];
                    string wl = i == 0 ? "0.0× (不绘制)" : (Mathf.Abs(mult - 1f) < 0.01f ? "1.0× (标准)" : mult.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "×");
                    bool cur = Mathf.Abs(state.OutlineWidthMultiplier - mult) < 0.03f;
                    Native.AppendMenu(outlineWidthMenu, Native.MF_STRING | (cur ? Native.MF_CHECKED : 0u),
                        new IntPtr(IdOutlineWidthBase + i), wl);
                }
                Native.AppendMenu(appearanceMenu, Native.MF_POPUP, outlineWidthMenu, "描边粗细");
                Native.AppendMenu(appearanceMenu,
                    Native.MF_STRING | (state.GroundShadowEnabled ? Native.MF_CHECKED : 0u),
                    new IntPtr(IdToggleGroundShadow), "地面阴影");
                Native.AppendMenu(appearanceMenu,
                    Native.MF_STRING | (state.EmissionEnabled ? Native.MF_CHECKED : 0u),
                    new IntPtr(IdToggleEmission), "自发光");
                Native.AppendMenu(menu, Native.MF_POPUP, appearanceMenu, "外观");

                if (_window != null)
                {
                    IntPtr sizeMenu = Native.CreatePopupMenu();
                    Native.AppendMenu(sizeMenu, Native.MF_STRING, new IntPtr(IdZoomIn), "放大 (+10%)");
                    Native.AppendMenu(sizeMenu, Native.MF_STRING, new IntPtr(IdZoomOut), "缩小 (-10%)");
                    Native.AppendMenu(sizeMenu, Native.MF_SEPARATOR, IntPtr.Zero, null);
                    int closestIdx = 0;
                    int bestDiff = int.MaxValue;
                    for (int i = 0; i < ScalePresets.Length; i++)
                    {
                        int diff = Mathf.Abs(ScalePresets[i] - state.ScalePercent);
                        if (diff < bestDiff) { bestDiff = diff; closestIdx = i; }
                    }
                    for (int i = 0; i < ScalePresets.Length; i++)
                    {
                        bool isCur = i == closestIdx && bestDiff <= 8;
                        string lbl = ScalePresets[i] == 100 ? "100% (标准)" : ScalePresets[i] + "%";
                        Native.AppendMenu(sizeMenu, Native.MF_STRING | (isCur ? Native.MF_CHECKED : 0u),
                            new IntPtr(IdScaleBase + i), lbl);
                    }
                    Native.AppendMenu(menu, Native.MF_POPUP, sizeMenu, "窗口大小 (" + state.ScalePercent + "%)");
                }

                Native.AppendMenu(menu, Native.MF_STRING | (state.Paused ? Native.MF_CHECKED : 0u),
                    new IntPtr(IdTogglePause), state.Paused ? "继续" : "暂停");
                Native.AppendMenu(menu, Native.MF_STRING | (state.TopMost ? Native.MF_CHECKED : 0u),
                    new IntPtr(IdToggleTopMost), "窗口置顶");
                Native.AppendMenu(menu, Native.MF_STRING, new IntPtr(IdReloadCatalog), "重新扫描角色");
                Native.AppendMenu(menu, Native.MF_SEPARATOR, IntPtr.Zero, null);
                Native.AppendMenu(menu, Native.MF_STRING, new IntPtr(IdQuit), "退出");

                // 同时通过 SetMenuDefaultItem 标记默认项，确保系统将其加粗并支持回车触发。
                Native.SetMenuDefaultItem(menu, (uint)IdOpenRoster, 0);

                Native.GetCursorPos(out Native.POINT pt);
                Native.SetForegroundWindow(hWnd);

                int command = Native.TrackPopupMenu(menu,
                    Native.TPM_RIGHTBUTTON | Native.TPM_RETURNCMD | Native.TPM_NONOTIFY,
                    pt.X, pt.Y, 0, hWnd, IntPtr.Zero);

                Native.PostMessage(hWnd, Native.WM_NULL, IntPtr.Zero, IntPtr.Zero);

                if (command != 0) ExecuteCommand(command, state);
            }
            finally
            {
                Native.DestroyMenu(menu);
            }
        }

        // ------------------------------------------------------------ menu model

        private sealed class MenuSkinEntry
        {
            public string Id;
            public string Label;
            public int CommandId;
            public bool IsActive;
        }

        private sealed class MenuCharacterEntry
        {
            public string Id;
            public string Name;
            public int SkinCount;
            public MenuSkinEntry[] Skins = Array.Empty<MenuSkinEntry>();
            public bool IsActive;
        }

        private sealed class MenuGameEntry
        {
            public string Id;
            public string Name;
            public MenuCharacterEntry[] Characters = Array.Empty<MenuCharacterEntry>();
        }

        private sealed class MenuRecentEntry
        {
            public int CommandId;
            public string CharacterId;
            public string Label;
            public bool IsActive;
        }

        private sealed class MenuState
        {
            public bool Paused;
            public bool TopMost;
            public bool LookAtEnabled;
            public int ScalePercent = 100;
            public string FpsMode = DesktopPrefs.FpsSmooth60;
            public bool OutlineEnabled = true;
            public float OutlineWidthMultiplier = 1f;
            public bool GroundShadowEnabled;
            public bool EmissionEnabled = true;
            public string ActiveId = string.Empty;
            public string ActiveCharacterId = string.Empty;
            public MenuRecentEntry[] Recent = Array.Empty<MenuRecentEntry>();
            public MenuGameEntry[] Games = Array.Empty<MenuGameEntry>();
            public Dictionary<int, string> Targets = new Dictionary<int, string>();
        }

        // ------------------------------------------------------------ P/Invoke

        private static class Native
        {
            public const int WM_NULL = 0x0000;
            public const int WM_DESTROY = 0x0002;
            public const int WM_CLOSE = 0x0010;
            public const int WM_COMMAND = 0x0111;
            public const int WM_APP = 0x8000;
            public const int WM_TRAYICON = WM_APP + 1;
            public const int WM_RBUTTONUP = 0x0205;
            public const int WM_LBUTTONDBLCLK = 0x0203;

            public const uint MF_STRING = 0x0000;
            public const uint MF_POPUP = 0x0010;
            public const uint MF_SEPARATOR = 0x0800;
            public const uint MF_GRAYED = 0x0001;
            public const uint MF_CHECKED = 0x0008;
            public const uint MF_DEFAULT = 0x1000;
            public const uint TPM_RIGHTBUTTON = 0x0002;
            public const uint TPM_RETURNCMD = 0x0100;
            public const uint TPM_NONOTIFY = 0x0080;

            public const uint NIM_ADD = 0x00000000;
            public const uint NIM_MODIFY = 0x00000001;
            public const uint NIM_DELETE = 0x00000002;
            public const uint NIF_MESSAGE = 0x00000001;
            public const uint NIF_ICON = 0x00000002;
            public const uint NIF_TIP = 0x00000004;

            public const int IDI_APPLICATION = 32512;

            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            public struct WNDCLASSEX
            {
                public uint cbSize;
                public uint style;
                public IntPtr lpfnWndProc;
                public int cbClsExtra;
                public int cbWndExtra;
                public IntPtr hInstance;
                public IntPtr hIcon;
                public IntPtr hCursor;
                public IntPtr hbrBackground;
                public string lpszMenuName;
                public string lpszClassName;
                public IntPtr hIconSm;
            }

            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            public struct NOTIFYICONDATA
            {
                public uint cbSize;
                public IntPtr hWnd;
                public uint uID;
                public uint uFlags;
                public uint uCallbackMessage;
                public IntPtr hIcon;
                [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
                public uint dwState;
                public uint dwStateMask;
                [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
                public uint uTimeoutOrVersion;
                [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
                public uint dwInfoFlags;
            }

            [StructLayout(LayoutKind.Sequential)]
            public struct POINT
            {
                public int X;
                public int Y;
            }

            [StructLayout(LayoutKind.Sequential)]
            public struct MSG
            {
                public IntPtr hwnd;
                public uint message;
                public IntPtr wParam;
                public IntPtr lParam;
                public uint time;
                public int ptX;
                public int ptY;
            }

            public delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
            public static extern IntPtr GetModuleHandle(string lpModuleName);

            [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern ushort RegisterClassEx(ref WNDCLASSEX lpwcx);

            [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern bool UnregisterClass(string lpClassName, IntPtr hInstance);

            [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern IntPtr CreateWindowEx(int dwExStyle, string lpClassName, string lpWindowName,
                uint dwStyle, int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu,
                IntPtr hInstance, IntPtr lpParam);

            [DllImport("user32.dll")]
            public static extern bool DestroyWindow(IntPtr hWnd);

            [DllImport("user32.dll", CharSet = CharSet.Unicode)]
            public static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

            [DllImport("user32.dll", CharSet = CharSet.Unicode)]
            public static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

            [DllImport("user32.dll")]
            public static extern bool TranslateMessage(ref MSG lpMsg);

            [DllImport("user32.dll", CharSet = CharSet.Unicode)]
            public static extern IntPtr DispatchMessage(ref MSG lpMsg);

            [DllImport("user32.dll")]
            public static extern void PostQuitMessage(int nExitCode);

            [DllImport("user32.dll", CharSet = CharSet.Unicode)]
            public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

            [DllImport("user32.dll")]
            public static extern IntPtr CreatePopupMenu();

            [DllImport("user32.dll", CharSet = CharSet.Unicode)]
            public static extern bool AppendMenu(IntPtr hMenu, uint uFlags, IntPtr uIDNewItem, string lpNewItem);

            [DllImport("user32.dll")]
            public static extern bool SetMenuDefaultItem(IntPtr hMenu, uint uItem, uint fByPos);

            [DllImport("user32.dll")]
            public static extern bool DestroyMenu(IntPtr hMenu);

            [DllImport("user32.dll")]
            public static extern int TrackPopupMenu(IntPtr hMenu, uint uFlags, int x, int y, int nReserved,
                IntPtr hWnd, IntPtr prcRect);

            [DllImport("user32.dll")]
            public static extern bool SetForegroundWindow(IntPtr hWnd);

            [DllImport("user32.dll")]
            public static extern bool GetCursorPos(out POINT lpPoint);

            [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
            public static extern bool Shell_NotifyIcon(uint dwMessage, ref NOTIFYICONDATA lpData);

            [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
            public static extern uint ExtractIconEx(string lpszFile, int nIconIndex, out IntPtr phiconLarge,
                out IntPtr phiconSmall, uint nIcons);

            [DllImport("user32.dll", CharSet = CharSet.Unicode)]
            public static extern IntPtr LoadIcon(IntPtr hInstance, IntPtr lpIconName);

            [DllImport("user32.dll", SetLastError = true)]
            public static extern bool DestroyIcon(IntPtr hIcon);
        }
    }
}
