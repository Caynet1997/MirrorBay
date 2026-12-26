using System;
using System.Runtime.InteropServices;
using FlaxEngine;

namespace PlanarReflections;

public enum MirrorDisplay
{
    Mirror,
    Capture,
    Compare,
}

/// <summary>
/// Optional depth-tested planar mirror in the main view. No mesh, material,
/// compute shader or application-specific code required.
/// </summary>
public sealed class MirrorSurface : PostProcessEffect
{
    /// <summary>Defaults to the PlanarReflection on this actor.</summary>
    public PlanarReflection Capture;
    /// <summary>Full width and length along local X/Z in cm. Zero means unbounded on that axis.</summary>
    public Float2 Size;
    public Color Tint = Color.White;
    [Limit(0, 1)] public float Reflectivity = 1;
    public MirrorDisplay Display;

    private Shader _shader;
    private GPUPipelineState _pipeline;
    private MainRenderTask _main;

    [StructLayout(LayoutKind.Sequential)]
    private struct SurfaceData
    {
        public Float4 EyeToPlane, Normal, Tangent, Bitangent;
        public Float4 Right, Up, Forward, ProjectionZ, ColorSpace, Tint;
    }

    public override void OnEnable()
    {
        if (!Capture) Capture = Actor.GetScript<PlanarReflection>();
        if (!Capture)
        {
            Debug.LogError("MirrorSurface needs a PlanarReflection on this actor or assigned to Capture.");
            return;
        }
        Location = PostProcessEffectLocation.BeforePostProcessingPass;
        UseSingleTarget = false;
        _shader = Content.LoadAsync<Shader>(ReflectionsPlugin.SurfaceShader);
        _main = MainRenderTask.Instance;
        _main?.AddCustomPostFx(this);
    }

    public override void OnDisable()
    {
        if (_main) _main.RemoveCustomPostFx(this);
        _main = null;
        Destroy(ref _pipeline);
        _shader = null;
    }

    public override bool CanRender()
    {
        return base.CanRender() && Capture && Capture.IsReady && _shader && _shader.IsLoaded;
    }

    public override unsafe void Render(GPUContext context, ref RenderContext frame, GPUTexture input, GPUTexture output)
    {
        var gpu = _shader.GPU;
        if (!_pipeline)
        {
            var desc = GPUPipelineState.Description.DefaultFullscreenTriangle;
            desc.PS = gpu.GetPS("PS_Mirror");
            _pipeline = new GPUPipelineState();
            if (_pipeline.Init(ref desc))
            {
                Destroy(ref _pipeline);
                context.Draw(output, input);
                return;
            }
        }

        ref var view = ref frame.View;
        var iv = view.IV;
        var p = view.Projection;
        var plane = Capture.Actor.Transform;
        var delta = plane.Translation - view.WorldPosition;
        var data = new SurfaceData
        {
            EyeToPlane = new Float4((Float3)delta, (float)-Vector3.Dot(delta, plane.Up)),
            Normal = new Float4((Float3)plane.Up, (float)Display),
            Tangent = new Float4((Float3)plane.Right, Size.X * 0.5f),
            Bitangent = new Float4((Float3)plane.Forward, Size.Y * 0.5f),
            Right = new Float4(iv.M11, iv.M12, iv.M13, 1 / p.M11),
            Up = new Float4(iv.M21, iv.M22, iv.M23, 1 / p.M22),
            Forward = new Float4(iv.M31, iv.M32, iv.M33, 1f / output.Width),
            ProjectionZ = new Float4(p.M33, p.M43, p.M31, p.M32),
            ColorSpace = new Float4(Graphics.GammaColorSpace ? 1 : 0, 0, 0, 0),
            Tint = new Float4(Tint.R, Tint.G, Tint.B, Reflectivity),
        };
        var cb = gpu.GetCB(0);
        context.UpdateCB(cb, new IntPtr(&data));
        context.BindCB(0, cb);
        context.SetViewportAndScissors(output.Width, output.Height);
        context.SetRenderTarget(output.View());
        context.BindSR(0, input);
        context.BindSR(1, frame.Buffers.DepthBuffer);
        context.BindSR(2, Capture.Texture);
        context.SetState(_pipeline);
        context.DrawFullscreenTriangle();
        context.ResetRenderTarget();
        context.ResetSR();
        context.ResetCB();
    }
}
