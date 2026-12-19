using FlaxEngine;

namespace MirrorBay;

public class BayDemo : Script
{
    public WaterSurface Water;
    public Camera Viewer;
    [Limit(1, 400)] public float RainRate = 270;
    [Limit(20, 1500)] public float MoveSpeed = 410;
    private Transform _home;
    private float _pitch, _yaw, _trail;

    public override void OnStart()
    {
        _home = Viewer.Transform;
        ResetView();
#if FLAX_EDITOR || BUILD_DEVELOPMENT
        _checking = Engine.CommandLine.Contains("-baycheck");
#endif
    }

    private void ResetView()
    {
        Viewer.Transform = _home;
        _pitch = _home.Orientation.EulerAngles.X;
        _yaw = _home.Orientation.EulerAngles.Y;
    }

    private static int Axis(KeyboardKeys positive, KeyboardKeys negative)
        => (Input.GetKey(positive) ? 1 : 0) - (Input.GetKey(negative) ? 1 : 0);

    public override void OnUpdate()
    {
#if FLAX_EDITOR || BUILD_DEVELOPMENT
        if (_checking)
        {
            Check();
            return;
        }
#endif
#if !FLAX_EDITOR
        if (Input.GetKeyDown(KeyboardKeys.Escape)) Engine.RequestExit();
#endif
        if (Input.GetKeyDown(KeyboardKeys.R))
            Water.RainPerSecond = Water.RainPerSecond > 0 ? 0 : RainRate;
        if (Input.GetKeyDown(KeyboardKeys.M)) Water.InspectMirror = !Water.InspectMirror;
        if (Input.GetKeyDown(KeyboardKeys.H)) Water.ReflectShadows = !Water.ReflectShadows;
        if (Input.GetKeyDown(KeyboardKeys.F)) ResetView();
        if (Input.GetMouseButton(MouseButton.Right))
        {
            var delta = Input.MousePositionDelta;
            _pitch = Mathf.Clamp(_pitch + delta.Y * .13f, -70, 85);
            _yaw += delta.X * .13f;
            Viewer.Orientation = Quaternion.Euler(_pitch, _yaw, 0);
        }
        var local = new Vector3(Axis(KeyboardKeys.D, KeyboardKeys.A), 0, Axis(KeyboardKeys.W, KeyboardKeys.S));
        var travel = Viewer.Transform.TransformDirection(local) + Vector3.Up * Axis(KeyboardKeys.E, KeyboardKeys.Q);
        if (travel.LengthSquared > 0)
        {
            var next = Viewer.Position + travel.Normalized * (Time.DeltaTime * MoveSpeed);
            next.Y = Mathf.Max(next.Y, Water.LevelY + 32);
            Viewer.Position = next;
        }

        _trail -= Time.DeltaTime;
        if (_trail <= 0 && Input.GetMouseButton(MouseButton.Left))
        {
            var ray = Viewer.ConvertMouseToRay(Input.MousePosition);
            if (ray.Direction.Y < -.001f)
            {
                var p = ray.Position + ray.Direction * ((Water.LevelY - ray.Position.Y) / ray.Direction.Y);
                Water.Splash(p, 56, 340);
                _trail = .065f;
            }
        }
    }

#if FLAX_EDITOR || BUILD_DEVELOPMENT
    // Opt-in regression captures only. The regular demo never writes screenshots.
    private bool _checking;
    private int _frame;
    private float _height;
    private bool _clipValid = true;

    // Inspect the view returned by the renderer so a later matrix reset is caught.
    private bool CheckWaterline()
    {
        if (Water.Mirror == null || !Water.Mirror.Ready) return false;
        var view = Water.Mirror.View;
        var center = (Float3)(Water.Actor.Position - view.Origin);
        var above = new Float4(center + Float3.Up * 10, 1);
        var below = new Float4(center - Float3.Up * 10, 1);
        static bool InDepthRange(Float4 p) => p.W > 0 && p.Z >= 0 && p.Z <= p.W;
        return InDepthRange(Float4.Transform(above, view.Frustum.Matrix)) &&
              !InDepthRange(Float4.Transform(below, view.Frustum.Matrix)) &&
               InDepthRange(Float4.Transform(below, view.CullingFrustum.Matrix)) &&
               InDepthRange(Float4.Transform(Float4.Transform(below, view.View), view.NonJitteredProjection));
    }

    private void Check()
    {
        var point = Actor.Position + new Vector3(50, 0, -740);
#if FLAX_EDITOR
        var folder = Globals.ProjectCacheFolder + "/";
#else
        var folder = Globals.ProjectFolder + "/Checks/";
        if (_frame == 0) System.IO.Directory.CreateDirectory(folder);
#endif
        ++_frame;
        if (_frame == 80)
        {
            Debug.Log("[BayCheck] Main " + MainRenderTask.Instance.Viewport.Size + " mirror " + Water.Mirror?.Color.Width);
            Screenshot.Capture(MainRenderTask.Instance, folder + "Bay.png");
        }
        if (_frame == 90) Water.Splash(point, 90, 420);
        if (_frame > 90 && _frame < 130)
            _height = Mathf.Max(_height, Mathf.Abs(Water.HeightAt(point) - Water.LevelY));
        if (_frame == 117) Screenshot.Capture(MainRenderTask.Instance, folder + "Splash.png");
        if (_frame == 130) Water.InspectMirror = true;
        if (_frame == 140) Screenshot.Capture(MainRenderTask.Instance, folder + "Reflection.png");
        if (_frame == 150) Water.ReflectShadows = false;
        if (_frame == 160) Screenshot.Capture(MainRenderTask.Instance, folder + "Unshadowed.png");
        if (_frame == 172)
        {
            Water.ReflectShadows = true;
            Water.InspectMirror = false;
            Water.RainPerSecond = RainRate;
        }
        if (_frame == 240) Screenshot.Capture(MainRenderTask.Instance, folder + "Rain.png");
        if (_frame == 252)
        {
            Water.RainPerSecond = 0;
            Water.ReflectionScale = .5f;
            Viewer.Position += new Vector3(325, 70, 370);
            Viewer.Orientation = Quaternion.Euler(12, -20, 0);
        }
        if (_frame == 285) Screenshot.Capture(MainRenderTask.Instance, folder + "Moved.png");
        // Move the water after the last capture to catch a plane fixed at world Y = 0.
        if (_frame == 300) Water.Actor.Position += Vector3.Up * 45;
        if (_frame == 140 || _frame == 160 || _frame == 285 || _frame == 312)
        {
            bool clipped = CheckWaterline();
            Debug.Log("[BayCheck] Frame " + _frame + " waterline " + Water.LevelY + " valid " + clipped);
            _clipValid &= clipped;
        }
        if (_frame == 313) Water.Actor.Position -= Vector3.Up * 45;
        if (_frame == 320)
        {
            Debug.Log("[BayCheck] Peak displacement " + _height);
            bool valid = _clipValid && _height > .1f && _height <= 24.01f && Water.Mirror != null &&
                Mathf.Abs(Water.Mirror.Color.Width - MainRenderTask.Instance.Viewport.Width * .5f) <= 1;
            if (!valid) Debug.LogError("[BayCheck] Wave, resize or waterline clipping failed.");
            Engine.RequestExit(valid ? 0 : 1);
        }
    }
#endif
}
