# Planar Reflections for Flax

面向 Flax 1.13.7015 的 C# 运行时插件。一个 `PlanarReflection` 组件负责渲染一个平面的倒影，`MirrorSurface` 可以把它直接显示在游戏视图中。插件不依赖演示场景、特定模型材质、计算着色器或物理组件。已验证 Windows x64、DirectX 11、SM5。

## 安装

1. 将整个 `PlanarReflections` 文件夹放入宿主项目的 `Plugins` 目录。使用 ZIP 时直接解压到 `Plugins` 下，避免多套一层目录。保留插件的 `Source`、`Content` 和 `.flaxproj` 文件。
2. 在宿主 `.flaxproj` 的 `References` 中保留已有引用并追加插件。只有引擎和此插件时，配置如下。

```json
"References": [
  { "Name": "$(EnginePath)/Flax.flaxproj" },
  { "Name": "$(ProjectPath)/Plugins/PlanarReflections/PlanarReflections.flaxproj" }
]
```

3. 在宿主游戏模块（通常为 `Source/Game/Game.Build.cs`）的 `Setup(BuildOptions options)` 中，在 `base.Setup(options);` 后添加下面一行。

```csharp
options.PublicDependencies.Add("PlanarReflections");
```

4. 重新打开宿主项目并编译脚本。插件管理器应显示 **Planar Reflections**。运行游戏时才创建反射相机。插件工程是模块入口，直接打开宿主工程调试。

## 最小场景

确保场景有透视主相机和可见物体。在原点放置一个空 Actor，按顺序挂上 `PlanarReflection` 和 `MirrorSurface`，保持两个引用为空。将相机放在平面上方并朝下看，按 Play。在原点放一个跨越平面的方块，就可以看到只有上半部分参与反射。

- **水平面**用 Actor 的默认旋转，位置决定平面高度。
- **墙镜**将 X 旋转设为 90°，相机放在镜面 +Z 一侧并朝向镜面。将 `Size` 设为 (300, 200) 得到 3 × 2 米的镜面。
- **斜面**可任意旋转。局部 XZ 定义镜面，局部 +Y 是正面。相机处于背面时停止反射任务。不要在相同深度叠放不透明平面，显示组件本身不需要网格。

## 两个组件

| PlanarReflection 参数 | 作用 |
| --- | --- |
| SourceCamera | 留空跟随主相机。内置显示组件需使用与主视图一致的相机和宽高比 |
| ResolutionScale | 反射宽、高相对主视口的缩放，范围 0.1 到 1，默认 0.75 |
| ReflectionLayers | 默认包含全部层。使用实际镜面网格时将其放到独立层，并从反射中排除以免采样自身 |
| ReflectSky / ReflectShadows | 分别控制天空几何与实时阴影。天空光照独立于天空背景 |
| ClipGeometry | 默认启用。关闭可对比镜面背后物体造成的遮挡 |
| ClipBias | 裁剪平面向背面偏移的厘米数，默认 0.02，过大会漏出背面几何体 |

| MirrorSurface 参数 | 作用 |
| --- | --- |
| Capture | 留空查找同一 Actor 的 PlanarReflection，也可显式赋值 |
| Size | 沿局部 X、Z 轴的全宽、全长，单位为厘米。每个轴的 0 表示无限延伸，尺寸独立于 Actor 缩放 |
| Tint / Reflectivity | 反射颜色乘数和与原场景混合的权重，默认白色和 1 |
| Display | Mirror 显示镜面，Capture 显示未翻转的捕获画面，Compare 左侧原场景、右侧镜面 |

## 使用自定义材质或后处理

只挂 `PlanarReflection` 即可获取 `GPUTexture`。例如在自定义后处理的 `Render` 中绑定反射纹理，并在 `CanRender` 中检查 `capture && capture.IsReady`。

```csharp
context.BindSR(4, capture.Texture); // 对应 HLSL register(t4)
// 完成自己的绘制后解除绑定
context.ResetSR();
```

以主相机屏幕 UV 采样，纵坐标取 `1 - uv.y`。捕获使用 NoPostFx，Flax 1.13 的线性项目在进入色调映射前需要 `sRGBToLinear`。内置显示着色器已经处理颜色空间和主视图投影偏移，见 [PlanarSurface.shader](Source/Shaders/PlanarSurface.shader)。`Texture` 的生命周期由插件管理，禁用组件或相机无效时可为 null。不要从外部销毁纹理，重新启用后重新获取引用。

## 适用范围和排查

- 每个启用且面向相机的捕获组件增加一个场景任务。多个效果使用同一平面时可共用一个捕获。优先通过缩放、层过滤和阴影开关控制成本。
- 内置显示组件在主相机后处理前按场景深度合成，不写回深度。适用于单个可见镜面。多个重叠镜面的深度排序、递归镜像、正交视图、立体视图和编辑器视口预览不在本版范围内。
- 普通场景材质使用几何裁剪。自定义顶点投影以及假定常规线性深度的软粒子、深度淡化需要单独验证。
- [PlanarReflection.cs](Source/PlanarReflections/PlanarReflection.cs) 在 PreRender 中保留斜投影的 Frustum、IP、IVP，同时恢复供级联阴影、CPU 剔除和天空球使用的常规投影与视锥。反射任务禁用 TAA 抖动，不能在裁剪后调用 UpdateCachedData。升级 Flax 时请复测这些矩阵的消费顺序。
- 发布版通过 [ReflectionsPlugin.cs](Source/PlanarReflections/ReflectionsPlugin.cs) 的 GetReferences 声明镜面着色器。若手动删除并重建着色器资产导致 ID 改变，应同步更新 SurfaceShader。
