// Everything you see: open sea, water on deck, curtains over the side, wet hull and spray.
#include "Common.hlsli"
#include "Waves.hlsli"
#include "Drops.hlsli"

Texture2D<float4> Scene : register(t0);
Texture2D<float> SceneDepth : register(t1);
Texture2D<float4> Around : register(t2);
Texture2D<float4> RippleA : register(t3), RippleB : register(t4);
Texture2D<float4> Move : register(t3);        // how the wind chop moves the surface, for vertices only
Texture2D<float4> Foam : register(t5);
Texture2D<float4> Sky : register(t6);
Texture2D<float4> Deck : register(t7), Face : register(t13);
Texture2D<float> Bed : register(t8);
Texture2D<float> Waves : register(t14);       // wave height at every vertex of the sea mesh
Texture2D<float2> Wet : register(t9);
StructuredBuffer<Drop> Drops : register(t10);
StructuredBuffer<uint> Alive : register(t11);
Texture2D<float4> SprayTex : register(t0);
StructuredBuffer<float4> Edges : register(t12); // local position of the lip, w: 0..3 for +x -x +z -z
// Tile is anisotropic, which needs screen derivatives: only for Sample. Wrap is for SampleLevel.
SamplerState Smooth : register(s0), Tile : register(s1), Sharp : register(s2), Wrap : register(s3);
#include "Caps.hlsli"
static const float PATCH_A = 61, PATCH_B = 7.9;

float3 SkyAt(float3 d, float level) { return Sky.SampleLevel(Wrap, float2(atan2(d.x, d.z) / (2 * PI) + 0.5, 0.5 - asin(clamp(d.y, -1, 1)) / PI), level).rgb; }
float3 ScenePoint(float2 pixel, float depth) { float4 q = mul(InvViewProj, float4(pixel * Screen.zw * float2(2, -2) + float2(-1, 1), depth, 1)); return q.xyz / q.w; }
float3 Encode(float3 c) { c = c / (1 + 0.18 * max(c - 0.7, 0)); return Sun.w > 0.5 ? pow(max(c, 0), 1 / 2.2) : c; }
float3 SceneAt(float2 pixel) { float3 c = Scene.Load(int3(pixel, 0)).rgb; return Sun.w > 0.5 ? pow(max(c, 0), 2.2) : c; }
float3 Fogged(float3 c, float3 p) { float d = distance(p, Eye.xyz); float k = d * abs(Fog.w); return lerp(Fog.rgb, c, exp(-(Fog.w < 0 ? k * k : k))); } // negative density: squared fog
float Dither(float2 p) { return frac(52.9829189 * frac(dot(p, float2(0.06711056, 0.00583715)))); }

// March the reflected ray through the picture we already have. Only near a hull, elsewhere there is only sky to hit.
float4 Mirrored(float3 p, float3 r, float2 pixel)
{
    float reach = 60, t = 0.45 + 0.08 * Dither(pixel), last = 0;
    for (int i = 0; i < 26 && t < reach; i++)
    {
        float4 c = mul(ViewProj, float4(p + r * t, 1)); if (c.w <= 0) break;
        float3 n = c.xyz / c.w; if (any(abs(n.xy) > 1)) break;
        float2 q = (n.xy * float2(0.5, -0.5) + 0.5) * Screen.xy; float z = SceneDepth.Load(int3(q, 0));
        if (z > n.z)
        {
            float behind = distance(ScenePoint(q, z), Eye.xyz); float gap = distance(p + r * t, Eye.xyz) - behind;
            float most = 1.2 + (t - last) * 1.5; if (gap < most)
            {
                float a = last, b = t; // tighten
                for (int k = 0; k < 4; k++) { float m = 0.5 * (a + b); float4 e = mul(ViewProj, float4(p + r * m, 1)); float2 h = (e.xy / e.w * float2(0.5, -0.5) + 0.5) * Screen.xy; if (SceneDepth.Load(int3(h, 0)) > e.z / e.w) { b = m; q = h; } else a = m; }
                float2 rim = saturate((1 - abs(n.xy)) * 8);
                return float4(SceneAt(q), rim.x * rim.y * saturate((reach - t) / 15) * saturate(2.2 - 2.2 * gap / most) * 0.85);
            }
        }
        last = t; t *= 1.22; t += 0.12;
    }
    return 0;
}

struct Surface { float3 p; float2 slope, lens; /* lens: the slope that bends what is seen through it */ float rough, foam, lift, depth, cover; float2 foamUv; };

// Foam. Fresh whitewater is thick and lumpy. As it ages it opens into a net of torn strands: density moves a threshold
// through the pattern, so foam comes apart instead of fading.
float2 Turn(float2 p, float c, float s) { return float2(p.x * c + p.y * s, p.y * c - p.x * s); }
float3 Foamed(float3 c, Surface w, float3 n, float3 v, float dist, float light)
{
    float far = saturate(dist / 260), close = 1 - saturate(dist / 60), d = saturate(w.foam * (0.70 + 0.62 * Foam.Sample(Tile, Turn(w.foamUv, 0.927, 0.375) / 43).g)), young = smoothstep(0.55, 1.05, d); // boiling water lets open patches through
    // Three sizes, each turned by another angle. Their repeats never line up, so no grid shows from above.
    float4 a = Foam.Sample(Tile, w.foamUv / 14.3), b = Foam.Sample(Tile, Turn(w.foamUv, 0.788, 0.616) / 5.3 + 0.37), e = Foam.Sample(Tile, Turn(w.foamUv, 0.407, -0.914) / 1.9 + 0.11);
    float net = a.r * 0.52 + b.r * 0.33 + lerp(0.075, e.r * 0.15, close), heap = a.a * 0.34 + b.a * 0.38 + lerp(0.15, e.a * 0.28, close), pattern = lerp(net, heap * 0.75 + net * 0.25, young);
    // Fitted to how the pattern is spread: a density of 0.3 covers about a sixth of the water, 0.5 a third, 0.7 a half and 1 nearly all.
    float cut = lerp(0.94, 0.43, pow(d, 0.95)), soft = lerp(0.09, 0.17, far), body = smoothstep(cut - soft * 0.4, cut + soft, pattern), thick = saturate((pattern - cut) * 2.6);
    // Relief: does the pattern rise or fall towards the sun? Heaps get a bright and a dark side.
    float2 toSun = normalize(Sun.xz + float2(1e-3, 0)) * 0.10; float4 a1 = Foam.Sample(Tile, (w.foamUv + toSun * 1.6) / 14.3), b1 = Foam.Sample(Tile, Turn(w.foamUv + toSun, 0.788, 0.616) / 5.3 + 0.37);
    float relief = lerp((a.r - a1.r) * 0.35 + (b.r - b1.r) * 0.35, (a.a - a1.a) * 1.3 + (b.a - b1.a) * 1.1, 0.25 + 0.75 * young) * (1 - far);
    // Light sinks into foam and comes out all round, so shadows are soft and the hollows blue rather than black.
    float sun = saturate(dot(n, Sun.xyz) * 0.80 + 0.10 + relief * 1.3), open = lerp(0.45 + 0.55 * thick, saturate((heap - 0.38) * 2.4 + relief * 0.8), 0.25 + 0.6 * young);
    float3 lit = Ambient.rgb * lerp(float3(0.36, 0.52, 0.56), float3(0.86, 0.90, 0.89), open) + SunLight.rgb * float3(0.96, 0.97, 0.94) * sun * (0.40 + 0.60 * open);
    float film = 0.22 * d * (1 - body); // small bubbles between the strands
    return lerp(c, lit, saturate(body * lerp(0.46 + 0.46 * thick, 0.94, young) + film));
}

float3 Shade(Surface w, float2 pixel, float sceneZ)
{
    float3 v = Eye.xyz - w.p; float dist = length(v); v /= dist;
    float3 n = normalize(float3(-w.slope.x, 1, -w.slope.y)); float facing = dot(n, v);
    // Ripples that would face away are hidden behind others. Turn them back gradually: a hard limit shows as an edge.
    float nv = 0.5 * (facing + sqrt(facing * facing + 0.02)); n = normalize(n + v * (nv - facing)); nv = min(nv, 1);

    // Below the surface: the scene, bent and swallowed by the water in between.
    float3 behind = ScenePoint(pixel, sceneZ); float through = min(distance(behind, w.p), 400);
    float2 bend = -w.lens * Screen.y * 0.16 * saturate(through * 0.5) / max(dist * 0.12, 1); float2 q = clamp(pixel + float2(dot(bend, normalize(float2(-v.z, v.x) + 1e-5)), bend.x * v.x + bend.y * v.z), 0, Screen.xy - 1);
    float bentZ = SceneDepth.Load(int3(q, 0)); float3 bent = ScenePoint(q, bentZ);
    if (distance(bent, Eye.xyz) > dist + 0.05) through = min(distance(bent, w.p), 400); else q = pixel;
    // Water on deck ends at the deck. Where a deep part of it shows no ship behind it, there is sea behind it, not the bare sky or sea floor.
    through = lerp(min(through, w.depth), through, saturate((through - w.depth) / 3 - 1) * saturate(w.depth - 1.5));
    float3 kept = exp(-float3(0.46, 0.13, 0.09) * through * (1 + 0.3 * Wave.x) * 6 / Body.w); // waves stir the water up
    float light = dot(SunLight.rgb, 0.333) * saturate(Sun.y * 1.4 + 0.1);
    float3 day = Ambient.rgb + SunLight.rgb * saturate(Sun.y) * 0.55;
    // Facets turned to the eye let you look deeper, so every ripple also shows in the colour of the water.
    float3 below = SceneAt(q) * kept + Body.rgb * day * (1 - kept) * (0.50 + 0.85 * nv);
    // Light coming through the thin top of a wave towards the eye.
    // It is brightest where the wave is thin and its face stands up to the eye.
    float against = saturate(dot(-v, normalize(float3(Sun.x, 0.12, Sun.z)))), face = saturate(dot(n.xz, v.xz) * 1.6 + 0.25), edge = saturate(w.lift); edge = edge * edge * (0.35 + 0.65 * against * against) * (0.15 + 0.85 * face * face) * 0.75;
    below += Body.rgb * float3(2.0, 1.55, 1.05) * (SunLight.rgb * 1.5 + Ambient.rgb * 0.35) * edge * (1 - kept.g) + float3(0.001, 0.036, 0.034) * day * edge;
    below = lerp(below, dot(below, float3(0.3, 0.5, 0.2)) + float3(0.02, 0.05, 0.05) * day, 0.45 * (1 - kept.r) * saturate(1.5 - w.depth / 3)); // only shallow water is milky, a wave over the deck looks like the sea
    // Air driven into the water glows pale under the foam.
    below = lerp(below, float3(0.20, 0.42, 0.44) * day, saturate(w.foam * 0.5 - 0.12) * (1 - kept.r));

    float sigma = sqrt(w.rough), f = 0.02 + 0.98 * pow(1 - nv, 5 * exp(-2.69 * sigma)) / (1 + 22.7 * pow(sigma, 1.5));
    float3 r = reflect(-v, n); float down = saturate(-r.y * 3.5); r.y = 0.5 * (r.y + sqrt(r.y * r.y + 0.04)) + 0.06 + 0.5 * sigma; r = normalize(r); // of the ripples in a pixel, the ones that lean to the eye show most, and they mirror the higher sky
    float3 above = SkyAt(r, clamp(1.2 + 6 * sigma, 0, 5)); above = lerp(above, Body.rgb * day + above * 0.3, down); // aimed down, it meets the next wave
    float3 toHull = Hull.xyz - w.p; float ahead = dot(toHull, r), miss = dot(toHull, toHull) - ahead * ahead; // does the ray pass near the ship at all?
    if (f > 0.03 && dot(toHull, toHull) < Hull.w * Hull.w && miss < Hull.w * Hull.w * 0.36) { float3 broad = reflect(-v, normalize(float3(-w.lens.x * 0.4, 1, -w.lens.y * 0.4))); /* every ripple on its own would only give specks */ float4 m = Mirrored(w.p, normalize(float3(broad.x, max(broad.y, 0.02), broad.z)), pixel); above = lerp(above, m.rgb, m.a); }

    float3 h = normalize(v + Sun.xyz); float a2 = 0.0006 + 1.6 * w.rough, nh = saturate(dot(n, h)), dd = nh * nh * (a2 - 1) + 1;
    float glint = a2 / (PI * dd * dd) * (0.02 + 0.98 * pow(1 - saturate(dot(v, h)), 5)) / max(4 * nv * 0.7 + 0.3, 0.2) * saturate(Sun.y * 8);
    float3 c = lerp(below, above, f) + SunLight.rgb * min(glint, 12);

    if (w.foam > 0.01) c = Foamed(c, w, n, v, dist, light);
    return c;
}

// ---- open sea ----

struct SeaV { float4 clip : SV_Position; float3 p : P; float4 s : S; /* slope and height of the game's wave, height of the ship's */ float3 u : U; /* where this water is at rest, strength of the wind chop */ };
static const int SIDE = 128, ROW = SIDE + 3;
static const float FINEST = 0.3;
// Short waves are steeper on top of long ones and weaker in the troughs. Gusts leave patches of rougher and calmer water.
float Chop(float2 xz, float raw) { return (0.55 + 0.9 * Foam.SampleLevel(Wrap, xz / 410 + Eye.w * 0.004, 3).g) * (0.62 + 0.76 * saturate(0.5 + raw / (2.4 * max(Wave.x, 0.2)))); }
// 0 under the leading ship, so that the sea meets its hull where the game says it does. 1 a few metres away.
float Free(float2 xz) { float2 d = xz - Hull.xz, o = abs(float2(d.x * Berth.y - d.y * Berth.x, dot(d, Berth.xy))) - Berth.zw; return Berth.w <= 0 ? 1 : saturate(max(o.x, o.y) / 5); }
// Nested square grids around the camera, each twice as coarse as the one inside it.
float2 MeshCentre(float cell) { return floor(Eye.xz / (2 * cell)) * 2 * cell; }

RWTexture2D<float> WavesOut : register(u0);
//! cs_5_0 SeaWaves
[numthreads(8, 8, 1)] void SeaWaves(uint3 id : SV_DispatchThreadID)
{
    int level = (int)id.y / ROW; int2 g = int2(id.x, (int)id.y % ROW) - 1 - SIDE / 2; if ((int)id.x >= ROW || level > 0 && all(abs(g) < SIDE / 4 - 6)) return; // the finer grid covers the middle

    float cell = FINEST * (1u << level); WavesOut[id.xy] = WaveRaw(MeshCentre(cell) + g * cell, Wave.w);
}

// Parts of a hull that the sea does not reach: one bit per layer of blocks, from the lowest one up. Then a second bit for
// each: in a dry part it means a roof overhead, elsewhere water with walls around it, as in a flooded hull. See Enclosure.cs.
struct HullAt { float4 right, up, ahead, map, size; /* z of the first: 1 while the eye is in a room */ };
cbuffer Hulls : register(b3) { HullAt Ship[4]; };
Texture2D<uint4> Inside : register(t16), Inside1 : register(t17), Inside2 : register(t18), Inside3 : register(t19);
bool Layer(uint2 bits, float height) { int k = (int)floor(height); return k >= 0 && k < 64 && ((k < 32 ? bits.x >> k : bits.y >> (k - 32)) & 1); }
bool Holds(Texture2D<uint4> inside, HullAt s, float3 p, int part)
{
    p -= float3(s.right.w, s.up.w, s.ahead.w); float2 m = floor((float2(dot(p, s.right.xyz), dot(p, s.ahead.xyz)) - s.map.xy) / max(s.map.z, 0.01) + 0.5);
    [branch] if (any(m < 0) || any(m >= s.size.xy)) return false; uint4 b = inside.Load(int3(m, 0)); return Layer(part == 0 ? b.xy : part == 1 ? b.xy & b.zw : b.zw & ~b.xy, dot(p, s.up.xyz) - s.map.w); // dry, dry and roofed, walled water
}
bool Held(float3 p, int part) { return Holds(Inside, Ship[0], p, part) || Holds(Inside1, Ship[1], p, part) || Holds(Inside2, Ship[2], p, part) || Holds(Inside3, Ship[3], p, part); }
// Foam that the hull's own walls stir up belongs outside. Water that has run into the hull lies dark and nearly still. The edge is ragged.
float Settled(float foam, float3 p) { float2 j = (Foam.SampleLevel(Tile, p.xz / 9, 1).gb - 0.5) * 2; [branch] if (foam > 0.02 && Held(p + float3(j.x, 0, j.y), 2)) foam *= 0.1; return foam; }

//! vs_5_0 SeaVertex
SeaV SeaVertex(uint id : SV_VertexID, uint row : SV_InstanceID)
{
    // Odd vertices slide onto the coarser grid towards the rim, so levels meet without cracks or popping.
    int level = (int)row / SIDE; int2 g = int2(id >> 1, (int)row % SIDE + (int)(id & 1)) - SIDE / 2; float cell = FINEST * (1u << level);
    float2 centre = MeshCentre(cell), p = centre + g * cell; float2 away = abs(p - Eye.xz) / (SIDE / 2 * cell);
    float slide = saturate((max(away.x, away.y) - 0.72) / 0.22); int2 odd = g & 1; p -= odd * slide * cell;
    SeaV o; float2 inner = floor(Eye.xz / cell) * cell;
    if (level > 0 && all(abs(p - inner) < SIDE / 4 * cell - cell * 0.25)) { o.clip = asfloat(0x7fc00000); o.p = 0; o.s = 0; o.u = 0; return o; }
    int2 a = g + SIDE / 2 + 1 + int2(0, level * ROW), b = a - odd; float3 A = float3(Waves[a], Waves[a + int2(1, 0)] - Waves[a - int2(1, 0)], Waves[a + int2(0, 1)] - Waves[a - int2(0, 1)]);
    if (slide > 0 && any(odd)) A = lerp(A, float3(Waves[b], Waves[b + int2(1, 0)] - Waves[b - int2(1, 0)], Waves[b + int2(0, 1)] - Waves[b - int2(0, 1)]), slide);
    float fade = WaveFade(p), grid = GridFade(p); float4 near = grid > 0 ? Around.SampleLevel(Wrap, GridUv(p), 0) * grid : 0; float ship = near.x, chop = Chop(p, A.x), open = Free(p), wide = log2(cell * (1 + slide));
    float3 move = Move.SampleLevel(Wrap, p / PATCH_A, max(wide + 2.1, 0)).xyz * chop * open; // each grid shows only waves that it can carry
    // Whitewater stands up from the surface in heaps.
    float white = saturate(near.w * 1.6 - 0.7); if (white > 0 && level < 5 && !Held(float3(p.x, SeaLevelAt(p) + A.x * fade + ship, p.y), 2)) move.y += white * open * 0.55 * (Foam.SampleLevel(Wrap, p / 14.3, max(wide + 5.6, 0)).a - 0.35);
    o.u = float3(p, chop); o.p = float3(p.x, SeaLevelAt(p) + A.x * fade + ship, p.y) + move; o.s = float4(A.yz * fade / (2 * cell), A.x, ship); o.clip = mul(ViewProj, float4(o.p, 1));
    return o;
}


//! ps_5_0 SeaPixel
float4 SeaPixel(SeaV i) : SV_Target
{
    if (Held(i.p + normalize(Eye.xyz - i.p) * 0.05, 0)) discard; // dry inside. Right at a wall, the side of the eye counts
    float3 dry = mul((float3x3)DryTurn, i.p - DryPos.xyz); if (all(abs(dry) < DrySize.xyz)) discard;
    float2 xz = i.u.xy; float dist = distance(i.p, Eye.xyz), chop = i.u.z;
    float4 a = RippleA.Sample(Tile, xz / PATCH_A), b = RippleB.Sample(Tile, xz / PATCH_B), a2 = RippleA.Sample(Tile, xz.yx / 173 + 0.31), b2 = RippleB.Sample(Tile, Turn(xz, 0.6, 0.8) / 2.7);
    Surface w; w.p = i.p; float grid = GridFade(xz); float4 near = grid > 0 ? Around.Sample(Tile, GridUv(xz)) * grid : 0;
    w.slope = i.s.xy + near.yz + chop * (a.xy + b.xy * 0.85 + Turn(b2.xy, 0.6, -0.8) * 0.45) + a2.yx * 0.45;
    w.lens = i.s.xy + near.yz + chop * a.xy * 0.8; // the finest ripples would only grind what lies below into dots
    w.rough = max(chop * chop * (a.z - dot(a.xy, a.xy) + 0.72 * (b.z - dot(b.xy, b.xy)) + 0.2 * (b2.z - dot(b2.xy, b2.xy))) + 0.2 * (a2.z - dot(a2.xy, a2.xy)), 0) + 0.0005;
    float amp = max(Wave.x, 0.2); w.lift = saturate(i.s.z / (amp * 1.3)) * saturate(amp * 0.6) + saturate(i.s.w * 0.5) * 0.6; w.depth = 400; w.cover = 1;
    // Large waves break down their front, small ones where the wind chop folds. The wind draws old foam out in streaks.
    float front = saturate(0.5 - dot(i.s.xy, WindWay()) * 1.6), streak = SeaPlane.w * 0.16 * saturate((Foam.Sample(Tile, AlongWind(xz) * float2(0.4, 1) / 41).g - 0.5) * 3);
    float2 caps = Whitecaps(i.s.z, length(i.s.xy), xz); float whole = Steep(), cap = max(caps.x * (0.55 + 0.6 * front), caps.y * (0.36 - 0.14 * front) * (0.45 + 0.55 * whole));
    float small = a.w * chop * chop * saturate(Wave.x * 0.4) * 0.62 * (1 + 3 * caps.y * (1 - whole));
    w.foam = saturate(max(near.w, max(cap, streak)) + near.w * 0.3 * cap + small * (1 - 0.5 * near.w)); w.foamUv = xz;
    float z = SceneDepth.Load(int3(i.clip.xy, 0));
    // Surf where something solid comes up to the surface: beaches, rocks and the ship's side.
    float above = z > 0 ? i.p.y - ScenePoint(i.clip.xy, z).y : 99; w.foam = max(w.foam, 0.62 * saturate(1 - above / (0.5 + 0.35 * Wave.x)) * saturate(dist < 400 ? 1 : 2 - dist / 400));
    w.foam = Settled(w.foam, i.p);
    return float4(Encode(Fogged(Shade(w, i.clip.xy, z), i.p)), 1);
}

// ---- water on deck ----

struct DeckV { float4 clip : SV_Position; float3 p : P; float3 local : L; float4 s : S; /* depth, flow, foam */ float3 n : N; float sunk : D; /* 1 where the deck is under the sea */ };

float4 FaceAt(int2 c, float4 instead) { if (any(c < 0) || any(c >= (int2)Cells.zw)) return instead; float4 f = Face[c]; return f.w > 0 ? f : instead; }

//! vs_5_0 DeckVertex
DeckV DeckVertex(uint id : SV_VertexID, uint row : SV_InstanceID)
{
    int2 c = int2(id >> 1, row + (id & 1)); DeckV o; float4 f = Face[c]; float cell = Map.z / Map.w;
    if (f.w <= 0) { o.clip = asfloat(0x7fc00000); o.p = o.local = o.n = 0; o.s = 0; o.sunk = 0; return o; }
    float4 s = Deck[c], l = Deck[max(c - int2(1, 0), 0)], b = Deck[max(c - int2(0, 1), 0)]; float2 xz = Map.xy + (c + 0.5) * cell - Map.z * 0.5;
    float2 slope = float2(FaceAt(c + int2(1, 0), f).x - FaceAt(c - int2(1, 0), f).x, FaceAt(c + int2(0, 1), f).x - FaceAt(c - int2(0, 1), f).x) / (2 * cell);
    o.s = float4(f.y, 0.5 * (s.yz + float2(l.y, b.z)), f.z); o.n = Up.xyz - Right.xyz * slope.x - Ahead.xyz * slope.y;
    o.local = float3(xz.x, f.x + 0.015, xz.y); o.p = ToWorld(o.local); o.clip = mul(ViewProj, float4(o.p, 1));
    float above = o.p.y - WaveHeight(o.p.xz) - Around.SampleLevel(Wrap, GridUv(o.p.xz), 0).x * GridFade(o.p.xz);
    if (above < -0.6) { o.clip = asfloat(0x7fc00000); o.sunk = 1; return o; } // under the sea there is only sea
    o.sunk = f.y < 0.3 ? 0 : saturate(1.2 - above * lerp(2.5, 0.8, saturate(f.y - 0.5)));
    return o;
}

//! ps_5_0 DeckPixel
float4 DeckPixel(DeckV i) : SV_Target
{
    float cover = smoothstep(0.0008, 0.014, i.s.x); if (cover <= 0.01) discard; float3 n = normalize(i.n);
    Surface w; w.p = i.p; w.slope = -n.xz / max(n.y, 0.35); w.slope = clamp(w.slope, -1.6, 1.6);
    // Carry the ripples along with the flow. Two offset phases hide the reset.
    float2 v = i.s.yz, uv = i.local.xz; float t = Eye.w * 0.9, p0 = frac(t), p1 = frac(t + 0.5), mixing = abs(2 * p0 - 1); float speed = length(v);
    float2 u0 = uv - v * (p0 - 0.5) / 0.9, u1 = uv - v * (p1 - 0.5) / 0.9 + 3.7;
    float4 r0 = RippleB.Sample(Tile, u0 / 4.3), r1 = RippleB.Sample(Tile, u1 / 4.3), q0 = RippleA.Sample(Tile, u0 / 19), q1 = RippleA.Sample(Tile, u1 / 19);
    float2 rip = lerp(r0.xy, r1.xy, mixing) + lerp(q0.xy, q1.xy, mixing) * 0.8; float live = saturate(0.25 + speed * 0.3) * saturate(i.s.x * 14 + 0.15);
    w.slope += (Right.xz * rip.x + Ahead.xz * rip.y) * live * 1.3; w.lens = w.slope;
    w.rough = 0.001 + 0.5 * max(lerp(r0.z, r1.z, mixing) - dot(rip, rip), 0) * live; w.foam = max(i.s.w, 0.6 * saturate(speed * 0.12 - 0.3) * saturate(1.3 - i.s.x)) * saturate(i.s.x * 40); w.lift = 0; w.depth = max(i.s.x * 2.2, 0.01) / max(1 - i.sunk, 0.005); w.cover = cover; // the thin edge of a wave that rushes over the deck is white, a sunk deck looks like the sea around it
    w.foam = Settled(w.foam, i.p); w.foamUv = (mixing < 0.5 ? u0 : u1) * 1.6;
    float z = SceneDepth.Load(int3(i.clip.xy, 0)); float3 c = Fogged(Shade(w, i.clip.xy, z), i.p);
    return float4(Encode(lerp(SceneAt(i.clip.xy), c, cover)), 1);
}

// ---- water pouring over the side ----

struct FallV { float4 clip : SV_Position; float3 p : P; float4 s : S; /* along, fallen metres, flow, part of the fall */ float2 t : T; };

//! vs_5_0 FallVertex
FallV FallVertex(uint id : SV_VertexID, uint edge : SV_InstanceID)
{
    FallV o; float4 e = Edges[edge]; int way = (int)e.w; float2 dir = way == 0 ? float2(1, 0) : way == 1 ? float2(-1, 0) : way == 2 ? float2(0, 1) : float2(0, -1), side = float2(-dir.y, dir.x);
    float k = (id & 1) - 0.5, step = (id >> 1) / 9.0; float2 xz = e.xz + side * k * Map.z; float cell = Map.z / Map.w;
    float2 at = (xz - dir * cell * 0.6 - side * k * cell * 0.5 - Map.xy + Map.z * 0.5) / cell / Cells.zw;
    float4 s = Deck.SampleLevel(Smooth, at, 0); float speed = max(dot(s.yz, dir), 0), flow = speed * s.x; int2 c = (int2)(at * Cells.zw); float bed = Bed[c];
    if (bed <= EMPTY) { c -= (int2)dir * 2; bed = Bed[c]; } if (bed <= EMPTY) bed = e.y; s.x = min(s.x, 1.2);
    float3 lip = ToWorld(float3(xz.x, bed + s.x * 0.7, xz.y)); float sea = WaveHeight(lip.xz) + Around.SampleLevel(Wrap, GridUv(lip.xz), 0).x * GridFade(lip.xz), drop = min(lip.y - sea, 14);
    float2 out1 = at * Cells.zw + dir * 3; float below = all(out1 >= 0) && all(out1 < Cells.zw) ? Bed[(int2)out1] : EMPTY; if (below > EMPTY) drop = min(drop, (bed - below) * Up.y); // lands on the deck below
    if (ToWorld(float3(xz.x, bed, xz.y)).y < sea + 0.15) drop = 0; // awash: nothing to fall from
    if (flow < 0.004 || drop < 0.25) { o.clip = asfloat(0x7fc00000); o.p = 0; o.s = 0; o.t = 0; return o; }
    float time = sqrt(2 * drop / G), t = time * step; float3 outward = Right.xyz * dir.x + Ahead.xyz * dir.y;
    o.p = lip + outward * (0.03 + min(speed, 5) * t) - float3(0, 0.5 * G * t * t, 0);
    o.s = float4(dot(e.xz, side) + k * Map.z, 0.5 * G * t * t, flow, step); o.t = float2(t, k); o.clip = mul(ViewProj, float4(o.p, 1));
    return o;
}

// The game lays its sky over the picture after the sea, over everything that has nothing solid behind it, and falling water
// leaves no trace in the depth. So it is drawn in two parts: in front of solid things with the sea, against the sky after the sky.
// Clouds of spray are flat and wide, and those right outside poke through the side of the ship. An eye in a roofed room sees
// none of them in front of the walls of a room, only through windows.
void Only(bool sky, float2 pixel)
{
    float z = SceneDepth.Load(int3(pixel, 0)); if (z <= 0 != sky) discard;
    [branch] if (Ship[0].size.z > 0 && !sky) { float3 p = ScenePoint(pixel, z); if (Held(p + normalize(Eye.xyz - p) * 0.3, 1)) discard; }
}

float4 FallAt(FallV i)
{
    // Texture moves at the speed of the falling water, so follow release time instead of height.
    float born = Eye.w - i.t.x; float a = Foam.Sample(Tile, float2(i.s.x * 0.31, born * 0.55)).r, b = Foam.Sample(Tile, float2(i.s.x * 0.93 + 0.4, born * 1.3 + i.s.y * 0.05)).r;
    float body = saturate(i.s.z * 5), torn = 0.66 - 0.42 * body + 0.42 * i.s.w, alpha = smoothstep(torn - 0.12, torn + 0.25, a * 0.62 + b * 0.45) * saturate(i.s.z * 40);
    alpha *= lerp(0.40, 0.72, saturate(i.s.w * 2)) * (1 - 0.4 * i.s.w) * saturate((0.5 - abs(i.t.y)) * 9 + 0.15); // soft sides, as neighbours fall differently
    if (alpha < 0.01) discard;
    float3 day = Ambient.rgb + SunLight.rgb * (0.30 + 0.25 * saturate(Sun.y)); float3 c = lerp(Body.rgb * 1.4 + 0.18, float3(0.86, 0.91, 0.94), saturate(0.25 + i.s.w * 1.2 + a * 0.4)) * day;
    return float4(Encode(Fogged(c, i.p)) * alpha, alpha);
}
// Seen from under water, spray lies behind the surface. The game draws that nearly clear where a ship is behind it, so the
// water in between has to take the light away here, or the spray would shine as if it hung in front of the surface.
float4 Sunk(float4 c, float2 pixel)
{
    [branch] if (SunLight.w <= 0) return c;
    float way = SunLight.w / max(normalize(ScenePoint(pixel, 0.5) - Eye.xyz).y, 0.12); float3 left = exp(-float3(0.46, 0.13, 0.09) * way * (1 + 0.3 * Wave.x) * 6 / Body.w);
    if (Sun.w > 0.5) left = pow(left, 1 / 2.2); return c * float4(left, left.b);
}
//! ps_5_0 FallPixel
float4 FallPixel(FallV i) : SV_Target { Only(false, i.clip.xy); return Sunk(FallAt(i), i.clip.xy); }
//! ps_5_0 FallPixelSky
float4 FallPixelSky(FallV i) : SV_Target { Only(true, i.clip.xy); return Sunk(FallAt(i), i.clip.xy); }

// ---- wet ship ----

struct BoxV { float4 clip : SV_Position; };
//! vs_5_0 WetVertex
BoxV WetVertex(uint id : SV_VertexID)
{
    static const uint c[36] = { 0,1,2,2,1,3, 4,6,5,5,6,7, 0,4,1,1,4,5, 2,3,6,6,3,7, 0,2,4,4,2,6, 1,5,3,3,5,7 }; uint k = c[id];
    float3 low = float3(Map.x - 1, Extent.x - 1, Map.y - 1), high = float3(Map.xy + Cells.xy * Map.z, Extent.y + 1).xzy; BoxV o;
    o.clip = mul(ViewProj, float4(ToWorld(lerp(low, high, float3(k & 1, k >> 1 & 1, k >> 2 & 1))), 1)); return o;
}

// The slope of what the picture shows. At an edge the neighbour on the same surface counts: taken across the edge, the
// slope is nonsense, and every corner of the hull got a row of bright dots.
float3 NormalAt(int2 q, float z, float3 p)
{
    float l = SceneDepth.Load(int3(q - int2(1, 0), 0)), r = SceneDepth.Load(int3(q + int2(1, 0), 0)), t = SceneDepth.Load(int3(q - int2(0, 1), 0)), b = SceneDepth.Load(int3(q + int2(0, 1), 0));
    float3 x = abs(r - z) < abs(l - z) ? ScenePoint(q + float2(1.5, 0.5), r) - p : p - ScenePoint(q + float2(-0.5, 0.5), l), y = abs(b - z) < abs(t - z) ? ScenePoint(q + float2(0.5, 1.5), b) - p : p - ScenePoint(q + float2(0.5, -0.5), t);
    float3 n = cross(x, y); float size = dot(n, n); n = size > 0 ? n / sqrt(size) : Up.xyz; return dot(n, Eye.xyz - p) < 0 ? -n : n;
}

// 0 out in the open, 1 in a hold, 2 under a roof
int Room(float3 l) { uint4 b = Inside.Load(int3(floor((l.xz - Map.xy) / Map.z + 0.5), 0)); float h = l.y - Region.z; return !Layer(b.xy, h) ? 0 : Layer(b.zw, h) ? 2 : 1; }

//! ps_5_0 WetPixel
float4 WetPixel(BoxV i) : SV_Target
{
    float z = SceneDepth.Load(int3(i.clip.xy, 0)); if (z <= 0) discard;
    float3 p = ScenePoint(i.clip.xy, z), l = ToLocal(p); float2 m = (l.xz - Map.xy + Map.z * 0.5) / Map.z;
    if (any(m < 0) || any(m >= Cells.xy)) discard;
    float sea = WaveHeight(p.xz) + Around.SampleLevel(Wrap, GridUv(p.xz), 0).x * GridFade(p.xz);
    // Sides stay wet above the waterline. Upwards they dry slowly, in streaks where water still runs down.
    float along = dot(l.xz, 1), streak = Foam.SampleLevel(Wrap, float2(along * 0.31, l.y * 0.03 + Eye.w * 0.01), 1).g, broad = Foam.SampleLevel(Wrap, float2(along * 0.045, l.y * 0.015), 2).g;
    float high = 0.9 + 0.5 * Wave.x, band = saturate((sea + 0.3 + high * (0.5 + broad) - p.y) / high); band = band * band * (3 - 2 * band) * saturate(0.55 + 0.6 * streak + 0.5 * band);
    float bed = Bed.Load(int3(m * Map.w, 0)); float deck = Wet.SampleLevel(Smooth, m / Cells.xy, 0).x * saturate(2 - abs(l.y - bed) * 1.6); if (max(deck, band) < 0.02) discard;
    float3 n = NormalAt((int2)i.clip.xy, z, p);
    // The sea wets only what it can touch. What lies in front of a wall inside the ship is air, however far below the waves.
    // Asked twice: straight out from the surface, which finds the room behind a slope, and towards the eye, which holds in corners.
    int room = max(Room(l + ToLocal(CraftPos() + n) * 0.55), Room(l + ToLocal(CraftPos() + normalize(Eye.xyz - p)) * 0.3)); if (room > 0) band = 0; if (room > 1) deck = 0; if (max(deck, band) < 0.02) discard;
    // Water on the deck does not wet the walls under it, hence the 2.
    float flat = saturate(dot(n, Up.xyz) * 2 - 0.7); deck *= saturate(dot(n, Up.xyz) * 2 + 0.6);
    // A deck dries in patches. What is left in the hollows lies there as a film and mirrors the sky.
    float cloud = Foam.SampleLevel(Wrap, l.xz / 9, 1).g, wet = max(saturate(deck * 1.7 - (1 - deck) * cloud * 1.2), band); wet = max(wet, saturate(band * 1.7) * flat); if (wet < 0.02) discard;
    float dry = saturate((p.y - sea) * 4 + 1); // no film of water, and no shine, on what is under water anyway
    float film = dry * flat * smoothstep(0.40, 0.62, cloud + 0.35 * wet - 0.25) * wet; n = normalize(lerp(n, Up.xyz, film * 0.8) + (RippleB.SampleLevel(Wrap, l.xz / 3, 1).x * Right.xyz + RippleB.SampleLevel(Wrap, l.xz / 3, 1).y * Ahead.xyz) * 0.25 * film);
    float3 v = normalize(Eye.xyz - p), r = reflect(-v, n); float f = 0.02 + lerp(0.05 * streak, 0.98, film) * pow(1 - saturate(dot(n, v)), 5); r.y = abs(r.y); // wet steel is rough and never a mirror, not even from the side: only a film of water is
    float3 h = normalize(v + Sun.xyz); float nh = saturate(dot(n, h)), shine = pow(nh, 60) * 0.25 + film * pow(nh, 500) * 3;
    float3 c = SceneAt(i.clip.xy); float grey = dot(c, float3(0.3, 0.5, 0.2)); c = max(lerp(grey, c, 1 + 0.35 * wet), 0) * lerp(1, 0.50, wet); // wet things are darker and richer in colour
    c += (SkyAt(r, film > 0.5 ? 1.5 : 3.5) * f * lerp(0.45, 1, film) + SunLight.rgb * shine) * wet * dry;
    return float4(Encode(c), 1);
}

// ---- spray ----
// Clouds of spray ("veils") are drawn at half size. Their optical depth adds up in any order, together with the light
// that reaches them, and one pass over the picture turns that into colour. Single droplets are drawn sharp on top.

struct VeilV { float4 clip : SV_Position; float2 uv : UV; float2 lean : N; /* towards the sun, in the sprite */ float4 light : C; /* sun, sky, weight, depth */ float4 s : S; /* age, kind, view distance, size */ };

float2 Corner(uint id) { return float2(id == 1 || id == 2 || id == 4 ? 1 : -1, id == 2 || id == 4 || id == 5 ? 1 : -1); }
// More light passes on through spray than comes back, so it blazes when the sun stands behind it.
float Through(float3 view) { float c = dot(view, Sun.xyz), g = 0.62; return 0.62 + 0.42 * (1 - g * g) / pow(1 + g * g - 2 * g * c, 1.5) * 0.5; }

//! vs_5_0 VeilVertex
VeilV VeilVertex(uint id : SV_VertexID, uint n : SV_InstanceID)
{
    Drop d = Drops[Alive[n]]; d.p += d.v * GridOld.z; /* time since the last step */ if (Ship[0].size.z > 0 && Held(d.p, 1)) { VeilV none = (VeilV)0; none.clip = asfloat(0x7fc00000); return none; } /* it went through the side, and fades in there */ uint kind = Kind(d), rnd = d.kind >> 8; float2 c = Corner(id);
    float age = saturate(d.age / d.life), size = VeilSize(d), spin = (rnd & 255) / 40.7 + (kind == 1 ? d.age * ((rnd & 1) ? 0.25 : -0.25) : 0);
    float3 view = d.p - Eye.xyz; float dist = length(view); view /= dist;
    // Torn water is drawn out along its motion as the eye sees it.
    float3 fly = d.v - view * dot(d.v, view), a = normalize(cross(view, float3(0, 1, 0.001))), b = cross(a, view), up, right; float speed = length(fly);
    bool blown = (d.kind & 255) == 4; // off a wave top: thin threads drawn out by the wind, never a cloud
    if (!blown && kind == 1 && speed < 2.5 || speed < 1) { right = a * cos(spin) + b * sin(spin); up = b * cos(spin) - a * sin(spin); } else { up = fly / speed; right = normalize(cross(view, up)) * ((rnd & 2) ? 1 : -1); }
    float longer = blown ? 1.2 + min(speed * 0.07, 0.9) : 1 + min(speed * (kind == 1 ? 0.12 * saturate(speed - 2.5) : 0.09), kind == 1 ? 1.8 : 1.5); float3 p = d.p + right * c.x * size * 0.5 + up * c.y * size * 0.5 * longer; VeilV o; o.clip = mul(ViewProj, float4(p, 1));
    uint tile = kind == 1 ? 12 + (rnd >> 8 & 3) : rnd >> 8 & 7; if (kind == 0 && (rnd >> 12 & 7) < 3) tile = 8 + (tile & 3); o.uv = (float2(tile & 3, tile >> 2) + (c * 0.5 + 0.5) * 0.98 + 0.01) / 4;
    o.lean = float2(dot(right, Sun.xyz), dot(up, Sun.xyz)); float2 lit = float2(d.light & 0xffff, d.light >> 16) / 65535.0; float own = kind == 1 ? 0.85 + 0.15 * ((rnd >> 14 & 63) / 63.0) : 0.50 + 0.55 * ((rnd >> 14 & 63) / 63.0), haze = exp(-pow(dist * abs(Fog.w), Fog.w < 0 ? 2 : 1));
    float near = clamp(pow((Berth.w > 0 ? max(distance(Hull.xyz, Eye.xyz) - Berth.z, 12) : 40) / max(dist, 1), 16), 2e-3, 1e3); // what is in front decides the colour, or a hundred layers average to grey
    o.light = float4(lit.x * Through(view) * haze * own, lerp(1.1, lit.y * own, haze), near, VeilDepth(d) * (kind == 1 ? saturate((dist - 2) / 16) : saturate((dist - 0.8) / (0.5 + size * 0.5)))); o.s = float4(age, blown ? 2 : kind, dist, size);
    if (o.light.w < 0.004) o.clip = asfloat(0x7fc00000); return o;
}

//! ps_5_0 VeilPixel
float4 VeilPixel(VeilV i) : SV_Target
{
    float z = SceneDepth.Load(int3(min(i.clip.xy * 2, Screen.xy - 1), 0)), gap = distance(ScenePoint(i.clip.xy * 2, z), Eye.xyz) - i.s.z; if (gap <= 0) discard;
    float2 shift = i.lean / 4 * 0.055; float4 t = SprayTex.Sample(Smooth, i.uv), u = SprayTex.Sample(Smooth, i.uv + shift); float dense, relief;
    if (i.s.y > 1.5) { dense = smoothstep(0.30 + 0.25 * i.s.x, 0.95, t.a + t.g * 0.35) * 1.2 + t.g * t.g * 0.10; relief = t.a - u.a; }
    else if (i.s.y > 0.5) { dense = t.g * t.g * (0.55 + 1.7 * t.a); relief = (t.g - u.g) * 2.2 + (t.a - u.a) * 0.4; } // mist has threads in it too
    else { float torn = saturate(i.s.x * 2.2 - 0.15), cut = 0.10 + 0.40 * i.s.x, soft = 0.30; dense = smoothstep(cut, cut + soft, lerp(t.r, t.a, torn)); relief = (dense - smoothstep(cut, cut + soft, lerp(u.r, u.a, torn))) * 0.9 + (t.b - u.b) * 0.8 * (1 - torn); }
    float od = dense * i.light.w * saturate(gap / (0.2 + 0.45 * i.s.w)); if (od < 0.002) discard;
    float w = od * i.light.z; return float4(od, w * max(i.light.x * (1 + relief * 1.6), 0.02), w * max(i.light.y * (1 + relief * 0.35), 0.05), w);
}

struct FullV { float4 clip : SV_Position; };
//! vs_5_0 FullVertex
FullV FullVertex(uint id : SV_VertexID) { FullV o; o.clip = float4(id == 1 ? 3 : -1, id == 2 ? 3 : -1, 0.5, 1); return o; }


float4 VeilAt(FullV i)
{
    // Of the four small pixels around this one, take those that lie at the same distance. That keeps the ship's outline sharp in front of spray.
    float2 p = i.clip.xy * 0.5 - 0.5; int2 b = (int2)floor(p); float2 f = p - b; float4 sum = 0; float all = 0; int2 last = (int2)((Screen.xy + 1) / 2) - 1; float4 v[4]; float most = 0;
    int k; for (k = 0; k < 4; k++) { v[k] = Scene.Load(int3(clamp(b + int2(k & 1, k >> 1), 0, last), 0)); most = max(most, v[k].r); } if (most < 0.003) discard;
    float z = SceneDepth.Load(int3(i.clip.xy, 0)) + 1e-7;
    for (k = 0; k < 4; k++) { int2 q = clamp(b + int2(k & 1, k >> 1), 0, last); float zq = SceneDepth.Load(int3(min(q * 2 + 1, (int2)Screen.xy - 1), 0)) + 1e-7, w = ((k & 1) ? f.x : 1 - f.x) * ((k >> 1) ? f.y : 1 - f.y) / (0.03 + abs(z - zq) / max(z, zq)) + 1e-5; sum += v[k] * w; all += w; }
    sum /= all; float alpha = 1 - exp(-sum.r); float2 lit = sum.gb / max(sum.a, 1e-6);
    // The lie of the whole cloud: bright where it thins towards the sun, shaded where more of it lies in the way.
    float2 m = i.clip.xy * Screen.zw, o = 9 * Screen.zw; float4 side = log(1 + float4(Scene.SampleLevel(Smooth, m + o * float2(1, 0), 0).r, Scene.SampleLevel(Smooth, m - o * float2(1, 0), 0).r, Scene.SampleLevel(Smooth, m + o * float2(0, 1), 0).r, Scene.SampleLevel(Smooth, m - o * float2(0, 1), 0).r));
    float3 e = float3(mul((float3x3)ViewProj, Sun.xyz)); float2 sunny = normalize(float2(e.x * Screen.x, -e.y * Screen.y) + 1e-5); float2 rise = float2(side.x - side.y, side.z - side.w);
    float shape = clamp(-dot(rise, sunny) * 0.55, -0.40, 0.45); lit *= float2(1 + shape, 1 + shape * 0.30);
    // Shaded spray is blue-grey like the sky that lights it. Thin spray lets some of the water's own colour through.
    float3 c = SunLight.rgb * float3(0.98, 1.01, 0.99) * lit.x * saturate(Sun.y * 4 + 0.2) * 1.4 + Ambient.rgb * lit.y * float3(0.97, 1.08, 1.10); c *= lerp(float3(0.90, 0.97, 1.0), 1, alpha);
    return float4(max(Encode(c) * alpha + (Dither(i.clip.xy) - 0.5) / 255, 0), alpha); // thin mist would show steps
}
//! ps_5_0 VeilOver
float4 VeilOver(FullV i) : SV_Target { Only(false, i.clip.xy); return Sunk(VeilAt(i), i.clip.xy); }
//! ps_5_0 VeilOverSky
float4 VeilOverSky(FullV i) : SV_Target { Only(true, i.clip.xy); return Sunk(VeilAt(i), i.clip.xy); }

struct DropV { float4 clip : SV_Position; float2 c : UV; float4 light : C; };

//! vs_5_0 DropVertex
DropV DropVertex(uint id : SV_VertexID, uint n : SV_InstanceID)
{
    // Each stands for three drops that slowly drift apart.
    uint all, stride; Alive.GetDimensions(all, stride); Drop d = Drops[Alive[all - 1 - n]]; uint one = id / 6, kind = d.kind & 255, s = Seed(uint2(one, 9), d.kind >> 8); float2 c = Corner(id % 6);
    float3 off = float3(Random(s), Random(s), Random(s)) - 0.5; float big = Random(s); big = 0.45 + 1.1 * big * big; d.p += d.v * GridOld.z + off * (kind == 2 ? 0.12 : 0.20) * (1 + d.age * (kind == 2 ? 1 : 3.2)); d.v += off * 1.2; if (Ship[0].size.z > 0 && Held(d.p, 1)) { DropV none = (DropV)0; none.clip = asfloat(0x7fc00000); return none; }
    float3 view = d.p - Eye.xyz; float dist = length(view); view /= dist; float3 fly = d.v - view * dot(d.v, view); float speed = length(fly); float3 up = speed > 0.3 ? fly / speed : float3(0, 1, 0), right = normalize(cross(view, up));
    float size = d.size * big, pixel = dist * 2 / (Screen.y * length(float3(ViewProj[1].x, ViewProj[1].y, ViewProj[1].z))), wide = max(size, pixel * 1.15), tall = max(size + speed * 0.011, wide);
    float3 p = d.p + right * c.x * wide * 0.5 + up * c.y * tall * 0.5; DropV o; o.clip = mul(ViewProj, float4(p, 1)); o.c = c;
    float2 lit = float2(d.light & 0xffff, d.light >> 16) / 65535.0; float age = saturate(d.age / d.life), alpha = saturate(size / wide * 1.4) * saturate(size / tall * 1.6 + 0.35) * saturate((1 - age) * 4) * saturate((dist - 0.5) * 1.5) * exp(-pow(dist * abs(Fog.w), Fog.w < 0 ? 2 : 1)) * (0.35 + 0.65 * Random(s));
    o.light = float4(SunLight.rgb * lit.x * Through(view) * 1.7 * saturate(Sun.y * 4 + 0.2) + Ambient.rgb * float3(1.02, 1.05, 0.98) * (0.5 + 0.9 * lit.y), alpha); if (alpha < 0.03) o.clip = asfloat(0x7fc00000); return o;
}

float4 DropAt(DropV i)
{
    float r = dot(i.c, i.c); float alpha = saturate((1 - r) * 1.8) * i.light.w; if (alpha < 0.01) discard;
    float3 c = i.light.rgb * (0.80 + 0.35 * saturate(1 - r * 1.6) + 0.12 * i.c.y); return float4(Encode(c) * alpha, alpha);
}
//! ps_5_0 DropPixel
float4 DropPixel(DropV i) : SV_Target { Only(false, i.clip.xy); return Sunk(DropAt(i), i.clip.xy); }
//! ps_5_0 DropPixelSky
float4 DropPixelSky(DropV i) : SV_Target { Only(true, i.clip.xy); return Sunk(DropAt(i), i.clip.xy); }
// ---- sky for reflections ----

// The game's sky pictures are dark at the horizon, but what the player sees there is haze. Flat water mirrors mostly
// that strip, so it gets the haze. The half below the horizon repeats the upper one, for the smaller mips.
float3 Hazed(float3 c, float e) { return lerp(c, Fog.rgb, 0.9 * exp(-sin(e) * 7)); }
RWTexture2D<float4> SkyOut : register(u0);
TextureCube<float4> GameSky : register(t0);
//! cs_5_0 SkyFromCube
[numthreads(8, 8, 1)] void SkyFromCube(uint3 id : SV_DispatchThreadID)
{
    float w, h; SkyOut.GetDimensions(w, h); float2 uv = (id.xy + 0.5) / float2(w, h); float a = (uv.x - 0.5) * 2 * PI, e = abs(0.5 - uv.y) * PI;
    float3 c = GameSky.SampleLevel(Smooth, float3(sin(a) * cos(e), sin(e), cos(a) * cos(e)), 0).rgb; SkyOut[id.xy] = float4(Hazed(Sun.w > 0.5 ? pow(max(c, 0), 2.2) : c, e), 1);
}
// The sky the player really sees, clouds and sunset included, gathered from the pictures themselves. Each view fills in the
// part that it shows. Directions not seen yet get the average colour of their height, or of the nearest height that is known.
Texture2D<float4> SkySeen : register(t9), SkyRow : register(t10);
//! cs_5_0 SkyLearn
[numthreads(8, 8, 1)] void SkyLearn(uint3 id : SV_DispatchThreadID)
{
    float a = ((id.x + 0.5) / 256 - 0.5) * 2 * PI, e = (0.5 - (id.y + 0.5) / 128) * PI; float4 old = SkySeen[id.xy] * 0.998 /* forgets half in under a minute, so evening comes behind the camera too */, c = mul(ViewProj, float4(Eye.xyz + float3(sin(a) * cos(e), sin(e), cos(a) * cos(e)) * 4000, 1));
    float2 at = c.xy / c.w; float k = 0;
    if (c.w > 0 && all(abs(at) < 0.98))
    {
        float2 q = (at * float2(0.5, -0.5) + 0.5) * Screen.xy; float3 sum = 0; k = saturate((0.98 - max(abs(at.x), abs(at.y))) * 10) * 0.25;
        for (int i = 0; i < 5; i++) { float2 p = clamp(q + (i == 0 ? 0 : float2(i & 1 ? 5 : -5, i & 2 ? 5 : -5)), 0, Screen.xy - 1); if (SceneDepth.Load(int3(p, 0)) > 0) k = 0; sum += min(SceneAt(p), 1.5); } // nothing may stand in front
        old = lerp(old, float4(sum / 5, 1), k);
    }
    SkyOut[id.xy] = old;
}
groupshared float4 Rows64[64];
//! cs_5_0 SkyRows
[numthreads(64, 1, 1)] void SkyRows(uint3 id : SV_DispatchThreadID)
{
    float4 s = 0; int i; for (i = 0; i < 256; i += 2) s += SkySeen[uint2(i, id.x)] / 128; Rows64[id.x] = s;
    GroupMemoryBarrierWithGroupSync();
    s = 0; for (i = 0; i < 64; i++) { float d = (i - (int)id.x) * 0.5; s += Rows64[i] / (1 + d * d * d * d); } SkyOut[uint2(id.x, 0)] = s;
}
//! cs_5_0 SkyFill
[numthreads(8, 8, 1)] void SkyFill(uint3 id : SV_DispatchThreadID)
{
    uint y = min(id.y, 127 - id.y); float4 row = SkyRow[uint2(y, 0)], s = SkySeen[uint2(id.x, y)]; if (row.a < 1e-6) return; // no sky seen so far
    SkyOut[id.xy] = float4(lerp(row.rgb / row.a, s.rgb / max(s.a, 1e-4), saturate(s.a * 1.6)), 1);
}
// Clear sky with sun glow, used until the game's sky is known and by the lab.
//! cs_5_0 SkyClear
[numthreads(8, 8, 1)] void SkyClear(uint3 id : SV_DispatchThreadID)
{
    float w, h; SkyOut.GetDimensions(w, h); float2 uv = (id.xy + 0.5) / float2(w, h); float a = (uv.x - 0.5) * 2 * PI, e = (0.5 - uv.y) * PI; float3 d = float3(sin(a) * cos(e), sin(e), cos(a) * cos(e));
    float up = saturate(d.y); float3 c = lerp(Fog.rgb, Ambient.rgb * float3(0.42, 0.75, 1.25), 1 - exp(-up * 4.5)); c += SunLight.rgb * 0.25 * pow(saturate(dot(d, Sun.xyz)), 24);
    SkyOut[id.xy] = float4(c, 1);
}
