// Lumps of gas. They carry everything that a cloud is made of, and are then painted into its grid.
#include "Common.hlsli"
RWStructuredBuffer<Parcel> Parcels : register(u0);
RWStructuredBuffer<int> Reach : register(u1);      // 16 per cloud: low xyz, high xyz in 64ths of a metre, stamp, -; then as floats: middle of its cap, radius, rise
RWStructuredBuffer<float4> BoxesOut : register(u2);
RWByteAddressBuffer Scratch : register(u3);        // four whole numbers per cell: mass, times heat, times white, times dust. After the grid the same half as fine
StructuredBuffer<float4> Boxes : register(t3);

static const float FINE = 4096; // scratch units per 1/m of extinction

// A smoke parcel has its brake (1/s) in light.x and in light.y the metres it swells while it is braked.
// Bits 16-23 of mix: how fast it cools. Heat below 0 is weight: -1 falls like water, near 0 it hangs as mist.
//! cs_5_0 EmitParcels
[numthreads(64, 1, 1)] void EmitParcels(uint3 id : SV_DispatchThreadID)
{
    for (uint e = 0; e < (uint)Count.w; e++)
    {
        Emitter m = Emitters[e]; if (m.Kind >= EMBER || m.Shape > RING || id.x < m.Start || id.x >= m.Start + m.Number) continue;
        uint i = id.x - m.Start, s = Seed(uint2(i, m.Seed), 1); Parcel p; Cloud c = Clouds[m.Cloud]; float a = Random(s), b = Random(s), r = pow(Random(s), 0.3333), brake = m.Carry.w > 0 ? m.Carry.w : 2.5, fast, swell, cool, much = 1;
        bool ball = m.Shape == BALL && m.Way.w > 0.6; float3 off = Aim(ball ? m.Way.xyz : float3(0, 1, 0), ball ? m.Way.w : 2, s), way = off; p.size = lerp(m.Body.x, m.Body.y, b * b);
        if (ball)
        {   // One body that swells: the further out, the faster. It pushes out in some dozens of round fists with creases between them, which is where the cauliflower comes from.
            float most = -1, push = 1; for (uint f = 0; f < 36; f++) { uint q = Seed(uint2(f, m.Seed), 9); float3 fist = Aim(float3(0, 1, 0), 2, q); float d = dot(off, fist), g = Random(q); if (d + g * 0.04 > most) { most = d + g * 0.04; push = g; } }
            float bulge = sqrt(saturate((most - 0.80) / 0.20)), far = pow(push, 7) * bulge, lobe = 0.66 + (0.22 + 0.26 * push) * bulge + 0.34 * far; /* a few reach far out, or it stays a ball */ if (m.Stuff.x < 0) { lobe = 0.80 + 0.35 * a; off.y *= 0.8; way = off; } /* water has none */ p.size *= 1.25 - 0.55 * r * (1 - far); /* few get to the end of a long one: small, they would hang there as single beads */
            fast = lerp(m.Speed.x, m.Speed.y, r) * lerp(1, lobe, r); swell = p.size * m.Speed.y / (brake * max(m.At.w, 0.05)); cool = 0.25 + 0.45 * r * r + 0.35 * a + (0.35 * (1 - bulge) + 0.35 * (1 - push)) * r; off *= r * m.At.w;
        }
        else if (m.Shape == RING) { way = Aim(m.Way.xyz, m.Way.w, s); way = normalize(way - m.Way.xyz * dot(way, m.Way.xyz) * 0.8); off = way * m.At.w; uint q = Seed(uint2((atan2(way.z, way.x) + PI) * 2.4, m.Seed), 9); fast = lerp(m.Speed.x, m.Speed.y, sqrt(Random(s))) * (0.45 + 0.85 * Random(q)); /* it runs further in some directions, or it looks like a pill */ swell = 0.15 * fast / brake; cool = 0.5 + 0.5 * a; }
        else { way = Aim(m.Way.xyz, m.Way.w, s); off *= r * m.At.w; off -= m.Way.xyz * dot(off, m.Way.xyz); fast = lerp(m.Speed.y, m.Speed.x, saturate(m.Stuff.x < -0.5 ? 1 - (1 - sqrt(a)) * (1.2 - 0.7 * r * r) : r * r * 0.7 + 0.3 * a)); /* of water little goes high, and only in the middle, so it ends in a point */ swell = (0.12 + 0.10 * a) * (m.Stuff.x < -0.5 ? 0.45 : m.Way.w < 0.03 ? 0.5 : 1) * fast / brake; /* thrown water keeps together, or the column gets a square top, and so does a jet of fire, or it is a ball */ cool = 0.35 + 0.35 * r * r + 0.5 * a; if (m.Stuff.x < -0.5) { float tip = saturate((fast - m.Speed.x) / max(m.Speed.y - m.Speed.x, 0.1)); much = lerp(1.2, 0.4, tip); p.size *= lerp(1, 1.2, tip); } /* what goes highest is thin */ } // a jet: fast and hot in the middle
        p.p = m.At.xyz + off; p.p.y = Afloat(c, p.p, m.At.xz, m.Stuff.x); p.v = m.Carry.xyz + way * fast + Aim(float3(0, 1, 0), 2, s) * m.Speed.z * Random(s);
        p.age = -m.Speed.w * Random(s); p.life = lerp(m.Body.z, m.Body.w, Random(s)); p.heat = m.Stuff.x * (0.9 + 0.1 * Random(s)); p.mass = m.Stuff.y * much;
        p.mix = (uint)(saturate(m.Stuff.z) * 255) | (uint)(saturate(m.Stuff.w) * 255) << 8 | (uint)(saturate(cool * 0.7) * 255) << 16;
        p.tag = Tag(m.Cloud, m.Kind, m.Stamp); p.seed = Scramble(s); p.light = m.Kind == SMOKE ? float2(brake, swell) : 1;
        Parcels[(m.First + i) % (uint)Step.y] = p; return;
    }
}

// Eddies. Each part depends only on the other two axes, so gas is stirred but never piled up.
float3 Swirl(float3 p, float t) { return sin(p.yzx * 1.7 + t + sin(p.zxy * 1.1 - t * 0.7) * 1.6) + 0.5 * sin(p.zxy * 3.9 - t * 1.6 + sin(p.yzx * 2.3) * 1.2); }

struct Cap { float3 at; float radius, rise; };
Cap CapOf(uint slot, Cloud c)
{
    uint r = slot * 16; Cap k; if (Reach[r + 6] != (int)c.Look.y) { k.at = 0; k.radius = c.Look.x * 0.3; k.rise = 0; return k; }
    k.at = float3(asfloat(Reach[r + 8]), asfloat(Reach[r + 9]), asfloat(Reach[r + 10])); k.radius = asfloat(Reach[r + 11]); k.rise = asfloat(Reach[r + 12]); return k;
}
float3 WindAt(Cloud c, float y) { return Wind.xyz * (0.35 + 0.65 * saturate((y - c.Floor.y) / 40)); }

// How the air moves here. A hot ball rises as a vortex ring: up through the middle, out over the top and down the sides (Hill's
// vortex, which neither packs nor thins the gas). That is what makes a mushroom roll. Gas far from the cap, and all gas of a
// cloud without one, rises by its own warmth.
float3 Air(Cloud c, Cap k, Parcel p, float3 at)
{
    float s = max(c.Look.x, 1), cap = saturate(c.Floor.w * 12), t = p.age; float3 q = (at - k.at) / k.radius, hill; float rr = dot(q, q);
    if (rr < 1) hill = float3(1.5 * q.x * q.y, 2.5 - 1.5 * (2 * (q.x * q.x + q.z * q.z) + q.y * q.y), 1.5 * q.z * q.y); else { float i = pow(rr, -2.5); hill = float3(1.5 * q.x * q.y, q.y * q.y - 0.5 * (q.x * q.x + q.z * q.z), 1.5 * q.z * q.y) * i; }
    float off = sqrt(rr), draw = saturate(off * 1.6 - 1.2) * saturate(0.5 - q.y);
    hill = lerp(hill, float3(-q.x * 0.5 * draw, 1 - 0.12 * draw, -q.z * 0.5 * draw), (0.55 + 0.45 * saturate(off * 2 - 1.8)) * saturate(2.6 - 0.7 * off)); // what trails is drawn in and up, as the stem of the mushroom
    float own = c.Floor.x * (1.5 * sqrt(p.size) * smoothstep(0, 1.5, t) * exp(-3 * t / p.life) + p.heat) * (1 - cap * saturate(2 - rr)), scale = lerp(0.33 * s, 0.24 * k.radius, cap); // small against the cap, or they pull it apart into limbs
    float stir = 0.17 * k.rise * cap + 0.30 * own + 0.05 * length(p.v) + 0.35 * sqrt(s) * exp(-t * 0.5) * saturate(t * 3) + 0.25;
    return WindAt(c, lerp(k.at.y, at.y, max(saturate(off * 0.7 - 0.7), 1 - cap))) * (1 - exp(-t * 1.5)) + hill * k.rise * cap + float3(0, own, 0) + Swirl((at - k.at * cap) / scale + c.Look.w * 40, Eye.w * (0.9 + 3 * cap * k.rise / k.radius)) * stir + q * k.radius * saturate(1.5 - rr) * cap * 0.26 * k.rise / k.radius;
}

//! cs_5_0 MoveParcels
[numthreads(64, 1, 1)] void MoveParcels(uint3 id : SV_DispatchThreadID)
{
    Parcel p = Parcels[id.x]; if (id.x >= (uint)Step.y || p.life <= 0) return;
    if (!Current(p.tag)) { p.life = 0; Parcels[id.x] = p; return; }
    if (KindOf(p.tag) != SMOKE) return; // wisps have a shader of their own
    uint slot = CloudOf(p.tag); Cloud c = Clouds[slot]; p.age += Step.x; bool rides = Rides(c, p.heat); float wait = saturate(1 - p.age / max(Step.x, 1e-6)), low = c.Floor.y; // the part of this picture in which it is not born yet
    if (rides && wait > 0 && Step.x > 0) { float was0 = Under(c, p.p, 0); low = Under(c, p.p, wait); p.p.y = low + Ride(p.p.y - was0, low - was0, Hold(c)); } else if (rides) low = Under(c, p.p, 0); // the sea does not wait for it
    if (p.age > 0)
    {
        if (p.age > p.life) { p.life = 0; Parcels[id.x] = p; return; }
        // What is born during this picture flies only for the rest of it, so a fast jet leaves no gaps. A long picture takes several steps.
        float all = min(Step.x, p.age); int n = min((int)ceil(all / 0.04), 10); /* none while the game is paused */ float dt = all / max(n, 1), s = max(c.Look.x, 1), was = p.age - all; Cap k = CapOf(slot, c);
        float keep = exp(-p.light.x * dt), cool = exp(-dt * ((p.mix >> 16 & 255) / 178.5) * 8 / p.life);
        for (int i = 0; i < n; i++)
        {
            if (p.heat < 0) p.v.y += p.heat * G * dt; // thrown water: it falls, and the rising fire hardly takes it along
            p.p += p.v * ((1 - keep) / max(p.light.x, 1e-3)) + Air(c, k, p, p.p) * (p.heat < 0 ? 0.25 : 1) * dt; p.v *= keep; if (p.heat > 0) p.heat *= cool;
            if (Wavy(c)) { float now = Under(c, p.p, lerp(wait, 1, (i + 1.0) / n)); if (rides) p.p.y = now + Ride(p.p.y - low, now - low, Hold(c)); low = now; }
            if (c.Floor.z > 0 && p.p.y < low + p.size * 0.4) { p.p.y = low + p.size * 0.4; p.v.y = abs(p.v.y) * 0.1; if (p.heat < -0.3) p.mass *= exp(-2.5 * dt); /* water that is back in the sea is no longer spray */ }
        }
        float braked = exp(-p.light.x * was) - exp(-p.light.x * p.age); if (p.heat > 0) p.heat *= exp(-0.35 * braked); // gas that swells cools
        p.size += p.light.y * braked + all * (0.10 + (0.02 + 0.10 * saturate(2 * p.age / p.life - 1)) * p.size + /* old smoke spreads into its neighbours rather than end as single balls */ 0.26 * k.rise / k.radius * p.size * saturate(c.Floor.w * 12));
        if (length(p.p) < c.Tint.w)
        {
            int3 low = (int3)floor((p.p - p.size) * 64), high = (int3)ceil((p.p + p.size) * 64); uint r = slot * 16;
            for (uint a = 0; a < 3; a++) { InterlockedMin(Reach[r + a], low[a]); InterlockedMax(Reach[r + 3 + a], high[a]); }
        }
    }
    Parcels[id.x] = p;
}

// Moves the cap of each cloud on, and fits its box. The box changes only together with what is in its grid.
//! cs_5_0 FitBoxes
[numthreads(64, 1, 1)] void FitBoxes(uint3 id : SV_DispatchThreadID)
{
    uint r = id.x * 16, o = MOST_CLOUDS * 2 + id.x * 2; int3 low = int3(Reach[r], Reach[r + 1], Reach[r + 2]), high = int3(Reach[r + 3], Reach[r + 4], Reach[r + 5]);
    for (uint a = 0; a < 3; a++) { Reach[r + a] = 0x3fffffff; Reach[r + 3 + a] = -1073741823; }
    Cloud c = Clouds[id.x]; if (c.Place.w <= 0) { BoxesOut[id.x * 2] = 0; BoxesOut[id.x * 2 + 1] = 0; return; }
    Cap k = CapOf(id.x, c); float dt = Step.x, s = max(c.Look.x, 1), warm = c.Floor.w;
    // Lifted by its warmth, held back by the air it pushes aside. It takes in air on the way, so it grows by a quarter of its climb.
    float want = sqrt(G * k.radius * warm) * 0.55 * c.Floor.x; if (warm < 0.08) want = 0.8 * sqrt(s) * exp(-c.Origin.w * 2.5 / (4 + s)) * c.Floor.x; // without a cap this only carries the noise along with the smoke
    k.rise += (want - k.rise) * (1 - exp(-dt * 1.6 * sqrt(G / k.radius)));
    k.radius += ((s * 1.08 - k.radius) * (k.radius < s * 1.08 ? 1 - exp(-dt * 22 / sqrt(s)) : 0)) + 0.26 * k.rise * dt;
    float3 fly = WindAt(c, k.at.y) * (1 - exp(-c.Origin.w * 1.5)) + float3(0, k.rise, 0); k.at += fly * dt; if (c.Floor.z > 0) k.at.y = max(k.at.y, Under(c, k.at, 1) + k.radius * 0.5);
    Reach[r + 6] = (int)c.Look.y; for (a = 0; a < 3; a++) Reach[r + 8 + a] = asint(k.at[a]); Reach[r + 11] = asint(k.radius); Reach[r + 12] = asint(k.rise);
    if (c.Build.x < 0) return;
    BoxesOut[o] = float4(k.at, k.radius); BoxesOut[o + 1] = float4(fly, k.rise);
    if (high.x < low.x) { BoxesOut[id.x * 2] = 0; BoxesOut[id.x * 2 + 1] = 0; return; } // nothing in it
    float3 from = low / 64.0, to = high / 64.0, pad = (to - from) * 1.5 / (c.Place.w - 3) + 0.05; BoxesOut[id.x * 2] = float4(from - pad, 0); BoxesOut[id.x * 2 + 1] = float4(to + pad, 1);
}

// Large lumps go into the coarse half of the scratch, where they cover an eighth of the cells. So a lump may be as large as it has to
// be to overlap its neighbours, and still costs no more than about 400 cells: this is the ceiling of the cost.
// Which.x: where the next births go. Whoever lies just ahead of that is about to be overwritten and fades.
//! cs_5_0 Paint
[numthreads(64, 1, 1)] void Paint(uint3 id : SV_DispatchThreadID)
{
    Parcel p = Parcels[id.x]; if (id.x >= (uint)Step.y || p.life <= 0 || p.age <= 0 || KindOf(p.tag) != SMOKE || !Current(p.tag)) return;
    uint slot = CloudOf(p.tag); Cloud c = Clouds[slot]; if (c.Build.x < 0 || length(p.p) >= c.Tint.w) return;
    int n = (int)c.Place.w; uint first = (uint)c.Build.x; float3 low = Boxes[slot * 2].xyz, cell = (Boxes[slot * 2 + 1].xyz - low) / n; if (cell.x <= 0) return;
    if (p.size > 3 * min(cell.x, min(cell.y, cell.z))) { first += n * n * n; n /= 2; cell *= 2; }
    float3 at = (p.p - low) / cell - 0.5, r = clamp(p.size / cell, 1.1, 4.4), metres = r * cell;
    float age = p.age / p.life, dense = p.mass * saturate((1 - age) * (1.4 + 1.6 * frac(p.seed / 4096.0))) * saturate(p.age * 30 + 0.3) * saturate(((id.x - Which.x + (uint)Step.y) % (uint)Step.y) / (Step.y * 0.08)) / (0.958 * metres.x * metres.y * metres.z) * FINE;
    float white = (p.mix & 255) / 255.0, dust = (p.mix >> 8 & 255) / 255.0; int3 from = max((int3)ceil(at - r), 0), to = min((int3)floor(at + r), n - 1);
    for (int z = from.z; z <= to.z; z++) for (int y = from.y; y <= to.y; y++) for (int x = from.x; x <= to.x; x++)
    {
        float3 d = (float3(x, y, z) - at) / r; float w = 1 - dot(d, d); if (w <= 0) continue; w *= w * dense; if (w < 1) continue;
        uint cellAt = (first + (z * n + y) * n + x) * 16, was; Scratch.InterlockedAdd(cellAt, (uint)w, was);
        if (p.heat > 0.01) Scratch.InterlockedAdd(cellAt + 4, (uint)(w * p.heat), was);
        if (white > 0) Scratch.InterlockedAdd(cellAt + 8, (uint)(w * white), was);
        if (dust > 0) Scratch.InterlockedAdd(cellAt + 12, (uint)(w * dust), was);
    }
}
