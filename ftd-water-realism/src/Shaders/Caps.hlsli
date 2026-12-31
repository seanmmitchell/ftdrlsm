// Where the wind breaks the tops of the waves. Needs Foam and Wrap.
float2 WindWay() { return -normalize(float2(WaveDir.x + WaveDir.y, WaveDir.x - WaveDir.y)); }
float2 AlongWind(float2 xz) { float2 w = WindWay(); return float2(dot(xz, w) * 0.35, dot(xz, float2(-w.y, w.x))); }
// Whether the game's waves are steep enough to break as a whole. A long gentle swell is not, however high it is: there
// only the very highest tops turn white, besides the wind's own short waves. More would look like patches on flat water.
float Steep() { return saturate((Wave.x * Wave.y - 0.7) / 1.1); }
// x: water that breaks right now, y: the lace it leaves behind. Heights spread alike in every wave setup (in amplitudes: half
// of the sea lies below 0, a tenth above 0.75 to 0.9), so this breaks a few percent of the sea in all of them.
float2 Whitecaps(float raw, float steep, float2 xz)
{
    // Two sizes of gusts. Long gentle swell breaks too when it blows this hard, only less than short steep waves.
    float patchy = Foam.SampleLevel(Wrap, AlongWind(xz) / 97 + Eye.w * 0.002, 1).g * 0.55 + Foam.SampleLevel(Wrap, xz / 37 - WindWay() * Eye.w * 0.05, 1).g * 0.45;
    float high = raw / max(Wave.x, 0.2) + min(max(steep - 0.35, 0) * 0.5, 0.2);
    float wind = SeaPlane.w, gentle = 1 - Steep(), least = lerp(1.05, 0.45, wind) + 0.09 * gentle; // more wind breaks more waves, but every breaker is white
    return float2(saturate(wind * 5) * smoothstep(least, least + 0.35, high) * saturate((patchy - 0.45 - 0.03 * gentle) * 9), wind * saturate(high * 0.9 + 0.1) * saturate((patchy - 0.40) * 4));
}
float Whitecap(float raw, float steep, float2 xz) { return Whitecaps(raw, steep, xz).x; }
