# ReAtmo 天气与水面：本机使用说明

## 设置

- 在「大气散射 → 合成方式」选择「场景副本」。在「风场与局地环境」开启「雨雪、雨雾与闪电」和「地表积雪与融雪」。关闭积雪不影响飘雪。降水需要有效的体积云层，低温本身不会触发降雪。
- 降水区随天气移动，积雪留在地面。96 km × 96 km 滚动天气场记录湿度和雪量，近处叠加地形高度、坡度和小尺度斑块。离开缓存区域、切换场景或回退时间后不保证保留。雪是深度合成的外观变化，不改变地形碰撞。Parallax 和 Parallax Continued 使用保留更多地形明暗的混合方式，不替换其材质。透明或未写入深度的物体不在覆盖范围内。
- 「水面流体模拟精度」依次为高精度、超高精度、极高精度。近场 48 m 网格分别为 48²/20 Hz、72²/30 Hz、96²/40 Hz；航迹 256 m 网格为 128²/12 Hz、192²/18 Hz、256²/24 Hz。更高精度改善时空采样，不直接放大浪高。「海浪影响当前漂浮载具」是独立的物理开关，默认关。
- 「风场」控制环境风；「风力影响当前载具」另行控制气动力。原版气动只施加估算的有风和无风载荷之差，并限制冲量。该功能不改写其他模组的天气接口。
- 「体积云 → 节能模式」默认目标 60 FPS，根据整帧耗时调节采样。持续超载时先减少步数，再缩小云缓冲；近景天气图精度不随之变化。目标不是锁帧承诺。性能不足时优先用高精度水面，并保持节能模式开启。
- 极光默认按天体匹配 Kerbin、Jool、Earth、Jupiter、Saturn、Uranus、Neptune。到夜侧磁极附近观察。磁极和太阳风使用近似模型，巨行星的紫外辐射用假色显示。

## 云型和年度天气

参考 [Deep-Space 体验站](https://dp.eray.top/) 的云型分类。ReAtmo 用 Unity HLSL 实现，按覆盖度、对流发展和逆温连续混合，不按云型逐层绘制。`CLOUD_LAYER` 下可选 `form` 做固定形态测试，平时省略：

- `morphology = weather`：`stratus`、`stratocumulus`、`humilis`、`mediocris`、`congestus`、`cumulonimbus`、`nimbostratus`、`altocumulus`、`altostratus`、`lenticular`、`anvil`。
- `morphology = cirrus`：`cirrus`、`cirrocumulus`、`cirrostratus`。另有夜光云和辐射雾，不是 `form` 值。

`climate = surface` 用 Kerbin 的行星颜色图调制生成场。`climate = earth` 用地球云图和按游戏 UT 循环的 365.2422 天合成风场、季节变化及热带气旋，不是逐日卫星实况。16K、32K、64K 是经向采样尺度；64K 使用一张随视角移动的 2048² 页实现，不是原生 64K 数据。地图视图用薄层近似，飞行视图在云体中积分太阳光遮蔽。

## 重建和验证

在项目根目录运行。仅在本机原始 DDS 变化后运行 `python build\vectorize-earth.py`（需要 Pillow）。两张 RAV2 是等值线矢量路径，加载时重绘成 16384 × 8192 的双通道纹理，含 mip 约 683 MiB。缺失时地球低云退回程序生成，高云跳过。DDS、预览图和矢量衍生物只限本机，不随模组分发。

1. `.\build\test-render.ps1` 离线测试；可用 `-Only snow-`、`-Only local-dual`、`-Only orbit-shadow`、`-Only aurora-` 分项复查。`snow-bake-*` 是天气场冷暖循环；`snow-clear/fall/settled/parallax` 是独立指定覆盖量的合成测试，不是 Parallax 联机测试。
2. `.\build\build-shaders.ps1` 构建着色器。不要同时启动两个 Unity 构建。
3. 确认游戏已关闭后，`.\build\deploy.ps1 -Configuration Release -LocalEarth` 编译并将插件和本机矢量数据安装到各自目录，不改 `settings.cfg`。
