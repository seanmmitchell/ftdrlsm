// What sparks, wisps, waves, sea, glare, fires and plumes have in common.
#include "Common.hlsli"
Texture3D<float> Noise : register(t2);      // rounded lumps, repeats
Texture2D<float4> Scene : register(t4);     // the picture as it was before this pass, and its depth from before our drawing
Texture2D<float> SceneDepth : register(t5);
SamplerState Smooth : register(s0), Wrap : register(s1);

// Light of a glowing body at so many kelvin. Its red is 1 at 1900 K.
float3 Glow(float kelvin) { return float3(1, 0.36, 0.05) * exp(14388 / float3(0.61, 0.55, 0.465) * (1 / 1900.0 - 1 / max(kelvin, 300))); }

// How strong a lamp is at a distance: 1 at a tenth of its reach, nothing at its end.
float Falloff(float distance, float reach) { float x = distance * distance / (reach * reach); x = min(x, 1); return (1 - x) * (1 - x) / (0.3 + 70 * x); }

float3 Lamplight(float3 at) { float3 sum = 0; [loop] for (uint i = 0; i < (uint)Count.x; i++) sum += Lamps[i].Light.rgb * Falloff(distance(Lamps[i].At.xyz, at), Lamps[i].At.w); return sum; }

// Pixel of a point in the world, z: its depth, w: metres along the view or less than 0 behind the eye.
float4 PixelOf(float3 at) { float4 q = mul(ViewProj, float4(at, 1)); return float4((q.xy / q.w * float2(0.5, -0.5) + 0.5) * Screen.xy, q.z / q.w, q.w); }

// ---- flight of solid and wet things. Sparks step along it, a trail of smoke is laid on it at once, so both take the same way ----
struct Launch { float3 p, v; float size; };
Launch Throw(Emitter m, uint n)
{
    uint s = Seed(uint2(n, m.Seed), 2); Launch l; float a = Random(s), b = Random(s);
    l.p = m.At.xyz + Aim(float3(0, 1, 0), 2, s) * m.At.w * Random(s); l.v = m.Carry.xyz + Aim(m.Way.xyz, m.Way.w, s) * lerp(m.Speed.x, m.Speed.y, a * a) + Aim(float3(0, 1, 0), 2, s) * m.Speed.z * Random(s);
    l.size = lerp(m.Body.x, m.Body.y, b * b * b); return l;
}
float Drag(float size) { return clamp(0.10 / size, 0.12, 3.5); } // per second. Small ones stop soon, large ones go far
void Fly(inout float3 p, inout float3 v, float drag, float t)    // exact, so many small steps equal a long one
{
    float3 end = Wind.xyz - float3(0, G / drag, 0); float e = exp(-drag * t); p += end * t + (v - end) * (1 - e) / drag; v = end + (v - end) * e;
}

// Which emitter a birth belongs to. Found first and used after the loop: with the work inside, the compiler writes it out 64 times.
bool Mine(uint birth, bool spark, out uint emitter)
{
    emitter = 0; [loop] for (uint e = 0; e < (uint)Count.w; e++) if ((Emitters[e].Kind >= EMBER) == spark && birth >= Emitters[e].Start && birth < Emitters[e].Start + Emitters[e].Number) { emitter = e; return true; }
    return false;
}
