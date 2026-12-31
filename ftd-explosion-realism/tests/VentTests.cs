using System.Diagnostics;
using FtdExplosionRealism.Core;
using static Suite;

static class VentTests
{
    static readonly V3 middle = new(0, 2, 0);
    // 13 wide, 9 high, 41 long, walls one block thick.
    static Grid Hull() => new Grid().Room(-6, 6, -3, 5, -20, 20);
    static VentFinder Find(IHull h, V3 at, float size) { var f = new VentFinder(); f.Begin(h, at, size); Check(f.Work(long.MaxValue), "not done although it had all the time"); Check(f.Count is >= 0 and <= Limits.MostVents, $"{f.Count} vents"); return f; }
    static string Say(VentFinder f) => $"{f.Contact}, {f.Count} vents: " + string.Join("; ", f.Vents.Take(f.Count).Select(v => $"{v.Area:F1} m2 ({v.Fresh:F1} fresh) at {v.At.X:F1} {v.At.Y:F1} {v.At.Z:F1} towards {v.Normal.X:F2} {v.Normal.Y:F2} {v.Normal.Z:F2}, {v.Distance:F1} m"));
    static void One(VentFinder f, V3 at, V3 way, float area, float slack = 1f)
    {
        Check(f.Contact == Contact.Inside && f.Count == 1, Say(f)); var v = f.Vents[0]; Check(MathF.Abs(v.Area - area) <= area * 0.15f + 0.01f, $"area {v.Area}, should be {area}. {Say(f)}"); Check(V3.Dot(v.Normal, way) > 0.95f && MathF.Abs(v.Normal.Length - 1f) < 0.01f, Say(f)); Check((v.At - at).Length <= slack, $"not at {at.X} {at.Y} {at.Z}: {Say(f)}");
    }

    public static void Run()
    {
        Test("vents: a sealed room has none", () => { var f = Find(Hull(), middle, 8); Check(f.Contact == Contact.Inside && f.Count == 0, Say(f)); });
        Test("seams: up through the deck first, then the near side, never the keel, nothing from deep inside", () =>
        {
            var into = new Vent[VentFinder.MostSeams]; int n = VentFinder.Seams(Hull(), new V3(4, 2, 0), 10, into); Check(n >= 2, $"{n} seams");
            Check(V3.Dot(into[0].Normal, V3.Up) > 0.99f && MathF.Abs(into[0].At.Y - 5.6f) < 0.01f && MathF.Abs(into[0].At.X - 4f) < 0.01f, $"first at {into[0].At.X} {into[0].At.Y} {into[0].At.Z}"); Check(into[1].Normal.X > 0.99f && MathF.Abs(into[1].At.X - 6.6f) < 0.01f, $"second at {into[1].At.X} {into[1].At.Y} {into[1].At.Z}");
            for (int i = 0; i < n; i++) Check(into[i].Normal.Y > -0.5f && into[i].Area > 0f && into[i].Fresh == 0f && into[i].Distance > 0f, $"seam {i} is wrong");
            n = VentFinder.Seams(new Grid().Room(-40, 40, -40, 40, -40, 40), default, 12, into); Check(n == 0, $"{n} seams 40 m away"); n = VentFinder.Seams(new Grid().Box(-3, 3, -3, 3, -3, 3), default, 12, into); Check(n == VentFinder.MostSeams, $"{n} seams in a solid block");
            n = VentFinder.Seams(new Grid().Room(-10, 10, -9, 25, -60, 60), new V3(2, -7, 0), 15, into); bool slanted = false; for (int i = 0; i < n; i++) slanted |= into[i].Normal.X > 0.6f && into[i].Normal.Y > 0.6f && MathF.Abs(into[i].At.X - 10.6f) < 0.01f && MathF.Abs(into[i].At.Y - 1.6f) < 0.01f; Check(slanted, "from a magazine low in the ship nothing leads to the side above the water");
            var thick = Hull().Box(-6, 6, 6, 13, -20, 20); n = VentFinder.Seams(thick, new V3(4, 2, 0), 10, into); Check(n > 0 && into[0].Normal.X > 0.99f, "armour on the deck is no way out when the side is thin");
        });
        Test("vents: a hole in the side has its exact area, place and direction", () => { var f = Find(Hull().Box(6, 6, 1, 3, -1, 1, Cells.Air), middle, 8); One(f, new V3(6.3f, 2, 0), new V3(1, 0, 0), 9); Check(f.Vents[0].Distance is > 3f and < 10f, $"the way out is {f.Vents[0].Distance} m"); Check(f.Vents[0].Fresh < 0.5f, "an old hole counts as torn open by this blast"); });
        Test("vents: two openings are both found, the larger first", () =>
        {
            var f = Find(Hull().Box(6, 6, 1, 3, -1, 1, Cells.Air).Box(-1, 0, 5, 5, 2, 3, Cells.Air), middle, 8); Check(f.Count == 2 && f.Contact == Contact.Inside, Say(f)); Check(V3.Dot(f.Vents[0].Normal, new V3(1, 0, 0)) > 0.95f && V3.Dot(f.Vents[1].Normal, V3.Up) > 0.95f, Say(f)); Check(MathF.Abs(f.Vents[0].Area - 9) < 1.4f && MathF.Abs(f.Vents[1].Area - 4) < 0.7f, Say(f));
        });
        Test("vents: a crater that does not go through lets nothing out", () => { var h = Hull().Box(7, 7, -3, 5, -20, 20); h.Box(6, 6, 1, 3, -1, 1, Cells.Broken); var f = Find(h, middle, 8); Check(f.Contact == Contact.Inside && f.Count == 0, Say(f)); });
        Test("vents: a sealed hold too long for the search is not taken for open air", () => { var f = Find(new Grid().Room(-6, 6, -3, 5, -150, 150), middle, 8); Check(f.Contact == Contact.Inside && f.Count == 0, Say(f)); });
        Test("vents: a hit on deck that opens a long hold stays a hit on deck", () =>
        {
            var h = new Grid().Room(-6, 6, -8, 0, -150, 150); h.Box(-1, 1, 0, 0, -1, 1, Cells.Broken); var f = Find(h, new V3(0, 1.4f, 0), 7); Check(f.Contact == Contact.Skin && f.Normal.Y > 0.8f, $"{Say(f)}, normal {f.Normal.X:F2} {f.Normal.Y:F2} {f.Normal.Z:F2}");
        });
        Test("vents: on deck, beside the hull and far away", () =>
        {
            var deck = Find(Hull(), new V3(0, 6.3f, 3), 7); Check(deck.Contact == Contact.Skin && deck.Normal.Y > 0.8f && deck.Count == 0, $"on deck: {Say(deck)}, normal {deck.Normal.X:F2} {deck.Normal.Y:F2} {deck.Normal.Z:F2}");
            var beside = Find(Hull(), new V3(7.6f, 1, 3), 7); Check(beside.Contact == Contact.Skin && beside.Normal.X > 0.8f, $"beside: {Say(beside)}, normal {beside.Normal.X:F2} {beside.Normal.Y:F2} {beside.Normal.Z:F2}"); var far = Find(Hull(), new V3(40, 5, 0), 5); Check(far.Contact == Contact.Free && far.Count == 0, $"far away: {Say(far)}");
        });
        Test("vents: blocks that die later open the hull, and count as fresh", () =>
        {
            var h = Hull(); var f = Find(h, middle, 8); Check(f.Count == 0, "open before anything died"); for (int y = 1; y <= 3; y++) for (int z = -1; z <= 1; z++) f.Broke(6, y, z, (byte)Matter.Wood); f.Again(); Check(f.Work(long.MaxValue), "not done"); One(f, new V3(6.3f, 2, 0), new V3(1, 0, 0), 9); Check(f.Vents[0].Fresh > 8f && f.Vents[0].Matter == Matter.Wood, $"{Say(f)}, matter {f.Vents[0].Matter}");
        });
        Test("vents: cells that die outside of the cube or in the air are ignored", () => { var f = Find(Hull(), middle, 8); f.Broke(500, 2, 0, 0); f.Broke(-500, -900, 77, 3); f.Broke(0, 2, 0, 0); f.Again(); f.Work(long.MaxValue); Check(f.Count == 0 && f.Contact == Contact.Inside, Say(f)); });
        Test("vents: solving in slices gives the same answer as in one go", () =>
        {
            var h = Hull().Box(6, 6, 1, 3, -1, 1, Cells.Air).Box(-1, 0, 5, 5, 2, 3, Cells.Air).Box(-6, 0, -2, 4, 8, 8); var one = Find(h, middle, 9); var f = new VentFinder(); f.Begin(h, middle, 9); int slices = 1; long worst = 0; while (true) { long t = Stopwatch.GetTimestamp(); bool done = f.Work(t); worst = Math.Max(worst, Stopwatch.GetTimestamp() - t); if (done) break; Check(++slices < 100000, "never done"); }
            Note($"{slices} slices, the longest {worst * 1000.0 / Stopwatch.Frequency:F3} ms"); Check(slices > 1, "it was not sliced at all"); Check(Say(f) == Say(one), $"in slices: {Say(f)}. In one go: {Say(one)}"); Check(!f.Busy, "still busy");
        });
        Test("vents: through a door into the next room, and out of a hole there", () => { var h = new Grid().Room(-4, 4, 0, 5, -14, 14).Box(-3, 3, 1, 4, -5, -5).Box(-3, 3, 1, 4, 4, 4); h.Box(3, 3, 1, 2, 4, 4, Cells.Air); h.Box(-4, -4, 2, 3, 7, 8, Cells.Air); var f = Find(h, middle, 10); One(f, new V3(-4.3f, 2.5f, 7.5f), new V3(-1, 0, 0), 4); Check(f.Vents[0].Distance > 11f, $"the way out is {f.Vents[0].Distance} m, as the crow flies it would be 9"); });
        Test("vents: on a long ship the open deck beside a tower is not taken for a room", () =>
        {
            var h = new Grid().Room(-6, 6, -3, 5, -60, 60).Box(-3, 3, 6, 10, -6, -2); var f = Find(h, new V3(3.5f, 3, 0), 8); for (int y = 2; y <= 4; y++) for (int z = -1; z <= 1; z++) f.Broke(6, y, z, 0); for (int x = 4; x <= 5; x++) for (int z = -3; z <= -2; z++) f.Broke(x, 5, z, 0); f.Again(); f.Work(long.MaxValue);
            float all = f.Vents.Take(f.Count).Sum(v => v.Area), high = f.Count == 0 ? 0 : f.Vents.Take(f.Count).Max(v => v.At.Y); Check(f.Count > 0 && MathF.Abs(all - 13) < 3f && high < 6.2f, $"13 m2 are open, none above the deck at 5.5. {Say(f)}");
        });
        Test("vents: in the middle of a very large ship the way out is found too", () =>
        {
            // 70 wide, 120 long, a bridge in the middle whose roof reaches one metre over its windows. From there no side of the ship is near.
            var h = new Grid().Box(-35, 35, 0, 1, -60, 60).Room(-4, 4, 2, 7, -5, 5).Box(-5, 5, 7, 7, -6, 6); var f = Find(h, new V3(0, 4, 1), 10); Check(f.Contact == Contact.Inside && f.Count == 0, "sealed: " + Say(f));
            for (int x = -2; x <= 2; x++) for (int y = 4; y <= 5; y++) f.Broke(x, y, 5, (byte)Matter.Glass); f.Again(); f.Work(long.MaxValue); One(f, new V3(0, 4.5f, 5.5f), new V3(0, 0, 1), 10, 1.5f);
        });
        Test("vents: an old hatch in the deck of a hold too long for the search is the way out", () => { var h = new Grid().Room(-6, 6, -3, 5, -100, 100).Box(-1, 1, 5, 5, -1, 1, Cells.Air); One(Find(h, middle, 8), new V3(0, 5.3f, 0), V3.Up, 9); });
        Test("vents: when the blast takes both sides and the deck, it gets out where they were", () =>
        {
            var h = Hull(); var f = Find(h, middle, 10); for (int z = -3; z <= 3; z++) { for (int y = 0; y <= 4; y++) { f.Broke(6, y, z, 0); f.Broke(-6, y, z, 0); } for (int x = -3; x <= 3; x++) f.Broke(x, 5, z, 0); } f.Again(); f.Work(long.MaxValue);
            Check(f.Count == 3, Say(f)); for (int i = 0; i < 3; i++) { var v = f.Vents[i]; Check(MathF.Abs(v.At.X) > 5.5f || v.At.Y > 4.5f, "a way out in the middle of the ship. " + Say(f)); Check(v.Area is > 30 and < 56 && v.Fresh > v.Area * 0.9f, Say(f)); }
        });
        Test("vents: holes in the side and the deck that touch at the edge are two, a hole in a slope of steps is one", () =>
        {
            var h = Hull(); var f = Find(h, new V3(3, 3, 0), 8); for (int z = -1; z <= 1; z++) { for (int y = 2; y <= 4; y++) f.Broke(6, y, z, 0); for (int x = 2; x <= 5; x++) f.Broke(x, 5, z, 0); } f.Again(); f.Work(long.MaxValue);
            Check(f.Count == 2 && f.Vents.Take(2).Any(v => v.Normal.X > 0.95f && MathF.Abs(v.Area - 9) < 1.5f) && f.Vents.Take(2).Any(v => v.Normal.Y > 0.95f && MathF.Abs(v.Area - 12) < 1.5f), Say(f));
            var steps = new Grid(); for (int z = -12; z <= 12; z++) for (int k = 0; k <= 8; k++) { steps.Put(k - 4, 5 - k, z); steps.Put(k - 3, 5 - k, z); steps.Put(-8, 5 - k, z); steps.Put(Math.Min(k - 8, -4), 5, z); steps.Put(k - 8, -4, z); steps.Put(k - 3, -4, z); if (Math.Abs(z) == 12) for (int x = -8; x <= k - 3; x++) steps.Put(x, 5 - k, z); }
            for (int z = -1; z <= 1; z++) for (int k = 2; k <= 5; k++) { steps.Put(k - 4, 5 - k, z, Cells.Broken); steps.Put(k - 3, 5 - k, z, Cells.Broken); } f = Find(steps, new V3(-4, -1, 0), 8); Check(f.Count == 1 && f.Vents[0].Normal.X > 0.4f && f.Vents[0].Normal.Y > 0.4f, "slope: " + Say(f));
        });
        Test("vents: Peek is quick and right", () =>
        {
            var h = Hull(); h.Reads = 0; var inside = VentFinder.Peek(h, 0, 2, 0, out _); int most = h.Reads; h.Reads = 0; var deck = VentFinder.Peek(h, 0, 6, 3, out var up); most = Math.Max(most, h.Reads); h.Reads = 0; var far = VentFinder.Peek(h, 40, 5, 0, out _); most = Math.Max(most, h.Reads); Note($"at most {most} cells read");
            Check(inside == Contact.Inside, $"inside a sealed hull it says {inside}"); Check(deck == Contact.Skin && up.Y > 0.8f, $"on deck it says {deck}, normal {up.X:F2} {up.Y:F2} {up.Z:F2}"); Check(far == Contact.Free, $"far away it says {far}"); Check(most <= 400, $"{most} cells read");
        });
        Test("vents: 300 random hulls give sound answers, and the search allocates nothing", () =>
        {
            var f = new VentFinder(); long spent = 0, longest = 0; int open = 0, shut = 0; var least = new long[300]; Array.Fill(least, long.MaxValue); // the runtime sometimes books its own work on this thread, but the same hull only allocates every time if the search does
            for (int round = 0; round < 4; round++) { var rnd = new Random(11); for (int n = 0; n < 300; n++)
            {
                var h = new Grid(); int w = rnd.Next(1, 14), t = rnd.Next(1, 9), l = rnd.Next(1, 40); if (n % 4 == 0) for (int i = 0; i < 400; i++) h.Put(rnd.Next(-w, w + 1), rnd.Next(-t, t + 1), rnd.Next(-l, l + 1), rnd.Next(5) == 0 ? Cells.Broken : Cells.Whole); else { h.Room(-w, w, -t, t, -l, l); for (int i = rnd.Next(12); i > 0; i--) h.Box(w, w, rnd.Next(-t, 1), rnd.Next(0, t + 1), rnd.Next(-l, 1), rnd.Next(0, l + 1), rnd.Next(2) == 0 ? Cells.Broken : Cells.Whole); h.Put(0, t, 0); }
                var at = new V3(rnd.Next(-w, w + 1) + rnd.NextSingle() - 0.5f, rnd.Next(-t, t + 1), rnd.Next(-l, l + 1)); long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp(); f.Begin(h, at, 1f + rnd.NextSingle() * 30f); bool done = f.Work(long.MaxValue); if (round > 0) { long bytes = GC.GetAllocatedBytesForCurrentThread() - before; least[n] = Math.Min(least[n], bytes); longest = Math.Max(longest, Stopwatch.GetTimestamp() - start); }
                Check(done && f.Count is >= 0 and <= Limits.MostVents, $"hull {n}: {done}, {f.Count}"); if (f.Count > 0) open++; else if (f.Contact == Contact.Inside) shut++; Check(f.Normal.Finite && (f.Normal.Length < 0.01f || MathF.Abs(f.Normal.Length - 1f) < 0.01f), $"hull {n}: normal of length {f.Normal.Length}");
                for (int i = 0; i < f.Count; i++) { var v = f.Vents[i]; Check(v.At.Finite && v.Area > 0f && v.Fresh >= 0f && v.Fresh <= v.Area + 0.01f && float.IsFinite(v.Distance) && v.Distance >= 0f && MathF.Abs(v.Normal.Length - 1f) < 0.01f, $"hull {n}: {Say(f)}"); Check(MathF.Abs(v.At.X) <= w + 2 && MathF.Abs(v.At.Y) <= t + 2 && MathF.Abs(v.At.Z) <= l + 2, $"hull {n}: a vent away from the hull. {Say(f)}"); }
            }
            }
            for (int n = 0; n < least.Length; n++) { if (least[n] > 0) Note($"hull {n}: {least[n]} bytes"); spent += least[n]; }
            Note($"{open} open, {shut} sealed, the longest took {longest * 1000.0 / Stopwatch.Frequency:F2} ms"); Check(open > 20 && shut > 20, $"{open} open and {shut} sealed hulls cannot be right"); Check(spent == 0, $"{spent} bytes allocated");
        });
    }
}
