using FlaxEngine;
using Random = System.Random;

namespace InteractiveWater;

/// <summary>Two seconds of drops. Each entry holds logical landing XZ in cells, size and ticks to contact.</summary>
internal sealed class RainField
{
    internal const int MaxPerTick = 10;
    private const int FlightTicks = 120;
    internal readonly Float4[] Falling = new Float4[FlightTicks * MaxPerTick];
    internal int Count { get; private set; }
    private readonly Random _random = new Random(116);
    private double _carry;
    private bool _active;

    private void Spawn(float perTick, int ticks, int grid)
    {
        _carry += perTick;
        int amount = (int)_carry;
        _carry -= amount;
        for (int i = 0; i < amount; i++)
            Falling[Count++] = new Float4(Coordinate(grid), Coordinate(grid), (float)_random.NextDouble(), ticks);
    }

    // Keep eight fractional bits. Whole-cell translations are then exact even on the 768 grid.
    private float Coordinate(int grid) => _random.Next(grid * 256) / 256f;

    internal void Scroll(int dx, int dz, int grid)
    {
        for (int i = 0; i < Count; i++)
        {
            ref var drop = ref Falling[i];
            drop.X -= dx;
            drop.Y -= dz;
            // Only drops leaving the domain are recycled into the entering strips.
            if (drop.X < 0) drop.X += grid;
            else if (drop.X >= grid) drop.X -= grid;
            if (drop.Y < 0) drop.Y += grid;
            else if (drop.Y >= grid) drop.Y -= grid;
        }
    }

    internal void Advance(WaterSimulation water, float perTick, int grid)
    {
        perTick = Mathf.Clamp(perTick, 0, MaxPerTick);
        // Pre-fill the column on the first rainy frame, then let existing drops finish naturally.
        if (!_active && Count == 0 && perTick > 0)
            for (int tick = 1; tick <= FlightTicks; tick++) Spawn(perTick, tick, grid);

        _active = perTick > 0;
        int remaining = 0;
        for (int i = 0; i < Count; i++)
        {
            var drop = Falling[i];
            if (--drop.W <= 0)
                water.Land(drop);
            else
                Falling[remaining++] = drop;
        }
        Count = remaining;
        Spawn(perTick, FlightTicks, grid);
    }
}
