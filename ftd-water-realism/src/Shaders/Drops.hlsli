struct Drop { float3 p; float age; float3 v; float size; float life; uint kind; uint light; float born; }; // kind: 0 torn water, 1 mist, 2 pouring, 3 droplets, 4 thin mist off a wave top; upper bits random. light: sun and sky that reach it

// How much spray hangs where. A coarse box of cells over the sea grid, so that a plume can shade itself.
static const int3 AIR = int3(128, 16, 128); static const float AIR_LOW = 5;
float AirCell() { return Grid.z * Grid.w / AIR.x; }
int AirIndex(float3 p, float2 corner) { int3 i = (int3)floor(float3(p.x - corner.x * Grid.z, p.y - SeaPlane.x + AIR_LOW, p.z - corner.y * Grid.z) / AirCell()); return any(i < 0) || any(i >= AIR) ? -1 : (i.y * AIR.z + i.z) * AIR.x + i.x; }

// Torn water spreads and thins as it flies. The amount of water stays the same, so it fades by growing.
uint Kind(Drop d) { uint k = d.kind & 255; return k == 4 ? 1 : k; }
float VeilSize(Drop d) { float a = saturate(d.age / d.life); return d.born * (Kind(d) == 1 ? 0.8 + 2.6 * sqrt(a) : 0.8 + 2.4 * a); }
float VeilDepth(Drop d) { float a = saturate(d.age / d.life), k = Kind(d) == 1 ? 0.8 / (0.8 + 2.6 * sqrt(a)) : 0.8 / (0.8 + 2.4 * a); return (Kind(d) == 0 ? 1.5 : (d.kind & 255) == 4 ? 0.7 : 0.26) * k * saturate((1 - a) * 2.5) * saturate(d.age * (Kind(d) == 0 ? 12 : 5)); }
