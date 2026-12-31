using System.Numerics;
using FtdExplosionRealism.Core;
using FtdExplosionRealism.Gpu;

/// <summary>One blast of a scene. Hit: how far blocks die around it, 0.05 s later as in the game. Grow: its true size, known one step later, as for magazines.</summary>
sealed record Shot(float Time, Blast Blast, float Hit = 0f, float Grow = 0f)
{
    public int Id; public bool Shown, Broken, Grown; public VentFinder? Finder;
}

/// <summary>What goes off where, and from where it is seen.</summary>
sealed class Scene
{
    public const string All = "air,big,breach,sea,deep,volley,fight,barrage,deck,magazine,sealed,land,night,inside,burning,blaze,burningnight,ember,salvo,generator,funnel,jet,pieces";
    public readonly List<Shot> Shots = []; public readonly List<F4> Burning = []; public readonly List<Func<float, (bool on, V3 at, V3 gas, Smoke smoke)>> Smokes = []; public Ship? Ship; public Vector3 Eye, Look; public string Light = "noon"; public bool Sea = true;
    public readonly float Size;

    /// <param name="size">Of the largest blast, 0 for the usual one of the scene.</param>
    public Scene(string name, float size, uint seed, Cause? cause)
    {
        float s = Size = size > 0f ? size : name switch { "air" => 4f, "breach" or "night" => 8f, "deck" => 7f, "volley" => 6f, "fight" => 18f, "barrage" => 10f, "land" => 10f, "sea" or "deep" => 10f, _ => 14f };
        Blast At(float x, float y, float z, float of, uint n, Contact contact = Contact.Free, V3 normal = default) => new() { At = new V3(x, y, z), Size = of, Seed = seed + n * 7919u, OverSea = Sea ? y : Blast.Nothing, OverLand = Sea ? Blast.Nothing : y, Normal = normal, Contact = contact, Cause = cause ?? Cause.Shell, Matter = Sea ? Matter.Metal : Matter.Earth,
            Medium = !Sea ? y < of * 0.5f ? Medium.Ground : Medium.Air : y < -0.15f * of ? Medium.Deep : y < of * 0.4f && contact == Contact.Free ? Medium.Sea : Medium.Air };
        // Eye: seen from this side, so many sizes away, at this height. Look: this high above the blast.
        void View(V3 at, float away, float height, float up) { Eye = new(at.X + away * s * 0.92f, height, at.Z - away * s * 0.39f); Look = new(at.X, at.Y + up * s, at.Z); }
        V3 starboard = new(1f, 0f, 0f);
        switch (name)
        {
            case "air": case "big": Shots.Add(new(0f, At(0, 25, 0, s, 0))); View(new(0, 25, 0), name == "air" ? 7f : 5.5f, 25f - s * 0.2f, 0.7f); break;
            case "sea": Shots.Add(new(0f, At(0, 0.5f, 0, s, 0))); View(default, 6f, 7f, 1.3f); break;
            case "deep": Shots.Add(new(0f, At(0, -0.6f * s, 0, s, 0))); View(default, 6f, 9f, 0.9f); break;
            case "land": Sea = false; Shots.Add(new(0f, At(0, 0.5f, 0, s, 0, normal: V3.Up))); View(default, 5.5f, 6f, 1f); break;
            case "inside": Shots.Add(new(0f, At(0, 25, 0, s, 0))); Eye = new(s * 0.9f, 25f, -s * 0.4f); Look = new(0, 25f + s * 0.15f, 0); break;
            case "breach": case "night":
                Ship = new Ship(); Shots.Add(new(0f, At(3.5f, 3.5f, 0, s, 0, Contact.Inside), 3.2f)); Eye = new(29, 9, 19); Look = new(11, 6, 0); if (name == "night") Light = "night"; break;
            case "magazine": // the game asks for a small picture, and one step later the forces tell the true size
                Ship = new Ship(); Shots.Add(new(0f, At(0, 1.5f, 11, 5f, 0, Contact.Inside) with { Cause = cause ?? Cause.Magazine }, 6.2f, s)); Eye = new(42, 15, 42); Look = new(4, 14, 8); break;
            case "sealed": // nothing gives way, so it presses through the joints
                Ship = new Ship(); Shots.Add(new(0f, At(3, 2.5f, 11, s, 0, Contact.Inside) with { Cause = cause ?? Cause.Magazine })); Eye = new(38, 14, 38); Look = new(4, 9, 8); break;
            case "deck": Ship = new Ship(); Shots.Add(new(0f, At(1, Ship.Deck + 1.2f, 9, s, 0, Contact.Skin, V3.Up), 2.6f)); Eye = new(27, 14, 32); Look = new(1, 10, 8); break;
            case "volley": // short, over and on target
                Ship = new Ship(); Eye = new(52, 15, 40); Look = new(8, 9, 0);
                (float x, float y, float z)[] at = [(19, 0.5f, 6), (7, 3.5f, -4), (24, 0.5f, -13), (0, 19, 8), (7.2f, 2.5f, 10), (16, 0.5f, 17), (3, 11, -6), (-15, 0.5f, 3), (7, 4, -14), (13, 14, -2)];
                for (int i = 0; i < at.Length; i++) { bool skin = at[i].x is >= 7 and < 8; Shots.Add(new(i * 0.13f, At(at[i].x, at[i].y, at[i].z, s * (0.75f + 0.05f * (i * 7 % 10)), (uint)i, skin ? Contact.Skin : Contact.Free, skin ? starboard : default), skin ? 2.4f : 0f)); }
                break;
            case "barrage": // a long fight close by: one shell alone, then seven or eight a second on and around the ship, and in the middle of them its magazine
                Ship = new Ship(); Eye = new(78, 30, 62); Look = new(4, 12, 0); Shots.Add(new(0f, At(7, 4, -8, s, 0, Contact.Skin, starboard), 2.4f));
                for (int i = 1; i <= 34; i++)
                {
                    float a = i * 2.4f, r = 9f + 4.2f * MathF.Sqrt(i), of = s * (0.8f + 0.05f * (i * 7 % 9)), when = 1.5f + (i - 1) * 0.135f, z = (i * 11 % 41) - 20f;
                    Shots.Add(i % 3 == 0 ? new(when, At(MathF.Cos(a) * r + 4f, 0.5f, MathF.Sin(a) * r * 1.5f, of, (uint)i)) : i % 3 == 1 ? new(when, At(7, 2 + i % 4, z * 0.6f, of, (uint)i, Contact.Skin, starboard), 1.8f) : new(when, At(i % 5 - 2, Ship.Deck + 1.2f, z, of, (uint)i, Contact.Skin, V3.Up), 1.6f));
                }
                Shots.Add(new(4.9f, At(0, 1.5f, 11, 5f, 99, Contact.Inside) with { Cause = Cause.Magazine }, 6.2f, s * 1.6f)); break;
            case "burning": case "blaze": case "burningnight": case "ember": // fires that last: a block at the bow, a patch on the foredeck, much of the deck aft, and some of the side. ember: only the bow. blaze: only the deck
                Ship = new Ship(); Eye = new(34, 13, 30); Look = new(0, 9, 0); if (name == "burningnight") Light = "night";
                void Fire(float x, float y, float z, float w) => Burning.Add(new F4(x, y == Ship.Deck ? y + 0.6f : y, z, w)); var dice = new Random((int)seed);
                if (name != "blaze") { Fire(0, Ship.Deck, 19, 0.8f); if (name == "ember") { Eye = new(7, 11, 27); Look = new(0, 8, 19); break; } for (int i = 0; i < 9; i++) Fire(-1 + i % 3, Ship.Deck, 9 + i / 3, 0.7f); for (int i = 0; i < 5; i++) Fire(6.4f, 2 + i % 2, 2 + i, 0.7f); }
                for (int x = -5; x <= 5; x++) for (int z = name == "blaze" ? -20 : -21; z <= (name == "blaze" ? 14 : -13); z++) if (dice.NextDouble() < 0.6) Fire(x, Ship.Deck, z, 0.8f);
                break;
            case "salvo": // six missiles out of the deck, one after another, which turn over and fly off
                Ship = new Ship(); Eye = new(58, 14, 46); Look = new(6, 17, 0);
                for (int i = 0; i < 6; i++)
                {
                    int k = i; float start = 0.2f + k * 0.55f; Smokes.Add(time =>
                    {
                        float t = time - start; if (t < 0f || t > 9f) return (false, default, default, default); V3 Path(float u) { float over = MathF.Max(u - 0.5f, 0f), run = 34f * over * over / (1f + 0.17f * over); return new V3(-3 + k % 2 * 5 + run * (0.55f + 0.12f * k), Ship.Deck + 1 + 26f * u / (1f + 0.30f * u) + 5f * u * MathF.Exp(-u), -14 + k * 2.5f + run * (0.50f - 0.16f * k)); }
                        var at = Path(t); var speed = (Path(t + 0.01f) - at) * 100f; return (true, at, speed * -0.05f + new V3(0, t < 0.35f ? 3 : 0, 0), Smoke.Rocket(0.42f + 0.05f * (k % 3), 9f));
                    });
                }
                break;
            case "generator": // smoke generators as in the game: blown out fast, then braked by the air
                Ship = new Ship(); Eye = new(34, 14, 26); Look = new(12, 7, -2);
                foreach (float z in new[] { -8f, 6f }) { float along = z; Smokes.Add(_ => (true, new V3(6.8f, 6, along), new V3(11, 0, 0), Generator())); }
                Smoke Generator() { var s = Smoke.Funnel(1.18f, 0.75f, 7f, new V3(0.17f, 0.165f, 0.16f)); s.Grow *= 1.7f; s.Rise = 3f; return s; }
                break;
            case "funnel": // black smoke, a grey exhaust, steam, and a hole in the side that smokes
                Ship = new Ship(); Eye = new(40, 16, 34); Look = new(2, 13, 0);
                Smokes.Add(_ => (true, new V3(0, Ship.Top + 1.2f, -3), new V3(0, 6, 0), Smoke.Funnel(0.9f, 1.3f, 11f, new V3(0.05f, 0.047f, 0.044f))));
                Smokes.Add(_ => (true, new V3(-1, Ship.Deck + 1.2f, 14), new V3(0, 5, 1), Smoke.Funnel(0.35f, 0.5f, 5f, new V3(0.22f, 0.215f, 0.21f))));
                Smokes.Add(_ => (true, new V3(2, Ship.Deck + 1f, -17), new V3(0, 7, 0), Smoke.Funnel(0.5f, 0.55f, 4.5f, new V3(0.75f, 0.76f, 0.78f))));
                Smokes.Add(_ => (true, new V3(6.8f, 3, 5), new V3(2.2f, 1.5f, 0), Smoke.Funnel(1.1f, 1.5f, 10f, new V3(0.045f, 0.041f, 0.038f))));
                break;
            case "jet": // close behind and beside a rocket that turns
                Eye = new(10, 9, 22); Look = new(0, 11, 0);
                Smokes.Add(t => { V3 Path(float u) => new V3(-44 + 34f * u - 2.6f * u * u, 9 + 3f * MathF.Sin(u * 0.9f), -6 + 7f * MathF.Sin(u * 0.8f)); var at = Path(t); return (true, at, (Path(t + 0.01f) - at) * -5f, Smoke.Rocket(0.45f, 9f)); });
                break;
            case "fight": // what the first run in the game met: some twenty large shells in three seconds, far away
                Eye = new(225, 32, -95); Look = new(0, 45, 0); for (int i = 0; i < 22; i++) { float a = i * 2.4f, r = 14f + 9f * MathF.Sqrt(i); Shots.Add(new(i * 0.13f, At(MathF.Cos(a) * r, 52f + 34f * MathF.Sin(i * 1.7f), MathF.Sin(a) * r, i % 4 == 3 ? 1f : s, (uint)i))); }
                break;
            default: throw new ArgumentException($"There is no scene {name}. Scenes: {All}");
        }
    }
}

/// <summary>A warship of blocks, 13 wide and 49 long, hollow, with a deck in between, bulkheads and a bridge. Blocks sit on whole numbers. +z is ahead.</summary>
sealed class Ship : IHull
{
    public const int W = 6, Keel = -5, Deck = 6, Top = 13, L = 24; private const int X = 2 * W + 1, Y = Top - Keel + 1, Z = 2 * L + 1;
    private readonly byte[] cell = new byte[X * Y * Z], matter = new byte[X * Y * Z]; private readonly float[] burnt = new float[X * Y * Z];
    public Pose Pose = Pose.Level(default); public V3 Speed; public int Count { get; private set; }

    public Ship()
    {
        for (int z = -L; z <= L; z++)
        {
            int half = Half(z), next = z == L ? -1 : Half(z + 1);
            for (int y = Keel; y <= Deck; y++)
            {
                int w = y < Keel + 3 ? Math.Max(half - (Keel + 3 - y), 0) : half;
                for (int x = -w; x <= w; x++) if (Math.Abs(x) >= w - (w > 0 && next < half ? 1 : 0) || y is Keel or 1 || y == Deck || y < Keel + 3 && Math.Abs(x) >= w - 1 || Math.Abs(z) == L || z is -9 or 7 && y < Deck) Set(x, y, z, y == Deck ? Matter.Wood : Matter.Metal);
            }
        }
        for (int y = Deck + 1; y <= Top; y++) for (int z = -11; z <= -2; z++) for (int x = -3; x <= 3; x++) { bool funnel = z < -7 && Math.Abs(x) <= 1 && z > -11, bridge = z >= -6 && y <= Deck + 5; if (funnel || bridge && (Math.Abs(x) == 3 || z is -6 or -2 || y == Deck + 5)) Set(x, y, z, bridge && y == Deck + 4 && z == -2 ? Matter.Glass : Matter.Metal); }
    }
    private static int Half(int z) => z <= 8 ? W : Math.Max(W - (z - 8) * (z - 8) / 40, 0);
    private static int At(int x, int y, int z) => ((x + W) * Y + y - Keel) * Z + z + L;
    private void Set(int x, int y, int z, Matter m) { int i = At(x, y, z); if (cell[i] == Cells.Air) Count++; cell[i] = Cells.Whole; matter[i] = (byte)m; }

    public void Bounds(out int x0, out int y0, out int z0, out int x1, out int y1, out int z1) { x0 = -W; y0 = Keel; z0 = -L; x1 = W; y1 = Top; z1 = L; }
    public byte Cell(int x, int y, int z) => Math.Abs(x) > W || y < Keel || y > Top || Math.Abs(z) > L ? Cells.Air : cell[At(x, y, z)];
    public void Column(int x, int y, int z0, int z1, byte[] to, byte[] what, int at)
    {
        for (int z = z0; z <= z1; z++) { if (Cell(x, y, z) == Cells.Air) continue; int i = At(x, y, z); to[at + z - z0] = cell[i]; what[at + z - z0] = matter[i]; }
    }

    /// <summary>Kill the blocks around a place in the ship's axes, with a ragged edge, and burn those next to them.</summary>
    public void Hit(V3 at, float radius, uint seed, Action<int, int, int, byte>? told)
    {
        for (int x = -W; x <= W; x++) for (int y = Keel; y <= Top; y++) for (int z = -L; z <= L; z++)
        {
            int i = At(x, y, z); if (cell[i] != Cells.Whole) continue; float r = (new V3(x, y, z) - at).Length, ragged = radius + ((uint)((x * 73856093) ^ (y * 19349663) ^ (z * 83492791) ^ (int)seed) % 100u) * 0.008f - 0.4f;
            if (r < ragged) { cell[i] = Cells.Broken; told?.Invoke(x, y, z, matter[i]); } else burnt[i] = MathF.Max(burnt[i], Math.Clamp(1.7f - r / radius, 0f, 0.85f));
        }
    }

    /// <summary>For the shader: where each block is, and its matter plus how burnt it is. Dead blocks are left out.</summary>
    public int Blocks(F4[] list)
    {
        int n = 0; for (int x = -W; x <= W; x++) for (int y = Keel; y <= Top; y++) for (int z = -L; z <= L; z++) { int i = At(x, y, z); if (cell[i] == Cells.Whole) list[n++] = new F4(Pose.Point(new V3(x, y, z)), matter[i] + burnt[i]); }
        return n;
    }
}
