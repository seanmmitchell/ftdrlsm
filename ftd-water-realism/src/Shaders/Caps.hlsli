// Where the wind breaks the tops of the waves. Needs Foam and Wrap.
float2 WindWay() { return -normalize(float2(WaveDir.x + WaveDir.y, WaveDir.x - WaveDir.y)); }
float2 AlongWind(float2 xz) { float2 w = WindWay(); return float2(dot(xz, w) * 0.35, dot(xz, float2(-w.y, w.x))); }
// Whether the game's waves are steep enough to break as a whole. A long gentle swell is not, however high it is: there
// only the very highest tops turn white, besides the wind's own short waves. More would look like patches on flat water.
float Steep() { return saturate((Wave.x * Wave.y - 0.7) / 1.1); }
// 1 on seas as high as houses. There the top tenth of a wave is a whole hillside. What breaks is still only the last few metres.
// Long waves have fewer and rounder ridges, so on them this comes in more slowly and the line is wider and has fewer gaps.
float Long() { return saturate((0.8 - Wave.y) / 0.5); }
float Giant() { return saturate((Wave.x - 3) / 4) * (1 - 0.5 * Long() * saturate((18 - Wave.x) / 9)); }
// x: water that breaks right now, y: the lace it leaves behind. Heights spread alike in every wave setup (in amplitudes: half
// of the sea lies below 0, a tenth above 0.75 to 0.9), so this breaks a few percent of the sea in all of them.
// crest: metres to the ridge, see WaveCrest. blur: metres that a line needs to show at this distance.
float2 Whitecaps(float raw, float steep, float2 xz, float crest, float blur)
{
    // Two sizes of gusts. Long gentle swell breaks too when it blows this hard, only less than short steep waves.
    float patchy = Foam.SampleLevel(Wrap, AlongWind(xz) / 97 + Eye.w * 0.002, 1).g * 0.55 + Foam.SampleLevel(Wrap, xz / 37 - WindWay() * Eye.w * 0.05, 1).g * 0.45;
    float high = raw / max(Wave.x, 0.2) + min(max(steep - 0.35, 0) * 0.5, 0.2);
    float wind = SeaPlane.w, gentle = 1 - Steep(), least = lerp(1.05, 0.45, wind) + 0.09 * gentle; // more wind breaks more waves, but every breaker is white
    float2 caps = float2(saturate(wind * 5) * smoothstep(least, least + 0.35, high) * saturate((patchy - 0.45 - 0.03 * gentle) * 9), wind * saturate(high * 0.9 + 0.1) * saturate((patchy - 0.40) * 4));
    float giant = Giant(); [branch] if (giant <= 0) return caps;
    // A line along the ridge, torn at its lower side, and rags of foam that run down from it.
    float far = Long(), wide = (0.9 + 0.13 * Wave.x) * (1 + 0.8 * far), rag = Foam.SampleLevel(Wrap, xz / 31, 1).g * 0.55 + Foam.SampleLevel(Wrap, xz / 8.3, 1).g * 0.45 - 0.5, off = crest + rag * wide * 3;
    float tall = smoothstep(least - 0.40, least + 0.05, high), broken = saturate(wind * 5) * tall * (1 - smoothstep(wide * 0.4, wide + blur, off)) * saturate((patchy - 0.40 + 0.06 * far) * 8) * wide / (wide + 0.5 * blur);
    float below = saturate(1 - off / (min(wide * 5, 6 / Wave.y) + blur)), lace = wind * max(tall * below * below * saturate((patchy - 0.36 + 0.06 * far) * 6) * (1.5 + 0.5 * far), 0.5 * saturate(high * 0.6 + 0.3) * saturate((patchy - 0.46) * 5));
    return lerp(caps, float2(broken, lace), giant);
}
float Whitecap(float raw, float steep, float2 xz, float crest) { return Whitecaps(raw, steep, xz, crest, 0).x; }
