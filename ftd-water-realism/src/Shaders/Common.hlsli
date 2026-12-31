// Shared by every shader. Layouts must match src/Gpu/Inputs.cs.
cbuffer Frame : register(b0)
{
    float4x4 ViewProj, InvViewProj;
    float4 Eye;        // xyz, w = seconds
    float4 Sun;        // xyz towards the sun, w = 1 when output must be gamma encoded
    float4 SunLight;   // rgb, how far under the waves the eye is or 0
    float4 Ambient;    // rgb, light from the sky
    float4 Fog;        // rgb, w = density per metre, negative for squared fog
    float4 Wave;       // amplitude, frequency, chop, time
    float4 WaveB;      // smooth, speed, octaves, opposing
    float4 WaveDir;    // cos, sin, shift x, shift z
    float4 SeaPlane;   // level under the camera, curvature, wave fade per metre, whitecap amount
    float4 Body;       // rgb scattered by the water, w = clarity in metres
    float4 Screen;     // width, height, 1/width, 1/height
    float4 Grid;       // first cell x, z, cell size, cells per side
    float4 GridOld;    // first cell x, z before scrolling, step seconds (while drawing: seconds since the last step), wave depth of the ship-made waves
    float4 Hull;       // centre and radius of what may be reflected
    float4 DryPos, DrySize; // box in which the game removes water, half sizes. w: 1 when the rooms of the ship in it are known
    float4x4 DryTurn;
    float4 Land;       // map of the land: centre x, z, cell size, cells per side, or 0 when there is none near
    float4 Berth;      // the ship in the lead seen from above: way ahead x, z, half width, half length. Its centre is that of Hull
    float4 Sudden;     // x = 1 in a step in which a hull appeared, vanished or was put elsewhere by the game. Then hulls differ from the last step, but nothing moved
};

cbuffer Craft : register(b1)
{
    float4 Right, Up, Ahead;             // axes, w = position
    float4 OldRight, OldUp, OldAhead;    // one step earlier
    float4 Map;        // origin x, z of cell 0, cell size, simulation cells per map cell
    float4 Cells;      // map width, length, simulation width, length
    float4 Push;       // apparent sideways acceleration x, z, effective gravity, step seconds
    float4 Region;     // first sea cell x, z covering the craft. z, w: heights of depth 0 and 1 for BedFromAbove. While drawing, z is the underside of the lowest layer of blocks
    float4 Extent;     // local y minimum and maximum, seconds between old and new axes, spray amount
};

static const float G = 9.81, PI = 3.14159265, EMPTY = -1e6;
static const float DEEP = 4.5; // metres of water over a deck up to which the deck solver decides what lies on it. Beyond that it is simply under the sea

float3 CraftPos() { return float3(Right.w, Up.w, Ahead.w); }
float3 ToWorld(float3 p) { return CraftPos() + Right.xyz * p.x + Up.xyz * p.y + Ahead.xyz * p.z; }
float3 ToWorldOld(float3 p) { return float3(OldRight.w, OldUp.w, OldAhead.w) + OldRight.xyz * p.x + OldUp.xyz * p.y + OldAhead.xyz * p.z; }
float3 ToLocal(float3 w) { w -= CraftPos(); return float3(dot(w, Right.xyz), dot(w, Up.xyz), dot(w, Ahead.xyz)); }

uint Scramble(uint h) { h ^= h >> 16; h *= 0x85ebca6bu; h ^= h >> 13; h *= 0xc2b2ae35u; return h ^ h >> 16; }
uint Seed(uint2 p, uint t) { return Scramble(p.x * 0x9e3779b1u ^ Scramble(p.y * 0x85ebca77u ^ Scramble(t))); }
float Random(inout uint s) { s = s * 747796405u + 2891336453u; uint w = (s >> (s >> 28) + 4 ^ s) * 277803737u; return ((w >> 22 ^ w) & 0xffffff) / 16777216.0; }

float SeaLevelAt(float2 xz) { float2 d = xz - Eye.xz; return SeaPlane.x - dot(d, d) * SeaPlane.y; }

// Scrolling grid that stays put in the world. A world cell always maps to the same texel.
int GridN() { return (int)Grid.w; }
int2 WorldCell(uint2 t) { int2 o = (int2)Grid.xy; return o + ((int2)t - o & GridN() - 1); }
float2 CellCentre(int2 w) { return (w + 0.5) * Grid.z; }
float2 GridUv(float2 xz) { return xz / (Grid.z * Grid.w); }
// 1 well inside the grid, 0 at its rim, so its content never ends in a visible line.
float GridFade(float2 xz)
{
    float2 d = abs(xz / Grid.z - Grid.xy - Grid.w * 0.5) / (Grid.w * 0.5);
    return saturate((1 - max(d.x, d.y)) * 8);
}
