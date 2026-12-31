// Compiles all shaders of a folder with the shader compiler that ships with Windows. ShaderCompiler <shader folder> <output folder>
// An entry point is marked by a comment above it:  //! cs_5_0 Move
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

string source = Path.GetFullPath(args[0]), output = Path.GetFullPath(args[1]);
Directory.CreateDirectory(output);
var jobs = (from file in Directory.GetFiles(source, "*.hlsl")
            from Match m in Regex.Matches(File.ReadAllText(file), @"^//! (\w+) (\w+)", RegexOptions.Multiline)
            select (file, target: m.Groups[1].Value, entry: m.Groups[2].Value)).ToArray();
// All that goes into them: the folder, and whatever its files include from elsewhere.
var sources = new SortedSet<string>(Directory.GetFiles(source), StringComparer.Ordinal); var open = new Queue<string>(sources);
while (open.TryDequeue(out var from))
    foreach (Match m in Regex.Matches(File.ReadAllText(from), @"^\s*#\s*include\s+""([^""]+)""", RegexOptions.Multiline))
        if (Path.GetFullPath(m.Groups[1].Value, Path.GetDirectoryName(from)!) is var other && File.Exists(other) && sources.Add(other)) open.Enqueue(other);
// By content, not by time: a copy of the project can bring back an older source file.
string mark = Path.Combine(output, "sources.sha"), now = Convert.ToHexString(SHA256.HashData(sources.Append(typeof(Fxc).Assembly.Location).SelectMany(File.ReadAllBytes).ToArray()));
bool same = File.Exists(mark) && File.ReadAllText(mark) == now; File.Delete(mark);
foreach (var old in Directory.GetFiles(output, "*.cso")) if (!jobs.Any(j => j.entry == Path.GetFileNameWithoutExtension(old))) File.Delete(old);
int failed = 0, built = 0;
Parallel.ForEach(jobs, new ParallelOptions { MaxDegreeOfParallelism = 8 }, job =>
{
    string to = Path.Combine(output, job.entry + ".cso");
    if (same && File.Exists(to)) return;
    string messages = Fxc.Compile(job.file, job.entry, job.target, out var code);
    if (messages.Length > 0) lock (jobs) Console.WriteLine(messages.Trim());
    if (code == null) { Interlocked.Increment(ref failed); File.Delete(to); return; }
    File.WriteAllBytes(to, code); Interlocked.Increment(ref built);
});
if (failed == 0) File.WriteAllText(mark, now);
Console.WriteLine($"shaders: {built} compiled, {jobs.Length - built - failed} up to date, {failed} failed");
return failed == 0 && jobs.Length > 0 ? 0 : 1;

static unsafe class Fxc
{
    [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Unicode)]
    static extern int D3DCompileFromFile(string file, void* defines, void* include, [MarshalAs(UnmanagedType.LPStr)] string entry, [MarshalAs(UnmanagedType.LPStr)] string target, uint flags, uint effectFlags, void** code, void** errors);

    public static string Compile(string file, string entry, string target, out byte[]? code)
    {
        void* blob = null, errors = null;
        const uint optimise = 1 << 15, strict = 1 << 11;
        int hr = D3DCompileFromFile(file, null, (void*)1, entry, target, optimise | strict, 0, &blob, &errors);
        code = hr < 0 || blob == null ? null : Bytes(blob);
        string text = errors == null ? hr < 0 ? $"{file}({entry}): 0x{hr:X8}" : "" : System.Text.Encoding.ASCII.GetString(Bytes(errors)).TrimEnd('\0');
        return text;
    }

    static byte[] Bytes(void* blob)
    {
        var vt = *(void***)blob;
        var p = ((delegate* unmanaged[Stdcall]<void*, void*>)vt[3])(blob); var n = ((delegate* unmanaged[Stdcall]<void*, nuint>)vt[4])(blob);
        var r = new ReadOnlySpan<byte>(p, (int)n).ToArray(); ((delegate* unmanaged[Stdcall]<void*, uint>)vt[2])(blob);
        return r;
    }
}
