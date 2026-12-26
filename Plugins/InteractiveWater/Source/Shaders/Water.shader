#include "./Flax/Common.hlsl"
#include "./Flax/PostFX/GammaCorrectionCommon.hlsl"

META_CB_BEGIN(0, StepData)
    float4 Solver;       // dt, (wave speed / cell size)^2, drag, impact count
    float4 GridData;     // cells per cm, grid side, tiles per row, probe scale
    float4 Scroll;       // logical origin in storage xy, signed travel in cells zw
    float4 ParentMap;    // center in parent UV, relative size, enabled
    float4 ChildMap;     // center in child UV, relative size, quarter-cell filter radius
    float4 RingUV;       // parent storage offset xy, child storage offset zw
META_CB_END

META_CB_BEGIN(1, WaterData)
    float4 Lake;         // center xyz, side length in cm
    float4 Eye;          // camera position, wind
    float4 RightAxis;    // right, inverse projection scale X
    float4 UpAxis;       // up, inverse projection scale Y
    float4 ForwardAxis;  // forward, clock
    float4 ProjectionZ;  // M33, M43, M31, M32
    float4 Sun;          // direction to sun, enabled
    float4 Weather;      // grid side, viewport xy, reflection source
    float4 Shallow;      // shallow tint, absorption
    float4 Deep;         // deep tint, finite bounds
    float4 RainMotion;   // drift velocity xz, tick interpolation, opacity
    float4 MidPatch;     // world XZ center, side in cm, grid resolution (zero if absent)
    float4 FarPatch;
    float4 WaveA;        // world wave vector XZ, height, current phase
    float4 WaveB;
    float4 WaveC;
META_CB_END

struct Stamp
{
    float4 Shape;  // center xy and radius in cells, speed in cm/s
    float4 Motion; // heading xz, kind (0 rain, 1 impact, 2 wake), padding
};

Texture2D<float4> State : register(t0);
StructuredBuffer<Stamp> Impulses : register(t1);
Texture2D SceneColor : register(t2);
Texture2D<float> SceneDepth : register(t3);
Texture2D Mirror : register(t4);
Texture2D<float4> Surface : register(t5);
StructuredBuffer<float4> Falling : register(t6);
StructuredBuffer<uint4> TileMasks : register(t7);
Texture2D<float4> ParentState : register(t8);
Texture2D<float4> ChildState : register(t9);
Texture2D<float4> MidSurface : register(t10);
Texture2D<float4> FarSurface : register(t11);
RWTexture2D<float4> Result : register(u0);

int2 Bounded(int2 p)
{
    return clamp(p, 0, (int)GridData.y - 1);
}

// Convert only valid logical coordinates. Clamp stencil neighbors at the real pond
// edge BEFORE wrapping into storage. The physical seam has no boundary condition.
int2 Physical(int2 p)
{
    int n = (int)GridData.y;
    int2 q = p + (int2)Scroll.xy;
    return int2(q.x >= n ? q.x - n : q.x, q.y >= n ? q.y - n : q.y);
}

// State textures stay in ring order. These reads are strictly inside the neighboring
// logical domain, so hardware wrap is needed only at the physical seam.
float3 FromParent(float2 local)
{
    float2 uv = ParentMap.xy + local * ParentMap.z + RingUV.xy;
    return ParentState.SampleLevel(SamplerLinearWrap, uv, 0).rgb;
}

float3 FromChild(float2 uv)
{
    float2 d = ChildMap.ww;
    float2 e = d * float2(-1, 1);
    uv += RingUV.zw;
    return .25 * (ChildState.SampleLevel(SamplerLinearWrap, uv + d, 0).rgb
                + ChildState.SampleLevel(SamplerLinearWrap, uv - d, 0).rgb
                + ChildState.SampleLevel(SamplerLinearWrap, uv + e, 0).rgb
                + ChildState.SampleLevel(SamplerLinearWrap, uv - e, 0).rgb);
}

// Dispatch one thread per exposed texel. Columns cover the whole height.
// Rows exclude those columns, so diagonal travel never writes the corner twice.
META_CS(true, FEATURE_LEVEL_SM5)
[numthreads(128,1,1)]
void CS_ClearEntering(uint3 thread : SV_DispatchThreadID)
{
    uint n = (uint)GridData.y;
    uint columns = (uint)abs(Scroll.z);
    uint rows = (uint)abs(Scroll.w);
    uint i = thread.x;
    uint2 p;
    if (i < columns * n)
    {
        p = uint2(i / n, i % n);
        if (Scroll.z > 0) p.x += n - columns;
    }
    else
    {
        i -= columns * n;
        uint remaining = max(1u, n - columns);
        if (i >= rows * remaining) return;
        p = uint2(i % remaining, i / remaining);
        if (Scroll.z < 0) p.x += columns;
        if (Scroll.w > 0) p.y += n - rows;
    }
    float3 initial = 0;
    if (ParentMap.w > 0) initial = FromParent((float2(p) + .5) / n - .5);
    Result[Physical(int2(p))] = float4(initial, 0);
}

float CubicPatch(float radiusSquared)
{
    float q = saturate(1 - radiusSquared);
    return q * q * q;
}

float Pressure(int2 p, Stamp stamp)
{
    float2 r = (float2(Bounded(p)) + .5 - stamp.Shape.xy) / stamp.Shape.z;
    if (stamp.Motion.z == 2)
    {
        // Sweep the bow back towards the two shoulders. The flanks of the pressure
        // depression displace water sideways as the source moves through the lake.
        float2 dir = stamp.Motion.xy;
        float across = dot(r, float2(-dir.y, dir.x));
        float along = dot(r, dir) + .56 * (sqrt(across * across + .0225) - .15);
        return .52 * CubicPatch(2.15 * along * along + 1.68 * across * across);
    }
    float r2 = dot(r, r);
    float broad = CubicPatch(r2);
    // A narrower pressure core adds a short, sharper crest to the expanding ring.
    if (stamp.Motion.z == 1 && stamp.Shape.z >= 6)
        return .53 * broad + (.47 * .36) * CubicPatch(r2 / .36);
    return broad;
}

float Impact(int2 p, Stamp stamp)
{
    float reach = stamp.Shape.z * (stamp.Motion.z == 2 ? 1.25 : 1) + 1;
    if (any(abs(float2(p) + .5 - stamp.Shape.xy) > reach)) return 0;
    // The discrete divergence sums to zero even when the footprint crosses an edge.
    float diff = Pressure(p + int2(1,0), stamp) + Pressure(p - int2(1,0), stamp)
               + Pressure(p + int2(0,1), stamp) + Pressure(p - int2(0,1), stamp)
               - 4 * Pressure(p, stamp);
    return diff * (stamp.Shape.z * stamp.Shape.z / 12) * stamp.Shape.w;
}

float LocalForcing(uint2 p)
{
    if (Solver.w < 1) return 0;
    uint2 tile = p / 32;
    uint4 mask = TileMasks[tile.y * (uint)GridData.z + tile.x];
    float sum = 0;
    [unroll] for (uint i = 0; i < 3; i++)
    {
        uint bits = mask[i];
        [loop] while (bits != 0)
        {
            uint index = i * 32 + firstbitlow(bits);
            sum += Impact(int2(p), Impulses[index]);
            bits &= bits - 1;
        }
    }
    return sum;
}

float H(int2 p)
{
    return State[Physical(Bounded(p))].r;
}

META_CS(true, FEATURE_LEVEL_SM5)
[numthreads(8,8,1)]
void CS_Waves(uint3 thread : SV_DispatchThreadID)
{
    int2 p = thread.xy;
    int2 address = Physical(p);
    float3 c = State[address].rgb;
    // Isotropic nine-point Laplacian reduces grid-aligned distortion of circular fronts.
    float axial = H(p + int2(1,0)) + H(p - int2(1,0)) + H(p + int2(0,1)) + H(p - int2(0,1));
    float diag = H(p + int2(1,1)) + H(p - int2(1,1)) + H(p + int2(1,-1)) + H(p - int2(1,-1));
    float lap = (4 * axial + diag - 20 * c.r) / 6;
    float impulse = LocalForcing(thread.xy);
    float dt = Solver.x;
    float2 edge = min(float2(p), GridData.y - 1 - float2(p));
    float sponge = 1 - smoothstep(0, GridData.y * .046875, min(edge.x, edge.y));
    float v = c.g + dt * (Solver.y * lap - 1.6 * c.r) + impulse;
    v *= exp(-dt * (Solver.z + 19 * sponge * sponge));
    v = clamp(v, -680, 680);
    float h = clamp(c.r + v * dt, -24, 24);
    // Foam follows energetic impacts and convex crests, not the entire wave slope.
    float curvature = -lap * GridData.x * GridData.x;
    float foam = c.b * exp(-3.1 * dt) + max(0, abs(impulse) - 129) * .0026;
    foam += smoothstep(.035, .11, curvature) * saturate(h * .24) * (dt * 2.6);
    float3 result = float3(h, v, saturate(foam));
    float2 local = (float2(p) + .5) / GridData.y - .5;
    // Outgoing fine waves drive the coarser interior. Incoming coarse waves drive
    // the outer fringe of the fine grid. Disjoint bands prevent a feedback loop.
    if (ChildMap.w > 0)
    {
        float2 uv = ChildMap.xy + local * ChildMap.z;
        float2 r = abs(uv - .5) * 2;
        float weight = 1 - smoothstep(.60, .76, max(r.x, r.y));
        [branch] if (weight > 0)
            result = lerp(result, FromChild(uv), weight);
    }
    if (ParentMap.w > 0)
    {
        float edgeMix = smoothstep(.80, .98, max(abs(local.x), abs(local.y)) * 2);
        [branch] if (edgeMix > 0)
            result = lerp(result, FromParent(local), edgeMix * (1 - exp(-95 * dt)));
    }
    Result[address] = float4(result, 0);
}

META_CS(true, FEATURE_LEVEL_SM5)
[numthreads(8,8,1)]
void CS_Normals(uint3 thread : SV_DispatchThreadID)
{
    int2 p = thread.xy;
    // Fourth-order central differences preserve slopes at short wavelengths.
    float2 innerSlope = float2(H(p + int2(1,0)) - H(p - int2(1,0)),
                               H(p + int2(0,1)) - H(p - int2(0,1)));
    float2 outerSlope = float2(H(p + int2(2,0)) - H(p - int2(2,0)),
                               H(p + int2(0,2)) - H(p - int2(0,2)));
    // Resolve to a conventional, contiguous UV texture for rendering and external consumers.
    Result[p] = float4((outerSlope - 8 * innerSlope) * (GridData.x / 12), State[Physical(p)].rb);
}

META_CS(true, FEATURE_LEVEL_SM5)
[numthreads(8,8,1)]
void CS_Probe(uint3 thread : SV_DispatchThreadID)
{
    // Keep this reduction in storage order so the 128x128 probe lattice stays world-locked.
    // HeightAt unwraps indices and rejects blocks crossing the logical boundary.
    // Bilinear reads at 2x2 block centers give an area average for all three resolutions.
    uint scale = (uint)GridData.w;
    float2 sum = 0;
    [loop] for (uint y = 1; y < scale; y += 2)
    [loop] for (uint x = 1; x < scale; x += 2)
    {
        float2 uv = float2(thread.xy * scale + uint2(x,y)) / GridData.y;
        sum += State.SampleLevel(SamplerLinearClamp, uv, 0).rg;
    }
    Result[thread.xy] = float4(sum * 4 / (scale * scale), 0, 0);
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
    // Clear depth is sky. Keep the analytic plane visible past the geometry far clip.
    float sky = ProjectionZ.y < 0 ? 1.0 : 0.0;
    if (raw == sky) return 1e10;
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

// Separable Catmull-Rom reconstruction. Merge the two positive weights per axis
// with the hardware linear sampler. Nine taps reconstruct a 4x4 neighborhood.
float4 Reconstruct(float2 uv)
{
    float2 texel = uv * Weather.x - .5;
    float2 base = floor(texel);
    float2 f = texel - base;
    float2 w0 = -.5 * f * (1 - f) * (1 - f);
    float2 w3 = -.5 * f * f * (1 - f);
    float2 w2 = f * (.5 + f * (2 - 1.5 * f));
    float2 middle = 1 - w0 - w3;
    float2 a = (base - .5) / Weather.x;
    float2 b = (base + .5 + w2 / middle) / Weather.x;
    float2 c = (base + 2.5) / Weather.x;
    float3 xs = float3(a.x, b.x, c.x);
    float3 ys = float3(a.y, b.y, c.y);
    float3 wx = float3(w0.x, middle.x, w3.x);
    float3 wy = float3(w0.y, middle.y, w3.y);
    float4 field = 0;
    [unroll] for (int j = 0; j < 3; j++)
    [unroll] for (int i = 0; i < 3; i++)
        field += Surface.SampleLevel(SamplerLinearClamp, float2(xs[i],ys[j]), 0) * (wx[i] * wy[j]);
    return clamp(field, float4(-2,-2,-24,0), float4(2,2,24,1));
}

// World-space analytic displacement is not attached to the camera or any cascade.
// XY stores negative derivatives, Z stores height. See WaterSample.cs for the CPU evaluation.
float3 LongWave(float2 world, float4 mode)
{
    float s, c;
    sincos(dot(world, mode.xy) + mode.w, s, c);
    return float3(-mode.xy * c, s) * mode.z;
}

float3 SwellAt(float2 world, float3 visibility)
{
    return LongWave(world, WaveA) * visibility.x + LongWave(world, WaveB) * visibility.y
         + LongWave(world, WaveC) * visibility.z;
}

// Phase change per pixel on the ray-plane intersection. Suppress each frequency
// separately as it becomes unresolved. Avoid ddx/ddy across the sky or geometry edge.
float3 PhaseSpan(float2 stepXZ)
{
    return abs(float3(dot(stepXZ, WaveA.xy), dot(stepXZ, WaveB.xy), dot(stepXZ, WaveC.xy)));
}

float CascadeWeight(float2 uv)
{
    float2 d = abs(uv - .5) * 2;
    return 1 - smoothstep(.72, .96, max(d.x, d.y));
}

float4 Disturbance(float2 world, float footprintCm)
{
    float2 nearUV = (world - Lake.xz) / Lake.w + .5;
    float nearWeight = CascadeWeight(nearUV);
    float4 value = 0;
    [branch] if (nearWeight < 1 && MidPatch.w > 0)
    {
        float2 midUV = (world - MidPatch.xy) / MidPatch.z + .5;
        float midWeight = CascadeWeight(midUV);
        [branch] if (midWeight < 1 && FarPatch.w > 0)
        {
            float2 farUV = (world - FarPatch.xy) / FarPatch.z + .5;
            float farWeight = CascadeWeight(farUV);
            if (farWeight > 0)
                value = FarSurface.SampleLevel(SamplerLinearClamp, farUV, 0) * farWeight;
        }
        if (midWeight > 0)
            value = lerp(value, MidSurface.SampleLevel(SamplerLinearClamp, midUV, 0), midWeight);
    }
    [branch] if (nearWeight > 0)
    {
        float4 fine = Surface.SampleLevel(SamplerLinearClamp, nearUV, 0);
        // A negative footprint requests the inexpensive height-only estimate.
        float footprint = footprintCm * Weather.x / Lake.w;
        [branch] if (footprint >= 0 && footprint < 1.35)
            fine = lerp(Reconstruct(nearUV), fine, smoothstep(.68, 1.35, footprint));
        fine.xy *= 1 - .65 * smoothstep(1.35, 5, footprint);
        value = lerp(value, fine, nearWeight);
    }
    return value;
}

float4 ShadeWater(float2 uv)
{
    float4 original = SceneColor.SampleLevel(SamplerLinearClamp, uv, 0);
    float3 ray = ViewRay(uv);
    if (ray.y >= -.001 || Eye.y <= Lake.y)
        return original;
    float restZ = (Lake.y - Eye.y) / ray.y;
    float sceneZ = ViewDepth(uv);
    float maxHeight = 24 + WaveA.z + WaveB.z + WaveC.z;
    if (sceneZ < restZ - maxHeight / -ray.y)
        return original;
    float2 world = Eye.xz + restZ * ray.xz;
    float2 edgeDistance = FarPatch.w > 0 ? abs(world - FarPatch.xy) / FarPatch.z
                                       : abs(world - Lake.xz) / Lake.w;
    if (Deep.w > .5 && any(edgeDistance > .5))
        return original;

    float2 pixels = (2 * restZ) * float2(RightAxis.w, UpAxis.w) / Weather.yz;
    float2 dx = (RightAxis.xz - ray.xz * (RightAxis.y / ray.y)) * pixels.x;
    float2 dy = (UpAxis.xz - ray.xz * (UpAxis.y / ray.y)) * pixels.y;
    float footprintCm = sqrt(max(dot(dx, dx), dot(dy, dy)));
    float3 visibility = 1 - smoothstep(1.4, 3.14, max(PhaseSpan(dx), PhaseSpan(dy)));
    float rise = SwellAt(world, visibility).z + Disturbance(world, -1).z;
    world += ray.xz * (.68 * rise / min(ray.y, -.22));
    float4 field = Disturbance(world, footprintCm);
    float3 swell = SwellAt(world, visibility);
    field.z += swell.z;
    float z = restZ + field.z / min(ray.y, -.12);
    if (sceneZ <= z || z <= 0)
        return original;

    float3 V = -normalize(ray);
    // Band-limit short ripples at grazing angles while retaining the long-wave horizon.
    float micro = 1 - smoothstep(7, 53, footprintCm);
    float2 slope = field.xy + swell.xy + WindSlope(world, ForwardAxis.w) * (Eye.w * micro);
    float3 N = normalize(float3(slope.x, 1, slope.y));
    float2 screenSlope = float2(dot(slope, RightAxis.xz), dot(slope, ForwardAxis.xz));
    float edge = saturate(18 * min(min(uv.x, uv.y), min(1-uv.x, 1-uv.y)));
    // Bound refraction at high slopes instead of smearing distant reflected objects.
    float2 offset = screenSlope * float2(.105,.16) * edge / (1 + 2.4 * length(screenSlope));
    // The reflected camera negates reflected-up so only V needs mirroring.
    float2 mirrorUV = float2(uv.x, 1 - uv.y) - ProjectionZ.zw * .5 + offset;
    float3 reflected;
    if (Weather.w > .5)
    {
        reflected = Mirror.SampleLevel(SamplerLinearClamp, mirrorUV, 0).rgb;
        if (Weather.w > 1.5) reflected = sRGBToLinear(reflected);
    }
    else
    {
        float elevation = saturate(reflect(-V, N).y);
        reflected = lerp(float3(.59,.81,.96), float3(.075,.32,.56), sqrt(elevation));
    }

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
    float3 transmit = exp(-float3(.012,.0055,.0047) * distanceInWater * Shallow.w);
    float3 scattered = lerp(Shallow.rgb, Deep.rgb, saturate(distanceInWater / 900));
    float3 refracted = lerp(scattered, below, transmit);
    float fresnel = .105 + .895 * pow(1 - saturate(dot(N, V)), 4.1);
    float3 col = lerp(refracted, reflected, fresnel);
    // Keep troughs transparent. Light the up-facing edge and tips instead of
    // painting a broad white band wherever the normal changes.
    float2 lightXZ = Sun.w > 0 ? Sun.xz : float2(.45, .65);
    float facing = dot(field.xy, lightXZ);
    col *= 1 + clamp(facing * 1.45, -.19, .22);
    float crest = smoothstep(.28, 2.6, field.z) * smoothstep(.012, .14, facing);
    col += float3(.08,.16,.17) * crest;
    float glint = pow(saturate(dot(reflect(-V, N), Sun.xyz)), 480);
    col += glint * float3(3.0,2.6,1.8) * Sun.w;
    float foam = saturate(smoothstep(.05,.72,field.a) + .23 * (1 - smoothstep(0, 9, distanceInWater)));
    return float4(lerp(col, float3(.8,.95,.96), foam), original.a);
}

META_PS(true, FEATURE_LEVEL_SM5)
float4 PS_Water(Quad_VS2PS input) : SV_Target
{
    return ShadeWater(input.TexCoord);
}

struct RainVertex
{
    float4 Position : SV_Position;
    float2 Local : TEXCOORD0;
    float3 Relative : TEXCOORD1;
    float Opacity : TEXCOORD2;
};

float3 ToView(float3 v)
{
    return float3(dot(v, RightAxis.xyz), dot(v, UpAxis.xyz), dot(v, ForwardAxis.xyz));
}

// Two triangles per drop. The landing coordinate and tick are also used by the solver.
// Expand in the screen-normal direction only for subpixel coverage, after 3D projection.
META_VS(true, FEATURE_LEVEL_SM5)
RainVertex VS_Rain(uint id : SV_VertexID)
{
    float4 drop = Falling[id / 6];
    uint k = id % 6;
    float side = (k == 0 || k == 3 || k == 5) ? -1 : 1;
    float tail = (k == 2 || k == 4 || k == 5) ? 1 : 0;
    float remaining = max(0, drop.w - RainMotion.z) / 60;
    float speed = lerp(760, 1030, drop.z);
    float3 velocity = float3(RainMotion.x, -speed, RainMotion.y);
    // Rain follows the middle window to keep density stable when the near grid shrinks.
    float2 target = MidPatch.w > 0
        ? MidPatch.xy - Lake.xz + (drop.xy / MidPatch.w - .5) * MidPatch.z
        : (drop.xy / Weather.x - .5) * Lake.w;
    float3 relative = float3(target.x, 0, target.y) - velocity * remaining;
    float3 head = ToView((Lake.xyz - Eye.xyz) + relative);
    float exposure = .012 + .009 * drop.z;
    float3 trail = -ToView(velocity) * exposure;
    float3 view = head + trail * tail;
    float2 lens = float2(RightAxis.w, UpAxis.w);
    float2 size = Weather.yz;
    float2 axis = (trail.xy * head.z - head.xy * trail.z) * size / lens;
    float2 perpendicular = float2(-axis.y, axis.x) * rsqrt(max(1e-8, dot(axis, axis)));
    float2 clipXY = view.xy / lens + ProjectionZ.zw * view.z;
    float width = clamp(.56 + 100 / max(100, head.z), .55, 1.42);
    clipXY += perpendicular * (2 * width * side * view.z) / size;
    RainVertex o;
    o.Position = float4(clipXY, ProjectionZ.x * view.z + ProjectionZ.y, view.z);
    o.Relative = relative - velocity * (exposure * tail);
    o.Local = float2(side, tail);
    o.Opacity = RainMotion.w * (.5 + .5 * drop.z) * smoothstep(40, 180, head.z)
              * (1 - smoothstep(1800, 4700, head.z)) * (1 - smoothstep(1.72, 2, remaining));
    return o;
}

META_PS(true, FEATURE_LEVEL_SM5)
float4 PS_Rain(RainVertex input) : SV_Target
{
    // Scene depth is sampled only for occlusion. There is no UV-based rain pattern.
    float2 uv = input.Position.xy / Weather.yz;
    float z = dot(input.Relative + (Lake.xyz - Eye.xyz), ForwardAxis.xyz);
    float visible = saturate((ViewDepth(uv) - z) * .3);
    float2 world = Lake.xz + input.Relative.xz;
    float surfaceY = SwellAt(world, float3(1, 1, 1)).z + Disturbance(world, -1).z;
    visible *= saturate((input.Relative.y - surfaceY) * .5);
    float coverage = saturate(1 - input.Local.x * input.Local.x);
    coverage *= smoothstep(0, .12, input.Local.y) * (1 - input.Local.y);
    return float4(.67, .81, .91, input.Opacity * coverage * visible);
}
// Rain draws after PS_Water and shares its camera constants, wave field and depth buffer.
