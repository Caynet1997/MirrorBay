using FlaxEngine;
using InteractiveWater;

namespace MirrorBay;

public partial class BayDemo
{
    private readonly WaterStroke _pointer = new WaterStroke();
    private RigidBody _grabbed;
    private Vector3 _target, _grabOffset;

    private void EndStroke()
    {
        _grabbed = null;
        _pointer.End();
    }

    private RigidBody PickBuoy(Ray ray)
    {
        RigidBody result = null;
        float nearest = float.MaxValue;
        if (Buoys == null) return null;
        foreach (var contact in Buoys)
        {
            if (!contact || contact.Actor is not RigidBody body) continue;
            var shape = new BoundingSphere(body.Position, contact.Radius * 1.16f);
            if (ray.Intersects(ref shape, out float distance) && distance < nearest)
            {
                result = body;
                nearest = distance;
            }
        }
        return result;
    }

    private void LaunchBuoys()
    {
        if (Buoys == null) return;
        EndStroke();
        foreach (var buoy in Buoys)
            if (buoy && buoy.Actor is RigidBody body)
                body.LinearVelocity = new Vector3(180, 525, 90);
    }

    private void UpdateWater()
    {
        if (Input.GetKeyDown(KeyboardKeys.Spacebar)) LaunchBuoys();
        if (Input.GetKeyDown(KeyboardKeys.X))
        {
            EndStroke();
            Waves.RainPerSecond = 0;
            Waves.ResetWaves();
            return;
        }

        if (!Input.GetMouseButton(MouseButton.Left) || Input.GetMouseButton(MouseButton.Right))
        {
            EndStroke();
            return;
        }
        var ray = Viewer.ConvertMouseToRay(Input.MousePosition);
        if (ray.Direction.Y >= -.001f || ray.Position.Y <= Waves.LevelY)
        {
            EndStroke();
            return;
        }
        var point = ray.Position + ray.Direction * ((Waves.LevelY - ray.Position.Y) / ray.Direction.Y);
        // Refine the pointer intersection using the same surface sampled by the buoys.
        point += ray.Direction * ((Waves.HeightAt(point) - Waves.LevelY) / Mathf.Min(ray.Direction.Y, -.12f));
        if (!Waves.Contains(point))
        {
            EndStroke();
            return;
        }
        bool heavy = Input.GetKey(KeyboardKeys.Shift);
        if (Input.GetMouseButtonDown(MouseButton.Left))
        {
            _grabbed = PickBuoy(ray);
            if (_grabbed) _grabOffset = _grabbed.Position - point;
            else Waves.Splash(point, heavy ? 129 : 65, heavy ? 410 : 285);
        }
        if (_grabbed)
        {
            // Leave a braking margin so a released buoy stays inside the simulated area.
            var center = Waves.OuterCenter;
            var offset = point + _grabOffset - center;
            float reach = Waves.OuterSize * .38f;
            _target = center + new Vector3(Mathf.Clamp(offset.X, -reach, reach), 0,
                Mathf.Clamp(offset.Z, -reach, reach));
        }
        else
            _pointer.Move(Waves, point, heavy ? 91 : 46, heavy ? 160 : 106);
    }

    public override void OnFixedUpdate()
    {
        if (!_grabbed) return;
        var force = (_target - _grabbed.Position) * 52;
        force.Y = 0;
        if (force.Length > 7200) force = force.Normalized * 7200;
        force -= _grabbed.LinearVelocity * 11;
        force.Y = 0;
        if (force.Length > 5200) force = force.Normalized * 5200;
        _grabbed.AddForce(force * _grabbed.Mass);
    }
}
