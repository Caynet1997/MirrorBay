using System;
using System.Runtime.InteropServices;
using FlaxEngine;
using static FlaxEngine.Object;

namespace InteractiveWater;

[StructLayout(LayoutKind.Sequential)]
internal struct WaveStamp
{
    public Float4 Shape;  // world XZ and radius converted to cells at dispatch, impact speed
    public Float4 Motion; // heading XZ, kind (0 rain, 1 impact, 2 wake), unused
}

/// <summary>One independently snapped wave grid and its world-locked physics readback.</summary>
internal sealed class WaveCascade : IDisposable
{
    private const int ProbeGrid = 128;
    private const int TileSize = 32; // Matches LocalForcing in Water.shader.
    internal const int Capacity = 96;
    private readonly int _grid;
    private readonly float _scale;
    private WaveWindow _window;
    private ProbeCoverage _pendingCoverage, _sampleCoverage;
    public Vector3 Center => _window.Center;
    public float Size => _window.Size;
    public float Cell => Size / _grid;
    public int Grid => _grid;
    public GPUTexture Field => _clear ? null : _surface;
    public bool HasSamples => _samples != null;
    public int Dx { get; private set; }
    public int Dz { get; private set; }
    public bool Moved => Dx != 0 || Dz != 0;
    public bool LostOverlap { get; private set; }

    [StructLayout(LayoutKind.Sequential)]
    private struct StepData
    {
        public Float4 Solver, GridData, Scroll, ParentMap, ChildMap, RingUV;
    }

    private readonly WaveStamp[] _events = new WaveStamp[Capacity];
    private readonly uint[] _masks;
    private int _count, _probeStep;
    private bool _clear, _pending;
    private GPUBuffer _stamps, _tiles;
    private GPUTexture _current, _next, _surface, _probe, _staging;
    private Color[] _samples;

    public WaveCascade(int grid, float scale)
    {
        _grid = grid;
        _scale = scale;
        int side = grid / TileSize;
        _masks = new uint[side * side * 4];
        try
        {
            _current = Allocate(grid);
            _next = Allocate(grid);
            _surface = Allocate(grid);
            _stamps = DynamicBuffer(Capacity, 32);
            _tiles = DynamicBuffer(side * side, 16);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private static GPUBuffer DynamicBuffer(int count, int stride)
    {
        var buffer = new GPUBuffer();
        var desc = GPUBufferDescription.Structured(count, stride, false);
        desc.Usage = GPUResourceUsage.Dynamic;
        if (!buffer.Init(ref desc)) return buffer;
        Destroy(ref buffer);
        throw new InvalidOperationException("Cannot allocate water interaction buffer.");
    }

    private static GPUTexture Allocate(int size, bool staging = false)
    {
        var texture = new GPUTexture();
        var desc = GPUTextureDescription.New2D(size, size, PixelFormat.R16G16B16A16_Float,
            staging ? GPUTextureFlags.None : GPUTextureFlags.ShaderResource | GPUTextureFlags.UnorderedAccess | GPUTextureFlags.RenderTarget);
        if (staging) desc.Usage = GPUResourceUsage.StagingReadback;
        if (!texture.Init(ref desc)) return texture;
        Destroy(ref texture);
        throw new InvalidOperationException("Water texture allocation failed.");
    }

    public void Dispose()
    {
        Destroy(ref _current);
        Destroy(ref _next);
        Destroy(ref _surface);
        Destroy(ref _stamps);
        Destroy(ref _tiles);
        ReleaseProbes();
    }

    private void ReleaseProbes()
    {
        Destroy(ref _probe);
        Destroy(ref _staging);
        _pending = false;
        _samples = null;
    }

    public WaveWindow Requested(Vector3 anchor, Vector3 target, float size)
        => new WaveWindow(anchor, target, size * _scale, _grid);

    public void Reset(Vector3 anchor, Vector3 target, float size)
    {
        _window = Requested(anchor, target, size);
        _clear = true;
        _pending = false;
        _samples = null;
        _probeStep = 0;
    }

    // Same transition band as CascadeWeight in Water.shader.
    public float Weight(Vector3 point)
    {
        var d = point - Center;
        float r = Mathf.Max(Mathf.Abs(d.X), Mathf.Abs(d.Z)) * 2 / Size;
        float t = Mathf.Saturate((r - .72f) / .24f);
        return 1 - t * t * (3 - 2 * t);
    }

    private void Localize(WaveStamp[] events, int count)
    {
        _count = 0;
        float cells = _grid / Size;
        var center = Center;
        for (int i = 0; i < count; i++)
        {
            var stamp = events[i];
            float x = (stamp.Shape.X - center.X) * cells + _grid * .5f;
            float z = (stamp.Shape.Y - center.Z) * cells + _grid * .5f;
            float radius = stamp.Shape.Z * cells;
            float extent = Mathf.Max(3, radius) * 1.25f + 1;
            if (x < -extent || z < -extent || x >= _grid + extent || z >= _grid + extent) continue;
            // Sub-grid impacts spread over at least three cells, with reduced peak energy.
            float gain = Mathf.Saturate(radius / 3);
            stamp.Shape = new Float4(x, z, Mathf.Clamp(radius, 3, _grid * .09375f), stamp.Shape.W * gain * gain);
            _events[_count++] = stamp;
        }
    }

    private unsafe void UploadContacts(GPUContext context)
    {
        Array.Clear(_masks, 0, _masks.Length);
        int side = _grid / TileSize;
        for (int i = 0; i < _count; i++)
        {
            var shape = _events[i].Shape;
            // Include the support of the directional wake and the pressure stencil halo.
            float reach = shape.Z * (_events[i].Motion.Z == 2 ? 1.25f : 1) + 2;
            int left = Math.Max(0, (int)((shape.X - reach) / TileSize));
            int top = Math.Max(0, (int)((shape.Y - reach) / TileSize));
            int right = Math.Min(side - 1, (int)((shape.X + reach) / TileSize));
            int bottom = Math.Min(side - 1, (int)((shape.Y + reach) / TileSize));
            for (int z = top; z <= bottom; z++)
            for (int x = left; x <= right; x++)
                _masks[4 * (z * side + x) + i / 32] |= 1u << (i & 31);
        }
        fixed (WaveStamp* ptr = _events)
            context.UpdateBuffer(_stamps, new IntPtr(ptr), (uint)(_count * sizeof(WaveStamp)));
        fixed (uint* ptr = _masks)
            context.UpdateBuffer(_tiles, new IntPtr(ptr), (uint)(_masks.Length * sizeof(uint)));
    }

    public bool TrySample(Vector3 position, out Float4 result)
    {
        result = Float4.Zero;
        if (_samples == null) return false;
        // CS_Probe filters the physical ring. The same probe block represents the same
        // world coordinates across a scroll, even when the move is smaller than a probe.
        double x = ((double)position.X - _window.Anchor.X) * ProbeGrid / Size - .5;
        double z = ((double)position.Z - _window.Anchor.Z) * ProbeGrid / Size - .5;
        long ix = (long)Math.Floor(x), iz = (long)Math.Floor(z);
        if (!_sampleCoverage.ContainsQuad(ix, iz)) return false;
        int x0 = WaveWindow.Wrap(ix + ProbeGrid / 2, ProbeGrid);
        int z0 = WaveWindow.Wrap(iz + ProbeGrid / 2, ProbeGrid);
        int x1 = (x0 + 1) % ProbeGrid;
        int z1 = (z0 + 1) % ProbeGrid;
        float fx = (float)(x - ix);
        float fz = (float)(z - iz);
        var a = _samples[z0 * ProbeGrid + x0];
        var b = _samples[z0 * ProbeGrid + x1];
        var c = _samples[z1 * ProbeGrid + x0];
        var d = _samples[z1 * ProbeGrid + x1];
        float h = Mathf.Lerp(Mathf.Lerp(a.R, b.R, fx), Mathf.Lerp(c.R, d.R, fx), fz);
        float v = Mathf.Lerp(Mathf.Lerp(a.G, b.G, fx), Mathf.Lerp(c.G, d.G, fx), fz);
        float sx = Mathf.Lerp(a.R - b.R, c.R - d.R, fz) * ProbeGrid / Size;
        float sz = Mathf.Lerp(a.R - c.R, b.R - d.R, fx) * ProbeGrid / Size;
        result = new Float4(sx, sz, h, v);
        return true;
    }

    private StepData Constants(WaveCascade parent = null, WaveCascade child = null)
    {
        var data = new StepData
        {
            GridData = new Float4(1 / Cell, _grid, _grid / TileSize, _grid / ProbeGrid),
            Scroll = new Float4(_window.OffsetX, _window.OffsetZ, Dx, Dz)
        };
        if (parent != null)
        {
            var d = (Center - parent.Center) / parent.Size;
            data.ParentMap = new Float4(.5f + d.X, .5f + d.Z, Size / parent.Size, 1);
            data.RingUV.X = (float)parent._window.OffsetX / parent.Grid;
            data.RingUV.Y = (float)parent._window.OffsetZ / parent.Grid;
        }
        if (child != null)
        {
            var d = (Center - child.Center) / child.Size;
            data.ChildMap = new Float4(.5f + d.X, .5f + d.Z, Size / child.Size, .25f * Cell / child.Size);
            data.RingUV.Z = (float)child._window.OffsetX / child.Grid;
            data.RingUV.W = (float)child._window.OffsetZ / child.Grid;
        }
        return data;
    }

    private static unsafe void Bind(GPUContext context, GPUShader gpu, StepData data)
    {
        var cb = gpu.GetCB(0);
        context.UpdateCB(cb, new IntPtr(&data));
        context.BindCB(0, cb);
    }

    private void Dispatch(GPUContext context, GPUShader gpu, string kernel, GPUTexture result, int size)
    {
        context.BindSR(0, _current);
        context.BindUA(0, result.View());
        context.Dispatch(gpu.GetCS(kernel), (uint)size / 8, (uint)size / 8, 1);
        context.ResetUA();
        context.ResetSR();
    }

    public bool Prepare(GPUContext context, GPUShader gpu, Vector3 anchor, Vector3 target, float size,
        WaveCascade parent, bool readback, int steps)
    {
        if (!readback && _probe) ReleaseProbes();
        var next = Requested(anchor, target, size);
        LostOverlap = !next.TryShift(_window, _grid, out int dx, out int dz);
        Dx = dx;
        Dz = dz;
        _window = next;
        if (_clear || LostOverlap)
        {
            _samples = null;
            _pending = false;
            _probeStep = steps;
            bool seed = !_clear && parent != null;
            _clear = false;
            if (!seed)
            {
                context.Clear(_current.View(), Color.Transparent);
                return true;
            }
            // The fine window jumped completely but the parent may still retain waves.
            Dx = _grid;
            Dz = 0;
        }
        if (!Moved) return false;
        int columns = Math.Abs(Dx);
        int entering = columns * _grid + Math.Abs(Dz) * (_grid - columns);
        Bind(context, gpu, Constants(parent));
        context.BindSR(8, parent?._current ?? _next);
        context.BindUA(0, _current.View());
        context.Dispatch(gpu.GetCS("CS_ClearEntering"), (uint)((entering + 127) / 128), 1, 1);
        context.ResetUA();
        context.ResetSR();
        var valid = new ProbeCoverage(_window, _grid, ProbeGrid);
        _pendingCoverage.Intersect(valid);
        _sampleCoverage.Intersect(valid);
        return true;
    }

    public void Advance(GPUContext context, GPUShader gpu, WaveStamp[] events, int count,
        float speed, float damping, WaveCascade parent, WaveCascade child)
    {
        Localize(events, count);
        if (_count > 0) UploadContacts(context);
        float rate = Mathf.Max(0, speed / Cell);
        // Nine-point CFL bound is sqrt(3)/2. Levels share wave speed and tick boundaries.
        int substeps = Math.Min(6, Math.Max(1, (int)Math.Ceiling(rate * WaterSimulation.Tick / .86f)));
        float dt = WaterSimulation.Tick / substeps;
        rate = Mathf.Min(rate, .86f / dt);
        var data = Constants(parent, child);
        float filterOffset = data.ChildMap.W;
        for (int step = 0; step < substeps; step++)
        {
            data.Solver = new Float4(dt, rate * rate, Mathf.Clamp(damping, .1f, 5), step == 0 ? _count : 0);
            // The child is already at the end of this tick. Restrict it only at that time.
            data.ChildMap.W = step == substeps - 1 ? filterOffset : 0;
            Bind(context, gpu, data);
            context.BindSR(1, _stamps.View());
            context.BindSR(7, _tiles.View());
            context.BindSR(8, parent?._current ?? _current);
            context.BindSR(9, child?._current ?? _current);
            Dispatch(context, gpu, "CS_Waves", _next, _grid);
            (_current, _next) = (_next, _current);
        }
    }

    public void Resolve(GPUContext context, GPUShader gpu, bool readback, int steps)
    {
        Bind(context, gpu, Constants());
        Dispatch(context, gpu, "CS_Normals", _surface, _grid);
        if (readback && steps - _probeStep >= 3)
        {
            if (!_probe) _probe = Allocate(ProbeGrid);
            if (!_staging) _staging = Allocate(ProbeGrid, true);
            // Map the previous filtered copy before submitting a new one.
            if (_pending && !_staging.DownloadData(out var download) && !download.GetPixels(out Color[] samples))
            {
                _samples = samples;
                _sampleCoverage = _pendingCoverage;
            }
            Dispatch(context, gpu, "CS_Probe", _probe, ProbeGrid);
            _pendingCoverage = new ProbeCoverage(_window, _grid, ProbeGrid);
            context.CopyResource(_staging, _probe);
            _probeStep = steps;
            _pending = true;
        }
    }
}
