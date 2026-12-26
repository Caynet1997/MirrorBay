using FlaxEngine;

namespace InteractiveWater;

/// <summary>One continuous trail per pointer or moving object. Resamples travel in world space.</summary>
public sealed class WaterStroke
{
    private Vector3 _last;
    private float _remainder;
    private bool _started;

    public void End()
    {
        _started = false;
        _remainder = 0;
    }

    /// <summary>Append one position. The first point starts a path, stationary points add no energy.</summary>
    public int Move(WaterSimulation water, Vector3 position, float radius, float speed)
    {
        if (!water || !water.Enabled || !water.Contains(position))
        {
            End();
            return 0;
        }
        position.Y = water.LevelY;
        int emitted = 0;
        // Never draw a trail across a newly exposed domain after a camera teleport.
        if (_started && !water.Contains(_last)) End();
        if (_started)
        {
            float distance = (position - _last).Length;
            float spacing = Mathf.Max(water.CellSizeAt(position), radius * .23f);
            // Bound a very long segment without losing the end of a fast pointer stroke.
            spacing = Mathf.Max(spacing, distance / 36);
            _remainder = Mathf.Min(_remainder, spacing);
            if (distance > .001f)
            {
                var heading = (position - _last) / distance;
                // Scale impulse per unit distance so denser stamps do not double the wake energy.
                float strength = speed * Mathf.Min(1, spacing / Mathf.Max(radius * .46f, .01f));
                int count = (int)((_remainder + distance) / spacing);
                for (int i = 1; i <= count; i++)
                {
                    var sample = _last + heading * (i * spacing - _remainder);
                    if (water.Wake(sample, heading, radius, strength)) ++emitted;
                }
                _remainder = Mathf.Max(0, _remainder + distance - count * spacing);
            }
        }
        _last = position;
        _started = true;
        return emitted;
    }
}
