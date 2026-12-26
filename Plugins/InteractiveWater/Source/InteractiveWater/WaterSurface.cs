using System;
using System.Runtime.InteropServices;
using FlaxEngine;

namespace InteractiveWater;

/// <summary>Depth-aware presentation of a horizontal WaterSimulation. No mesh or mirror required.</summary>
public sealed class WaterSurface : PostProcessEffect
{
    public WaterSimulation Simulation;
    public DirectionalLight Sun;
    [Limit(0, .12f)] public float Wind = .022f;
    /// <summary>Horizontal velocity in world XZ, in cm/s. Does not affect the resting water level.</summary>
    public Float2 RainDrift = new Float2(73, 24);
    [Limit(0, 1)] public float RainOpacity = .46f;
    public Color ShallowColor = new Color(.019f, .25f, .22f);
    public Color DeepColor = new Color(.006f, .067f, .112f);
    [Limit(.1f, 4)] public float Absorption = 1;
    /// <summary>Clip rendering at the outer simulation extent. For a pond also disable InfiniteBuoyancy.</summary>
    public bool Finite;
    /// <summary>Optional borrowed, vertically reflected NoPostFx texture. Null uses a sky gradient.</summary>
    [NoSerialize, HideInEditor] public Func<GPUTexture> ReflectionSource { get; set; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaterData
    {
        public Float4 Lake, Eye, Right, Up, Forward, ProjectionZ, Sun, Weather, Shallow, Deep, RainMotion;
        public Float4 MidPatch, FarPatch, WaveA, WaveB, WaveC;
    }

    private MainRenderTask _main;
    private Shader _shader;
    private GPUPipelineState _pipeline, _rainPipeline;
    private GPUBuffer _drops;
    private bool _rainFailed;

    public override void OnEnable()
    {
        if (!Simulation) Simulation = Actor.GetScript<WaterSimulation>();
        if (!Simulation)
        {
            Debug.LogError("Assign a WaterSimulation or place one on the same actor as WaterSurface.");
            return;
        }
        Location = PostProcessEffectLocation.BeforePostProcessingPass;
        UseSingleTarget = false;
        _shader = Content.LoadAsync<Shader>(WaterPlugin.ShaderId);
        _rainFailed = false;
        _main = MainRenderTask.Instance;
        _main?.AddCustomPostFx(this);
    }

    public override void OnDisable()
    {
        if (_main) _main.RemoveCustomPostFx(this);
        _main = null;
        Destroy(ref _pipeline);
        Destroy(ref _rainPipeline);
        Destroy(ref _drops);
        _shader = null;
    }

    public override bool CanRender()
    {
        return base.CanRender() && _shader && _shader.IsLoaded && Simulation && Simulation.Field;
    }

    // World-space ribbons use the same landing records as the simulation. Hardware clips
    // triangles against the camera. PS_Rain tests the main depth buffer without writing it.
    private unsafe void DrawRain(GPUContext context)
    {
        var rain = Simulation.Rain;
        if (_rainFailed || RainOpacity <= 0 || rain == null || rain.Count == 0) return;
        if (!_rainPipeline)
        {
            var desc = GPUPipelineState.Description.DefaultNoDepth;
            desc.VS = _shader.GPU.GetVS("VS_Rain");
            desc.PS = _shader.GPU.GetPS("PS_Rain");
            desc.CullMode = CullMode.TwoSided;
            desc.DepthClipEnable = true;
            desc.BlendMode = BlendingMode.AlphaBlend;
            _rainPipeline = new GPUPipelineState();
            _drops = new GPUBuffer();
            var buffer = GPUBufferDescription.Structured(rain.Falling.Length, 16, false);
            buffer.Usage = GPUResourceUsage.Dynamic;
            if (_rainPipeline.Init(ref desc) || _drops.Init(ref buffer))
            {
                _rainFailed = true;
                Destroy(ref _rainPipeline);
                Destroy(ref _drops);
                Debug.LogError("Cannot initialize water rain pass.");
                return;
            }
        }
        fixed (Float4* ptr = rain.Falling)
            context.UpdateBuffer(_drops, new IntPtr(ptr), (uint)(rain.Count * sizeof(Float4)));
        context.BindSR(6, _drops.View());
        context.SetState(_rainPipeline);
        context.Draw(0, (uint)(rain.Count * 6));
    }

    public override unsafe void Render(GPUContext context, ref RenderContext frame, GPUTexture input, GPUTexture output)
    {
        var gpu = _shader.GPU;
        if (!_pipeline)
        {
            var desc = GPUPipelineState.Description.DefaultFullscreenTriangle;
            desc.PS = gpu.GetPS("PS_Water");
            _pipeline = new GPUPipelineState();
            if (_pipeline.Init(ref desc))
            {
                Destroy(ref _pipeline);
                context.Draw(output, input);
                return;
            }
        }
        var mirror = ReflectionSource?.Invoke();
        bool captured = mirror && mirror.IsAllocated;
        ref var view = ref frame.View;
        var iv = view.IV;
        var p = view.Projection;
        bool hasMid = Simulation.TryGetCascade(1, out var mid, out var midCenter, out float midSize);
        bool hasFar = Simulation.TryGetCascade(2, out var far, out var farCenter, out float farSize);
        var swell = Simulation.Background;
        var data = new WaterData
        {
            Lake = new Float4((Float3)Simulation.Center, Simulation.Size),
            Eye = new Float4((Float3)view.WorldPosition, Wind),
            Right = new Float4(iv.M11, iv.M12, iv.M13, 1 / p.M11),
            Up = new Float4(iv.M21, iv.M22, iv.M23, 1 / p.M22),
            Forward = new Float4(iv.M31, iv.M32, iv.M33, (float)Time.GameTime),
            ProjectionZ = new Float4(p.M33, p.M43, p.M31, p.M32),
            Sun = new Float4(Sun ? (Float3)(-Sun.Transform.Forward) : Float3.Up, Sun ? 1 : 0),
            Weather = new Float4(Simulation.Field.Width, output.Width, output.Height,
                !captured ? 0 : Graphics.GammaColorSpace ? 1 : 2),
            RainMotion = new Float4(RainDrift.X, RainDrift.Y, Simulation.TickFraction, RainOpacity),
            Shallow = new Float4(ShallowColor.R, ShallowColor.G, ShallowColor.B, Absorption),
            Deep = new Float4(DeepColor.R, DeepColor.G, DeepColor.B, Finite ? 1 : 0),
            MidPatch = hasMid ? new Float4(midCenter.X, midCenter.Z, midSize, mid.Width) : Float4.Zero,
            FarPatch = hasFar ? new Float4(farCenter.X, farCenter.Z, farSize, far.Width) : Float4.Zero,
            WaveA = swell.A,
            WaveB = swell.B,
            WaveC = swell.C
        };
        var cb = gpu.GetCB(1);
        context.UpdateCB(cb, new IntPtr(&data));
        context.BindCB(1, cb);
        context.SetViewportAndScissors(output.Width, output.Height);
        context.SetRenderTarget(output.View());
        context.BindSR(2, input);
        context.BindSR(3, frame.Buffers.DepthBuffer);
        context.BindSR(4, captured ? mirror : input);
        context.BindSR(5, Simulation.Field);
        context.BindSR(10, hasMid ? mid : Simulation.Field);
        context.BindSR(11, hasFar ? far : Simulation.Field);
        context.SetState(_pipeline);
        context.DrawFullscreenTriangle();
        DrawRain(context);
        context.ResetRenderTarget();
        context.ResetSR();
        context.ResetCB();
    }
}
