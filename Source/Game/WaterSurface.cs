using System;
using System.Runtime.InteropServices;
using FlaxEngine;
using Random = System.Random;

namespace MirrorBay;

/// <summary>GPU height field and depth-aware water composite. Attach once, to the water level actor.</summary>
public class WaterSurface : PostProcessEffect
{
    public Shader WaterShader;
    public Camera Viewer;
    public DirectionalLight Sun;
    public LayersMask ReflectionLayers = new LayersMask(uint.MaxValue);
    [Limit(0.25f, 1f)] public float ReflectionScale = .75f;
    public bool ReflectShadows = true;
    [Limit(0, .12f)] public float Wind = .025f;
    [Limit(0, 500)] public float RainPerSecond = 0;
    [Limit(2000, 20000)] public float SimulationSize = 6000;
    [Limit(10, 420)] public float WaveSpeed = 290;
    public bool InspectMirror;
    public float LevelY => Actor.Position.Y;
    internal PlanarMirror Mirror { get; private set; }

    // The shader uses one 16-byte record per impulse and nine float4 constants.
    [StructLayout(LayoutKind.Sequential)]
    private struct WaterData
    {
        public Float4 StepData, Lake, Eye, Right, Up, Forward, ProjectionZ, Sun, Weather;
    }

    private const int Grid = 512, ProbeGrid = 128;
    private const float Tick = 1f / 60f;
    private readonly Float4[] _impulses = new Float4[64];
    private readonly Random _random = new Random(116);
    private int _count, _probeFrame;
    private float _accumulator, _rain;
    private GPUTexture _current, _next, _surface, _probe, _staging;
    private GPUBuffer _events;
    private GPUPipelineState _pipeline;
    private TextureData _download;
    private Color[] _samples;
    private bool _clear;

    public override void OnEnable()
    {
        if (!WaterShader || !GPUDevice.Instance.Limits.HasCompute)
        {
            Debug.LogError("Mirror Bay requires its water shader and a compute-capable GPU.");
            return;
        }
        if (!Viewer) Viewer = Camera.MainCamera;
        Location = PostProcessEffectLocation.BeforePostProcessingPass;
        UseSingleTarget = false;
        Mirror = new PlanarMirror();
        _current = Field(Grid);
        _next = Field(Grid);
        _surface = Field(Grid);
        _probe = Field(ProbeGrid);
        _staging = new GPUTexture();
        var desc = GPUTextureDescription.New2D(ProbeGrid, ProbeGrid, PixelFormat.R16G16B16A16_Float, GPUTextureFlags.None);
        desc.Usage = GPUResourceUsage.StagingReadback;
        if (_staging.Init(ref desc)) throw new InvalidOperationException("Water readback allocation failed.");
        _events = new GPUBuffer();
        var buffer = GPUBufferDescription.Structured(_impulses.Length, 16, false);
        buffer.Usage = GPUResourceUsage.Dynamic;
        if (_events.Init(ref buffer)) throw new InvalidOperationException("Water impulse buffer allocation failed.");
        _download = new TextureData();
        _count = _probeFrame = 0;
        _accumulator = _rain = 0;
        _clear = true;
        MainRenderTask.Instance.AddCustomPostFx(this);
    }

    private static GPUTexture Field(int size)
    {
        var tex = new GPUTexture();
        var desc = GPUTextureDescription.New2D(size, size, PixelFormat.R16G16B16A16_Float,
            GPUTextureFlags.ShaderResource | GPUTextureFlags.UnorderedAccess | GPUTextureFlags.RenderTarget);
        if (tex.Init(ref desc)) throw new InvalidOperationException("Water field allocation failed.");
        return tex;
    }

    public override void OnDisable()
    {
        MainRenderTask.Instance?.RemoveCustomPostFx(this);
        Mirror?.Dispose();
        Mirror = null;
        Destroy(ref _current);
        Destroy(ref _next);
        Destroy(ref _surface);
        Destroy(ref _probe);
        Destroy(ref _staging);
        Destroy(ref _events);
        Destroy(ref _pipeline);
        _download = null;
        _samples = null;
    }

    public override void OnLateUpdate()
    {
        Mirror?.Sync(Viewer, LevelY, ReflectionScale, ReflectionLayers, ReflectShadows);
        _accumulator = Mathf.Min(_accumulator + Time.DeltaTime, 4 * Tick);
        _rain += RainPerSecond * Time.DeltaTime;
        int drops = (int)_rain;
        _rain -= drops;
        for (int i = 0; i < drops && _count < _impulses.Length; i++)
        {
            var pos = Actor.Position + new Vector3((float)_random.NextDouble() - .5f, 0,
                (float)_random.NextDouble() - .5f) * SimulationSize;
            Splash(pos, 29, 145 + (float)_random.NextDouble() * 70);
        }
    }

    /// <summary>Queue a world-space impulse. Positive speed pushes the center down.</summary>
    public void Splash(Vector3 position, float radius = 45, float speed = 240)
    {
        if (_count == _impulses.Length) return;
        var local = (position - Actor.Position) / SimulationSize;
        if (Mathf.Abs(local.X) >= .5f || Mathf.Abs(local.Z) >= .5f) return;
        _impulses[_count++] = new Float4((local.X + .5f) * Grid, (local.Z + .5f) * Grid,
            Mathf.Max(1.6f, radius * Grid / SimulationSize), speed);
    }

    /// <summary>Sample the most recent reduced GPU height field at an XZ position.</summary>
    public float HeightAt(Vector3 position)
    {
        if (_samples == null) return LevelY;
        var p = (position - Actor.Position) * (ProbeGrid / SimulationSize);
        float x = p.X + ProbeGrid * .5f - .5f, y = p.Z + ProbeGrid * .5f - .5f;
        if (x < 0 || y < 0 || x >= ProbeGrid - 1 || y >= ProbeGrid - 1) return LevelY;
        int i = (int)y * ProbeGrid + (int)x;
        float a = Mathf.Lerp(_samples[i].R, _samples[i+1].R, x-(int)x);
        float b = Mathf.Lerp(_samples[i+ProbeGrid].R, _samples[i+ProbeGrid+1].R, x-(int)x);
        return LevelY + Mathf.Lerp(a, b, y-(int)y);
    }

    public override bool CanRender()
    {
        return base.CanRender() && WaterShader && WaterShader.IsLoaded && Mirror != null && Mirror.Ready;
    }

    private void Dispatch(GPUContext context, string kernel, GPUTexture dst, int size)
    {
        context.BindSR(0, _current);
        context.BindUA(0, dst.View());
        context.Dispatch(WaterShader.GPU.GetCS(kernel), (uint)size / 8, (uint)size / 8, 1);
        context.ResetUA();
        context.ResetSR();
    }

    public override unsafe void Render(GPUContext context, ref RenderContext renderContext, GPUTexture input, GPUTexture output)
    {
        var gpu = WaterShader.GPU;
        if (!_pipeline)
        {
            var description = GPUPipelineState.Description.DefaultFullscreenTriangle;
            description.PS = gpu.GetPS("PS_Water");
            _pipeline = new GPUPipelineState();
            if (_pipeline.Init(ref description))
            {
                Destroy(ref _pipeline);
                context.Draw(output, input);
                return;
            }
        }
        if (_clear)
        {
            context.Clear(_current.View(), Color.Transparent);
            _clear = false;
        }
        var view = renderContext.View;
        var iv = view.IV;
        var p = view.Projection;
        float cells = Grid / SimulationSize;
        // CFL safety bound for the four-neighbor stencil.
        float rate = Mathf.Min(WaveSpeed * cells, .68f / Tick);
        var data = new WaterData
        {
            StepData = new Float4(Tick, rate * rate, _count, (float)Time.GameTime),
            Lake = new Float4((Float3)Actor.Position, SimulationSize),
            Eye = new Float4((Float3)view.WorldPosition, Wind),
            Right = new Float4(iv.M11,iv.M12,iv.M13,1 / p.M11),
            Up = new Float4(iv.M21,iv.M22,iv.M23,1 / p.M22),
            Forward = new Float4(iv.M31,iv.M32,iv.M33,cells),
            ProjectionZ = new Float4(p.M33,p.M43,p.M31,p.M32),
            Sun = new Float4(Sun ? (Float3)(-Sun.Transform.Forward) : Float3.Up, InspectMirror ? 1 : 0),
            Weather = new Float4(Mathf.Saturate(RainPerSecond / 225f), output.Width, output.Height, 0)
        };
        var cb = gpu.GetCB(0);
        context.UpdateCB(cb, new IntPtr(&data));
        context.BindCB(0, cb);
        while (_accumulator >= Tick)
        {
            if (_count > 0)
            {
                fixed (Float4* ptr = _impulses)
                    context.UpdateBuffer(_events, new IntPtr(ptr), (uint)(_count * sizeof(Float4)));
            }
            context.BindSR(1, _events.View());
            Dispatch(context, "CS_Waves", _next, Grid);
            (_current, _next) = (_next, _current);
            _accumulator -= Tick;
            if (_count > 0)
            {
                _count = 0;
                data.StepData.Z = 0;
                context.UpdateCB(cb, new IntPtr(&data));
                context.BindCB(0, cb);
            }
        }
        Dispatch(context, "CS_Normals", _surface, Grid);
        // Map a previous copy, then request the next one. Never read the full grid.
        if (++_probeFrame % 4 == 0)
        {
            if (_probeFrame > 4 && !_staging.DownloadData(out _download) && !_download.GetPixels(out Color[] samples))
                _samples = samples;
            Dispatch(context, "CS_Probe", _probe, ProbeGrid);
            context.CopyResource(_staging, _probe);
        }

        context.SetViewportAndScissors(output.Width, output.Height);
        context.SetRenderTarget(output.View());
        context.BindSR(2, input);
        context.BindSR(3, renderContext.Buffers.DepthBuffer);
        context.BindSR(4, Mirror.Color);
        context.BindSR(5, _surface);
        context.SetState(_pipeline);
        context.DrawFullscreenTriangle();
        context.ResetRenderTarget();
        context.ResetSR();
        context.ResetCB();
    }
}
