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

// One view ray and the tube it goes through.
struct Line { float3 from, ray, axis; float atA, byA, atB, byB, fine, step; }; // metres past the first plane and before the second, and how they change along the ray; repeats of the noise per pixel one metre away, and metres per step
// What is at one point of it. s: share of the way between the planes, r: radius there, o: place in radii, q: its square. shape above 0 is smoke.
struct Bit { float s, r, q, age, bend, n1, n, soft, shape, old; float3 o, at; };
Bit Look(Puff u, Line l, float t)
{
    Bit b = (Bit)0; float da = max(l.atA + l.byA * t, 0), db = max(l.atB + l.byB * t, 0); b.s = da / max(da + db, 1e-4); b.r = lerp(u.A.w, u.B.w, b.s); float3 p = l.from + l.ray * t; b.o = (p - l.axis * b.s) / b.r; b.q = dot(b.o, b.o); b.shape = -0.05; if (b.q >= 1 || Sea.z > 0.5 && Sea.w < 0.5 && u.A.y + p.y < Sea.x) return b;
    b.age = lerp(u.RootA.w, u.RootB.w, b.s); b.old = saturate(b.age / u.Tint.w); b.at = (lerp(u.RootA.xyz, u.RootB.xyz, b.s) + b.o * b.r) * u.Look.x; b.at.y -= b.age * 0.035; // it rolls on as it hangs
    // How far apart the samples are here, by the rule of SortPlumes. Asked of the point and not of the piece, or the lumps would change all at once where two pieces meet. Which: share of the steps that the budget leaves, most steps.
    float want = clamp(4 + 0.1 * b.r * u.Look.x / (l.fine * max(t, b.r)), 4, asfloat(Which.y)), vague = u.Look.x * max(2 * b.r / max(min(want, 8), want * asfloat(Which.x)), l.step);
    b.soft = max(saturate(l.fine * t * 16 - 0.2), saturate(vague * 3.5 - 0.35)); // lumps smaller than a pixel would only sparkle, and those finer than a step show as grain
    b.bend = Noise.SampleLevel(Wrap, b.at * 0.55, 0) - 0.5; b.n1 = lerp(Noise.SampleLevel(Wrap, b.at + b.bend * 0.16, 0), 0.5, b.soft * 0.8); float n2 = lerp(Noise.SampleLevel(Wrap, b.at * 2.6 + b.bend * 0.3 + 0.37, 0), 0.5, max(saturate(l.fine * t * 14 - 0.4), saturate(vague * 9 - 0.35))); b.n = b.n1 * 0.66 + n2 * 0.34;
    b.shape = (1 - b.q) * 1.30 + 0.22 - (1 - b.n) * (1.05 + 0.35 * b.old) + b.bend * 0.55; return b;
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

    // As many steps as the ray has smoke to cross: Look.z of them for the whole width. Its pieces share a ray, so together they do not cost more than one that is as long. Never more than Look.z: along a missile trail a piece is many times as long as it is wide.
    int steps = (int)max(ceil(u.Look.z * min((far - near) / (2 * wide), 1)), 3); float step = (far - near) / steps, first = step * Dither(i.clip.xy + March.z * 5.3), t = near, last = near, through = 1, walk = 0, seen = 0; float3 sum = 0; bool inside = false; float4 was = 0; // light and thickness at the last sample. The mean of two neighbours counts for the way between them, so it hardly matters where a ray began. The first and the last one lie on the ends, where the next piece goes on
    Line l; l.from = from; l.ray = ray; l.axis = axis; l.atA = atA; l.byA = byA; l.atB = atB; l.byB = byB; l.fine = u.Look.x * 2 * March.y / (Screen.y * length(ViewProj[1].xyz)); l.step = (far - near) > 2 * wide ? step : 0;
    float ahead = dot(ray, Sun.xyz) * 0.5 + 0.5; float3 sun = SunLight.rgb * (1.5 + 1.3 * pow(saturate(ahead), 8)), tint = u.Tint.rgb;
    float4 cloud = Far.Load(int3(i.clip.xy, 0)); float middle = cloud.x / max(cloud.w, 1e-3), blur = 4 + 3 * cloud.z / max(cloud.w, 1e-3) + step; // the smoke of a blast has no sharp front, so a plume sinks into it over some metres, more where that smoke is thin
    for (int k = 0; k <= steps + 1 && through > 0.02; k++)
    {
        t = k == 0 ? near : min(near + first + step * (k - 1), far); Bit b = Look(u, l, t); bool now = b.shape > 0; float from2 = last, to = t; float4 is = 0;
        // Find where the ray went in or came out. Without this every pixel does so at another depth, which shows as a pattern on the smoke.
        if (k > 0 && now != inside) { float lo = now ? last : t, hi = now ? t : last; for (int j = 0; j < 4; j++) { float mid = (lo + hi) * 0.5; if (Look(u, l, mid).shape > 0) hi = mid; else lo = mid; } if (now) from2 = hi; else to = hi; }
        if (now)
        {
            float dense = saturate(b.shape * (3.4 - 1.3 * b.old)) * lerp(u.CutA.w, u.CutB.w, b.s) * 1.9 * saturate((t - 0.4) / clamp(2 + 2.5 * b.r, 3, 14)) /* wide smoke is a wall before the eye, a thin trail is not */ * (u.Look.y > 0 ? smoothstep(0, 1, b.age * u.Look.w * 0.6) : 1); // what still glows is hardly smoke yet
            // How much smoke lies towards the sun: out to the skin of the tube, and one look at the lumps on that side.
            float oS = dot(b.o, Sun.xyz), out1 = (sqrt(max(oS * oS + 1 - b.q, 0)) - oS) * b.r, lump = Noise.SampleLevel(Wrap, b.at + b.bend * 0.16 + Sun.xyz * 0.055, 0), relief = lerp(saturate(0.66 + (b.n1 - lump) * 3.4 + b.shape * 0.12), 0.72, b.soft), deep = dense * out1 * (0.35 + 0.5 * lump);
            float3 day = sun * (0.80 * exp(-deep) + 0.26 * exp(-deep * 0.22)) * relief, sky = Ambient.rgb * (0.62 + 0.30 * b.o.y * saturate(1.5 - b.q * 0.2)) * (0.45 + 0.55 * relief) * (0.55 + 0.45 * exp(-dense * b.r * 0.35 * (1 - b.q)));
            float hot = u.Look.y * exp(-b.age * u.Look.w) * saturate(1.25 - b.q); is = float4(tint * (day + sky + lerp(i.lampA, i.lampB, b.s) * 0.35) + Glow(900 + 900 * hot) * hot * (0.3 + 1.1 * b.n), 1) * dense;
        }
        float4 mean = (was + is) * 0.5; float span = to - from2, gone = (1 - exp(-mean.a * span)) * through, at = (from2 + to) * 0.5, open = gone * (1 - cloud.w * smoothstep(-0.5, 0.5, (at - middle) / blur)); // the cloud hides what lies behind it, step by step
        sum += mean.rgb / max(mean.a, 1e-4) * open; walk += at * open; seen += open; through -= gone; was = is; inside = now; last = t;
    }
    if (seen < 0.003) discard; PlumeO e; e.colour = float4(lerp(Fog.rgb * seen, sum, Clear(walk / seen)), seen); e.far = float4(walk, 0, 0, seen); return e;
}
