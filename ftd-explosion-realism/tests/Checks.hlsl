// Small shaders of the tests, compiled when they run. Touch uses every shared layout once, so that all of them can be looked up in the compiled code.
#include "../src/Shaders/Common.hlsli"
RWStructuredBuffer<Parcel> AllParcels : register(u0);
RWStructuredBuffer<Spark> AllSparks : register(u1);
RWStructuredBuffer<float4> Told : register(u2);
StructuredBuffer<Puff> AllPuffs : register(t10);
[numthreads(1, 1, 1)] void Touch(uint3 id : SV_DispatchThreadID)
{
    AllParcels[0].age = AllSparks[0].age; Told[0] = Eye + Clouds[id.x].Origin + Lamps[id.x].At + Fronts[id.x].At + Marks[id.x].At + Emitters[id.x].At + Hearths[id.x].At + Flames[id.x].At + AllPuffs[id.x].A + Which.x;
}

RWTexture3D<float4> Solid : register(u3);
RWByteAddressBuffer Words : register(u4);
[numthreads(1, 1, 1)] void WriteVolume(uint3 id : SV_DispatchThreadID) { Solid[id] = float4(id, 1); }
[numthreads(1, 1, 1)] void WriteWords(uint3 id : SV_DispatchThreadID) { uint was; Words.InterlockedAdd(id.x * 4, id.x * 3 + 1, was); }
Texture2D<float4> From : register(t0);
[numthreads(1, 1, 1)] void ReadTarget(uint3 id : SV_DispatchThreadID) { Told[0] = From.Load(int3(1, 1, 0)); }

struct Two { float4 a : SV_Target0, b : SV_Target1; };
Two TwoPixel(float4 at : SV_Position) { Two o; o.a = float4(0.3, 0.2, 0.1, 0.6); o.b = float4(at.x * 0.01, 0, 0, 0.5); return o; }

// Sky over a flat sea at height 0, which writes depth, as both seas of the game do.
struct Ground { float4 colour : SV_Target; float depth : SV_Depth; };
Ground GroundPixel(float4 at : SV_Position)
{
    float3 ray = normalize(ScenePoint(at.xy, 0.5) - Eye.xyz); Ground o; o.depth = 0; o.colour = float4(Encode(float3(0.35, 0.45, 0.6)), 1); if (ray.y * Eye.y >= 0) return o;
    float4 c = mul(ViewProj, float4(Eye.xyz - ray * (Eye.y / ray.y), 1)); o.depth = c.z / c.w; o.colour = float4(Encode(float3(0.03, 0.08, 0.10)), 1); return o;
}
