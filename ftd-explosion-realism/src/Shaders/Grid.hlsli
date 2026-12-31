// The 3D textures that hold the clouds. Boxes: low and high corner of each cloud's grid, relative to its origin. After those of all
// clouds, two more for each: middle and radius of its rolling cap when the grid was built, and how fast that moves.
Texture3D<float4> Atlas : register(t0);     // extinction per metre: all, times heat, times white, times dust
Texture3D<float4> LightMap : register(t1);  // half as fine: gas towards the sun, towards the sky, glow of its own fire, light of lamps
Texture3D<float> Noise : register(t2);      // repeats
StructuredBuffer<float4> Boxes : register(t3);
SamplerState Smooth : register(s0), Wrap : register(s1);

// Texture coordinate of a point in a cloud's grid, kept away from the neighbours. unit: 0 to 1 within the box.
float3 AtlasAt(Cloud c, float3 unit)
{
    float3 size; Atlas.GetDimensions(size.x, size.y, size.z);
    return (c.Place.xyz + clamp(unit * c.Place.w, 1, c.Place.w - 1)) / size;
}
// Between two builds the old grid glides on with its cap, so nobody sees that it is old.
float3 Glide(uint slot, Cloud c) { return Boxes[MOST_CLOUDS * 2 + slot * 2 + 1].xyz * c.Build.w; }
