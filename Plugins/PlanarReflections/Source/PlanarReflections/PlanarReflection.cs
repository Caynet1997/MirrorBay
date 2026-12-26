using System;
using FlaxEngine;

namespace PlanarReflections;

/// <summary>
/// One-sided reflection across the actor's local XZ plane. Local +Y faces the viewer.
/// Each component owns one offscreen task. The host owns the source camera.
/// </summary>
public sealed class PlanarReflection : Script
{
    /// <summary>Leave empty to follow Camera.MainCamera.</summary>
    public Camera SourceCamera;
    public LayersMask ReflectionLayers = new LayersMask(uint.MaxValue);
    [Limit(0.1f, 1f)] public float ResolutionScale = 0.75f;
    public bool ReflectSky = true;
    public bool ReflectShadows = true;
    public bool ClipGeometry = true;
    /// <summary>Overlap behind the plane in centimetres, for avoiding seams.</summary>
    [Limit(0, 10)] public float ClipBias = 0.02f;

    private Camera _camera;
    private SceneRenderTask _task;
    private GPUTexture _texture;
    private Vector3 _center, _normal;
    private float _bias;

    /// <summary>Borrowed NoPostFx output. Null when inactive or viewing the back face.
    /// Sample at (screenU, 1-screenV). Never destroy this texture from a consumer.</summary>
    [HideInEditor, NoSerialize]
    public GPUTexture Texture => IsReady ? _texture : null;

    [HideInEditor, NoSerialize]
    public bool IsReady => _task && _task.Enabled && _texture && _texture.IsAllocated;

    /// <summary>Snapshot of the capture view for diagnostics. Read after rendering.</summary>
    public bool TryGetView(out RenderView view)
    {
        if (!IsReady)
        {
            view = default;
            return false;
        }
        view = _task.View;
        return true;
    }

    public override void OnEnable()
    {
        _texture = new GPUTexture();
        _camera = new Camera
        {
            Name = "Planar reflection",
            HideFlags = HideFlags.DontSave,
            RenderMode = ViewMode.NoPostFx,
        };
        _task = new SceneRenderTask
        {
            Enabled = false,
            Order = -100,
            Camera = _camera,
            Output = _texture,
            AllowGlobalCustomPostFx = false,
        };
        _task.PreRender += Clip;
    }

    public override void OnDisable()
    {
        if (_task)
        {
            _task.Enabled = false;
            _task.PreRender -= Clip;
        }
        Destroy(ref _task);
        Destroy(ref _camera);
        Destroy(ref _texture);
    }

    // SceneRenderTask copies the camera BEFORE PreRender, so sync it here.
    public override void OnLateUpdate()
    {
        var source = SourceCamera ? SourceCamera : Camera.MainCamera;
        var main = MainRenderTask.Instance;
        var size = main ? main.Viewport.Size : Float2.Zero;
        var plane = Actor.Transform;
        _center = plane.Translation;
        _normal = plane.Up;
        if (!source || !source.UsePerspective || size.X < 2 || size.Y < 2)
        {
            _task.Enabled = false;
            return;
        }

        var t = source.Transform;
        var distance = Vector3.Dot(t.Translation - _center, _normal);
        if (distance <= 0.001f)
        {
            _task.Enabled = false;
            return;
        }
        _bias = Mathf.Clamp(ClipBias, 0, (float)distance * 0.5f);
        float scale = Mathf.Clamp(ResolutionScale, 0.1f, 1);
        int width = Math.Max(2, (int)Math.Round(size.X * scale));
        int height = Math.Max(2, (int)Math.Round(size.Y * scale));
        if (!_texture.IsAllocated || _texture.Width != width || _texture.Height != height)
        {
            _task.Enabled = false;
            var desc = GPUTextureDescription.New2D(width, height, PixelFormat.R16G16B16A16_Float,
                GPUTextureFlags.RenderTarget | GPUTextureFlags.ShaderResource);
            if (_texture.Init(ref desc))
            {
                Debug.LogError("Cannot allocate planar reflection target.");
                Enabled = false;
                return;
            }
        }
        if (!_task.Enabled) _task.CameraCut();

        var eye = t.Translation - 2 * distance * _normal;
        var forward = Vector3.Reflect(t.Forward, _normal);
        var up = Vector3.Reflect(t.Up, _normal);
        _camera.Transform = new Transform(eye, Quaternion.LookRotation(forward, -up));
        _camera.NearPlane = source.NearPlane;
        _camera.FarPlane = source.FarPlane;
        _camera.FieldOfView = source.FieldOfView;
        _camera.CustomAspectRatio = source.CustomAspectRatio > 0 ? source.CustomAspectRatio : size.X / size.Y;
        _camera.RenderLayersMask = ReflectionLayers;
        _camera.RenderFlags = ViewFlags.SkyLights | ViewFlags.DirectionalLights | ViewFlags.SpecularLight |
                              ViewFlags.PointLights | ViewFlags.SpotLights |
                              (ReflectSky ? ViewFlags.Sky : ViewFlags.None) |
                              (ReflectShadows ? ViewFlags.Shadows : ViewFlags.None);
        _task.Enabled = true;
    }

    private void Clip(GPUContext context, ref RenderContext frame)
    {
        if (!ClipGeometry) return;
        ref var view = ref frame.View;
        var projection = view.Projection;
        var cameraView = view.View;
        var bounds = view.CullingFrustum;

        // Camera-relative world space, row vectors. Transform the plane as a covector.
        float d = (float)Vector3.Dot(view.Origin - _center, _normal) + _bias;
        var worldPlane = new Float4((Float3)_normal, d);
        var plane = Float4.Transform(worldPlane, Matrix.Transpose(view.IV));

        // Set near depth to the mirror plane and preserve the opposite far corner.
        // Flax uses [0, 1] depth, with near at 1 under reverse Z.
        bool reverseZ = projection.M43 > 0;
        var corner = new Float4(plane.X < 0 ? -1 : 1, plane.Y < 0 ? -1 : 1, reverseZ ? 0 : 1, 1);
        float distance = Float4.Dot(plane, Float4.Transform(corner, view.IP));
        if (distance <= 1e-5f)
        {
            // No ray reaches the plane within the frustum.
            view.RenderLayersMask = new LayersMask(0);
            return;
        }
        var oblique = projection;
        var near = plane / distance;
        oblique.Column3 = reverseZ ? projection.Column4 - near : near;
        view.SetUp(ref cameraView, ref oblique);

        // Flax 1.13 draws with Frustum.Matrix and reconstructs with IP/IVP.
        // Keep those oblique, but retain the symmetric lens for CSM and finite
        // bounds for sky and CPU culling. Never jitter or UpdateCachedData here.
        view.Projection = projection;
        view.NonJitteredProjection = projection;
        view.CullingFrustum = bounds;
    }
}
