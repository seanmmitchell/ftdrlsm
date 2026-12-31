// The game's wave height (WaveQuery), so that ships float on exactly the sea that is drawn.
StructuredBuffer<float> WaveHash : register(t15);

float WaveNoise(float2 p)
{
    float2 f = floor(p); int2 a = (int2)f & 15, b = a + 1 & 15; p -= f; p = p * p * (3 - 2 * p);
    float top = lerp(WaveHash[a.y * 16 + a.x], WaveHash[a.y * 16 + b.x], p.x), low = lerp(WaveHash[b.y * 16 + a.x], WaveHash[b.y * 16 + b.x], p.x);
    return 2 * lerp(top, low, p.y) - 1;
}

float WaveOctave(float2 p, float chop)
{
    p += WaveNoise(p); p -= 16 * floor(p / 16);
    float2 w = 1 - abs(sin(p)); w += (abs(cos(p)) - w) * w;
    return pow(max(1 - pow(max(w.x * w.y, 1e-9), 0.501), 1e-9), chop);
}

// Height above calm water, without the fade with distance.
float WaveRaw(float2 xz, float time)
{
    float2 q = (xz + WaveDir.zw) * 0.1;
    float2 u = float2(q.x * WaveDir.x - q.y * WaveDir.y, q.x * WaveDir.y + q.y * WaveDir.x);
    const float2x2 turn = { 0.8660254, -0.5, 0.5, 0.8660254 };
    float2 v = mul(turn, u);
    float freq = Wave.y, amp = Wave.x, chop = Wave.z, h = 0;
    for (int i = 0; i < (int)WaveB.z; i++)
    {
        float d = WaveOctave((u + time) * freq, chop), f = freq * 0.7;
        d += WaveB.w > 0.5 ? WaveOctave((v - time) * f, chop) : WaveOctave((v + time * 0.5) * f, chop) * 1.5;
        h += d * amp;
        u = v = mul(turn, u) * WaveB.x;
        freq *= 2; amp *= 0.2; chop += (1 - chop) * 0.2;
    }
    return h - Wave.x * 1.5;
}

float WaveFade(float2 xz) { return exp(-SeaPlane.z * distance(float3(xz.x, SeaPlane.x, xz.y), Eye.xyz)); }
float WaveHeight(float2 xz) { return WaveRaw(xz, Wave.w) * WaveFade(xz) + SeaLevelAt(xz); }
