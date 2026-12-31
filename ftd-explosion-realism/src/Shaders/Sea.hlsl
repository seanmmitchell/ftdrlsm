// What blasts do to the surface of whichever sea is on the picture: light on it, a pale patch under the pressure wave, rings, foam.
#include "Effects.hlsli"

Texture2D<float> SolidDepth : register(t9); // hulls and land without any sea. Zero where there is nothing solid

// The surface that much further on the picture. What does not look like the same water counts as level, so that a hull or the edge of the picture does not tilt it.
float3 Beside(float2 at, float2 step, float3 p, float3 one, float far)
{
    float2 q = clamp(at + step, 0.5, Screen.xy - 0.5); float z = SceneDepth.Load(int3(q, 0)); float3 level = p + float3(one.x, 0, one.z), there = z > 0 ? ScenePoint(q, z) : level; return z <= SolidDepth.Load(int3(q, 0)) || abs(there.y - p.y) > far * 1.2 + 0.5 || distance(there.xz, p.xz) > far * 4 + 1 ? level : there;
}

//! ps_5_0 SeaPixel
float4 SeaPixel(float4 clip : SV_Position) : SV_Target
{
    float z = SceneDepth.Load(int3(clip.xy, 0)); if (z <= 0) discard; float3 p = ScenePoint(clip.xy, z), side = ddx(p), down = ddy(p), v = Eye.xyz - p; float dist = length(v); v /= dist;
    float high = abs(p.y - Sea.x), most = 0.5 + Sea.y * 1.3; bool known = Which.x != 0; if (high > (known ? 40 : most * 1.5) || v.y <= 0 && (!known || Sea.w > 0.5)) discard; // known: we have the depth of all that is solid, so whatever lies before that is the sea, however high and steep
    float solid = SolidDepth.Load(int3(clip.xy, 0)); if (solid >= z) discard; // a deck near sea level is flat too, but it is not the sea
    float wet = solid <= 0 ? 1 : saturate((p.y - ScenePoint(clip.xy, solid).y - 0.1) / 0.7); // a thin sheet over a sinking deck or a beach carries no thick foam
    float3 n = cross(side, down); n = dot(n, n) > 1e-14 ? normalize(n) : float3(0, 1, 0); if (dot(n, v) < 0) n = -n; float is = known ? 1 : saturate((most * 1.5 - high) / (most * 0.5)) * saturate((n.y - 0.55) * 5); if (is <= 0) discard; // a wall of a hull is not the sea
    bool any1 = false; uint i, k; // most of the sea is out of reach of everything, and ends here
    [loop] for (i = 0; i < (uint)Count.z; i++) any1 = any1 || distance(p.xz, Marks[i].At.xz) < max(Marks[i].Shock.y > 0.001 ? Marks[i].Shock.x + 1 : 0, max(Marks[i].Ring.y > 0.004 ? Marks[i].Ring.x + Marks[i].Shock.w + Marks[i].At.w : 0, Marks[i].Ring.z * 2));
    [loop] for (k = 0; k < (uint)Count.x; k++) any1 = any1 || distance(p, Lamps[k].At.xyz) < Lamps[k].At.w;
    if (!any1) discard;
    // Its slope over about 3 m. That of a single triangle of its mesh jumps from one to the next, and light and foam would break up along them.
    if (known)
    {
        const float wide2 = 1.5; float2 reach = clamp(wide2 / max(float2(length(side.xz), length(down.xz)), 1e-3), 1, 160); float3 one = side * reach.x, two = down * reach.y;
        float3 a = Beside(clip.xy, float2(reach.x, 0), p, one, wide2) - Beside(clip.xy, float2(-reach.x, 0), p, -one, wide2), b = Beside(clip.xy, float2(0, reach.y), p, two, wide2) - Beside(clip.xy, float2(0, -reach.y), p, -two, wide2);
        n = cross(a, b); n = dot(n, n) > 1e-10 ? normalize(n) : float3(0, 1, 0); if (n.y < 0) n = -n; is = saturate((n.y - 0.15) * 6); if (is <= 0) discard; // water that falls off a deck
    }
    // The game moves its origin now and then. The noise repeats every 100 m, and what the world has moved by since is packed into every mark.
    float2 g = p.xz; if (Count.z > 0) g -= float2(floor(Marks[0].Shock.z / 4096), fmod(Marks[0].Shock.z, 4096)) * (100 / 4096.0);
    // Small waves the depth does not know. They fade where they would be finer than a pixel.
    float fine = saturate(1.5 - dist / 250); float2 r = float2(Noise.SampleLevel(Wrap, float3(g.xy * 0.11, Eye.w * 0.05), 0), Noise.SampleLevel(Wrap, float3(g.yx * 0.13, 0.5 - Eye.w * 0.05), 0)) - 0.62; n = normalize(n + float3(r.x, 0, r.y) * (0.25 + 0.35 * fine));

    float foam = 0, milk = 0, pale = 0; float2 slope = 0; float lift = 0;
    float tall = p.y * saturate((0.6 - n.y) * 4); // the pattern lies on the sea as seen from above, and on a steep wave it would be drawn out into stripes: there it gets a height too
    float bent = Noise.SampleLevel(Wrap, float3(g.xy * 0.01, 0.8), 0), rough = Noise.SampleLevel(Wrap, float3(g.xy * 0.05, 0.3 + tall * 0.05), 0), small = Noise.SampleLevel(Wrap, float3(g.xy * 0.19, 0.6 + Eye.w * 0.012 + tall * 0.19), 0), lace = Noise.SampleLevel(Wrap, float3(g.xy * 0.53, 0.1 - Eye.w * 0.02 + tall * 0.53), 0);
    float foot = max(length(side.xz), length(down.xz)); lace = lerp(0.6, lace, saturate(1.4 - foot * 2.5)); small = lerp(0.6, small, saturate(1.4 - foot * 0.9)); // what is finer than a pixel would only flicker
    [loop] for (i = 0; i < (uint)Count.z; i++)
    {
        Mark m = Marks[i]; float2 d = p.xz - m.At.xz; float far = length(d), size = m.Shock.w, turn = frac(size * 7.31) * 7; d /= max(far, 0.01);
        if (m.Shock.y > 0 && far < m.Shock.x + 1) // the surface shivers where the wave has just been, so it mirrors the sky less evenly and looks pale
        {
            float back = m.Shock.x - far; pale = max(pale, m.Shock.y * saturate((back + 1) / 3) * (0.55 * exp(-back / (2 + size * 0.10)) + 0.45 * exp(-back / (size * 0.9))) * (0.55 + 0.75 * small));
        }
        if (m.Ring.y > 0.004)
        {
            float wide = size * 0.55 + m.At.w * 0.8, u = (far - m.Ring.x) / wide + (bent - 0.6) * 0.15 + (rough - 0.6) * 0.15, pack = exp(-(u + 0.9) * (u + 0.9) * 1.1), k = 2 * PI / wide; lift += m.Ring.y * pack * sin(u * 2 * PI); slope += d * m.Ring.y * pack * k * cos(u * 2 * PI);
            foam = max(foam, m.Ring.w * pack * saturate(sin(u * 2 * PI) - 0.55) * 1.2 * saturate(1 - m.At.w / 2.5));
        }
        if (m.Ring.w > 0.004)
        {
            float edge = m.Ring.z * (0.35 + 0.95 * Noise.SampleLevel(Wrap, float3((p.xz - m.At.xz) / max(size, 4) * 0.35 + turn, turn), 0)), in1 = 1 - smoothstep(edge * 0.55, edge * 1.1, far);
            foam = max(foam, m.Ring.w * in1); milk = max(milk, saturate(m.Ring.w * 1.3) * (1 - smoothstep(edge * 0.6, edge * 1.5, far)));
        }
    }
    // Foam is a net: water shows through round holes, and the holes grow until only threads are left. Only where it is fresh and thick does it close.
    float white = 0, grain = rough * 0.6 + small * 0.4;
    if (foam > 0.004)
    {
        float2 bend2 = float2(rough - 0.6, small - 0.6) * 1.6; float wide1 = Noise.SampleLevel(Wrap, float3(g * 0.17 + bend2 * 0.10, 0.45 + Eye.w * 0.006 + tall * 0.17), 0), wide2 = Noise.SampleLevel(Wrap, float3(g.yx * 0.43 + bend2 * 0.12, 0.7 - Eye.w * 0.01 + tall * 0.43), 0), wide3 = Noise.SampleLevel(Wrap, float3(g * 1.07 + bend2 * 0.15, 0.2 + Eye.w * 0.015 + tall * 1.07), 0);
        float fine1 = saturate(1.5 - foot * 1.0), fine2 = saturate(1.4 - foot * 2.8), hole = saturate(1 - foam * 0.9);
        float net1 = 1 - smoothstep(0.50 - 0.12 * hole, 0.74 - 0.14 * hole, wide1), net2 = 1 - smoothstep(0.48 - 0.12 * hole, 0.72 - 0.14 * hole, wide2), net3 = 1 - smoothstep(0.44 - 0.08 * hole, 0.76 - 0.10 * hole, wide3);
        float net = saturate(net1 * 0.75 + lerp(0.35, net2, fine1) * 0.55 + lerp(0.35, net3, fine2) * 0.35 - 0.12), cover2 = saturate(foam * 5) * smoothstep(0.80 - foam * 0.62, 1.10 - foam * 0.55, grain), thick = saturate(foam * 1.5 - 0.55) * smoothstep(0.55, 0.85, grain);
        white = cover2 * lerp(net * (0.55 + 0.45 * foam), 0.80 + 0.20 * net, thick);
    }
    foam *= wet; milk *= wet; white *= wet;
    n = normalize(n - float3(slope.x, 0, slope.y)); float2 q = clip.xy; float3 shift = float3(slope.x * 1.2, lift, slope.y * 1.2);
    // The ring wave shows the sea a little further on. Behind a crest that is the sky or a far wave, and past the edge of the picture it is nothing: then it shows less far, and the edge mirrors.
    if (abs(lift) > 0.002) [loop] for (int go = 0; go < 4; go++, shift *= 0.5)
    {
        float2 to = PixelOf(p - shift).xy; to = clamp(Screen.xy - abs(Screen.xy - abs(to)), 0.5, Screen.xy - 0.5); float4 four = SceneDepth.Gather(Smooth, to * Screen.zw); float there = min(min(four.x, four.y), min(four.z, four.w)); // all that is mixed there
        if (there > SolidDepth.Load(int3(to, 0)) && distance(ScenePoint(to, there), p) < length(shift) * (1.5 + 1.5 / max(abs(v.y), 0.05)) + 0.5) { q = to; break; }
    }
    float3 was = Decode(Scene.SampleLevel(Smooth, q * Screen.zw, 0).rgb), day = SunLight.rgb * (0.35 + 0.65 * saturate(dot(n, Sun.xyz))) + Ambient.rgb;

    // A slope that leans away mirrors the upper sky, one that leans towards us shows the dark of the water.
    float lean = dot(float3(slope.x, 0, slope.y), float3(v.x, 0, v.z)); float3 c = was * clamp(1 - lean * 1.4, 0.5, 1.6) + SunLight.rgb * pow(saturate(dot(n, normalize(v + Sun.xyz))), 90) * saturate(dot(slope, slope) * 20) * 1.5;
    float3 fire = 0, gleam = 0, below = 0; // below: a flash under water shines up through it, green
    [loop] for (k = 0; k < (uint)Count.x; k++)
    {
        float3 l = Lamps[k].At.xyz - p; float far = length(l); if (Lamps[k].At.y < Sea.x - 0.3) { below += Lamps[k].Light.rgb * Falloff(far, Lamps[k].At.w * 0.5) * exp(-far * float3(0.35, 0.05, 0.07)); continue; } l /= far; float3 h = normalize(l + v); float nh = saturate(dot(n, h)), t2 = (1 - nh * nh) / max(nh * nh, 1e-3), glint = exp(-t2 / 0.05) / max(nh * nh * nh * nh, 0.05) * (0.02 + 0.98 * pow(1 - saturate(dot(v, h)), 5));
        float3 light = Lamps[k].Light.rgb * Falloff(far, Lamps[k].At.w); fire += light * saturate(l.y * 0.8 + 0.2); gleam += light * glint * 7;
    }
    c += gleam + fire * float3(0.012, 0.030, 0.032) + below * 0.35;
    float seen = Clear(dist); c = lerp(c, lerp(Fog.rgb, (day * float3(0.10, 0.24, 0.25) + fire * float3(0.05, 0.12, 0.12)), seen), milk * 0.45);
    c = lerp(c, lerp(Fog.rgb, day * float3(0.50, 0.58, 0.62) + fire * 0.3, seen), saturate(pale) * 0.4);
    c = lerp(c, lerp(Fog.rgb, (day * 0.78 + fire * 0.7 / (1 + 0.7 * fire.r)) * (0.75 + 0.4 * lace), seen), white * 0.92);
    float3 had = Scene.Load(int3(clip.xy, 0)).rgb, new3 = Encode(Shoulder(c)); if (all(abs(new3 - had) < 0.0015)) discard; return float4(max(lerp(had, new3, is) + (Dither(clip.xy) - 0.5) / 255, 0), 1);
}
