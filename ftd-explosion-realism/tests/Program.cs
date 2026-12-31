// Tests of the real code on the processor (WARP) or, with gpu, on the graphics card.
// Tests <shader folder> cpu|gpu [only=text] [part=2/4] [clean]. clean: new memory is not filled with rubbish. Returns nonzero when something fails that is not marked as expected.
using System.Diagnostics;
using FtdExplosionRealism.Core;
using FtdExplosionRealism.Gpu;

bool card = args.Contains("gpu"); Shaders.Folder = args.FirstOrDefault(Directory.Exists) ?? Path.Combine(AppContext.BaseDirectory, "../../../../build/shaders");
if (!card) { var me = Process.GetCurrentProcess(); me.PriorityClass = ProcessPriorityClass.BelowNormal; int cores = Math.Max(1, Environment.ProcessorCount / 2); me.ProcessorAffinity = (nint)(((1L << cores) - 1) << (Environment.ProcessorCount - cores)); }
Suite.Only = args.FirstOrDefault(a => a.StartsWith("only="))?[5..]; Suite.Part = args.FirstOrDefault(a => a.StartsWith("part="))?[5..].Split('/').Select(int.Parse).ToArray();
var clock = Stopwatch.StartNew();
GpuDevice g; try { g = GpuDevice.Create(false, !card); } catch (GpuException e) { Console.WriteLine($"No Direct3D 11 device: {e.Message}"); return 1; }
g.Litter = args.Contains("clean") ? (byte)0 : (byte)0xBE; // new buffers and flat textures hold -1.7 as a half and -0.37 as a float, so whoever reads before writing is found out. Volumes are not filled
LayoutTests.Run(); DeviceTests.Run(g); StageTests.Run(); VentTests.Run(); PieceTests.Run(); PictureTests.Run(g); PlumeTests.Run(g); FireTests.Run(g); SeaTests.Run(g); LoadTests.Run(g);
Suite.Test("the device was never lost", () => Suite.Check(g.RemovedReason == 0, $"0x{g.RemovedReason:X8}"));
Console.WriteLine($"\n{Suite.Passed} passed, {Suite.Failed} failed, {Suite.Awaited} failed as expected, {Suite.Early} passed that were expected to fail, {clock.Elapsed.TotalSeconds:F0} s on the {(card ? "card" : "processor")}");
return Suite.Failed == 0 ? 0 : 1;

static class Suite
{
    public static string? Only; public static int[]? Part; public static int Passed, Failed, Awaited, Early; private static int number;
    /// <param name="awaits">Who still has to deliver what this needs. The test then may fail without failing the whole run. Remove it once it passes.</param>
    public static void Test(string name, Action body, string? awaits = null)
    {
        if (Only != null && !name.Contains(Only, StringComparison.OrdinalIgnoreCase) || Part != null && number++ % Part[1] != Part[0] - 1) return;
        var t = Stopwatch.StartNew(); string mark = "ok  ", why = "";
        try { body(); if (awaits == null) Passed++; else { Early++; mark = "ok! "; why = $" (no longer needs the mark: {awaits})"; } }
        catch (Exception e) { why = $"\n          {(e is Failure ? e.Message : e.ToString())}"; if (awaits == null) { Failed++; mark = "FAIL"; } else { Awaited++; mark = "wait"; why = $" (waits for {awaits})" + why; } }
        Console.WriteLine($"  {mark} {name}{(t.Elapsed.TotalSeconds > 1 ? $", {t.Elapsed.TotalSeconds:F1} s" : "")}{why}"); foreach (var n in notes) Console.WriteLine("          " + n); notes.Clear();
    }
    private static readonly List<string> notes = [];
    public static void Note(string text) => notes.Add(text);
    public static void Check(bool ok, string why) { if (!ok) throw new Failure(why); }
    private sealed class Failure(string why) : Exception(why);
}
