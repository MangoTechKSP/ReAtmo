# Third-Party Notices

ReAtmo 的原创部分以 GNU Affero General Public License v3.0（AGPL-3.0-only）发布，完整条款见仓库根目录 `LICENSE` 与 `LICENSES/AGPL-3.0.txt`。

## ProceduralLensFlares

- 项目：ProceduralLensFlares — Real-time HDR lens flare shaders for Kerbal Space Program
- 源码：https://github.com/Benzobean1/ProceduralLensFlares
- 作者：Benjamin Clift（Benzobean1）
- 版权：Copyright (C) 2026 Benjamin Clift
- 许可证：GNU General Public License v3.0 or later（GPL-3.0-or-later）
- 许可证副本：`LICENSES/GPL-3.0.txt`（GNU GPL v3.0 标准文本）

ReAtmo 的太阳耀斑相关源码引用了 ProceduralLensFlares 项目的部分源码，并保留了上述版权与许可证声明。主要涉及的 ReAtmo 文件：

- `Source/ReAtmo/Flares/SunFlareFeature.cs`：太阳耀斑渲染特性的接入与样式配置。
- `Source/ReAtmo/RenderCore/SunFlare.cs`：耀斑样式、视角、可见性与投影参数计算。
- `UnityProject/Assets/ReAtmo/Shaders/Sun/SunFlare.shader`：太阳耀斑着色器表现，包括光晕、衍射星芒、光环、变形宽银幕条纹与程序化鬼影。

上游项目的版权与许可证条款归原作者所有。GPLv3-or-later 条款适用于涉及 ProceduralLensFlares 的部分；其免责声明与责任限制同样适用。本仓库中的 GPLv3 文本来源于 https://www.gnu.org/licenses/gpl-3.0.txt ，未作修改。

## 免责声明

THERE IS NO WARRANTY FOR THE PROGRAM, TO THE EXTENT PERMITTED BY APPLICABLE LAW. EXCEPT WHEN OTHERWISE STATED IN WRITING THE COPYRIGHT HOLDERS AND/OR OTHER PARTIES PROVIDE THE PROGRAM “AS IS” WITHOUT WARRANTY OF ANY KIND, EITHER EXPRESSED OR IMPLIED, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE. THE ENTIRE RISK AS TO THE QUALITY AND PERFORMANCE OF THE PROGRAM IS WITH YOU. SHOULD THE PROGRAM PROVE DEFECTIVE, YOU ASSUME THE COST OF ALL NECESSARY SERVICING, REPAIR OR CORRECTION.
