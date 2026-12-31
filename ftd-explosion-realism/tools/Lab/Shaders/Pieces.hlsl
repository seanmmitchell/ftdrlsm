// Pieces of killed blocks in the lab. It reads the same corners as the game's shader does, and stands in for its look: paint over bare
// matter, sun, sky and lamps, and hot edges that only shine.
#include "Lab.hlsl"
struct Corner { float3 at; uint normal, tangent, colour, uv; };
StructuredBuffer<Corner> Corners : register(t1);
StructuredBuffer<uint> Order : register(t2);
cbuffer Run : register(b6) { float3 Anchor; float Look; float First; float3 Spare; }; // Look 8: the hot edges

struct PieceP { float4 clip : SV_Position; float3 p : P; float3 n : N; float4 colour : C; float2 uv : UV; };
float3 Signed(uint n) { return clamp((int3(n << 24, n << 16, n << 8) >> 24) / 127.0, -1, 1); }
//! vs_5_0 PieceVertexLab
PieceP PieceVertexLab(uint id : SV_VertexID)
{
    Corner c = Corners[Order[(uint)First + id]]; PieceP o; o.p = Anchor + c.at; o.n = Signed(c.normal); o.clip = mul(ViewProj, float4(o.p, 1)); o.colour = float4(c.colour & 0xf8, c.colour >> 8 & 0xf8, c.colour >> 16 & 0xf8, c.colour >> 24 & 0xf8) / 248; o.uv = f16tof32(uint2(c.uv, c.uv >> 16)); return o;
}
float Grain(float2 p) { float2 i = floor(p), f = frac(p); f = f * f * (3 - 2 * f); float4 h = frac(sin(float4(dot(i, float2(12.99, 78.23)), dot(i + float2(1, 0), float2(12.99, 78.23)), dot(i + float2(0, 1), float2(12.99, 78.23)), dot(i + 1, float2(12.99, 78.23)))) * 43758.5); return lerp(lerp(h.x, h.y, f.x), lerp(h.z, h.w, f.x), f.y); }
//! ps_5_0 PiecePixelLab
float4 PiecePixelLab(PieceP i) : SV_Target
{
    if (Look > 7.5) return float4(Encode(Shoulder(pow(abs(i.colour.rgb), 2.2) * i.colour.a * 1.0)), 1); // no more than 1, as the game's own shader
    float3 n = normalize(i.n); float g = Grain(i.uv * 9) * 0.5 + Grain(i.uv * 31) * 0.3 + Grain(i.uv * 90) * 0.2; int look = (int)Look;
    float3 bare = look == 3 ? lerp(float3(0.16, 0.09, 0.045), float3(0.45, 0.30, 0.17), Grain(i.uv * float2(40, 5))) : look == 4 ? 0.36 * (0.7 + 0.6 * g) : look == 6 ? float3(0.42, 0.52, 0.55) : look == 5 ? 0.03 : 0.23 * (0.6 + 0.8 * g);
    float3 c = lerp(bare, pow(abs(i.colour.rgb), 2.2) * (0.85 + 0.3 * g), i.colour.a), eye = normalize(Eye.xyz - i.p); float shine = pow(saturate(dot(n, normalize(eye + Sun.xyz))), 30) * (look < 3 || look == 6 ? 0.6 : 0.05) * (1 - i.colour.a);
    return float4(Lit(c, i.p, n) + shine * SunLight.rgb, 1);
}
