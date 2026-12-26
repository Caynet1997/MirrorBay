# Interactive Water

Flax 1.13.7015 的独立水面插件，使用 C# 和计算着色器。只依赖 Flax。可以只运行波动、单独显示水面，也可以接收宿主提供的平面反射纹理。

## 接入项目

1. 将此目录放到宿主的 `Plugins/InteractiveWater`。保留 `Content/Shaders/Water.flax` 和对应的 `Source/Shaders/Water.shader`。
2. 在宿主的 `.flaxproj` 的 `References` 数组中追加下列项，保留已有的引擎引用。

```json
{ "Name": "$(ProjectPath)/Plugins/InteractiveWater/InteractiveWater.flaxproj" }
```

3. 在宿主游戏模块的 `Game.Build.cs` 的 `Setup` 中调用 `base.Setup(options)` 后，添加模块依赖。

```csharp
options.PublicDependencies.Add("InteractiveWater");
```

4. 在有主透视相机的场景中放一个空 Actor，依次挂上 `WaterSimulation` 和 `WaterSurface`。Actor 的 Y 坐标定义静水位，XZ 定义网格原点，旋转和缩放不参与计算。相机需要在水面上方。将 `RainPerSecond` 调到 180 后按 Play，可以直接观察雨滴和波纹。无需水面网格。
5. 要让物体搅动水面，给移动 Actor 挂 `WaterInteractor`，将 `Water` 指向模拟组件，设置接触半径。对受重力影响的动态 RigidBody 勾选 `Buoyancy` 后开启浮力。要让物体跟随局部波高，再打开模拟组件的 `Readback`。

直接从源码目录复制时，可跳过 `Cache`、`Binaries` 和 IDE 自动生成的文件。水面插件不读取键盘或鼠标。快捷键、射线拾取和拖动弹簧属于宿主。

## 级联波场和相机跟随

MirrorBay 的 `Bay.scene` 开启 `Cascaded`、`FollowCamera`、`Readback` 和 `InfiniteBuoyancy`，将 `SourceCamera` 指向演示相机，`SimulationSize` 设为 2400，`SwellHeight` 设为 4。按 **P** 启用水面。其他项目新挂的模拟组件默认使用单层、固定的 60 米网格，背景波幅为零。

- `SimulationSize` 是近层边长，单位为厘米。中层和远层的边长分别是近层的 8/3 和 16/3 倍。演示场景对应 24、64、128 米的同心水域。各层独立对齐到整数网格，中心可能相差半个粗网格左右。
- [WaveWindow](Source/InteractiveWater/WaveWindow.cs) 以 Actor 为原点，按相机世界 XZ 移动。旋转或升降相机不会平移波场。未指定相机时使用主相机，暂时找不到相机时保留已有位置。不要把水面 Actor 挂到相机下面。移动 Actor 的 XZ 或调整边长会重置网格。
- [WaveCascade](Source/InteractiveWater/WaveCascade.cs) 为每层维护双缓冲、环形偏移和独立回读。先限制逻辑邻居，再转换为存储坐标，波纹不会绕到对边。相机跨格时从外到内更新新进入的条带。外层清零，内层从上一级插值取回波高、速度和泡沫。即使相机一次移出整个近层，只要粗层仍覆盖原位置，就有机会恢复低频扰动。
- 求解从内向外进行。细层中心区域经过滤波后传给粗层，细层边缘受粗层驱动。显示与浮力按相同的空间权重混合各层，距中心达到半边长的 72% 时开始过渡，96% 时完成。最外层向背景波渐隐。离开最外层的局部扰动不会永久保存。
- `Center`、`Size`、`CellSize` 和 `Field` 指向近层。`OuterCenter`、`OuterSize` 和 `Contains(point)` 表示交互边界。`CellSizeAt(point)` 返回当前位置主导层的格距。通过 `CascadeCount` 及 `TryGetCascade(index, out field, out center, out size)` 可按从细到粗的顺序获取各层，索引从 0 开始。连续纹理的坐标为 `(worldXZ - center.XZ) / size + 0.5`，无需再加环形偏移。

## 远景与区域外浮力

[Swell](Source/InteractiveWater/WaterSample.cs) 计算三组方向不同、波长分别为 14.5、8.1、4.35 米的长波。CPU 和着色器共用波向、振幅和相位。相机平移、波场滚动和重置不会改变长波的世界位置。`SwellHeight` 控制三个振幅之和，单位为厘米。远景按每个像素覆盖的波长过滤细节，减轻地平线附近的闪烁。

`InfiniteBuoyancy` 让开启浮力的物体在交互区域外继续随长波升降，阻力使用物体相对水流的速度。区域外不分配额外纹理，也不产生冲击或尾流。关闭 `Readback` 仍可采样背景波。模拟停用时，`FloatWhenDisabled` 让物体按静水位继续漂浮。固定池塘可关闭 `FollowCamera` 和 `InfiniteBuoyancy`，并勾选 `WaterSurface.Finite` 将显示限制在最外层。

## 交互 API

坐标和距离以厘米为单位。下面的 `waves` 指向正在运行的 `WaterSimulation`，`point` 是世界坐标。

```csharp
// 点击时执行一次。正速度将水面向下压，负速度向上抬。
waves.Splash(point, radius: 86, speed: 345);

// 每条移动轨迹使用独立实例，在按下时创建或重用。
var stroke = new InteractiveWater.WaterStroke();
stroke.Move(waves, point, radius: 61, speed: 135);
// 移动时重复调用 stroke.Move，传入新的世界坐标。
// 松开、传送或丢失命中时调用 stroke.End()。

var sample = waves.SampleAt(point);
float surfaceY = sample.Height;        // 世界 Y，厘米
var normal = sample.Normal;            // 单位法线
var flow = sample.Velocity;            // 世界速度，厘米每秒
```

- `Splash` 忽略 Y。超出 XZ 模拟范围、组件未运行或本步队列已满时返回 false。每步最多 86 个外部冲击，另留 10 个雨滴位置。冲击按世界坐标投影到覆盖落点的各层。每层将半径限制在 3 格与该层边长的 9.375% 之间，小于 3 格时按面积减弱强度。半径达到 6 格的点击使用双尺度压力分布，中心和外环叠加后仍以离散拉普拉斯注入。
- `WaterStroke.Move` 沿运动方向生成带弧度的压力分布，按半径的 23% 补点，最小间隔为一格。按间距缩放每次扰动，避免加密采样后总强度翻倍。首点和静止点不施力。每段最多约 36 个点。使用 `End()` 断开路径，避免跨越两次交互。
- `WaterInteractor` 以球体近似物体的入水体积。接触水面时按竖直速度触发冲击，平移时按水平速度产生尾流。`Lift` 为水与物体的密度比，2 对应静止时浸没一半体积。`Mooring` 设置水平系泊强度，0 表示自由漂浮。`FloatWhenDisabled` 允许演示场景关闭波动后继续按静水位计算浮力。
- `ResetWaves()` 清空各层扰动、待处理冲击、在途雨滴和旧回读，保留降雨设置和背景波相位。要恢复静水，将 `RainPerSecond`、`SwellHeight` 和显示组件的 `Wind` 都设为 0，再调用重置。
- `SampleAt` 合并背景波和各层局部扰动。可单独调用 `HeightAt`、`NormalAt`、`VelocityAt`，或用 `BackgroundAt` 只取解析长波。水平速度来自背景波，竖直速度同时包含局部扰动。纯视觉的高频风纹不进入物理采样。
- 开启 `Readback` 时，每层每隔至少三个模拟步提交一次 128 × 128 的波高和竖直速度，读取上一次的结果。使用固定在世界坐标的完整采样块，丢弃滚动后失效的数据。缺失细层时使用粗层，全部缺失时使用背景波。`HasSamples` 表示近层已有回读。物理采样经过降采样且存在延迟，细小波峰与显示可能不同。

## 降雨

`RainPerSecond` 按模拟时间生成雨滴，范围为 0 到 600。级联模式用中层分布落点，单层模式使用唯一的网格。开启时预先填充两秒的下落轨迹。将雨量改为 0 后，已有雨滴会继续落下，最长约两秒。先停雨再调用 `ResetWaves()` 可立即清空。只想保留水面雨点时，设 `WaterSurface.RainOpacity = 0`。

[RainField](Source/InteractiveWater/RainField.cs) 为每滴雨记录落点、大小和剩余步数。雨丝沿世界 Y 轴下落，`RainDrift` 控制世界 XZ 平移速度，单位是厘米每秒。显示组件根据相机投影生成细长三角形，使用主视图深度和波高遮挡。雨滴落到静水位时，在同一个位置产生波源。相机移动不会重排轨迹。窗口滚动时，保留区域中的雨滴继续落向原来的世界坐标。离开范围的雨滴循环到新进入的区域。

不透明场景深度只控制可见性。插件没有屋顶拦雨、岸线碰撞、雨影或透明材质遮挡检测。雨丝仅在主视图合成，不进入反射相机。

## 波场精度与性能

`WaterSimulation.Resolution` 和 `Cascaded` 在启用时生效。运行中切换需重新启用模拟组件，现有扰动会清空。下表以演示场景的 24 / 64 / 128 米为例，分辨率列为每张方形纹理的边长。每层有三张 RGBA16F 纹理。显存估算不含反射、其他缓冲、回读和驱动开销。

| 档位 | 近 / 中 / 远分辨率 | 近 / 中 / 远格距（cm） | 三级主纹理 | 单层主纹理 |
| --- | --- | --- | --- | --- |
| Low | 512 / 512 / 256 | 4.69 / 12.50 / 50 | 13.5 MiB | 6 MiB |
| Medium | 768 / 768 / 512 | 3.13 / 8.33 / 25 | 33 MiB | 13.5 MiB |
| High（默认） | 1024 / 1024 / 512 | 2.34 / 6.25 / 25 | 54 MiB | 24 MiB |

固定步长为 60 Hz，每帧最多补六步。默认波速为 3 米每秒。九点差分减弱不同传播方向的误差。波速提高或区域缩小时，各层每步独立拆为最多六个子步，超出稳定范围的速度会被限制。每个冲击只在首个子步施加一次。`Damping` 控制衰减。每块 32 × 32 的网格通过位掩码筛选附近冲击，避免对每一格遍历全部雨滴和尾流事件。

全网格用四阶差分计算坡度，近处再用 Catmull-Rom 插值重建波形。远处按每像素覆盖的网格数量逐渐过渡到双线性采样，并减弱高频坡度。陡坡的折射偏移有限幅，泡沫主要由强冲击和波峰曲率驱动。

冲击取局部压力分布的离散拉普拉斯，形成下凹中心和上升外环。边界通过速度阻尼减弱反射，弱恢复力抑制长期偏移。半精度和高度限幅仍会带来误差。局部扰动限幅为正负 24 厘米，背景长波另计。该模型不模拟破碎浪、岸线阻挡或真实三维排水。

只需要波场时，可以省略 `WaterSurface`。模拟仍需可用的 GPU、计算着色器和渲染回调。`Field` 是借用的纹理，RG 存放法线的 XZ 斜率，B 存放局部扰动高度，A 存放泡沫。禁用或重置后请重新获取，不要从外部销毁。

`WaterSurface` 使用主画面深度合成折射、吸收和反射。未赋值时在反射方向上采样程序化天空渐变。`Finite` 可将显示限制在模拟范围内。默认显示延伸至范围外，只有模拟区域响应交互。`Wind` 只影响视觉法线。可调整 `ShallowColor`、`DeepColor`、`Absorption` 和 `Sun`。

宿主若已有平面反射组件，可以在启用时提供纹理获取函数，在停用时清除引用。下例中的 `reflection` 由宿主管理。

```csharp
waterSurface.ReflectionSource = () => reflection ? reflection.Texture : null;
// 宿主停用时清除
waterSurface.ReflectionSource = null;
```

输入应为同一水平面和主相机的 NoPostFx 捕获，着色器处理 V 翻转和颜色空间。反射平面仍按静水位裁剪。当前显示支持水上透视主相机，不提供水下视图、正交视图或多个重叠水面的排序。
