---
name: deskpet-shader-onboarding
description: Add a new game-specific stylized toon shader to DeskPetUnity while strictly enforcing sampler, CBUFFER, variant, LDR, and MIT/non-GPL redlines.
---

# DeskPetUnity 新游戏独立着色器接入技能

## 适用场景
当现有 7 套独立着色器无法覆盖某款新游戏的原生贴图通道或艺术风格时，按本规范新增独立的 `DeskPet/AnimeToon_<Game>.shader`。

## 绝对架构红线（违反即拒绝）
1. **独立隔离**：严禁修改其他已稳定游戏的 Shader 文件；所有新逻辑写在新建的 `UnityProject/Assets/Shaders/AnimeToon_<Game>.shader` 中。
2. **采样器与贴图预算**：材质贴图槽位 `<= 7`（通过共享 `SAMPLER` 控制 ForwardLit 总采样器 `<= 16`）。
3. **SRP Batcher 兼容**：严格使用**单个 `CBUFFER_START(UnityPerMaterial)`**。
4. **变体预算**：`#pragma multi_compile` 总数 `<= 4`。
5. **LDR 桌面透明管线**：**严禁依赖 HDR 与 Bloom 后处理**（高光防爆白请用内置 LDR Filmic Shoulder 曲线），透明 Pass 必须保护桌面 Alpha 通道（0 白边 / 0 黑框）。
6. **许可证合规**：**严禁引入任何 GPL 代码**（仅允许自研或参考 MIT/Apache/BSD 算法）。

## 5 处全链路注册清单
新增 `UnityProject/Assets/Shaders/AnimeToon_<Game>.shader` 后，依次完成以下 5 处注册：
1. `UnityProject/Assets/_PetCore/Rendering/ShaderProfileRegistry.cs`：新增 Shader 名称常量与 `profileId` 映射。
2. `UnityProject/Assets/_PetCore/Rendering/MaterialBinder.cs`：为该 Shader 配置专属贴图槽位色彩空间（Linear vs sRGB）、无压缩 LUT/IDMap 保护，以及按需开关 `SRPDefaultUnlit`（`VeilBack`）或 `ZzzEyeThroughHair` Pass。
3. `UnityProject/Assets/Editor/BuildPipeline.cs`：将新 Shader 名称加入预包含列表。
4. `UnityProject/Assets/Editor/Phase0Validator.cs`：将新 Shader 路径与名称加入静态编译零告警校验列表。
5. `UnityProject/ProjectSettings/GraphicsSettings.asset`：将新 Shader 加入 `m_AlwaysIncludedShaders`。

## 验收标准
串行执行 Unity `Phase0Validator`（0 error / 0 warning）→ `BuildWindows64`（ExitCode=0）→ 使用隔离 `--userdata` 实拍改造前后 1:1 对比图（全身 + 脸部/眼部/发丝 + 丝袜/薄纱特写），确认 0 品红、0 四角 Alpha 与健康内存占用。
