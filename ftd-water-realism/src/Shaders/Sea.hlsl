// What ships and land add to the game's waves: bow wave, wake, the wash along the hull, and waves that hulls and shores throw
// back. It carries the foam as well. It is a linear shallow water solver on a grid that scrolls with the ship, for display only.
#include "Common.hlsli"
#include "Waves.hlsli"

Texture2D<float4> State : register(t0);   // height, velocity x and z on the cell's + faces, foam
Texture2D<float> HullOld : register(t1);  // metres of hull under water in each column
Texture2D<float> HullNew : register(t2);
Texture2D<float2> Shape : register(t3);   // craft map: top, underside
RWTexture2D<float4> Out : register(u0);
RWTexture2D<float> HullOut : register(u1);

float Submerged(float3 w)
{
    float3 p = ToLocal(w); int2 c = (int2)floor((p.xz - Map.xy) / Map.z + 0.5);
    if (any(c < 0) || any(c >= (int2)Cells.xy)) return 0;
    float2 s = Shape[c]; if (s.x < -3e6) s.x += 4e6; // a hole with ship all round it pushes the sea aside like the ship: no bow wave, foam or spray in there
    float over = max(p.y - s.x, 0) / 4; // what moves far below, such as a submarine, hardly stirs the surface
    return s.x <= EMPTY ? 0 : clamp(min(p.y, s.x) - s.y, 0, 8) / (1 + over * over * over);
}

//! cs_5_0 SeaHull
[numthreads(8, 8, 1)] void SeaHull(uint3 id : SV_DispatchThreadID)
{
    int2 w = (int2)Region.xy + (int2)id.xy; int2 o = w - (int2)Grid.xy;
    if (any(o < 0) || any(o >= GridN())) return;
    float2 c = CellCentre(w); float y = WaveHeight(c), sum = 0;
    // Nine samples spread over about one and a half cells round off the block shape, otherwise every step sends out a sharp ripple.
    for (int i = 0; i < 9; i++) { float2 q = c + (float2(i % 3, i / 3) - 1) * Grid.z * 0.7; sum += Submerged(float3(q.x, y, q.y)); }
    uint2 t = (uint2)(w & GridN() - 1);
    HullOut[t] += sum / 9;
}

bool Fresh(int2 w) { int2 d = w - (int2)GridOld.xy; return any(d < 0) || any(d >= GridN()); }
Texture2D<float4> Foam : register(t5);
StructuredBuffer<uint> Air : register(t6);
Texture2D<float> LandMap : register(t7);
SamplerState Tile : register(s1), Wrap : register(s3);
#include "Caps.hlsli"
#include "Drops.hlsli"
#include "Solid.hlsli"
float Pow24(float x) { return x * x; }
float4 Read(int2 w) { return Fresh(w) ? 0 : State[w & GridN() - 1]; }

//! cs_5_0 SeaVelocity
[numthreads(8, 8, 1)] void SeaVelocity(uint3 id : SV_DispatchThreadID)
{
    int2 w = WorldCell(id.xy); float4 s = Read(w); float dt = GridOld.z;
    float2 slope = float2(Read(w + int2(1, 0)).x, Read(w + int2(0, 1)).x) - s.x;
    s.yz = (s.yz - G * dt / Grid.z * slope) * exp(-0.12 * dt);
    // Waves do not run through a hull. What the hull itself pushes aside must still get out, so it is not a full wall.
    int n = GridN(); float here = HullBlock(HullOld[w & n - 1]); s.yz *= 1 - 0.30 * min(here, float2(HullBlock(HullOld[w + int2(1, 0) & n - 1]), HullBlock(HullOld[w + int2(0, 1) & n - 1])));
    if (Land.w > 0)
    {
        // Land is a wall. Nothing may pass, so there the water of this grid moves exactly against the arriving wave: it piles up, turns back and runs along the shore.
        float2 c = CellCentre(w); float a = LandAt(c), bx = LandAt(c + float2(Grid.z, 0)), bz = LandAt(c + float2(0, Grid.z));
        if (max(a, max(bx, bz)) > -8)
        {
            float raw = WaveRaw(c, Wave.w), top = raw + s.x; a = LandBlock(a, top); float2 other = float2(LandBlock(bx, top), LandBlock(bz, top));
            s.yz = lerp(s.yz, -WaveFlow(raw) * (1 - min(a, other)), max(a, other));
        }
    }
    Out[id.xy] = s;
}

//! cs_5_0 SeaHeight
[numthreads(8, 8, 1)] void SeaHeight(uint3 id : SV_DispatchThreadID)
{
    int n = GridN(); int2 w = WorldCell(id.xy), d = w - (int2)Grid.xy; float dt = GridOld.z;
    float4 s = State[id.xy];
    float4 l = State[w - int2(1, 0) & n - 1], r = State[w + int2(1, 0) & n - 1], b = State[w - int2(0, 1) & n - 1], f = State[w + int2(0, 1) & n - 1];
    float depth = GridOld.w, spread = s.y - l.y + s.z - b.z;
    float hull = HullNew[id.xy], pushed = Fresh(w) || Sudden.x > 0 ? 0 : hull - HullOld[id.xy];

    float mean = (l.x + r.x + b.x + f.x) * 0.25;
    float2 slope = float2(r.x - l.x, f.x - b.x) / (2 * Grid.z); float steep = length(slope);
    s.x += pushed * 0.26 - depth * dt / Grid.z * spread;
    // A wave that runs into a hull stops there: it piles up on that side, is thrown back, and leaves a calmer lee behind.
    float2 at0 = CellCentre(w); float crest, raw = WaveCrest(at0, Wave.w, crest); float2 flow = WaveFlow(raw); float block = HullBlock(hull);
    float4 beside4 = saturate(float4(HullBlock(HullNew[w - int2(1, 0) & n - 1]), HullBlock(HullNew[w + int2(1, 0) & n - 1]), HullBlock(HullNew[w - int2(0, 1) & n - 1]), HullBlock(HullNew[w + int2(0, 1) & n - 1])) - block);
    float into = dot(beside4, float4(-flow.x, flow.x, -flow.y, flow.y)); s.x += dt * min(depth, 3) / Grid.z * into * 0.8;
    float crash = max(into, 0);
    if (Land.w > 0)
    {
        float land = LandAt(at0);
        if (land > -8)
        {
            float top = raw + s.x, a = LandBlock(land, top); float4 o = float4(LandBlock(LandAt(at0 - float2(Grid.z, 0)), top), LandBlock(LandAt(at0 + float2(Grid.z, 0)), top), LandBlock(LandAt(at0 - float2(0, Grid.z)), top), LandBlock(LandAt(at0 + float2(0, Grid.z)), top));
            crash = max(crash, dot(saturate(o - a), max(float4(-flow.x, flow.x, -flow.y, flow.y), 0)) * 3);
            // Inside the rock the height continues that of the water beside it, so that the surface meets the shore evenly.
            float4 open = 1.02 - o; s.x = lerp(s.x, dot(open, float4(l.x, r.x, b.x, f.x)) / dot(open, 1) * 0.98, a);
            crash += saturate((land - top + 1.6) / 1.6) * saturate(top - land + 0.4) * 0.7; // shallow water churns
        }
    }
    // Waves steeper than the sea can hold break: they lose height and turn white.
    float breaking = saturate((steep - 0.32) * 3);
    s.x = lerp(s.x, mean, 0.02 + 0.3 * breaking);
    s.x = clamp(s.x * exp(-0.1 * dt), -3, 4.5);

    // Foam rides on the moving water, fades slowly in the open and is renewed by anything violent.
    float2 at = (w + 0.5) - ((s.yz + float2(l.y, b.z)) * 0.5 + flow * 0.22 * (1 - block)) * dt / Grid.z - 0.5; int2 i = (int2)floor(at); float2 k = at - i;
    float foam = lerp(lerp(State[i & n - 1].w, State[i + int2(1, 0) & n - 1].w, k.x), lerp(State[i + int2(0, 1) & n - 1].w, State[i + 1 & n - 1].w, k.x), k.y);
    float giant = Giant(); foam = lerp(foam, (l.w + r.w + b.w + f.w) * 0.25, 0.012) * exp(-dt * lerp(0.20 + 1.3 * saturate(foam - 0.35), 0.35 + 2.6 * saturate(foam - 0.12), giant)); // high waves run fast, what they leave behind would cover them whole
    float rate = abs(pushed) / dt, beside = max(max(HullNew[w - int2(1, 0) & n - 1], HullNew[w + int2(1, 0) & n - 1]), max(HullNew[w - int2(0, 1) & n - 1], HullNew[w + int2(0, 1) & n - 1]));
    foam += dt * (breaking * 3 + saturate((rate - 2.5) * 0.08) * 4 + (beside > 0.05 && hull < 0.05 ? 0.05 + 0.5 * saturate(s.x * 0.7) : 0) + saturate(-pushed / dt * 0.10) * 0.9);
    foam += dt * ((0.72 + 0.5 * Steep()) * Whitecap(raw, 0.3, at0, crest) + saturate(crash * 0.3) * 2.2);
    int air = AirIndex(float3(at0.x, SeaPlane.x + raw + s.x + 0.6, at0.y), GridOld.xy); if (air >= 0) foam += dt * 0.7 * saturate(Air[air] / 256.0 * 0.4 - 0.1); // spray falling back
    s.w = min(foam, 1.1);

    if (Sudden.x > 0)
    {
        // Where a hull is suddenly gone, the foam and waves around it go too. Otherwise its outline stays behind on the water.
        float gone = 0;
        for (int j = 0; j < 40; j++)
        {
            float2 a; sincos(j * 2.39996, a.x, a.y); int2 q = w + (int2)round(a * sqrt(j / 39.0) * 8 / Grid.z);
            if (!Fresh(q)) gone = max(gone, saturate((HullOld[q & n - 1] - HullNew[q & n - 1]) * 4));
        }
        s *= 1 - gone;
    }
    float rim = min(min(d.x, d.y), n - 1 - max(d.x, d.y));
    s *= rim < 1 ? 0 : rim < 24 ? 1 - 0.12 * Pow24(1 - rim / 24) : 1;
    Out[id.xy] = s;
}

// Smoothed height, its slope and foam, for drawing and for the deck solver.
//! cs_5_0 SeaSurface
[numthreads(8, 8, 1)] void SeaSurface(uint3 id : SV_DispatchThreadID)
{
    int n = GridN(); int2 w = WorldCell(id.xy); float h = 0, foam = 0; float2 slope = 0;
    for (int y = -1; y <= 1; y++) for (int x = -1; x <= 1; x++)
    {
        float4 s = State[w + int2(x, y) & n - 1]; float k = (2 - abs(x)) * (2 - abs(y)) / 16.0;
        h += s.x * k; foam += s.w * k; slope += float2(x * (2 - abs(y)), y * (2 - abs(x))) * s.x;
    }
    Out[id.xy] = float4(h, slope / (8 * Grid.z), foam);
}
