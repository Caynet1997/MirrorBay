#include "./Flax/Common.hlsl"
#include "./Flax/PostFX/GammaCorrectionCommon.hlsl"

// All distances, including wave height, are in Flax world units (cm).
META_CB_BEGIN(0, WaterData)
    float4 StepData;     // dt, (speed / cell size)^2, count, clock
    float4 Lake;         // center xyz, side length
    float4 Eye;          // camera position, wind amplitude
    float4 RightAxis;    // camera right, inverse projection X scale
    float4 UpAxis;       // camera up, inverse projection Y scale
    float4 ForwardAxis;  // camera forward, inverse grid spacing
    float4 ProjectionZ;  // M33, M43, M31, M32
    float4 Sun;          // direction to sun, reflection inspector
    float4 Weather;      // rain intensity, resolution xy, unused
META_CB_END

Texture2D<float4> State : register(t0);
StructuredBuffer<float4> Impulses : register(t1); // texel xy, radius, impulse
Texture2D SceneColor : register(t2);
Texture2D<float> SceneDepth : register(t3);
Texture2D Mirror : register(t4);
Texture2D<float4> Surface : register(t5);
RWTexture2D<float4> Result : register(u0);

float4 Fetch(int2 p, int size)
{
    return State.Load(int3(clamp(p, 0, size - 1), 0));
}

// Symplectic integration with absorbing edges. One impulse lasts exactly one tick.
META_CS(true, FEATURE_LEVEL_SM5)
[numthreads(8,8,1)]
void CS_Waves(uint3 thread : SV_DispatchThreadID)
{
    int2 p = thread.xy;
    uint width, height;
    State.GetDimensions(width, height);
    float4 c = State[p];
    float lap = Fetch(p + int2(-1,0), width).r + Fetch(p + int2(1,0), width).r
              + Fetch(p + int2(0,-1), width).r + Fetch(p + int2(0,1), width).r - 4 * c.r;
    float dt = StepData.x;
    float velocity = (c.g + lap * StepData.y * dt) * exp(-1.15 * dt);
    float foam = c.b * exp(-1.9 * dt);
    for (int i = 0; i < (int)StepData.z; ++i)
    {
        float4 f = Impulses[i];
        float2 offset = (float2(p) + 0.5 - f.xy) / f.z;
        float q = saturate(1.0 - dot(offset, offset));
        velocity -= f.w * q * q;
        foam += q * q * abs(f.w) * 0.0018;
    }
    float2 margin = min(float2(p), float2(width - 1, height - 1) - p);
    float damping = smoothstep(0, 14, min(margin.x, margin.y));
    float h = c.r + velocity * dt;
    Result[p] = float4(clamp(h, -24, 24) * damping, clamp(velocity, -600, 600) * damping,
                       saturate(foam + dt * max(abs(lap) - 2.0, 0) * 0.28), 0);
}

META_CS(true, FEATURE_LEVEL_SM5)
[numthreads(8,8,1)]
void CS_Normals(uint3 thread : SV_DispatchThreadID)
{
    uint w, h;
    State.GetDimensions(w, h);
    int2 p = thread.xy;
    float2 grad = float2(Fetch(p + int2(1,0), w).r - Fetch(p - int2(1,0), w).r,
                         Fetch(p + int2(0,1), w).r - Fetch(p - int2(0,1), w).r);
    // XZ normal slope, displacement, foam. UV increases with world X and Z.
    Result[p] = float4(-grad * (0.5 * ForwardAxis.w), State[p].rb);
}

// Small, filtered copy for the buoyancy samples.
META_CS(true, FEATURE_LEVEL_SM5)
[numthreads(8,8,1)]
void CS_Probe(uint3 thread : SV_DispatchThreadID)
{
    uint w, h;
    Result.GetDimensions(w,h);
    Result[thread.xy] = State.SampleLevel(SamplerLinearClamp, (thread.xy + 0.5) / float2(w,h), 0);
}

float3 ViewRay(float2 uv)
{
    float2 ndc = uv * float2(2, -2) + float2(-1, 1) - ProjectionZ.zw;
    return ForwardAxis.xyz + RightAxis.xyz * (ndc.x * RightAxis.w) + UpAxis.xyz * (ndc.y * UpAxis.w);
}

// Uses the original perspective transform, including its actual Z convention.
float ViewDepth(float2 uv)
{
    float raw = SceneDepth.SampleLevel(SamplerPointClamp, uv, 0);
    return ProjectionZ.y / (raw - ProjectionZ.x);
}

float2 WindSlope(float2 p, float t)
{
    float2 q = p + 11 * sin(p.yx * 0.017 + t * 0.72);
    float4 phase = q.x * float4(.036,.071,.117,-.144) + q.y * float4(.061,-.023,.043,.095);
    phase += t * float4(1.95,2.75,3.1,-3.9);
    float4 waves = sin(phase);
    return float2(dot(waves, float4(.26,.33,.18,-.15)), dot(waves, float4(.51,-.28,.12,.09)));
}

float4 ShadeWater(float2 uv)
{
    float4 original = SceneColor.SampleLevel(SamplerLinearClamp, uv, 0);
    float3 ray = ViewRay(uv);
    if (ray.y >= -0.001 || Eye.y <= Lake.y)
        return original;
    float z = (Lake.y - Eye.y) / ray.y;
    float3 hit = Eye.xyz + z * ray;
    float2 st = (hit.xz - Lake.xz) / Lake.w + 0.5;
    float inside = saturate(min(min(st.x, st.y), min(1 - st.x, 1 - st.y)) * 30);
    float4 field = Surface.SampleLevel(SamplerLinearClamp, st, 0) * inside;
    z += field.z / min(ray.y, -0.1);
    float sceneZ = ViewDepth(uv);
    if (sceneZ <= z || z <= 0)
        return original;

    float3 V = -normalize(ray);
    float2 slope = field.xy + WindSlope(hit.xz, StepData.w) * Eye.w * (1 - smoothstep(2200, 7300, z));
    float3 N = normalize(float3(slope.x, 1, slope.y));
    float2 screenSlope = float2(dot(slope, RightAxis.xz), dot(slope, ForwardAxis.xz));
    float edge = saturate(18 * min(min(uv.x, uv.y), min(1-uv.x, 1-uv.y)));
    float2 offset = screenSlope * float2(.14,.24) * edge;
    // The reflected camera negates reflected-up so only V needs mirroring.
    float2 mirrorUV = float2(uv.x, 1 - uv.y) + offset;
    float3 reflected = sRGBToLinear(Mirror.SampleLevel(SamplerLinearClamp, mirrorUV, 0).rgb);

    float2 refractUV = uv - offset * .58 * saturate((sceneZ - z) * .02);
    float backZ = ViewDepth(refractUV);
    float backY = Eye.y + ViewRay(refractUV).y * backZ;
    // Reject a distorted sample if it would pull a foreground object into the water.
    if (backY > Lake.y + field.z || backZ < z || any(refractUV < 0) || any(refractUV > 1))
    {
        refractUV = uv;
        backZ = sceneZ;
    }
    float3 below = SceneColor.SampleLevel(SamplerLinearClamp, refractUV, 0).rgb;
    float distanceInWater = max(0, backZ - z) * length(ray);
    float3 transmit = exp(-float3(.012,.0055,.0047) * distanceInWater);
    float3 scattered = lerp(float3(.013,.19,.18), float3(.006,.073,.107), saturate(distanceInWater / 900));
    float3 refracted = lerp(scattered, below, transmit);
    float fresnel = .105 + .895 * pow(1 - saturate(dot(N, V)), 4.1);
    float3 col = lerp(refracted, reflected, fresnel);
    // Short-lived highlights and dark troughs keep circular waves visible even
    // against a featureless reflection. Gradients come from the simulated height.
    float crest = dot(field.xy, float2(.65, .76));
    col *= 1 + clamp(crest * 2.8, -.28, .32);
    col += float3(.26,.44,.45) * smoothstep(.055,.26,abs(crest));
    float glint = pow(saturate(dot(reflect(-V, N), Sun.xyz)), 480);
    col += glint * float3(3.0,2.6,1.8);
    float foam = saturate(field.a + .34 * (1 - smoothstep(0, 11, distanceInWater)));
    return float4(lerp(col, float3(.8,.95,.96), foam), original.a);
}

// Two depths of falling streaks. Water impacts are separate world-space impulses.
float RainStreaks(float2 pixel, float scale, float fallSpeed)
{
    pixel.x += pixel.y * .16;
    float2 p = (pixel - float2(0, StepData.w * fallSpeed)) / (float2(29, 104) * scale);
    float2 id = floor(p);
    float2 seed = frac(sin(float2(dot(id, float2(37.1, 17.3)), dot(id, float2(13.2, 89.4)))) * 4389.32);
    float2 d = abs(frac(p) - (.14 + seed * .72));
    return saturate(1 - d.x * 26) * saturate(1 - d.y * 8) * step(seed.y, .54 * Weather.x);
}

META_PS(true, FEATURE_LEVEL_SM5)
float4 PS_Water(Quad_VS2PS input) : SV_Target
{
    if (Sun.w > 0.5)
        return float4(sRGBToLinear(Mirror.SampleLevel(SamplerLinearClamp, input.TexCoord, 0).rgb), 1);
    float4 result = ShadeWater(input.TexCoord);
    if (Weather.x > 0)
    {
        float2 pixel = input.TexCoord * Weather.yz;
        float rain = RainStreaks(pixel, 1.25, 1020) + .68 * RainStreaks(pixel, .8, 671);
        result.rgb = lerp(result.rgb, float3(.64,.79,.87), .23 * rain);
    }
    return result;
}
