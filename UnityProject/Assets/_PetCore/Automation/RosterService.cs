using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using DeskPet.Animation;
using DeskPet.Bootstrap;
using DeskPet.Loaders;
using DeskPet.Platform.Win32;
using UnityEngine;

namespace DeskPet.Automation
{
    // ------------------------------------------------------------ DTOs (public for tray + JSON)

    public sealed class RosterSkinInfo
    {
        public string id = "";
        public string label = "";
        public string category = "";
        public string thumb = "";
        public List<string> keywords = new List<string>();
        internal bool isDorm;
        internal int sortOrder;
        internal List<string> rawAliases = new List<string>();
    }

    public sealed class RosterCharacterInfo
    {
        public string id = "";
        public string name = "";
        public string englishName = "";
        public string game = "";
        public string gameName = "";
        public string thumb = "";
        public int skinCount;
        public List<string> keywords = new List<string>();
        public List<RosterSkinInfo> skins = new List<RosterSkinInfo>();
        internal List<string> rawAliases = new List<string>();
        internal int sortOrder;
    }

    public sealed class RosterGameInfo
    {
        public string id = "";
        public string name = "";
        public int characterCount;
        public int skinCount;
        public List<RosterCharacterInfo> characters = new List<RosterCharacterInfo>();
    }

    [Serializable]
    public sealed class RecentSkinRecord
    {
        public string characterId = "";
        public string skinId = "";
    }

    [Serializable]
    public sealed class UiPrefsData
    {
        public int schemaVersion = 1;
        public List<string> recentIds = new List<string>();
        public List<string> favoriteIds = new List<string>();
        public List<RecentSkinRecord> recentSkins = new List<RecentSkinRecord>();
        public bool eyeFollow = true;
    }

    /// <summary>
    /// Engine v20.1 选角数据层：把 PetCharacterManager.Catalog 按固定 7 游戏聚合成
    /// 游戏 → 角色 → 皮肤 三级结构；提供收藏/最近使用持久化与 UI 状态操作。
    /// 不触碰 GFL2 资产：只读 manifest，所有偏好写独立 UserData/ui_prefs.json。
    /// 所有公开方法仅在 Unity 主线程调用（HTTP 层经 RunOnMainThreadAsync，托盘在 Update）。
    /// </summary>
    public sealed class RosterService : IDisposable
    {
        public const int RecentLimit = 10;
        private const string PrefsFileName = "ui_prefs.json";

        private static readonly string[] GameIds =
        {
            "gfl2", "wuwa", "zzz", "endfield", "snowbreak", "scsp", "gakumas",
        };

        private static readonly string[] GameNames =
        {
            "少女前线2：追放", "鸣潮", "绝区零", "明日方舟：终末地", "尘白禁区", "闪耀色彩 SCSP", "学园偶像大师",
        };

        private readonly AppConfig _config;
        private readonly PetCharacterManager _manager;
        private readonly Win32WindowController _window;
        private readonly ProceduralLookAt _lookAt;
        private readonly string _prefsPath;

        private readonly List<RosterGameInfo> _games = new List<RosterGameInfo>();
        private readonly Dictionary<string, RosterCharacterInfo> _charById =
            new Dictionary<string, RosterCharacterInfo>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, RosterCharacterInfo> _charBySkinId =
            new Dictionary<string, RosterCharacterInfo>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, RosterSkinInfo> _skinById =
            new Dictionary<string, RosterSkinInfo>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _favoriteSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _recentSkin = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private UiPrefsData _prefs = new UiPrefsData();
        private int _catalogRevision = -1;
        private bool _baseBuilt;
        private bool _disposed;

        public RosterService(AppConfig config, PetCharacterManager manager, Win32WindowController window, ProceduralLookAt lookAt)
        {
            _config = config;
            _manager = manager;
            _window = window;
            _lookAt = lookAt;
            _prefsPath = config != null && !string.IsNullOrEmpty(config.UserDataDir)
                ? Path.Combine(config.UserDataDir, PrefsFileName)
                : Path.Combine(Application.persistentDataPath, PrefsFileName);
            LoadPrefs();
            if (_manager != null) _manager.CharacterLoaded += OnCharacterLoaded;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_manager != null) _manager.CharacterLoaded -= OnCharacterLoaded;
        }

        public void Invalidate()
        {
            _catalogRevision = -1;
            _baseBuilt = false;
        }

        public IReadOnlyList<RosterGameInfo> Games
        {
            get { EnsureBase(); return _games; }
        }

        public IReadOnlyList<string> RecentIds
        {
            get { EnsureBase(); return _prefs.recentIds; }
        }

        public IReadOnlyList<string> FavoriteIds
        {
            get { EnsureBase(); return _prefs.favoriteIds; }
        }

        public string ActiveId => _manager?.Current?.Id ?? string.Empty;

        public string ActiveCharacterId
        {
            get
            {
                EnsureBase();
                string id = ActiveId;
                if (string.IsNullOrEmpty(id)) return string.Empty;
                return _charBySkinId.TryGetValue(id, out RosterCharacterInfo ch) ? ch.id : string.Empty;
            }
        }

        public RosterCharacterInfo FindCharacter(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            EnsureBase();
            if (_charById.TryGetValue(id, out RosterCharacterInfo ch)) return ch;
            if (_charBySkinId.TryGetValue(id, out ch)) return ch;
            return null;
        }

        public RosterSkinInfo FindSkin(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            EnsureBase();
            _skinById.TryGetValue(id, out RosterSkinInfo sk);
            return sk;
        }

        public bool IsFavorite(string characterId)
        {
            return !string.IsNullOrEmpty(characterId) && _favoriteSet.Contains(characterId);
        }

        // ------------------------------------------------------------ prefs

        private void LoadPrefs()
        {
            _prefs = new UiPrefsData();
            try
            {
                if (File.Exists(_prefsPath))
                {
                    string raw = File.ReadAllText(_prefsPath, Encoding.UTF8);
                    UiPrefsData loaded = JsonUtility.FromJson<UiPrefsData>(raw);
                    if (loaded != null) _prefs = loaded;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RosterService] ui_prefs.json unreadable, starting fresh: {ex.Message}");
                _prefs = new UiPrefsData();
            }

            if (_prefs.recentIds == null) _prefs.recentIds = new List<string>();
            if (_prefs.favoriteIds == null) _prefs.favoriteIds = new List<string>();
            if (_prefs.recentSkins == null) _prefs.recentSkins = new List<RecentSkinRecord>();
            if (_lookAt != null && (_config == null || !_config.ControlPortExplicit))
                _lookAt.Enabled = _prefs.eyeFollow;
            _favoriteSet.Clear();
            foreach (string id in _prefs.favoriteIds)
                if (!string.IsNullOrEmpty(id)) _favoriteSet.Add(id);
        }

        private void SavePrefs()
        {
            try
            {
                string dir = Path.GetDirectoryName(_prefsPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string json = JsonUtility.ToJson(_prefs, true);
                string tmp = _prefsPath + ".tmp." + Guid.NewGuid().ToString("N").Substring(0, 8);
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                if (File.Exists(_prefsPath))
                {
                    try { File.Replace(tmp, _prefsPath, null); }
                    catch
                    {
                        File.Copy(tmp, _prefsPath, true);
                        try { File.Delete(tmp); } catch { }
                    }
                }
                else
                {
                    File.Move(tmp, _prefsPath);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RosterService] Failed to write {_prefsPath}: {ex.Message}");
            }
        }

        private void SanitizePrefs()
        {
            var recent = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string id in _prefs.recentIds)
            {
                if (string.IsNullOrEmpty(id)) continue;
                if (!_charById.TryGetValue(id, out RosterCharacterInfo ch))
                {
                    // 容忍旧版或手工写入的皮肤 id
                    if (!_charBySkinId.TryGetValue(id, out ch)) continue;
                }
                if (seen.Add(ch.id)) recent.Add(ch.id);
                if (recent.Count >= RecentLimit) break;
            }
            _prefs.recentIds = recent;

            var favorite = new List<string>();
            var seenFav = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string id in _prefs.favoriteIds)
            {
                if (string.IsNullOrEmpty(id)) continue;
                if (!_charById.TryGetValue(id, out RosterCharacterInfo ch))
                {
                    if (!_charBySkinId.TryGetValue(id, out ch)) continue;
                }
                if (seenFav.Add(ch.id)) favorite.Add(ch.id);
            }
            _prefs.favoriteIds = favorite;
            _favoriteSet.Clear();
            foreach (string id in favorite) _favoriteSet.Add(id);

            _recentSkin.Clear();
            var keptRecords = new List<RecentSkinRecord>();
            foreach (RecentSkinRecord rec in _prefs.recentSkins)
            {
                if (rec == null || string.IsNullOrEmpty(rec.characterId) || string.IsNullOrEmpty(rec.skinId)) continue;
                if (!_charById.TryGetValue(rec.characterId, out RosterCharacterInfo ch)) continue;
                bool found = false;
                foreach (RosterSkinInfo sk in ch.skins)
                    if (string.Equals(sk.id, rec.skinId, StringComparison.OrdinalIgnoreCase)) { found = true; break; }
                if (!found) continue;
                _recentSkin[ch.id] = rec.skinId;
                keptRecords.Add(rec);
            }
            _prefs.recentSkins = keptRecords;
            foreach (string cid in recent)
                if (!_recentSkin.ContainsKey(cid))
                {
                    RosterCharacterInfo ch = _charById[cid];
                    if (ch.skins.Count > 0) _recentSkin[cid] = ch.skins[0].id;
                }
        }

        private void OnCharacterLoaded(PetCharacterInstance instance)
        {
            if (_disposed || instance == null) return;
            try { RecordUsageBySkinId(instance.Id); }
            catch (Exception ex) { Debug.LogWarning($"[RosterService] recent update failed: {ex.Message}"); }
        }

        public void RecordUsageBySkinId(string skinId)
        {
            if (string.IsNullOrEmpty(skinId)) return;
            EnsureBase();
            if (!_charBySkinId.TryGetValue(skinId, out RosterCharacterInfo ch)) return;
            RecordUsageInternal(ch.id, skinId);
        }

        private void RecordUsageInternal(string characterId, string skinId)
        {
            if (!_charById.TryGetValue(characterId, out RosterCharacterInfo ch)) return;
            bool skinValid = false;
            foreach (RosterSkinInfo sk in ch.skins)
                if (string.Equals(sk.id, skinId, StringComparison.OrdinalIgnoreCase)) { skinValid = true; break; }
            if (!skinValid) return;

            bool sameTop = _prefs.recentIds.Count > 0 &&
                           string.Equals(_prefs.recentIds[0], characterId, StringComparison.OrdinalIgnoreCase);
            bool sameSkin = _recentSkin.TryGetValue(characterId, out string prev) &&
                            string.Equals(prev, skinId, StringComparison.OrdinalIgnoreCase);
            if (sameTop && sameSkin) return;

            _prefs.recentIds.RemoveAll(x => string.Equals(x, characterId, StringComparison.OrdinalIgnoreCase));
            _prefs.recentIds.Insert(0, characterId);
            while (_prefs.recentIds.Count > RecentLimit) _prefs.recentIds.RemoveAt(_prefs.recentIds.Count - 1);

            RecentSkinRecord rec = null;
            foreach (RecentSkinRecord r in _prefs.recentSkins)
                if (r != null && string.Equals(r.characterId, characterId, StringComparison.OrdinalIgnoreCase)) { rec = r; break; }
            if (rec == null) { rec = new RecentSkinRecord { characterId = characterId, skinId = skinId }; _prefs.recentSkins.Add(rec); }
            else rec.skinId = skinId;
            _recentSkin[characterId] = skinId;
            SavePrefs();
        }

        public void SetFavorite(string id, bool favorite)
        {
            EnsureBase();
            RosterCharacterInfo ch = null;
            if (!string.IsNullOrEmpty(id))
            {
                if (!_charById.TryGetValue(id, out ch))
                    _charBySkinId.TryGetValue(id, out ch);
            }
            if (ch == null)
                throw new PetLoadException("character_not_found", $"character '{id}' not found in roster");
            bool currently = _favoriteSet.Contains(ch.id);
            if (currently == favorite) return;
            if (favorite)
            {
                _favoriteSet.Add(ch.id);
                _prefs.favoriteIds.Add(ch.id);
            }
            else
            {
                _favoriteSet.Remove(ch.id);
                _prefs.favoriteIds.RemoveAll(x => string.Equals(x, ch.id, StringComparison.OrdinalIgnoreCase));
            }
            SavePrefs();
        }

        // ------------------------------------------------------------ activation helpers

        public bool TryResolveActivationTarget(string id, string characterId, string skinId,
            out string skinTarget, out string resolvedCharacterId)
        {
            EnsureBase();
            skinTarget = null;
            resolvedCharacterId = null;
            RosterCharacterInfo ch = null;
            RosterSkinInfo sk = null;

            if (!string.IsNullOrWhiteSpace(skinId))
            {
                if (!_skinById.TryGetValue(skinId.Trim(), out sk)) return false;
                ch = _charBySkinId[sk.id];
            }
            else if (!string.IsNullOrWhiteSpace(characterId))
            {
                if (!_charById.TryGetValue(characterId.Trim(), out ch)) return false;
            }
            else if (!string.IsNullOrWhiteSpace(id))
            {
                string key = id.Trim();
                if (_skinById.TryGetValue(key, out sk)) ch = _charBySkinId[sk.id];
                else if (_charById.TryGetValue(key, out ch)) { /* pick below */ }
                else return false;
            }
            else return false;

            if (ch == null) return false;
            if (sk == null)
            {
                string active = ActiveId;
                foreach (RosterSkinInfo candidate in ch.skins)
                    if (string.Equals(candidate.id, active, StringComparison.OrdinalIgnoreCase)) { sk = candidate; break; }
                if (sk == null && _recentSkin.TryGetValue(ch.id, out string last))
                    foreach (RosterSkinInfo candidate in ch.skins)
                        if (string.Equals(candidate.id, last, StringComparison.OrdinalIgnoreCase)) { sk = candidate; break; }
                if (sk == null && ch.skins.Count > 0) sk = ch.skins[0];
            }
            if (sk == null) return false;
            skinTarget = sk.id;
            resolvedCharacterId = ch.id;
            return true;
        }

        public string GetRecentTargetSkin(string characterId)
        {
            EnsureBase();
            if (string.IsNullOrEmpty(characterId) || !_charById.TryGetValue(characterId, out RosterCharacterInfo ch)) return "";
            string active = ActiveId;
            foreach (RosterSkinInfo sk in ch.skins)
                if (string.Equals(sk.id, active, StringComparison.OrdinalIgnoreCase)) return sk.id;
            if (_recentSkin.TryGetValue(ch.id, out string last))
                foreach (RosterSkinInfo sk in ch.skins)
                    if (string.Equals(sk.id, last, StringComparison.OrdinalIgnoreCase)) return sk.id;
            return ch.skins.Count > 0 ? ch.skins[0].id : "";
        }

        // ------------------------------------------------------------ live state

        public bool GetEyeFollow() => _lookAt != null && _lookAt.Enabled;
        public bool GetPaused() => _manager != null && _manager.IsPaused;
        public int GetWindowScale() => _window != null && _window.IsInitialized ? _window.CurrentScalePercent : 100;

        public bool GetTopMost()
        {
            if (_window != null && _window.Hwnd != IntPtr.Zero)
            {
                long ex = Win32Native.GetWindowLongPtr(_window.Hwnd, Win32Native.GWL_EXSTYLE).ToInt64();
                return (ex & (long)Win32Native.WS_EX_TOPMOST) != 0;
            }
            return _config != null && _config.alwaysOnTop;
        }

        public void SetEyeFollow(bool enabled)
        {
            if (_lookAt == null) return;
            _lookAt.Enabled = enabled;
            _prefs.eyeFollow = enabled;
            SavePrefs();
        }
        public void SetPaused(bool paused) { if (_manager != null) _manager.SetPaused(paused); }
        public void SetTopMost(bool topmost) { if (_window != null) _window.SetAlwaysOnTop(topmost, persist: false); }
        public void SetWindowScale(int percent) { if (_window != null) _window.SetScalePercent(Mathf.Clamp(percent, 45, 220), persist: false); }

        // ------------------------------------------------------------ base build

        private void EnsureBase()
        {
            if (_manager == null) return;
            if (_baseBuilt && _catalogRevision == _manager.CatalogRevision) return;
            RebuildBase();
        }

        private void RebuildBase()
        {
            _games.Clear();
            _charById.Clear();
            _charBySkinId.Clear();
            _skinById.Clear();

            var buckets = new List<RosterCharacterInfo>[GameIds.Length];
            for (int i = 0; i < GameIds.Length; i++)
            {
                buckets[i] = new List<RosterCharacterInfo>();
                _games.Add(new RosterGameInfo { id = GameIds[i], name = GameNames[i] });
            }

            IReadOnlyList<CharacterSummary> catalog = _manager.Catalog;
            if (catalog != null)
            {
                for (int i = 0; i < catalog.Count; i++)
                {
                    CharacterSummary s = catalog[i];
                    if (s == null || s.hidden) continue;
                    PetManifest manifest = PetManifest.LoadFromDir(s.directory, out string error);
                    if (manifest == null)
                    {
                        Debug.LogWarning($"[RosterService] Skip manifest {s.manifestPath}: {error}");
                        continue;
                    }
                    string dirName = Path.GetFileName((s.directory ?? "").TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    string gameId = NormalizeGame(manifest.game, manifest.id, dirName);
                    int gi = GameIndex(gameId);
                    if (gi < 0) continue;

                    string rawDisplay = (manifest.displayName ?? "").Trim();
                    if (rawDisplay.Length == 0) rawDisplay = manifest.id;

                    string charName;
                    string skinLabel;
                    if (gameId == "gfl2")
                    {
                        int dot = rawDisplay.IndexOf('·');
                        if (dot > 0 && dot + 1 < rawDisplay.Length)
                        {
                            charName = rawDisplay.Substring(0, dot).Trim();
                            skinLabel = rawDisplay.Substring(dot + 1).Trim();
                        }
                        else
                        {
                            charName = rawDisplay;
                            skinLabel = "默认造型";
                        }
                    }
                    else
                    {
                        charName = rawDisplay;
                        skinLabel = "默认造型";
                    }
                    if (charName.Length == 0) charName = manifest.id;
                    if (skinLabel.Length == 0) skinLabel = "默认造型";
                    // v22.1: 非 GFL2 真实皮肤名。优先 manifest.skinName；旧 WuWa 包从
                    // 第一个搜索别名 "角色 · 皮肤名" 解析；其余多皮肤在分组后由
                    // ResolveSkinLabels() 回退（ZZZ 别名括号 / id 连字符 / 造型 N）。
                    string skinNameExplicit = string.IsNullOrWhiteSpace(manifest.skinName) ? "" : manifest.skinName.Trim();
                    if (gameId == "gfl2")
                    {
                        int dot = rawDisplay.IndexOf('·');
                        if (dot > 0 && dot + 1 < rawDisplay.Length)
                        {
                            charName = rawDisplay.Substring(0, dot).Trim();
                            skinLabel = rawDisplay.Substring(dot + 1).Trim();
                        }
                        else
                        {
                            charName = rawDisplay;
                            skinLabel = "默认造型";
                        }
                    }
                    else
                    {
                        charName = rawDisplay;
                        if (skinNameExplicit.Length > 0) skinLabel = skinNameExplicit;
                        else if (gameId == "wuwa") skinLabel = ParseWuwaAliasSkinLabel(manifest.searchAliases, charName);
                        else skinLabel = "";
                    }
                    if (charName.Length == 0) charName = manifest.id;
                    if (gameId == "gfl2" && skinLabel.Length == 0) skinLabel = "默认造型";

                    string groupKey = gameId + "\u001f" + charName;
                    if (!_charById.TryGetValue(groupKey, out RosterCharacterInfo ch))
                    {
                        ch = new RosterCharacterInfo
                        {
                            name = charName,
                            game = gameId,
                            gameName = GameNames[gi],
                            sortOrder = s.sortOrder,
                        };
                        _charById[groupKey] = ch;
                        buckets[gi].Add(ch);
                    }

                    bool isDorm = manifest.id.IndexOf("dorm_", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                  (dirName ?? "").IndexOf("dorm_", StringComparison.OrdinalIgnoreCase) >= 0;
                    var skin = new RosterSkinInfo
                    {
                        id = manifest.id,
                        label = skinLabel,
                        category = InferSkinCategory(gameId, manifest),
                        thumb = "/api/thumb/" + Uri.EscapeDataString(manifest.id),
                        isDorm = isDorm,
                        sortOrder = s.sortOrder,
                    };
                    if (manifest.searchAliases != null)
                    {
                        foreach (string a in manifest.searchAliases)
                        {
                            if (string.IsNullOrWhiteSpace(a)) continue;
                            string at = a.Trim();
                            skin.rawAliases.Add(at);
                            if (!ch.rawAliases.Contains(at)) ch.rawAliases.Add(at);
                        }
                    }
                    ch.skins.Add(skin);
                    _skinById[skin.id] = skin;
                }
            }

            for (int gi = 0; gi < _games.Count; gi++)
            {
                RosterGameInfo game = _games[gi];
                List<RosterCharacterInfo> chars = buckets[gi];
                foreach (RosterCharacterInfo ch in chars)
                {
                    // 默认皮肤：非休息室优先，其后按 sortOrder / id；休息室常服放最后。
                    ch.skins.Sort((a, b) =>
                    {
                        int c = a.isDorm.CompareTo(b.isDorm);
                        if (c != 0) return c;
                        c = a.sortOrder.CompareTo(b.sortOrder);
                        if (c != 0) return c;
                        return string.CompareOrdinal(a.id, b.id);
                    });
                    if (ch.skins.Count == 0) continue;
                    ch.id = ch.skins[0].id;
                    ch.sortOrder = ch.skins[0].sortOrder;
                    ch.skinCount = ch.skins.Count;
                    ResolveSkinLabels(game.id, ch);
                    ch.thumb = "/api/thumb/" + Uri.EscapeDataString(ch.id);
                    ch.englishName = PickEnglishName(ch.rawAliases);
                }
                chars.Sort((a, b) =>
                {
                    int c = a.sortOrder.CompareTo(b.sortOrder);
                    if (c != 0) return c;
                    return string.CompareOrdinal(a.id, b.id);
                });
                game.characters = chars;
                game.characterCount = chars.Count;
                int sc = 0;
                foreach (RosterCharacterInfo ch in chars)
                {
                    sc += ch.skinCount;
                    ch.game = game.id;
                    ch.gameName = game.name;
                    _charById[ch.id] = ch;
                    foreach (RosterSkinInfo sk in ch.skins)
                    {
                        _charBySkinId[sk.id] = ch;
                        _skinById[sk.id] = sk;
                    }
                    BuildKeywords(ch);
                }
                game.skinCount = sc;
            }

            // groupKey 仅用于构建期分组；完成后按真实 group id 索引。
            _charById.RemoveAllByGroupKey();
            foreach (RosterGameInfo game in _games)
                foreach (RosterCharacterInfo ch in game.characters)
                    _charById[ch.id] = ch;

            SanitizePrefs();
            _catalogRevision = _manager.CatalogRevision;
            _baseBuilt = true;
        }

        private static string InferSkinCategory(string gameId, PetManifest manifest)
        {
            if (!string.Equals(gameId, "scsp", StringComparison.OrdinalIgnoreCase) || manifest == null)
                return "";
            var sb = new StringBuilder();
            if (!string.IsNullOrEmpty(manifest.skinName)) sb.Append(manifest.skinName).Append(' ');
            if (!string.IsNullOrEmpty(manifest.id)) sb.Append(manifest.id).Append(' ');
            if (manifest.entry?.modularParts?.bodyModel != null) sb.Append(manifest.entry.modularParts.bodyModel).Append(' ');
            if (manifest.searchAliases != null)
                for (int i = 0; i < manifest.searchAliases.Count; i++) sb.Append(manifest.searchAliases[i]).Append(' ');
            string text = sb.ToString();
            if (text.IndexOf("丝袜", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("黑丝", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("白丝", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("タイツ", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("バニー", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("tights", StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("bunny", StringComparison.OrdinalIgnoreCase) >= 0)
                return "tights";
            if (text.IndexOf("bridal", StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("ブライド", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("ウェディング", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("ドレス", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("婚纱", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("女仆", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("执事", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("礼服", StringComparison.Ordinal) >= 0)
                return "formal";
            if (text.IndexOf("水着", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("ミズギ", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("swim", StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("泳装", StringComparison.Ordinal) >= 0)
                return "swimsuit";
            if (text.IndexOf("私服", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("カジュアル", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("制服", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("水手服", StringComparison.Ordinal) >= 0)
                return "casual";
            if (manifest.entry?.modularParts != null && !string.IsNullOrEmpty(manifest.entry.modularParts.bodyModel) &&
                manifest.entry.modularParts.bodyModel.IndexOf("_scsp_shared", StringComparison.OrdinalIgnoreCase) >= 0)
                return "shared";
            return "stage";
        }

        private static string NormalizeGame(string raw, string id, string dirName)
        {
            string g = (raw ?? "").Trim().ToLowerInvariant();
            for (int i = 0; i < GameIds.Length; i++)
                if (g == GameIds[i]) return g;
            // 兼容旧包：game 仍为 custom 时按目录/包 ID 前缀兜底识别。
            for (int i = 0; i < GameIds.Length; i++)
            {
                string prefix = GameIds[i] + "_";
                if (HasPrefix(id, prefix) || HasPrefix(dirName, prefix)) return GameIds[i];
            }
            return "";
        }

        private static bool HasPrefix(string value, string prefix)
        {
            return !string.IsNullOrEmpty(value) && value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        private static int GameIndex(string gameId)
        {
            for (int i = 0; i < GameIds.Length; i++)
                if (string.Equals(GameIds[i], gameId, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        private static bool IsAsciiText(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            for (int i = 0; i < s.Length; i++)
                if (s[i] < 32 || s[i] > 126) return false;
            return true;
        }

        private static string PickEnglishName(List<string> aliases)
        {
            if (aliases == null) return "";
            foreach (string a in aliases)
                if (IsAsciiText(a) && a.IndexOf(' ') < 0) return a;
            foreach (string a in aliases)
                if (IsAsciiText(a)) return a;
            return "";
        }

        // ------------------------------------------------------------ v22.1 skin label resolution

        /// <summary>旧 WuWa manifest 的约定：searchAliases[0] = "角色 · 真实皮肤名"。</summary>
        private static string ParseWuwaAliasSkinLabel(List<string> aliases, string charName)
        {
            if (aliases == null) return "";
            for (int i = 0; i < aliases.Count; i++)
            {
                string a = aliases[i];
                if (string.IsNullOrWhiteSpace(a)) continue;
                int sep = a.IndexOf(" · ", StringComparison.Ordinal);
                if (sep <= 0) continue;
                string left = a.Substring(0, sep).Trim();
                string right = a.Substring(sep + 3).Trim();
                if (right.Length == 0 || right.Length > 64) continue;
                if (string.Equals(right, charName, StringComparison.OrdinalIgnoreCase)) continue;
                if (left.Length > 0 && !string.Equals(left, charName, StringComparison.OrdinalIgnoreCase)) continue;
                return right;
            }
            return "";
        }

        /// <summary>ZZZ 多皮肤别名："Ellen Joe (On Campus)" → "On Campus"。</summary>
        private static string ParseParenAliasSkinLabel(List<string> aliases, string charName)
        {
            if (aliases == null) return "";
            for (int i = 0; i < aliases.Count; i++)
            {
                string a = aliases[i];
                if (string.IsNullOrWhiteSpace(a)) continue;
                int open = a.IndexOf('(');
                if (open < 0) continue;
                int close = a.IndexOf(')', open + 1);
                if (close <= open + 1) continue;
                string inner = a.Substring(open + 1, close - open - 1).Trim();
                if (inner.Length < 2 || inner.Length > 48) continue;
                if (!IsAsciiText(inner)) continue;
                if (string.Equals(inner, charName, StringComparison.OrdinalIgnoreCase)) continue;
                return inner;
            }
            return "";
        }

        /// <summary>ZZZ 多皮肤 id："zzz_lucy-princess-on-holiday"（角色 id zzz_lucy）→ "Princess on Holiday"。</summary>
        private static string ParseSkinLabelFromId(string skinId, string charId)
        {
            if (string.IsNullOrEmpty(skinId) || string.IsNullOrEmpty(charId)) return "";
            string prefix = charId + "-";
            if (!skinId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return "";
            string slug = skinId.Substring(prefix.Length).Trim('-', '_');
            if (slug.Length < 2 || slug.Length > 48 || !IsAsciiText(slug)) return "";
            bool hasLetter = false;
            for (int i = 0; i < slug.Length; i++)
            {
                char c = slug[i];
                if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z')) { hasLetter = true; break; }
            }
            if (!hasLetter) return "";
            string[] words = slug.Split(new[] { '-', '_' }, StringSplitOptions.RemoveEmptyEntries);
            var sb = new StringBuilder();
            for (int i = 0; i < words.Length; i++)
            {
                string w = words[i];
                if (w.Length == 0) continue;
                if (sb.Length > 0) sb.Append(' ');
                if (i > 0 && IsMinorTitleWord(w)) sb.Append(w.ToLowerInvariant());
                else sb.Append(char.ToUpperInvariant(w[0])).Append(w.Length > 1 ? w.Substring(1) : "");
            }
            return sb.ToString();
        }

        private static bool IsMinorTitleWord(string word)
        {
            switch ((word ?? "").ToLowerInvariant())
            {
                case "a": case "an": case "and": case "at": case "by": case "for":
                case "from": case "in": case "of": case "on": case "the": case "to": case "with":
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// 非 GFL2 皮肤标签收尾：仅对多皮肤组做启发式补名，绝不改动 GFL2 既有 "角色·造型" 解析。
        /// 顺序：manifest.skinName（构建期已用）→ WuWa 别名（构建期已用）→ 多皮肤别名括号 / id 连字符 → 造型 N。
        /// </summary>
        private static void ResolveSkinLabels(string gameId, RosterCharacterInfo ch)
        {
            if (ch == null || ch.skins == null || ch.skins.Count == 0) return;
            if (string.Equals(gameId, "gfl2", StringComparison.OrdinalIgnoreCase)) return;
            bool multi = ch.skins.Count > 1;
            for (int i = 0; i < ch.skins.Count; i++)
            {
                RosterSkinInfo sk = ch.skins[i];
                string label = string.IsNullOrWhiteSpace(sk.label) ? "" : sk.label.Trim();
                if (label.Length == 0 && multi)
                {
                    label = ParseParenAliasSkinLabel(sk.rawAliases, ch.name);
                    if (label.Length == 0) label = ParseSkinLabelFromId(sk.id, ch.id);
                }
                if (label.Length == 0) label = multi && i > 0 ? "造型 " + (i + 1) : "默认造型";
                sk.label = label;
            }
            // 同组不允许两个完全相同的可见标签（例如两份数据都缺名）。
            var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < ch.skins.Count; i++)
            {
                RosterSkinInfo sk = ch.skins[i];
                if (seen.TryGetValue(sk.label, out int n))
                {
                    seen[sk.label] = n + 1;
                    bool generic = sk.label == "默认造型" || sk.label.StartsWith("造型 ", StringComparison.Ordinal);
                    sk.label = generic ? "造型 " + (i + 1) : sk.label + " (" + (i + 1) + ")";
                    seen[sk.label] = 1;
                }
                else
                {
                    seen[sk.label] = 1;
                }
            }
        }

        private static void BuildKeywords(RosterCharacterInfo ch)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<string>();
            AddKeyword(list, seen, ch.name);
            AddKeyword(list, seen, ch.englishName);
            AddKeyword(list, seen, ch.id);
            AddKeyword(list, seen, ch.game);
            AddKeyword(list, seen, ch.gameName);
            AddIdTokens(list, seen, ch.id);
            foreach (string a in ch.rawAliases) AddKeyword(list, seen, a);
            foreach (RosterSkinInfo sk in ch.skins)
            {
                AddKeyword(list, seen, sk.label);
                AddKeyword(list, seen, sk.id);
                AddIdTokens(list, seen, sk.id);
                foreach (string a in sk.rawAliases) AddKeyword(list, seen, a);
            }
            ch.keywords = list;

            foreach (RosterSkinInfo sk in ch.skins)
            {
                var skinSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var skinList = new List<string>();
                AddKeyword(skinList, skinSeen, ch.name);
                AddKeyword(skinList, skinSeen, ch.englishName);
                AddKeyword(skinList, skinSeen, sk.label);
                AddKeyword(skinList, skinSeen, sk.id);
                AddKeyword(skinList, skinSeen, ch.gameName);
                AddIdTokens(skinList, skinSeen, sk.id);
                foreach (string a in sk.rawAliases) AddKeyword(skinList, skinSeen, a);
                sk.keywords = skinList;
            }
        }

        private static void AddKeyword(List<string> list, HashSet<string> seen, string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            string v = value.Trim();
            if (v.Length > 80) v = v.Substring(0, 80);
            if (seen.Add(v)) list.Add(v);
        }

        private static void AddIdTokens(List<string> list, HashSet<string> seen, string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            foreach (string token in id.Split(new[] { '_', '-' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (token.Length >= 2) AddKeyword(list, seen, token);
            }
        }

        // ------------------------------------------------------------ JSON output

        public string GetSnapshotJson()
        {
            EnsureBase();
            string activeId = ActiveId;
            RosterCharacterInfo activeChar = null;
            if (!string.IsNullOrEmpty(activeId)) _charBySkinId.TryGetValue(activeId, out activeChar);
            string activeCharId = activeChar != null ? activeChar.id : "";

            var sb = new StringBuilder(131072);
            sb.Append("{\"ok\":true,\"activeId\":").Append(J(activeId));
            sb.Append(",\"activeCharacterId\":").Append(J(activeCharId));
            sb.Append(",\"recentIds\":");
            AppendStringArray(sb, _prefs.recentIds);
            sb.Append(",\"favoriteIds\":");
            AppendStringArray(sb, _prefs.favoriteIds);
            sb.Append(",\"eyeFollow\":").Append(GetEyeFollow() ? "true" : "false");
            sb.Append(",\"topMost\":").Append(GetTopMost() ? "true" : "false");
            sb.Append(",\"paused\":").Append(GetPaused() ? "true" : "false");
            sb.Append(",\"windowScale\":").Append(GetWindowScale());
            // v22.4: 桌面轻量体验偏好（desktop_prefs.json）+ 当前实际帧率（QA 读 /api/roster 即可验证）。
            sb.Append(",\"fpsMode\":").Append(J(DesktopPrefs.FpsMode));
            sb.Append(",\"fpsCap\":").Append(DesktopPrefs.FpsCap);
            sb.Append(",\"targetFrameRate\":").Append(Application.targetFrameRate);
            sb.Append(",\"outline\":").Append(DesktopPrefs.Outline ? "true" : "false");
            sb.Append(",\"outlineWidthMultiplier\":").Append(AppearanceOverrides.OutlineWidthMultiplier.ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture));
            sb.Append(",\"groundShadow\":").Append(DesktopPrefs.GroundShadow ? "true" : "false");
            sb.Append(",\"emission\":").Append(DesktopPrefs.Emission ? "true" : "false");
            sb.Append(",\"partGroups\":");
            AppendPartGroups(sb, _manager != null ? _manager.Current : null);
            sb.Append(",\"controls\":");
            AppendControls(sb, _manager != null ? _manager.Current : null, activeChar);
            sb.Append(",\"games\":[");

            int totalSkins = 0;
            int totalChars = 0;
            for (int gi = 0; gi < _games.Count; gi++)
            {
                RosterGameInfo game = _games[gi];
                if (gi > 0) sb.Append(',');
                sb.Append("{\"id\":").Append(J(game.id))
                  .Append(",\"name\":").Append(J(game.name))
                  .Append(",\"characterCount\":").Append(game.characterCount)
                  .Append(",\"skinCount\":").Append(game.skinCount)
                  .Append(",\"characters\":[");
                for (int ci = 0; ci < game.characters.Count; ci++)
                {
                    if (ci > 0) sb.Append(',');
                    RosterCharacterInfo ch = game.characters[ci];
                    bool isFav = _favoriteSet.Contains(ch.id);
                    bool isActiveChar = activeChar != null && string.Equals(ch.id, activeChar.id, StringComparison.OrdinalIgnoreCase);
                    sb.Append("{\"id\":").Append(J(ch.id));
                    sb.Append(",\"name\":").Append(J(ch.name));
                    sb.Append(",\"englishName\":").Append(J(ch.englishName));
                    sb.Append(",\"game\":").Append(J(ch.game));
                    sb.Append(",\"gameName\":").Append(J(ch.gameName));
                    sb.Append(",\"skinCount\":").Append(ch.skinCount);
                    sb.Append(",\"favorite\":").Append(isFav ? "true" : "false");
                    sb.Append(",\"active\":").Append(isActiveChar ? "true" : "false");
                    sb.Append(",\"thumb\":").Append(J(ch.thumb));
                    sb.Append(",\"keywords\":");
                    AppendStringArray(sb, ch.keywords);
                    sb.Append(",\"skins\":[");
                    for (int si = 0; si < ch.skins.Count; si++)
                    {
                        if (si > 0) sb.Append(',');
                        RosterSkinInfo sk = ch.skins[si];
                        bool isActiveSkin = string.Equals(sk.id, activeId, StringComparison.OrdinalIgnoreCase);
                        sb.Append("{\"id\":").Append(J(sk.id));
                        sb.Append(",\"label\":").Append(J(sk.label));
                        if (!string.IsNullOrEmpty(sk.category))
                            sb.Append(",\"category\":").Append(J(sk.category));
                        sb.Append(",\"active\":").Append(isActiveSkin ? "true" : "false");
                        sb.Append(",\"thumb\":").Append(J(sk.thumb));
                        sb.Append(",\"keywords\":");
                        AppendStringArray(sb, sk.keywords);
                        sb.Append('}');
                    }
                    sb.Append("]}");
                    totalChars++;
                    totalSkins += ch.skinCount;
                }
                sb.Append("]}");
            }
            sb.Append("],\"counts\":{\"games\":").Append(_games.Count)
              .Append(",\"characters\":").Append(totalChars)
              .Append(",\"skins\":").Append(totalSkins)
              .Append(",\"visible\":").Append(totalSkins)
              .Append(",\"total\":").Append(_manager != null && _manager.Catalog != null ? _manager.Catalog.Count : 0)
              .Append(",\"hidden\":").Append(CountHidden())
              .Append("}}");
            return sb.ToString();
        }

        private int CountHidden()
        {
            int hidden = 0;
            IReadOnlyList<CharacterSummary> catalog = _manager != null ? _manager.Catalog : null;
            if (catalog != null)
                for (int i = 0; i < catalog.Count; i++)
                    if (catalog[i] != null && catalog[i].hidden) hidden++;
            return hidden;
        }

        private void AppendPartGroups(StringBuilder sb, PetCharacterInstance cur)
        {
            sb.Append('[');
            if (cur != null && cur.PartGroups != null)
            {
                bool firstGroup = true;
                for (int g = 0; g < cur.PartGroups.Count; g++)
                {
                    PetManifest.PartGroupEntry grp = cur.PartGroups[g];
                    if (grp == null || string.IsNullOrEmpty(grp.id)) continue;
                    string glabel = CleanGroupLabel(grp.id, grp.label);
                    string activeOpt = cur.GetActivePartOption(grp.id);
                    if (!firstGroup) sb.Append(',');
                    firstGroup = false;
                    sb.Append("{\"id\":").Append(J(grp.id))
                      .Append(",\"label\":").Append(J(glabel))
                      .Append(",\"active\":").Append(J(activeOpt))
                      .Append(",\"options\":[");
                    if (grp.options != null)
                    {
                        bool firstOpt = true;
                        for (int o = 0; o < grp.options.Count; o++)
                        {
                            PetManifest.PartOptionEntry opt = grp.options[o];
                            if (opt == null || string.IsNullOrEmpty(opt.id)) continue;
                            bool isOptActive = string.Equals(opt.id, activeOpt, StringComparison.OrdinalIgnoreCase);
                            if (!firstOpt) sb.Append(',');
                            firstOpt = false;
                            sb.Append("{\"id\":").Append(J(opt.id))
                              .Append(",\"label\":").Append(J(CleanOptionLabel(grp.id, opt.id, opt.label)))
                              .Append(",\"active\":").Append(isOptActive ? "true" : "false")
                              .Append('}');
                        }
                    }
                    sb.Append("]}");
                }
            }
            sb.Append(']');
        }

        // ------------------------------------------------------------ v22.1 live controls metadata

        private static readonly string[] ExpressionOrder =
        {
            "neutral", "smile", "happy", "surprised", "angry", "sad", "shy", "blink", "auto",
        };

        private static int CompareExpressionPresets(string a, string b)
        {
            int ra = Array.IndexOf(ExpressionOrder, (a ?? "").ToLowerInvariant());
            int rb = Array.IndexOf(ExpressionOrder, (b ?? "").ToLowerInvariant());
            if (ra < 0) ra = ExpressionOrder.Length;
            if (rb < 0) rb = ExpressionOrder.Length;
            if (ra != rb) return ra.CompareTo(rb);
            return string.Compare(a ?? "", b ?? "", StringComparison.OrdinalIgnoreCase);
        }

        private static string ExpressionDisplayLabel(string presetName)
        {
            switch ((presetName ?? "").ToLowerInvariant())
            {
                case "neutral": return "自然";
                case "blink": return "眨眼";
                case "smile": return "微笑";
                case "happy": return "开心";
                case "sad": return "难过";
                case "angry": return "生气";
                case "surprised": return "惊讶";
                case "shy": return "害羞";
                case "auto": return "自动";
                default: return presetName ?? "";
            }
        }

        /// <summary>
        /// v22.1 控件元数据：只输出当前激活角色的动作/表情，避免 /api/roster 为全库 3000+ 动作膨胀；
        /// 非激活角色切换时 UI 沿用"切换该角色后可调整"的既有锁定态。
        /// v22.5：GFL2 也输出动作菜单（actionsEditable=true），但 expressions 仍仅非 GFL2 可编辑；
        /// GFL2 的点击分区逻辑保持在 PetInteractionController（固定 BodyClips/LowerClips），不变。
        /// 动作菜单可见性由 ActionEntry.hiddenInMenu 独立控制（IsVisibleInMenu），与 trigger 解耦：
        /// trigger:"none" 的动作仍出现在 controls.actions 并可 /api/play-clip 手动点播。
        /// </summary>
        private void AppendControls(StringBuilder sb, PetCharacterInstance cur, RosterCharacterInfo activeChar)
        {
            bool isGfl2 = activeChar != null && string.Equals(activeChar.game, "gfl2", StringComparison.OrdinalIgnoreCase);
            // 动作菜单：GFL2 与非 GFL2 均可用；表情预设：仅非 GFL2（GFL2 无 expression 可编辑契约）。
            bool actionsEditable = cur != null && activeChar != null;
            bool editable = actionsEditable && !isGfl2;
            string currentClip = cur != null && cur.Animation != null ? (cur.Animation.CurrentClip ?? "") : "";
            string currentExpr = "";
            if (cur != null && cur.Expression is HybridExpressionDriver hybrid)
                currentExpr = hybrid.CurrentPreset ?? "";

            PetManifest manifest = actionsEditable ? cur.Manifest : null;
            string currentActionId = "";
            if (manifest != null && manifest.animation != null && manifest.animation.actions != null &&
                !string.IsNullOrEmpty(currentClip))
            {
                PlayableAnimDriver playable = cur.Animation as PlayableAnimDriver;
                for (int i = 0; i < manifest.animation.actions.Count; i++)
                {
                    PetManifest.ActionEntry a = manifest.animation.actions[i];
                    if (a == null || string.IsNullOrEmpty(a.id) || string.IsNullOrEmpty(a.clip)) continue;
                    string resolved = playable != null ? (playable.ResolveClipName(a.clip) ?? a.clip) : a.clip;
                    if (string.Equals(resolved, currentClip, StringComparison.OrdinalIgnoreCase))
                    {
                        currentActionId = a.id;
                        break;
                    }
                }
            }

            sb.Append("{\"editable\":").Append(editable ? "true" : "false");
            sb.Append(",\"actionsEditable\":").Append(actionsEditable ? "true" : "false");
            sb.Append(",\"characterId\":").Append(J(activeChar != null ? activeChar.id : ""));
            sb.Append(",\"skinId\":").Append(J(cur != null ? cur.Id : ""));
            sb.Append(",\"game\":").Append(J(activeChar != null ? activeChar.game : ""));
            sb.Append(",\"currentClip\":").Append(J(currentClip));
            sb.Append(",\"currentActionId\":").Append(J(currentActionId));
            sb.Append(",\"currentExpression\":").Append(J(currentExpr));
            sb.Append(",\"defaultIdle\":").Append(J(manifest != null && manifest.animation != null ? (manifest.animation.defaultIdle ?? "") : ""));
            sb.Append(",\"actions\":[");
            bool first = true;
            if (manifest != null && manifest.animation != null && manifest.animation.actions != null)
            {
                for (int i = 0; i < manifest.animation.actions.Count; i++)
                {
                    PetManifest.ActionEntry a = manifest.animation.actions[i];
                    // v22.5 菜单可见性只看 hiddenInMenu（与 trigger 解耦）；trigger:"none" 仍可手动点播。
                    if (!InteractionMotionController.IsVisibleInMenu(a)) continue;
                    if (!first) sb.Append(',');
                    first = false;
                    bool guard = a.NeedsRootDriftGuard();
                    sb.Append("{\"id\":").Append(J(a.id))
                      .Append(",\"label\":").Append(J(string.IsNullOrWhiteSpace(a.label) ? a.id : a.label.Trim()))
                      .Append(",\"clip\":").Append(J(a.clip))
                      // v22.4: loop 输出生效值（被根位移保护强制 one-shot 时为 false），loopConfigured 保留 manifest 原值。
                      .Append(",\"loop\":").Append(a.loop && !guard ? "true" : "false")
                      .Append(",\"loopConfigured\":").Append(a.loop ? "true" : "false")
                      .Append(",\"trigger\":").Append(J(a.trigger ?? ""))
                      .Append(",\"hiddenInMenu\":").Append(a.hiddenInMenu ? "true" : "false")
                      .Append(",\"needsInPlace\":").Append(a.needsInPlace ? "true" : "false")
                      .Append(",\"rootDriftBodyHeights\":").Append(a.rootDriftBodyHeights.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture))
                      .Append(",\"rootDriftProtected\":").Append(guard ? "true" : "false")
                      .Append('}');
                }
            }
            sb.Append("],\"expressions\":[");
            first = true;
            if (editable && manifest != null && manifest.expression != null && manifest.expression.presets != null)
            {
                var names = new List<string>(manifest.expression.presets.Keys);
                names.Sort(CompareExpressionPresets);
                for (int i = 0; i < names.Count; i++)
                {
                    string name = names[i];
                    PetManifest.ExpressionPreset preset = manifest.expression.presets[name];
                    if (string.IsNullOrEmpty(name) || preset == null) continue;
                    if (!first) sb.Append(',');
                    first = false;
                    sb.Append("{\"id\":").Append(J(name))
                      .Append(",\"label\":").Append(J(ExpressionDisplayLabel(name)))
                      .Append(",\"weight\":").Append(preset.weight.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture))
                      .Append(",\"shapeCount\":").Append(preset.blendShapes != null ? preset.blendShapes.Count : 0)
                      .Append('}');
                }
            }
            sb.Append("]}");
        }
        private static string CleanGroupLabel(string groupId, string label)
        {
            if (string.Equals(groupId, "weapon", StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrEmpty(label) && label.IndexOf("武器", StringComparison.Ordinal) >= 0))
                return "武器 / 特效";
            if (string.Equals(groupId, "star_fx", StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrEmpty(label) && label.IndexOf("星痕", StringComparison.Ordinal) >= 0))
                return "背部星痕特效";
            // v22.1: 造型/服装/发型 partGroups 直接沿用 manifest 标签；仅空标签给中文兜底。
            if (string.Equals(groupId, "hair", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(groupId, "hairstyle", StringComparison.OrdinalIgnoreCase) ||
                (groupId ?? "").StartsWith("hair_", StringComparison.OrdinalIgnoreCase))
                return string.IsNullOrWhiteSpace(label) ? "发型 / 配饰" : label.Trim();
            if (string.Equals(groupId, "outfit", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(groupId, "costume", StringComparison.OrdinalIgnoreCase))
                return string.IsNullOrWhiteSpace(label) ? "服装 / 造型" : label.Trim();
            return string.IsNullOrWhiteSpace(label) ? groupId : label.Trim();
        }

        private static string CleanOptionLabel(string groupId, string optionId, string label)
        {
            string g = (groupId ?? "").ToLowerInvariant();
            string o = (optionId ?? "").ToLowerInvariant();
            if (g == "weapon" || g == "star_fx")
            {
                if (o == "hidden" || o == "hide" || o == "off") return "隐藏";
                if (o == "shown" || o == "show" || o == "on") return "显示";
            }
            if (string.IsNullOrWhiteSpace(label))
            {
                if (o == "off" || o == "hide" || o == "hidden") return "隐藏";
                if (o == "on" || o == "show" || o == "shown") return "显示";
                return optionId ?? "";
            }
            return label.Trim();
        }

        private static void AppendStringArray(StringBuilder sb, List<string> values)
        {
            sb.Append('[');
            if (values != null)
            {
                for (int i = 0; i < values.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(J(values[i]));
                }
            }
            sb.Append(']');
        }

        private static string J(string value)
        {
            if (string.IsNullOrEmpty(value)) return "\"\"";
            var sb = new StringBuilder(value.Length + 8);
            sb.Append('"');
            foreach (char c in value)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }
    }

    internal static class RosterDictionaryExtensions
    {
        // 只移除构建期 groupKey（含控制字符 U+001F）；最终 id 不含该字符。
        public static void RemoveAllByGroupKey(this Dictionary<string, RosterCharacterInfo> dict)
        {
            var keys = new List<string>();
            foreach (string key in dict.Keys)
                if (key.IndexOf('\u001f') >= 0) keys.Add(key);
            foreach (string key in keys) dict.Remove(key);
        }
    }
}
