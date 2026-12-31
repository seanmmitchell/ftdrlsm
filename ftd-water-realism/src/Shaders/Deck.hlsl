// Water on the ship. Shallow water with momentum, in the ship's own frame, so waves arrive at the speed the bow
// meets them, run aft, bank up against superstructure and pour over the side.
#include "Common.hlsli"
#include "Waves.hlsli"

Texture2D<float4> State : register(t0);     // depth, velocity x and z on the cell's + faces, foam
Texture2D<float> Bed : register(t1);        // height of the deck under each cell, EMPTY where there is only sea
Texture2D<float4> Around : register(t2);    // ship-made waves: height, slope, foam
Texture2D<float> Share : register(t3);      // part of its planned outflow a cell can really give
Texture2D<float2> WetOld : register(t4);
RWTexture2D<float4> Out : register(u0);
RWTexture2D<float> ShareOut : register(u1);
RWTexture2D<float2> WetOut : register(u2);
RWTexture2D<float> BedOut : register(u3);
Texture2D<float2> Shape : register(t5);     // craft map: top, underside
Texture2D<float> Seen : register(t6);       // the ship's depth, looking straight down on it
Texture2D<float4> Foam : register(t7);
SamplerState Smooth : register(s0), Tile : register(s1), Wrap : register(s3);
#include "Caps.hlsli"

static const float DRY = 0.0008;

int2 Size() { return (int2)Cells.zw; }
float Cell() { return Map.z / Map.w; }
float2 LocalAt(float2 c) { return Map.xy + (c + 0.5) * Cell() - Map.z * 0.5; }
float BedAt(int2 c) { return any(c < 0) || any(c >= Size()) ? EMPTY : Bed[c]; }

struct Column { float bed, level; float2 flow; bool sea; float depth, foam, pile; /* what the ship has already heaped up against its side */ };

// Everything outside the hull is the sea: an endless reservoir at wave height, streaming past the ship.
Column ColumnAt(int2 c)
{
    Column o; float2 xz = LocalAt(c); float top = BedAt(c); o.sea = top <= EMPTY; o.foam = 0; o.pile = 0;
    [branch] if (!o.sea)
    {
        float4 s = State[c]; float3 w = ToWorld(float3(xz.x, top, xz.y));
        o.bed = w.y; o.depth = s.x; o.level = w.y + s.x * Up.y; o.flow = s.yz; o.foam = s.w;
        return o;
    }
    float3 p = float3(xz.x, 0, xz.y), w = ToWorld(p); w = ToWorld(p + float3(0, (SeaLevelAt(w.xz) - w.y) / max(Up.y, 0.3), 0));
    float4 a = Around.SampleLevel(Wrap, GridUv(w.xz), 0) * GridFade(w.xz);
    float crest, high = WaveCrest(w.xz, Wave.w, crest), raw = high * WaveFade(w.xz);
    float3 hull = (ToWorld(p) - ToWorldOld(p)) / Extent.z;
    // Water in a crest moves with the wave, in a trough against it.
    float2 along = -normalize(float2(WaveDir.x + WaveDir.y, WaveDir.x - WaveDir.y)) * clamp(raw * 0.6, -3, 3);
    float3 v = float3(along.x, 0, along.y) - hull;
    o.flow = clamp(float2(dot(v, Right.xyz), dot(v, Ahead.xyz)), -22, 22);
    o.level = SeaLevelAt(w.xz) + raw + a.x; o.pile = max(a.x, 0); o.bed = EMPTY; o.depth = DEEP; float2 caps = Whitecaps(high, 0.3, w.xz, crest, 0); o.foam = max(0.10 + 0.6 * saturate(a.w), 0.95 * caps.x + 0.35 * caps.y); // a breaking wave comes aboard as white as it is
    return o;
}

float2 FlowAt(float2 c) // velocity at a point in cell units, from the staggered faces
{
    float2 uv = 1 / Cells.zw;
    return float2(State.SampleLevel(Smooth, (c - float2(0.5, 0)) * uv, 0).y, State.SampleLevel(Smooth, (c - float2(0, 0.5)) * uv, 0).z);
}

// How far a wave climbs a side that it hits. The bow wave is part of that climb, or water would tower over the bow.
float Climb(float flow, float pile) { return max(min(flow * flow * 0.009, 1.6) - pile, 0); }

float Face(Column a, Column b, float old, float carried, float push, float seaFlow)
{
    float lip = max(a.bed, b.bed), la = max(a.level, lip), lb = max(b.level, lip);
    // A wave that hits the side climbs it. Only the part that clears the edge comes aboard.
    float climb = Climb(seaFlow, a.pile + b.pile); // only one of them is sea
    if (b.sea && seaFlow < 0) lb = max(b.level + climb, lip);
    if (a.sea && seaFlow > 0) la = max(a.level + climb, lip);
    float thick = max(la, lb) - lip;
    if (thick <= DRY) return 0;
    float dt = Push.w, u = carried;
    if (b.sea && lb > la && seaFlow < u) u = lerp(u, seaFlow, 0.5);
    if (a.sea && la > lb && seaFlow > u) u = lerp(u, seaFlow, 0.5);
    u += dt * (Push.z * (la - lb) / Cell() + push);
    u /= 1 + dt * (0.12 + 0.004 * abs(u) / max(thick, 0.004)); // friction holds thin films back
    float top = 0.45 * Cell() / dt;
    return clamp(u, -top, top);
}

float Edge(float u, float upstream, float k) { return lerp(u, upstream, saturate(abs(u) * k)); }

//! cs_5_0 DeckVelocity
[numthreads(8, 8, 1)] void DeckVelocity(uint3 id : SV_DispatchThreadID)
{
    int2 c = (int2)id.xy; Column a = ColumnAt(c), x = ColumnAt(c + int2(1, 0)), z = ColumnAt(c + int2(0, 1));
    float4 s = State[c]; if (a.sea) s.xw = 0;
    float k = Push.w / Cell(); float2 px = c + float2(1, 0.5), pz = c + float2(0.5, 1);
    // Water keeps its speed as it moves. Across the ship's edge that speed comes from the sea, or from the deck when it runs off.
    float cx = a.sea || x.sea ? Edge(s.y, s.y > 0 ? (a.sea ? a.flow.x : State[c - int2(1, 0)].y) : x.sea ? x.flow.x : State[c + int2(1, 0)].y, k) : FlowAt(px - FlowAt(px) * k).x;
    float cz = a.sea || z.sea ? Edge(s.z, s.z > 0 ? (a.sea ? a.flow.y : State[c - int2(0, 1)].z) : z.sea ? z.flow.y : State[c + int2(0, 1)].z, k) : FlowAt(pz - FlowAt(pz) * k).y;
    s.y = a.sea && x.sea ? 0 : Face(a, x, s.y, cx, Push.x, x.sea ? x.flow.x : a.sea ? a.flow.x : 0);
    s.z = a.sea && z.sea ? 0 : Face(a, z, s.z, cz, Push.y, z.sea ? z.flow.y : a.sea ? a.flow.y : 0);
    Out[c] = s;
}

// Depth of water crossing a face, taken from the side it comes from.
float Through(Column a, Column b, float u)
{
    float lip = max(a.bed, b.bed), level = u > 0 ? a.level : b.level;
    bool sea = u > 0 ? a.sea : b.sea;
    if (sea) level += Climb(u, u > 0 ? a.pile : b.pile);
    return clamp((level - lip) / Up.y, 0, DEEP);
}

//! cs_5_0 DeckShare
[numthreads(8, 8, 1)] void DeckShare(uint3 id : SV_DispatchThreadID)
{
    int2 c = (int2)id.xy; Column a = ColumnAt(c);
    if (a.sea) { ShareOut[c] = 1; return; }
    float4 s = State[c]; float l = State[c - int2(1, 0)].y, b = State[c - int2(0, 1)].z, o = 0;
    if (s.y > 0) o += s.y * Through(a, ColumnAt(c + int2(1, 0)), s.y);
    if (s.z > 0) o += s.z * Through(a, ColumnAt(c + int2(0, 1)), s.z);
    if (l < 0) o -= l * Through(ColumnAt(c - int2(1, 0)), a, l);
    if (b < 0) o -= b * Through(ColumnAt(c - int2(0, 1)), a, b);
    o *= Push.w / Cell();
    ShareOut[c] = o > s.x ? s.x / max(o, 1e-6) : 1;
}

void Move(Column a, Column b, int2 from, int2 to, float u, inout float depth, inout float foam, float sign)
{
    if (u == 0) return;
    float q = u * Through(a, b, u) * (u > 0 ? Share[from] : Share[to]) * Push.w / Cell();
    // The sea can fill a cell up to its own level but not pile water higher.
    if (a.sea && u > 0) q = min(q, 0.3 * max(a.level + Climb(u, a.pile) - b.level, 0)); if (b.sea && u < 0) q = max(q, -0.3 * max(b.level + Climb(u, b.pile) - a.level, 0));
    float carried = u > 0 ? a.foam : b.foam, drop = abs(a.bed - b.bed);
    if (drop > 0.4 && !a.sea && !b.sea) carried = max(carried, 0.65 * saturate(drop)); // falling onto a lower deck churns it up
    depth -= sign * q; foam -= sign * q * carried;
}

//! cs_5_0 DeckHeight
[numthreads(8, 8, 1)] void DeckHeight(uint3 id : SV_DispatchThreadID)
{
    int2 c = (int2)id.xy; Column a = ColumnAt(c); float4 s = State[c]; float2 wet = WetOld[c];
    if (a.sea) { Out[c] = float4(0, s.yz, 0); WetOut[c] = 0; return; }
    int2 r = c + int2(1, 0), f = c + int2(0, 1), l = c - int2(1, 0), b = c - int2(0, 1);
    float depth = s.x, foam = s.x * s.w;
    Move(a, ColumnAt(r), c, r, s.y, depth, foam, 1); Move(a, ColumnAt(f), c, f, s.z, depth, foam, 1);
    Move(ColumnAt(l), a, l, c, State[l].y, depth, foam, -1); Move(ColumnAt(b), a, b, c, State[b].z, depth, foam, -1);
    depth = Up.y < 0.25 ? 0 : clamp(depth, 0, DEEP); // deeper than that a deck is simply under the sea, and must not carry a tower of water when it comes up
    float white = depth > 1e-5 ? saturate(foam / depth) : 0, dt = Push.w;
    // Fast shallow water breaks up and stays white. Standing water clears.
    float2 v = 0.5 * (s.yz + float2(State[l].y, State[b].z)); float speed = length(v), froude = speed / sqrt(G * max(depth, 0.01));
    float bump = abs(State[r].x + State[l].x + State[f].x + State[b].x - 4 * s.x) / Cell();
    white += dt * (saturate((froude - 1.5) * 0.4) * saturate(speed * 0.15) * 0.30 + saturate(bump - 0.8) * 0.6); white *= exp(-dt * (speed < 0.7 ? 1.1 : 0.7));
    depth -= dt * (0.0006 + 0.006 * saturate(depth * 4)); // scuppers, gaps and drying
    if (depth < DRY * 0.5) depth = 0;
    Out[c] = float4(depth, s.yz, saturate(white));
    WetOut[c] = float2(depth > 0 ? 1 : wet.x * exp(-dt / 45), a.sea ? 0 : wet.y);
}

// What is drawn: the water level smoothed over a metre, tapering to nothing at its front and running level into walls.
// x: local height, y: depth, z: foam, w: how much of the surroundings is wet, 0 for nothing to draw
//! cs_5_0 DeckFace
[numthreads(8, 8, 1)] void DeckFace(uint3 id : SV_DispatchThreadID)
{
    int2 c = (int2)id.xy; float bed = BedAt(c); bool sea = bed <= EMPTY; float own = sea ? 0 : State[c].x;
    float near = own > DRY ? bed + own : 1e6;
    int2 q; if (own <= DRY) for (q.y = -2; q.y <= 2; q.y++) for (q.x = -2; q.x <= 2; q.x++) { float b = BedAt(c + q), d = b <= EMPTY ? 0 : State[c + q].x; if (d > DRY) near = min(near, b + d); }
    if (near > 1e5) { Out[c] = 0; return; }
    float level = 0, foam = 0, thick = 0, sum = 0, all = 0;
    for (q.y = -2; q.y <= 2; q.y++) for (q.x = -2; q.x <= 2; q.x++)
    {
        float k = exp(-dot(q, q) * 0.32), b = BedAt(c + q); if (b <= EMPTY) { all += k * 0.5; continue; }
        float4 s = State[c + q]; float y = b + s.x; if (b > near + 0.05) continue; // walls do not thin the water
        all += k; if (s.x <= DRY || abs(y - near) > 0.8) continue;
        level += k * y; foam += k * s.w; thick += k * s.x; sum += k;
    }
    if (sum <= 0) { Out[c] = 0; return; }
    level /= sum; foam /= sum; thick /= sum; float wet = saturate(sum / all), taper = smoothstep(0.05, 0.75, wet);
    float y = sea ? level - thick * (1 - taper) - 0.12 : bed >= level ? level - 0.02 : bed + (level - bed) * taper;
    if (!sea && bed < level - thick - 0.5) y = level - 0.25 - thick; // hangs over a step, the curtain takes over
    Out[c] = float4(y, sea ? thick * taper : max(y - bed, 0), foam, max(wet, 0.01));
}

// Until the ship has been seen from above, its blocks are the deck.
//! cs_5_0 BedFromBlocks
[numthreads(8, 8, 1)] void BedFromBlocks(uint3 id : SV_DispatchThreadID) { if (all((int2)id.xy < Size())) BedOut[id.xy] = Shape[id.xy / (uint)Map.w].x; }

// What stands higher than the hull's own blocks is a turret or its guns. Water passes there at deck level.
float SeenAt(int2 c)
{
    c = clamp(c, 0, Size() - 1); float d = Seen[c], block = Shape[c / (int)Map.w].x; if (block <= EMPTY) return EMPTY;
    if (d <= 0)
    {
        // Gaps beside slopes are real, but a block of which nothing at all shows is missing from the picture. Then the block itself has to do.
        int n = (int)Map.w; int2 corner = c / n * n; float any1 = 0;
        for (int i = 0; i < n * n; i++) any1 = max(any1, Seen[corner + int2(i % n, i / n)]);
        return any1 > 0 ? EMPTY : block;
    }
    float y = lerp(Region.z, Region.w, d); return y > block + 0.6 ? block : y;
}

//! cs_5_0 BedFromAbove
[numthreads(8, 8, 1)] void BedFromAbove(uint3 id : SV_DispatchThreadID)
{
    int2 c = (int2)id.xy; if (any(c >= Size())) return;
    float block = Shape[c / (int)Map.w].x, top = SeenAt(c); if (block <= EMPTY || top <= EMPTY) { BedOut[c] = EMPTY; return; }
    // Water runs under gun barrels, masts and yards: things that stand high above a deck but are narrow.
    int n = (int)(1.6 / Cell() + 0.5); float open = 1e6;
    for (int way = 0; way < 4; way++)
    {
        int2 s = way == 0 ? int2(1, 0) : way == 1 ? int2(0, 1) : way == 2 ? int2(1, 1) : int2(1, -1); float a = 1e6, b = 1e6;
        for (int i = 1; i <= n; i++) { float u = SeenAt(c + s * i), v = SeenAt(c - s * i); if (u > EMPTY) a = min(a, u); if (v > EMPTY) b = min(b, v); }
        float h = max(a, b); if (h < 1e5) open = min(open, h);
    }
    BedOut[c] = open < top - 1.4 ? open : top;
}
