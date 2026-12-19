using FlaxEngine;

namespace MirrorBay;

/// <summary>A moored float. A partial submersion balances gravity at the waterline.</summary>
public class Buoy : Script
{
    public WaterSurface Water;
    public float Radius = 46;
    private RigidBody _body;
    private Vector3 _anchor;
    private bool _wet;
    private float _wakeTimer;

    public override void OnStart()
    {
        _body = Actor as RigidBody;
        _anchor = Actor.Position;
    }

    public override void OnFixedUpdate()
    {
        if (!_body || !Water) return;
        var p = _body.Position;
        var v = _body.LinearVelocity;
        float immersion = Mathf.Saturate((Water.HeightAt(p) - p.Y + Radius) / (Radius * 2));
        float fraction = immersion * immersion * (3 - 2 * immersion);
        var mooring = _anchor - p;
        mooring.Y = 0;
        _body.AddForce(_body.Mass * (Vector3.Up * (2 * 981f * fraction) - v * (6 * fraction) + mooring * 2));
        if (!_wet && immersion > 0 && v.Y < -35)
            Water.Splash(p, Radius * 1.8f, Mathf.Min(410, -v.Y));
        _wet = immersion > 0;
        _wakeTimer -= Time.DeltaTime;
        if (_wet && _wakeTimer <= 0 && v.X * v.X + v.Z * v.Z > 300)
        {
            Water.Splash(p, Radius, 55);
            _wakeTimer = .09f;
        }
    }

    public override void OnUpdate()
    {
        if (_body && Input.GetKeyDown(KeyboardKeys.Spacebar))
            _body.LinearVelocity = new Vector3(110, 520, 70);
    }
}
