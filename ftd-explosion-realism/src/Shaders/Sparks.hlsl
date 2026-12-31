// Solid and wet things that fly: glowing fragments, debris, drops and grit. Drawn sharp, as streaks along their motion.
#include "Effects.hlsli"
RWStructuredBuffer<Spark> Sparks : register(u0);
RWStructuredBuffer<uint> Seen : register(u4);      // what to draw, see List.hlsl
StructuredBuffer<Spark> List : register(t0);
StructuredBuffer<uint> Shown : register(t1);
Texture2D<float4> Half : register(t6);
Texture2D<float4> HalfFar : register(t7);

#define SPLASH 12   // what a drop or fragment becomes where it meets the sea

//! cs_5_0 EmitSparks
[numthreads(64, 1, 1)] void EmitSparks(uint3 id : SV_DispatchThreadID)
{
    uint e; if (!Mine(id.x, true, e)) return;
    Emitter m = Emitters[e]; uint i = id.x - m.Start, s = Seed(uint2(i, m.Seed), 3); Launch l = Throw(m, i); Spark p; p.p = l.p; if (m.Kind == DROP) p.p.y = Afloat(Clouds[m.Cloud], p.p, m.At.xz, -1); p.v = l.v; p.size = l.size;
    p.age = -m.Speed.w * Random(s); p.life = lerp(m.Body.z, m.Body.w, Random(s)); p.heat = m.Stuff.x * (0.7 + 0.3 * Random(s)); p.tag = Tag(m.Cloud, m.Kind, m.Stamp); p.seed = Scramble(s);
    Sparks[(m.First + i) % (uint)Step.z] = p;
}

uint Move(uint slot) // 1: to be drawn
{
    Spark p = Sparks[slot]; if (slot >= (uint)Step.z || p.life <= 0) return 0;
    Cloud c = Clouds[CloudOf(p.tag)]; uint kind = KindOf(p.tag), draw = 0; p.age += Step.x;
    if (p.age > p.life || !Current(p.tag)) { p.life = 0; Sparks[slot] = p; return 0; }
    if (Step.x <= 0) return p.age > 0; // paused: even a step of no time would change the last digit of the speed
    if (p.age > 0)
    {
        if (kind != SPLASH)
        {
            Fly(p.p, p.v, Drag(p.size), min(Step.x, p.age)); p.heat *= exp(-Step.x * clamp(0.07 / p.size, 0.25, 2.2));
            float low = Under(c, p.p, 1); if (c.Floor.z > 0 && p.p.y < low)
            {
                p.p.y = low;
                if (c.Floor.z > 1.5) { p.v *= float3(0.5, -0.35, 0.5); p.heat *= 0.8; } // off the land it bounces
                else if (kind == GRIT || p.size < 0.05 && (p.seed & 3)) p.life = 0;       // most small ones just vanish
                else { p.size = min(0.15 + p.size * 2 + length(p.v) * 0.006, 0.7); p.life = 0.35 + 0.25 * sqrt(p.size); p.age = 0.001; p.v = 0; p.heat = 0; p.tag = p.tag & 0xffff00ff | SPLASH << 8; }
            }
        }
        else if (Wavy(c)) p.p.y = Under(c, p.p, 1); // its foot stays on the wave
        draw = p.life > 0;
    }
    Sparks[slot] = p; return draw;
}
groupshared uint shown[64];
//! cs_5_0 MoveSparks
[numthreads(64, 1, 1)] void MoveSparks(uint3 id : SV_DispatchThreadID, uint3 group : SV_GroupID, uint k : SV_GroupIndex)
{
    shown[k] = Move(id.x); GroupMemoryBarrierWithGroupSync();
    if (k < 2) { uint bits = 0; for (uint i = 0; i < 32; i++) bits |= shown[k * 32 + i] << i; Seen[(uint)Step.z + group.x * 2 + k] = bits; } // List.hlsl makes the list
}

struct SparkV { float4 clip : SV_Position; float2 c : UV; nointerpolation float4 light : LIGHT; nointerpolation float3 look : LOOK; }; // look: kind, how much of the sprite across and along is core
//! vs_5_0 SparkVertex
SparkV SparkVertex(uint v : SV_VertexID)
{
    static const float2 corners[6] = { { -1, -1 }, { 1, -1 }, { 1, 1 }, { -1, -1 }, { 1, 1 }, { -1, 1 } };
    SparkV o; Spark p = List[Shown[v / 6]]; float2 c = corners[v % 6]; uint kind = KindOf(p.tag); Cloud cloud = Clouds[CloudOf(p.tag)];
    float3 at = cloud.Origin.xyz + p.p, view = at - Eye.xyz; float dist = length(view), left = 1 - p.age / p.life; view /= dist; float pixel = dist * 2 / (Screen.y * length(ViewProj[1].xyz));
    o.c = c; o.look = float3(kind, (p.seed & 1023) / 1023.0, 1); float3 day = SunLight.rgb * 0.8 + Ambient.rgb;
    if (kind == SPLASH) // a small crown of white water that shoots up and falls back
    {
        float t = 1 - left, tall = p.size * 2.2 * sqrt(t) * (1.15 - t), wide = p.size * (0.6 + 1.1 * t); float3 right = normalize(cross(view, float3(0, 1, 0)));
        o.clip = mul(ViewProj, float4(at + right * c.x * max(wide, pixel) + float3(0, 1, 0) * (c.y * 0.5 + 0.45) * max(tall, pixel), 1)); o.light = float4((day + Lamplight(at)) * 0.85, saturate(left * 1.6) * 0.5);
    }
    else
    {
        float3 fly = p.v - view * dot(p.v, view); float speed = length(fly); float3 up = speed > 0.3 ? fly / speed : float3(0, 1, 0), right = normalize(cross(view, up));
        float hot = saturate(p.heat), thick = min(p.size, kind == EMBER ? 0.16 : 9) * (kind == EMBER ? 0.35 + 0.65 * hot : 1), wide = max(thick, pixel * 1.1), streak = speed * min(kind == EMBER ? 0.030 : 0.018, p.age * 0.7), tall = max(max(thick + streak, thick * (kind == EMBER ? min(1 + speed * 0.3, 6) : 1)) /* or a large one is an oval */, wide), thin = thick / wide;
        // A big hot one is wrapped in a glow, which is the lens and the air, not the metal.
        float3 fire = Glow(1000 + 1700 * hot) * 5 * smoothstep(0.02, 0.2, hot) * saturate(left * 4) * (p.size > 0.1 ? 0.75 + 0.35 * sin(p.age * (15 + (p.seed & 31)) + (p.seed & 255)) : 1); /* large ones tumble */ float halo = kind == EMBER ? 1 + 3 * saturate(p.size * 12) * hot : 1; o.look.y = 1 / halo; o.look.z = tall / (tall + wide * (halo - 1));
        o.clip = mul(ViewProj, float4(at + right * c.x * wide * halo * 0.5 + up * (c.y * (tall + wide * (halo - 1)) - streak) * 0.5, 1)); // the streak is where it was while the shutter was open
        if (kind == EMBER) o.light = float4(fire * thin, 0);
        else if (kind == DROP) o.light = float4((day + Lamplight(at)) * 0.75, 0.55 * thin * saturate(left * 3));
        else o.light = float4(day * (kind == GRIT ? float3(0.10, 0.075, 0.05) : 0.05) + fire * 0.35, thin * saturate(left * 5));
    }
    // Seen through smoke, as much as the smoke in front of it lets through.
    float4 where = PixelOf(at); if (Which.x) { int3 h = int3(clamp(where.xy, 0, Screen.xy - 1) / March.y, 0); float4 f = HalfFar.Load(h); float hide = f.w * saturate((dist - f.x / max(f.w, 1e-3)) / 3 + 0.6); o.light *= 1 - hide; if (kind == EMBER) { float3 fire2 = Half.Load(h).rgb; o.light.rgb *= saturate(1.3 - 0.6 * max(fire2.r, fire2.g)); } } // against a brighter fire it does not show
    float clear = Clear(dist); if (kind == EMBER) o.light.rgb *= clear; else o.light.rgb = lerp(Fog.rgb, o.light.rgb, clear);
    return o;
}
//! ps_5_0 SparkPixel
float4 SparkPixel(SparkV i) : SV_Target
{
    if (i.look.x == SPLASH) // a ragged crest on a round foot
    {
        float x = i.c.x, h = i.c.y * 0.5 + 0.5, r = i.look.y, n = Noise.SampleLevel(Wrap, float3(x * 0.22 + r, h * 0.06 + r * 7, r * 3), 0), top = (1 - x * x) * (0.25 + 1.1 * n);
        return float4(Encode(i.light.rgb), 1) * saturate((top - h) * 3) * saturate((h - 0.10 * x * x) * 3) * (0.35 + 0.9 * Noise.SampleLevel(Wrap, float3(x * 0.8 + r, h * 0.2 - r, r * 5), 0)) * (1 - 0.6 * h) * i.light.w * 0.8;
    }
    float2 q = i.c; float core = saturate((1 - length(q / i.look.yz)) * 1.8);
    if (i.look.x != EMBER) return float4(Encode(Shoulder(i.light.rgb)), 1) * core * i.light.w;
    core *= 0.35 + 0.65 * saturate(q.y * 0.5 + 0.5); // brighter at the head
    float far = dot(q, q), halo = i.look.y < 0.99 ? 0.035 * saturate(1 - far) * saturate(1 - far) : 0; float3 l = i.light.rgb * (core + halo), c = Encode(Shoulder(l)); return float4(c, max(c.r, max(c.g, c.b)) * 0.7);
}
