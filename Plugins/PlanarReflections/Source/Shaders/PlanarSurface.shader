#include "./Flax/Common.hlsl"
#include "./Flax/PostFX/GammaCorrectionCommon.hlsl"

// All world-space vectors are relative to the main eye. This pass runs on
// the main perspective view before tone mapping and never samples its own output.
META_CB_BEGIN(0, SurfaceData)
    float4 EyeToPlane; // plane center relative to camera, signed distance from eye
    float4 Normal;     // front normal, display mode (0 mirror, 1 raw, 2 comparison)
    float4 Tangent;    // local X, half width (zero means unbounded)
    float4 Bitangent;  // local Z, half length
    float4 RightAxis;  // camera right, inverse projection X scale
    float4 UpAxis;     // camera up, inverse projection Y scale
    float4 ForwardAxis;// camera forward, inverse viewport width
    float4 ProjectionZ;// M33, M43, M31, M32
    float4 ColorSpace; // x = 1 in a gamma project (NoPostFx already matches the main view)
    float4 Tint;       // linear tint, reflectivity
META_CB_END

Texture2D SceneColor : register(t0);
Texture2D<float> SceneDepth : register(t1);
Texture2D Mirror : register(t2);

float3 SampleCapture(float2 uv)
{
    float3 color = Mirror.SampleLevel(SamplerLinearClamp, uv, 0).rgb;
    return ColorSpace.x > 0.5 ? color : sRGBToLinear(color);
}

META_PS(true, FEATURE_LEVEL_SM5)
float4 PS_Mirror(Quad_VS2PS input) : SV_Target
{
    float2 uv = input.TexCoord;
    if (Normal.w == 1)
        return float4(SampleCapture(uv), 1);

    float4 original = SceneColor.SampleLevel(SamplerLinearClamp, uv, 0);
    if (Normal.w == 2)
    {
        if (abs(uv.x - 0.5) < ForwardAxis.w)
            return float4(0.82, 0.92, 1, 1);
        if (uv.x < 0.5)
            return original;
    }

    // Ray parameter equals view-space Z, matching the reconstructed scene depth.
    float2 ndc = uv * float2(2, -2) + float2(-1, 1) - ProjectionZ.zw;
    float3 ray = ForwardAxis.xyz + RightAxis.xyz * (ndc.x * RightAxis.w) + UpAxis.xyz * (ndc.y * UpAxis.w);
    float towards = -dot(ray, Normal.xyz);
    if (towards <= 1e-5)
        return original;
    float z = EyeToPlane.w / towards;
    float raw = SceneDepth.SampleLevel(SamplerPointClamp, uv, 0);
    float sceneZ = ProjectionZ.y / (raw - ProjectionZ.x);
    if (z <= 0 || z >= sceneZ)
        return original;

    float3 local = z * ray - EyeToPlane.xyz;
    if ((Tangent.w > 0 && abs(dot(local, Tangent.xyz)) > Tangent.w) ||
        (Bitangent.w > 0 && abs(dot(local, Bitangent.xyz)) > Bitangent.w))
        return original;

    // Negating reflected up preserves the view's right axis for any plane.
    float2 projected = ndc * 0.5 + 0.5;
    float3 reflected = SampleCapture(projected);
    return float4(lerp(original.rgb, reflected * Tint.rgb, saturate(Tint.a)), original.a);
}
