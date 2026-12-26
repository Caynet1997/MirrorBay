#if FLAX_EDITOR || BUILD_DEVELOPMENT
using FlaxEngine;
using PlanarReflections;

namespace MirrorBay;

public partial class BayDemo
{
    private bool _checking, _testWater, _failed;
    private int _frame;
    private float _height;
    private GPUTexture _shared;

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
            Require(ValidView() && Surface.CanRender() && (!Water || !Water.Enabled), "mirror without water");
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
            if (!_testWater || !Water)
            {
                if (_testWater) Require(false, "missing water sample");
                Engine.RequestExit(_failed ? 1 : 0);
                return;
            }
            _shared = Reflection.Texture;
            ShowWater();
        }
        if (!_testWater || !Water) return;

        var point = Actor.Position + new Vector3(50, 0, -740);
        if (_frame == 240)
        {
            Require(Water.CanRender() && !Surface.Enabled && _shared == Water.Reflection.Texture, "shared capture");
            Water.Splash(point, 90, 420);
        }
        if (_frame > 240 && _frame < 282)
            _height = Mathf.Max(_height, Mathf.Abs(Water.HeightAt(point) - Water.LevelY));
        if (_frame == 267) Snapshot("Splash");
        if (_frame == 282) Water.RainPerSecond = RainRate;
        if (_frame == 336) Snapshot("Rain");
        if (_frame == 341) Present(MirrorDisplay.Mirror);
        if (_frame == 352)
        {
            Require(_height > .1f && _height <= 24.01f, "water readback");
            Require(ValidView() && Surface.CanRender() && !Water.Enabled, "return to mirror");
            Engine.RequestExit(_failed ? 1 : 0);
        }
    }
}
#endif
