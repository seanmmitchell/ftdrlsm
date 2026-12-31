// Thrown water. The fluid decides where: hulls driving into the sea, waves running into hulls and land, wave
// tops torn off by the wind, and water leaving the deck.
#include "Common.hlsli"
#include "Waves.hlsli"
#include "Drops.hlsli"

RWStructuredBuffer<Drop> Drops : register(u0);
RWByteAddressBuffer Count : register(u1);      // 0: next slot, 16: draw arguments for veils, 32: for droplets
RWStructuredBuffer<uint> Alive : register(u2); // veils from the front, droplets from the back
RWTexture2D<float2> WetOut : register(u3);
RWStructuredBuffer<uint> AirNew : register(u4);
Texture2D<float> HullOld : register(t0);
Texture2D<float> HullNew : register(t1);
Texture2D<float4> Around : register(t2);
Texture2D<float2> Shape : register(t3);
Texture2D<float4> Deck : register(t4);
Texture2D<float> Bed : register(t5);
StructuredBuffer<uint> Air : register(t6);
Texture2D<float> LandMap : register(t7);
Texture2D<float4> Foam : register(t8);
SamplerState Smooth : register(s0), Tile : register(s1), Wrap : register(s3);
#include "Caps.hlsli"
#include "Solid.hlsli"

float3 Wind() { float2 w = WindWay() * (2 + 3.0 * Wave.x); return float3(w.x, 0, w.y); }
float SeaTop(float2 xz) { return WaveHeight(xz) + Around.SampleLevel(Wrap, GridUv(xz), 0).x * GridFade(xz); }
void Throw(float3 p, float3 v, float size, float life, uint kind, inout uint s)
{
    Drop d; d.p = p; d.v = v; d.size = size; d.life = life; d.kind = kind | (uint)(Random(s) * 16777215) << 8; d.age = 0; d.light = 0; d.born = size;
    uint n, all, stride; Count.InterlockedAdd(0, 1, n); Drops.GetDimensions(all, stride); Drops[n % all] = d;
}

// Slow, smooth noise. Water leaves in jets with gaps between them, not as a sheet.
float Jet(float2 p)
{
    float2 i = floor(p), f = p - i; f = f * f * (3 - 2 * f); int2 q = (int2)i; uint a = Seed((uint2)q, 5), b = Seed((uint2)(q + int2(1, 0)), 5), c = Seed((uint2)(q + int2(0, 1)), 5), d = Seed((uint2)(q + 1), 5);
    return lerp(lerp(Random(a), Random(b), f.x), lerp(Random(c), Random(d), f.x), f.y);
}

// Water thrown up where the sea hits something. Drops that leave together fly together: every place along the line
// has its own direction and strength for a moment, which draws fingers and curling sheets instead of an even cloud.
void Burst(float3 p, float2 n, float2 place, float width, float3 carry, float hit, float power, float want, inout uint s)
{
    int count = min((int)(want + Random(s)), 28); float2 side = float2(-n.y, n.x); float t = Eye.w;
    for (int i = 0; i < count; i++)
    {
        float along = (Random(s) - 0.5) * width; float2 q = place + side * along; float a = Random(s), b = Random(s), k = Random(s), roll = Random(s);
        float strong = Jet(float2(dot(q, float2(0.47, 0.39)), t * 1.6)) * 0.62 + Jet(float2(dot(q, float2(1.4, -1.1)), t * 3.4 + 9)) * 0.38; strong = smoothstep(0.30, 0.74, strong); if (Random(s) > 0.03 + 1.2 * strong * strong) continue; // little water between the jets
        float fan = Jet(float2(dot(q, float2(0.8, 0.7)) + 31, t * 2.2)) * 2 - 1, lean = Jet(float2(dot(q, float2(-0.6, 0.9)) + 77, t * 1.9));
        float3 out3 = float3(n.x, 0, n.y), side3 = float3(side.x, 0, side.y), aim = normalize(float3(0, 1, 0) + out3 * (0.18 + 0.55 * lean) + side3 * fan * 0.45);
        float reach = min(hit * (0.35 + 0.95 * strong), 17); // the tip of this jet
        uint kind = roll < 0.09 ? 1 : roll < 0.46 ? 0 : 3;
        float part = kind == 1 ? 0.25 + 0.55 * a : kind == 0 ? 0.14 + 0.72 * pow(a, 0.7) : 0.16 + 0.84 * sqrt(a); float loose = kind == 3 ? 0.13 : 0.06;
        float3 v = aim * reach * part + carry + (float3(Random(s), Random(s), Random(s)) - 0.5) * 2 * loose * reach;
        float3 from = p + side3 * along + out3 * (0.2 + 0.4 * b) + float3(0, 0.1, 0) + v * Extent.z * k;
        if (kind == 1) Throw(from, v, 1.3 + 1.3 * k + power, 2.2 + 3.0 * b, 1, s);
        else if (kind == 0) Throw(from, v, 0.40 + 0.70 * k * k + 0.55 * power * strong, 0.8 + 1.1 * a + 0.5 * b, 0, s);
        else Throw(from, v * (1 + 0.18 * b), 0.010 + 0.045 * k * k * k * k, 1.4 + 1.6 * a, 3, s);
    }
}

//! cs_5_0 SprayHull
[numthreads(8, 8, 1)] void SprayHull(uint3 id : SV_DispatchThreadID)
{
    int n = GridN(); int2 w = (int2)Region.xy + (int2)id.xy, o = w - (int2)Grid.xy;
    if (any(o < 1) || any(o >= n - 1)) return;
    float here = HullNew[w & n - 1]; if (here < 0.03) return;
    float l = HullNew[w - int2(1, 0) & n - 1], r = HullNew[w + int2(1, 0) & n - 1], b = HullNew[w - int2(0, 1) & n - 1], f = HullNew[w + int2(0, 1) & n - 1];
    if (min(min(l, r), min(b, f)) > 0.03) return; // only along the waterline
    float2 out2 = float2(l - r, b - f); float len = length(out2); if (len < 1e-3) return; out2 /= len;
    uint s = Seed((uint2)w, asuint(Eye.w)); float dt = Extent.z;
    float2 at = CellCentre(w); float raw = WaveRaw(at, Wave.w), y = SeaTop(at);
    float3 p = float3(at.x, y, at.y), local = ToLocal(p), hull = (ToWorld(local) - ToWorldOld(local)) / dt;
    float rise = (raw - WaveRaw(at, Wave.w - dt * WaveB.y)) * WaveFade(at) / dt;
    // A ship that drives into the sea and a sea that drives into the ship are the same thing.
    float closing = max(dot(hull.xz - WaveFlow(raw), out2), 0), slam = max(rise - hull.y, 0);
    float gained = Sudden.x > 0 ? 0 : max(here - HullOld[w & n - 1], 0) / dt;
    float hit = closing + slam * 0.9; if (hit < 3) return;
    float power = saturate((hit - 3) / 14) * saturate(gained * 0.25 + 0.15);
    float gate = Jet(float2(dot(local.xz, float2(0.55, 0.42)), Eye.w * 2.1)); gate = smoothstep(0.25, 0.75, gate); // pulses, as each ripple meets the plating
    float want = (0.15 + 1.3 * gate * gate) * power * (0.35 + power) * Grid.z * dt * 1700 * Extent.w;
    Burst(p, out2, local.xz, Grid.z, float3(out2.x, 0, out2.y) * (closing * 0.35 + 1) + hull * float3(0.3, 0, 0.3), hit, power, want, s);
}

// Waves breaking on rocks and steep shores.
//! cs_5_0 SprayLand
[numthreads(8, 8, 1)] void SprayLand(uint3 id : SV_DispatchThreadID)
{
    float2 at = CellCentre(WorldCell(id.xy)), away = at - Eye.xz; if (dot(away, away) > 220 * 220) return;
    float land = LandAt(at); if (land < -4 || land > 7) return;
    float raw = WaveRaw(at, Wave.w), top = raw * WaveFade(at) + Around.SampleLevel(Wrap, GridUv(at), 0).x * GridFade(at); if (land > top) return;
    float e = max(Grid.z, 1.5); float2 up = float2(LandAt(at + float2(e, 0)) - LandAt(at - float2(e, 0)), LandAt(at + float2(0, e)) - LandAt(at - float2(0, e))) / (2 * e); float steep = length(up); if (steep < 0.12) return; up /= steep;
    if (LandAt(at + up * Grid.z * 1.2) < top) return; // only the cell at the waterline
    uint s = Seed(id.xy, asuint(Eye.w) + 31); float dt = GridOld.z, rise = (raw - WaveRaw(at, Wave.w - dt * WaveB.y)) / dt;
    float hit = (max(dot(WaveFlow(raw), up), 0) * 1.6 + max(rise, 0) * 0.9) * saturate(steep * 1.6 + 0.1); if (hit < 2.5) return;
    float power = saturate((hit - 2.5) / 9), gate = smoothstep(0.25, 0.75, Jet(float2(dot(at, float2(0.35, 0.27)), Eye.w * 1.3)));
    Burst(float3(at.x, top + SeaPlane.x, at.y), -up, at, Grid.z, float3(-up.x, 0, -up.y) * hit * 0.15, hit * 2.2, power, (0.15 + 1.6 * gate * gate) * power * (0.35 + power) * Grid.z * dt * 2300, s);
}

// The wind takes the tops off the steepest waves. A few thousand places around the eye are tried in every step.
//! cs_5_0 SpraySea
[numthreads(8, 8, 1)] void SpraySea(uint3 id : SV_DispatchThreadID)
{
    uint s = Seed(id.xy, asuint(Eye.w) + 5); float turn = Random(s) * 2 * PI, r = 4 + 150 * pow(Random(s), 0.6); float2 xz = Eye.xz + r * float2(sin(turn), cos(turn)), way = WindWay();
    float crest, raw = WaveCrest(xz, Wave.w, crest), high = raw / max(Wave.x, 0.2); if (high < lerp(0.35, 0.1, Giant())) return;
    float front = WaveRaw(xz + way * 1.1, Wave.w), back = WaveRaw(xz - way * 1.1, Wave.w), sharp = raw - 0.5 * (front + back), cap = Whitecap(raw, abs(front - back) / 2.2, xz, crest);
    // Only at the very top of a breaking wave, and in gusts: a lip that tears here and there, not a haze over the whole sea.
    float go = saturate(cap * 1.4) * saturate(sharp * 4 - 0.5) * saturate(high * 2 - 0.8), gust = smoothstep(0.42, 0.70, Jet(float2(dot(xz, float2(-way.y, way.x)) * 0.35, Eye.w * 0.8 + dot(xz, way) * 0.1))); if (Random(s) > go * gust * 2.6) return;
    float2 side = float2(-way.y, way.x); float3 w = Wind(), p = float3(xz.x, SeaTop(xz), xz.y);
    // The lip itself: ragged water tumbling forward, then droplets and a thin veil that the wind draws out behind it.
    for (int i = 0; i < 10; i++)
    {
        float a = Random(s), b = Random(s), k = Random(s), c = Random(s) - 0.5; float3 at = p + float3(side.x, 0, side.y) * c * 1.8 + float3(way.x, 0, way.y) * b * 0.5;
        float3 v = w * (0.25 + 0.35 * a) + float3(side.x, 0, side.y) * c * 1.5 + float3(0, 0.6 + 2.4 * k * go, 0); at.y = SeaTop(at.xz);
        if (i < 2) Throw(at, v * 0.8 + float3(0, 0.8 * k, 0), 0.22 + 0.34 * k, 0.35 + 0.5 * a, 0, s); else if (i < 4) Throw(at, v + w * (0.1 + 0.2 * b) + float3(0, 0.7 * k, 0), 0.5 + 0.8 * k, 0.6 + 1.2 * b * b, 4, s); else Throw(at, v * (0.8 + 0.7 * b), 0.010 + 0.022 * k * k, 0.7 + 1.0 * a, 3, s);
    }
}

//! cs_5_0 SprayDeck
[numthreads(8, 8, 1)] void SprayDeck(uint3 id : SV_DispatchThreadID)
{
    int2 c = (int2)id.xy, size = (int2)Cells.zw; if (any(c < 1) || any(c >= size - 1)) return;
    float top = Bed[c]; if (top <= EMPTY) return;
    float4 s = Deck[c]; if (s.x < 0.004) return;
    uint seed = Seed(id.xy, asuint(Eye.w) + 77); float cell = Map.z / Map.w, dt = Extent.z;
    float3 here = ToWorld(float3(Map.x + (c.x + 0.5) * cell - Map.z * 0.5, top + s.x, Map.y + (c.y + 0.5) * cell - Map.z * 0.5)); if (here.y < SeaTop(here.xz) - 0.6) return; // under the sea
    float2 v = float2(s.y + Deck[c - int2(1, 0)].y, s.z + Deck[c - int2(0, 1)].z) * 0.5;
    for (int i = 0; i < 4; i++)
    {
        int2 step = i == 0 ? int2(1, 0) : i == 1 ? int2(-1, 0) : i == 2 ? int2(0, 1) : int2(0, -1);
        float next = Bed[c + step]; float speed = i == 0 ? s.y : i == 1 ? -Deck[c - int2(1, 0)].y : i == 2 ? s.z : -Deck[c - int2(0, 1)].z;
        float2 xz = Map.xy + (c + 0.5 + step * 0.55) * cell - Map.z * 0.5; float3 p = ToWorld(float3(xz.x, top + s.x * 0.5, xz.y));
        bool over = next <= EMPTY ? SeaTop(p.xz) < p.y - 0.4 : next < top - 0.6, wall = next > top + 0.8 + s.x;
        float want = 0;
        if (over && speed > 0.05) want = min(speed, 6) * min(s.x, 0.6) * cell * dt * 90;
        // Water that runs into a wall is thrown up it.
        float into = dot(v, (float2)step); if (wall && into > 2.5) want = (into - 2.5) * min(s.x, 0.5) * cell * dt * 160;
        want *= Extent.w; int count = min((int)(want + Random(seed)), 3);
        for (int j = 0; j < count; j++)
        {
            float a = Random(seed), b = Random(seed), k = Random(seed); float3 jitter = float3(Random(seed), Random(seed), Random(seed)) - 0.5;
            float3 flow = Right.xyz * v.x + Ahead.xyz * v.y, moving = (p - ToWorldOld(ToLocal(p))) / dt, at = p + jitter * float3(cell, s.x, cell);
            if (over) Throw(at, moving + flow * (0.8 + 0.5 * a) + jitter * (0.5 + 0.3 * speed), k < 0.3 ? 0.25 + 0.5 * min(s.x, 0.6) : 0.02 + 0.05 * k * k, 1.2 + 1.8 * b, k < 0.3 ? 0 : 2, seed);
            else Throw(at, moving + Up.xyz * into * (0.35 + 0.8 * a) - (Right.xyz * step.x + Ahead.xyz * step.y) * into * 0.3 * b + jitter * 1.6, b > 0.88 ? 1.0 : b > 0.5 ? 0.25 + 0.5 * k * k : 0.014 + 0.04 * k * k, 1.0 + 1.4 * a, b > 0.88 ? 1 : b > 0.5 ? 0 : 3, seed);
        }
    }
}

//! cs_5_0 SprayReset
[numthreads(1, 1, 1)] void SprayReset() { Count.Store4(16, uint4(6, 0, 0, 0)); Count.Store4(32, uint4(18, 0, 0, 0)); }

float Hangs(float3 p) { int i = AirIndex(p, GridOld.xy); return i < 0 ? 0 : Air[i] / 256.0; }

//! cs_5_0 SprayMove
[numthreads(64, 1, 1)] void SprayMove(uint3 id : SV_DispatchThreadID)
{
    Drop d = Drops[id.x]; if (d.life <= 0) return;
    float dt = GridOld.z; bool first = d.age <= 0; d.age += dt; uint kind = Kind(d), s = Seed(uint2(id.x, 3), d.kind); float age = saturate(d.age / d.life);
    // Fine spray stops quickly in the air and drifts, heavy drops keep going. Torn water becomes finer as it flies.
    float drag = kind == 1 ? 1.3 : kind == 0 ? 0.12 + 1.5 * age * age : 0.16 + 0.006 / max(d.size, 0.01), fall = kind == 1 ? 1.5 : kind == 0 ? G * (1 - 0.45 * age) : G;
    float3 swirl = sin(d.p.yzx * float3(0.43, 0.31, 0.37) + sin(d.p.zxy * 0.19 + Eye.w * 0.5) * 2 + Eye.w * float3(0.9, 0.7, 1.1)) * (kind == 1 ? 2.0 : 0.8);
    d.v += (Wind() * saturate(0.45 + (d.p.y - SeaPlane.x) * 0.07) + swirl - d.v) * (1 - exp(-drag * dt)); d.v.y -= fall * dt; d.p += d.v * dt;
    if (d.age > d.life || (d.v.y < 0 && d.p.y < SeaTop(d.p.xz) - (kind == 1 ? 0.6 : kind == 0 ? 0.2 : 0.02)) || Land.w > 0 && d.p.y < LandAt(d.p.xz) + SeaPlane.x - 0.3) { d.life = 0; Drops[id.x] = d; return; }

    // Light: count the spray in the way towards the sun and towards the sky. A random offset per drop hides the coarse cells.
    float cell = AirCell(); float3 at = d.p + (float3(Random(s), Random(s), Random(s)) - 0.5) * cell; float sun = 0, sky = 0;
    for (int i = 1; i <= 6; i++) sun += Hangs(at + Sun.xyz * cell * i);
    for (int k = 1; k <= 3; k++) sky += Hangs(at + float3(0, cell * k, 0));
    float2 lit = float2(0.34 + 0.66 / (1 + 0.6 * sun), 0.68 + 0.32 / (1 + 0.8 * sky)) /* light bounces from drop to drop, so depth dims it slowly */, old = float2(d.light & 0xffff, d.light >> 16) / 65535.0; lit = first ? lit : lerp(old, lit, 0.12);
    d.light = (uint)(saturate(lit.x) * 65535) | (uint)(saturate(lit.y) * 65535) << 16;
    if (kind < 2) { int c = AirIndex(d.p, Grid.xy); float wide = VeilSize(d); if (c >= 0) InterlockedAdd(AirNew[c], (uint)(VeilDepth(d) * wide * wide * 0.6 / (cell * cell) * 256)); }
    Drops[id.x] = d; uint n; if (kind < 2) { Count.InterlockedAdd(20, 1, n); Alive[n] = id.x; } else { uint all, stride; Alive.GetDimensions(all, stride); Count.InterlockedAdd(36, 1, n); Alive[all - 1 - n] = id.x; }
}

// Drops that meet the ship stop there and leave it wet.
//! cs_5_0 SprayHit
[numthreads(64, 1, 1)] void SprayHit(uint3 id : SV_DispatchThreadID)
{
    Drop d = Drops[id.x]; if (d.life <= 0 || d.age < 0.15) return;
    float3 p = ToLocal(d.p); if (p.y < Extent.x || p.y > Extent.y) return;
    int2 m = (int2)floor((p.xz - Map.xy) / Map.z + 0.5); if (any(m < 0) || any(m >= (int2)Cells.xy)) return;
    float2 s = Shape[m]; if (s.x <= EMPTY || p.y > s.x || p.y < s.y) return;
    if (p.y > s.x - 1.2) WetOut[(uint2)((p.xz - Map.xy + Map.z * 0.5) / (Map.z / Map.w))] = float2(1, 0);
    if (Kind(d) == 1) { d.v *= 0.2; d.life = min(d.life, d.age + 0.4); } else d.life = 0;
    Drops[id.x] = d;
}
