# ReAtmo

**为《坎巴拉太空计划》（Kerbal Space Program）打造的全新视觉模组，致力于呈现顶尖的大气、云层、天气与光学表现。**

当前版本：1.1.2。ReAtmo 面向 KSP 1.12.x，是一套从渲染方向到天气系统均以全新思路构建的视觉方案。它替换并扩展了游戏原版的大气与天空表现，在飞行、轨道与地面视角中呈现体积云、实时天气、降水、极光和暮曙光等效果。

## 视觉特色

- **大气与光照**：物理风格的大气散射、透射率与多次散射查找表；日晕、极光、暮曙光、丁达尔光柱与太阳耀斑。
- **体积云与平面云**：两套云层表示并存，按高度与画质设置协同工作，在云层边缘、受光与阴影中保留丰富层次。
- **实时天气场**：锋面、气旋、云系分布、降水与台风等天气过程，让天空随时间和地点变化。
- **降水与表面反馈**：雨、雪、地面积水与积雪、镜头上的水滴与积雪，以及融雪与再蒸发。
- **可调的画面风格**：提供大气与云层参数预设，可在游戏内调整并保存到 `settings.cfg`。

## 兼容性

- 目标平台为 **Windows** 上的 **KSP 1.12.x**；当前构建流程产出的着色器包为 `reatmo-windows.bundle`。
- 不依赖 Harmony。
- 推荐搭配 **KSPCommunityFixes**。
- **与以下模组不兼容**：Scatterer、EnvironmentalVisualEnhancements（EVE）、StockVolumetricClouds、StockScatterConfigs、FAR。使用 ReAtmo 前请移除或禁用它们。
- 尚未完成与 Deferred 的完整兼容测试，启用前请留意。

## 安装

安装包会将内容放在 `GameData/ReAtmo/` 下。安装步骤如下：

1. 从 [Releases](https://github.com/MangoTechKSP/ReAtmo/releases) 下载最新的 `ReAtmo-<版本>.zip`，或按下文自行构建打包。
2. 将压缩包内的 `GameData/ReAtmo` 文件夹复制到 KSP 安装目录的 `GameData` 下；也可以直接把压缩包解压到 KSP 根目录。
3. 启动游戏，在 ReAtmo 设置页中调整画面与性能选项。

> 本开源仓库不包含 `GameData/`、`Resources/` 和成品安装包，请勿直接从仓库源码目录复制到游戏中。仓库面向源码审阅、编译与二次开发；普通玩家请使用发布包。

## 从源码构建

构建环境需要 Windows、.NET Framework 4.7.2 开发工具、Visual Studio 2019 或更高版本（或对应的 .NET SDK），以及 Unity 2019.4.18f1c1（用于生成着色器包和离线渲染测试）。

仓库只公开源代码、构建脚本和开源同步工具。`GameData/` 中的发布配置与本地化、`Resources/` 中的制作资源、二进制产物以及成品压缩包不在仓库中；要得到可安装的完整模组，需在自己的开发环境中准备这些内容。

```powershell
# 1. 编译插件。将 KspRoot 换成你的 KSP 安装目录
dotnet build .\Source\ReAtmo\ReAtmo.csproj -c Release "-p:KspRoot=D:\Kerbal Space Program"

# 2. 重建 Windows 着色器包。修改 .shader / .hlsl 后必须重新执行
.\build\build-shaders.ps1 -Unity "D:\Program Files\2019.4.18f1c1\Editor\Unity.exe"

# 3. 可选：离线渲染测试（需要显卡，输出到 build\render-test）
.\build\test-render.ps1 -Unity "D:\Program Files\2019.4.18f1c1\Editor\Unity.exe" -Only climate-kerbin

# 4. 打安装包。读取已编译的 Release DLL、着色器产物与本地 GameData\ReAtmo 配置
.\build\package.ps1
```

`build-shaders.ps1` 与 `test-render.ps1` 的默认 Unity 路径是 `D:\Program Files\2019.4.18f1c1\Editor\Unity.exe`，路径不同时请显式传入 `-Unity`。`package.ps1` 不会代替编译，执行前请先完成插件编译与着色器打包，并确保本地 `GameData\ReAtmo\Configs` 与 `Localization` 完整。

## 目录结构

- `Source/ReAtmo/`：C# 插件、渲染核心、天气与环境系统、配置导入器。
- `UnityProject/`：着色器工程与离线渲染测试。
- `build/`：构建、着色器打包、离线测试与发布压缩脚本。
- `OpenSourceTool/`：一键开源、合并、备份与恢复工具。
- `LICENSE`：项目许可证。完整许可证文本与第三方声明另见 `LICENSES/`、`THIRD_PARTY_NOTICES.md`。

未纳入公开仓库的本地目录：`GameData/`（游戏内配置与本地化）、`Resources/`（本地制作资源与参考资料），以及所有已打包的 zip、插件 DLL、着色器 bundle 等二进制产物。

## 一键开源与同步工具

项目附带 `OpenSourceTool\ReAtmo开源工具.bat`。双击即可打开菜单，使用一键开源、一键合并、手动备份、手动恢复等功能。它按白名单将本地源码、配置脚本与文档**直接上传或覆盖到仓库中的现有路径**；合并时**先自动备份，再把远程改动直接写回本地现有文件**。`GameData` 与 `Resources` 被硬性排除，不会上传、也不参与备份恢复。

详细说明见 [OpenSourceTool 使用说明](OpenSourceTool/使用说明.md)。

## 许可证

ReAtmo 以 **GNU Affero General Public License v3.0（AGPL-3.0-only）** 发布。你可以使用、修改和分发本项目，但分发修改版时必须按相同许可证公开对应源码；通过网络向用户提供修改版服务时同样适用该要求。完整法律条款见 [LICENSE](LICENSE)，副本见 `LICENSES/AGPL-3.0.txt`。本项目按“现状”提供，不附带任何明示或暗示的担保。

## 第三方致谢与源码引用

### ProceduralLensFlares

ReAtmo 的太阳耀斑（Sun Flare）相关源码引用了 **[ProceduralLensFlares](https://github.com/Benzobean1/ProceduralLensFlares)** 项目的部分源码，并在此致谢原作者 **Benjamin Clift（Benzobean1）**。

- 上游版权：Copyright (C) 2026 Benjamin Clift
- 上游许可证：GNU General Public License v3.0 or later（GPL-3.0-or-later）
- 涉及 ReAtmo 的太阳耀斑相关实现，主要包括：
  - `Source/ReAtmo/Flares/SunFlareFeature.cs`
  - `Source/ReAtmo/RenderCore/SunFlare.cs`
  - `UnityProject/Assets/ReAtmo/Shaders/Sun/SunFlare.shader`

ProceduralLensFlares 的版权与许可证条款归原作者所有；其 GPLv3-or-later 条款适用于涉及该项目的部分。GPLv3 全文见 `LICENSES/GPL-3.0.txt`，完整第三方声明见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。
