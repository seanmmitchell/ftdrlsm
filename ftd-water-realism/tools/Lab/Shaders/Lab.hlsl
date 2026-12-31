#include "../../../src/Shaders/Common.hlsli"
Texture2D<float2> Shape : register(t0); Texture2D<float4> Sky : register(t1); SamplerState Tile : register(s1);
struct V { float4 clip : SV_Position; float3 p : P; float3 n : N; float3 l : L; };
//! vs_5_0 BlockVertex
V BlockVertex(uint id : SV_VertexID, uint n : SV_InstanceID)
{
    static const uint c[36] = { 0,1,2,2,1,3, 4,6,5,5,6,7, 0,4,1,1,4,5, 2,3,6,6,3,7, 0,2,4,4,2,6, 1,5,3,3,5,7 }; static const float3 ns[6] = { float3(0,0,-1), float3(0,0,1), float3(0,-1,0), float3(0,1,0), float3(-1,0,0), float3(1,0,0) };
    int2 cell = int2(n % (uint)Cells.x, n / (uint)Cells.x); float2 s = Shape[cell]; uint k = c[id]; V o; if (s.x <= EMPTY) { o.clip = asfloat(0x7fc00000); o.p = o.n = o.l = 0; return o; }
    float3 low = float3(Map.xy + (cell - 0.5) * Map.z, s.y).xzy, high = float3(Map.xy + (cell + 0.5) * Map.z, s.x).xzy;
    o.l = lerp(low, high, float3(k & 1, k >> 1 & 1, k >> 2 & 1)); o.p = ToWorld(o.l); float3 q = ns[id / 6]; o.n = Right.xyz * q.x + Up.xyz * q.y + Ahead.xyz * q.z; o.clip = mul(ViewProj, float4(o.p, 1)); return o;
}
//! ps_5_0 BlockPixel
float4 BlockPixel(V i) : SV_Target
{
    float up = dot(i.n, Up.xyz); float plank = frac(i.l.x * 2.5), seam = smoothstep(0, 0.06, plank) * smoothstep(1, 0.94, plank); uint s = Seed(uint2(floor(i.l.x * 2.5) + 500, floor(i.l.z * 0.3) + 500), 3);
    float3 wood = float3(0.33, 0.22, 0.13) * (0.75 + 0.5 * Random(s)) * (0.6 + 0.4 * seam), steel = float3(0.20, 0.21, 0.22), red = float3(0.22, 0.05, 0.035);
    float2 rivet = abs(frac(i.l.zy * 0.5) - 0.5); float3 c = up > 0.5 ? wood : i.l.y < -1.5 ? red : steel * (0.85 + 0.15 * step(rivet.x, 0.48) * step(rivet.y, 0.48));
    c *= Ambient.rgb * (0.75 + 0.35 * i.n.y) + SunLight.rgb * saturate(dot(i.n, Sun.xyz)); float k = distance(i.p, Eye.xyz) * abs(Fog.w); c = lerp(Fog.rgb, c, exp(-(Fog.w < 0 ? k * k : k))); /* as Fogged in Water.hlsl */ return float4(pow(c, 1 / 2.2), 1);
}
struct S { float4 clip : SV_Position; float2 u : U; };
//! vs_5_0 SkyVertex
S SkyVertex(uint id : SV_VertexID) { S o; o.u = float2(id << 1 & 2, id & 2) * 2 - 1; o.clip = float4(o.u, 0, 1); return o; }
//! ps_5_0 SkyPixel
float4 SkyPixel(S i) : SV_Target { float4 q = mul(InvViewProj, float4(i.u, 0.0001, 1)); float3 d = normalize(q.xyz / q.w - Eye.xyz); d.y = max(d.y, 0.001); float3 c = Sky.SampleLevel(Tile, float2(atan2(d.x, d.z) / (2 * PI) + 0.5, 0.5 - asin(d.y) / PI), 0).rgb; c += SunLight.rgb * 6 * smoothstep(0.99985, 0.9999, dot(d, Sun.xyz)); return float4(pow(saturate(c), 1 / 2.2), 1); }
