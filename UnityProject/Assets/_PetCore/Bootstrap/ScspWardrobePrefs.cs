using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using DeskPet.Loaders;
using UnityEngine;

namespace DeskPet.Bootstrap
{
    /// <summary>
    /// v22.15 SCSP 独立模块化换装配置持久化（UserData/scsp_wardrobe_prefs.json）。
    /// 绝不触碰 UserData/config.json，采用原子写保护，支持每个 SCSP 角色独立记忆：
    ///   - 当前服装皮肤 ID / 发型选项 ID
    ///   - 模块化饰品/头饰开关状态
    ///   - partGroups 部件档位状态
    ///   - 用户自定义换装方案 Preset（一键保存与切换）
    /// </summary>
    public static class ScspWardrobePrefs
    {
        private const string PrefsFileName = "scsp_wardrobe_prefs.json";

        [Serializable]
        public sealed class AccessoryStateRecord
        {
            public string id = "";
            public string slot = "";
            public bool visible;
        }

        [Serializable]
        public sealed class PartGroupStateRecord
        {
            public string groupId = "";
            public string optionId = "";
        }

        [Serializable]
        public sealed class WardrobePresetRecord
        {
            public string id = "";
            public string name = "";
            public string skinId = "";
            public string hairId = "";
            public List<AccessoryStateRecord> accessories = new List<AccessoryStateRecord>();
            public List<PartGroupStateRecord> partGroups = new List<PartGroupStateRecord>();
        }

        [Serializable]
        public sealed class CharacterWardrobeRecord
        {
            public string characterKey = "";
            public string activeSkinId = "";
            public string hairId = "";
            public List<AccessoryStateRecord> accessories = new List<AccessoryStateRecord>();
            public List<PartGroupStateRecord> partGroups = new List<PartGroupStateRecord>();
            public List<WardrobePresetRecord> presets = new List<WardrobePresetRecord>();
        }

        [Serializable]
        public sealed class PrefsDocument
        {
            public int schemaVersion = 1;
            public List<CharacterWardrobeRecord> characters = new List<CharacterWardrobeRecord>();
        }

        private static string _filePath = "";
        private static PrefsDocument _doc = new PrefsDocument();

        public static string FilePath => _filePath;
        public static bool IsInitialized => !string.IsNullOrEmpty(_filePath);

        public static void Initialize(AppConfig config)
        {
            string dir = config != null && !string.IsNullOrEmpty(config.UserDataDir)
                ? config.UserDataDir
                : Application.persistentDataPath;
            _filePath = Path.Combine(dir, PrefsFileName);
            Load();
        }

        public static void Load()
        {
            _doc = new PrefsDocument();
            if (string.IsNullOrEmpty(_filePath) || !File.Exists(_filePath)) return;
            try
            {
                string raw = File.ReadAllText(_filePath, Encoding.UTF8);
                PrefsDocument loaded = JsonUtility.FromJson<PrefsDocument>(raw);
                if (loaded != null) _doc = loaded;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ScspWardrobePrefs] unreadable {_filePath}, starting fresh: {ex.Message}");
                _doc = new PrefsDocument();
            }
            if (_doc.characters == null) _doc.characters = new List<CharacterWardrobeRecord>();
            for (int i = 0; i < _doc.characters.Count; i++)
                EnsureRecordLists(_doc.characters[i]);
        }

        public static void Save()
        {
            if (string.IsNullOrEmpty(_filePath)) return;
            try
            {
                string dir = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string json = JsonUtility.ToJson(_doc, true);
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
                Debug.LogWarning($"[ScspWardrobePrefs] failed to write {_filePath}: {ex.Message}");
            }
        }

        public static string ResolveCharacterKey(PetManifest manifest)
        {
            if (manifest == null) return "";
            if (!string.IsNullOrWhiteSpace(manifest.id))
                return manifest.id.Trim();
            return "";
        }

        public static CharacterWardrobeRecord GetRecord(string characterKey)
        {
            if (string.IsNullOrWhiteSpace(characterKey) || _doc.characters == null) return null;
            for (int i = 0; i < _doc.characters.Count; i++)
            {
                CharacterWardrobeRecord r = _doc.characters[i];
                if (r != null && string.Equals(r.characterKey, characterKey, StringComparison.OrdinalIgnoreCase))
                {
                    EnsureRecordLists(r);
                    return r;
                }
            }
            return null;
        }

        public static CharacterWardrobeRecord GetOrCreateRecord(string characterKey)
        {
            CharacterWardrobeRecord existing = GetRecord(characterKey);
            if (existing != null) return existing;
            var rec = new CharacterWardrobeRecord { characterKey = characterKey };
            EnsureRecordLists(rec);
            _doc.characters.Add(rec);
            return rec;
        }

        public static void SetHair(string characterKey, string skinId, string hairId)
        {
            if (string.IsNullOrWhiteSpace(characterKey)) return;
            CharacterWardrobeRecord rec = GetOrCreateRecord(characterKey);
            rec.activeSkinId = skinId ?? "";
            rec.hairId = hairId ?? "";
            Save();
        }

        public static void SetAccessory(string characterKey, string skinId, string accId, string slot, bool visible)
        {
            if (string.IsNullOrWhiteSpace(characterKey) || string.IsNullOrWhiteSpace(accId)) return;
            CharacterWardrobeRecord rec = GetOrCreateRecord(characterKey);
            rec.activeSkinId = skinId ?? "";
            AccessoryStateRecord found = null;
            for (int i = 0; i < rec.accessories.Count; i++)
            {
                if (string.Equals(rec.accessories[i].id, accId, StringComparison.OrdinalIgnoreCase))
                {
                    found = rec.accessories[i];
                    break;
                }
            }
            if (found == null)
            {
                rec.accessories.Add(new AccessoryStateRecord { id = accId, slot = slot ?? "", visible = visible });
            }
            else
            {
                found.slot = string.IsNullOrEmpty(slot) ? found.slot : slot;
                found.visible = visible;
            }
            Save();
        }

        public static void SetPartGroup(string characterKey, string skinId, string groupId, string optionId)
        {
            if (string.IsNullOrWhiteSpace(characterKey) || string.IsNullOrWhiteSpace(groupId)) return;
            CharacterWardrobeRecord rec = GetOrCreateRecord(characterKey);
            rec.activeSkinId = skinId ?? "";
            PartGroupStateRecord found = null;
            for (int i = 0; i < rec.partGroups.Count; i++)
            {
                if (string.Equals(rec.partGroups[i].groupId, groupId, StringComparison.OrdinalIgnoreCase))
                {
                    found = rec.partGroups[i];
                    break;
                }
            }
            if (found == null)
                rec.partGroups.Add(new PartGroupStateRecord { groupId = groupId, optionId = optionId ?? "" });
            else
                found.optionId = optionId ?? "";
            Save();
        }

        public static WardrobePresetRecord SavePreset(PetCharacterInstance inst, string presetName)
        {
            if (inst == null || inst.Manifest == null) return null;
            string key = ResolveCharacterKey(inst.Manifest);
            if (string.IsNullOrWhiteSpace(key)) return null;
            string cleanName = string.IsNullOrWhiteSpace(presetName) ? "自定义搭配" : presetName.Trim();
            if (cleanName.Length > 40) cleanName = cleanName.Substring(0, 40);

            CharacterWardrobeRecord rec = GetOrCreateRecord(key);
            var preset = new WardrobePresetRecord
            {
                id = "preset_" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff"),
                name = cleanName,
                skinId = inst.Id ?? "",
                hairId = inst.ActiveModularHairId ?? "",
            };
            var accSnap = inst.GetModularAccessoryStates();
            if (accSnap != null)
            {
                for (int i = 0; i < accSnap.Count; i++)
                    preset.accessories.Add(new AccessoryStateRecord { id = accSnap[i].id, slot = accSnap[i].slot, visible = accSnap[i].visible });
            }
            if (inst.PartGroups != null)
            {
                for (int i = 0; i < inst.PartGroups.Count; i++)
                {
                    string gid = inst.PartGroups[i].id;
                    if (!string.IsNullOrEmpty(gid))
                        preset.partGroups.Add(new PartGroupStateRecord { groupId = gid, optionId = inst.GetActivePartOption(gid) });
                }
            }
            rec.presets.Add(preset);
            Save();
            return preset;
        }

        public static bool DeletePreset(string characterKey, string presetId)
        {
            CharacterWardrobeRecord rec = GetRecord(characterKey);
            if (rec == null || string.IsNullOrWhiteSpace(presetId)) return false;
            int removed = rec.presets.RemoveAll(p => p != null && string.Equals(p.id, presetId, StringComparison.OrdinalIgnoreCase));
            if (removed > 0) Save();
            return removed > 0;
        }

        private static void EnsureRecordLists(CharacterWardrobeRecord r)
        {
            if (r == null) return;
            if (r.accessories == null) r.accessories = new List<AccessoryStateRecord>();
            if (r.partGroups == null) r.partGroups = new List<PartGroupStateRecord>();
            if (r.presets == null) r.presets = new List<WardrobePresetRecord>();
        }
    }
}
