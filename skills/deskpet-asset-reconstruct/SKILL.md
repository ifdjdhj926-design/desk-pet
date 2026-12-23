---
name: deskpet-asset-reconstruct
description: Reconstruct extracted 3D character assets in headless Blender, map native texture channels to DeskPetUnity's 7 independent shaders, generate schema-valid pet.manifest.json (standalone or modularParts), and run isolated runtime verification.
---

# DeskPetUnity Blender 重构、着色器映射与入库验收技能

## 适用场景
将 `deskpet-asset-extract` 产出的原始网格/贴图/动画重构为 DeskPetUnity 可直接加载的高画质角色包（支持独立皮肤包与 `modularParts` 共享换装池），并通过全量门禁验收。

## Step 1：Blender 无头重构（4 条防踩坑铁律）
使用 Blender 4.x 无头脚本（`blender --background --python ...`）导出标准 `GLB`：
1. **米制与朝向归一**：统一模型为米制（常见角色身高约 `1.45m ~ 1.75m`）、脚底贴齐 `Z=0`、正面朝向标准前向，避免依赖运行时巨额缩放。
2. **剔除外包空壳防 T-Pose**：若服装 `GLB` 骨架外多包裹了一层 `Empty`/Prefab 壳节点，导出前必须 `arm.parent = None` 并删除外包空壳，确保骨骼路径与动作 `anims/*.glb` 100% 匹配。
3. **剥离物理辅助骨动画 FCurve（关键！）**：导出待机/互动 `anims/*.glb` 前，**强制清除所有物理辅助骨（`hair*`/`cloth*`/`skirt*`/`ribbon*`/`sleeve*`/`breast*`/`tail*`/`ear*`/`collar*`/`towel*`/`cape*` 及非主体骨骼）的旋转/位移 FCurve 并重置为 Rest Pose**，交由运行时物理驱动，彻底杜绝发束 90°~180° 偏转露头皮与衣领穿脸。
4. **模块化换装拆分（可选，强烈推荐用于多皮肤共通服装游戏）**：
   - 将共享服装、独立头模（保留完整表情 BlendShape）、可换发型、头饰/眼镜分别导出至 `UserData/Characters/_<game>_shared/`；
   - 将发型与头饰统一对齐至所属角色 `Head` 骨骼原点，在 `pet.manifest.json` 的 `entry.modularParts` 中配置 `bodyModel`、`headModel`、`hairModel`、`headAttachBone: "Head"`、`hairAttachBone: "Head"`、`bodyMorphs`、`hairOptions` 与 `accessories`。

## Step 2：7 套独立着色器选择与通道映射速查
在 `pet.manifest.json` 的 `rendering.shaderProfile` 中选择最匹配的独立着色器（详见 `UnityProject/Assets/_PetCore/Rendering/ShaderProfileRegistry.cs` 与 `MaterialBinder.cs`）：
- `unity_toon`（`DeskPet/AnimeToon_Unity`）：通用 Unity 赛璐璐（GFL2 等）
- `zzz_toon`（`DeskPet/AnimeToon_ZZZ`）：高对比都市潮酷 + `EyeThroughHair` 透发眉眼
- `endfield_toon`（`DeskPet/AnimeToon_Endfield`）：写实感二次元 + 4 层 `tightsProfile` 丝袜 + 工作室曝光
- `wuwa_toon`（`DeskPet/AnimeToon_WuWa`）：UE 开放世界风格 + `SPCRJointDynamics` 2D 物理裙摆
- `snowbreak_toon`（`DeskPet/AnimeToon_Snowbreak`）：UE4 `IDMap(Point+Linear)` + `256x6 Ramp` + `4x4 MatCap` + 奶白暖粉肌 + 双 Pass 薄纱
- `scsp_toon`（`DeskPet/AnimeToon_SCSP`）：8 大材质家族（4 图原生视差眼、`Hair_RingMask.A + Rnoise` 舞台天使环、`SPmap` 闪粉、双 Pass 薄纱、无缝接入 `TightsTuner`）
- `ue_toon`（`DeskPet/AnimeToon_UE`）：通用 UE4/UE5 基础回退

**通用调优经验**：
- 脸部材质严禁让生硬 `NdotL` 或实时阴影产生脏灰暗块（启用柔化法线、压低实时阴影权重、对齐脸颈肤色与暖棕细描边）。
- 丝袜材质开启 `_TightsEnabled` 并写入 `tightsProfile`，即可自动接入前端 `TightsTuner`（15D/40D/80D）实时调校。
- 半透明薄纱/蕾丝开启 `_TwoPassTrans = 1` 启用背面 `VeilBack` Pass，避免内外排序穿插与桌面透明白边。

## Step 3：生成 Manifest 与全量门禁验收
1. 生成 `UserData/Characters/<pkg_id>/pet.manifest.json`，参照 `UserData/Characters/_example_template/pet.manifest.json` 与 `Tools/asset-compiler/schema/pet_manifest.schema.json`。
2. 串行运行全量门禁：
   - JSON Schema 校验（Draft 2020-12，0 错、0 悬空相对路径）
   - `python Tools/qa-gate/pipeline_tests/run_pipeline_tests.py`
   - `dotnet test Tools/qa-gate/physics_geometry_tests/PhysicsGeometryTests.csproj`
   - **隔离 `--userdata` 运行时冒烟**：启动 `Builds/DeskPet.exe --userdata <temp_dir>`（严禁污染真实 `UserData/config.json`），加载新角色并截帧检查：
     - 0 品红像素（无 Shader 编译失败）
     - 桌面四角 Alpha 全为 `0`（无背景污染）
     - 1:1 目视确认：0 T-Pose、0 发束偏转露头皮、0 头颈断层/色差、0 眼白变黑、内存健康。
