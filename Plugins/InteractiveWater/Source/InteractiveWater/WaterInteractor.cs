using FlaxEngine;

namespace InteractiveWater;

/// <summary>A spherical water contact. Works on moving actors and optionally floats a dynamic body.</summary>
public sealed class WaterInteractor : Script
{
    public WaterSimulation Water;
    [Limit(1, 500)] public float Radius = 45;
    [Limit(0, 4)] public float Strength = 1;
    public bool Buoyancy;
    /// <summary>Ratio of water to body density. Two places half a sphere above the surface.</summary>
    [Limit(.1f, 5)] public float Lift = 2;
    [Limit(0, 20)] public float Drag = 5;
    /// <summary>Horizontal spring acceleration per cm from the initial position. Zero is free floating.</summary>
    [Limit(0, 20)] public float Mooring;
    /// <summary>Allow flat buoyancy when the wave simulation is disabled.</summary>
    public bool FloatWhenDisabled;

    private readonly WaterStroke _trail = new WaterStroke();
    private Vector3 _anchor, _previous;
    private bool _touching;

    public override void OnEnable()
    {
        _anchor = _previous = Actor.Position;
        _touching = false;
        _trail.End();
    }

    public override void OnFixedUpdate()
    {
        var p = Actor.Position;
        var delta = p - _previous;
        _previous = p;
        bool inside = Water && Water.Contains(p);
        if (!Water || (!Water.Enabled && !FloatWhenDisabled) ||
            (!inside && !Water.InfiniteBuoyancy))
        {
            _touching = false;
            _trail.End();
            return;
        }

        var body = Actor as RigidBody;
        bool dynamicBody = body && !body.IsKinematic;
        var velocity = dynamicBody ? body.LinearVelocity : delta / Mathf.Max(Time.DeltaTime, .0001f);
        float radius = Mathf.Max(Radius, 1);
        var sample = Water.SampleAt(p);
        float depth = sample.Height - p.Y;
        // Drag follows orbital motion. Bound the effect of transient, delayed impact velocities.
        var relative = velocity - sample.Velocity;
        relative.Y = velocity.Y - Mathf.Clamp(sample.Velocity.Y, -70, 70);
        if (Buoyancy && dynamicBody)
        {
            float t = Mathf.Saturate(.5f + depth / (2 * radius));
            float fraction = t * t * (3 - 2 * t); // submerged volume of a sphere
            var anchor = _anchor - p;
            anchor.Y = 0;
            var lift = Vector3.Up * (-Physics.Gravity.Y * Lift);
            body.AddForce(body.Mass * ((lift - relative * Drag) * fraction + anchor * Mooring));
        }
        // Submerged objects still float, but only surface crossings disturb the interface.
        bool contact = Mathf.Abs(depth) <= radius;
        if (inside && Water.Enabled && Strength > 0 && contact)
        {
            if (!_touching && Mathf.Abs(relative.Y) > 35)
                Water.Splash(p, radius * 2, Mathf.Clamp(-relative.Y * .9f, -250, 400) * Strength);
            float horizontal = Mathf.Sqrt(velocity.X * velocity.X + velocity.Z * velocity.Z);
            // The waterline shrinks as the sphere enters or leaves the surface.
            float section = Mathf.Sqrt(Mathf.Saturate(1 - depth * depth / (radius * radius)));
            float wake = Mathf.Min(180, horizontal * .55f) * Strength * section;
            _trail.Move(Water, p, radius * (1 + .42f * section), wake);
        }
        else
            _trail.End();
        _touching = contact;
    }
}
