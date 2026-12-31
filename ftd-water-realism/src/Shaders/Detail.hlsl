// Wind chop from a sea spectrum, in two patches that repeat. It rides on the game's waves: the longer part moves the drawn
// surface by some centimetres and pinches its crests, the shorter part only bends the light.
#include "Common.hlsli"

cbuffer Ripple : register(b2) { float4 Patch; /* metres, shortest and longest wavelength, slope variance */ float4 Wind; /* direction x, z, seed, seconds */ float4 PatchB; /* the second patch */ };
Texture2D<float4> Start : register(t0);
Texture2D<float4> Rows : register(t1), RowsB : register(t2);
RWTexture2D<float4> Out : register(u0);
RWTexture2D<float4> Half : register(u1), HalfB : register(u2), Move : register(u3);
RWTexture2D<float> Churn : register(u4);
static const uint N = 256;

float2 Mul(float2 a, float2 b) { return float2(a.x * b.x - a.y * b.y, a.x * b.y + a.y * b.x); }
float2 K(uint2 i, float patch) { return (float2)((int2)i - (i >= N / 2 ? (int)N : 0)) * 2 * PI / patch; }

float2 Gauss(uint2 i)
{
    uint s = Seed(i, (uint)Wind.z); float a = max(Random(s), 1e-6), b = Random(s);
    return sqrt(-2 * log(a)) * float2(cos(2 * PI * b), sin(2 * PI * b));
}
float2 First(uint2 i)
{
    float2 k = K(i, Patch.x); float n = length(k), low = 2 * PI / Patch.z, high = 2 * PI / Patch.y;
    if (n < low || n >= high) return 0;
    float along = dot(k / n, Wind.xy), dir = along > 0 ? along * along * 2 / PI : 0; dir = lerp(dir, 1 / (2 * PI), 0.25);
    float power = Patch.w / log(high / low) / (n * n * n * n) * dir, dk = 2 * PI / Patch.x;
    return Gauss(i) * sqrt(power * 0.5) * dk;
}

//! cs_5_0 RippleStart
[numthreads(8, 8, 1)] void RippleStart(uint3 id : SV_DispatchThreadID)
{
    float2 o = First((N - id.xy) & N - 1); Out[id.xy] = float4(First(id.xy), o.x, -o.y);
}

// Height of every wave of a patch at this moment.
float2 Turned(float4 s, float2 k) { float n = length(k), w = sqrt(G * n + 7.4e-5 * n * n * n), t = fmod(w * Eye.w, 2 * PI); float2 e = float2(cos(t), -sin(t)); return Mul(s.xy, e) + Mul(s.zw, float2(e.x, -e.y)); }

// What comes out is real, so one complex transform carries a pair: both slopes, both sideways moves.
//! cs_5_0 RippleStep
[numthreads(8, 8, 1)] void RippleStep(uint3 id : SV_DispatchThreadID)
{
    float2 k = K(id.xy, Patch.x), q = K(id.xy, PatchB.x), h = Turned(Start[id.xy], k), b = Turned(RowsB[id.xy], q), slopes = Mul(h, float2(-k.y, k.x));
    Half[id.xy] = float4(slopes, slopes / max(length(k), 1e-4)); HalfB[id.xy] = float4(Mul(b, float2(-q.y, q.x)), h);
}

groupshared float4 A[2][N];
float4 Mul2(float4 a, float2 b) { return float4(Mul(a.xy, b), Mul(a.zw, b)); }
//! cs_5_0 RippleRows
[numthreads(256, 1, 1)] void RippleRows(uint3 id : SV_DispatchThreadID, uint i : SV_GroupIndex)
{
    A[0][i] = Rows[uint2(i, id.y)]; uint from = 0;
    for (uint half = 1; half < N; half *= 2)
    {
        GroupMemoryBarrierWithGroupSync();
        uint k = i & half - 1, base = (i & ~(2 * half - 1)) / 2 + k; float sign = i & half ? -1 : 1, t = PI * k / half;
        float4 a = A[from][base], b = Mul2(A[from][base + N / 2], float2(cos(t), sin(t)));
        A[1 - from][i] = a + sign * b; from = 1 - from;
    }
    GroupMemoryBarrierWithGroupSync();
    Half[uint2(i, id.y)] = A[from][i];
}
//! cs_5_0 RippleColumns
[numthreads(256, 1, 1)] void RippleColumns(uint3 id : SV_DispatchThreadID, uint i : SV_GroupIndex)
{
    A[0][i] = Rows[uint2(id.y, i)]; uint from = 0;
    for (uint half = 1; half < N; half *= 2)
    {
        GroupMemoryBarrierWithGroupSync();
        uint k = i & half - 1, base = (i & ~(2 * half - 1)) / 2 + k; float sign = i & half ? -1 : 1, t = PI * k / half;
        float4 a = A[from][base], b = Mul2(A[from][base + N / 2], float2(cos(t), sin(t)));
        A[1 - from][i] = a + sign * b; from = 1 - from;
    }
    GroupMemoryBarrierWithGroupSync();
    Half[uint2(id.y, i)] = A[from][i];
}

// Water moves towards the crests. Where it would run over itself, the crest breaks and turns white.
static const float PINCH = 1.15;
//! cs_5_0 RippleDone
[numthreads(8, 8, 1)] void RippleDone(uint3 id : SV_DispatchThreadID)
{
    float4 a = Rows[id.xy], b = RowsB[id.xy]; float step = 2 * Patch.x / N / PINCH;
    float2 dx = (Rows[id.xy + uint2(1, 0) & N - 1].zw - Rows[id.xy - uint2(1, 0) & N - 1].zw) / step, dz = (Rows[id.xy + uint2(0, 1) & N - 1].zw - Rows[id.xy - uint2(0, 1) & N - 1].zw) / step;
    float room = (1 + dx.x) * (1 + dz.y) - dx.y * dz.x, fold = saturate((0.52 - room) * 2.4), white = max(Churn[id.xy] * exp(-Wind.w * 0.9), fold); Churn[id.xy] = white;
    float2 s = a.xy / max(1 + float2(dx.x, dz.y), 0.45);
    Out[id.xy] = float4(s, dot(s, s), white); HalfB[id.xy] = float4(b.xy, dot(b.xy, b.xy), 0); // the squared length survives in the mips as roughness
    Move[id.xy] = float4(a.z * PINCH, b.z, a.w * PINCH, room);
}

float2 Cell2(int2 c, int period, uint salt) { c = (c % period + period) % period; uint s = Seed((uint2)c, salt); float a = Random(s); return float2(a, Random(s)); }
// Distance to the nearest and second nearest point of a tiling random set.
float2 Worley(float2 p, int period, uint salt)
{
    int2 b = (int2)floor(p); float2 d = 9;
    for (int y = -1; y <= 1; y++) for (int x = -1; x <= 1; x++)
    {
        int2 c = b + int2(x, y); float r = distance(p, c + Cell2(c, period, salt));
        if (r < d.x) d = float2(r, d.x); else d.y = min(d.y, r);
    }
    return d;
}
float Value(float2 p, int period, uint salt)
{
    int2 b = (int2)floor(p); float2 f = p - b; f = f * f * (3 - 2 * f);
    return lerp(lerp(Cell2(b, period, salt).x, Cell2(b + int2(1, 0), period, salt).x, f.x), lerp(Cell2(b + int2(0, 1), period, salt).x, Cell2(b + 1, period, salt).x, f.x), f.y);
}
float Cloud(float2 uv, int period, int octaves, uint salt) { float s = 0, a = 0.5, n = 0; for (int i = 0; i < octaves; i++) { s += a * Value(uv * period, period, salt + i); n += a; a *= 0.55; period *= 2; } return s / n; }

// Turbulence that stirs the foam: the curl of a noise has no sources, so it only stretches and folds.
float2 Curl(float2 uv, int period, uint salt) { float2 p = uv * period; const float e = 0.08; float a = Value(p, period, salt); return float2(Value(p + float2(0, e), period, salt) - a, a - Value(p + float2(e, 0), period, salt)) / e; }
// Walls between bubbles: 1 on a wall, 0 inside a hole.
float Walls(float2 uv, int period, uint salt, float thick) { float2 d = Worley(uv * period, period, salt); return 1 - smoothstep(0, thick, d.y - d.x); }

// r: old foam, a net of torn strands, g: soft noise, b: fine bubbles, a: fresh whitewater, heaped up in lumps
//! cs_5_0 FoamPattern
[numthreads(8, 8, 1)] void FoamPattern(uint3 id : SV_DispatchThreadID)
{
    float2 uv = (id.xy + 0.5) / 1024, bend = float2(Cloud(uv, 8, 4, 40), Cloud(uv, 8, 4, 50)) - 0.5;
    float cloud = Cloud(uv, 6, 6, 7), rag = Cloud(uv, 40, 4, 80);
    // Follow the water back through the turbulence to where this bit of foam came from. Holes drawn there arrive stretched, folded and torn, as on a real sea.
    float2 from = uv, late = uv; for (int i = 0; i < 26; i++) { from -= (Curl(from, 5, 200) * 0.0042 + Curl(from, 13, 210) * 0.0020 + Curl(from, 31, 220) * 0.0009 + Curl(from, 73, 230) * 0.00036); if (i == 8) late = from; }
    float patchy = Cloud(from, 9, 5, 90), n1 = Walls(from, 8, 1, 0.42), n2 = Walls(from, 19, 2, 0.46), n3 = Walls(late, 43, 3, 0.50), n4 = Walls(late, 101, 4, 0.55);
    float net = max(n1 * 0.95, n2 * 0.78) * 0.62 + n3 * 0.24 + n4 * 0.14 + (patchy - 0.5) * 1.25 + (rag - 0.5) * 0.25;
    // Whitewater: heaps on heaps, each with finer ones on top.
    float lumps = 0, share = 0.5; int p = 11; for (i = 0; i < 5; i++) { float w = Worley(late * p + bend * 0.6, p, 300 + i).x; lumps += share * (1 - w * w * 1.25); share *= 0.56; p = p * 2 + 3; } lumps = saturate(lumps * 0.98);
    float h3 = Worley(late * 57, 57, 3).x, h4 = Worley(uv * 131, 131, 4).x;
    Out[id.xy] = float4(saturate(net * 0.9 + 0.12), cloud, saturate(h3 * 0.7 + h4 * 0.6 - 0.1), lumps);
}

// 4x4 sheet of thrown water. Rows 0 and 1: torn sheets with threads and drops. Row 2: loose drops. Row 3: puffs of mist.
// r: threshold map, so that water tears open as it thins, g: soft density, b: height of its surface, for light and shade, a: the same torn to shreds
//! cs_5_0 SprayPattern
[numthreads(8, 8, 1)] void SprayPattern(uint3 id : SV_DispatchThreadID)
{
    uint2 tile = id.xy / 256; float2 uv = (id.xy % 256 + 0.5) / 256; uint n = tile.y * 4 + tile.x; float2 c = uv * 2 - 1;
    float2 bend = float2(Cloud(uv, 3, 5, 700 + n * 5), Cloud(uv, 3, 5, 800 + n * 5)) - 0.5; float r = length(c + bend * 0.75), hem = saturate((0.98 - length(c)) * 6);
    // Lumps like boiling cloud, large ones carrying small ones.
    float2 q = uv + bend * 0.16; float lumps = 0, a = 0.5; int k, p = 4; for (k = 0; k < 4; k++) { lumps += a * (1 - Worley(q * p, p, 60 + n * 11 + k).x); a *= 0.5; p *= 2; } lumps = saturate(lumps * 1.25 - 0.12);
    // Threads along the flight, which is up in the sheet.
    float2 t = float2(uv.x + bend.x * 0.22, uv.y + bend.y * 0.1); float threads = 1 - abs(2 * Cloud(t * float2(1, 0.34), 11, 4, 400 + n * 7) - 1); threads = pow(saturate(threads), 5);
    float fine = Cloud(uv, 13, 4, 300 + n * 9), drops = 0; p = 25;
    for (k = 0; k < 4; k++) { float2 s = float2(uv.x, uv.y * 0.62) * p; int2 cell = (int2)floor(s); float2 at = Cell2(cell, p, 500 + n * 7 + k), more = Cell2(cell, p, 900 + n * 7 + k); float size = (0.10 + 0.17 * more.x * more.x); drops = max(drops, saturate((size - distance(frac(s), 0.3 + 0.4 * at)) * p * 0.35) * step(more.y, 0.5) * (0.45 + 0.5 * more.x)); p = p * 3 / 2 + 1; }
    float mass = saturate(1.12 - r * 1.25), body, soft = saturate(1 - length(c)) * (0.30 + 1.2 * Cloud(uv + bend * 0.2, 3, 5, 100 + n * 9));
    // Noise is added, not multiplied: wherever the edge falls it is torn, down to the finest threads.
    float torn = Cloud(t * float2(1, 0.42), 9, 6, 1300 + n * 9);
    if (n < 8) body = max(saturate(mass * 0.95 + (torn - 0.5) * 1.15 + (lumps - 0.45) * 0.45 + threads * 0.22 - 0.22), drops * saturate(1.3 - length(c) * 1.1) * 0.85);
    else body = max(drops * saturate(1.2 - length(c)), saturate(mass * 0.6 + (torn - 0.5) * 1.3 + threads * 0.35 - 0.38));
    // What a clump turns into: separate threads and drops all over, with nothing solid in the middle.
    float rags = Cloud(t * float2(1, 0.5) + 0.37, 14, 5, 1700 + n * 9), shreds = max(saturate((rags - 0.5) * 2.6 + threads * 0.5 - 0.05) * 0.8, drops * 0.95) * saturate((1.05 - r) * 2.2);
    Out[id.xy] = float4(saturate(body) * hem, saturate(soft * 1.15) * hem, lumps * hem, saturate(shreds) * hem);
}
