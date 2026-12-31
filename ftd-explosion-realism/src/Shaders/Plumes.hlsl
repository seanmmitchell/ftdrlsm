// Smoke that keeps coming out of something and hangs in the air behind it: missiles, exhausts, funnels, holes, fires. A plume is a chain of
// tubes. Two neighbours are parted by one plane, and everything in them follows from how far a point lies between the two planes,
// so nothing shows where they meet. Noise hangs on the smoke itself and is carried along and spread out by it.
#include "Effects.hlsli"
StructuredBuffer<Puff> Puffs : register(t10); // far to near
Texture2D<float4> Far : register(t8);         // distances of the clouds

struct PlumeV { float4 clip : SV_Position; nointerpolation uint n : N; nointerpolation float3 lampA : LA, lampB : LB; };
//! vs_5_0 PlumeVertex
PlumeV PlumeVertex(uint v : SV_VertexID)
{
    static const uint corners[36] = { 0,2,1, 1,2,3, 4,5,6, 5,7,6, 0,1,4, 1,5,4, 2,6,3, 3,6,7, 0,4,2, 2,4,6, 1,3,5, 3,7,5 }; // z low, z high, y low, y high, x low, x high
    PlumeV o; o.n = v / 36; Puff u = Puffs[o.n]; uint k = corners[v % 36], face = v % 36 / 6, axis = 2 - face / 2; float3 way = u.B.xyz - u.A.xyz; float len = length(way), wide = max(u.A.w, u.B.w); way = len > 1e-4 ? way / len : float3(0, 1, 0);
    float3 right = normalize(cross(way, abs(way.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0))), up = cross(right, way), low = float3(-wide, -wide, -wide), high = float3(wide, wide, len + wide);
    float3 c = lerp(low, high, float3(k & 1, k >> 1 & 1, k >> 2 & 1)), eye = Eye.xyz - u.A.xyz; eye = float3(dot(eye, right), dot(eye, up), dot(eye, way)); o.clip = mul(ViewProj, float4(u.A.xyz + right * c.x + up * c.y + way * c.z, 1));
    if (face & 1 ? eye[axis] > high[axis] : eye[axis] < low[axis]) o.clip = asfloat(0x7fc00000); // the far sides, so it also works from inside
    o.lampA = Lamplight(u.A.xyz); o.lampB = Lamplight(u.B.xyz); return o;
}

struct PlumeO { float4 colour : SV_Target0, far : SV_Target1; };
//! ps_5_0 PlumePixel
PlumeO PlumePixel(PlumeV i)
{
    Puff u = Puffs[i.n]; float2 pixel = min(i.clip.xy * March.y, Screen.xy - 1); float3 end = ScenePoint(pixel, SceneDepth.Load(int3(pixel, 0))) - Eye.xyz, ray = normalize(ScenePoint(pixel, 0.002) - Eye.xyz);
    float3 from = Eye.xyz - u.A.xyz, axis = u.B.xyz - u.A.xyz, way = normalize(axis + 1e-5); float wide = max(u.A.w, u.B.w), near = 0, far = length(end);
    // The ray inside the widest tube, then between the two planes.
    float3 side = from - way * dot(from, way), turn = ray - way * dot(ray, way); float a = dot(turn, turn), b = dot(side, turn), c = dot(side, side) - wide * wide;
    if (a > 1e-6) { float h = b * b - a * c; if (h <= 0) discard; h = sqrt(h); near = max(near, (-b - h) / a); far = min(far, (-b + h) / a); } else if (c > 0) discard;
    float atA = dot(from, u.CutA.xyz), byA = dot(ray, u.CutA.xyz), atB = dot(axis - from, u.CutB.xyz), byB = -dot(ray, u.CutB.xyz); // metres past the first plane and before the second, and how they change along the ray
    if (abs(byA) > 1e-5) { float t = -atA / byA; if (byA > 0) near = max(near, t); else far = min(far, t); } else if (atA < 0) discard;
    if (abs(byB) > 1e-5) { float t = -atB / byB; if (byB > 0) near = max(near, t); else far = min(far, t); } else if (atB < 0) discard;
    if (far <= near) discard;

    int steps = (int)max(u.Look.z, 3); float step = (far - near) / steps, t = near + step * Dither(i.clip.xy + March.z * 5.3), through = 1, walk = 0, grain = u.Look.x; float3 sum = 0;
    float ahead = dot(ray, Sun.xyz) * 0.5 + 0.5; float3 sun = SunLight.rgb * (1.5 + 1.3 * pow(saturate(ahead), 8)), tint = u.Tint.rgb; float fine = grain * 2 * March.y / (Screen.y * length(ViewProj[1].xyz)); // repeats of the noise per pixel, one metre away
    for (int k = 0; k < steps && through > 0.02; k++, t += step)
    {
        float da = max(atA + byA * t, 0), db = max(atB + byB * t, 0), s = da / max(da + db, 1e-4), r = lerp(u.A.w, u.B.w, s); float3 p = from + ray * t, o = (p - axis * s) / r; float q = dot(o, o); if (q >= 1 || Sea.z > 0.5 && Sea.w < 0.5 && u.A.y + p.y < Sea.x) continue;
        float age = lerp(u.RootA.w, u.RootB.w, s), old = saturate(age / u.Tint.w); float3 at = (lerp(u.RootA.xyz, u.RootB.xyz, s) + o * r) * grain; at.y -= age * 0.035; // it rolls on as it hangs
        float soft = saturate(fine * t * 16 - 0.2); // lumps smaller than a pixel would only sparkle
        float bend = Noise.SampleLevel(Wrap, at * 0.55, 0) - 0.5, n1 = lerp(Noise.SampleLevel(Wrap, at + bend * 0.16, 0), 0.5, soft * 0.8), n2 = lerp(Noise.SampleLevel(Wrap, at * 2.6 + bend * 0.3 + 0.37, 0), 0.5, saturate(fine * t * 14 - 0.4)), n = n1 * 0.66 + n2 * 0.34;
        float shape = (1 - q) * 1.30 + 0.22 - (1 - n) * (1.05 + 0.35 * old) + bend * 0.55, dense = saturate(shape * (3.4 - 1.3 * old)) * lerp(u.CutA.w, u.CutB.w, s) * 1.9 * saturate((t - 0.4) / 3) * (u.Look.y > 0 ? smoothstep(0, 1, age * u.Look.w * 0.6) : 1); /* what still glows is hardly smoke yet */ if (dense < 1e-3) continue;
        // How much smoke lies towards the sun: out to the skin of the tube, and one look at the lumps on that side.
        float oS = dot(o, Sun.xyz), out1 = (sqrt(max(oS * oS + 1 - q, 0)) - oS) * r, lump = Noise.SampleLevel(Wrap, at + bend * 0.16 + Sun.xyz * 0.055, 0), relief = lerp(saturate(0.66 + (n1 - lump) * 3.4 + shape * 0.12), 0.72, soft), deep = dense * out1 * (0.35 + 0.5 * lump);
        float3 day = sun * (0.80 * exp(-deep) + 0.26 * exp(-deep * 0.22)) * relief, sky = Ambient.rgb * (0.62 + 0.30 * o.y * saturate(1.5 - q * 0.2)) * (0.45 + 0.55 * relief) * (0.55 + 0.45 * exp(-dense * r * 0.35 * (1 - q)));
        float hot = u.Look.y * exp(-age * u.Look.w) * saturate(1.25 - q); float3 colour = tint * (day + sky + lerp(i.lampA, i.lampB, s) * 0.35) + Glow(900 + 900 * hot) * hot * (0.3 + 1.1 * n);
        float gone = 1 - exp(-dense * step); sum += colour * gone * through; walk += t * gone * through; through *= 1 - gone;
    }
    float seen = 1 - through; if (seen < 0.003) discard; float dist = walk / seen, clear = Clear(dist); float4 cloud = Far.Load(int3(i.clip.xy, 0)); float open = 1 - cloud.w * saturate((dist - cloud.x / max(cloud.w, 1e-3)) / 3 + 0.5);
    PlumeO e; e.colour = float4(lerp(Fog.rgb * seen, sum, clear), seen) * open; e.far = float4(walk, 0, 0, seen) * open; return e;
}
