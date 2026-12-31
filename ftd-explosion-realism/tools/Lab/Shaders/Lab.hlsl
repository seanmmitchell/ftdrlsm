// The world of the lab: sky, a sea that is flat or has the waves of the game, and a hull of blocks, lit about as the game lights them at noon.
#include "../../../src/Shaders/Common.hlsli"
StructuredBuffer<float4> Blocks : register(t0); // centre, matter + how burnt

float3 Lit(float3 albedo, float3 p, float3 n)
{
    float3 light = SunLight.rgb * saturate(dot(n, Sun.xyz)) + Ambient.rgb * (0.7 + 0.3 * n.y);
    // Stands in for the Unity lights that the game side makes of the lamps.
    for (uint i = 0; i < (uint)Count.x; i++) { float3 d = Lamps[i].At.xyz - p; float r = length(d), k = saturate(1 - r / Lamps[i].At.w); light += Lamps[i].Light.rgb * saturate(dot(n, d / r)) * k * k / (0.1 + 25 * r * r / (Lamps[i].At.w * Lamps[i].At.w)); }
    float3 c = albedo * light; return Encode(lerp(Fog.rgb, c, Clear(distance(p, Eye.xyz))));
}

struct SkyV { float4 clip : SV_Position; };
//! vs_5_0 SkyVertex
SkyV SkyVertex(uint id : SV_VertexID) { SkyV o; o.clip = float4(id == 1 ? 3 : -1, id == 2 ? 3 : -1, 0.5, 1); return o; }
struct SkyO { float4 colour : SV_Target; float depth : SV_Depth; };
//! ps_5_0 SkyPixel
SkyO SkyPixel(SkyV i)
{
    float3 ray = normalize(ScenePoint(i.clip.xy, 0.5) - Eye.xyz); SkyO o; o.depth = 0; o.colour = float4(Encode(lerp(Fog.rgb, float3(0.12, 0.26, 0.55) * Ambient.b * 2.2, 1 - exp(-3 * saturate(ray.y)))), 1);
    if (Tide.Form.x > 0) // a storm
    {
        float top = Sea.x + 1.6 * Tide.Form.x, t = Eye.y > top ? (ray.y < 0 ? (Eye.y - top) / -ray.y : 1e6) : 0, was = t; bool hit = false;
        [loop] for (int k = 0; k < 220 && t < 700; k++) { float3 p = Eye.xyz + ray * t; float h = p.y - SeaAt(p.xz, 1); if (h < 0) { hit = true; break; } if (ray.y > 0 && p.y > top) return o; was = t; t += max(h * 0.4, 0.04 + t * 0.004); }
        if (hit)
        {
            [loop] for (int j = 0; j < 9; j++) { float mid = (was + t) * 0.5; float3 p = Eye.xyz + ray * mid; if (p.y < SeaAt(p.xz, 1)) t = mid; else was = mid; }
            float3 p = Eye.xyz + ray * t; float e = 0.1 + t * 0.003, a = SeaAt(p.xz, 1); float3 n = normalize(float3(a - SeaAt(p.xz + float2(e, 0), 1), e, a - SeaAt(p.xz + float2(0, e), 1))); float f = 0.03 + 0.97 * pow(1 - saturate(abs(dot(ray, n))), 5);
            o.colour = float4(Lit(lerp(float3(0.01, 0.05, 0.075) * (1 + 0.25 * (p.y - Sea.x) / Tide.Form.x), float3(0.5, 0.6, 0.75), f * 0.6), p, n), 1); float4 c = mul(ViewProj, float4(p, 1)); o.depth = c.z / c.w; return o;
        }
    }
    if (ray.y * (Eye.y - Sea.x) < 0) // sea, or bare land in its place
    {
        float3 p = Eye.xyz - ray * ((Eye.y - Sea.x) / ray.y); float r = distance(p, Eye.xyz), calm = 1 / (1 + r * r / 9000); // far ripples are finer than a pixel
        float2 s = (sin(p.xz * float2(0.9, 0.7) + sin(p.zx * 0.37) * 2) + 0.6 * sin(p.zx * float2(2.1, 1.7) + sin(p.xz * 0.9) * 1.5) * calm) * 0.05 * calm; float3 n = normalize(float3(s.x, 1, s.y)); float f = 0.03 + 0.97 * pow(1 - saturate(abs(dot(ray, n))), 5);
        if (Sea.z < 0.5) { n = normalize(n + float3(s.y, 0, -s.x)); o.colour = float4(Lit(float3(0.17, 0.15, 0.09) * (1 + 3 * (s.x + s.y)), p, n), 1); }
        else o.colour = float4(Lit(lerp(float3(0.01, 0.05, 0.075), float3(0.5, 0.6, 0.75), f), p, n), 1);
        float4 c = mul(ViewProj, float4(p, 1)); o.depth = c.z / c.w;
    }
    return o;
}

struct BlockV { float4 clip : SV_Position; float3 p : P; nointerpolation float3 n : N; nointerpolation float matter : M; };
//! vs_5_0 BlockVertex
BlockV BlockVertex(uint id : SV_VertexID, uint i : SV_InstanceID)
{
    uint f = id / 6, k = id % 6; float3 n = float3(f / 2 == 0, f / 2 == 1, f / 2 == 2) * (f & 1 ? 1 : -1), u = n.zxy, v = cross(n, u); float2 c = float2(k == 1 || k == 2 || k == 4 ? 1 : -1, k == 2 || k == 4 || k == 5 ? 1 : -1);
    float4 b = Blocks[i]; BlockV o; o.p = b.xyz + (n + u * c.x + v * c.y) * 0.5; o.n = n; o.matter = b.w; o.clip = mul(ViewProj, float4(o.p, 1)); return o;
}
//! ps_5_0 BlockPixel
float4 BlockPixel(BlockV i) : SV_Target
{
    float3 q = abs(frac(i.p) - 0.5); float edge = dot(1 - abs(i.n), step(0.47, q)); int m = (int)i.matter; float burnt = i.matter - m;
    float3 c = m == 2 ? float3(0.24, 0.15, 0.07) : m == 4 ? float3(0.05, 0.08, 0.10) : i.p.y < 0.6 ? float3(0.13, 0.05, 0.04) : float3(0.20, 0.21, 0.23);
    return float4(Lit(lerp(c, 0.015, burnt) * (1 - 0.25 * saturate(edge)), i.p, i.n), 1);
}
