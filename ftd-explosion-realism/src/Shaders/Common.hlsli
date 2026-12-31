// Shared by every shader. Layouts must match src/Gpu/Inputs.cs, and that of Swell src/Gpu/Swell.cs. They explain every field. Parcel and Spark are known only here.
cbuffer Frame : register(b0)
{
    float4x4 ViewProj, InvViewProj;
    float4 Eye;        // xyz, w = seconds
    float4 Sun;        // towards the sun, w = 1 when output must be gamma encoded
    float4 SunLight, Ambient;
    float4 Fog;        // rgb, w = density per metre, negative for squared
    float4 Wind;       // m/s, w = humidity
    float4 Sea;        // level, wave amplitude, there is a sea, camera is under it
    float4 Step;       // seconds, parcels, sparks, scratch cells
    float4 March;      // steps, divisor, picture mod 64, clouds to draw
    float4 Count;      // lamps, fronts, marks, emitters
    float4 Screen;     // width, height, 1/width, 1/height
};

struct Cloud
{
    float4 Origin;     // w = age
    float4 Place;      // first cell in the atlas, cells per side
    float4 Look;       // size, stamp, fade, seed
    float4 Tint;       // dust colour, w = reach
    float4 Floor;      // lift, height of the surface below, its kind, warmth of the rising cap
    float4 Build;      // first scratch cell or -1, steps, n-th slot from far to near, seconds since rebuilt
};
struct Lamp { float4 At, Light; };         // w = reach; rgb, w = glare radius
struct Front { float4 At, Wave, Side; };   // w = radius; old radius, strength, thickness, mist; half space, seed
struct Mark { float4 At, Ring, Shock; };   // w = age; radius, height, foam radius, foam; patch radius, strength, packed shift of the origin, size
struct Emitter
{
    float4 At, Way, Speed, Carry, Body, Stuff;
    uint First, Number, Start, Kind, Cloud, Stamp, Seed, Shape;
};

struct Hearth { float4 At, Low, High, Place, Way, Look; }; // what the noise hangs on, sea level; box, first flame; box, flames; first cell in the volume, steps; which way it rises, how fast at the foot; fade, seed, soot, noise per metre
struct Flame { float4 At, Body; };         // foot, height; radius, strength, how far its tip is drawn aside in x and z
struct Swell { float4 Form, Turn, Now, Old; }; // strength, waves per 10 m, how pointed, how much finer the next layer; cosine and sine of the way, layers, two sets run against each other; added to x and z, clock, level; the same at the last picture, w: how round the planet is
struct Puff { float4 A, B, CutA, CutB, RootA, RootB, Look, Tint; }; // w: radius; w: light swallowed per metre; w: age; noise per metre, glow, steps, how fast the glow fades; w: how long it lasts

#define MOST_CLOUDS 64
cbuffer CloudList : register(b1) { Cloud Clouds[MOST_CLOUDS]; };
cbuffer LampList : register(b2) { Lamp Lamps[8]; };
cbuffer FrontList : register(b3) { Front Fronts[8]; };
cbuffer MarkList : register(b4) { Mark Marks[16]; };
cbuffer EmitterList : register(b5) { Emitter Emitters[64]; };
cbuffer PassData : register(b6) { uint4 Which; };   // of one dispatch or draw, for example the cloud
cbuffer HearthList : register(b7) { Hearth Hearths[24]; };
cbuffer FlameList : register(b8) { Flame Flames[24 * 32]; };
cbuffer SwellNow : register(b9) { Swell Tide; };
cbuffer SwellNoise : register(b10) { float4 Lattice[64]; };

#define SMOKE 0
#define WISP 1
#define EMBER 8
#define SHARD 9
#define DROP 10
#define GRIT 11
#define BALL 0
#define RING 1
#define TRAIL 2
#define KICK 3

struct Parcel      // 64 bytes. A lump of gas that carries soot, steam, dust and heat
{
    float3 p; float age;   // relative to the cloud. A negative age waits to be born
    float3 v; float life;  // life 0: free
    float size, heat, mass; uint mix;  // heat below 0 is weight. mix: white in bits 0-7, dust in 8-15, how fast it cools in 16-23 (smoke) or place in the ribbon (wisps)
    uint tag, seed; float2 light;      // light: sun and sky for wisps; brake (1/s) and metres to swell for smoke
};
struct Spark       // 48 bytes. Something solid or wet that flies
{
    float3 p; float age;
    float3 v; float life;
    float size, heat; uint tag, seed;
};
uint Tag(uint cloud, uint kind, uint stamp) { return cloud | kind << 8 | stamp << 16; }
uint CloudOf(uint tag) { return tag & 255; }
uint KindOf(uint tag) { return tag >> 8 & 255; }
bool Current(uint tag) { Cloud c = Clouds[CloudOf(tag)]; return c.Place.w > 0 && (tag >> 16) == (uint)c.Look.y; } // the slot still belongs to the same cloud

static const float G = 9.81, PI = 3.14159265;

uint Scramble(uint h) { h ^= h >> 16; h *= 0x85ebca6bu; h ^= h >> 13; h *= 0xc2b2ae35u; return h ^ h >> 16; }
uint Seed(uint2 p, uint t) { return Scramble(p.x * 0x9e3779b1u ^ Scramble(p.y * 0x85ebca77u ^ Scramble(t))); }
float Random(inout uint s) { s = s * 747796405u + 2891336453u; uint w = (s >> (s >> 28) + 4 ^ s) * 277803737u; return ((w >> 22 ^ w) & 0xffffff) / 16777216.0; }
// A direction within the cone around a unit vector. spread: 1 - cosine of the widest angle.
float3 Aim(float3 way, float spread, inout uint s)
{
    float c = 1 - Random(s) * spread, r = sqrt(max(1 - c * c, 0)), a = Random(s) * 2 * PI;
    float3 u = normalize(cross(way, abs(way.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0))), w = cross(u, way);
    return way * c + (u * cos(a) + w * sin(a)) * r;
}

// ---- waves of the sea ----
// The game's own formula, so that spray and drops meet the surface that is drawn. SwellShape in Gpu/Swell.cs is the same for the processor.
float Lump(float2 p)
{
    float2 f = floor(p); int2 a = (int2)f & 15, b = a + 1 & 15; p -= f; p = p * p * (3 - 2 * p); int4 n = int4(a.x, b.x, a.x, b.x) + int4(a.y, a.y, b.y, b.y) * 16;
    float4 v = float4(Lattice[n.x >> 2][n.x & 3], Lattice[n.y >> 2][n.y & 3], Lattice[n.z >> 2][n.z & 3], Lattice[n.w >> 2][n.w & 3]); v.xy = lerp(v.xz, v.yw, p.x); return 2 * lerp(v.x, v.y, p.y) - 1;
}
float Crests(float2 p, float sharp) { p += Lump(p); p -= 16 * floor(p / 16); float2 w = 1 - abs(sin(p)); w += (abs(cos(p)) - w) * w; return pow(max(1 - pow(max(w.x * w.y, 1e-9), 0.501), 1e-9), sharp); }
// Height of the water in the world. when: 0 as the last picture was taken, 1 now.
float SeaAt(float2 at, float when)
{
    if (Tide.Form.x <= 0) return Sea.x;
    float2 away = at - Eye.xz; float calm = Tide.Now.w - dot(away, away) * Tide.Old.w, many = Tide.Form.y, tall = Tide.Form.x, sharp = Tide.Form.z, h = 0; float3 own = lerp(Tide.Old.xyz, Tide.Now.xyz, when);
    const float2x2 turn = { 0.8660254, -0.5, 0.5, 0.8660254 }; float2 u = mul(float2x2(Tide.Turn.x, -Tide.Turn.y, Tide.Turn.y, Tide.Turn.x), (at + own.xy) * 0.1), v = mul(turn, u);
    [loop] for (int i = 0; i < (int)Tide.Turn.z; i++)
    {
        h += tall * (Crests((u + own.z) * many, sharp) + (Tide.Turn.w > 0.5 ? Crests((v - own.z) * many * 0.7, sharp) : Crests((v + own.z * 0.5) * many * 0.7, sharp) * 1.5));
        u = v = mul(turn, u) * Tide.Form.w; many *= 2; tall *= 0.2; sharp += (1 - sharp) * 0.2;
    }
    return calm + (h - Tide.Form.x * 1.5) * exp(-5.0 / 1200 * length(float3(away.x, calm - Eye.y, away.y)));
}
bool Wavy(Cloud c) { return c.Floor.z == 1 && Tide.Form.x > 0; }
// How far up the water takes along what hangs over it.
float Hold(Cloud c) { return 1.5 + 0.35 * c.Look.x; }
// Height of what is under this place, relative to the cloud. High above all waves nobody needs to know it exactly.
float Under(Cloud c, float3 at, float when)
{
    if (!Wavy(c)) return c.Floor.y; if (at.y + c.Origin.y > Tide.Now.w + 3 + 2.25 * Tide.Form.x + 6 * Hold(c)) return Tide.Now.w - c.Origin.y;
    return SeaAt(at.xz + c.Origin.xz, when) - c.Origin.y;
}
// The water below rose by so much. What lies on it goes along, what is high above does not, and nothing overtakes what is between.
float Ride(float high, float rise, float hold) { if (high <= 0) return high; float near = exp(-high / hold); return high + hold * log(near + (1 - near) * exp(-rise / hold)); }
// Thrown water, and the fire of a blast that touches the sea. Not the smoke of a deck: the wave below that is only in the formula.
bool Rides(Cloud c, float heat) { return Wavy(c) && (heat < 0 || c.Floor.y > -0.6 * c.Look.x); }
// A splash starts on the slope that is there, not on a level plane through the middle of the blast.
float Afloat(Cloud c, float3 at, float2 middle, float heat)
{
    if (!Rides(c, heat)) return at.y; float a = Under(c, float3(middle.x, at.y, middle.y), 1), b = Under(c, at, 1); return b + Ride(at.y - a, b - a, Hold(c));
}

float3 ScenePoint(float2 pixel, float depth) { float4 q = mul(InvViewProj, float4(pixel * Screen.zw * float2(2, -2) + float2(-1, 1), depth, 1)); return q.xyz / q.w; }
float3 Decode(float3 c) { return Sun.w > 0.5 ? pow(max(c, 0), 2.2) : c; }
float3 Encode(float3 c) { return Sun.w > 0.5 ? pow(max(c, 0), 1 / 2.2) : c; }
// Fire is far brighter than the game's 8-bit picture can show. This keeps its colour instead of clipping it to yellow.
float3 Shoulder(float3 c) { float m = max(c.r, max(c.g, c.b)); if (m <= 0.7) return c; float t = 1 - 0.3 * exp(-(m - 0.7) / 0.9); return lerp(c / m, 1, saturate((m - 1.5) / 14)) * t; }
float Clear(float distance) { float k = distance * abs(Fog.w); return exp(-(Fog.w < 0 ? k * k : k)); }  // how much is seen through the fog
float Dither(float2 p) { return frac(52.9829189 * frac(dot(p, float2(0.06711056, 0.00583715)))); }
