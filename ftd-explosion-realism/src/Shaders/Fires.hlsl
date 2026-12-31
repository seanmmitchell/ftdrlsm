// Fires that last: burning blocks, and openings out of which a blast still licks. Kindle turns the flames of one hearth into a small
// volume that says how far the fire reaches. FlamePixel marches through it and lets rising noise break it up into tongues, so
// blocks that burn side by side make one fire and not many.
#include "Effects.hlsli"
RWTexture3D<float4> FuelOut : register(u0);
Texture3D<float4> Fuel : register(t0);       // flame (1 at the foot, 0 where it ends), smoke above it, embers at the foot
Texture2D<float4> Far : register(t8);        // distances of clouds and plumes
static const float3 CELLS = float3(24, 32, 24);

//! cs_5_0 Kindle
[numthreads(4, 4, 4)] void Kindle(uint3 id : SV_DispatchThreadID)
{
    Hearth h = Hearths[Which.x]; float3 unit = id / (CELLS - 1), p = lerp(h.Low.xyz, h.High.xyz, unit), way = h.Way.xyz; float cold = 1, clean = 1, foot = 0;
    for (uint i = (uint)h.Low.w, end = i + (uint)h.High.w; i < end; i++)
    {
        Flame f = Flames[i]; float3 d = p - f.At.xyz; float s = dot(d, way), x = s / f.At.w, r = f.Body.x; float3 side = d - way * s; side.xz -= f.Body.zw * x * saturate(x) * 0.8; float q = dot(side, side) / (r * r), wide = 1 + 0.35 * saturate(x);
        float flame = s > 0 ? saturate(1 - pow(x, 1.5)) * exp(-q / (wide * wide)) : exp(-2.5 * s * s / (r * r) - q); cold *= 1 - flame * f.Body.y * 0.97;
        float puff = 1 + 0.9 * x; clean *= 1 - 0.75 * f.Body.y * smoothstep(0.45, 1.0, x) * saturate((1.6 - x) * 1.6) * exp(-q / (puff * puff)); foot = max(foot, f.Body.y * exp(-dot(d, d) / (r * r * 1.4)));
    }
    float3 rim = saturate(min(unit, 1 - unit) * CELLS * 0.4); float edge = min(rim.x, min(rim.y, rim.z)); FuelOut[(uint3)h.Place.xyz + id] = float4(1 - cold, 1 - clean, foot, 0) * edge; // never cut off at the side of the box
}

struct FlameV { float4 clip : SV_Position; nointerpolation uint n : N; };
//! vs_5_0 FlameVertex
FlameV FlameVertex(uint id : SV_VertexID, uint n : SV_InstanceID) // as BoxVertex in Clouds.hlsl: only the far sides
{
    static const uint corners[36] = { 0,1,3,0,3,2, 4,6,7,4,7,5, 0,4,5,0,5,1, 2,3,7,2,7,6, 0,2,6,0,6,4, 1,5,7,1,7,3 };
    FlameV o; o.n = n; Hearth h = Hearths[n]; uint k = corners[id], face = id / 6, axis = 2 - face / 2; o.clip = mul(ViewProj, float4(lerp(h.Low.xyz, h.High.xyz, float3(k & 1, k >> 1 & 1, k >> 2 & 1)), 1));
    if (face & 1 ? Eye[axis] > h.High[axis] : Eye[axis] < h.Low[axis]) o.clip = asfloat(0x7fc00000); return o;
}

float3 Fire(float kelvin) { return 2.1 * (1 - exp(-0.5 * Glow(kelvin))); } // as in Clouds.hlsl
float4 FuelAt(Hearth h, float3 unit) { float3 all; Fuel.GetDimensions(all.x, all.y, all.z); return Fuel.SampleLevel(Smooth, (h.Place.xyz + 0.5 + saturate(unit) * (CELLS - 1)) / all, 0); }

struct FlameO { float4 colour : SV_Target0, far : SV_Target1; };
//! ps_5_0 FlamePixel
FlameO FlamePixel(FlameV i)
{
    Hearth h = Hearths[i.n]; float2 pixel = min(i.clip.xy * March.y, Screen.xy - 1); float3 end = ScenePoint(pixel, SceneDepth.Load(int3(pixel, 0))) - Eye.xyz, ray = normalize(ScenePoint(pixel, 0.002) - Eye.xyz); float stop = length(end);
    float3 from = Eye.xyz - h.At.xyz, low = h.Low.xyz - h.At.xyz, size = h.High.xyz - h.Low.xyz, inv = 1 / (abs(ray) < 1e-5 ? 1e-5 : ray), a = (low - from) * inv, b = (low + size - from) * inv, near3 = min(a, b), far3 = max(a, b);
    float near = max(max(near3.x, near3.y), max(near3.z, 0)), far = min(min(far3.x, far3.y), min(far3.z, stop)); if (far <= near) discard;
    float3 way = h.Way.xyz, right = normalize(cross(way, float3(0.1, 0, 1))), ahead = cross(right, way); const float gain = 5; // m/s faster for every second it has risen
    float steps = max(h.Place.w, 4), coarse = max(far - near, length(size) * 0.3) / steps * 1.8, fine = coarse * 0.24, step = coarse, t = near + coarse * Dither(i.clip.xy + March.z * 5.3), through = 1, walk = 0, first = coarse - fine, time = Eye.w, grain = h.Look.w; float3 sum = 0, off = h.Look.y * float3(7.1, 3.7, 5.3); bool inside = false; float4 was = 0, now = 0; float span = 0; // light and thickness at the last sample and at this one, and the way between them. Their mean counts, so it hardly matters where a ray began
    float3 day = SunLight.rgb * (1.2 + 0.9 * pow(saturate(dot(ray, Sun.xyz) * 0.5 + 0.5), 6)) + Ambient.rgb * 0.7;
    for (int k = 0; k < (int)steps && t < far && through > 0.03; k++, t += step)
    {
        float3 p = from + ray * t; float s = dot(p, way), v = sqrt(h.Way.w * h.Way.w + 2 * gain * max(s, 0)), run = s > 0 ? (v - h.Way.w) / gain : s / h.Way.w; // seconds since this gas left the foot. Noise hangs on that, so it rises ever faster and is drawn out on the way
        float2 side = float2(dot(p, right), dot(p, ahead)); float lift = run - time;
        float2 sway = (sin(lift * 3.1 + side.yx * 0.7 + off.xy * 9) + 0.5 * sin(lift * 7.3 - side * 1.3 + off.zx * 9)) * saturate(run * 1.2) * 0.35 / (grain * 5); float3 at = p + right * sway.x + ahead * sway.y;
        float4 f = FuelAt(h, (at - low) / size); if (f.x + f.y < 0.015 || h.At.y + p.y < h.At.w) { inside = false; was = 0; step = coarse; continue; }
        if (!inside) { inside = true; span = fine; if (k > 0) { t -= first; step = 0; continue; } } step = max(fine * (1 + k * 0.05), (far - t) / (steps - k) * 0.8); // always as far as the end, or some rays stop before the fire behind and others do not; go back to where the long step began, or neighbouring rays enter at different depths and it shows as dots
        float vague = step * grain, soft = saturate(1.35 - vague * 7); side += sway * 0.6; float n = Noise.SampleLevel(Wrap, float3(side.x * grain, lift * 0.5, side.y * grain) + off, 0), m = lerp(0.5, Noise.SampleLevel(Wrap, float3(side.y * grain * 1.9, lift * 0.95, side.x * grain * 1.9) + n * 0.12 + off.zxy, 0), soft), lump = n * 0.66 + m * 0.34; // detail finer than a step would only be seen as dots
        float tongue = Noise.SampleLevel(Wrap, float3(side.x * grain * 0.42, lift * 0.23, side.y * grain * 0.42) + off.yzx, 0); // some stand much higher than others, or a large fire is a carpet
        float shape = f.x * (0.75 + 1.15 * tongue) - (1 - lump) * 1.0, burns = smoothstep(-0.7 * vague, 0.42 + 1.4 * vague, shape), close = saturate((t - 0.4) / 2.5);
        float hot = saturate(saturate(shape * 1.35) + (m - 0.5) * 0.55 + (n - 0.5) * 0.35 - (1 - f.x) * 0.38), soot = f.y * saturate((n - 0.25) * 1.8) * h.Look.z; // the thick of it is yellow, thin edges and tips are red
        float dense = burns * (0.75 + 1.35 * hot) * h.Look.x * close, smoke = soot * (1 - burns) * 0.8 * h.Look.x * close, all = dense + smoke; // gas that is no longer hot is seen through, or it would be brown
        now = float4(Fire(1570 + 700 * hot) * (1.45 - 0.4 * hot) * dense + (float3(0.045, 0.040, 0.036) * day + float3(1, 0.30, 0.05) * 0.35 * f.x) * smoke, all);
        float4 mean = (was + now) * 0.5; float gone = 1 - exp(-mean.a * span); sum += mean.rgb / max(mean.a, 1e-4) * gone * through; walk += (t - span * 0.5) * gone * through; through *= 1 - gone; was = now; span = step;
    }
    if (inside && t >= far) { float gone = 1 - exp(-was.a * max(far - t + step, 0)); sum += was.rgb / max(was.a, 1e-4) * gone * through; walk += far * gone * through; through *= 1 - gone; } // the last bit, up to a wall
    if (stop <= far + 1e-3) // what burns glows itself
    {
        float3 p = from + ray * stop; float4 f = FuelAt(h, (p - low) / size); float n = Noise.SampleLevel(Wrap, p * 0.31 + off, 0), m = Noise.SampleLevel(Wrap, p * 0.83 + float3(0, time * 0.11, 0), 0), coal = f.z * saturate(n * 1.5 + m * 1.0 - 1.15) * h.Look.x;
        if (h.At.y + p.y > h.At.w) { sum += Fire(1050 + 750 * coal) * saturate(coal * 1.5) * through * 0.8; walk += stop * coal * through * 0.5; through *= 1 - 0.5 * coal; }
    }
    float seen = 1 - through; if (seen < 0.004) discard; float dist = walk / seen, clear = Clear(dist); float4 cloud = Far.Load(int3(i.clip.xy, 0)); float open = 1 - cloud.w * saturate((dist - cloud.x / max(cloud.w, 1e-3)) / 3 + 0.5);
    FlameO o; o.colour = float4(lerp(Fog.rgb * seen, sum, clear), seen) * open; o.far = float4(walk, seen, 0, seen) * open; return o;
}
