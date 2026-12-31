// What stands in the way of the waves: hulls and land. Needs LandMap and Wrap, WindWay from Caps.hlsli.
float LandAt(float2 xz) { float2 d = abs(xz - Land.xy); return max(d.x, d.y) > Land.z * (Land.w * 0.5 - 4) ? -60 : LandMap.SampleLevel(Wrap, xz / (Land.z * Land.w), 0); } // metres above calm water
// The game's waves only have a height. This is how the water in them moves: forward in crests, back in troughs, and a drift with the wind.
float2 WaveFlow(float raw) { return WindWay() * (raw * 0.85 + Wave.x * 0.18); }
float HullBlock(float depth) { return saturate((depth - 0.5) * 0.5); }
float LandBlock(float land, float surface) { return saturate((land - surface + 1.2) / 1.2); }
