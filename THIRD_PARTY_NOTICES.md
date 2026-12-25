# Third-Party Notices

ReAtmo 的原创部分以 GNU Affero General Public License v3.0（AGPL-3.0-only）发布，完整条款见仓库根目录 `LICENSE` 与 `LICENSES/AGPL-3.0.txt`。

## Raymarched Plume Trails

Thanks to deltaaero for cooperating on volume exhaust and cryogenic tank effects. ReAtmo's `Source/ReAtmo/Environment/FlightTrailHistory.cs` adapts selected ideal-gas and entrainment calculations from `PuffPhysics.cs` with the author's permission. ReAtmo uses a bounded initial mixing step and retains the resulting motion in its own camera-independent trail history.

The upstream project is distributed under [CC BY-NC-SA 4.0](https://creativecommons.org/licenses/by-nc-sa/4.0/). [Raymarched Plume Trails project](https://spacedock.info/mod/4618/Raymarched%20Plume%20Trails) · [Upstream PuffPhysics.cs at 9820254](https://github.com/deltaspacesystems-ksp/raymarched-plume-trails/blob/982025403a019a467f32c57182a7b6719fc7c9b2/Source/PuffPhysics.cs)

## Earth cloud climatology

The Earth weather atlas uses [Cloudy Earth](https://science.nasa.gov/earth/earth-observatory/cloudy-earth-85843/) by Jesse Allen and Kevin Ward, NASA Earth Observatory, using data from the MODIS Atmosphere Science Team at NASA Goddard Space Flight Center. ReAtmo reprojects and processes the July 2002 to April 2015 Aqua/MODIS composite, synthesizes cloud structure and encodes the result as vector contours.

## 免责声明

THERE IS NO WARRANTY FOR THE PROGRAM, TO THE EXTENT PERMITTED BY APPLICABLE LAW. EXCEPT WHEN OTHERWISE STATED IN WRITING THE COPYRIGHT HOLDERS AND/OR OTHER PARTIES PROVIDE THE PROGRAM “AS IS” WITHOUT WARRANTY OF ANY KIND, EITHER EXPRESSED OR IMPLIED, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE. THE ENTIRE RISK AS TO THE QUALITY AND PERFORMANCE OF THE PROGRAM IS WITH YOU. SHOULD THE PROGRAM PROVE DEFECTIVE, YOU ASSUME THE COST OF ALL NECESSARY SERVICING, REPAIR OR CORRECTION.
