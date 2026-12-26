using System;
using FlaxEngine;

namespace InteractiveWater;

/// <summary>Absolute grid coordinates keep sub-cell camera motion out of the simulation.</summary>
internal readonly struct WaveWindow
{
    public readonly Vector3 Anchor, Center;
    public readonly float Size;
    public readonly long X, Z;
    public readonly int OffsetX, OffsetZ;

    public WaveWindow(Vector3 anchor, Vector3 target, float size, int grid)
    {
        Anchor = anchor;
        Size = size;
        double cell = (double)size / grid;
        X = (long)Math.Floor(((double)target.X - anchor.X) / cell + .5);
        Z = (long)Math.Floor(((double)target.Z - anchor.Z) / cell + .5);
        Center = new Vector3((float)(anchor.X + X * cell), anchor.Y, (float)(anchor.Z + Z * cell));
        OffsetX = Wrap(X, grid);
        OffsetZ = Wrap(Z, grid);
    }

    // The 768 grid is not a power of two. Negative cell coordinates must wrap positively.
    public static int Wrap(long value, int period)
    {
        int r = (int)(value % period);
        return r < 0 ? r + period : r;
    }

    public bool TryShift(WaveWindow previous, int grid, out int dx, out int dz)
    {
        dx = dz = 0;
        if (Size != previous.Size || Anchor.X != previous.Anchor.X || Anchor.Z != previous.Anchor.Z)
            return false;
        long x = X - previous.X, z = Z - previous.Z;
        if (x <= -grid || x >= grid || z <= -grid || z >= grid) return false;
        dx = (int)x;
        dz = (int)z;
        return true;
    }
}

/// <summary>Only whole, continuously resident probe footprints are safe to interpolate.
/// Coordinates are in unwrapped probe blocks relative to the actor, with exclusive maxima.</summary>
internal struct ProbeCoverage
{
    private long _minX, _minZ, _endX, _endZ;

    public ProbeCoverage(WaveWindow window, int grid, int probes)
    {
        int stride = grid / probes;
        _minX = (long)Math.Ceiling((double)window.X / stride) - probes / 2;
        _minZ = (long)Math.Ceiling((double)window.Z / stride) - probes / 2;
        _endX = (long)Math.Floor((double)window.X / stride) + probes / 2;
        _endZ = (long)Math.Floor((double)window.Z / stride) + probes / 2;
    }

    public void Intersect(ProbeCoverage other)
    {
        _minX = Math.Max(_minX, other._minX);
        _minZ = Math.Max(_minZ, other._minZ);
        _endX = Math.Min(_endX, other._endX);
        _endZ = Math.Min(_endZ, other._endZ);
    }

    public bool ContainsQuad(long x, long z)
    {
        return x >= _minX && z >= _minZ && x + 1 < _endX && z + 1 < _endZ;
    }
}
