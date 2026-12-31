// Small shaders of the tests, compiled when they run. Touch uses every shared layout once, so that all of them can be looked up in the compiled code.
#include "../src/Shaders/Common.hlsli"
RWStructuredBuffer<Parcel> AllParcels : register(u0);
RWStructuredBuffer<Spark> AllSparks : register(u1);
RWStructuredBuffer<float4> Told : register(u2);
StructuredBuffer<Puff> AllPuffs : register(t10);
[numthreads(1, 1, 1)] void Touch(uint3 id : SV_DispatchThreadID)
{
    AllParcels[0].age = AllSparks[0].age; Told[0] = Eye + Clouds[id.x].Origin + Lamps[id.x].At + Fronts[id.x].At + Marks[id.x].At + Emitters[id.x].At + Hearths[id.x].At + Flames[id.x].At + AllPuffs[id.x].A + Which.x + Tide.Form + Lattice[id.x];
}

// Water heights at 64 places, now and at the last picture.
[numthreads(64, 1, 1)] void AskSea(uint3 id : SV_DispatchThreadID) { float2 at = float2(id.x % 8 * 23.7 - 90, id.x / 8 * 31.3 - 100); Told[id.x] = float4(at, SeaAt(at, 1), SeaAt(at, 0)); }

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
// Or over steep waves made of triangles 2 m wide, as the mesh of a real sea is.
float Heave(float2 i) { return Sea.y * sin(i.x * 0.9 + i.y * 0.55) * (0.7 + 0.3 * sin(i.y * 1.3)); }
float Height(float2 at) { float2 i = floor(at / 2), f = at / 2 - i; float a = Heave(i), b = Heave(i + float2(1, 0)), c = Heave(i + float2(0, 1)), d = Heave(i + 1); return f.x + f.y < 1 ? a + (b - a) * f.x + (c - a) * f.y : d + (c - d) * (1 - f.x) + (b - d) * (1 - f.y); }
Ground GroundPixel(float4 at : SV_Position)
{
    if (Sea.y > 0 && Eye.y > Height(Eye.xz))
    {
        float3 way = normalize(ScenePoint(at.xy, 0.5) - Eye.xyz); Ground w; w.depth = 0; w.colour = float4(Encode(float3(0.35, 0.45, 0.6)), 1); 
        float t = way.y < 0 ? max((Eye.y - Sea.y) / -way.y, 0) : 0, step = 0.1; bool hit = way.y < -0.02; [loop] for (int k = 0; k < 900; k++, t += step) { float3 p = Eye.xyz + way * t; if (way.y >= 0 && p.y > Sea.y) break; if (p.y < Height(p.xz)) { float low = t - step, high = t; [loop] for (int j = 0; j < 12; j++) { float mid = (low + high) * 0.5; p = Eye.xyz + way * mid; if (p.y < Height(p.xz)) high = mid; else low = mid; } t = high; hit = true; break; } }
        if (!hit) return w;
        float4 q = mul(ViewProj, float4(Eye.xyz + way * t, 1)); w.depth = q.z / q.w; w.colour = float4(Encode(float3(0.03, 0.08, 0.10)), 1); return w;
    }
    float3 ray = normalize(ScenePoint(at.xy, 0.5) - Eye.xyz); Ground o; o.depth = 0; o.colour = float4(Encode(float3(0.35, 0.45, 0.6)), 1); if (ray.y * Eye.y >= 0) return o;
    float4 c = mul(ViewProj, float4(Eye.xyz - ray * (Eye.y / ray.y), 1)); o.depth = c.z / c.w; o.colour = float4(Encode(float3(0.03, 0.08, 0.10)), 1); return o;
}
