using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

namespace DeskPet.Loaders
{
    /// <summary>
    /// pet.manifest.json 数据契约（依据 01-ARCHITECTURE-SPEC.md §4）。
    /// <para>
    /// JsonUtility 不支持字典，而契约中的 rendering.materialOverrides / rendering.textureSlots /
    /// expression.presets 均为开放键值表，因此这里内置一个零依赖的最小 JSON 读取器，
    /// 保证"新增角色只需替换数据文件、无需重编 EXE"这条红线不被破坏。
    /// </para>
    /// 契约文件：Tools/asset-compiler/schema/pet_manifest.schema.json
    /// </summary>
    [Serializable]
    public sealed class PetManifest
    {
        public const string CurrentSchemaVersion = "1.0";
        public const string ManifestFileName = "pet.manifest.json";

        public string schemaVersion = CurrentSchemaVersion;
        public string id = "";
        public string displayName = "";
        /// <summary>可选搜索别名：保留被清洗掉的英文/日文原显示名，供选角 UI 搜索（不影响加载）。</summary>
        public List<string> searchAliases = new List<string>();
        /// <summary>
        /// v22.1 可选：真实服装/造型名（非 GFL2 多皮肤 Roster UI 显示用；例如 "Peppermint"）。
        /// 留空时 RosterService 回退到旧解析（GFL2 displayName "角色·造型"、WuWa 别名 "角色 · 造型"、
        /// 多皮肤 id/别名启发式）；未知键 "skinLabel" / "label" 也作为兼容别名读取。
        /// </summary>
        public string skinName = "";
        public string game = "custom";
        public string loader = "gltf";
        public bool hidden = false;
        public int sortOrder = 0;

        public EntrySection entry = new EntrySection();
        public TransformSection transform = new TransformSection();
        public CameraSection camera = new CameraSection();
        public RenderingSection rendering = new RenderingSection();
        public AnimationSection animation = new AnimationSection();
        public ExpressionSection expression = new ExpressionSection();
        public PhysicsSection physics = new PhysicsSection();
        /// <summary>v21 顶层显式眨眼 BlendShape/morph 名（精确名，最高优先级；空=自动检测回退）。仅非 GFL2 消费。</summary>
        public List<string> blinkBlendShapes = new List<string>();

        /// <summary>加载来源目录（运行时填充，不参与契约序列化）。</summary>
        [NonSerialized] public string SourceDir = "";

        /// <summary>加载来源文件绝对路径（运行时填充）。</summary>
        [NonSerialized] public string SourcePath = "";

        private static readonly Regex IdPattern = new Regex("^[A-Za-z0-9][A-Za-z0-9_.-]*$", RegexOptions.CultureInvariant);

        private static readonly HashSet<string> ValidLoaders =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "gltf", "vrm", "bundle", "mmd" };

        private static readonly HashSet<string> KnownGames =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "wuwa", "snowbreak", "gfl2", "zzz", "endfield", "scsp", "gakumas", "vrm", "vrchat", "mmd", "custom" };

        private static readonly HashSet<string> ValidExpressionDrivers =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "blendshape", "bone", "hybrid", "vrm", "mmd" };

        // ---------------------------------------------------------------- sections

        [Serializable]
        public sealed class EntrySection
        {
            public string model = "model.glb";
            public List<string> animBundles = new List<string>();
            public List<AttachmentEntry> attachments = new List<AttachmentEntry>();
            public string texturesDir = "textures/";
            public ModularPartsSection modularParts = null;
            public string bundleFile = "";
            public string prefabAssetPath = "";
        }

        [Serializable]
        public sealed class ModularPartsSection
        {
            public string bodyModel = "";
            public string headModel = "";
            public string hairModel = "";
            public string headAttachBone = "Head";
            public string hairAttachBone = "HAIR";
            public Dictionary<string, float> bodyMorphs = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
            public List<ModularHairOption> hairOptions = new List<ModularHairOption>();
            public List<ModularAccessoryEntry> accessories = new List<ModularAccessoryEntry>();

            public bool HasAnyPart =>
                !string.IsNullOrWhiteSpace(bodyModel) ||
                !string.IsNullOrWhiteSpace(headModel) ||
                !string.IsNullOrWhiteSpace(hairModel) ||
                (hairOptions != null && hairOptions.Count > 0) ||
                (accessories != null && accessories.Count > 0);
        }

        [Serializable]
        public sealed class ModularHairOption
        {
            public string id = "";
            public string label = "";
            public string model = "";
        }

        [Serializable]
        public sealed class ModularAccessoryEntry
        {
            public string id = "";
            public string slot = "headwear";
            public string label = "";
            public string model = "";
            public string attachBone = "Head";
            public bool visible = false;
            public float[] positionOffset = { 0f, 0f, 0f };
            public float[] rotationEuler = { 0f, 0f, 0f };
            public float scale = 1f;
        }

        [Serializable]
        public sealed class AttachmentEntry
        {
            public string id = "weapon";
            public string model = "";
            public string attachBone = "Weapon_Socket";
            public bool visible = false;
            public List<string> showOnClips = new List<string>();
            public float[] positionOffset = { 0f, 0f, 0f };
            public float[] rotationEuler = { 0f, 0f, 0f };
            public float scale = 1f;
        }

        [Serializable]
        public sealed class TransformSection
        {
            public float scale = 1f;
            public float yawOffsetDeg = 0f;
            public bool fixBindPoseUpAxis = false;
            public bool eyeForwardFix = false;
        }

        [Serializable]
        public sealed class CameraSection
        {
            public float targetHeightRatio = 0.70f;
            public float margin = 1.25f;
            public float pitchDeg = 0f;
            /// <summary>P5：按动作 clip 名覆盖横向 margin（Climb / CameraAround 等大幅动作自动拉远，防拖尾裁切）。</summary>
            public Dictionary<string, float> actionMargins = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        }

        [Serializable]
        public sealed class RenderingSection
        {
            public string shaderProfile = "ue_toon_wuwa";
            public OutlineConfig outline = new OutlineConfig();
            public MeshRules meshRules = new MeshRules();
            public Dictionary<string, MaterialOverride> materialOverrides = new Dictionary<string, MaterialOverride>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, string> textureSlots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public List<PartGroupEntry> partGroups = new List<PartGroupEntry>();
        }

        [Serializable]
        public sealed class PartGroupEntry
        {
            public string id = "";
            public string label = "";
            public string defaultOption = "";
            public List<PartOptionEntry> options = new List<PartOptionEntry>();
        }

        [Serializable]
        public sealed class PartOptionEntry
        {
            public string id = "";
            public string label = "";
            public List<string> meshPatterns = new List<string>();
            public Dictionary<string, MaterialOverride> materialOverrides =
                new Dictionary<string, MaterialOverride>(StringComparer.OrdinalIgnoreCase);
        }

        [Serializable]
        public sealed class OutlineConfig
        {
            public bool enabled = true;
            public float width = 0.002f;
            public float[] color = { 0.18f, 0.14f, 0.16f, 1f };
        }

        [Serializable]
        public sealed class MeshRules
        {
            public List<string> hidePatterns = new List<string>();
            public List<string> transparentQueue = new List<string>();
            public List<string> blendedQueue = new List<string>();
            public List<string> doubleSided = new List<string>();
        }

        [Serializable]
        public sealed class MaterialOverride
        {
            public string shaderVariant = "";
            public Dictionary<string, string> textures = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, float> floats = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, float[]> colors = new Dictionary<string, float[]>(StringComparer.OrdinalIgnoreCase);
            /// <summary>v22.8 ZZZ 可选：5 个区域的线性调色板（index 0..4）。缺省空列表 = 旧行为。</summary>
            public List<RegionPalette> regionPalettes = new List<RegionPalette>();
            /// <summary>v22.8 ZZZ 可选：丝袜 profile。null = manifest 未提供 => tights OFF（shader 默认 _TightsEnabled=0）。</summary>
            public TightsProfile tightsProfile = null;
            /// <summary>v22.8 ZZZ 可选：native 皮肤材质 ID；-1 = 未提供（不写 _SkinMatId）。</summary>
            public int skinMatId = -1;
            /// <summary>v22.8 ZZZ 可选：native 头发材质 ID；-1 = 未提供（不写 _HairMatId）。</summary>
            public int hairMatId = -1;
        }

        /// <summary>v22.8 ZZZ：单个 region 的线性 RGB 调色板。shadow/shallow 必填；其余可选（null = 未提供，不覆写）。</summary>
        [Serializable]
        public sealed class RegionPalette
        {
            public float[] shadow = { 1f, 1f, 1f };
            public float[] shallow = { 1f, 1f, 1f };
            public float[] outline = null;
            public float[] specColor = null;
            public float[] matcapColor = null;
            /// <summary>可选；null = 未提供，保留 manifest floats 中已有的 _RegionSmoothnessN。</summary>
            public float? smoothness = null;
        }

        /// <summary>v22.8 ZZZ：材质级丝袜 profile。缺省 enabled=false（OFF）；数值默认值取 DESIGN_CONTRACT 的校准基线。</summary>
        [Serializable]
        public sealed class TightsProfile
        {
            public bool enabled = false;
            public List<int> regionIds = new List<int>();
            public int uvSet = 0;
            public float transmitStrength = 0.18f;
            public float transmitPower = 1.35f;
            public float[] transmitColor = { 0.36f, 0.22f, 0.18f };
            public float edgeStrength = 0.88f;
            public float edgePower = 3.2f;
            public float[] edgeColor = { 0.018f, 0.022f, 0.032f };
            public float sheenStrength = 0.05f;
            public float[] sheenColor = { 0.45f, 0.49f, 0.58f };
            public float sheenCenter = 0.52f;
            public float sheenWidth = 0.36f;
            public float basePreserve = 0.70f;
        }

        [Serializable]
        public sealed class AnimationSection
        {
            public string defaultIdle = "Idle";
            public List<ActionEntry> actions = new List<ActionEntry>();
            public PostFixSection postFixes = new PostFixSection();
        }

        [Serializable]
        public sealed class ActionEntry
        {
            public string id;
            public string label;
            public string clip;
            public bool loop;
            public float durationOverrideSec;
            /// <summary>v21 可选："interaction" 标记为可点击互动动作；"none" 显式排除。空=按回退规则。</summary>
            public string trigger;
            /// <summary>v22.5 可选：仅控制动作菜单是否可见（true=隐藏）；与 trigger 解耦。缺省 false，旧 manifest 行为不变。</summary>
            public bool hiddenInMenu;
            /// <summary>v22.4 可选：该动作带根位移 / 需要原地播放。true 时 runtime 强制 one-shot 并淡回 idle。</summary>
            public bool needsInPlace;
            /// <summary>v22.4 可选：整段 clip 的水平根骨位移幅度（单位=身体高度）。>= 阈值同样强制 one-shot。</summary>
            public float rootDriftBodyHeights;
            /// <summary>v22.4: 超过该值视为高根位移（0.25 身体高度）。</summary>
            public const float RootDriftThresholdBodyHeights = 0.25f;

            /// <summary>v22.4 根位移保护：needsInPlace 或高 rootDrift 的动作禁止循环。</summary>
            public bool NeedsRootDriftGuard()
            {
                return needsInPlace || rootDriftBodyHeights >= RootDriftThresholdBodyHeights;
            }
        }

        [Serializable]
        public sealed class PostFixSection
        {
            public FingerCurlConfig fingerCurl = new FingerCurlConfig();
            public float auxArmScale = 1f;
            public List<string> hideBonePatterns = new List<string>();
            public List<string> scaleZeroBonePatterns = new List<string>();
        }

        [Serializable]
        public sealed class FingerCurlConfig
        {
            public bool enabled = false;
            public float curlDeg = 8f;
            public float staticThresholdDeg = 1f;
            public List<string> bonePatterns = new List<string>();
        }

        [Serializable]
        public sealed class ExpressionSection
        {
            public string driver = "hybrid";
            public List<string> blinkShapes = new List<string>();
            public Dictionary<string, ExpressionPreset> presets = new Dictionary<string, ExpressionPreset>(StringComparer.OrdinalIgnoreCase);
        }

        [Serializable]
        public sealed class ExpressionPreset
        {
            public Dictionary<string, float> blendShapes = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, float> bones = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
            public float weight = 1f;
        }

        [Serializable]
        public sealed class PhysicsSection
        {
            public string boneNamingPreset = "ue_wuwa";
            public List<SpringChainRule> springChains = new List<SpringChainRule>();
            public XpbdClothConfig xpbdCloth = new XpbdClothConfig();
            public ColliderConfig colliders = new ColliderConfig();
        }

        [Serializable]
        public sealed class SpringChainRule
        {
            public string group = "hair";
            public string rootPattern = "^Bone_Hair.*";
            public float stiffness = 0.45f;
            public float drag = 0.42f;
            public float gravity = 0.15f;
            public bool followAnimation;
            /// <summary>v22.3: optional collider-group override for this chain (auto / upper / lower / none).
            /// "auto" keeps the legacy group-based selection (skirt/cloth -> lower; others -> upper).
            /// Only WuWa manifests set this today; every other game stays on "auto".</summary>
            public string colliderGroup = "auto";
            // v22.6 WS1 physics tuning (all optional; absent = auto defaults). Consumed by SpringBoneRigBuilder via
            // raw manifest JSON; these fields are the typed mirror + presence flags for the other consumers.
            public float limitAngleDeg = -1f;   // <0 absent(auto) | 0 off | >0 uniform cone half-angle
            public bool antiFlip;
            public bool hasAntiFlip;
            public float antiFlipMaxUpDeg = 8f;
            public float antiFlipSlackDeg = 10f;
            public bool headAnchor;
            public bool hasHeadAnchor;
        }

        [Serializable]
        public sealed class XpbdClothConfig
        {
            public bool enabled = true;
            public List<string> meshPatterns = new List<string>();
            public List<string> claimBonePatterns = new List<string>();
            public float thickness = 0.011f;
            public int substeps = 4;
            public float maxDispHeightRatio = 0.08f;
        }

        [Serializable]
        public sealed class ColliderConfig
        {
            public bool autoGenerate = true;
            public float pelvisRadius = 0.075f;
            public bool thighCapsule = true;
            public bool shoulderCapsules = true;
            /// <summary>v22.4 optional collider profile. "auto" = legacy radii; "darkov5" = GFL2
            /// DarKovClothProfile 5-capsule alignment (hip sphere + 2 hip->knee + 2 knee->ankle).</summary>
            public string capsuleProfile = "auto";
            public float hipKneeRadius = 0.07f;
            public float kneeAnkleRadius = 0.05f;
        }

        // ---------------------------------------------------------------- loading

        public static string GetManifestPath(string directory)
        {
            if (string.IsNullOrEmpty(directory)) return null;
            return Path.Combine(directory, ManifestFileName);
        }

        public static PetManifest LoadFromDir(string directory) => LoadFromDir(directory, out _);

        public static PetManifest LoadFromDir(string directory, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(directory))
            {
                error = "character directory is empty";
                return null;
            }

            string path = GetManifestPath(directory);
            if (!File.Exists(path))
            {
                error = $"{ManifestFileName} not found in {directory}";
                return null;
            }

            string json;
            try
            {
                json = File.ReadAllText(path, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                error = $"failed to read {path}: {ex.Message}";
                return null;
            }

            PetManifest manifest = Parse(json, out error);
            if (manifest == null) return null;

            manifest.SourceDir = directory;
            manifest.SourcePath = path;
            return manifest;
        }

        /// <summary>解析 JSON 文本；仅在 JSON 语法错误时返回 null。</summary>
        public static PetManifest Parse(string json, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(json))
            {
                error = "manifest json is empty";
                return null;
            }

            try
            {
                object root = JsonParser.Parse(json);
                var map = root as Dictionary<string, object>;
                if (map == null)
                {
                    error = "manifest root must be a JSON object";
                    return null;
                }

                return FromMap(map);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
        }

        /// <summary>为直接拖入的 .vrm/.pmx 生成内存默认 manifest（无需磁盘清单）。</summary>
        public static PetManifest CreateDefault(string game, string loader, string id, string modelPath = null)
        {
            string safeId = string.IsNullOrWhiteSpace(id) ? "unnamed" : id;
            string safeLoader = string.IsNullOrWhiteSpace(loader) ? "gltf" : loader;

            string defaultModel = safeLoader switch
            {
                "vrm" => "model.vrm",
                "mmd" => "model.pmx",
                _ => "model.glb",
            };

            var manifest = new PetManifest
            {
                game = string.IsNullOrWhiteSpace(game) ? "custom" : game,
                loader = safeLoader,
                id = safeId,
                displayName = safeId,
            };

            manifest.entry.model = string.IsNullOrWhiteSpace(modelPath) ? defaultModel : modelPath;
            return manifest;
        }

        // ---------------------------------------------------------------- validation

        public bool Validate(out List<string> errors) => Validate(out errors, out _);

        public bool Validate(out List<string> errors, out List<string> warnings)
        {
            errors = new List<string>();
            warnings = new List<string>();

            if (!string.Equals(schemaVersion, CurrentSchemaVersion, StringComparison.Ordinal))
                errors.Add($"schemaVersion must be \"{CurrentSchemaVersion}\" (got \"{schemaVersion}\")");

            if (string.IsNullOrWhiteSpace(id))
                errors.Add("id is required");
            else if (!IdPattern.IsMatch(id))
                errors.Add($"id \"{id}\" must match {IdPattern} (<game>_<charId>_<skinId>)");

            if (string.IsNullOrWhiteSpace(displayName))
                errors.Add("displayName is required");

            if (!ValidLoaders.Contains(loader))
                errors.Add($"loader \"{loader}\" is invalid (gltf|vrm|bundle|mmd)");

            if (!KnownGames.Contains(game))
                warnings.Add($"game \"{game}\" is not a known source; treated as custom");

            if (!ValidExpressionDrivers.Contains(expression?.driver ?? "hybrid"))
                errors.Add($"expression.driver \"{expression?.driver}\" is invalid (blendshape|bone|hybrid|vrm|mmd)");

            if (entry == null)
            {
                errors.Add("entry is required");
                return false;
            }

            switch (loader)
            {
                case "gltf":
                    if (string.IsNullOrEmpty(entry.model))
                        errors.Add("entry.model is required for loader=gltf");
                    else if (!HasExtension(entry.model, ".glb", ".gltf"))
                        errors.Add($"entry.model \"{entry.model}\" must end with .glb or .gltf");
                    break;

                case "vrm":
                    if (string.IsNullOrEmpty(entry.model))
                        errors.Add("entry.model is required for loader=vrm");
                    else if (!HasExtension(entry.model, ".vrm"))
                        errors.Add($"entry.model \"{entry.model}\" must end with .vrm");
                    break;

                case "bundle":
                    if (string.IsNullOrEmpty(entry.bundleFile) && string.IsNullOrEmpty(entry.prefabAssetPath))
                        errors.Add("loader=bundle requires entry.bundleFile or entry.prefabAssetPath");
                    if (!string.IsNullOrEmpty(entry.bundleFile) && !HasExtension(entry.bundleFile, ".petbundle"))
                        warnings.Add($"entry.bundleFile \"{entry.bundleFile}\" does not end with .petbundle");
                    break;

                case "mmd":
                    if (string.IsNullOrEmpty(entry.model))
                        errors.Add("entry.model is required for loader=mmd");
                    else if (!HasExtension(entry.model, ".pmx"))
                        errors.Add($"entry.model \"{entry.model}\" must end with .pmx");
                    break;
            }

            if (camera != null)
            {
                if (camera.targetHeightRatio < 0.3f || camera.targetHeightRatio > 0.95f)
                    warnings.Add($"camera.targetHeightRatio {camera.targetHeightRatio} is outside [0.3, 0.95]");
                if (camera.margin < 1f)
                    warnings.Add($"camera.margin {camera.margin} is below 1.0; character may be cropped");
                if (camera.actionMargins != null)
                    foreach (KeyValuePair<string, float> kv in camera.actionMargins)
                        if (kv.Value < 1f || kv.Value > 3f)
                            warnings.Add($"camera.actionMargins['{kv.Key}'] {kv.Value} is outside [1, 3]");
            }

            if (transform != null && transform.scale <= 0f)
                errors.Add($"transform.scale must be > 0 (got {transform.scale})");

            if (physics?.xpbdCloth != null && physics.xpbdCloth.substeps < 1)
                errors.Add($"physics.xpbdCloth.substeps must be >= 1 (got {physics.xpbdCloth.substeps})");

            return errors.Count == 0;
        }

        private static bool HasExtension(string path, params string[] extensions)
        {
            if (string.IsNullOrEmpty(path)) return false;
            for (int i = 0; i < extensions.Length; i++)
                if (path.EndsWith(extensions[i], StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // ---------------------------------------------------------------- mapping

        private static PetManifest FromMap(Dictionary<string, object> root)
        {
            var m = new PetManifest
            {
                schemaVersion = Str(root, "schemaVersion", CurrentSchemaVersion),
                id = Str(root, "id", ""),
                displayName = Str(root, "displayName", ""),
                searchAliases = StrList(root, "searchAliases"),
                skinName = Str(root, "skinName", Str(root, "skinLabel", Str(root, "label", ""))),
                game = Str(root, "game", "custom"),
                loader = Str(root, "loader", "gltf"),
                hidden = Bool(root, "hidden", false),
                sortOrder = Mathf.RoundToInt(Num(root, "sortOrder", 0f)),
                blinkBlendShapes = StrList(root, "blinkBlendShapes"),
            };

            var entry = Obj(Get(root, "entry"));
            if (entry != null)
            {
                m.entry = new EntrySection
                {
                    model = Str(entry, "model", "model.glb"),
                    animBundles = StrList(entry, "animBundles"),
                    attachments = ReadAttachments(entry, "attachments"),
                    texturesDir = Str(entry, "texturesDir", "textures/"),
                    modularParts = ReadModularParts(entry, "modularParts"),
                    bundleFile = Str(entry, "bundleFile", ""),
                    prefabAssetPath = Str(entry, "prefabAssetPath", ""),
                };
            }

            var tr = Obj(Get(root, "transform"));
            if (tr != null)
            {
                m.transform = new TransformSection
                {
                    scale = Num(tr, "scale", 1f),
                    yawOffsetDeg = Num(tr, "yawOffsetDeg", 0f),
                    fixBindPoseUpAxis = Bool(tr, "fixBindPoseUpAxis", false),
                    eyeForwardFix = Bool(tr, "eyeForwardFix", false),
                };
            }

            var cam = Obj(Get(root, "camera"));
            if (cam != null)
            {
                m.camera = new CameraSection
                {
                    targetHeightRatio = Num(cam, "targetHeightRatio", 0.70f),
                    margin = Num(cam, "margin", 1.25f),
                    pitchDeg = Num(cam, "pitchDeg", 0f),
                    actionMargins = FloatMap(Obj(cam, "actionMargins")),
                };
            }

            var rendering = Obj(Get(root, "rendering"));
            if (rendering != null)
            {
                var section = new RenderingSection
                {
                    shaderProfile = Str(rendering, "shaderProfile", "ue_toon_wuwa"),
                    outline = ReadOutline(Obj(Get(rendering, "outline"))),
                    meshRules = ReadMeshRules(Obj(Get(rendering, "meshRules"))),
                    materialOverrides = ReadMaterialOverrides(Obj(Get(rendering, "materialOverrides"))),
                    textureSlots = StrMap(Obj(Get(rendering, "textureSlots"))),
                    partGroups = ReadPartGroups(rendering, "partGroups"),
                };
                m.rendering = section;
            }

            var animation = Obj(Get(root, "animation"));
            if (animation != null)
            {
                var section = new AnimationSection
                {
                    defaultIdle = Str(animation, "defaultIdle", "Idle"),
                    actions = ReadActions(animation, "actions"),
                    postFixes = ReadPostFixes(Obj(Get(animation, "postFixes"))),
                };
                m.animation = section;
            }

            var expression = Obj(Get(root, "expression"));
            if (expression != null)
            {
                m.expression = new ExpressionSection
                {
                    driver = Str(expression, "driver", "hybrid"),
                    blinkShapes = StrList(expression, "blinkShapes"),
                    presets = ReadPresets(Obj(expression, "presets")),
                };
            }

            var physics = Obj(Get(root, "physics"));
            if (physics != null)
            {
                m.physics = new PhysicsSection
                {
                    boneNamingPreset = Str(physics, "boneNamingPreset", "ue_wuwa"),
                    springChains = ReadSpringChains(physics, "springChains"),
                    xpbdCloth = ReadCloth(Obj(Get(physics, "xpbdCloth"))),
                    colliders = ReadColliders(Obj(Get(physics, "colliders"))),
                };
            }

            return m;
        }

        private static List<AttachmentEntry> ReadAttachments(Dictionary<string, object> o, string key)
        {
            var list = new List<AttachmentEntry>();
            if (o == null) return list;
            foreach (var raw in Array(o, key))
            {
                var item = raw as Dictionary<string, object>;
                if (item == null) continue;
                var att = new AttachmentEntry
                {
                    id = Str(item, "id", "weapon"),
                    model = Str(item, "model", ""),
                    attachBone = Str(item, "attachBone", "Weapon_Socket"),
                    visible = Bool(item, "visible", false),
                    showOnClips = StrList(item, "showOnClips"),
                    scale = Num(item, "scale", 1f),
                };
                float[] pos = FloatArray(item, "positionOffset");
                if (pos != null && pos.Length == 3) att.positionOffset = pos;
                float[] rot = FloatArray(item, "rotationEuler");
                if (rot != null && rot.Length == 3) att.rotationEuler = rot;
                if (!string.IsNullOrWhiteSpace(att.model)) list.Add(att);
            }
            return list;
        }

        private static List<PartGroupEntry> ReadPartGroups(Dictionary<string, object> owner, string key)
        {
            var list = new List<PartGroupEntry>();
            if (owner == null) return list;
            foreach (var raw in Array(owner, key))
            {
                var item = raw as Dictionary<string, object>;
                if (item == null) continue;
                var group = new PartGroupEntry
                {
                    id = Str(item, "id", ""),
                    label = Str(item, "label", ""),
                    defaultOption = Str(item, "defaultOption", ""),
                    options = new List<PartOptionEntry>(),
                };
                foreach (var optRaw in Array(item, "options"))
                {
                    var optMap = optRaw as Dictionary<string, object>;
                    if (optMap == null) continue;
                    var opt = new PartOptionEntry
                    {
                        id = Str(optMap, "id", ""),
                        label = Str(optMap, "label", ""),
                        meshPatterns = StrList(optMap, "meshPatterns"),
                        materialOverrides = ReadMaterialOverrides(Obj(Get(optMap, "materialOverrides"))),
                    };
                    if (!string.IsNullOrEmpty(opt.id)) group.options.Add(opt);
                }
                if (!string.IsNullOrEmpty(group.id) && group.options.Count > 0)
                {
                    if (string.IsNullOrEmpty(group.defaultOption))
                        group.defaultOption = group.options[0].id;
                    list.Add(group);
                }
            }
            return list;
        }

        private static OutlineConfig ReadOutline(Dictionary<string, object> o)
        {
            var cfg = new OutlineConfig();
            if (o == null) return cfg;
            cfg.enabled = Bool(o, "enabled", cfg.enabled);
            cfg.width = Num(o, "width", cfg.width);
            float[] color = FloatArray(o, "color");
            if (color != null && color.Length == 4) cfg.color = color;
            return cfg;
        }

        private static MeshRules ReadMeshRules(Dictionary<string, object> o)
        {
            var rules = new MeshRules();
            if (o == null) return rules;
            rules.hidePatterns = StrList(o, "hidePatterns");
            rules.transparentQueue = StrList(o, "transparentQueue");
            rules.blendedQueue = StrList(o, "blendedQueue");
            rules.doubleSided = StrList(o, "doubleSided");
            return rules;
        }

        private static Dictionary<string, MaterialOverride> ReadMaterialOverrides(Dictionary<string, object> o)
        {
            var result = new Dictionary<string, MaterialOverride>(StringComparer.OrdinalIgnoreCase);
            if (o == null) return result;

            foreach (var kv in o)
            {
                var entry = kv.Value as Dictionary<string, object>;
                if (entry == null) continue;

                var item = new MaterialOverride { shaderVariant = Str(entry, "shaderVariant", "") };

                var textures = Obj(Get(entry, "textures"));
                if (textures != null)
                    foreach (var t in textures)
                        if (t.Value is string s) item.textures[t.Key] = s;

                var floats = Obj(Get(entry, "floats"));
                if (floats != null)
                    foreach (var f in floats)
                        if (f.Value is double d) item.floats[f.Key] = (float)d;

                var colors = Obj(Get(entry, "colors"));
                if (colors != null)
                    foreach (var c in colors)
                    {
                        float[] rgba = ToFloatArray(c.Value);
                        if (rgba != null) item.colors[c.Key] = rgba;
                    }

                // v22.8 ZZZ 可选：regionPalettes（恰好 5 个区域时由 MaterialBinder 展平为 _ShadowColor0..4 等 uniform）。
                foreach (var rawPalette in Array(entry, "regionPalettes"))
                {
                    var rp = rawPalette as Dictionary<string, object>;
                    if (rp == null) continue;
                    var palette = new RegionPalette();
                    float[] shadow = FloatArray(rp, "shadow");
                    if (shadow != null && shadow.Length >= 3) palette.shadow = shadow;
                    float[] shallow = FloatArray(rp, "shallow");
                    if (shallow != null && shallow.Length >= 3) palette.shallow = shallow;
                    float[] outline = FloatArray(rp, "outline");
                    if (outline != null && outline.Length >= 3) palette.outline = outline;
                    float[] specColor = FloatArray(rp, "specColor");
                    if (specColor != null && specColor.Length >= 3) palette.specColor = specColor;
                    float[] matcapColor = FloatArray(rp, "matcapColor");
                    if (matcapColor != null && matcapColor.Length >= 3) palette.matcapColor = matcapColor;
                    float smoothness = Num(rp, "smoothness", float.NaN);
                    if (!float.IsNaN(smoothness)) palette.smoothness = smoothness;
                    item.regionPalettes.Add(palette);
                }

                // v22.8 ZZZ 可选：tightsProfile。缺失 => null（tights OFF）；字段缺失 => TightsProfile 默认值。
                var tights = Obj(Get(entry, "tightsProfile"));
                if (tights != null)
                {
                    var tp = new TightsProfile
                    {
                        enabled = Bool(tights, "enabled", false),
                        uvSet = Int(tights, "uvSet", 0),
                        transmitStrength = Num(tights, "transmitStrength", 0.18f),
                        transmitPower = Num(tights, "transmitPower", 1.35f),
                        edgeStrength = Num(tights, "edgeStrength", 0.88f),
                        edgePower = Num(tights, "edgePower", 3.2f),
                        sheenStrength = Num(tights, "sheenStrength", 0.05f),
                        sheenCenter = Num(tights, "sheenCenter", 0.52f),
                        sheenWidth = Num(tights, "sheenWidth", 0.36f),
                        basePreserve = Num(tights, "basePreserve", 0.70f),
                    };
                    foreach (var rawRegionId in Array(tights, "regionIds"))
                    {
                        if (rawRegionId is double d) tp.regionIds.Add((int)Math.Round(d));
                    }
                    float[] transmitColor = FloatArray(tights, "transmitColor");
                    if (transmitColor != null && transmitColor.Length >= 3) tp.transmitColor = transmitColor;
                    float[] edgeColor = FloatArray(tights, "edgeColor");
                    if (edgeColor != null && edgeColor.Length >= 3) tp.edgeColor = edgeColor;
                    float[] sheenColor = FloatArray(tights, "sheenColor");
                    if (sheenColor != null && sheenColor.Length >= 3) tp.sheenColor = sheenColor;
                    item.tightsProfile = tp;
                }

                item.skinMatId = Int(entry, "skinMatId", -1);
                item.hairMatId = Int(entry, "hairMatId", -1);

                result[kv.Key] = item;
            }

            return result;
        }

        private static ModularPartsSection ReadModularParts(Dictionary<string, object> owner, string key)
        {
            var raw = Obj(Get(owner, key));
            if (raw == null) return null;
            var sec = new ModularPartsSection
            {
                bodyModel = Str(raw, "bodyModel", ""),
                headModel = Str(raw, "headModel", ""),
                hairModel = Str(raw, "hairModel", ""),
                headAttachBone = Str(raw, "headAttachBone", "Head"),
                hairAttachBone = Str(raw, "hairAttachBone", "HAIR"),
            };
            var morphs = Obj(Get(raw, "bodyMorphs"));
            if (morphs != null)
            {
                foreach (var kv in morphs)
                    if (kv.Value is double d) sec.bodyMorphs[kv.Key] = (float)d;
            }
            foreach (var rawOpt in Array(raw, "hairOptions"))
            {
                var o = rawOpt as Dictionary<string, object>;
                if (o == null) continue;
                string oid = Str(o, "id", "");
                string omodel = Str(o, "model", "");
                if (string.IsNullOrEmpty(oid) || string.IsNullOrEmpty(omodel)) continue;
                sec.hairOptions.Add(new ModularHairOption
                {
                    id = oid,
                    label = Str(o, "label", oid),
                    model = omodel,
                });
            }
            foreach (var rawAcc in Array(raw, "accessories"))
            {
                var a = rawAcc as Dictionary<string, object>;
                if (a == null) continue;
                string aid = Str(a, "id", "");
                string amodel = Str(a, "model", "");
                if (string.IsNullOrEmpty(aid) || string.IsNullOrEmpty(amodel)) continue;
                var acc = new ModularAccessoryEntry
                {
                    id = aid,
                    slot = Str(a, "slot", "headwear"),
                    label = Str(a, "label", aid),
                    model = amodel,
                    attachBone = Str(a, "attachBone", "Head"),
                    visible = Bool(a, "visible", false),
                    scale = Num(a, "scale", 1f),
                };
                float[] pos = FloatArray(a, "positionOffset");
                if (pos != null && pos.Length == 3) acc.positionOffset = pos;
                float[] rot = FloatArray(a, "rotationEuler");
                if (rot != null && rot.Length == 3) acc.rotationEuler = rot;
                sec.accessories.Add(acc);
            }
            return sec.HasAnyPart ? sec : null;
        }

        private static List<ActionEntry> ReadActions(Dictionary<string, object> owner, string key)
        {
            var list = new List<ActionEntry>();
            if (owner == null) return list;

            // 注意：actions 是 JSON 数组，不能走 Obj()（对象）取值。
            foreach (var item in Array(owner, key))
            {
                var action = item as Dictionary<string, object>;
                if (action == null) continue;
                list.Add(new ActionEntry
                {
                    id = Str(action, "id", ""),
                    label = Str(action, "label", ""),
                    clip = Str(action, "clip", ""),
                    loop = Bool(action, "loop", false),
                    durationOverrideSec = Num(action, "durationOverrideSec", 0f),
                    trigger = Str(action, "trigger", ""),
                    // v22.5 可选字段：缺省 false；仅控制菜单可见性，不影响 trigger 的自动触发语义。
                    hiddenInMenu = Bool(action, "hiddenInMenu", false),
                    // v22.4 可选字段：旧 manifest 缺省为 false / 0，文档校验与旧行为完全不变。
                    needsInPlace = Bool(action, "needsInPlace", false),
                    rootDriftBodyHeights = Num(action, "rootDriftBodyHeights", 0f),
                });
            }

            return list;
        }

        private static PostFixSection ReadPostFixes(Dictionary<string, object> o)
        {
            var section = new PostFixSection();
            if (o == null) return section;

            section.auxArmScale = Num(o, "auxArmScale", section.auxArmScale);
            section.hideBonePatterns = StrList(o, "hideBonePatterns");
            section.scaleZeroBonePatterns = StrList(o, "scaleZeroBonePatterns");

            var finger = Obj(Get(o, "fingerCurl"));
            if (finger != null)
            {
                section.fingerCurl = new FingerCurlConfig
                {
                    enabled = Bool(finger, "enabled", false),
                    curlDeg = Num(finger, "curlDeg", 8f),
                    staticThresholdDeg = Num(finger, "staticThresholdDeg", 1f),
                    bonePatterns = StrList(finger, "bonePatterns"),
                };
            }

            return section;
        }

        private static Dictionary<string, ExpressionPreset> ReadPresets(Dictionary<string, object> o)
        {
            var result = new Dictionary<string, ExpressionPreset>(StringComparer.OrdinalIgnoreCase);
            if (o == null) return result;

            foreach (var kv in o)
            {
                var entry = kv.Value as Dictionary<string, object>;
                if (entry == null) continue;

                result[kv.Key] = new ExpressionPreset
                {
                    blendShapes = FloatMap(Obj(Get(entry, "blendShapes"))),
                    bones = FloatMap(Obj(Get(entry, "bones"))),
                    weight = Num(entry, "weight", 1f),
                };
            }

            return result;
        }

        private static List<SpringChainRule> ReadSpringChains(Dictionary<string, object> owner, string key)
        {
            var list = new List<SpringChainRule>();
            if (owner == null) return list;

            // 注意：springChains 是 JSON 数组，不能走 Obj()（对象）取值。
            foreach (var item in Array(owner, key))
            {
                var chain = item as Dictionary<string, object>;
                if (chain == null) continue;
                list.Add(new SpringChainRule
                {
                    group = Str(chain, "group", "hair"),
                    rootPattern = Str(chain, "rootPattern", "^Bone_Hair.*"),
                    stiffness = Num(chain, "stiffness", 0.45f),
                    drag = Num(chain, "drag", 0.42f),
                    gravity = Num(chain, "gravity", 0.15f),
                    followAnimation = Bool(chain, "followAnimation", false),
                    colliderGroup = Str(chain, "colliderGroup", "auto"),
                    limitAngleDeg = Num(chain, "limitAngleDeg", -1f),
                    hasAntiFlip = chain.ContainsKey("antiFlip"),
                    antiFlip = Bool(chain, "antiFlip", false),
                    antiFlipMaxUpDeg = Num(chain, "antiFlipMaxUpDeg", 8f),
                    antiFlipSlackDeg = Num(chain, "antiFlipSlackDeg", 10f),
                    hasHeadAnchor = chain.ContainsKey("headAnchor"),
                    headAnchor = Bool(chain, "headAnchor", false),
                });
            }

            return list;
        }

        private static XpbdClothConfig ReadCloth(Dictionary<string, object> o)
        {
            var cfg = new XpbdClothConfig();
            if (o == null) return cfg;
            cfg.enabled = Bool(o, "enabled", cfg.enabled);
            cfg.meshPatterns = StrList(o, "meshPatterns");
            cfg.claimBonePatterns = StrList(o, "claimBonePatterns");
            cfg.thickness = Num(o, "thickness", cfg.thickness);
            cfg.substeps = Int(o, "substeps", cfg.substeps);
            cfg.maxDispHeightRatio = Num(o, "maxDispHeightRatio", cfg.maxDispHeightRatio);
            return cfg;
        }

        private static ColliderConfig ReadColliders(Dictionary<string, object> o)
        {
            var cfg = new ColliderConfig();
            if (o == null) return cfg;
            cfg.autoGenerate = Bool(o, "autoGenerate", cfg.autoGenerate);
            cfg.pelvisRadius = Num(o, "pelvisRadius", cfg.pelvisRadius);
            cfg.thighCapsule = Bool(o, "thighCapsule", cfg.thighCapsule);
            cfg.shoulderCapsules = Bool(o, "shoulderCapsules", cfg.shoulderCapsules);
            cfg.capsuleProfile = Str(o, "capsuleProfile", cfg.capsuleProfile);
            cfg.hipKneeRadius = Num(o, "hipKneeRadius", cfg.hipKneeRadius);
            cfg.kneeAnkleRadius = Num(o, "kneeAnkleRadius", cfg.kneeAnkleRadius);
            return cfg;
        }

        private static object Get(Dictionary<string, object> map, string key)
        {
            if (map == null) return null;
            return map.TryGetValue(key, out object value) ? value : null;
        }

        private static Dictionary<string, object> Obj(object value) => value as Dictionary<string, object>;

        private static Dictionary<string, object> Obj(Dictionary<string, object> map, string key) => Obj(Get(map, key));

        private static List<object> Array(Dictionary<string, object> map, string key) =>
            Get(map, key) as List<object> ?? new List<object>();

        private static string Str(Dictionary<string, object> map, string key, string fallback)
        {
            object value = Get(map, key);
            return value as string ?? fallback;
        }

        private static float Num(Dictionary<string, object> map, string key, float fallback)
        {
            object value = Get(map, key);
            if (value is double d) return (float)d;
            if (value is string s && float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed))
                return parsed;
            return fallback;
        }

        private static int Int(Dictionary<string, object> map, string key, int fallback)
        {
            object value = Get(map, key);
            if (value is double d) return (int)Math.Round(d);
            return fallback;
        }

        private static bool Bool(Dictionary<string, object> map, string key, bool fallback)
        {
            object value = Get(map, key);
            if (value is bool b) return b;
            if (value is double d) return Math.Abs(d) > double.Epsilon;
            return fallback;
        }

        private static List<string> StrList(Dictionary<string, object> map, string key)
        {
            var list = new List<string>();
            foreach (var item in Array(map, key))
                if (item is string s) list.Add(s);
            return list;
        }

        private static Dictionary<string, string> StrMap(Dictionary<string, object> map)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (map == null) return result;
            foreach (var kv in map)
                if (kv.Value is string s) result[kv.Key] = s;
            return result;
        }

        private static Dictionary<string, float> FloatMap(Dictionary<string, object> map)
        {
            var result = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
            if (map == null) return result;
            foreach (var kv in map)
                if (kv.Value is double d) result[kv.Key] = (float)d;
            return result;
        }

        private static float[] FloatArray(Dictionary<string, object> map, string key) => ToFloatArray(Get(map, key));

        private static float[] ToFloatArray(object value)
        {
            var arr = value as List<object>;
            if (arr == null) return null;
            var result = new float[arr.Count];
            for (int i = 0; i < arr.Count; i++)
            {
                if (arr[i] is double d) result[i] = (float)d;
                else return null;
            }
            return result;
        }

        // ---------------------------------------------------------------- json reader

        /// <summary>最小 JSON 读取器（对象→Dictionary、数组→List，数字统一为 double）。</summary>
        private sealed class JsonParser
        {
            private const int MaxDepth = 64;
            private readonly string _text;
            private int _pos;
            private int _depth;

            private JsonParser(string text)
            {
                _text = text ?? string.Empty;
            }

            public static object Parse(string text)
            {
                var parser = new JsonParser(text);
                parser.SkipWhitespace();
                object value = parser.ParseValue();
                parser.SkipWhitespace();
                if (parser._pos < parser._text.Length)
                    throw parser.Fail("unexpected trailing characters");
                return value;
            }

            private FormatException Fail(string message)
            {
                int line = 1;
                int column = 1;
                for (int i = 0; i < _pos && i < _text.Length; i++)
                {
                    if (_text[i] == '\n') { line++; column = 1; }
                    else column++;
                }
                return new FormatException($"pet.manifest.json: {message} (line {line}, column {column})");
            }

            private void SkipWhitespace()
            {
                while (_pos < _text.Length)
                {
                    char c = _text[_pos];
                    if (c == ' ' || c == '\t' || c == '\r' || c == '\n' || c == '\uFEFF') _pos++;
                    else break;
                }
            }

            private object ParseValue()
            {
                if (_pos >= _text.Length) throw Fail("unexpected end of input");

                char c = _text[_pos];
                switch (c)
                {
                    case '{': return ParseObject();
                    case '[': return ParseArray();
                    case '"': return ParseString();
                    case 't': Expect("true"); return true;
                    case 'f': Expect("false"); return false;
                    case 'n': Expect("null"); return null;
                    default:
                        if (c == '-' || (c >= '0' && c <= '9')) return ParseNumber();
                        throw Fail($"unexpected character '{c}'");
                }
            }

            private void Expect(string literal)
            {
                if (_pos + literal.Length > _text.Length ||
                    string.CompareOrdinal(_text, _pos, literal, 0, literal.Length) != 0)
                    throw Fail($"expected '{literal}'");
                _pos += literal.Length;
            }

            private Dictionary<string, object> ParseObject()
            {
                if (++_depth > MaxDepth) throw Fail("nesting too deep");

                var result = new Dictionary<string, object>(StringComparer.Ordinal);
                _pos++;
                SkipWhitespace();

                if (_pos < _text.Length && _text[_pos] == '}')
                {
                    _pos++;
                    _depth--;
                    return result;
                }

                while (true)
                {
                    SkipWhitespace();
                    if (_pos >= _text.Length || _text[_pos] != '"') throw Fail("expected property name");

                    string key = ParseString();
                    SkipWhitespace();
                    if (_pos >= _text.Length || _text[_pos] != ':') throw Fail("expected ':'");
                    _pos++;
                    SkipWhitespace();
                    result[key] = ParseValue();
                    SkipWhitespace();

                    if (_pos >= _text.Length) throw Fail("unexpected end of object");
                    char c = _text[_pos++];
                    if (c == ',') continue;
                    if (c == '}') break;
                    throw Fail("expected ',' or '}'");
                }

                _depth--;
                return result;
            }

            private List<object> ParseArray()
            {
                if (++_depth > MaxDepth) throw Fail("nesting too deep");

                var result = new List<object>();
                _pos++;
                SkipWhitespace();

                if (_pos < _text.Length && _text[_pos] == ']')
                {
                    _pos++;
                    _depth--;
                    return result;
                }

                while (true)
                {
                    SkipWhitespace();
                    result.Add(ParseValue());
                    SkipWhitespace();

                    if (_pos >= _text.Length) throw Fail("unexpected end of array");
                    char c = _text[_pos++];
                    if (c == ',') continue;
                    if (c == ']') break;
                    throw Fail("expected ',' or ']'");
                }

                _depth--;
                return result;
            }

            private string ParseString()
            {
                _pos++;
                var sb = new StringBuilder();

                while (true)
                {
                    if (_pos >= _text.Length) throw Fail("unterminated string");

                    char c = _text[_pos++];
                    if (c == '"') break;
                    if (c != '\\')
                    {
                        sb.Append(c);
                        continue;
                    }

                    if (_pos >= _text.Length) throw Fail("unterminated escape sequence");
                    char e = _text[_pos++];
                    switch (e)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (_pos + 4 > _text.Length) throw Fail("bad unicode escape");
                            int code = int.Parse(_text.Substring(_pos, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                            sb.Append((char)code);
                            _pos += 4;
                            break;
                        default:
                            throw Fail($"bad escape '\\{e}'");
                    }
                }

                return sb.ToString();
            }

            private double ParseNumber()
            {
                int start = _pos;
                if (_pos < _text.Length && _text[_pos] == '-') _pos++;
                while (_pos < _text.Length && char.IsDigit(_text[_pos])) _pos++;
                if (_pos < _text.Length && _text[_pos] == '.')
                {
                    _pos++;
                    while (_pos < _text.Length && char.IsDigit(_text[_pos])) _pos++;
                }
                if (_pos < _text.Length && (_text[_pos] == 'e' || _text[_pos] == 'E'))
                {
                    _pos++;
                    if (_pos < _text.Length && (_text[_pos] == '+' || _text[_pos] == '-')) _pos++;
                    while (_pos < _text.Length && char.IsDigit(_text[_pos])) _pos++;
                }

                string token = _text.Substring(start, _pos - start);
                if (token.Length == 0 || token == "-") throw Fail("malformed number");
                return double.Parse(token, NumberStyles.Float, CultureInfo.InvariantCulture);
            }
        }
    }
}