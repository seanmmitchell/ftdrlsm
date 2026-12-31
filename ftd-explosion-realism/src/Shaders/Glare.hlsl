// What the bright parts spill over the rest of the picture, as an eye or a lens does. Works on small pictures only.
#include "Effects.hlsli"
Texture2D<float4> Source : register(t6);
Texture2D<float4> HalfFar : register(t7);

float2 Unit(float4 clip) { return clip.xy * asfloat(Which.xy); }  // Which: 1 / size of the target, 1 / size of the source
//! ps_5_0 GlareBright
float4 GlareBright(float4 clip : SV_Position) : SV_Target
{
    float2 u = Unit(clip), d = asfloat(Which.zw); float3 sum = 0; float all = 0; // each part counts less the brighter it is, so that one hot pixel does not flicker
    for (int k = 0; k < 4; k++) { float3 c = Source.SampleLevel(Smooth, u + d * float2(k & 1 ? 1 : -1, k >> 1 ? 1 : -1), 0).rgb; float m = max(c.r, max(c.g, c.b)); c *= max(m - 1.4, 0) / max(m, 1e-3); float w = 1 / (1 + m); sum += c * w; all += w; }
    return float4(min(sum / all, 30), 1);
}
//! ps_5_0 GlareDown
float4 GlareDown(float4 clip : SV_Position) : SV_Target { float2 u = Unit(clip), d = asfloat(Which.zw); float3 c = 0; for (int k = 0; k < 4; k++) c += Source.SampleLevel(Smooth, u + d * float2(k & 1 ? 1 : -1, k >> 1 ? 1 : -1), 0).rgb; return float4(c / 4, 1); }
//! ps_5_0 GlareUp
float4 GlareUp(float4 clip : SV_Position) : SV_Target
{
    float2 u = Unit(clip), d = asfloat(Which.zw); float3 c = Source.SampleLevel(Smooth, u, 0).rgb * 4; for (int k = 0; k < 4; k++) c += Source.SampleLevel(Smooth, u + d * float2(k & 1 ? 1 : -1, k >> 1 ? 1 : -1), 0).rgb + Source.SampleLevel(Smooth, u + d * 1.4 * float2(k == 0 ? 1 : k == 1 ? -1 : 0, k == 2 ? 1 : k == 3 ? -1 : 0), 0).rgb * 2;
    return float4(c / 16 * 0.75, 1);
}
// How much of each lamp is not hidden by a hull. The same for the whole picture, so it is looked up per corner and not per pixel.
struct OverV { float4 clip : SV_Position; nointerpolation float4 a : OPEN0, b : OPEN1; };
//! vs_5_0 GlareVertex
OverV GlareVertex(uint id : SV_VertexID)
{
    OverV o; o.clip = float4(id == 1 ? 3 : -1, id == 2 ? 3 : -1, 0.5, 1); float open[8]; [unroll] for (uint i = 0; i < 8; i++)
    {
        open[i] = 0; float r = Lamps[i].Light.w, far = distance(Lamps[i].At.xyz, Eye.xyz); if (i >= (uint)Count.x || r <= 0) continue; float4 q = PixelOf(Lamps[i].At.xyz); if (q.w <= 0) continue;
        for (int k = 0; k < 4; k++) { int2 s = clamp(q.xy + (float2(k & 1, k >> 1) - 0.5) * r * 0.5 / far * Screen.y * length(ViewProj[1].xyz), 0, Screen.xy - 1); open[i] += distance(ScenePoint(s, max(SceneDepth.Load(int3(s, 0)), 1e-7)), Eye.xyz) > far - r ? 0.25 : 0; }
    }
    o.a = float4(open[0], open[1], open[2], open[3]); o.b = float4(open[4], open[5], open[6], open[7]); return o;
}
//! ps_5_0 GlareOver
float4 GlareOver(OverV i) : SV_Target
{
    float3 c = Source.SampleLevel(Smooth, i.clip.xy * Screen.zw, 0).rgb * 0.10, ray = normalize(ScenePoint(i.clip.xy, 0.5) - Eye.xyz);
    [loop] for (uint k = 0; k < (uint)Count.x; k++) // the flash itself
    {
        float open = k < 4 ? i.a[k & 3] : i.b[k & 3], r = Lamps[k].Light.w; float3 o = Lamps[k].At.xyz - Eye.xyz; float along = dot(o, ray); if (open <= 0 || along <= 0) continue;
        float x = length(o - ray * along) / r; if (x < 11.7) c += Lamps[k].Light.rgb * open * (0.10 * exp(-x * x * 0.7) + 0.03 / (1 + x * x)) * saturate(1.3 - x / 9);
    }
    c = Encode(Shoulder(c)) + (Dither(i.clip.xy + 17) - 0.5) / 255; if (max(c.r, max(c.g, c.b)) < 0.003) discard; return float4(saturate(c), 1);
}
