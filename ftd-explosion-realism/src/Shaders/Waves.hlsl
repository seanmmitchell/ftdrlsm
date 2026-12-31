// Pressure waves: a thin shell of dense air that bends what is behind it, and mist where the air behind it expands and cools.
#include "Effects.hlsli"

// Mist along a ray through a hollow ball. It is thickest between the radii a and r and fades to both, (x^2 - a^2)(r^2 - x^2), so that
// neither side has an edge that would look like glass. b: how far along the ray the middle is, off2: its distance from the ray, squared.
float Sum(float A, float B, float s) { return s * (A * B + s * s * ((B - A) / 3 - s * s / 5)); }
float Along(float b, float off2, float a, float r, float edge, float stop)
{
    float h = edge * edge - off2; if (h <= 0) return 0; h = sqrt(h); float s0 = max(-h, -b), s1 = min(h, stop - b), A = off2 - a * a, B = r * r - off2; return s1 > s0 ? Sum(A, B, s1) - Sum(A, B, s0) : 0;
}

//! ps_5_0 WavePixel
float4 WavePixel(float4 clip : SV_Position) : SV_Target
{
    float3 end = ScenePoint(clip.xy, max(SceneDepth.Load(int3(clip.xy, 0)), 1e-7)) - Eye.xyz, ray = normalize(end); float stop = length(end), shine = 1, through = 1, nearest = 1e9; float3 bend = 0, mist = 0; float damp = saturate((Wind.w - 0.35) / 0.5);
    [loop] for (uint i = 0; i < (uint)Count.y; i++)
    {
        Front f = Fronts[i]; float3 o = f.At.xyz - Eye.xyz; float b = dot(o, ray), off2 = max(dot(o, o) - b * b, 1e-4), off = sqrt(off2), R = f.At.w, w = f.Wave.z; if (off > R + w * 2) continue;
        float3 out3 = (ray * b - o) / off; float h = sqrt(max(R * R - off2, 0)), x = (R - off) / w; // out3: from the middle towards this ray
        // The ray crosses the shell twice. Dense air bends it most where it grazes the shell, so only a thin rim shows.
        float rim = smoothstep(-0.5, 0.6, x) / pow(1 + max(x, 0) * 0.8, 1.6), line2 = exp(-x * x * 7) - 0.45 * exp(-(x - 1.1) * (x - 1.1) * 2); 
        for (int k = -1; k <= 1; k += 2)
        {
            float t = b + k * h, here = smoothstep(0, 2, t) * smoothstep(0, 1.5, stop - t); if (here <= 0) continue; float3 at = ray * t - o; if (dot(f.Side.xyz, f.Side.xyz) > 0.1) here *= smoothstep(-0.15, 0.25, dot(at / R, f.Side.xyz));
            here *= f.Wave.y * 0.5; bend -= out3 * rim * here * 0.030 * saturate(1 - t / stop + 0.02); shine += line2 * here * 0.07; nearest = min(nearest, t);
        }
        if (f.Wave.w * damp > 0.002) // damp air: white behind the front, thick where the ray runs along the shell
        {
            float outer = R, inner = outer * 0.72, k2 = outer * outer - inner * inner, l = (Along(b, off2, inner, outer, outer, stop) - Along(b, off2, inner, outer, inner, stop)) * 4 / (k2 * k2); if (l <= 0) continue;
            float3 at = ray * clamp(b - sqrt(max(outer * outer - off2, 0)), 0, stop) - o; if (dot(f.Side.xyz, f.Side.xyz) > 0.1) l *= smoothstep(-0.1, 0.4, dot(at / R, f.Side.xyz));
            float n = Noise.SampleLevel(Wrap, at / R * float3(0.25, 0.9, 0.25) + f.Side.w, 0) * 0.5 + Noise.SampleLevel(Wrap, at / R * float3(0.8, 3.1, 0.8) + f.Side.w, 0) * 0.5; // damp air lies in layers
            float cover = 1 - exp(-l / (outer * 0.2) * f.Wave.w * damp * saturate(0.12 + (n - 0.35) * 0.9) * 0.45), day = 0.65 + 0.35 * saturate(dot(at / R, Sun.xyz)); float3 c = lerp(Fog.rgb, SunLight.rgb * day + Ambient.rgb * 0.9 + Lamplight(at + f.At.xyz) * 0.35, Clear(length(at + o)));
            mist = mist * (1 - cover) + c * cover; through *= 1 - cover;
        }
    }
    if (dot(bend, bend) < 1e-9 && abs(shine - 1) < 0.002 && through > 0.997) discard;
    float2 q = clamp(PixelOf(Eye.xyz + normalize(ray + bend) * 100).xy, 0.5, Screen.xy - 0.5); if (SceneDepth.Load(int3(q, 0)) > 1e-7 && length(ScenePoint(q, SceneDepth.Load(int3(q, 0))) - Eye.xyz) < nearest) q = clip.xy; // never pull a hull in front of the wave into it
    float3 c = Decode(Scene.SampleLevel(Smooth, q * Screen.zw, 0).rgb) * clamp(shine, 0.6, 1.5) * through + mist; return float4(max(Encode(c) + (Dither(clip.xy) - 0.5) / 255, 0), 1);
}
