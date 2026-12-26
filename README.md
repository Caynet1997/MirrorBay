# Mirror Bay · Flax 平面反射演示

![Mirror Bay 平面反射](Preview.png)

用 Flax 1.13.7015.2 打开 `MirrorBay.flaxproj`，加载 `Content/Bay.scene`，按 Play。默认展示清晰的水平镜面。按 **V** 查看竖直墙镜，按 **Tab** 对比合成前后的画面。编辑器场景视口直接显示原始几何体。

核心功能位于 [PlanarReflections 插件](Plugins/PlanarReflections/README.md)。[InteractiveWater 插件](Plugins/InteractiveWater/README.md) 提供可选的水面模拟与显示。两个插件分别只引用引擎，可独立接入其他项目。海湾场景、镜头和输入代码保留在宿主。

## 验证反射

| 操作 | 观察内容 |
| --- | --- |
| V | 在水平面与有边界的墙镜之间切换，同时切换观察机位 |
| Tab | 分屏，左侧显示原场景，右侧显示镜面。再次按下返回 |
| M | 查看反射相机的原始输出，再次按下返回镜面 |
| C | 开关斜近裁剪。水平镜面关闭裁剪后，水底会挡住倒影 |
| H | 开关反射阴影。观察栈桥底部、支柱、礁石和灯塔 |
| K | 开关反射天空。云是场景模型，关闭天空后仍可见 |
| F1 | 显示或隐藏按键提示。青色表示已启用，橙色表示已关闭 |
| 右键拖动、WASD、Q / E | 转动、移动和升降相机 |
| F / Esc | 返回当前模式的初始机位 / 退出独立程序 |

## 项目结构

- 场景中的 **Planar mirror** 使用 [PlanarReflection](Plugins/PlanarReflections/Source/PlanarReflections/PlanarReflection.cs) 生成反射纹理。[MirrorSurface](Plugins/PlanarReflections/Source/PlanarReflections/MirrorSurface.cs) 用深度测试合成镜面。默认按主画面宽高的 75% 捕获，只有一个额外的场景渲染任务。
- [BayDemo](Source/Game/BayDemo.cs) 负责机位、模式和快捷键。[ReflectionOverlay](Source/Game/ReflectionOverlay.cs) 绘制提示。复用插件时无需携带它们。
- **Water** 上的 [WaterSimulation](Plugins/InteractiveWater/Source/InteractiveWater/WaterSimulation.cs) 负责 GPU 波场和可选的高度回读。[WaterSurface](Plugins/InteractiveWater/Source/InteractiveWater/WaterSurface.cs) 负责画面合成。两者默认关闭，进入水面模式后共用现有的反射纹理。
- 三个浮标使用 [WaterInteractor](Plugins/InteractiveWater/Source/InteractiveWater/WaterInteractor.cs) 计算浮力、入水冲击和尾流。关闭水面时只保留静水位浮力和系泊力，不分配波场资源。

## 可选的交互水面

![Mirror Bay 开启交互水面后，波纹掠过灯塔和栈桥的倒影](WaterPreview.png)

按 **P** 进入水面模式。试着在灯塔倒影附近点击一次，沿水面拖出一条曲线，再拖动红色浮标并松手。浮标会受惯性和系泊力影响，回到原位的过程中产生尾流。

| 操作 | 效果 |
| --- | --- |
| 左键点击 / 拖过水面 | 单次冲击 / 按距离连续生成波纹，按住不动不会重复施力 |
| Shift + 点击或拖动 | 增大扰动半径和强度 |
| 按住浮标拖动 | 通过水平弹簧力牵引浮标，松开后自由运动 |
| 空格 | 抛起浮标，观察落水和回弹 |
| R | 切换世界空间降雨。停雨后，空中的雨滴会继续落下约两秒 |
| X | 停雨并清除局部扰动，保留背景长波。运动中的物体仍会产生新的波纹 |
| P | 返回水平镜面，释放波场、冲击缓冲和回读资源 |

水面使用 **24、64、128 米** 三层方形波场，按整格跟随相机。近处保留细小波纹，中远层传递范围更大的扰动。试着在浮标旁制造波纹，再用 **A / D** 横移观察。离开最外层后，物体继续随世界空间长波漂浮，局部冲击和尾流停止生成。按 **F** 返回初始机位。

[宿主交互代码](Source/Game/BayDemo.Water.cs) 根据水高修正鼠标射线交点，不检查场景模型遮挡。水面要求水上透视相机和支持计算着色器的 GPU。反射裁剪仍使用静水位。默认 High 档的三级主纹理约占 54 MiB，可切换 Medium 或 Low 降低开销。参数和采样 API 见[水面接入说明](Plugins/InteractiveWater/README.md)。

## 构建与回归测试

使用 Game Cooker 的 Development / Windows 64bit 预设，保留完整的 `Output/Win64` 目录。在工程目录下任选一种测试。两种模式都会自动退出，断言失败时退出码为非零。

```powershell
& '.\Output\Win64\Mirror Bay.exe' -windowed -d3d11 -mute -mirrorcheck
& '.\Output\Win64\Mirror Bay.exe' -windowed -d3d11 -mute -baycheck
```

[测试代码](Source/Game/BayDemo.Checks.cs) 检查插件注册、无水波运行、投影和裁剪、天空及阴影开关、分辨率、平移、倾斜、竖直、背面和禁用后恢复。`-baycheck` 还检查共用反射纹理、越界冲击、波高回读、重置、拖动采样、关闭显示时继续模拟、断开反射后的水面、三级波场与回读、相机跨格移动、粗层回填、远距离传送、区域外浮力和资源释放。相机移动检查会在测试模式下回读一次完整的可见波场，以核对冲击的世界位置。独立程序在 `Output/Win64/Checks` 中生成对照截图。请人工对比 Reflection、Unshadowed、NoSky 和 Unclipped。Rain 和 RainSide 记录横移前后的降雨，Wake 记录弧线拖动的尾流，OpenWater 记录远离海湾后的远景水面。检查雨丝是否被灯塔与栈桥遮挡、转弯处的水纹是否连续。

已验证 Windows x64 / DirectX 11。使用 `Tools/Pack-PlanarReflections.ps1` 可单独生成 `Output/PlanarReflections.zip`，不包含演示资源或编译缓存。
