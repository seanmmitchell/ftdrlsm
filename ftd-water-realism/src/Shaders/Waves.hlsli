// The game's wave height (WaveQuery), so that ships float on exactly the sea that is drawn.
StructuredBuffer<float> WaveHash : register(t15);

float WaveNoise(float2 p)
{
    float2 f = floor(p); int2 a = (int2)f & 15, b = a + 1 & 15; p -= f; p = p * p * (3 - 2 * p);
    float top = lerp(WaveHash[a.y * 16 + a.x], WaveHash[a.y * 16 + b.x], p.x), low = lerp(WaveHash[b.y * 16 + a.x], WaveHash[b.y * 16 + b.x], p.x);
    return 2 * lerp(top, low, p.y) - 1;
}

float WaveOctave(float2 p, float chop, out float ridge)
{
    p += WaveNoise(p); p -= 16 * floor(p / 16);
    float2 c = abs(cos(p)), w = 1 - abs(sin(p)); ridge = min(c.x, c.y); // these waves peak along lines where a cosine is zero
    w += (c - w) * w; return pow(max(1 - pow(max(w.x * w.y, 1e-9), 0.501), 1e-9), chop);
}

// Height above calm water, without the fade with distance. crest: about how many metres it is to the nearest ridge of the longest waves.
float WaveCrest(float2 xz, float time, out float crest)
{
    crest = 1e6;
    float2 q = (xz + WaveDir.zw) * 0.1;
    float2 u = float2(q.x * WaveDir.x - q.y * WaveDir.y, q.x * WaveDir.y + q.y * WaveDir.x);
    const float2x2 turn = { 0.8660254, -0.5, 0.5, 0.8660254 };
    float2 v = mul(turn, u);
    float freq = Wave.y, amp = Wave.x, chop = Wave.z, h = 0;
    for (int i = 0; i < (int)WaveB.z; i++)
    {
        float f = freq * 0.7, one, two, d = WaveOctave((u + time) * freq, chop, one);
        d += WaveB.w > 0.5 ? WaveOctave((v - time) * f, chop, two) : WaveOctave((v + time * 0.5) * f, chop, two) * 1.5;
        if (i == 0) crest = min(one / freq, two / f) * 10;
        h += d * amp;
        u = v = mul(turn, u) * WaveB.x;
        freq *= 2; amp *= 0.2; chop += (1 - chop) * 0.2;
    }
    return h - Wave.x * 1.5;
}
float WaveRaw(float2 xz, float time) { float crest; return WaveCrest(xz, time, crest); }

float WaveFade(float2 xz) { return exp(-SeaPlane.z * distance(float3(xz.x, SeaPlane.x, xz.y), Eye.xyz)); }
float WaveHeight(float2 xz) { return WaveRaw(xz, Wave.w) * WaveFade(xz) + SeaLevelAt(xz); }
