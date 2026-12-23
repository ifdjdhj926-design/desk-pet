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
