using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using DeskPet.Loaders;
using DeskPet.Rendering;
using UnityEngine;
using TightsProfile = DeskPet.Loaders.PetManifest.TightsProfile;

namespace DeskPet.Bootstrap
{
    [Serializable]
    public sealed class AppearanceOutlineData
    {
        public bool enabled = true;
        public float widthMultiplier = 1f;
    }

    [Serializable]
    public sealed class AppearanceCharacterOverride
    {
        public string characterId = "";
        public PetManifest.TightsProfile tightsProfile = new PetManifest.TightsProfile();
    }

    [Serializable]
    public sealed class AppearanceOverridesData
    {
        public int schemaVersion = 1;
        public AppearanceOutlineData outline = new AppearanceOutlineData();
        public List<AppearanceCharacterOverride> characters = new List<AppearanceCharacterOverride>();
    }

    /// <summary>
    /// v22.8 Phase 1A-Tuner: user appearance overrides in the independent
    /// UserData/appearance_overrides.json file (never config.json / manifests).
    /// Holds the global outline switch + width multiplier and per-character ZZZ tights overrides.
    /// All setters run on the Unity main thread; transient slider updates are debounced by Tick().
    /// </summary>
    public static class AppearanceOverrides
    {
        public const string FileName = "appearance_overrides.json";
        public const int SchemaVersion = 1;

        private static AppearanceOverridesData _data = new AppearanceOverridesData();
        private static readonly Dictionary<string, AppearanceCharacterOverride> _byChar =
            new Dictionary<string, AppearanceCharacterOverride>(StringComparer.OrdinalIgnoreCase);
        private static string _filePath = "";
        private static bool _initialized;
        private static PetCharacterInstance _current;
        private static bool _dirty;
        private static float _saveDueAt;
        private static float _dirtyBeganAt;

        public static bool IsInitialized => _initialized;
        public static string FilePath => _filePath;
        public static bool OutlineEnabled => _data.outline.enabled;
        public static float OutlineWidthMultiplier => _data.outline.widthMultiplier;
        public static int CharacterOverrideCount => _data.characters != null ? _data.characters.Count : 0;

        /// <summary>Called once from PetAppBootstrap.Awake, after DesktopPrefs.Initialize.</summary>
        public static void Initialize(AppConfig config)
        {
            string dir = config != null && !string.IsNullOrEmpty(config.UserDataDir)
                ? config.UserDataDir
                : Application.persistentDataPath;
            _filePath = Path.Combine(dir, FileName);
            _data = new AppearanceOverridesData();
            _byChar.Clear();
            _dirty = false;
            _saveDueAt = 0f;
            _dirtyBeganAt = 0f;

            bool loadedFile = false;
            try
            {
                if (File.Exists(_filePath))
                {
                    string raw = File.ReadAllText(_filePath, Encoding.UTF8);
                    AppearanceOverridesData loaded = JsonUtility.FromJson<AppearanceOverridesData>(raw);
                    if (loaded != null && loaded.schemaVersion == SchemaVersion)
                    {
                        _data.outline = loaded.outline ?? new AppearanceOutlineData();
                        _data.outline.widthMultiplier = OutlineTuner.ClampMultiplier(_data.outline.widthMultiplier);
                        if (loaded.characters != null)
                        {
                            for (int i = 0; i < loaded.characters.Count; i++)
                            {
                                AppearanceCharacterOverride entry = loaded.characters[i];
                                if (entry == null || string.IsNullOrWhiteSpace(entry.characterId) || entry.tightsProfile == null) continue;
                                string cid = entry.characterId.Trim();
                                if (_byChar.ContainsKey(cid)) continue;
                                var clean = new AppearanceCharacterOverride
                                {
                                    characterId = cid,
                                    tightsProfile = TightsTuner.SanitizeStoredProfile(entry.tightsProfile),
                                };
                                _byChar[cid] = clean;
                                _data.characters.Add(clean);
                            }
                        }
                        loadedFile = true;
                    }
                    else
                    {
                        Debug.LogWarning("[Appearance] appearance_overrides.json has unsupported schemaVersion; using defaults");
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[Appearance] failed to read appearance_overrides.json, using defaults: " + ex.Message);
                _data = new AppearanceOverridesData();
                _byChar.Clear();
                loadedFile = false;
            }

            if (!loadedFile)
            {
                // First run (or unreadable file): honour the legacy desktop_prefs outline choice.
                _data.outline.enabled = DesktopPrefs.Outline;
                _data.outline.widthMultiplier = 1f;
            }
            else
            {
                // appearance_overrides.json is the primary source; mirror legacy outline for tray/telemetry.
                DesktopPrefs.SyncOutlineFromAppearance(_data.outline.enabled);
            }

            // If a corrupt file was present, keep defaults without destroying it until the next explicit save.
            OutlineRenderFeature.GlobalOutlineEnabled = _data.outline.enabled;
            _initialized = true;
            Debug.Log("[Appearance] loaded " + _filePath + ": outline=" + _data.outline.enabled +
                      " widthMultiplier=" + _data.outline.widthMultiplier.ToString("0.###", CultureInfo.InvariantCulture) +
                      " characterOverrides=" + _data.characters.Count + " fromFile=" + loadedFile);
        }

        // ------------------------------------------------------------ runtime apply

        /// <summary>
        /// Reapply the global outline state and this character's tights override to all bound materials.
        /// Called by MaterialBinder after binding / part-material-state changes.
        /// </summary>
        public static void ApplyToInstance(PetCharacterInstance instance)
        {
            if (instance == null || instance.IsDisposed || instance.Root == null) return;
            _current = instance;
            OutlineTuner.ApplyToInstance(instance, _data.outline.enabled, _data.outline.widthMultiplier);
            ApplyTightsToInstance(instance);
        }

        private static void ApplyOutlineToCurrent()
        {
            PetCharacterInstance inst = _current;
            if (inst == null || inst.IsDisposed || inst.Root == null) return;
            OutlineTuner.ApplyToInstance(inst, _data.outline.enabled, _data.outline.widthMultiplier);
        }

        private static void ApplyTightsToInstance(PetCharacterInstance instance)
        {
            if (instance == null || instance.IsDisposed || instance.Root == null) return;
            List<TightsTuner.TightsTarget> targets = TightsTuner.FindTargets(instance);
            if (targets.Count == 0) return;
            for (int i = 0; i < targets.Count; i++)
            {
                TightsProfile p = ResolveEffectiveProfile(instance.Id, targets[i].baseline);
                TightsTuner.ApplyProfile(targets[i].material, p);
            }
        }

        private static TightsProfile ResolveEffectiveProfile(string characterId, TightsProfile baseline)
        {
            if (!string.IsNullOrEmpty(characterId) && _byChar.TryGetValue(characterId, out AppearanceCharacterOverride entry) && entry.tightsProfile != null)
                return TightsTuner.SanitizeProfile(entry.tightsProfile, baseline, true);
            return TightsTuner.CloneProfile(baseline);
        }

        // ------------------------------------------------------------ setters

        public static void SetOutlineEnabled(bool enabled, bool saveNow = true)
        {
            bool changed = _data.outline.enabled != enabled;
            _data.outline.enabled = enabled;
            OutlineRenderFeature.GlobalOutlineEnabled = enabled;
            DesktopPrefs.SyncOutlineFromAppearance(enabled);
            ApplyOutlineToCurrent();
            if (saveNow) Save(); else MarkDirty();
            Debug.Log("[Appearance] outline enabled=" + enabled + " widthMultiplier=" +
                      _data.outline.widthMultiplier.ToString("0.###", CultureInfo.InvariantCulture) +
                      " changed=" + changed);
        }

        public static void SetOutlineWidthMultiplier(float widthMultiplier, bool saveNow = true)
        {
            float mult = OutlineTuner.ClampMultiplier(widthMultiplier);
            bool changed = Math.Abs(_data.outline.widthMultiplier - mult) > 0.00005f;
            _data.outline.widthMultiplier = mult;
            ApplyOutlineToCurrent();
            if (saveNow) Save(); else MarkDirty();
            Debug.Log("[Appearance] outline widthMultiplier=" + mult.ToString("0.###", CultureInfo.InvariantCulture) +
                      " enabled=" + _data.outline.enabled + " changed=" + changed);
        }

        public static bool TrySetTightsProfile(PetCharacterInstance instance, TightsProfile candidate, bool saveNow, out string error)
        {
            error = "";
            if (instance == null || instance.IsDisposed)
            {
                error = "当前没有展示角色";
                return false;
            }
            List<TightsTuner.TightsTarget> targets = TightsTuner.FindTargets(instance);
            if (targets.Count == 0)
            {
                error = "当前角色无丝袜材质";
                return false;
            }
            if (candidate == null)
            {
                error = "tightsProfile is required";
                return false;
            }

            TightsProfile baseline = targets[0].baseline;
            TightsProfile clean = TightsTuner.SanitizeProfile(candidate, baseline, true);
            UpsertCharacterOverride(instance.Id, clean);
            ApplyTightsToInstance(instance);
            if (saveNow) Save(); else MarkDirty();
            Debug.Log("[Appearance] tights live character=" + instance.Id +
                      " transmit=" + clean.transmitStrength.ToString("0.###", CultureInfo.InvariantCulture) +
                      " transmitColor=" + F(clean.transmitColor[0]) + "/" + F(clean.transmitColor[1]) + "/" + F(clean.transmitColor[2]) +
                      " edge=" + clean.edgeStrength.ToString("0.###", CultureInfo.InvariantCulture) +
                      " basePreserve=" + clean.basePreserve.ToString("0.###", CultureInfo.InvariantCulture) +
                      " saveNow=" + saveNow);
            return true;
        }

        public static bool TryApplyTightsPreset(PetCharacterInstance instance, string presetId, bool saveNow, out string error)
        {
            error = "";
            if (instance == null || instance.IsDisposed)
            {
                error = "当前没有展示角色";
                return false;
            }
            List<TightsTuner.TightsTarget> targets = TightsTuner.FindTargets(instance);
            if (targets.Count == 0)
            {
                error = "当前角色无丝袜材质";
                return false;
            }
            if (!TightsTuner.IsValidPresetId(presetId))
            {
                error = "unknown tights preset: " + (presetId ?? "");
                return false;
            }

            string id = presetId.Trim().ToLowerInvariant();
            if (id == "manifest")
            {
                RemoveCharacterOverride(instance.Id);
                ApplyTightsToInstance(instance);
                if (saveNow) Save(); else MarkDirty();
                Debug.Log("[Appearance] tights preset=manifest character=" + instance.Id + " overrideCleared=true");
                return true;
            }

            TightsProfile preset = TightsTuner.BuildPreset(id, targets[0].baseline);
            if (preset == null)
            {
                error = "unknown tights preset: " + presetId;
                return false;
            }
            UpsertCharacterOverride(instance.Id, preset);
            ApplyTightsToInstance(instance);
            if (saveNow) Save(); else MarkDirty();
            Debug.Log("[Appearance] tights preset=" + id + " character=" + instance.Id +
                      " transmit=" + F(preset.transmitStrength) + " transmitColor=" + F(preset.transmitColor[0]) + "/" + F(preset.transmitColor[1]) + "/" + F(preset.transmitColor[2]) +
                      " edge=" + F(preset.edgeStrength) + " basePreserve=" + F(preset.basePreserve));
            return true;
        }

        public static bool TryResetTights(PetCharacterInstance instance, string requestedCharacterId, out string error)
        {
            error = "";
            if (instance == null || instance.IsDisposed)
            {
                error = "当前没有展示角色";
                return false;
            }
            if (!string.IsNullOrEmpty(requestedCharacterId) &&
                !string.Equals(requestedCharacterId, instance.Id, StringComparison.OrdinalIgnoreCase))
            {
                error = "characterId does not match active character";
                return false;
            }
            RemoveCharacterOverride(instance.Id);
            ApplyTightsToInstance(instance);
            Save();
            Debug.Log("[Appearance] tights reset character=" + instance.Id + " overrideRemoved=true");
            return true;
        }

        private static void UpsertCharacterOverride(string characterId, TightsProfile profile)
        {
            if (string.IsNullOrWhiteSpace(characterId)) return;
            if (_byChar.TryGetValue(characterId, out AppearanceCharacterOverride existing))
            {
                existing.tightsProfile = profile;
                return;
            }
            var entry = new AppearanceCharacterOverride { characterId = characterId, tightsProfile = profile };
            _byChar[characterId] = entry;
            _data.characters.Add(entry);
        }

        private static void RemoveCharacterOverride(string characterId)
        {
            if (string.IsNullOrWhiteSpace(characterId)) return;
            if (_byChar.TryGetValue(characterId, out AppearanceCharacterOverride existing))
            {
                _byChar.Remove(characterId);
                _data.characters.Remove(existing);
            }
        }

        // ------------------------------------------------------------ persistence

        private static void MarkDirty()
        {
            float now = Time.unscaledTime;
            _dirty = true;
            if (_dirtyBeganAt <= 0f) _dirtyBeganAt = now;
            _saveDueAt = now + 0.25f;
        }

        /// <summary>Called from ControlServer.Update on the main thread: debounced save for slider drags.</summary>
        public static void Tick()
        {
            if (!_dirty) return;
            float now = Time.unscaledTime;
            if (now >= _saveDueAt || now >= _dirtyBeganAt + 1.0f) Save();
        }

        public static void FlushPendingSave()
        {
            if (_dirty) Save();
        }

        public static void Save()
        {
            if (string.IsNullOrEmpty(_filePath)) return;
            try
            {
                string dir = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                _data.schemaVersion = SchemaVersion;
                _data.outline.widthMultiplier = OutlineTuner.ClampMultiplier(_data.outline.widthMultiplier);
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
                _dirty = false;
                _saveDueAt = 0f;
                _dirtyBeganAt = 0f;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[Appearance] save failed: " + ex.Message);
            }
        }

        // ------------------------------------------------------------ snapshot

        public static string BuildSnapshotJson(PetCharacterInstance instance)
        {
            var sb = new StringBuilder(4096);
            sb.Append("{\"ok\":true,\"schemaVersion\":").Append(SchemaVersion);
            sb.Append(",\"outline\":{\"enabled\":").Append(_data.outline.enabled ? "true" : "false");
            sb.Append(",\"widthMultiplier\":").Append(F(_data.outline.widthMultiplier));
            sb.Append(",\"runtime\":");
            OutlineTuner.AppendRuntimeJson(sb, _data.outline.enabled, _data.outline.widthMultiplier);
            sb.Append('}');
            sb.Append(",\"activeCharacterId\":\"").Append(Escape(instance != null ? instance.Id : "")).Append('"');
            string display = instance != null && instance.Manifest != null ? instance.Manifest.displayName : "";
            if (string.IsNullOrEmpty(display) && instance != null) display = instance.Id;
            sb.Append(",\"activeCharacterName\":\"").Append(Escape(display ?? "")).Append('"');
            sb.Append(",\"storageFile\":\"").Append(Escape(FileName)).Append('"');
            sb.Append(",\"fileExists\":").Append(File.Exists(_filePath) ? "true" : "false");

            List<TightsTuner.TightsTarget> targets = instance != null ? TightsTuner.FindTargets(instance) : new List<TightsTuner.TightsTarget>();
            bool available = targets.Count > 0;
            TightsProfile baseline = available ? targets[0].baseline : null;
            TightsProfile effective = available ? ResolveEffectiveProfile(instance.Id, baseline) : null;
            bool hasOverride = available && _byChar.TryGetValue(instance.Id, out AppearanceCharacterOverride currentOv) && currentOv.tightsProfile != null;
            string selected = available ? TightsTuner.IdentifyPreset(effective, baseline) : "none";

            sb.Append(",\"tights\":{\"available\":").Append(available ? "true" : "false");
            sb.Append(",\"materialName\":\"").Append(Escape(available ? targets[0].materialName : "")).Append('"');
            sb.Append(",\"materialCount\":").Append(targets.Count);
            sb.Append(",\"hasOverride\":").Append(hasOverride ? "true" : "false");
            sb.Append(",\"selectedPresetId\":\"").Append(selected).Append('"');
            sb.Append(",\"baseline\":");
            if (baseline != null) TightsTuner.AppendProfileJson(sb, baseline); else sb.Append("null");
            sb.Append(",\"effective\":");
            if (effective != null) TightsTuner.AppendProfileJson(sb, effective); else sb.Append("null");
            sb.Append(",\"presets\":[");
            for (int i = 0; i < TightsTuner.Presets.Length; i++)
            {
                TightsTuner.PresetEntry pe = TightsTuner.Presets[i];
                if (i > 0) sb.Append(',');
                sb.Append("{\"id\":\"").Append(pe.id).Append("\",\"label\":\"").Append(Escape(pe.label))
                  .Append("\",\"tag\":\"").Append(Escape(pe.tag)).Append("\",\"recommended\":")
                  .Append(pe.recommended ? "true" : "false").Append(",\"profile\":");
                if (available && baseline != null) TightsTuner.AppendProfileJson(sb, TightsTuner.BuildPreset(pe.id, baseline));
                else sb.Append("null");
                sb.Append('}');
            }
            sb.Append("],\"palette\":[");
            for (int i = 0; i < TightsTuner.Palette.Length; i++)
            {
                TightsTuner.PaletteEntry pe = TightsTuner.Palette[i];
                if (i > 0) sb.Append(',');
                sb.Append("{\"id\":\"").Append(pe.id).Append("\",\"label\":\"").Append(Escape(pe.label)).Append("\",\"color\":[")
                  .Append(F(pe.color[0])).Append(',').Append(F(pe.color[1])).Append(',').Append(F(pe.color[2])).Append("]}");
            }
            sb.Append("]}}");
            return sb.ToString();
        }

        private static string F(float value)
        {
            if (float.IsNaN(value) || float.IsInfinity(value)) value = 0f;
            return value.ToString("0.#####", CultureInfo.InvariantCulture);
        }

        private static string Escape(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            var sb = new StringBuilder(value.Length + 8);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }
    }
}
