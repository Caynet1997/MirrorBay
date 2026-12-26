using FlaxEngine;
using PlanarReflections;

namespace MirrorBay;

/// <summary>Sample controls. Only the capture and presenter are needed for a mirror.</summary>
public partial class BayDemo : Script
{
    public PlanarReflection Reflection;
    public MirrorSurface Surface;
    public Camera Viewer;
    public WaterSurface Water;
    [Limit(1, 400)] public float RainRate = 270;
    [Limit(20, 1500)] public float MoveSpeed = 410;
    private Transform _home, _horizontal;
    private Float2 _originalSize;
    internal bool Vertical { get; private set; }
    private float _pitch, _yaw, _trail;
    private ReflectionOverlay _overlay;

    public override void OnEnable()
    {
        _overlay = new ReflectionOverlay(this);
    }

    public override void OnDisable()
    {
        _overlay?.Dispose();
        _overlay = null;
    }

    public override void OnStart()
    {
        _home = Viewer.Transform;
        _horizontal = Reflection.Actor.Transform;
        _originalSize = Surface.Size;
        ResetView();
#if FLAX_EDITOR || BUILD_DEVELOPMENT
        _testWater = Engine.CommandLine.Contains("-baycheck");
        _checking = _testWater || Engine.CommandLine.Contains("-mirrorcheck");
#endif
    }

    private void ResetView()
    {
        Viewer.Transform = Vertical
            ? new Transform(new Vector3(280, 350, -110), Quaternion.Euler(2, -169, 0))
            : _home;
        _pitch = Viewer.Orientation.EulerAngles.X;
        _yaw = Viewer.Orientation.EulerAngles.Y;
    }

    private void SetVertical(bool value)
    {
        Present(MirrorDisplay.Mirror);
        Vertical = value;
        Reflection.Actor.Transform = value
            ? new Transform(new Vector3(0, 287.5f, -1520), Quaternion.Euler(90, 0, 0))
            : _horizontal;
        Surface.Size = value ? new Float2(1460, 1025) : _originalSize;
        ResetView();
    }

    private void Present(MirrorDisplay mode)
    {
        if (Water)
        {
            Water.RainPerSecond = 0;
            Water.Enabled = false;
        }
        Surface.Display = mode;
        Surface.Enabled = true;
    }

    private void ShowWater()
    {
        if (!Water || !Water.WaterShader || !GPUDevice.Instance.Limits.HasCompute) return;
        if (Vertical) SetVertical(false);
        Surface.Enabled = false;
        Water.Enabled = true;
    }

    private void Toggle(MirrorDisplay mode)
    {
        Present(Surface.Enabled && Surface.Display == mode ? MirrorDisplay.Mirror : mode);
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
        if (Input.GetKeyDown(KeyboardKeys.V)) SetVertical(!Vertical);
        if (Input.GetKeyDown(KeyboardKeys.M)) Toggle(MirrorDisplay.Capture);
        if (Input.GetKeyDown(KeyboardKeys.Tab)) Toggle(MirrorDisplay.Compare);
        if (Input.GetKeyDown(KeyboardKeys.H)) Reflection.ReflectShadows = !Reflection.ReflectShadows;
        if (Input.GetKeyDown(KeyboardKeys.K)) Reflection.ReflectSky = !Reflection.ReflectSky;
        if (Input.GetKeyDown(KeyboardKeys.C)) Reflection.ClipGeometry = !Reflection.ClipGeometry;
        if (Input.GetKeyDown(KeyboardKeys.F1)) _overlay.Visible = !_overlay.Visible;
        if (Input.GetKeyDown(KeyboardKeys.P))
        {
            if (Water && Water.Enabled) Present(MirrorDisplay.Mirror);
            else ShowWater();
        }
        if (Input.GetKeyDown(KeyboardKeys.R) && Water)
        {
            ShowWater();
            if (Water.Enabled) Water.RainPerSecond = Water.RainPerSecond > 0 ? 0 : RainRate;
        }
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
            next.Y = Mathf.Max(next.Y, _horizontal.Translation.Y + 32);
            Viewer.Position = next;
        }

        _trail -= Time.DeltaTime;
        if (Water && Water.Enabled && _trail <= 0 && Input.GetMouseButton(MouseButton.Left))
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
}
