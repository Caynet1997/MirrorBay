# Mirror Bay · Flax 交互水面

![Windows x64 实机画面](Preview.png)

使用 Flax 1.13.7015.2 打开 `MirrorBay.flaxproj`，加载 `Content/Bay.scene` 后按 Play。水面在播放时由主相机的渲染效果绘制，场景编辑视口会直接显示水底。项目使用 C#、HLSL 和 Flax 内置模型，无需修改引擎。Windows x64 版本使用 DirectX 11 和 Shader Model 5。

## 操作

| 按键 | 功能 |
| --- | --- |
| 鼠标左键 | 点击或拖过水面，连续施加冲量 |
| 按住鼠标右键 | 旋转视角 |
| W / A / S / D | 前后和左右移动 |
| Q / E | 降低和升高镜头 |
| F | 回到初始机位 |
| 空格 | 抛起三个浮标，观察入水、尾迹和浮力 |
| R | 开关降雨 |
| M | 在水面合成图和反射相机视图之间切换 |
| H | 单独开关反射相机的阴影 |
| Esc | 退出独立程序 |

**验证反射**时，先按 M 查看镜像相机。天空、云和灯塔应可见，浮标底部、桥桩的水下部分和水底应消失。再按 H，对比桥梁下方、桥柱和礁石的阴影。回到主视图后，水下的石块和浮标下半部仍可透过水面看到。

## 工作原理

- [PlanarMirror.cs](Source/Game/PlanarMirror.cs) 在主任务之前渲染一次镜像场景，输出半精度浮点颜色。镜像相机保留水平轴，因此合成时只需反转 V 坐标。
- 在反射任务的 `PreRender` 回调里，脚本将水平面变换到镜像相机空间，按当前深度方向构造斜近裁剪面。GPU 统一裁掉水下几何体。主相机仍能看到水下部分，用于折射。
- 在 Flax 1.13 中，几何绘制使用 `Frustum.Matrix`，位置重建使用 `IP` 和 `IVP`。这三者保留斜投影。脚本恢复常规 `Projection`、`NonJitteredProjection` 和 `CullingFrustum`，供级联阴影、CPU 剔除和天空球定界使用。反射相机使用 `NoPostFx`，避免 TAA 抖动覆盖斜投影。请勿在该回调之后调用 `UpdateCachedData()`。升级引擎时需复测矩阵更新顺序。
- [WaterSurface.cs](Source/Game/WaterSurface.cs) 在后处理前读取主画面和原始深度。水面着色器根据投影矩阵还原深度，拒绝把岸边前景拉进水里的折射采样，并按水下光程、表面法线、菲涅耳权重和泡沫合成。反射任务使用 NoPostFx，按本项目的线性颜色空间设置将结果转回线性颜色。
- [BayWater.shader](Source/Shaders/Water/BayWater.shader) 采用 512 × 512 双缓冲高度场，按 60 Hz 模拟阻尼波，边缘吸收，另有法线和降采样计算。每四个渲染帧取一次之前的 128 × 128 GPU 数据供 [Buoy.cs](Source/Game/Buoy.cs) 使用。浮标依据球体浸水体积、重力和水阻运动。
- [BayDemo.cs](Source/Game/BayDemo.cs) 处理镜头和鼠标。降雨由屏幕雨丝和世界空间随机冲量共同表现。自定义脚本可用 `water.Splash(worldPosition, radius, speed)` 注入波纹，用 `water.HeightAt(worldPosition)` 查询近似水位。长度单位为厘米。

## 扩展场景

在 Water 节点上调整 `ReflectionScale`、`SimulationSize`、`WaveSpeed`、`Wind` 和 `RainPerSecond`。默认反射分辨率为主画面宽高各 75%。默认模拟区域是以 Water 为中心的 60 × 60 米正方形，区域外仍绘制水面和远处倒影。水位由 Water 的世界 Y 坐标决定。

新增穿过水面的模型时，直接使用其原有的普通表面材质即可，无需添加水面裁剪节点或脚本。`ReflectionLayers` 默认包含所有层，包括 `Submerged`。可以按需排除整层物体以减少绘制。场景中的 [Harbor.flax](Content/Materials/Harbor.flax) 只提供颜色、发光和粗糙度。

本示例针对单个水平水面和水上透视相机。裁剪沿 Water 的平均水位进行，不随每个波峰起伏。自定义顶点投影可能绕过相机裁剪，依赖标准深度线性化的软粒子和深度淡化效果需要单独验证。水面通过屏幕空间合成，不写回主深度。镜头外的水下细节无法通过屏幕折射获取。CPU 水位查询会有若干帧延迟。

## 构建与复测

在 Flax 的 Game Cooker 选择 Development 和 Windows 64bit，输出到 `Output/Win64`。运行时请保留整个目录。独立开发版可以在项目目录下运行以下 PowerShell 命令，自动测试结束后程序退出。

```powershell
& '.\Output\Win64\Mirror Bay.exe' -windowed -d3d11 -mute -baycheck
```

`Output/Win64/Checks` 中的 Bay、Splash、Reflection、Unshadowed、Rain、Moved 六张截图分别用于检查初始画面、水波、反射阴影对照、降雨和移动后的半分辨率反射。测试还会检查高度回读、反射纹理宽度和渲染后的矩阵。开关阴影、移动镜头以及临时升高水位 45 厘米后，水线上下各 10 厘米的测试点应分别保留和裁掉，常规剔除与阴影投影应保留水下测试点。检查失败时程序返回非零退出码。
