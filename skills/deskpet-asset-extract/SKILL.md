---
name: deskpet-asset-extract
description: Extract character meshes, skeletons, native texture channels, material parameters, and animations from a user's legally installed local Unity/IL2CPP or UE4/UE5 game client into a clean staging workspace for DeskPetUnity.
---

# DeskPetUnity 本地客户端资产提取技能

## 适用场景
当用户希望把本机合法安装的二次元游戏（Unity/IL2CPP 或 UE4/UE5）角色提取为标准化中间资产，供下一步 `deskpet-asset-reconstruct` 重构入库时使用。

## 绝对安全与合规红线
1. **仅处理用户明确提供的本机客户端目录**，严禁下载、分发或向 Git 仓库提交任何受版权保护的游戏资产。
2. **密钥零落盘**：若目标 UE4/UE5 Pak 需要用户提供的 AES 解密密钥，**仅允许通过进程环境变量临时读取到内存**，严禁写入任何脚本、配置文件、Markdown 或日志文件。
3. **盘符保护**：提取暂存目录优先放在剩余空间充裕的数据盘（避免写满系统盘 `C:`）。

## 提取工作流

### Step 1：识别引擎类型与工具链
- **Unity / IL2CPP 游戏**（如 GFL2 / ZZZ / Endfield / SCSP / Gakumas）：
  - 工具链：`UnityPy`（Python）、`AssetStudio` 或社区开源资源解包器。
  - 若缓存包带轻封装头（例如 SCSP `.scsp-cache` 前 4 字节头），先剥离头部确认 `UnityFS` 魔数后再交由 `UnityPy` 解析。
- **UE4 / UE5 游戏**（如 WuWa / Snowbreak）：
  - 工具链：`CUE4Parse` CLI、`FModel` 或 `UModel`，优先导出 `PSK`（骨骼网格）、`PSA`（骨骼动画）、`PNG/TGA`（原版贴图）与完整 `MIC`（MaterialInstanceConstant）JSON。

#### 推荐开源工具链参考

**一、通用开源工具（跨游戏可复用，均附官方仓库/官网）**

- **`UnityPy`** — Python 库，直接读取 `UnityFS` 包内的 `Texture2D` / `Mesh` / `AnimationClip` / `Material`：<https://github.com/K0lb3/UnityPy>
- **`AssetStudio`** — 图形化浏览与导出 Unity 资源（含社区维护分支）：<https://github.com/Perfare/AssetStudio>
- **`FModel`** — UE4/UE5 Pak 浏览、预览与批量导出：<https://github.com/4sval/FModel>
- **`CUE4Parse`** — UE4/UE5 Pak/IoStore 解析库与 CLI，适合脚本化批量导出：<https://github.com/FabianFG/CUE4Parse>
- **`Blender 4.x`** — 坐标/缩放归一、拨模修正与 `FBX`/`glTF` 中转：<https://www.blender.org/>

**二、单游戏专用解包工具（仅列工具关键词，不含仓库地址、密钥或解密参数）**

- 若目标客户端的资源包做了**自定义封装或加密**（例如 `Arknights: Endfield` 这类对 AssetBundle 二次封装、分段加密或使用自定义索引表的游戏），上述通用工具通常无法直接打开原始包体。
- 这种情况下，请**由你自行检索对应游戏社区维护的开源解包/导出工具**（用「游戏名 + 解包 / 导出器」关键词搜索，例如 `BetterEndfield` 这类以游戏名命名的开源导出器），先用它把**原始网格、骨架与原版贴图**导出为 `FBX` / `glTF` / `PSK` / `PNG`，放入 `<STAGE_DIR>/<char_id>/` 后回到 `Step 2` 继续执行。
- 本技能**不内置、不附带、也不链接**任何解密密钥、私钥、破解补丁或第三方仓库地址；此类工具一律由你自行在本机获取，使用前请自行确认其授权范围与该游戏的服务条款。

### Step 2：必提资产清单（按角色/皮肤分目录输出至 `<STAGE_DIR>/<char_id>/`）
1. **网格与骨架**：身体主网格（`body`）、独立脸/头模（`face`/`head`，含完整表情 BlendShape/MorphTarget）、发型（`hair`）与饰品（`accessories`）。
2. **全通道原生贴图**（保留原始 RGBA 与线性通道，禁止提前压缩或丢弃 Alpha）：
   - 漫反射 `BaseColor/Albedo`（含半透明/蕾丝 Alpha）
   - 阴影/AO/LightMap（如 `face_sd`、`bs_b`、`ILM`、`ParamMap`）
   - 高光/粗糙度/金属/闪粉（如 `SPmap`、`MaterialMap`）
   - 轮廓光/丝袜/发丝天使环掩码（如 `Rmask`、`Hair_RingMask`、`Rnoise`、`IDMap`、`Ramp`、`MatCap`）
   - 眼部四图（`eye_sclera`、`eye_col`、`eye_high`、`eye_plx`）与描边掩码（`ot`、`face_Lmask`）
3. **材质参数 JSON**：导出每个材质槽位的原始贴图引用、颜色与开关，供重构阶段精确分类。
4. **动画资产**：至少提取 1 条自然直立待机（`Idle`）+ 3~5 条互动/展示动作（优先选择同骨架直立动作，剔除 `Tpose` 与跨骨架不兼容动作）。

### Step 3：提取完成自检
确认 `<STAGE_DIR>/<char_id>/` 下网格、贴图、材质 JSON 与动画完整无 0 字节坏文件，随后转交 `deskpet-asset-reconstruct` 技能进行 Blender 重构与入库。
