# DeskPetUnity

[![License: MITNC-1.0 (MIT + NO CLAUDE)](https://img.shields.io/badge/License-MITNC--1.0_%28MIT_%2B_NO_CLAUDE%29-red.svg)](https://github.com/the-shop/mitnc)

基于 **Unity 6 (`6000.0.8f1`) + URP 17 (`17.0.3`)** 构建的 Windows 透明背景 3D 动漫桌面桌宠框架，内置 7 套独立风格化动漫着色器、模块化头身/发型/饰品换装引擎、`TightsTuner` 实时丝袜透肉调校、物理裙摆/发丝解算与本地 Web 抽屉控制台。

> **English Summary**: An open-source Unity 6 / URP 17 transparent Windows 3D anime desktop pet framework featuring 7 independent stylized toon shaders, runtime modular head/body/hair/accessory dress-up assembly, live `TightsTuner`, spring-bone physics, and AI Agent Skills (`skills/`) so users can extract and reconstruct characters from their own legally installed local game clients.

---

## 版权与许可声明 / Copyright & License Notice

1. **零商业资产承诺**：本仓库**仅包含纯开源代码、着色器、Schema 与 Agent Skills**，**不包含任何商业游戏的 3D 模型、贴图、动画或角色数据**。用户须自行从本机合法安装的客户端提取资产供个人学习与研究使用，严禁二次分发受版权保护的游戏资产。
2. **开源协议**：本项目采用 **MITNC-1.0 (MIT + NO CLAUDE)** 协议（见 `LICENSE`），即在 MIT 协议基础上明确排除 Anthropic, PBC 及所有 Claude 系列模型/代理的读取、索引、训练与使用权限（仓库根目录已配置 `.claudeignore`）。协议原文与说明见 <https://github.com/the-shop/mitnc>。

---

## 核心特性

- **7 套独立游戏级动漫着色器（`UnityProject/Assets/Shaders/`）**：
  - `DeskPet/AnimeToon_Unity` · `AnimeToon_ZZZ` · `AnimeToon_Endfield` · `AnimeToon_WuWa` · `AnimeToon_Snowbreak` · `AnimeToon_SCSP` · `AnimeToon_UE`
  - 统一遵守高性能红线：材质贴图 `<= 7`、ForwardLit 总采样器 `<= 16`、单 `UnityPerMaterial` CBUFFER、`multi_compile <= 4`、0 HDR / 0 Bloom、0 GPL。
- **模块化换装与零复制共享池**：
  - 通过 `pet.manifest.json` 的 `entry.modularParts` 实现运行时 `bodyModel + headModel + hairModel + accessories[]` 毫米级 Socket 拼装，支持热切换发型/饰品（0 内存泄漏）与独立配置持久化（`UserData/scsp_wardrobe_prefs.json`）。
- **实时外观调校与交互**：
  - 内置 `TightsTuner`（15D / 40D / 80D 实时黑丝/白丝透肉与闪粉调校）、`EyeThroughHair` 刘海透发眉眼、双 Pass 薄纱透明排序、自动眨眼与表情驱动。

---

## 快速上手（AI Agent 驱动资产提取与入库）

本仓库开箱即用，内含 3 套标准 **Agent Skills**（位于 `skills/` 目录），可直接提供给你使用的本地 Coding Agent（兼容支持 `SKILL.md` 的各类 Agent 工具，排除被 `LICENSE` 禁止的主体）：

1. **`skills/deskpet-asset-extract/SKILL.md`**：指导 Agent 检测你本机已安装的游戏客户端（Unity/IL2CPP 或 UE4/UE5），使用开源工具链将网格、骨架、原版贴图通道、材质参数与动画提取至临时工作区。
2. **`skills/deskpet-asset-reconstruct/SKILL.md`**：指导 Agent 用 Blender 无头脚本进行坐标系/缩放归一、剔除外包壳防 T-Pose、剥离物理辅助骨 FCurve 防发束偏转/布料穿脸、按 7 套 Shader 映射贴图通道、生成符合 `pet_manifest.schema.json` 的角色包，并执行 Schema + 单测 + 隔离 `--userdata` 冒烟截帧验收。
3. **`skills/deskpet-shader-onboarding/SKILL.md`**：如需接入新游戏，指导 Agent 新增独立 `DeskPet/AnimeToon_<Game>.shader` 并完成全链路注册与预算核验。

---

## 本地编译（Unity 6000.0.8f1）

1. 使用 **Unity 6000.0.8f1** 打开 `UnityProject/`。
2. 将 `UserData/config.example.json` 复制为 `UserData/config.json`。
3. 在菜单栏或批处理中运行 `Phase0Validator` → `BuildWindows64`，生成 `Builds/DeskPet.exe`。
4. 参考 `UserData/Characters/_example_template/pet.manifest.json` 或直接调用 `skills/` 导入你的角色包。
