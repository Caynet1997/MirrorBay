using FlaxEngine;
using FlaxEngine.GUI;
using PlanarReflections;

namespace MirrorBay;

/// <summary>Keyboard legend for the sample only. Never drawn by a reflection task.</summary>
internal sealed class ReflectionOverlay : Control
{
    private readonly BayDemo _demo;
    private static readonly Color Accent = new Color(0.33f, 0.93f, 0.82f);
    private static readonly Color Ink = new Color(.025f, .065f, .115f, .90f);

    public ReflectionOverlay(BayDemo demo) : base(0, 0, 628, 31)
    {
        _demo = demo;
        AutoFocus = false;
        Pivot = Float2.Zero;
        Parent = RootControl.GameRoot;
        OnParentResized();
    }

    public override void OnParentResized()
    {
        base.OnParentResized();
        if (Parent == null) return;
        float scale = Mathf.Clamp((Parent.Width - 16) / Width, .1f, 1);
        Scale = new Float2(scale);
        Location = new Float2((Parent.Width - Width * scale) * .5f, Parent.Height - Height * scale - 9);
    }

    public override bool ContainsPoint(ref Float2 location, bool precise = false) => false;

    public override void Draw()
    {
        var capture = _demo.Reflection;
        var surface = _demo.Surface;
        if (!capture || !surface || Style.Current == null) return;
        var font = Style.Current.FontSmall;
        var title = !surface.Enabled ? "WATER" : surface.Display switch
        {
            MirrorDisplay.Capture => "CAMERA",
            MirrorDisplay.Compare => "SPLIT",
            _ => _demo.Vertical ? "WALL" : "MIRROR",
        };
        Render2D.FillRectangle(new Rectangle(0, 0, Width, Height), Ink);
        Render2D.FillRectangle(new Rectangle(0, 0, 3, Height), Accent);
        Render2D.DrawText(font, title, Accent, new Float2(12, 8));
        if (!surface.Enabled && _demo.Waves)
        {
            bool raining = _demo.Waves.RainPerSecond > 0;
            Render2D.DrawText(font, "Click / Drag", Color.White, new Float2(79, 8));
            Render2D.DrawText(font, "Shift  Swell", Color.White, new Float2(171, 8));
            Render2D.DrawText(font, "Space  Buoys", Color.White, new Float2(260, 8));
            Render2D.DrawText(font, "R  Rain", raining ? Accent : Color.White, new Float2(361, 8));
            Render2D.DrawText(font, "X  Calm", Color.White, new Float2(423, 8));
            Render2D.DrawText(font, "P  Mirror", Color.White, new Float2(488, 8));
            Render2D.DrawText(font, "F1  Hide", Color.White, new Float2(561, 8));
            return;
        }
        Render2D.DrawText(font, "Tab  Split", Color.White, new Float2(82, 8));
        Render2D.DrawText(font, "M  Camera", Color.White, new Float2(151, 8));
        Render2D.DrawText(font, _demo.Vertical ? "V  Lake" : "V  Wall", Color.White, new Float2(233, 8));
        Render2D.DrawText(font, "H  Shadows", capture.ReflectShadows ? Accent : Color.Orange, new Float2(294, 8));
        Render2D.DrawText(font, "K  Sky", capture.ReflectSky ? Accent : Color.Orange, new Float2(384, 8));
        Render2D.DrawText(font, "C  Clip", capture.ClipGeometry ? Accent : Color.Orange, new Float2(436, 8));
        Render2D.DrawText(font, "P  Water", Color.White, new Float2(488, 8));
        Render2D.DrawText(font, "F1  Hide", Color.White, new Float2(561, 8));
    }
}
