using System;
using FlaxEngine;
using Object = FlaxEngine.Object;

namespace MirrorBay;

/// <summary>Reflects the scene across a horizontal plane and clips geometry at the waterline.</summary>
internal sealed class PlanarMirror : IDisposable
{
    private readonly Camera _camera;
    private readonly SceneRenderTask _task;
    private float _level;
    public readonly GPUTexture Color = new GPUTexture();
    internal RenderView View => _task.View;

    public PlanarMirror()
    {
        _camera = new Camera
        {
            Name = "Water reflection",
            HideFlags = HideFlags.DontSave,
            RenderMode = ViewMode.NoPostFx,
        };
        _task = new SceneRenderTask { Enabled = false, Order = -100, Camera = _camera, Output = Color };
        _task.PreRender += Clip;
    }

    // Sync before SceneRenderTask copies the camera. The water is horizontal.
    public void Sync(Camera source, float level, float scale, LayersMask layers, bool shadows)
    {
        var size = MainRenderTask.Instance.Viewport.Size;
        if (!source || !source.UsePerspective || size.X < 2 || size.Y < 2 || source.Position.Y <= level)
        {
            _task.Enabled = false;
            return;
        }

        int w = Math.Max(2, (int)Math.Round(size.X * scale));
        int h = Math.Max(2, (int)Math.Round(size.Y * scale));
        if (Color.Width != w || Color.Height != h)
        {
            var desc = GPUTextureDescription.New2D(w, h, PixelFormat.R16G16B16A16_Float,
                GPUTextureFlags.RenderTarget | GPUTextureFlags.ShaderResource);
            if (Color.Init(ref desc))
                throw new InvalidOperationException("Cannot allocate the water reflection target.");
            _task.CameraCut();
        }
        _level = level;
        var t = source.Transform;
        var eye = t.Translation;
        eye.Y = 2 * level - eye.Y;
        var forward = t.Forward;
        forward.Y = -forward.Y;
        var up = t.Up;
        up.Y = -up.Y;
        _camera.Transform = new Transform(eye, Quaternion.LookRotation(forward, -up));
        _camera.NearPlane = source.NearPlane;
        _camera.FarPlane = source.FarPlane;
        _camera.FieldOfView = source.FieldOfView;
        _camera.CustomAspectRatio = source.CustomAspectRatio > 0 ? source.CustomAspectRatio : size.X / size.Y;
        _camera.RenderLayersMask = layers;
        _camera.RenderFlags = ViewFlags.Sky | ViewFlags.SkyLights | ViewFlags.DirectionalLights |
                              ViewFlags.SpecularLight | ViewFlags.PointLights | ViewFlags.SpotLights |
                              (shadows ? ViewFlags.Shadows : ViewFlags.None);
        _task.Enabled = true;
    }

    // RenderView.CopyFrom has populated this frame's view by the time PreRender runs.
    private void Clip(GPUContext context, ref RenderContext frame)
    {
        ref var view = ref frame.View;
        var projection = view.Projection;
        var cameraView = view.View;
        var bounds = view.CullingFrustum;

        // Flax uses camera-relative positions and row vectors. Keep the bias below
        // the waterline and the reflected eye strictly outside the retained half-space.
        float relativeLevel = (float)(_level - view.Origin.Y);
        float bias = Mathf.Min(0.02f, (relativeLevel - view.Position.Y) * .5f);
        var worldPlane = new Float4(0, 1, 0, bias - relativeLevel);
        var plane = Float4.Transform(worldPlane, Matrix.Transpose(view.IV));

        // Map the water plane to the near depth and keep the opposite far corner
        // fixed. Flax uses [0, 1] depth, with near at 1 under reverse Z.
        bool reverseZ = projection.M43 > 0;
        var corner = new Float4(plane.X < 0 ? -1 : 1, plane.Y < 0 ? -1 : 1, reverseZ ? 0 : 1, 1);
        var farPoint = Float4.Transform(corner, view.IP);
        float distance = Float4.Dot(plane, farPoint);
        if (distance <= 1e-5f)
        {
            // No ray reaches the water within the frustum. Avoid a singular projection.
            view.RenderLayersMask = new LayersMask(0);
            return;
        }

        var oblique = projection;
        var near = plane / distance;
        oblique.Column3 = reverseZ ? projection.Column4 - near : near;
        view.SetUp(ref cameraView, ref oblique);

        // In Flax 1.13 materials use Frustum.Matrix, with IP/IVP for reconstruction.
        // Keep those oblique. CSM needs the symmetric lens and Sky uses the CPU
        // culling bounds. Prepare copies Projection into NonJitteredProjection.
        // TAA jitter or UpdateCachedData here would overwrite the oblique matrices.
        view.Projection = projection;
        view.NonJitteredProjection = projection;
        view.CullingFrustum = bounds;
    }

    public bool Ready => _task.Enabled && Color.Width > 0;

    public void Dispose()
    {
        _task.Enabled = false;
        _task.PreRender -= Clip;
        Object.Destroy(_task);
        Object.Destroy(_camera);
        Object.Destroy(Color);
    }
}
