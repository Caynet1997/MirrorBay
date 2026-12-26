#if FLAX_EDITOR || BUILD_DEVELOPMENT
using FlaxEngine;
using PlanarReflections;
using InteractiveWater;

namespace MirrorBay;

public partial class BayDemo
{
    private bool _checking, _testWater, _failed;
    private int _frame;
    private float _height;
    private GPUTexture _shared;
    private int _simulationStep;
    private Vector3 _marker, _recycled, _initialCenter, _farMarker;
    private float DisturbanceAt(Vector3 point) => Waves.HeightAt(point) - Waves.BackgroundAt(point).Height;
    private float _normalSpeed;
    private bool _fieldChecked;

    // One test-only read of the public texture catches a correct simulation with a shifted
    // presentation. The normal physics path still reads only the 128x128 probe texture.
    private void CheckScrolledField()
    {
        Scripting.Draw -= CheckScrolledField;
        if (!this || !Waves) return;
        var field = Waves.Field;
        if (!field) return;
        int n = field.Width;
        var copy = new GPUTexture();
        try
        {
            var desc = GPUTextureDescription.New2D(n, n, PixelFormat.R16G16B16A16_Float, GPUTextureFlags.None);
            desc.Usage = GPUResourceUsage.StagingReadback;
            if (copy.Init(ref desc)) return;
            GPUDevice.Instance.MainContext.CopyResource(copy, field);
            if (copy.DownloadData(out var data) || data.GetPixels(out Color[] pixels)) return;
            float ReadHeight(Vector3 world)
            {
                var p = (world - Waves.Center) / Waves.CellSize;
                int x = (int)(p.X + n * .5f), z = (int)(p.Z + n * .5f);
                return x >= 0 && x < n && z >= 0 && z < n ? pixels[z * n + x].B : float.NaN;
            }
            Require(ReadHeight(_marker) < -.25f, "resolved impact stays at world position");
            // Opposite signs distinguish the parent wave from the departing edge marker.
            Require(ReadHeight(_recycled) > .25f, "entering strip inherits middle wave without wrapping");
            _fieldChecked = true;
        }
        finally
        {
            Destroy(ref copy);
        }
    }

    private void Require(bool ok, string name)
    {
        if (ok) Debug.Log("[BayCheck] PASS " + name);
        else
        {
            _failed = true;
            Debug.LogError("[BayCheck] FAIL " + name);
        }
    }

    private void Snapshot(string name)
    {
#if FLAX_EDITOR
        var folder = Globals.ProjectCacheFolder + "/";
#else
        var folder = Globals.ProjectFolder + "/Checks/";
        System.IO.Directory.CreateDirectory(folder);
#endif
        Screenshot.Capture(MainRenderTask.Instance, folder + name + ".png");
    }

    // Inspect the view returned by the renderer to catch a subsequent projection reset.
    private bool ValidView()
    {
        if (!Reflection.TryGetView(out var view)) return false;
        var plane = Reflection.Actor.Transform;
        var center = (Float3)(plane.Translation - view.Origin);
        var offset = (Float3)plane.Up * 10;
        var front = new Float4(center + offset, 1);
        var back = new Float4(center - offset, 1);
        static bool InDepthRange(Float4 p) => p.W > 0 && p.Z >= 0 && p.Z <= p.W;
        return InDepthRange(Float4.Transform(front, view.Frustum.Matrix)) &&
               InDepthRange(Float4.Transform(back, view.Frustum.Matrix)) == !Reflection.ClipGeometry &&
               InDepthRange(Float4.Transform(back, view.CullingFrustum.Matrix)) &&
               InDepthRange(Float4.Transform(Float4.Transform(back, view.View), view.NonJitteredProjection)) &&
               ((view.Flags & ViewFlags.Sky) != 0) == Reflection.ReflectSky &&
               ((view.Flags & ViewFlags.Shadows) != 0) == Reflection.ReflectShadows;
    }

    private void Check()
    {
        ++_frame;
        if (_frame == 55)
        {
            Require(PluginManager.GetPlugin<ReflectionsPlugin>() != null, "plugin registration");
            Require(ValidView() && Surface.CanRender() && (!Water || !Water.Enabled) &&
                    (!Waves || (!Waves.Enabled && !Waves.Field)), "mirror without water");
            Snapshot("Bay");
        }
        if (_frame == 60) _overlay.Visible = false;
        if (_frame == 66) Present(MirrorDisplay.Compare);
        if (_frame == 74) Snapshot("Compare");
        if (_frame == 80) Present(MirrorDisplay.Capture);
        if (_frame == 90) Snapshot("Reflection");
        if (_frame == 96) Reflection.ReflectShadows = false;
        if (_frame == 106)
        {
            Require(ValidView(), "shadows disabled");
            Snapshot("Unshadowed");
        }
        if (_frame == 112)
        {
            Reflection.ReflectShadows = true;
            Reflection.ReflectSky = false;
        }
        if (_frame == 122)
        {
            Require(ValidView(), "sky disabled");
            Snapshot("NoSky");
        }
        if (_frame == 128)
        {
            Reflection.ReflectSky = true;
            Reflection.ClipGeometry = false;
        }
        if (_frame == 138)
        {
            Require(ValidView(), "clipping bypass");
            Snapshot("Unclipped");
        }
        if (_frame == 144)
        {
            Reflection.ClipGeometry = true;
            Present(MirrorDisplay.Mirror);
            Reflection.ResolutionScale = .5f;
            Viewer.Position += new Vector3(325, 70, 370);
            Viewer.Orientation = Quaternion.Euler(12, -20, 0);
        }
        if (_frame == 156)
        {
            var size = MainRenderTask.Instance.Viewport.Size;
            var tex = Reflection.Texture;
            Require(ValidView() && tex && Mathf.Abs(tex.Width - size.X * .5f) <= 1 &&
                    Mathf.Abs(tex.Height - size.Y * .5f) <= 1, "camera movement and resize");
            Snapshot("Moved");
        }
        if (_frame == 162) Reflection.Actor.Position += Vector3.Up * 45;
        if (_frame == 170) Require(ValidView(), "translated plane");
        if (_frame == 174) Reflection.Actor.Orientation = Quaternion.Euler(-15, 0, 0);
        if (_frame == 182) Require(ValidView(), "tilted plane");
        if (_frame == 186)
        {
            Reflection.ResolutionScale = 1;
            SetVertical(true);
        }
        if (_frame == 194)
        {
            Require(ValidView(), "vertical plane");
            Snapshot("Vertical");
        }
        if (_frame == 200) Reflection.Actor.Orientation = Quaternion.Euler(-90, 0, 0);
        if (_frame == 204) Require(!Reflection.Texture && !Surface.CanRender(), "back face");
        if (_frame == 208)
        {
            SetVertical(false);
            Reflection.ResolutionScale = .75f;
            Reflection.Enabled = false;
        }
        if (_frame == 212)
        {
            Require(!Reflection.Texture && !Surface.CanRender(), "capture disabled");
            Reflection.Enabled = true;
        }
        if (_frame == 222)
        {
            Require(ValidView() && Surface.CanRender(), "capture re-enabled");
            Snapshot("Mirror");
        }
        if (_frame == 230)
        {
            if (!_testWater || !Water || !Waves)
            {
                if (_testWater) Require(false, "missing water sample");
                Engine.RequestExit(_failed ? 1 : 0);
                return;
            }
            _shared = Reflection.Texture;
            ShowWater();
        }
        if (!_testWater || !Water || !Waves) return;

        var point = Actor.Position + new Vector3(50, 0, -740);
        if (_frame == 240)
        {
            Require(Water.CanRender() && !Surface.Enabled && _shared == Water.ReflectionSource?.Invoke(), "shared capture");
            Require(PluginManager.GetPlugin<WaterPlugin>() != null && Water.Simulation == Waves, "water plugin");
            Require(Waves.Field && Waves.Field.Width == (int)Waves.Resolution &&
                    Waves.Field.Height == Waves.Field.Width, "selected wave grid");
            Require(Waves.CascadeCount == 3 &&
                    Waves.TryGetCascade(1, out var mid, out _, out float midSize) &&
                    Waves.TryGetCascade(2, out var far, out _, out float farSize) &&
                    mid != far && far != Waves.Field && midSize > Waves.Size && farSize > midSize &&
                    Waves.CellSize < midSize / mid.Width && midSize / mid.Width < farSize / far.Width,
                "three independent cascades");
            Require(!Waves.Splash(point + new Vector3(Waves.OuterSize, 0, 0)) &&
                    Waves.Splash(point, 90, 420), "impact bounds");
        }
        if (_frame > 240 && _frame < 282)
            _height = Mathf.Max(_height, Mathf.Abs(DisturbanceAt(point)));
        if (_frame == 267) Snapshot("Splash");
        if (_frame == 282) Waves.RainPerSecond = RainRate;
        if (_frame == 336)
        {
            Require(Waves.FallingDrops > 0 && Waves.FallingDrops <= 1200, "falling rain budget");
            Snapshot("Rain");
        }
        if (_frame == 340) Viewer.Position += new Vector3(200, 0, 0);
        if (_frame == 347) Snapshot("RainSide");
        if (_frame == 352)
        {
            ResetView();
            Require(Waves.HasSamples && _height > .1f && _height <= 24.01f, "water readback");
            Waves.RainPerSecond = 0;
            Waves.ResetWaves();
            Require(!Waves.HasSamples && Waves.FallingDrops == 0 && Mathf.Abs(DisturbanceAt(point)) < .001f,
                "discard old rain and probes");
            Water.Enabled = false;
            Water.ReflectionSource = null;
            _simulationStep = Waves.Steps;
            var path = new WaterStroke();
            path.Move(Waves, point, 65, 130);
            Require(path.Move(Waves, point, 65, 130) == 0 &&
                    path.Move(Waves, point + new Vector3(-410, 0, 0), 65, 130) > 8, "distance-based stroke");
        }
        if (_frame == 365)
        {
            Require(Waves.Field && Waves.Steps > _simulationStep && Waves.HasSamples, "simulation without presentation");
            Water.Enabled = true;
            _overlay.Visible = true;
        }
        if (_frame == 370)
        {
            Require(Water.CanRender() && Water.ReflectionSource == null, "standalone water shading");
            Snapshot("WaterOnly");
        }
        if (_frame == 377)
        {
            Water.ReflectionSource = () => Reflection ? Reflection.Texture : null;
            Require(Buoys != null && Buoys.Length == 3 && Buoys[0] && Buoys[0].Water == Waves, "buoy contacts");
            LaunchBuoys();
        }
        if (_frame >= 388 && _frame <= 419)
        {
            float t = (_frame - 388) / 31f;
            _pointer.Move(Waves, point + new Vector3(820 * t - 410, 0, -105 - 100 * Mathf.Sin(t * 3.14f)), 46, 106);
        }
        if (_frame == 420)
        {
            _pointer.End();
            Snapshot("Wake");
        }
        if (_frame == 453) Snapshot("Buoys");
        if (_frame == 465)
        {
            _normalSpeed = Waves.WaveSpeed;
            Waves.WaveSpeed = 10; // Keep two depressions visible during the motion checks.
            Waves.ResetWaves();
            _initialCenter = Waves.Center;
            _marker = _initialCenter + new Vector3(0, 0, Waves.Size * .1f);
            var edge = _marker + new Vector3(Waves.Size * .43f, 0, 0);
            _recycled = edge - new Vector3(Waves.Size, 0, 0);
            _farMarker = _initialCenter + new Vector3(0, 0, Waves.OuterSize * .33f);
            Require(Waves.FollowCamera && Waves.Splash(_marker, Waves.Size * .044f, 48) &&
                    Waves.Splash(edge, Waves.Size * .044f, 48) &&
                    Waves.Splash(_recycled, Waves.Size * .055f, -48) &&
                    Waves.Splash(_farMarker, Waves.OuterSize * .035f, 48), "near, middle and far impacts");
            Viewer.Position = _initialCenter + new Vector3(Waves.CellSize * .3f, 260, 0);
        }
        if (_frame == 481)
        {
            Require(Waves.Center == _initialCenter && DisturbanceAt(_marker) < -.25f,
                "sub-cell movement keeps the same window");
            Require(DisturbanceAt(_recycled) > .25f && DisturbanceAt(_farMarker) < -.25f,
                "middle and outer probes");
            // Move in opposing directions across a physical seam and a fractional probe block.
            Viewer.Position += new Vector3(-Waves.Size / 8 - 3 * Waves.CellSize, 0, Waves.Size / 8 + 5 * Waves.CellSize);
        }
        if (_frame == 493)
        {
            var delta = Viewer.Position - Waves.Center;
            Require(Mathf.Max(Mathf.Abs(delta.X), Mathf.Abs(delta.Z)) <= .501f * Waves.CellSize &&
                    Waves.Contains(_recycled), "camera follows on integer cells");
            Require(DisturbanceAt(_marker) < -.25f, "world-locked delayed probes");
            Scripting.Draw += CheckScrolledField;
        }
        if (_frame == 501)
        {
            Scripting.Draw -= CheckScrolledField;
            Require(_fieldChecked, "scrolled field downloaded");
            Viewer.Position += new Vector3(Waves.OuterSize * 1.5f, 160, -Waves.OuterSize);
            Viewer.Orientation = Quaternion.Euler(12, -5, 0);
        }
        if (_frame == 511)
        {
            Require(!Waves.Contains(_marker) && Mathf.Abs(DisturbanceAt(_marker)) < .001f &&
                    Mathf.Abs(DisturbanceAt(Waves.Center)) < .01f, "teleport clears only disturbances");
            var sample = Waves.SampleAt(_marker);
            Require(Waves.InfiniteBuoyancy && Waves.SwellHeight > 0 && sample.Velocity.Length > .001f &&
                    Mathf.Abs(sample.Normal.Length - 1) < .001f, "analytic water outside the last cascade");
            Snapshot("OpenWater");
        }
        if (_frame == 563)
        {
            bool afloat = Buoys != null && Buoys.Length > 0;
            if (afloat)
            {
                foreach (var buoy in Buoys)
                {
                    var pos = buoy.Actor.Position;
                    afloat &= !Waves.Contains(pos) && Mathf.Abs(pos.Y - Waves.HeightAt(pos)) < buoy.Radius;
                }
            }
            Require(afloat, "buoyancy away from the camera");
            ResetView();
            Waves.WaveSpeed = _normalSpeed;
        }
        if (_frame == 572) Present(MirrorDisplay.Mirror);
        if (_frame == 583)
        {
            Require(ValidView() && Surface.CanRender() && !Water.Enabled && !Waves.Field && !Waves.HasSamples,
                "release water and return to mirror");
            Engine.RequestExit(_failed ? 1 : 0);
        }
    }
}
#endif
