# Mirror Bay · Flax 平面反射演示

![Mirror Bay 平面反射](Preview.png)

用 Flax 1.13.7015.2 打开 `MirrorBay.flaxproj`，加载 `Content/Bay.scene`，按 Play。默认展示清晰的水平镜面。按 **V** 查看竖直墙镜，按 **Tab** 对比合成前后的画面。编辑器场景视口直接显示原始几何体。

核心功能位于 [PlanarReflections 插件](Plugins/PlanarReflections/README.md)。将其整个目录复制到另一个 Flax 项目即可按说明接入。海湾场景、按键、浮标及水波代码都留在宿主项目。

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
- **Water** 上的 [WaterSurface](Source/Game/WaterSurface.cs) 是可选的纹理使用示例。默认关闭，不分配高度场、计算着色器缓冲或浮力回读纹理。切换水面时复用同一个反射任务。

## 可选的交互水面

按 **P** 在水平镜面和交互水面之间切换。水面模式下，鼠标左键点击或拖动制造波纹，空格抛起浮标，**R** 开关降雨。直接按 R 也会进入水面模式。离开水面模式会关闭降雨并释放模拟资源。

水面采用 512 × 512 高度场，按 60 Hz 步进，通过主画面深度进行折射，物理脚本读取降采样水位。只支持水上透视相机和水平水面，要求 GPU 支持计算着色器。持续降雨可能引起模拟水位下偏，反射裁剪仍使用设定平面。

## 构建与回归测试

使用 Game Cooker 的 Development / Windows 64bit 预设，保留完整的 `Output/Win64` 目录。在工程目录下任选一种测试。两种模式都会自动退出，断言失败时退出码为非零。

```powershell
& '.\Output\Win64\Mirror Bay.exe' -windowed -d3d11 -mute -mirrorcheck
& '.\Output\Win64\Mirror Bay.exe' -windowed -d3d11 -mute -baycheck
```

[测试代码](Source/Game/BayDemo.Checks.cs) 检查插件注册、无水波运行、投影和裁剪、天空及阴影开关、分辨率、平移、倾斜、竖直、背面和禁用后恢复。`-baycheck` 还验证水面共用反射纹理、高度回读及返回镜面。独立程序在 `Output/Win64/Checks` 中生成对照截图。请人工对比 Reflection、Unshadowed、NoSky 和 Unclipped，矩阵断言不能代替最终画面检查。

已验证 Windows x64 / DirectX 11。使用 `Tools/Pack-PlanarReflections.ps1` 可单独生成 `Output/PlanarReflections.zip`，不包含演示资源或编译缓存。
