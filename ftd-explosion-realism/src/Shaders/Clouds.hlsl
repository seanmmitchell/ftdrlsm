// Clouds as grids: filled from the scratch buffer, lit, and drawn by marching view rays through them.
#include "Common.hlsli"
#include "Grid.hlsli"
RWTexture3D<float4> AtlasOut : register(u0);
RWTexture3D<float4> LightOut : register(u1);
RWTexture3D<float> NoiseOut : register(u2);
RWByteAddressBuffer Scratch : register(u3);
Texture2D<float4> Scene : register(t4);
Texture2D<float> SceneDepth : register(t5);
Texture2D<float4> Half : register(t6);         // rgb times cover, cover
Texture2D<float4> HalfFar : register(t7);      // distance times cover, how much of it are flames of lasting fires, how deep the smoke of a cloud is times cover, cover

// Repeating noise with rounded lumps: one minus the distance to the nearest of some random points, in three sizes.
float Lumps(float3 p, int n)
{
    int3 b = (int3)floor(p); float3 f = p - b; float near = 1;
    for (int z = -1; z <= 1; z++) for (int y = -1; y <= 1; y++) for (int x = -1; x <= 1; x++)
    {
        uint3 q = (uint3)((b + int3(x, y, z) + n) % n); uint s = Seed(q.xy, q.z + n * 131); float3 at = float3(x, y, z) + float3(Random(s), Random(s), Random(s)) - f; near = min(near, dot(at, at));
    }
    return 1 - near; // round tops, narrow creases
}
// Spread over 0 to 1, or the soft middle values would hide it.
//! cs_5_0 MakeNoise
[numthreads(4, 4, 4)] void MakeNoise(uint3 id : SV_DispatchThreadID) { float3 u = (id + 0.5) / 64; NoiseOut[id] = saturate((Lumps(u * 5, 5) * 0.55 + Lumps(u * 11, 11) * 0.28 + Lumps(u * 23, 23) * 0.17 - 0.42) * 2.2); }

// The grid is the sum of what was painted finely and what was painted into cells twice as large, which is smoothed in between.
// A group of 4 x 4 x 4 needs just as many of the large ones, so each thread fetches one for all.
groupshared float4 large[64];
//! cs_5_0 Fill
[numthreads(4, 4, 4)] void Fill(uint3 id : SV_DispatchThreadID, uint3 group : SV_GroupID, uint3 mine : SV_GroupThreadID, uint i : SV_GroupIndex)
{
    Cloud c = Clouds[Which.x]; int n = (int)c.Place.w, h = n / 2; uint first = (uint)c.Build.x + n * n * n; int3 corner = (int3)group * 2 - 1, g = clamp(corner + (int3)mine, 0, h - 1);
    large[i] = Scratch.Load4((first + (g.z * h + g.y) * h + g.x) * 16); GroupMemoryBarrierWithGroupSync(); if (any((int3)id >= n)) return;
    first = (uint)c.Build.x; uint at = (first + (id.z * n + id.y) * n + id.x) * 16; float4 sum = Scratch.Load4(at); Scratch.Store4(at, 0); // left empty for the next picture
    float3 q = (id + 0.5) * 0.5 - 0.5; int3 b = (int3)floor(q); float3 f = q - b;
    for (int k = 0; k < 8; k++) { int3 o = int3(k & 1, k >> 1 & 1, k >> 2), l = b + o - corner; float3 w = lerp(1 - f, f, o); sum += large[(l.z * 4 + l.y) * 4 + l.x] * (w.x * w.y * w.z); }
    AtlasOut[(uint3)c.Place.xyz + id] = min(sum / 4096.0, 6e4);
}
//! cs_5_0 Wipe
[numthreads(4, 4, 4)] void Wipe(uint3 id : SV_DispatchThreadID)
{
    Cloud c = Clouds[Which.x]; uint n = (uint)c.Place.w, h = n / 2; Scratch.Store4(((uint)c.Build.x + n * n * n + (id.z * h + id.y) * h + id.x) * 16, 0);
}

//! cs_5_0 Shade
[numthreads(4, 4, 4)] void Shade(uint3 id : SV_DispatchThreadID)
{
    Cloud c = Clouds[Which.x]; float n = c.Place.w * 0.5; float3 low = Boxes[Which.x * 2].xyz, size = Boxes[Which.x * 2 + 1].xyz - low, unit = (id + 0.5) / n;
    float reach = length(size) * 0.5, sun = 0, sky = 0, was = 0; int i; float3 glow = 0;
    for (i = 1; i <= 7; i++) { float a = reach * i * i / 49, m = (a + was) * 0.5; float3 u = unit + Sun.xyz * m / size; if (all(saturate(u) == u)) sun += Atlas.SampleLevel(Smooth, AtlasAt(c, u), 0).x * (a - was); was = a; } // close ones matter most
    for (i = 0; i < 4; i++) { float3 u = unit + float3(0, (i + 0.5) / 8, 0); if (u.y < 1) sky += Atlas.SampleLevel(Smooth, AtlasAt(c, u), 0).x * size.y / 8; }
    // Fire lights the smoke around it: hot gas in twelve directions, weaker the further it is.
    for (i = 0; i < 12; i++)
    {
        float3 d = i < 6 ? float3(i / 2 == 0, i / 2 == 1, i / 2 == 2) * (i & 1 ? 1 : -1) * 0.07 : float3(i & 1 ? 1 : -1, i & 2 ? 1 : -1, i > 8 ? 1 : -1) * 0.09, u = unit + d;
        if (all(saturate(u) == u)) { float4 f = Atlas.SampleLevel(Smooth, AtlasAt(c, u), 0); float heat = f.y / max(f.x, 1e-4); glow += pow(saturate(heat - 0.25), 2) * saturate(f.x * c.Look.x * 0.3) * (i < 6 ? 1 : 0.6); }
    }
    // Flashes and fires nearby, also those of other blasts, as far as the gas in between lets them through.
    float lamps = 0; float3 at = low + unit * size, here = at + c.Origin.xyz;
    for (i = 0; i < (int)Count.x; i++)
    {
        float3 d = Lamps[i].At.xyz - here; float r = max(length(d), 0.1), k = r / Lamps[i].At.w, deep = 0; if (k >= 1 || Sea.z > 0.5 && Lamps[i].At.y < Sea.x - 0.3) continue; /* from under water little gets out */ d /= r;
        for (int j = 0; j < 3; j++) { float a = min(r, reach * 0.4) * (j + 0.5) / 3; float3 u = unit + d * a / size; if (all(saturate(u) == u)) deep += Atlas.SampleLevel(Smooth, AtlasAt(c, u), 0).x * min(r, reach * 0.4) / 3; }
        lamps += Lamps[i].Light.y * (1 - k) * (1 - k) / (0.15 + 25 * k * k) * (exp(-deep * 0.6) * 0.8 + 0.2 / (1 + 0.3 * deep));
    }
    LightOut[(uint3)c.Place.xyz / 2 + id] = float4(sun, sky, glow.x / 6, lamps);
}

struct BoxV { float4 clip : SV_Position; nointerpolation uint slot : SLOT; };
//! vs_5_0 BoxVertex
BoxV BoxVertex(uint id : SV_VertexID, uint n : SV_InstanceID)
{
    static const uint corners[36] = { 0,1,3,0,3,2, 4,6,7,4,7,5, 0,4,5,0,5,1, 2,3,7,2,7,6, 0,2,6,0,6,4, 1,5,7,1,7,3 };
    BoxV o; o.slot = (uint)Clouds[n].Build.z; uint k = corners[id]; float3 u = float3(k & 1, k >> 1 & 1, k >> 2 & 1), low = Boxes[o.slot * 2].xyz, high = Boxes[o.slot * 2 + 1].xyz, glide = Glide(o.slot, Clouds[o.slot]); bool empty = high.x <= low.x; low += glide; high += glide;
    o.clip = mul(ViewProj, float4(Clouds[o.slot].Origin.xyz + lerp(low, high, u), 1)); 
    // Only the far sides, seen from within or without, so that each ray starts once. Worked out here because the game's matrix turns the winding over and the lab's does not.
    float3 eye = Eye.xyz - Clouds[o.slot].Origin.xyz; uint face = id / 6, axis = 2 - face / 2; bool outside = face & 1 ? eye[axis] > high[axis] : eye[axis] < low[axis];
    if (empty || outside) o.clip = asfloat(0x7fc00000); return o;
}

// Light of a glowing body at so many kelvin. Its red is 1 at 1900 K.
float3 Glow(float kelvin) { return float3(1, 0.31, 0.04) * exp(14388 / float3(0.61, 0.55, 0.465) * (1 / 1900.0 - 1 / max(kelvin, 300))); }

// As a film sees it: each colour fills up by itself, so it goes from red over orange and yellow to white and never to pink.
float3 Fire(float kelvin) { return 2.1 * (1 - exp(-0.5 * Glow(kelvin))); }

struct MarchOut { float4 colour : SV_Target0, far : SV_Target1; };
static const float3 SOOT = float3(0.115, 0.102, 0.092);
struct Ray { float3 low, size, off; float4 cap; Cloud c; float s, small, roll, turn; };
struct Gas { float4 d; float e, shape, lump, n, wet, patch; float3 unit, q, grain; };

// What is at one point. shape above 0 is inside the body.
// Noise lives in the frame of the cap: it rises, drifts and swells with it. It eats into the thin outer part of the body only, so lumps bulge out and creases cut in.
Gas Look(Ray r, float3 p)
{
    Gas g; g.unit = (p - r.low) / r.size; g.d = Atlas.SampleLevel(Smooth, AtlasAt(r.c, g.unit), 0); g.e = g.d.x * r.s; g.shape = -0.5; g.lump = g.n = g.wet = g.patch = 0; g.grain = 0; g.q = (p - r.cap.xyz) / r.cap.w; if (g.e < 0.03) return g;
    // The cap rolls: the noise is carried along for a while and then starts afresh, twice in turns so that nobody sees it start.
    float3 q = g.q; float rr = dot(q, q); float3 flow = float3(1.5 * q.x * q.y, 1.5 - 1.5 * (2 * rr - q.y * q.y), 1.5 * q.z * q.y) * saturate(1.6 - rr) * r.roll, q1 = q - flow * (r.turn - 0.5), q2 = q - flow * (frac(r.turn + 0.5) - 0.5); float swap = abs(2 * r.turn - 1), m;
    float3 bend = (sin(q.yzx * 4.3 + r.off + 1.3 * sin(q.zxy * 2.1 - r.off.zxy)) + 0.5 * sin(q.zxy * 9.7 - r.off.yzx + 1.7 * sin(q.xyz * 5.3))) * 0.14; q1 += bend; q2 += bend; // so that no lump stays a ball
    g.patch = dot(sin(q * 2.9 + r.off.yzx + 1.6 * sin(q.yzx * 2.2 + r.off)) + 0.6 * sin(q.zxy * 6.1 - r.off + 1.4 * sin(q * 3.7)), 0.33); // where it burns well and where soot hides it, wider than a lump
    // Water flies apart in strands, so its noise is drawn out along the way from a point below the surface, and runs along it.
    g.wet = r.c.Floor.z == 1 ? saturate(g.d.z / g.d.x * 5 - 3.8) : 0; float3 away = p - float3(0, r.c.Floor.y - 0.5 * r.s, 0); float far = length(away); float3 strand = away / far * 3.2 + float3(0.5, 0.9, 0.7) * (0.32 * far / r.s - 0.22 * r.c.Origin.w);
    g.grain = lerp(q * 0.5, strand, g.wet); g.n = Noise.SampleLevel(Wrap, lerp(q1 * 0.5, strand, g.wet) + r.off, 0); m = Noise.SampleLevel(Wrap, lerp(q1.yzx * 1.7 + q1 * 0.4, strand.yzx * 2.7, g.wet) + g.n * 0.08 + r.off, 0);
    if (r.roll > 0.05 && g.wet < 1) { float n2 = Noise.SampleLevel(Wrap, q2 * 0.5 + r.off, 0); swap *= 1 - g.wet; g.n = lerp(g.n, n2, swap); m = lerp(m, Noise.SampleLevel(Wrap, q2.yzx * 1.7 + q2 * 0.4 + n2 * 0.08 + r.off, 0), swap); }
    float h = r.small <= 0 ? 0.5 : Noise.SampleLevel(Wrap, lerp(g.q.zxy * 4.9 - g.q * 1.1, strand.zxy * 6.1, g.wet) + m * 0.06 + r.off, 0); h = lerp(0.5, h, r.small);
    g.lump = g.n * 0.50 + m * 0.31 + h * 0.19; g.shape = saturate(0.32 * pow(g.e, 0.3333) * r.cap.w / r.s) * lerp(1.25, 1.12, g.wet) - (1 - g.lump) * lerp(0.95, 1.15, g.wet); return g;
}

//! ps_5_0 MarchPixel
MarchOut MarchPixel(BoxV i)
{
    uint slot = i.slot; Ray r; r.c = Clouds[slot]; r.low = Boxes[slot * 2].xyz; r.size = Boxes[slot * 2 + 1].xyz - r.low; r.cap = Boxes[MOST_CLOUDS * 2 + slot * 2]; r.s = max(r.c.Look.x, 1); r.off = r.c.Look.w * float3(7.1, 3.7, 5.3);
    r.roll = min(Boxes[MOST_CLOUDS * 2 + slot * 2 + 1].w * saturate(r.c.Floor.w * 12) * 0.5 * 1.5 / r.cap.w, 0.6); r.turn = frac(r.c.Origin.w / 1.5);
    r.small = saturate(r.cap.w * 0.012 * Screen.y * length(ViewProj[1].xyz) / (2 * March.y * max(length(r.cap.xyz + r.c.Origin.xyz - Eye.xyz) - r.cap.w, 1)) - 0.5); // the finest lumps would only flicker where they are smaller than a pixel
    float2 pixel = min(i.clip.xy * March.y, Screen.xy - 1); float3 end = ScenePoint(pixel, SceneDepth.Load(int3(pixel, 0))) - Eye.xyz; float stop = length(end); float3 ray = normalize(ScenePoint(pixel, 0.002) - Eye.xyz) /* a far point: near the eye, rounding shakes it when the eye is far from the origin */, from = Eye.xyz - r.c.Origin.xyz - Glide(slot, r.c);
    float3 inv = 1 / (abs(ray) < 1e-5 ? 1e-5 : ray), a = (r.low - from) * inv, b = (r.low + r.size - from) * inv, near3 = min(a, b), far3 = max(a, b);
    float near = max(max(near3.x, near3.y), max(near3.z, 0)), far = min(min(far3.x, far3.y), min(far3.z, stop)); if (far <= near) discard;
    // Long steps through empty air, short ones as soon as there is gas. Opaque smoke ends the ray soon after.
    float steps = max(r.c.Build.y, 4), coarse = max(far - near, length(r.size) * 0.4) / steps * 1.9, fine = coarse * 0.24, step = coarse, t = near + coarse * Dither(i.clip.xy + March.z * 5.3), was = near, under = -0.5, through = 1, way = 0, way2 = 0; float3 sum = 0;
    float3 sun = SunLight.rgb * (0.8 + 0.9 * pow(saturate(dot(ray, Sun.xyz) * 0.5 + 0.5), 6)) * 3.8; bool inside = false; float3 side = normalize(Sun.xyz + float3(0, 0.7, 0)) * 0.09;
    for (int k = 0; k < (int)steps && t < far && through > 0.02; k++, t += step)
    {
        Gas g = Look(r, from + ray * t); step = g.e < 0.03 ? coarse : fine * (1 + 2 * saturate(1 - g.e * 0.25) + k * 0.05); if (g.shape <= 0) { inside = false; was = t; under = g.shape; continue; }
        // Find where the ray went in. Without this every pixel starts at another depth, which shows as a pattern on the smoke.
        if (!inside) { float lo = was, hi = t, below = under; for (int j = 0; j < 3; j++) { float mid = j == 2 ? lerp(lo, hi, below / (below - g.shape)) + 0.02 * step : (lo + hi) * 0.5; Gas o = Look(r, from + ray * mid); if (o.shape > 0) { hi = mid; g = o; } else { lo = mid; below = o.shape; } } t = hi; inside = true; }
        float dense = g.d.x * saturate(g.shape * lerp(5, 14, saturate(g.e) * (1 - g.wet))) /* thin gas has no hard edge, and neither has spray */ * r.c.Look.z * saturate((t - 1) / 14); if (dense < 1e-4) continue;
        float relief = saturate(0.75 + (g.n - Noise.SampleLevel(Wrap, g.grain + side * 0.5 + r.off, 0)) * 2.2), heat = g.d.y / g.d.x; float4 l = LightMap.SampleLevel(Smooth, AtlasAt(r.c, g.unit), 0);
        float3 body = (g.d.w * r.c.Tint.rgb + g.d.z * 0.92 + max(g.d.x - g.d.z - g.d.w, 0) * SOOT) / g.d.x;
        // Light also finds its way in by many turns, so depth dims it far less than one straight ray says.
        // White steam throws nearly all of it on, so its creases are filled with light. Those of soot are black.
        float pale = saturate(g.d.z / g.d.x), sunny = (exp(-l.x * 0.5) * 0.75 + 0.25 / (1 + 0.15 * l.x)) * lerp(relief, 1, 0.3 * pale), open = (exp(-l.y * 0.3) * 0.55 + 0.45 / (1 + 0.12 * l.y)) * lerp(0.15 + 1.1 * g.lump * g.lump, 0.45 + 0.6 * g.lump, 0.7 * pale) * lerp(0.45 + 0.65 * relief, 1, 0.5 * pale);
        // The game adds contrast to the finished picture, so white has to stay well below white here or all its shape is lost. Light of a fire on it stays warm for the same reason.
        float3 colour = body * (sun * sunny * lerp(1, 0.52, pale) + Ambient.rgb * open * lerp(0.62, 0.84, pale) + float3(1, 0.34, 0.07) * l.z * 5 * (1 - 0.8 * pale) + float3(1.6, 0.9, 0.4) * l.w / (1 + 1.3 * l.w * pale) * relief) + Fire(1000 + 1050 * (heat * 1.2 + (g.lump - 0.69) * lerp(-1.3, 0.5, saturate(heat * 2.5 - 1)) + (g.n - 0.69) * 0.4 + g.patch * 0.38) * lerp(0.45, 1, saturate(g.e * 0.35))) * pow(saturate(1.6 - 1.6 * pale), 2); // water puts fire out, smoke with some steam in it does not
        float gone = 1 - exp(-dense * step); sum += colour * gone * through; way += t * gone * through; way2 += (t - near) * (t - near) * gone * through; through *= 1 - gone;
    }
    float seen = 1 - through; if (seen < 0.004) discard;
    float clear = Clear(way / seen); MarchOut o; o.colour = float4(lerp(Fog.rgb * seen, sum, clear), seen); float mean = way / seen - near; o.far = float4(way, 0, sqrt(max(way2 / seen - mean * mean, 0)) * seen, seen); /* z: how far it spreads around its middle, for the plumes */ return o;
}

struct FullV { float4 clip : SV_Position; };
//! vs_5_0 FullVertex
FullV FullVertex(uint id : SV_VertexID) { FullV o; o.clip = float4(id == 1 ? 3 : -1, id == 2 ? 3 : -1, 0.5, 1); return o; }

// Each ray starts a little further in than its neighbours, in a pattern of 3 x 3. This averages such a square, but only what is about
// as bright as the middle, so the grain goes and the edges of the lumps stay.
//! ps_5_0 CalmPixel
MarchOut CalmPixel(FullV i)
{
    int2 p = (int2)i.clip.xy, last = (int2)ceil(Screen.xy / March.y) - 1; float4 mid = Half.Load(int3(p, 0)); float near = 1 / ((March.y > 2 ? 0.15 : 0.05) * dot(mid, mid) + 1e-3);
    // Thin spray is hit by some of the nine rays and missed by others. A pixel that stands out from nearly all its neighbours is such a speck, not an edge, and takes the plain mean.
    float more = 0, less = 0, burns = 0; { for (int j = 0; j < 9; j++) { int3 q = int3(clamp(p + int2(j % 3, j / 3) - 1, 0, last), 0); float4 f = HalfFar.Load(q); burns = max(burns, f.y); if (j == 4) continue; float a = Half.Load(q).a; more += a > mid.a + 0.004; less += a < mid.a - 0.004; } } if (mid.a <= 0 && more < 1) { MarchOut none = (MarchOut)0; return none; } near *= 1 - smoothstep(4.5, 6.5, max(more, less)); MarchOut o; o.colour = mid; o.far = HalfFar.Load(int3(p, 0)); float all = 1;
    near *= lerp(1, 0.06, saturate(burns * 5)); // the tongues of a lasting fire are finer than the steps of its rays, and in so much contrast the grain would stay
    for (int k = 0; k < 9; k++) { if (k == 4) continue; int3 q = int3(clamp(p + int2(k % 3, k / 3) - 1, 0, last), 0); float4 c = Half.Load(q), d = c - mid; float w = exp(-dot(d, d) * near); o.colour += c * w; o.far += HalfFar.Load(q) * w; all += w; }
    o.colour /= all; o.far /= all; return o;
}

//! ps_5_0 OverPixel
float4 OverPixel(FullV i) : SV_Target
{
    // Of the four coarse pixels around this one, those at the same depth count most. That keeps hull edges sharp in front of smoke.
    float2 p = i.clip.xy / March.y - 0.5; int2 b = (int2)floor(p), last = (int2)ceil(Screen.xy / March.y) - 1; float2 f = p - b, coarse; Half.GetDimensions(coarse.x, coarse.y); if (!any(Half.GatherAlpha(Smooth, (b + 1) / coarse))) discard; /* most of the picture has no smoke */ float4 sum = 0; float all = 0, z = SceneDepth.Load(int3(i.clip.xy, 0)) + 1e-7;
    for (int k = 0; k < 4; k++)
    {
        int2 q = clamp(b + int2(k & 1, k >> 1), 0, last); float zq = SceneDepth.Load(int3(min((q + 0.5) * March.y, Screen.xy - 1), 0)) + 1e-7;
        float w = ((k & 1) ? f.x : 1 - f.x) * ((k >> 1) ? f.y : 1 - f.y) / (0.03 + abs(z - zq) / max(z, zq)) + 1e-5; sum += Half.Load(int3(q, 0)) * w; all += w;
    }
    sum /= all; if (sum.a < 0.003) discard;
    float3 light = Decode(Scene.Load(int3(i.clip.xy, 0)).rgb) * (1 - sum.a) + sum.rgb; return float4(max(Encode(Shoulder(light)) + (Dither(i.clip.xy) - 0.5) / 255, 0), 1);
}
