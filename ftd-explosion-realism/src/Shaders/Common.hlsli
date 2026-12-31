// Shared by every shader. Layouts must match src/Gpu/Inputs.cs, which explains every field.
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
struct Mark { float4 At, Ring, Shock; };   // w = age; radius, height, foam radius, foam; patch radius, strength, seed, size
struct Emitter
{
    float4 At, Way, Speed, Carry, Body, Stuff;
    uint First, Number, Start, Kind, Cloud, Stamp, Seed, Shape;
};

struct Hearth { float4 At, Low, High, Place, Way, Look; }; // what the noise hangs on, sea level; box, first flame; box, flames; first cell in the volume, steps; which way it rises, how fast at the foot; fade, seed, soot, noise per metre
struct Flame { float4 At, Body; };         // foot, height; radius, strength, how far its tip is drawn aside in x and z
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

float3 ScenePoint(float2 pixel, float depth) { float4 q = mul(InvViewProj, float4(pixel * Screen.zw * float2(2, -2) + float2(-1, 1), depth, 1)); return q.xyz / q.w; }
float3 Decode(float3 c) { return Sun.w > 0.5 ? pow(max(c, 0), 2.2) : c; }
float3 Encode(float3 c) { return Sun.w > 0.5 ? pow(max(c, 0), 1 / 2.2) : c; }
// Fire is far brighter than the game's 8-bit picture can show. This keeps its colour instead of clipping it to yellow.
float3 Shoulder(float3 c) { float m = max(c.r, max(c.g, c.b)); if (m <= 0.7) return c; float t = 1 - 0.3 * exp(-(m - 0.7) / 0.9); return lerp(c / m, 1, saturate((m - 1.5) / 14)) * t; }
float Clear(float distance) { float k = distance * abs(Fog.w); return exp(-(Fog.w < 0 ? k * k : k)); }  // how much is seen through the fog
float Dither(float2 p) { return frac(52.9829189 * frac(dot(p, float2(0.06711056, 0.00583715)))); }
