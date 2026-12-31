// Smoke, dust and spray too thin for a grid. A wisp is a parcel: either one soft puff, or one of 24 points along a ribbon,
// which is what a flying fragment and a jet of water leave. Ribbons have no gaps however fast the thing flew.
#include "Effects.hlsli"
RWStructuredBuffer<Parcel> Parcels : register(u0);
RWStructuredBuffer<float4> BoxesNow : register(u2);
RWStructuredBuffer<uint> Seen : register(u4);
Texture3D<float4> LightMap : register(t1);

#define CHAIN 24
uint Link(Parcel p) { return p.mix >> 16 & 255; }  // place in the ribbon from 1 to 24, 0: a puff

// A place that the picture shows and that a pressure wave passes just now. what: 0 land and hull, 1 the sea.
bool Passed(Front f, uint what, inout uint s, out float3 at, out float3 up)
{
    at = 0; up = float3(0, 1, 0); float before = min(f.Wave.x, f.At.w - 0.5);
    if (what) // the wave meets the sea in a circle, so there is nothing to search
    {
        float r = lerp(before, f.At.w, Random(s)), h = f.At.y - Sea.x, flat2 = r * r - h * h, a = Random(s) * 2 * PI; if (Sea.z < 0.5 || flat2 <= 0) return false;
        at = float3(f.At.x, Sea.x, f.At.z) + float3(cos(a), 0, sin(a)) * sqrt(flat2); at.y = SeaAt(at.xz, 1); float4 q = PixelOf(at); if (q.w < 0.5 || any(q.xy < 0) || any(q.xy >= Screen.xy)) return false;
        return distance(ScenePoint(q.xy, SceneDepth.Load(int3(q.xy, 0))), at) < 1.5 + (Tide.Form.x > 0 ? 0 : Sea.y * 2) + distance(at, Eye.xyz) * 0.05;
    }
    float4 mid = PixelOf(f.At.xyz); float near = distance(f.At.xyz, Eye.xyz), wide = near > f.At.w * 1.05 && mid.w > 0 ? f.At.w / sqrt(near * near - f.At.w * f.At.w) * Screen.y * length(ViewProj[1].xyz) * 0.5 : 0;
    [loop] for (int i = 0; i < 24; i++)
    {
        float2 r = float2(Random(s), Random(s)); float2 q = wide > 0 ? mid.xy + (r * 2 - 1) * wide : r * Screen.xy; if (any(q < 1) || any(q >= Screen.xy - 1)) continue;
        float z = SceneDepth.Load(int3(q, 0)); if (z <= 0) continue; at = ScenePoint(q, z); float d = distance(at, f.At.xyz); if (d > f.At.w || d < before) continue;
        if (Sea.z > 0.5 && at.y < Sea.x + 0.4 + Sea.y) continue;
        float3 u = ScenePoint(q + float2(1, 0), SceneDepth.Load(int3(q + float2(1, 0), 0))) - at, w = ScenePoint(q + float2(0, 1), SceneDepth.Load(int3(q + float2(0, 1), 0))) - at;
        up = cross(u, w); up = dot(up, up) > 1e-12 ? normalize(up) : float3(0, 1, 0); if (dot(up, at - Eye.xyz) > 0) up = -up; return true;
    }
    return false;
}

//! cs_5_0 EmitWisps
[numthreads(64, 1, 1)] void EmitWisps(uint3 id : SV_DispatchThreadID)
{
    uint e; if (!Mine(id.x, false, e)) return; Emitter m = Emitters[e]; if (m.Kind != WISP && m.Shape != TRAIL && m.Shape != KICK) return; // the rest is born in Parcels.hlsl
    uint i = id.x - m.Start, s = Seed(uint2(i, m.Seed), 5), link = 0; Parcel p = (Parcel)0; Cloud c = Clouds[m.Cloud];
    p.life = lerp(m.Body.z, m.Body.w, Random(s)); p.heat = m.Stuff.x; p.mass = m.Stuff.y * (0.5 + Random(s)); p.seed = Scramble(s); p.light = 1; p.tag = Tag(m.Cloud, m.Kind, m.Stamp);
    if (m.Shape == TRAIL)
    {
        uint n = i / CHAIN; link = i % CHAIN + 1; float x = (link - 1) / (CHAIN - 1.0); uint t = Seed(uint2(n, m.Seed), 7); Launch l = Throw(m, n); // the whole ribbon shares life and seed
        p.life = lerp(m.Body.z, m.Body.w, Random(t)); p.seed = Scramble(t); p.mass = m.Stuff.y; p.p = l.p; p.v = l.v;
        if (m.Speed.w > 0) { float drag = Drag(l.size * 0.5), when = m.Speed.w * (0.6 + 0.4 * Random(t)) * pow(x, 1.4); Fly(p.p, p.v, drag, when); p.age = -when; p.v *= 0.06; p.size = l.size * (0.65 + 0.7 * Random(s)); p.mass *= (1 - 0.75 * x) * saturate(x * 5 + 0.1) * (0.3 + 1.4 * Random(s)); /* puffs, not a rod */ } // behind a fragment, which is half as wide
        else // a jet of water: all at once, its tip the fastest. They stand round the rim of what is thrown up and lean outwards
        {
            float2 rim = normalize(l.p.xz - m.At.xz + 1e-3); p.p.xz = m.At.xz + rim * m.At.w * (0.55 + 0.45 * Random(t)); l.v.xz += rim * length(l.v) * 0.14; p.v = lerp(m.Carry.xyz, l.v, x); p.size = l.size * lerp(1.7, 0.12, x); p.mass *= min(x * 6, 1) * lerp(1.5, 0.03, sqrt(x));
            p.v += Aim(float3(0, 1, 0), 2, s) * length(l.v) * 0.010 * x; p.p.y = Afloat(c, p.p, m.At.xz, p.heat);
        }
        if (c.Floor.z > 0 && p.p.y < Under(c, p.p, 1)) p.life = 0;
    }
    else if (m.Shape == KICK)
    {
        float3 at, up; Front f = Fronts[(uint)m.Carry.w]; bool sea = m.Stuff.z > 0.5; if (!Passed(f, sea, s, at, up)) p.life = 0;
        float3 away = normalize(at - f.At.xyz + 1e-4), along = away - up * dot(away, up); float push = f.Wave.y * lerp(m.Speed.x, m.Speed.y, Random(s));
        p.p = at + up * 0.1 - c.Origin.xyz; p.v = along * push + up * push * lerp(0.15, 0.6, Random(s)); p.size = lerp(m.Body.x, m.Body.y, Random(s)); p.age = -Step.x * Random(s);
        if (!sea) p.size *= 0.7 + distance(at, Eye.xyz) * 0.004; p.mass *= p.size * p.size;
    }
    else
    {
        float3 way = Aim(m.Way.xyz, m.Way.w, s), off = Aim(float3(0, 1, 0), 2, s) * pow(Random(s), 0.3333) * m.At.w; if (m.Shape == RING) { way = normalize(way - m.Way.xyz * dot(way, m.Way.xyz) * 0.85); off = way * m.At.w; }
        float when = m.Speed.w * (m.Way.w <= 0 ? (i + Random(s) * 0.6) / m.Number : Random(s)); p.p = m.At.xyz + off - (m.Way.w <= 0 ? m.Way.xyz * m.Speed.y * when : 0); p.v = m.Carry.xyz + (m.Way.w <= 0 ? m.Way.xyz * 6 : way * lerp(m.Speed.x, m.Speed.y, sqrt(Random(s)))) + Aim(float3(0, 1, 0), 2, s) * m.Speed.z * Random(s);
        p.age = m.Way.w <= 0 ? 0 : -when; p.size = lerp(m.Body.x, m.Body.y, Random(s)); // a line without width: puffs along the way that a piece came
    }
    p.mix = (uint)(saturate(m.Stuff.z) * 255) | (uint)(saturate(m.Stuff.w) * 255) << 8 | link << 16; Parcels[(m.First + i) % (uint)Step.y] = p;
}

float3 Stir(float3 p, float t) { return sin(p.yzx * 0.9 + t + sin(p.zxy * 0.7 - t * 0.6) * 1.3) + 0.6 * sin(p.zxy * 2.3 - t * 1.4); }

uint Move(uint slot0) // 1: to be drawn
{
    Parcel p = Parcels[slot0]; if (slot0 >= (uint)Step.y || p.life <= 0 || KindOf(p.tag) != WISP) return 0;
    uint slot = CloudOf(p.tag), draw = 0; Cloud c = Clouds[slot]; float dt = Step.x, low = c.Floor.y; p.age += dt; bool rides = Rides(c, p.heat) && !Link(p); // a ribbon starts and lands on the wave but does not ride it: its points would each go their own way, and it falls fast enough by itself
    if (p.age > p.life || !Current(p.tag)) { p.life = 0; Parcels[slot0] = p; return 0; }
    if (dt > 0 && p.age <= 0 && rides) { low = Under(c, p.p, 0); float now = Under(c, p.p, 1); p.p.y = now + Ride(p.p.y - low, now - low, Hold(c)); } // the sea does not wait for its birth
    if (p.age > 0)
    {
        if (rides) low = Under(c, p.p, 0); float heavy = saturate(-p.heat), size = max(c.Look.x, 1); float3 at = c.Origin.xyz + p.p, air = Wind.xyz * saturate((p.p.y - c.Floor.y) / 10 + 0.3) + Stir(p.p / (1 + size * 0.12) + c.Look.w * 40, Eye.w) * (0.35 + 0.03 * size) * (0.6 + 1.6 * p.age / p.life);
        [loop] for (uint i = 0; i < (uint)Count.y; i++) { float3 d = at - Fronts[i].At.xyz; float r = length(d); if (r < Fronts[i].At.w && r > Fronts[i].Wave.x) p.v += d / max(r, 0.1) * min(Fronts[i].Wave.y * 9, Link(p) ? 1.5 : 1000); } // a ribbon that is kicked point by point breaks into a zigzag
        p.v += (air - p.v) * (1 - exp(-lerp(2.2, 0.8, heavy) * dt)); p.v.y += (p.heat > 0 ? p.heat * 4 : p.heat * G) * dt; p.p += p.v * dt;
        p.size += dt * (p.heat < 0 ? 0.15 + 0.012 * length(p.v) + 0.9 * saturate(p.age / p.life * 1.6 - 0.4) : (0.4 + 0.5 * p.heat + 0.02 * length(p.v)) * (0.6 + size * 0.05)); p.heat *= exp(-dt * (p.heat > 0 ? 3.5 : 0.22));
        if (Wavy(c)) { float now = Under(c, p.p, 1); if (rides && dt > 0) p.p.y = now + Ride(p.p.y - low, now - low, Hold(c)); low = now; }
        if (c.Floor.z > 0 && p.p.y < low + p.size * 0.2) { p.p.y = low + p.size * 0.2; p.v = float3(p.v.x * 0.9, 0, p.v.z * 0.9); p.mass *= exp(-(3 + 3 * heavy) * dt); /* it thins out but lives on: a ribbon whose lower points died would hang in the air with a straight edge */ }
        // Shade and glow of the cloud it hangs in.
        float3 low = BoxesNow[slot * 2].xyz, unit = (p.p - low) / max(BoxesNow[slot * 2 + 1].xyz - low, 1e-3); if (dt > 0) p.light = 1; // a paused game changes nothing
        if (dt > 0 && c.Origin.w > 0.15 && all(saturate(unit) == unit)) { float3 all3; LightMap.GetDimensions(all3.x, all3.y, all3.z); p.light = LightMap.SampleLevel(Smooth, (c.Place.xyz * 0.5 + clamp(unit * c.Place.w * 0.5, 0.5, c.Place.w * 0.5 - 0.5)) / all3, 0).xy; p.light = float2(exp(-p.light.x * 0.5) * 0.75 + 0.25 / (1 + 0.15 * p.light.x), exp(-p.light.y * 0.3) * 0.55 + 0.45 / (1 + 0.12 * p.light.y)); } // as in MarchPixel
        draw = Link(p) != CHAIN;
    }
    Parcels[slot0] = p; return draw;
}
groupshared uint shown[64];
//! cs_5_0 MoveWisps
[numthreads(64, 1, 1)] void MoveWisps(uint3 id : SV_DispatchThreadID, uint3 group : SV_GroupID, uint k : SV_GroupIndex)
{
    shown[k] = Move(id.x); GroupMemoryBarrierWithGroupSync();
    if (k < 2) { uint bits = 0; for (uint i = 0; i < 32; i++) bits |= shown[k * 32 + i] << i; Seen[(uint)Step.y + group.x * 2 + k] = bits; } // List.hlsl makes the list
}

// ---- drawing ----
StructuredBuffer<Parcel> List : register(t0);
StructuredBuffer<uint> Shown : register(t1);
Texture2D<float4> Far : register(t8);        // copy of the distances of the clouds

struct WispV
{
    float4 clip : SV_Position; float4 c : UV;                         // across and along, noise along, ribbon
    float4 look : LOOK;                                               // thickness of the smoke at its middle, distance, seed, how ragged
    nointerpolation float3 sun : SUN; float3 lit : LIT, shade : SHADE; // towards the sun in the axes of the sprite; what sun and sky give it
};
bool Same(Parcel a, Parcel b, uint link) { return b.life > 0 && b.seed == a.seed && b.tag == a.tag && Link(b) == link; }

//! vs_5_0 WispVertex
WispV WispVertex(uint v : SV_VertexID)
{
    static const float2 corners[6] = { { -1, -1 }, { 1, -1 }, { 1, 1 }, { -1, -1 }, { 1, 1 }, { -1, 1 } };
    WispV o = (WispV)0; o.clip = asfloat(0x7fc00000); uint slot = Shown[v / 6], ring = (uint)Step.y, link; Parcel p = List[slot]; float2 c = corners[v % 6]; link = Link(p); if (link && p.heat > 0) p.size *= saturate(0.3 + p.age * 4); Cloud cloud = Clouds[CloudOf(p.tag)];
    float3 origin = cloud.Origin.xyz, at = p.p, right, up; float size = p.size, share = saturate(p.age * 12 + 0.2), mass = p.mass, age = p.age / p.life, thick, reach = 1;
    if (link)
    {
        Parcel q = List[(slot + 1) % ring]; if (!Same(p, q, link + 1)) return o;
        float3 a = p.p, b = q.age > 0 ? q.p : lerp(p.p, q.p, saturate(p.age / (p.age - q.age))), way = b - a; float joint = 1; // the last piece grows towards the next point until that one is born
        if (c.y > 0) { at = b; if (q.age <= 0) size *= 0.25; else { size = q.size * (q.heat > 0 ? saturate(0.3 + q.age * 4) : 1); mass = q.mass; age = q.age / q.life; p.light = q.light; p.heat = q.heat; /* or every piece has a shade of its own */ } Parcel n = List[(slot + 2) % ring]; if (q.age > 0 && n.age > 0 && Same(p, n, link + 2)) { way = n.p - a; joint = 0.5; } if (link + 1 == CHAIN) mass = 0; }
        else { at = a; Parcel n = List[(slot + ring - 1) % ring]; if (link > 1 && Same(p, n, link - 1)) { way = b - n.p; joint = 0.5; } if (link == 1) mass = 0; /* both ends fade, or they are cut off straight */ }
        float3 view = normalize(origin + at - Eye.xyz); up = normalize(way + 1e-4); right = cross(view, up); float across = length(right); right = across > 1e-3 ? right / across : float3(1, 0, 0); thick = mass / (2 * size * max(length(way) * joint, 0.05)); // where two pieces meet, both take their mean length, so no joint shows
        // At its foot the points lie closer together than it is wide, and so they do for who looks along it, most of all where an arc turns back for the eye. It fades there, or it ends in a straight cut or a bright bar.
        Parcel foot = List[(slot + ring + 1 - link) % ring]; if (Same(p, foot, 1)) thick *= smoothstep(0.2, 2.2, distance(at, foot.p) / max(size, 0.05)); thick *= smoothstep(0.06, 0.4, min(across, length(cross(view, normalize(b - a + 1e-4)))));
    }
    else { float3 view = normalize(origin + at - Eye.xyz); right = normalize(cross(view, abs(view.y) < 0.99 ? float3(0, 1, 0) : float3(1, 0, 0))); up = cross(right, view); thick = mass / (2 * size * size);
        float2 fly = float2(dot(p.v, right), dot(p.v, up)); float fast = length(fly); float3 r0 = right, u0 = up; if (fast > 0.1) { fly /= fast; right = (r0 * fly.x + u0 * fly.y); up = u0 * fly.x - r0 * fly.y; } reach = 1 + min(fast * 0.07, 1.5); thick /= reach; } // drawn out along its way
    float3 world = origin + at; float dist = distance(world, Eye.xyz), pixel = dist * 2 * March.y / (Screen.y * length(ViewProj[1].xyz)), wide = max(size, pixel * 0.8); if (dist < 0.3) return o;
    float3 view2 = (world - Eye.xyz) / dist, body = float3(0.17, 0.155, 0.14); float white = (p.mix & 255) / 255.0, dust = (p.mix >> 8 & 255) / 255.0; body = lerp(lerp(body, cloud.Tint.rgb, dust), 0.92, white);
    thick *= size / wide * saturate((1 - age) * 1.6) * saturate((1 - age) * 1.6) * (link ? 1 : share) * cloud.Look.z * saturate((dist - 1) / 12); if (thick < 0.004 && !link) return o;
    o.clip = mul(ViewProj, float4(world + right * c.x * wide * reach + (link ? 0 : up * c.y * wide), 1)); o.c = float4(c, link ? (link + (c.y > 0)) * (p.heat < 0 ? 0.21 : 0.37) : 0, link ? 1 : 0); o.look = float4(thick, dist, (p.seed & 1023) / 1024.0, link && p.heat < 0 ? 6.5 : 1.7);
    o.sun = float3(dot(Sun.xyz, right), dot(Sun.xyz, up), dot(Sun.xyz, -view2)); float bright = 1 + 0.9 * pow(saturate(dot(view2, Sun.xyz) * 0.5 + 0.5), 6);
    float3 fire = Lamplight(world) * 0.5; fire /= 1 + 1.3 * white * fire.r; o.lit = body * SunLight.rgb * (p.heat < 0 ? 1.7 : 2.2) * lerp(1, 0.68, white) * bright * p.light.x; o.shade = body * (Ambient.rgb * p.light.y * lerp(1, 0.86, white) + fire) + Glow(1000 + 1200 * saturate(p.heat)) * smoothstep(0.15, 0.7, p.heat) * 2; return o;
}

struct WispO { float4 colour : SV_Target0, far : SV_Target1; };
//! ps_5_0 WispPixel
WispO WispPixel(WispV i)
{
    bool ribbon = i.c.w > 0.5; float r2 = ribbon ? i.c.x * i.c.x : dot(i.c.xy, i.c.xy); if (r2 >= 1) discard; float deep = sqrt(1 - r2), dist = i.look.y;
    float3 grain = float3(i.c.x * 0.36, ribbon ? i.c.z : i.c.y * 0.36, i.look.z * 7.3) + i.look.z; float n = Noise.SampleLevel(Wrap, grain, 0) * 0.5 + Noise.SampleLevel(Wrap, grain * 2.3 + 0.3, 0) * 0.3 + Noise.SampleLevel(Wrap, grain * 5.1, 0) * 0.2;
    float thick = i.look.x * deep * deep * saturate((n - 0.82 + 0.38 * deep + 0.30 * (1 - exp(-i.look.x))) * i.look.w + (6.5 - i.look.w) * 0.07) * 1.8, a = 1 - exp(-thick);
    int2 pixel = min(i.clip.xy * March.y, Screen.xy - 1); float3 scene = ScenePoint(pixel, SceneDepth.Load(int3(pixel, 0))); a *= saturate((distance(scene, Eye.xyz) - dist) / 0.8 + 0.2);
    float4 far = Far.Load(int3(i.clip.xy, 0)); a *= 1 - far.w * saturate((dist - far.x / max(far.w, 1e-3)) / 3 + 0.5); if (a < 0.003) discard;
    float day = saturate(dot(float3(i.c.x, ribbon ? 0 : i.c.y, deep) * float3(1, 1, 1), i.sun) * 0.45 + 0.55) * (0.55 + 0.6 * n);
    float3 l = i.lit * day + i.shade; WispO o; o.colour = float4(lerp(Fog.rgb, l, Clear(dist)) * a, a); o.far = float4(dist * a, 0, 0, a); return o;
}
