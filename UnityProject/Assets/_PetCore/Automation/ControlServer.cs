using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DeskPet.Bootstrap;
using DeskPet.Loaders;
using DeskPet.Rendering;
using UnityEngine;

namespace DeskPet.Automation
{
    public sealed class ControlServer : MonoBehaviour
    {
        private const int DefaultMainThreadTimeoutMs = 10000;
        private const int MaxRequestBodyBytes = 4 * 1024 * 1024;

        private HttpListener _listener;
        private Thread _listenThread;
        private readonly ConcurrentQueue<Action> _mainThreadQueue = new ConcurrentQueue<Action>();

        private PetCharacterManager _manager;
        private CameraFitter _cameraFitter;
        private RtCaptureService _capture;
        private TelemetryCollector _telemetry;
        private RosterService _roster;
        private AppConfig _config;

        public int ListeningPort { get; private set; }

        /// <summary>
        /// 绑定 127.0.0.1 控制服务。requestedPort &gt; 0：严格使用 QA 显式端口；
        /// requestedPort &lt;= 0：自动挑选本机空闲端口（失败时自动顺延重试），供正常双击启动使用。
        /// </summary>
        public void StartServer(int requestedPort, PetCharacterManager manager, CameraFitter cameraFitter, RtCaptureService capture, TelemetryCollector telemetry, RosterService roster = null, AppConfig config = null)
        {
            StopServer();

            _manager = manager;
            _cameraFitter = cameraFitter;
            _capture = capture;
            _telemetry = telemetry;
            _roster = roster;
            _config = config;

            int port = requestedPort > 0 ? requestedPort : FindFreePort();
            int attempts = requestedPort > 0 ? 1 : 6;
            Exception lastError = null;
            for (int attempt = 0; attempt < attempts; attempt++)
            {
                if (requestedPort <= 0 && attempt > 0) port = FindFreePort();
                HttpListener candidate = null;
                try
                {
                    candidate = new HttpListener();
                    candidate.Prefixes.Add($"http://127.0.0.1:{port}/");
                    candidate.Start();
                    _listener = candidate;
                    ListeningPort = port;
                    break;
                }
                catch (Exception ex)
                {
                    lastError = ex;
                    try { candidate?.Close(); } catch { }
                    if (requestedPort > 0) break;
                    Debug.LogWarning($"[ControlServer] auto port {port} unavailable, trying next: {ex.Message}");
                }
            }
            if (_listener == null || ListeningPort <= 0)
                throw new InvalidOperationException($"[ControlServer] failed to bind 127.0.0.1:{port}: {lastError?.Message}", lastError);

            _listenThread = new Thread(ListenLoop) { IsBackground = true };
            _listenThread.Start();

            _uptimeWatch.Restart();
            CreateSmokeSubjectIfRequested();

            Debug.Log($"[ControlServer] Listening on http://127.0.0.1:{ListeningPort}/" + (requestedPort > 0 ? " (explicit QA port)" : " (auto loopback port)"));
        }

        private static int FindFreePort()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            try { return ((IPEndPoint)probe.LocalEndpoint).Port; }
            finally { try { probe.Stop(); } catch { } }
        }

        private GameObject _smokeSubject;
        private Material _smokeSubjectMaterial;
        private volatile bool _hasSmokeSubject;
        private readonly System.Diagnostics.Stopwatch _uptimeWatch = new System.Diagnostics.Stopwatch();

        /// <summary>
        /// QA 钩子：带 --smoke-subject 启动时生成一个不透明立方体，
        /// 用于让 smoke_test.py 能断言「中心区域存在 Alpha==255 像素」。
        /// 正常启动（不带该参数）不会创建任何额外对象。
        /// </summary>
        private void CreateSmokeSubjectIfRequested()
        {
            if (_smokeSubject != null) return;
            if (!HasCommandLineArg("--smoke-subject")) return;

            _smokeSubject = GameObject.CreatePrimitive(PrimitiveType.Cube);
            _smokeSubject.name = "SmokeTestSubject";
            _smokeSubject.transform.position = new Vector3(0f, 0.95f, 0f);
            _smokeSubject.transform.localScale = new Vector3(0.85f, 1.30f, 0.20f);

            // 优先用工程自带着色器（已写入 Always Included，打包后必然可用）；
            // URP/Lit 不能进 Always Included（29 万变体），所以只作兜底。
            Shader shader = Shader.Find("DeskPet/AnimeToon_UE");
            if (shader == null) shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader != null)
            {
                _smokeSubjectMaterial = new Material(shader) { name = "SmokeTestSubject" };
                _smokeSubjectMaterial.color = new Color(0.92f, 0.55f, 0.32f, 1f);
                if (_smokeSubjectMaterial.HasProperty("_BaseColor"))
                    _smokeSubjectMaterial.SetColor("_BaseColor", new Color(0.92f, 0.55f, 0.32f, 1f));
                _smokeSubject.GetComponent<Renderer>().sharedMaterial = _smokeSubjectMaterial;
            }
            else
            {
                Debug.LogError("[ControlServer] smoke subject shader not found (always-included shaders missing?)");
            }

            _hasSmokeSubject = true;
            Debug.Log("[ControlServer] smoke subject created (--smoke-subject)");
        }

        private static bool HasCommandLineArg(string flag)
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        public void StopServer()
        {
            try { _listener?.Stop(); _listener?.Close(); } catch { }
            _listener = null;
            ListeningPort = 0;
        }

        private void OnDestroy()
        {
            StopServer();
            _hasSmokeSubject = false;
            if (_smokeSubject != null) { Destroy(_smokeSubject); _smokeSubject = null; }
            if (_smokeSubjectMaterial != null) { Destroy(_smokeSubjectMaterial); _smokeSubjectMaterial = null; }
        }

        private void Update()
        {
            // v22.8 Tuner: flush debounced appearance_overrides.json writes from live slider drags.
            AppearanceOverrides.Tick();
            while (_mainThreadQueue.TryDequeue(out Action action))
            {
                try { action(); }
                catch (Exception ex) { Debug.LogError($"[ControlServer] Dispatch error: {ex}"); }
            }
        }

        private void ListenLoop()
        {
            HttpListener listener = _listener;
            while (listener != null && listener.IsListening)
            {
                try
                {
                    HttpListenerContext ctx = listener.GetContext();
                    _ = HandleContextAsync(ctx);
                }
                catch { break; }
            }
        }

        private async Task<T> RunOnMainThreadAsync<T>(Func<Task<T>> work, int timeoutMs = DefaultMainThreadTimeoutMs)
        {
            // 强制异步调度续体，避免 HTTP 写回在 Unity 主线程 Update() 栈中同步执行（修复 C1）
            // 并在超时后标记取消，避免排队中的主线程委托事后执行产生副作用（修复 D8）
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            int timedOut = 0;
            _mainThreadQueue.Enqueue(async () =>
            {
                if (Volatile.Read(ref timedOut) != 0) return;
                try { tcs.TrySetResult(await work()); }
                catch (Exception ex) { tcs.TrySetException(ex); }
            });

            if (timeoutMs <= 0) return await tcs.Task;

            Task completed = await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs));
            if (completed != tcs.Task)
            {
                Interlocked.Exchange(ref timedOut, 1);
                throw new PetLoadException("main_thread_timeout", $"main thread did not respond within {timeoutMs}ms");
            }

            return await tcs.Task;
        }

        private static T ParseJsonBody<T>(string body) where T : struct
        {
            if (string.IsNullOrWhiteSpace(body))
                throw new PetLoadException("bad_request", "request body is empty");
            try
            {
                return JsonUtility.FromJson<T>(body);
            }
            catch (Exception ex)
            {
                throw new PetLoadException("bad_request", $"invalid JSON body: {ex.Message}", ex);
            }
        }

        private static async Task<string> ReadRequestBodyBoundedAsync(HttpListenerRequest req)
        {
            if (!req.HasEntityBody) return "";
            if (req.ContentLength64 > MaxRequestBodyBytes)
                throw new PetLoadException("bad_request", $"request body exceeds {MaxRequestBodyBytes} bytes");

            using (var ms = new MemoryStream())
            {
                byte[] buf = new byte[8192];
                int total = 0;
                int read;
                while ((read = await req.InputStream.ReadAsync(buf, 0, buf.Length)) > 0)
                {
                    total += read;
                    if (total > MaxRequestBodyBytes)
                        throw new PetLoadException("bad_request", $"request body exceeds {MaxRequestBodyBytes} bytes");
                    ms.Write(buf, 0, read);
                }
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        private async Task HandleContextAsync(HttpListenerContext ctx)
        {
            string path = string.Empty;
            try
            {
                string rawPath = ctx.Request.Url?.AbsolutePath ?? string.Empty;
                path = rawPath.ToLowerInvariant();
                string body = await ReadRequestBodyBoundedAsync(ctx.Request);
                if (path == "/ui")
                {
                    string uiFile = Path.Combine(Application.streamingAssetsPath, "ui", "roster_ui.html");
                    if (!File.Exists(uiFile))
                        throw new PetLoadException("ui_not_found", "StreamingAssets/ui/roster_ui.html is missing");
                    byte[] html = File.ReadAllBytes(uiFile);
                    ctx.Response.StatusCode = 200;
                    ctx.Response.ContentType = "text/html; charset=utf-8";
                    ctx.Response.Headers["Cache-Control"] = "no-store";
                    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
                    ctx.Response.ContentLength64 = html.Length;
                    await ctx.Response.OutputStream.WriteAsync(html, 0, html.Length);
                    ctx.Response.Close();
                }
                else if (path == "/api/roster")
                {
                    string payload = await RunOnMainThreadAsync(() => Task.FromResult(_roster.GetSnapshotJson()));
                    await WriteJsonAsync(ctx.Response, payload);
                }
                else if (path.StartsWith("/api/thumb/", StringComparison.Ordinal))
                {
                    string rawId = null;
                    try { rawId = Uri.UnescapeDataString(rawPath.Substring("/api/thumb/".Length)); } catch { }
                    string thumbPath = null;
                    if (IsSafeThumbId(rawId) && _manager != null && !string.IsNullOrEmpty(_manager.CharactersRoot))
                    {
                        string charsRoot = _manager.CharactersRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                        string userData = Path.GetDirectoryName(charsRoot);
                        if (!string.IsNullOrEmpty(userData))
                            thumbPath = Path.Combine(userData, "Cache", "thumbs", rawId + ".png");
                    }
                    if (string.IsNullOrEmpty(thumbPath) || !File.Exists(thumbPath))
                    {
                        ctx.Response.StatusCode = 404;
                        await WriteJsonAsync(ctx.Response, "{\"ok\":false,\"error\":\"thumbnail not found\",\"code\":\"thumb_not_found\"}");
                    }
                    else
                    {
                        byte[] png = File.ReadAllBytes(thumbPath);
                        ctx.Response.StatusCode = 200;
                        ctx.Response.ContentType = "image/png";
                        ctx.Response.Headers["Cache-Control"] = "public, max-age=3600";
                        ctx.Response.ContentLength64 = png.Length;
                        await ctx.Response.OutputStream.WriteAsync(png, 0, png.Length);
                        ctx.Response.Close();
                    }
                }
                else if (path == "/api/activate")
                {
                    ActivateCmd p = ParseJsonBody<ActivateCmd>(body);
                    if (_roster == null) throw new PetLoadException("internal_error", "roster service unavailable");
                    string payload = await RunOnMainThreadAsync(async () =>
                    {
                        if (!_roster.TryResolveActivationTarget(p.id, p.characterId, p.skinId, out string target, out string targetCharacterId))
                            throw new PetLoadException("character_not_found", $"character not found: {p.id ?? p.characterId ?? p.skinId}");
                        if (_manager == null || _manager.Current == null ||
                            !string.Equals(_manager.Current.Id, target, StringComparison.OrdinalIgnoreCase))
                            await _manager.LoadByIdAsync(target, false);
                        _roster.RecordUsageBySkinId(target);
                        return _roster.GetSnapshotJson();
                    }, timeoutMs: 120000);
                    await WriteJsonAsync(ctx.Response, payload);
                }
                else if (path == "/api/favorite")
                {
                    FavoriteCmd p = ParseJsonBody<FavoriteCmd>(body);
                    if (_roster == null) throw new PetLoadException("internal_error", "roster service unavailable");
                    string payload = await RunOnMainThreadAsync(() =>
                    {
                        string favoriteId = !string.IsNullOrWhiteSpace(p.id) ? p.id : p.characterId;
                        _roster.SetFavorite(favoriteId, p.favorite);
                        return Task.FromResult(_roster.GetSnapshotJson());
                    });
                    await WriteJsonAsync(ctx.Response, payload);
                }
                else if (path == "/api/part")
                {
                    PartCmd p = ParseJsonBody<PartCmd>(body);
                    string payload = await RunOnMainThreadAsync(() =>
                    {
                        if (_manager == null || _manager.Current == null)
                            throw new PetLoadException("bad_request", "no active character");
                        string gid = !string.IsNullOrWhiteSpace(p.group) ? p.group : p.groupId;
                        string oid = !string.IsNullOrWhiteSpace(p.option) ? p.option : p.optionId;
                        if (!_manager.Current.SetPartOption(gid, oid))
                            throw new PetLoadException("bad_request", $"invalid part group/option: {gid}/{oid}");
                        if (string.Equals(_manager.Current.Manifest?.game, "scsp", StringComparison.OrdinalIgnoreCase))
                        {
                            ScspWardrobePrefs.SetPartGroup(
                                ScspWardrobePrefs.ResolveCharacterKey(_manager.Current.Manifest),
                                _manager.Current.Id, gid, oid);
                        }
                        return Task.FromResult(_roster.GetSnapshotJson());
                    });
                    await WriteJsonAsync(ctx.Response, payload);
                }
                else if (path == "/api/scsp/wardrobe")
                {
                    string payload = await RunOnMainThreadAsync(() =>
                        Task.FromResult(BuildScspWardrobeJson(_manager != null ? _manager.Current : null)));
                    await WriteJsonAsync(ctx.Response, payload);
                }
                else if (path == "/api/scsp/wardrobe/hair")
                {
                    ScspHairCmd p = ParseJsonBody<ScspHairCmd>(body);
                    string payload = await RunOnMainThreadAsync(async () =>
                    {
                        PetCharacterInstance inst = _manager != null ? _manager.Current : null;
                        if (inst == null || !inst.HasModularParts)
                            throw new PetLoadException("bad_request", "active character has no modular hair slots");
                        if (!await inst.SwapModularHairAsync(p.hairId))
                            throw new PetLoadException("bad_request", $"invalid modular hairId: {p.hairId}");
                        ScspWardrobePrefs.SetHair(ScspWardrobePrefs.ResolveCharacterKey(inst.Manifest), inst.Id, inst.ActiveModularHairId);
                        return BuildScspWardrobeJson(inst);
                    }, timeoutMs: 60000);
                    await WriteJsonAsync(ctx.Response, payload);
                }
                else if (path == "/api/scsp/wardrobe/accessory")
                {
                    ScspAccCmd p = ParseJsonBody<ScspAccCmd>(body);
                    string payload = await RunOnMainThreadAsync(async () =>
                    {
                        PetCharacterInstance inst = _manager != null ? _manager.Current : null;
                        if (inst == null || !inst.HasModularParts)
                            throw new PetLoadException("bad_request", "active character has no modular accessory slots");
                        if (!await inst.SetModularAccessoryAsync(p.id, p.visible))
                            throw new PetLoadException("bad_request", $"invalid modular accessory id: {p.id}");
                        string slot = "";
                        var states = inst.GetModularAccessoryStates();
                        for (int i = 0; i < states.Count; i++)
                            if (string.Equals(states[i].id, p.id, StringComparison.OrdinalIgnoreCase)) { slot = states[i].slot; break; }
                        ScspWardrobePrefs.SetAccessory(ScspWardrobePrefs.ResolveCharacterKey(inst.Manifest), inst.Id, p.id, slot, p.visible);
                        return BuildScspWardrobeJson(inst);
                    }, timeoutMs: 60000);
                    await WriteJsonAsync(ctx.Response, payload);
                }
                else if (path == "/api/scsp/wardrobe/preset")
                {
                    ScspPresetCmd p = ParseJsonBody<ScspPresetCmd>(body);
                    string payload = await RunOnMainThreadAsync(async () =>
                    {
                        PetCharacterInstance inst = _manager != null ? _manager.Current : null;
                        if (inst == null) throw new PetLoadException("bad_request", "no active character");
                        string key = ScspWardrobePrefs.ResolveCharacterKey(inst.Manifest);
                        string act = (p.action ?? "save").Trim().ToLowerInvariant();
                        if (act == "save")
                        {
                            ScspWardrobePrefs.SavePreset(inst, p.name);
                        }
                        else if (act == "delete")
                        {
                            ScspWardrobePrefs.DeletePreset(key, p.id);
                        }
                        else if (act == "apply")
                        {
                            var rec = ScspWardrobePrefs.GetRecord(key);
                            ScspWardrobePrefs.WardrobePresetRecord target = null;
                            if (rec != null && rec.presets != null)
                                for (int i = 0; i < rec.presets.Count; i++)
                                    if (string.Equals(rec.presets[i].id, p.id, StringComparison.OrdinalIgnoreCase)) { target = rec.presets[i]; break; }
                            if (target == null) throw new PetLoadException("bad_request", $"preset not found: {p.id}");
                            if (inst.HasModularParts && !string.IsNullOrEmpty(target.hairId))
                            {
                                await inst.SwapModularHairAsync(target.hairId);
                                ScspWardrobePrefs.SetHair(key, inst.Id, target.hairId);
                            }
                            if (inst.HasModularParts && target.accessories != null)
                            {
                                for (int i = 0; i < target.accessories.Count; i++)
                                {
                                    var a = target.accessories[i];
                                    await inst.SetModularAccessoryAsync(a.id, a.visible);
                                    ScspWardrobePrefs.SetAccessory(key, inst.Id, a.id, a.slot, a.visible);
                                }
                            }
                            if (target.partGroups != null)
                            {
                                for (int i = 0; i < target.partGroups.Count; i++)
                                {
                                    var pg = target.partGroups[i];
                                    if (inst.SetPartOption(pg.groupId, pg.optionId))
                                        ScspWardrobePrefs.SetPartGroup(key, inst.Id, pg.groupId, pg.optionId);
                                }
                            }
                        }
                        else
                        {
                            throw new PetLoadException("bad_request", $"unknown preset action: {p.action}");
                        }
                        return BuildScspWardrobeJson(inst);
                    }, timeoutMs: 60000);
                    await WriteJsonAsync(ctx.Response, payload);
                }
                else if (path == "/api/preferences")
                {
                    // v22.4: 桌面轻量体验偏好的紧凑读写端点（QA / 设置 UI）。
                    // GET（或空 body）读；带 body 时写 fpsMode / outline / groundShadow / emission。
                    string payload = await RunOnMainThreadAsync(() =>
                    {
                        if (!string.IsNullOrWhiteSpace(body) && !ApplyDesktopPrefFields(body))
                            throw new PetLoadException("bad_request", "no recognized preference field");
                        return Task.FromResult(BuildDesktopPrefsJson());
                    });
                    await WriteJsonAsync(ctx.Response, payload);
                }
                else if (path == "/api/appearance")
                {
                    // v22.8 Tuner: full appearance snapshot for the roster UI settings panel.
                    string payload = await RunOnMainThreadAsync(() =>
                        Task.FromResult(AppearanceOverrides.BuildSnapshotJson(_manager != null ? _manager.Current : null)));
                    await WriteJsonAsync(ctx.Response, payload);
                }
                else if (path == "/api/appearance/outline")
                {
                    string payload = await RunOnMainThreadAsync(() =>
                    {
                        if (string.IsNullOrWhiteSpace(body))
                            throw new PetLoadException("bad_request", "request body is empty");
                        bool hasEnabled = HasJsonField(body, "enabled");
                        bool hasMult = HasJsonField(body, "widthMultiplier");
                        if (!hasEnabled && !hasMult)
                            throw new PetLoadException("bad_request", "no recognized outline field (enabled/widthMultiplier)");
                        bool saveNow = !ReadJsonBool(body, "transient", false) || ReadJsonBool(body, "commit", false);
                        if (hasEnabled)
                            AppearanceOverrides.SetOutlineEnabled(ReadJsonBool(body, "enabled", AppearanceOverrides.OutlineEnabled), saveNow);
                        if (hasMult)
                        {
                            if (!TryReadJsonFloat(body, "widthMultiplier", out float mult) || float.IsNaN(mult) || float.IsInfinity(mult))
                                throw new PetLoadException("bad_request", "widthMultiplier must be a number within 0..2");
                            if (mult < 0f || mult > 2f)
                                throw new PetLoadException("bad_request", "widthMultiplier must be within 0..2");
                            AppearanceOverrides.SetOutlineWidthMultiplier(mult, saveNow);
                        }
                        return Task.FromResult(AppearanceOverrides.BuildSnapshotJson(_manager != null ? _manager.Current : null));
                    });
                    await WriteJsonAsync(ctx.Response, payload);
                }
                else if (path == "/api/appearance/tights")
                {
                    string payload = await RunOnMainThreadAsync(() =>
                    {
                        if (string.IsNullOrWhiteSpace(body))
                            throw new PetLoadException("bad_request", "request body is empty");
                        if (!HasJsonField(body, "preset") && !HasJsonField(body, "profile"))
                            throw new PetLoadException("bad_request", "preset or profile is required");
                        TightsCmd p;
                        try { p = JsonUtility.FromJson<TightsCmd>(body); }
                        catch (Exception ex) { throw new PetLoadException("bad_request", "invalid tights JSON: " + ex.Message, ex); }
                        PetCharacterInstance inst = _manager != null ? _manager.Current : null;
                        if (inst != null && !string.IsNullOrEmpty(p.characterId) &&
                            !string.Equals(p.characterId, inst.Id, StringComparison.OrdinalIgnoreCase))
                            throw new PetLoadException("bad_request", "characterId does not match active character");
                        bool saveNow = !ReadJsonBool(body, "transient", false) || ReadJsonBool(body, "commit", false);
                        string err;
                        if (HasJsonField(body, "preset") && !string.IsNullOrEmpty(p.preset))
                        {
                            if (!AppearanceOverrides.TryApplyTightsPreset(inst, p.preset, saveNow, out err))
                                throw new PetLoadException("appearance_rejected", err);
                        }
                        else if (HasJsonField(body, "profile") && p.profile != null)
                        {
                            if (!AppearanceOverrides.TrySetTightsProfile(inst, p.profile, saveNow, out err))
                                throw new PetLoadException("appearance_rejected", err);
                        }
                        else
                        {
                            throw new PetLoadException("bad_request", "preset or non-null profile is required");
                        }
                        return Task.FromResult(AppearanceOverrides.BuildSnapshotJson(inst));
                    }, timeoutMs: 30000);
                    await WriteJsonAsync(ctx.Response, payload);
                }
                else if (path == "/api/appearance/tights/reset")
                {
                    string payload = await RunOnMainThreadAsync(() =>
                    {
                        ResetTightsCmd p = new ResetTightsCmd();
                        if (!string.IsNullOrWhiteSpace(body))
                        {
                            try { p = JsonUtility.FromJson<ResetTightsCmd>(body); }
                            catch (Exception ex) { throw new PetLoadException("bad_request", "invalid reset JSON: " + ex.Message, ex); }
                        }
                        PetCharacterInstance inst = _manager != null ? _manager.Current : null;
                        string err;
                        if (!AppearanceOverrides.TryResetTights(inst, p.characterId, out err))
                            throw new PetLoadException("appearance_rejected", err);
                        return Task.FromResult(AppearanceOverrides.BuildSnapshotJson(inst));
                    });
                    await WriteJsonAsync(ctx.Response, payload);
                }
                else if (path == "/api/state")
                {
                    if (string.IsNullOrWhiteSpace(body))
                        throw new PetLoadException("bad_request", "request body is empty");
                    string payload = await RunOnMainThreadAsync(() =>
                    {
                        if (_roster == null) throw new PetLoadException("internal_error", "roster service unavailable");
                        bool any = false;
                        if (HasJsonField(body, "eyeFollow"))
                        { _roster.SetEyeFollow(ReadJsonBool(body, "eyeFollow", _roster.GetEyeFollow())); any = true; }
                        if (HasJsonField(body, "topMost"))
                        { _roster.SetTopMost(ReadJsonBool(body, "topMost", _roster.GetTopMost())); any = true; }
                        if (HasJsonField(body, "paused"))
                        { _roster.SetPaused(ReadJsonBool(body, "paused", _roster.GetPaused())); any = true; }
                        if (HasJsonField(body, "windowScale"))
                        {
                            int pct = ReadJsonInt(body, "windowScale", _roster.GetWindowScale());
                            if (pct < 45 || pct > 220) throw new PetLoadException("bad_request", "windowScale must be within 45..220");
                            _roster.SetWindowScale(pct); any = true;
                        }
                        // v22.4: 桌面轻量体验（性能档 / 描边 / 地面阴影 / 自发光）。
                        if (ApplyDesktopPrefFields(body)) any = true;
                        if (!any) throw new PetLoadException("bad_request", "no recognized state field");
                        return Task.FromResult(_roster.GetSnapshotJson());
                    }, timeoutMs: 120000);
                    await WriteJsonAsync(ctx.Response, payload);
                }
                else if (path == "/api/rescan")
                {
                    string payload = await RunOnMainThreadAsync(() =>
                    {
                        if (_manager == null) throw new PetLoadException("internal_error", "character manager unavailable");
                        _manager.RefreshCatalog();
                        if (_roster == null) throw new PetLoadException("internal_error", "roster service unavailable");
                        _roster.Invalidate();
                        return Task.FromResult(_roster.GetSnapshotJson());
                    }, timeoutMs: 60000);
                    await WriteJsonAsync(ctx.Response, payload);
                }
                else if (path == "/health")
                {
                    // 后台线程安全：禁止在非主线程调用 Time.unscaledTime 或 UnityEngine.Object 判空
                    int uptime = (int)Math.Round(_uptimeWatch.Elapsed.TotalSeconds);
                    bool busy = !ReferenceEquals(_manager, null) && _manager.IsBusy;
                    await WriteJsonAsync(ctx.Response,
                        "{\"ok\":true,\"ready\":true,\"isBusy\":" + (busy ? "true" : "false") +
                        ",\"uptimeSec\":" + uptime +
                        ",\"smokeSubject\":" + (_hasSmokeSubject ? "true" : "false") + "}");
                }
                else if (path == "/telemetry")
                {
                    var snap = await RunOnMainThreadAsync(() => Task.FromResult(_telemetry.Capture()));
                    await WriteJsonAsync(ctx.Response, JsonUtility.ToJson(snap));
                }
                else if (path == "/capture.png")
                {
                    int w = Math.Clamp(int.TryParse(ctx.Request.QueryString["width"], out int qw) ? qw : 520, 16, 4096);
                    int h = Math.Clamp(int.TryParse(ctx.Request.QueryString["height"], out int qh) ? qh : 746, 16, 4096);
                    byte[] png = await RunOnMainThreadAsync(() => Task.FromResult(_capture.CapturePng(w, h)));
                    if (png == null || png.Length == 0)
                        throw new PetLoadException("capture_failed", "camera capture returned no data");
                    ctx.Response.ContentType = "image/png";
                    ctx.Response.ContentLength64 = png.Length;
                    await ctx.Response.OutputStream.WriteAsync(png, 0, png.Length);
                    ctx.Response.Close();
                }
                else if (path == "/camera/set")
                {
                    CameraCmd p = ParseJsonBody<CameraCmd>(body);
                    await RunOnMainThreadAsync(() =>
                    {
                        _cameraFitter.SetPreset(p.preset, p.yawDeg, p.pitchDeg, p.distance);
                        return Task.FromResult(true);
                    });
                    await WriteJsonAsync(ctx.Response, "{\"ok\":true}");
                }
                else if (path == "/character/load")
                {
                    LoadCmd p = ParseJsonBody<LoadCmd>(body);
                    // 角色冷加载在磁盘高负载下可能超过 60s，放宽至 120s 避免误抛 503 引发 _loadGate 排队雪崩
                    PetCharacterInstance inst = await RunOnMainThreadAsync(() =>
                        !string.IsNullOrEmpty(p.id)
                            ? _manager.LoadByIdAsync(p.id, p.forceReload)
                            : _manager.LoadRequestAsync(new CharacterLoadRequest { CharacterDir = p.dir, DirectFilePath = p.file }),
                        timeoutMs: 120000);
                    await WriteJsonAsync(ctx.Response, "{\"ok\":true,\"id\":\"" + JsonEscape(inst.Id) + "\"}");
                }
                else if (path == "/physics/control")
                {
                    PhysicsCmd q = ParseJsonBody<PhysicsCmd>(body);
                    var result = await RunOnMainThreadAsync(() =>
                    {
                        _manager.PhysicsFrozen = q.frozen;
                        int steps = q.steps > 0 ? q.steps : 0;
                        float dt = q.dt > 0f ? q.dt : (1f / 60f);
                        int done = steps > 0 ? _manager.StepPhysicsDeterministic(steps, dt) : 0;
                        return Task.FromResult(new PhysicsResult
                        {
                            frozen = _manager.PhysicsFrozen,
                            steps = done,
                            dt = dt,
                        });
                    });
                    await WriteJsonAsync(ctx.Response,
                        "{\"ok\":true,\"frozen\":" + (result.frozen ? "true" : "false") +
                        ",\"steps\":" + result.steps + ",\"dt\":" + result.dt.ToString("F5", CultureInfo.InvariantCulture) + "}");
                }
                else if (path == "/physics/mesh-audit")
                {
                    string payload = await RunOnMainThreadAsync(() =>
                    {
                        var rig = _manager?.Current?.Physics as DeskPet.Physics.CompositePhysicsRig;
                        if (rig == null) throw new PetLoadException("bad_request", "no active composite physics rig");
                        return Task.FromResult(rig.AuditWuwaSkinnedMeshPenetrationJson());
                    });
                    await WriteJsonAsync(ctx.Response, payload);
                }
                else if (path == "/anim/seek")
                {
                    SeekCmd p = ParseJsonBody<SeekCmd>(body);
                    await RunOnMainThreadAsync(() =>
                    {
                        _manager.Current?.Animation?.SeekTime(p.timeSec);
                        return Task.FromResult(true);
                    });
                    await WriteJsonAsync(ctx.Response, "{\"ok\":true}");
                }
                else if (path == "/anim/play")
                {
                    AnimPlayCmd p = ParseJsonBody<AnimPlayCmd>(body);
                    await RunOnMainThreadAsync(() =>
                    {
                        var driver = _manager.Current?.Animation as DeskPet.Animation.PlayableAnimDriver;
                        if (driver == null || string.IsNullOrWhiteSpace(p.clip))
                            throw new PetLoadException("bad_request", "clip is required");
                        driver.Play(p.clip, p.loop, 0.15f);

                        _manager.Current?.Physics?.ResetSpringState();
                        return Task.FromResult(true);
                    });
                    await WriteJsonAsync(ctx.Response, "{\"ok\":true}");
                }
                else if (path == "/expression/set")
                {
                    // v22.1: 非 GFL2 校验 preset 必须存在于当前 manifest.expression.presets（或 auto/neutral），
                    // 返回当前生效 preset 供 roster UI 高亮；GFL2 保持旧行为（未知 preset 仍静默忽略）。
                    ExpressionCmd p = ParseJsonBody<ExpressionCmd>(body);
                    string presetName = !string.IsNullOrWhiteSpace(p.preset) ? p.preset : p.name;
                    float w = body.IndexOf("\"weight\"", StringComparison.OrdinalIgnoreCase) >= 0 ? p.weight : 1f;
                    string resultJson = await RunOnMainThreadAsync(() =>
                    {
                        PetCharacterInstance cur = _manager != null ? _manager.Current : null;
                        if (cur?.Expression == null || string.IsNullOrWhiteSpace(presetName))
                            throw new PetLoadException("bad_request", "a validated expression preset is required");
                        string preset = presetName.Trim();
                        string canonical = preset;
                        if (cur.Manifest != null && !string.Equals(cur.Manifest.game, "gfl2", StringComparison.OrdinalIgnoreCase))
                        {
                            bool isAuto = string.Equals(preset, "auto", StringComparison.OrdinalIgnoreCase);
                            bool isNeutral = string.Equals(preset, "neutral", StringComparison.OrdinalIgnoreCase);
                            bool hasPreset = cur.Manifest.expression != null && cur.Manifest.expression.presets != null &&
                                             cur.Manifest.expression.presets.ContainsKey(preset);
                            if (!isAuto && !isNeutral && !hasPreset)
                                throw new PetLoadException("expression_not_found", "expression preset not found: " + preset);
                            if (hasPreset)
                            {
                                foreach (string key in cur.Manifest.expression.presets.Keys)
                                {
                                    if (string.Equals(key, preset, StringComparison.OrdinalIgnoreCase)) { canonical = key; break; }
                                }
                            }
                        }
                        cur.Expression.SetPreset(preset, w);
                        string current = cur.Expression is DeskPet.Animation.HybridExpressionDriver hyb ? (hyb.CurrentPreset ?? "") : canonical;
                        bool applied = string.Equals(current, preset, StringComparison.OrdinalIgnoreCase) ||
                                       string.Equals(current, canonical, StringComparison.OrdinalIgnoreCase);
                        var sb = new StringBuilder();
                        sb.Append("{\"ok\":true,\"applied\":").Append(applied ? "true" : "false")
                          .Append(",\"preset\":\"").Append(JsonEscape(canonical))
                          .Append("\",\"weight\":").Append(w.ToString("0.###", CultureInfo.InvariantCulture))
                          .Append(",\"expression\":\"").Append(JsonEscape(current))
                          .Append("\"}");
                        return Task.FromResult(sb.ToString());
                    });
                    await WriteJsonAsync(ctx.Response, resultJson);
                }
                else if (path == "/api/play-clip")
                {
                    // v21: 通用播片接口（QA / UI）。action=manifest action id 优先；clip=原始 clip 名。
                    // loop 省略时：action 用 action.loop，clip 默认 false；returnToIdle 默认 true（非循环播完淡回 Idle）。
                    PlayClipCmd p = ParseJsonBody<PlayClipCmd>(body);
                    string resultJson = await RunOnMainThreadAsync(() =>
                    {
                        PetCharacterInstance cur = _manager != null ? _manager.Current : null;
                        if (cur == null) throw new PetLoadException("bad_request", "no active character");
                        var driver = cur.Animation as DeskPet.Animation.PlayableAnimDriver;
                        if (driver == null) throw new PetLoadException("bad_request", "no playable animation driver for active character");

                        string resolvedActionId = "";
                        string clip;
                        bool loop;
                        // v22.4 根位移保护：needsInPlace / 高 rootDrift 的动作一律 one-shot 并淡回 Idle。
                        bool rootDriftProtected = false;
                        bool needsInPlace = false;
                        float rootDriftBodyHeights = 0f;
                        if (!string.IsNullOrWhiteSpace(p.action))
                        {
                            PetManifest.ActionEntry act = DeskPet.Animation.InteractionMotionController.FindAction(cur.Manifest, p.action);
                            if (act == null) throw new PetLoadException("action_not_found", "animation action not found: " + p.action);
                            clip = driver.ResolveClipName(act.clip);
                            if (string.IsNullOrEmpty(clip)) throw new PetLoadException("clip_not_found", "clip for action not loaded: " + act.clip);
                            resolvedActionId = string.IsNullOrEmpty(act.id) ? p.action.Trim() : act.id;
                            loop = act.loop;
                            needsInPlace = act.needsInPlace;
                            rootDriftBodyHeights = act.rootDriftBodyHeights;
                            rootDriftProtected = act.NeedsRootDriftGuard();
                        }
                        else if (!string.IsNullOrWhiteSpace(p.clip))
                        {
                            clip = driver.ResolveClipName(p.clip);
                            if (string.IsNullOrEmpty(clip)) throw new PetLoadException("clip_not_found", "clip not found: " + p.clip);
                            loop = false;
                            // 直接传 clip 名时也按同 clip 的 manifest 动作条目做根位移保护。
                            PetManifest.ActionEntry clipAct = FindRootDriftGuardAction(cur.Manifest, p.clip, clip);
                            if (clipAct != null)
                            {
                                resolvedActionId = string.IsNullOrEmpty(clipAct.id) ? "" : clipAct.id;
                                needsInPlace = clipAct.needsInPlace;
                                rootDriftBodyHeights = clipAct.rootDriftBodyHeights;
                                rootDriftProtected = true;
                                loop = clipAct.loop;
                            }
                        }
                        else
                        {
                            throw new PetLoadException("bad_request", "action or clip is required");
                        }

                        if (HasJsonField(body, "loop")) loop = ReadJsonBool(body, "loop", loop);
                        bool returnToIdle = !HasJsonField(body, "returnToIdle") || ReadJsonBool(body, "returnToIdle", true);
                        float startTimeSec = HasJsonField(body, "timeSec") && p.timeSec > 0f ? p.timeSec : -1f;
                        // 根位移保护优先于显式 loop/returnToIdle：禁止循环，并保证播完淡回 Idle。
                        if (rootDriftProtected)
                        {
                            loop = false;
                            returnToIdle = true;
                        }

                        driver.PlayEx(clip, loop, 0.18f, returnToIdle, startTimeSec);
                        cur.Physics?.ResetSpringState();

                        var sb = new StringBuilder();
                        sb.Append("{\"ok\":true,\"action\":\"").Append(JsonEscape(resolvedActionId))
                          .Append("\",\"clip\":\"").Append(JsonEscape(clip))
                          .Append("\",\"loop\":").Append(loop ? "true" : "false")
                          .Append(",\"returnToIdle\":").Append(returnToIdle ? "true" : "false")
                          .Append(",\"timeSec\":").Append(driver.CurrentTime.ToString("F4", CultureInfo.InvariantCulture))
                          .Append(",\"durationSec\":").Append(driver.CurrentClipLength.ToString("F3", CultureInfo.InvariantCulture))
                          .Append(",\"rootDriftProtected\":").Append(rootDriftProtected ? "true" : "false")
                          .Append(",\"needsInPlace\":").Append(needsInPlace ? "true" : "false")
                          .Append(",\"rootDriftBodyHeights\":").Append(rootDriftBodyHeights.ToString("0.###", CultureInfo.InvariantCulture))
                          .Append('}');
                        return Task.FromResult(sb.ToString());
                    });
                    await WriteJsonAsync(ctx.Response, resultJson);
                }
                else if (path == "/api/blink")
                {
                    // v21 QA 确定性眨眼钩子：POST {} 或 {"times":1-2,"durationSec":0.12-0.20}。
                    BlinkCmd p = string.IsNullOrWhiteSpace(body) ? new BlinkCmd() : ParseJsonBody<BlinkCmd>(body);
                    string resultJson = await RunOnMainThreadAsync(() =>
                    {
                        PetCharacterInstance cur = _manager != null ? _manager.Current : null;
                        if (cur == null) throw new PetLoadException("bad_request", "no active character");
                        var blink = cur.AutoBlink;
                        int times = Mathf.Clamp(p.times <= 0 ? 1 : p.times, 1, 2);
                        float duration = p.durationSec > 0f ? Mathf.Clamp(p.durationSec, 0.12f, 0.20f) : 0.16f;
                        bool triggered = blink != null && blink.ShapeCount > 0;
                        if (triggered) blink.ForceBlink(times, duration);
                        return Task.FromResult(
                            "{\"ok\":true,\"triggered\":" + (triggered ? "true" : "false") +
                            ",\"times\":" + times +
                            ",\"durationSec\":" + duration.ToString("F3", CultureInfo.InvariantCulture) +
                            ",\"shapeCount\":" + (blink != null ? blink.ShapeCount : 0) +
                            ",\"shapes\":\"" + JsonEscape(blink != null ? blink.ShapeNamesCsv : "") + "\"}");
                    });
                    await WriteJsonAsync(ctx.Response, resultJson);
                }
                else if (path == "/weapon/toggle")
                {
                    WeaponToggleCmd p = ParseJsonBody<WeaponToggleCmd>(body);
                    bool found = await RunOnMainThreadAsync(() =>
                    {
                        if (_manager.Current == null)
                            throw new PetLoadException("bad_request", "no active character");
                        return _manager.Current.SetAttachmentVisibleAsync(p.id, p.visible);
                    });
                    await WriteJsonAsync(ctx.Response,
                        "{\"ok\":true,\"found\":" + (found ? "true" : "false") +
                        ",\"visible\":" + (p.visible ? "true" : "false") + "}");
                }
                else if (path == "/parts/set")
                {
                    PartSetCmd p = ParseJsonBody<PartSetCmd>(body);
                    bool applied = await RunOnMainThreadAsync(() =>
                    {
                        if (_manager.Current == null)
                            throw new PetLoadException("bad_request", "no active character");
                        return Task.FromResult(_manager.Current.SetPartOption(p.group, p.option));
                    });
                    await WriteJsonAsync(ctx.Response,
                        "{\"ok\":" + (applied ? "true" : "false") +
                        ",\"group\":\"" + JsonEscape(p.group) +
                        "\",\"option\":\"" + JsonEscape(p.option) + "\"}");
                }
                else if (path == "/parts/list")
                {
                    string payload = await RunOnMainThreadAsync(() =>
                    {
                        var cur = _manager.Current;
                        if (cur == null) return Task.FromResult("{\"ok\":true,\"groups\":[]}");
                        var sb = new StringBuilder();
                        sb.Append("{\"ok\":true,\"groups\":[");
                        var groups = cur.PartGroups;
                        for (int g = 0; g < groups.Count; g++)
                        {
                            if (g > 0) sb.Append(',');
                            var grp = groups[g];
                            sb.Append("{\"id\":\"").Append(JsonEscape(grp.id))
                              .Append("\",\"label\":\"").Append(JsonEscape(grp.label))
                              .Append("\",\"active\":\"").Append(JsonEscape(cur.GetActivePartOption(grp.id)))
                              .Append("\",\"options\":[");
                            for (int o = 0; o < grp.options.Count; o++)
                            {
                                if (o > 0) sb.Append(',');
                                var opt = grp.options[o];
                                sb.Append("{\"id\":\"").Append(JsonEscape(opt.id))
                                  .Append("\",\"label\":\"").Append(JsonEscape(opt.label)).Append("\"}");
                            }
                            sb.Append("]}");
                        }
                        sb.Append("]}");
                        return Task.FromResult(sb.ToString());
                    });
                    await WriteJsonAsync(ctx.Response, payload);
                }
                else if (path == "/cloth/toggle")
                {
                    ClothToggleCmd p = ParseJsonBody<ClothToggleCmd>(body);
                    bool hasCloth = body.IndexOf("\"cloth\"", StringComparison.OrdinalIgnoreCase) >= 0;
                    bool hasOutline = body.IndexOf("\"outline\"", StringComparison.OrdinalIgnoreCase) >= 0;
                    await RunOnMainThreadAsync(() =>
                    {
                        if (hasCloth) _manager.Current?.Physics?.SetClothEnabled(p.cloth);
                        // v22.4: 走 DesktopPrefs 保持全局描边状态与持久化一致；响应仍为 {"ok":true} 兼容旧 QA。
                        if (hasOutline) DesktopPrefs.SetOutline(p.outline);
                        return Task.FromResult(true);
                    });
                    await WriteJsonAsync(ctx.Response, "{\"ok\":true}");
                }
                else
                {
                    ctx.Response.StatusCode = 404;
                    await WriteJsonAsync(ctx.Response, "{\"ok\":false,\"error\":\"Not found\",\"code\":\"not_found\"}");
                }
            }
            catch (Exception ex)
            {
                // 契约（01-ARCHITECTURE-SPEC.md §5.6）：错误统一返回 { ok:false, error, code }
                string code = (ex as PetLoadException)?.Code ?? "internal_error";
                int status = code switch
                {
                    "bad_request" => 400,
                    "manifest_invalid" => 400,
                    "no_loader" => 400,
                    "character_not_found" => 404,
                    "action_not_found" => 404,
                    "expression_not_found" => 404,
                    "clip_not_found" => 404,
                    "appearance_rejected" => 409,
                    "main_thread_timeout" => 503,
                    _ => 500,
                };

                try
                {
                    ctx.Response.StatusCode = status;
                    if (status >= 500) Debug.LogWarning($"[ControlServer] {path} failed ({code}): {ex.Message}");
                    await WriteJsonAsync(ctx.Response,
                        "{\"ok\":false,\"error\":\"" + JsonEscape(ex.Message) + "\",\"code\":\"" + JsonEscape(code) + "\"}");
                }
                catch
                {
                    // 客户端已断开连接，安全忽略响应写出异常
                }
            }
        }

        private static string JsonEscape(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            var sb = new StringBuilder(value.Length + 8);
            foreach (char c in value)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }

        private static async Task WriteJsonAsync(HttpListenerResponse resp, string json)
        {
            byte[] data = Encoding.UTF8.GetBytes(json);
            resp.ContentType = "application/json; charset=utf-8";
            resp.Headers["Cache-Control"] = "no-store";
            resp.ContentLength64 = data.Length;
            await resp.OutputStream.WriteAsync(data, 0, data.Length);
            resp.Close();
        }

        private static bool IsSafeThumbId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > 128 || id == "." || id == "..") return false;
            for (int i = 0; i < id.Length; i++)
            {
                char c = id[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '-' || c == '.';
                if (!ok) return false;
            }
            return true;
        }

        private static bool HasJsonField(string json, string name)
        {
            if (string.IsNullOrEmpty(json)) return false;
            return Regex.IsMatch(json, "\"" + Regex.Escape(name) + "\"\\s*:", RegexOptions.IgnoreCase);
        }

        private static bool ReadJsonBool(string json, string name, bool fallback)
        {
            if (string.IsNullOrEmpty(json)) return fallback;
            Match m = Regex.Match(json, "\"" + Regex.Escape(name) + "\"\\s*:\\s*(true|false)", RegexOptions.IgnoreCase);
            if (!m.Success) return fallback;
            return string.Equals(m.Groups[1].Value, "true", StringComparison.OrdinalIgnoreCase);
        }

        private static int ReadJsonInt(string json, string name, int fallback)
        {
            if (string.IsNullOrEmpty(json)) return fallback;
            Match m = Regex.Match(json, "\"" + Regex.Escape(name) + "\"\\s*:\\s*(-?\\d+)", RegexOptions.IgnoreCase);
            if (!m.Success) return fallback;
            return int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : fallback;
        }

        private static bool TryReadJsonFloat(string json, string name, out float value)
        {
            value = 0f;
            if (string.IsNullOrEmpty(json)) return false;
            Match m = Regex.Match(json, "\"" + Regex.Escape(name) + "\"\\s*:\\s*(-?(?:\\d+(?:\\.\\d*)?|\\.\\d+)(?:[eE][+-]?\\d+)?)");
            if (!m.Success) return false;
            return float.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        private static string ReadJsonString(string json, string name, string fallback)
        {
            if (string.IsNullOrEmpty(json)) return fallback;
            Match m = Regex.Match(json, "\"" + Regex.Escape(name) + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.IgnoreCase);
            if (!m.Success) return fallback;
            try { return Regex.Unescape(m.Groups[1].Value); }
            catch { return m.Groups[1].Value; }
        }

        /// <summary>v22.4: 应用 POST body 中出现的桌面体验字段；返回是否至少识别到一个字段。</summary>
        private static bool ApplyDesktopPrefFields(string body)
        {
            bool any = false;
            if (HasJsonField(body, "fpsMode"))
            {
                string error;
                if (!DesktopPrefs.TrySetFpsMode(ReadJsonString(body, "fpsMode", ""), out error))
                    throw new PetLoadException("bad_request", error);
                any = true;
            }
            if (HasJsonField(body, "outline") || HasJsonField(body, "outlineEnabled"))
            {
                bool value = HasJsonField(body, "outline")
                    ? ReadJsonBool(body, "outline", DesktopPrefs.Outline)
                    : ReadJsonBool(body, "outlineEnabled", DesktopPrefs.Outline);
                DesktopPrefs.SetOutline(value);
                any = true;
            }
            if (HasJsonField(body, "outlineWidthMultiplier") || HasJsonField(body, "widthMultiplier"))
            {
                string fieldName = HasJsonField(body, "outlineWidthMultiplier") ? "outlineWidthMultiplier" : "widthMultiplier";
                if (!TryReadJsonFloat(body, fieldName, out float mult) || float.IsNaN(mult) || float.IsInfinity(mult) || mult < 0f || mult > 2f)
                    throw new PetLoadException("bad_request", "widthMultiplier must be within 0..2");
                AppearanceOverrides.SetOutlineWidthMultiplier(mult);
                any = true;
            }
            if (HasJsonField(body, "groundShadow") || HasJsonField(body, "groundShadowEnabled"))
            {
                bool value = HasJsonField(body, "groundShadow")
                    ? ReadJsonBool(body, "groundShadow", DesktopPrefs.GroundShadow)
                    : ReadJsonBool(body, "groundShadowEnabled", DesktopPrefs.GroundShadow);
                DesktopPrefs.SetGroundShadow(value);
                any = true;
            }
            if (HasJsonField(body, "emission") || HasJsonField(body, "emissionEnabled"))
            {
                bool value = HasJsonField(body, "emission")
                    ? ReadJsonBool(body, "emission", DesktopPrefs.Emission)
                    : ReadJsonBool(body, "emissionEnabled", DesktopPrefs.Emission);
                DesktopPrefs.SetEmission(value);
                any = true;
            }
            return any;
        }

        private static PetManifest.ActionEntry FindRootDriftGuardAction(PetManifest manifest, string requestedClip, string resolvedClip)
        {
            var actions = manifest != null && manifest.animation != null ? manifest.animation.actions : null;
            if (actions == null) return null;
            for (int i = 0; i < actions.Count; i++)
            {
                PetManifest.ActionEntry a = actions[i];
                if (a == null || !a.NeedsRootDriftGuard()) continue;
                if (string.Equals(a.clip, requestedClip, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(a.clip, resolvedClip, StringComparison.OrdinalIgnoreCase))
                    return a;
            }
            return null;
        }

        private static string BuildDesktopPrefsJson()
        {
            var sb = new StringBuilder();
            sb.Append("{\"ok\":true");
            sb.Append(",\"fpsMode\":\"").Append(JsonEscape(DesktopPrefs.FpsMode)).Append('"');
            sb.Append(",\"fpsCap\":").Append(DesktopPrefs.FpsCap);
            sb.Append(",\"targetFrameRate\":").Append(Application.targetFrameRate);
            sb.Append(",\"outline\":").Append(DesktopPrefs.Outline ? "true" : "false");
            sb.Append(",\"outlineWidthMultiplier\":").Append(AppearanceOverrides.OutlineWidthMultiplier.ToString("0.#####", CultureInfo.InvariantCulture));
            sb.Append(",\"groundShadow\":").Append(DesktopPrefs.GroundShadow ? "true" : "false");
            sb.Append(",\"emission\":").Append(DesktopPrefs.Emission ? "true" : "false");
            sb.Append(",\"prefsPath\":\"").Append(JsonEscape(DesktopPrefs.FilePath)).Append("\"}");
            return sb.ToString();
        }

        private static string BuildScspWardrobeJson(PetCharacterInstance inst)
        {
            var sb = new StringBuilder(2048);
            bool isScsp = inst != null && string.Equals(inst.Manifest?.game, "scsp", StringComparison.OrdinalIgnoreCase);
            bool hasMod = inst != null && inst.HasModularParts;
            string key = inst != null ? ScspWardrobePrefs.ResolveCharacterKey(inst.Manifest) : "";
            var rec = !string.IsNullOrEmpty(key) ? ScspWardrobePrefs.GetRecord(key) : null;

            sb.Append("{\"ok\":true");
            sb.Append(",\"available\":").Append(hasMod ? "true" : "false");
            sb.Append(",\"isScsp\":").Append(isScsp ? "true" : "false");
            sb.Append(",\"characterId\":\"").Append(JsonEscape(inst?.Id ?? "")).Append('"');
            sb.Append(",\"prefsPath\":\"").Append(JsonEscape(ScspWardrobePrefs.FilePath ?? "")).Append('"');
            sb.Append(",\"activeHairId\":\"").Append(JsonEscape(inst?.ActiveModularHairId ?? "")).Append('"');

            sb.Append(",\"hairOptions\":[");
            var hairOpts = inst?.Manifest?.entry?.modularParts?.hairOptions;
            if (hairOpts != null)
            {
                for (int i = 0; i < hairOpts.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append("{\"id\":\"").Append(JsonEscape(hairOpts[i].id))
                      .Append("\",\"label\":\"").Append(JsonEscape(hairOpts[i].label))
                      .Append("\",\"active\":").Append(string.Equals(hairOpts[i].id, inst.ActiveModularHairId, StringComparison.OrdinalIgnoreCase) ? "true" : "false")
                      .Append('}');
                }
            }
            sb.Append("],\"accessories\":[");
            var accs = inst != null ? inst.GetModularAccessoryStates() : null;
            if (accs != null)
            {
                for (int i = 0; i < accs.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append("{\"id\":\"").Append(JsonEscape(accs[i].id))
                      .Append("\",\"slot\":\"").Append(JsonEscape(accs[i].slot))
                      .Append("\",\"label\":\"").Append(JsonEscape(accs[i].label))
                      .Append("\",\"visible\":").Append(accs[i].visible ? "true" : "false")
                      .Append('}');
                }
            }
            sb.Append("],\"presets\":[");
            if (rec != null && rec.presets != null)
            {
                for (int i = 0; i < rec.presets.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    var pr = rec.presets[i];
                    sb.Append("{\"id\":\"").Append(JsonEscape(pr.id))
                      .Append("\",\"name\":\"").Append(JsonEscape(pr.name))
                      .Append("\",\"hairId\":\"").Append(JsonEscape(pr.hairId))
                      .Append("\"}");
                }
            }
            sb.Append("]}");
            return sb.ToString();
        }

        [Serializable] private struct CameraCmd { public string preset; public float yawDeg; public float pitchDeg; public float distance; }
        [Serializable] private struct LoadCmd { public bool forceReload; public string id; public string dir; public string file; }
        [Serializable] private struct SeekCmd { public float timeSec; }
        [Serializable] private struct AnimPlayCmd { public string clip; public bool loop; }
        [Serializable] private struct ExpressionCmd { public string name; public string preset; public float weight; }
        [Serializable] private struct PlayClipCmd { public string action; public string clip; public bool loop; public bool returnToIdle; public float timeSec; }
        [Serializable] private struct BlinkCmd { public int times; public float durationSec; }
        // 注意：JsonUtility 不支持可空类型（bool?），这里用普通 bool + 始终生效
        [Serializable] private struct PhysicsCmd { public bool frozen; public int steps; public float dt; }
        private struct PhysicsResult { public bool frozen; public int steps; public float dt; }
        [Serializable] private struct ClothToggleCmd { public bool cloth; public bool outline; }
        [Serializable] private struct WeaponToggleCmd { public string id; public bool visible; }
        [Serializable] private struct PartSetCmd { public string group; public string option; }
        [Serializable] private struct ActivateCmd { public string id; public string characterId; public string skinId; }
        [Serializable] private struct FavoriteCmd { public string id; public string characterId; public bool favorite; }
        [Serializable] private struct PartCmd { public string group; public string option; public string groupId; public string optionId; }
        [Serializable] private struct TightsCmd { public string preset; public string characterId; public PetManifest.TightsProfile profile; }
        [Serializable] private struct ResetTightsCmd { public string characterId; }
        [Serializable] private struct ScspHairCmd { public string hairId; }
        [Serializable] private struct ScspAccCmd { public string id; public bool visible; }
        [Serializable] private struct ScspPresetCmd { public string action; public string id; public string name; }
    }
}
