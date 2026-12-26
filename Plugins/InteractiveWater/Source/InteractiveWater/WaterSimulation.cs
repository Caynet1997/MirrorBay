using FlaxEngine;

namespace InteractiveWater;

public enum WaterResolution
{
    Low = 512,
    Medium = 768,
    High = 1024,
}

/// <summary>Horizontal interactive water. All distances are in Flax world units (cm).</summary>
public sealed class WaterSimulation : Script
{
    /// <summary>Near resolution. Re-enable the component after changing topology.</summary>
    public WaterResolution Resolution = WaterResolution.High;
    /// <summary>Add two larger, coarser grids. Applied on enable.</summary>
    public bool Cascaded;
    public bool FollowCamera;
    /// <summary>Optional tracking camera. Defaults to the main camera.</summary>
    public Camera SourceCamera;
    /// <summary>Side length of the finest grid, in cm.</summary>
    [Limit(2000, 20000)] public float SimulationSize = 6000;
    [Limit(10, 600)] public float WaveSpeed = 300;
    [Limit(.1f, 5)] public float Damping = 1.05f;
    [Limit(0, 600)] public float RainPerSecond;
    /// <summary>Maximum displacement of the world-space background waves in cm.</summary>
    [Limit(0, 30)] public float SwellHeight;
    /// <summary>Keep sampling background waves for floating objects beyond the last grid.</summary>
    public bool InfiniteBuoyancy;
    /// <summary>Enable delayed GPU disturbance readback. Background waves need no readback.</summary>
    public bool Readback;

    internal const float Tick = 1f / 60;
    private const int MaxSteps = 6;
    private readonly WaveStamp[] _events = new WaveStamp[WaveCascade.Capacity];
    private WaveCascade[] _levels;
    private int _count;
    private float _time;
    private Shader _shader;
    private int GridSize => Resolution == WaterResolution.Low ? 512 : Resolution == WaterResolution.Medium ? 768 : 1024;
    private float NearSize => Mathf.Clamp(SimulationSize, 2000, 20000);
    private WaveCascade Near => _levels?[0];
    private WaveCascade Outer => _levels?[_levels.Length - 1];
    internal WaveCascade WeatherGrid => _levels?[CascadeCount > 1 ? 1 : 0];
    internal RainField Rain { get; private set; }
    internal float TickFraction => Mathf.Saturate(_time / Tick);
    internal Swell Background { get; private set; }

    [HideInEditor, NoSerialize] public int CascadeCount => _levels?.Length ?? 0;
    [HideInEditor, NoSerialize] public int FallingDrops => Rain?.Count ?? 0;
    [HideInEditor, NoSerialize] public float LevelY => Actor.Position.Y;
    [HideInEditor, NoSerialize] public int Steps { get; private set; }
    [HideInEditor, NoSerialize] public Vector3 Center => Near?.Center ?? Actor.Position;
    [HideInEditor, NoSerialize] public float Size => Near?.Size ?? NearSize;
    [HideInEditor, NoSerialize] public float CellSize => Size / (Near?.Grid ?? GridSize);
    [HideInEditor, NoSerialize] public Vector3 OuterCenter => Outer?.Center ?? Actor.Position;
    [HideInEditor, NoSerialize] public float OuterSize => Outer?.Size ?? (Cascaded ? NearSize * (16f / 3) : NearSize);
    /// <summary>Borrowed near texture. RG normal slope, B disturbance in cm, A foam.</summary>
    [HideInEditor, NoSerialize] public GPUTexture Field => Near?.Field;
    [HideInEditor, NoSerialize] public bool HasSamples => Readback && Near != null && Near.HasSamples;

    /// <summary>Returns a raw, logically ordered disturbance field. Index zero is finest.</summary>
    public bool TryGetCascade(int index, out GPUTexture field, out Vector3 center, out float size)
    {
        field = null;
        center = Vector3.Zero;
        size = 0;
        if ((uint)index >= (uint)CascadeCount) return false;
        var level = _levels[index];
        field = level.Field;
        center = level.Center;
        size = level.Size;
        return field != null;
    }

    private Vector3 Target(Vector3 anchor)
    {
        if (!FollowCamera) return anchor;
        var camera = SourceCamera ? SourceCamera : Camera.MainCamera;
        return camera ? camera.Position : Near != null && Near.Size > 0 ? Near.Center : anchor;
    }

    public override void OnEnable()
    {
        if (!GPUDevice.Instance.Limits.HasCompute)
        {
            Debug.LogError("Interactive Water requires compute shaders.");
            Enabled = false;
            return;
        }
        _shader = Content.LoadAsync<Shader>(WaterPlugin.ShaderId);
        try
        {
            int grid = GridSize;
            _levels = new WaveCascade[Cascaded ? 3 : 1];
            _levels[0] = new WaveCascade(grid, 1);
            if (Cascaded)
            {
                _levels[1] = new WaveCascade(grid, 8f / 3);
                _levels[2] = new WaveCascade(grid == 512 ? 256 : 512, 16f / 3);
            }
            ResetWaves();
            Scripting.Draw += Simulate;
        }
        catch
        {
            Release();
            throw;
        }
    }

    public override void OnDisable()
    {
        Scripting.Draw -= Simulate;
        Release();
    }

    private void Release()
    {
        if (_levels != null)
            foreach (var level in _levels) level?.Dispose();
        _levels = null;
        Background = default;
        Rain = null;
        _shader = null;
    }

    /// <summary>Clear disturbances, rain and probes on every level. The ambient sea keeps its phase.</summary>
    public void ResetWaves()
    {
        _time = 0;
        _count = Steps = 0;
        Rain = null;
        if (_levels == null) return;
        var anchor = Actor.Position;
        var target = Target(anchor);
        foreach (var level in _levels) level.Reset(anchor, target, NearSize);
        Background = new Swell(Mathf.Clamp(SwellHeight, 0, 30), Time.GameTime);
    }

    public override void OnLateUpdate()
    {
        _time = Mathf.Min(_time + Time.DeltaTime, MaxSteps * Tick);
        Background = new Swell(Mathf.Clamp(SwellHeight, 0, 30), Time.GameTime);
    }

    /// <summary>True inside the largest interactive grid. The analytical surface can extend beyond it.</summary>
    public bool Contains(Vector3 point)
    {
        var offset = point - OuterCenter;
        return Mathf.Max(Mathf.Abs(offset.X), Mathf.Abs(offset.Z)) < OuterSize * .5f;
    }

    public float CellSizeAt(Vector3 point)
    {
        if (_levels != null)
            foreach (var level in _levels)
                if (level.Weight(point) > .5f) return level.Cell;
        return Outer?.Cell ?? CellSize;
    }

    public bool Splash(Vector3 point, float radius = 72, float speed = 320)
        => Queue(point, radius, speed, new Float4(0, 0, 1, 0));

    internal bool Wake(Vector3 point, Vector3 heading, float radius, float speed)
        => Queue(point, radius, speed, new Float4(heading.X, heading.Z, 2, 0));

    private bool Queue(Vector3 point, float radius, float speed, Float4 motion)
    {
        if (_levels == null || _count >= _events.Length - RainField.MaxPerTick || radius <= 0 || speed == 0) return false;
        if (!Contains(point))
        {
            if (!FollowCamera) return false;
            var anchor = Actor.Position;
            var next = Outer.Requested(anchor, Target(anchor), NearSize);
            var delta = point - next.Center;
            if (Mathf.Max(Mathf.Abs(delta.X), Mathf.Abs(delta.Z)) >= next.Size * .5f) return false;
        }
        _events[_count++] = new WaveStamp
        {
            Shape = new Float4(point.X, point.Z, radius, Mathf.Clamp(speed, -520, 520)),
            Motion = motion
        };
        return true;
    }

    internal void Land(Float4 drop)
    {
        var level = WeatherGrid;
        var center = level.Center;
        _events[_count++] = new WaveStamp
        {
            Shape = new Float4(center.X + (drop.X - level.Grid * .5f) * level.Cell,
                center.Z + (drop.Y - level.Grid * .5f) * level.Cell, 20 + 9 * drop.Z, 64 + 66 * drop.Z)
        };
    }

    /// <summary>Combine delayed disturbances with the same analytical waves used by the shader.</summary>
    public WaterSample SampleAt(Vector3 point)
    {
        var disturbance = Float4.Zero;
        if (_levels != null && Readback)
        {
            // Blend representations of the same displacement, never sum overlapping grids.
            for (int i = _levels.Length - 1; i >= 0; i--)
            {
                var level = _levels[i];
                float weight = level.Weight(point);
                if (weight > 0 && level.TrySample(point, out var value))
                    disturbance += (value - disturbance) * weight;
            }
        }
        return Background.Sample(point, LevelY, disturbance);
    }

    /// <summary>Analytic surface only, independent of moving grid coverage and GPU readback.</summary>
    public WaterSample BackgroundAt(Vector3 point) => Background.Sample(point, LevelY, Float4.Zero);

    public float HeightAt(Vector3 point) => SampleAt(point).Height;
    public Vector3 NormalAt(Vector3 point) => SampleAt(point).Normal;
    public Vector3 VelocityAt(Vector3 point) => SampleAt(point).Velocity;

    private void Simulate()
    {
        if (!_shader || !_shader.IsLoaded || _levels == null) return;
        var context = GPUDevice.Instance.MainContext;
        var gpu = _shader.GPU;
        var anchor = Actor.Position;
        var target = Target(anchor);
        bool dirty = _time >= Tick;
        // Scroll outer to inner. Newly exposed fine cells inherit existing coarse state.
        for (int i = _levels.Length - 1; i >= 0; i--)
        {
            var level = _levels[i];
            var parent = i + 1 < _levels.Length ? _levels[i + 1] : null;
            dirty |= level.Prepare(context, gpu, anchor, target, NearSize, parent, Readback, Steps);
            if (level == WeatherGrid)
            {
                if (level.LostOverlap) Rain = null;
                else if (level.Moved) Rain?.Scroll(level.Dx, level.Dz, level.Grid);
            }
        }
        if (!dirty) return;
        while (_time >= Tick)
        {
            if (RainPerSecond > 0 && Rain == null) Rain = new RainField();
            Rain?.Advance(this, RainPerSecond * Tick, WeatherGrid.Grid);
            // Advance inner to outer. Restrict the updated fine state into the parent core.
            for (int i = 0; i < _levels.Length; i++)
            {
                var parent = i + 1 < _levels.Length ? _levels[i + 1] : null;
                var child = i > 0 ? _levels[i - 1] : null;
                _levels[i].Advance(context, gpu, _events, _count, WaveSpeed, Damping, parent, child);
            }
            _count = 0;
            _time -= Tick;
            ++Steps;
        }
        foreach (var level in _levels) level.Resolve(context, gpu, Readback, Steps);
        context.ResetCB();
    }
}
