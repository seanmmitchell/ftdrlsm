using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using FtdExplosionRealism.Core;
using FtdExplosionRealism.Gpu;

/// <summary>One stage and its GPU side, with a camera and a picture. Step lets time pass and takes the picture, as a frame of the game does.</summary>
sealed unsafe class Rig : IDisposable
{
    public readonly GpuDevice G; public readonly Limits Limits; public readonly Stage Stage; public readonly BlastGpu Blasts; public Picture Picture = new();
    public Resource Colour, Depth; public Vector3 Eye = new(40, 12, -15), Look = new(0, 8, 0); public float Time, Seconds = 1f / 60f, Wall, Waves; public bool Known = true; public V3 Moved; public float Storm; /* the game's own waves, this strong. Waves are simpler ones that only the picture shows */ public bool Flip, Linear = true;
    private readonly Resource frame; private readonly ComObject full, ground, solid, write, both;

    public Rig(GpuDevice g, Quality q, int w = 160, int h = 100, bool linear = true)
    {
        G = g; Limits = Limits.For(q); Stage = new Stage(Limits); Blasts = new BlastGpu(g, Limits, Shaders.Code); Linear = linear; Colour = g.Texture(w, h, linear ? Format.Rgba16F : Format.Rgba8, target: true); Depth = g.Texture(w, h, Format.R32F, depth: true);
        frame = g.Constants(sizeof(FrameData)); full = g.VertexShader(Shaders.Code("FullVertex")); ground = g.PixelShader(Shaders.Check("GroundPixel", "ps_5_0")); solid = g.Blend(0, 0); write = g.DepthState(true, true, 7); both = g.Raster(1); Stage.Step(0f, new V3(Eye.X, Eye.Y, Eye.Z));
    }

    public void Resize(int w, int h) { var f = Colour.Desc.Format; Colour.Dispose(); Depth.Dispose(); Colour = G.Texture(w, h, f, target: true); Depth = G.Texture(w, h, Format.R32F, depth: true); }

    public void Step(float dt = 1f / 60f) { Pass(dt); Take(); }
    // As the game has them in bad weather. Its numbers for the lattice come from the same formula.
    public static readonly SwellShape Shape = new((x, y) => { float n = (x * 727.123f + y * 659.827f) * 101f; return n - MathF.Floor(n); });
    public Swell Swell => new() { Form = new(Storm, 1f, 2f, 2f), Turn = new(0.8f, 0.6f, 2f, 0f), Now = new(3f - Moved.X, -7f - Moved.Z, 40f + Time * 0.3f, Moved.Y), Old = new(0f, 0f, 0f, 1e-7f) };
    public float Water(float x, float z) => Shape.Height(Swell, x, z, new V3(Eye.X, Eye.Y, Eye.Z));

    public void Pass(float dt) { Time += dt; Stage.Sea(Swell, Storm > 0f && Known ? Shape : null); Stage.Step(dt, new V3(Eye.X, Eye.Y, Eye.Z)); }
    public void Run(float seconds, float dt = 1f / 60f) { for (int n = (int)MathF.Round(seconds / dt); n > 0; n--) Step(dt); }

    public void Take(bool draw = true) { Stage.Fill(Picture); Describe(); Background(); if (draw) Blasts.Render(Picture, GpuDevice.TargetOf(Colour, Depth)); G.Unbind(); }

    public void Describe()
    {
        float w = Colour.Width, h = Colour.Height, n = 0.2f, far = 15000f, k = n / (far - n), sy = 2.1f, sx = sy * h / w; Vector3 f = Vector3.Normalize(Look - Eye), r = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, f)), u = Vector3.Cross(f, r); if (Flip) sy = -sy;
        var m = new Matrix4x4(r.X * sx, u.X * sy, -f.X * k, f.X, r.Y * sx, u.Y * sy, -f.Y * k, f.Y, r.Z * sx, u.Z * sy, -f.Z * k, f.Z, -Vector3.Dot(r, Eye) * sx, -Vector3.Dot(u, Eye) * sy, Vector3.Dot(f, Eye) * k + n * far / (far - n), -Vector3.Dot(f, Eye)); Matrix4x4.Invert(m, out var inverse);
        ref var d = ref Picture.Frame; d.ViewProj = *(F44*)&m; d.InvViewProj = *(F44*)&inverse; d.Eye = new(Eye.X, Eye.Y, Eye.Z, Time); d.Sun = new(0.5f, 0.6f, -0.62f, Linear ? 0f : 1f); d.Light(new(0.302f, 0.283f, 0.248f, 0), new(0.725f, 0.725f, 0.725f, 0));
        d.Fog = new(0.7f, 0.67f, 0.67f, -0.00037f); d.Wind = new(3, 0, 1, 0.7f); d.Sea = new(0, Waves, 1, Eye.Y < 0 ? 1 : 0); d.Screen = new(w, h, 1f / w, 1f / h);
    }

    /// <summary>What the game would have drawn: sky and sea, or one wall right across the view.</summary>
    public void Background()
    {
        G.Default(); G.Targets(Colour, Depth); G.ClearDepth(Depth, Wall); if (Wall > 0f) { G.Clear(Colour, 0.2f, 0.2f, 0.2f, 1f); return; }
        G.Clear(Colour, 0f, 0f, 0f, 1f); G.Upload(frame, Picture.Frame); G.Constant(0, frame); G.Pipeline(full, ground, solid, write, both); G.Draw(3);
    }

    public byte[] Bytes() => G.ReadBack(Colour, Linear ? 8 : 4);
    /// <summary>Linear rgba. Only with Linear.</summary>
    public float[] Pixels() { var b = Bytes(); var f = new float[b.Length / 2]; for (int i = 0; i < f.Length; i++) f[i] = (float)BitConverter.ToHalf(b, i * 2); return f; }
    public float[] Empty() { Background(); return Pixels(); }
    /// <summary>The whole ring of parcels as the card holds it, 64 bytes each, also those not in use.</summary>
    public byte[] Parcels() => G.ReadBack(Blasts.Parcels, Picture.ParcelBytes);

    public void Dispose() { G.Unbind(); Blasts.Dispose(); Colour.Dispose(); Depth.Dispose(); frame.Dispose(); full.Dispose(); ground.Dispose(); solid.Dispose(); write.Dispose(); both.Dispose(); }

    public static Blast Blast(float x, float y, float z, float size, uint seed = 1, Medium? medium = null, Contact contact = Contact.Free, Cause cause = Cause.Shell, Matter matter = Matter.Metal) => new()
    { At = new V3(x, y, z), Size = size, Seed = seed, OverSea = y, OverLand = FtdExplosionRealism.Core.Blast.Nothing, Medium = medium ?? (y < 0f ? Medium.Deep : y < size * 0.4f ? Medium.Sea : Medium.Air), Contact = contact, Normal = contact == Contact.Skin ? V3.Up : default, Cause = cause, Matter = matter };

    /// <summary>Largest and mean difference of two pictures, after averaging over squares of so many pixels.</summary>
    public static (float most, float mean) Differ(float[] a, float[] b, int width, int square = 1, bool flipB = false)
    {
        int height = a.Length / 4 / width, w = width / square, h = height / square; float most = 0f; double sum = 0;
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) for (int c = 0; c < 3; c++)
        {
            float p = 0, q = 0; for (int v = 0; v < square; v++) for (int u = 0; u < square; u++) { int row = y * square + v; p += a[(row * width + x * square + u) * 4 + c]; q += b[((flipB ? height - 1 - row : row) * width + x * square + u) * 4 + c]; }
            float d = MathF.Abs(p - q) / (square * square); most = MathF.Max(most, float.IsNaN(d) ? float.PositiveInfinity : d); sum += d;
        }
        return (most, (float)(sum / (w * h * 3)));
    }
}

static unsafe class Count
{
    /// <summary>References to the device. Whatever was made with it holds one until it is gone.</summary>
    public static uint References(this GpuDevice g)
    {
        g.Unbind(); g.Flush(); var d = Pointer.Unbox(typeof(GpuDevice).GetField("device", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(g)!); var vt = *(void***)d; ((delegate* unmanaged[Stdcall]<void*, uint>)vt[1])(d); return ((delegate* unmanaged[Stdcall]<void*, uint>)vt[2])(d);
    }
}

/// <summary>Reaches what the mod keeps to itself, to fill new memory with rubbish as a graphics card does.</summary>
static unsafe class Junk
{
    private static void* Context(GpuDevice g) => Pointer.Unbox(typeof(GpuDevice).GetField("context", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(g)!);
    private static void Put(GpuDevice g, Resource r)
    {
        var c = Context(g); var vt = *(void***)c; float* v = stackalloc float[4] { 1e4f, -3e3f, 7e3f, 5e3f };
        if (r.Uav != null && r.Desc.Width == 0) { uint* n = stackalloc uint[4] { 0x40a01234u, 0x40a01234u, 0x40a01234u, 0x40a01234u }; ((delegate* unmanaged[Stdcall]<void*, void*, uint*, void>)vt[51])(c, r.Uav, n); }
        else if (r.Uav != null) ((delegate* unmanaged[Stdcall]<void*, void*, float*, void>)vt[52])(c, r.Uav, v);
        else if (r.Rtv != null) ((delegate* unmanaged[Stdcall]<void*, void*, float*, void>)vt[50])(c, r.Rtv, v);
    }
    /// <summary>Fill every texture and buffer the object made that can be written. Returns their number.</summary>
    public static int Fill(GpuDevice g, object owner, bool targetsOnly = false)
    {
        g.Unbind(); int n = 0; foreach (var r in Of(owner)) if ((r.Rtv != null || r.Uav != null && !targetsOnly)) { Put(g, r); n++; }
        return n;
    }
    private static IEnumerable<Resource> Of(object owner) => typeof(BlastGpu).GetFields(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)
        .SelectMany(f => f.GetValue(owner) switch { Resource r => [r], System.Collections.IEnumerable all when f.FieldType != typeof(string) => all.OfType<Resource>().Concat(all.OfType<KeyValuePair<string, Resource>>().Select(p => p.Value)), _ => Enumerable.Empty<Resource>() }).Distinct();
}

static unsafe class Shaders
{
    public static string Folder = ""; private static readonly string root = Find();
    private static string Find() { var d = AppContext.BaseDirectory; while (d != null && !File.Exists(Path.Combine(d, "src", "Shaders", "Common.hlsli"))) d = Path.GetDirectoryName(d); return d ?? throw new Exception("src/Shaders not found above the test"); }
    public static byte[] Code(string name) => File.ReadAllBytes(Path.Combine(Folder, name + ".cso"));

    private static readonly Dictionary<string, byte[]> made = [];
    public static byte[] Check(string entry, string target)
    {
        if (made.TryGetValue(entry, out var had)) return had; void* blob = null, errors = null;
        int hr = D3DCompileFromFile(Path.Combine(root, "tests", "Checks.hlsl"), null, (void*)1, entry, target, 1 << 15, 0, &blob, &errors);
        return hr < 0 ? throw new Exception(errors == null ? $"{entry}: 0x{hr:X8}" : System.Text.Encoding.ASCII.GetString(Bytes(errors))) : made[entry] = Bytes(blob);
    }
    private static byte[] Bytes(void* blob) { var vt = *(void***)blob; var r = new ReadOnlySpan<byte>(((delegate* unmanaged[Stdcall]<void*, void*>)vt[3])(blob), (int)((delegate* unmanaged[Stdcall]<void*, nuint>)vt[4])(blob)).ToArray(); ((delegate* unmanaged[Stdcall]<void*, uint>)vt[2])(blob); return r; }
    [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Unicode)] private static extern int D3DCompileFromFile(string file, void* defines, void* include, [MarshalAs(UnmanagedType.LPStr)] string entry, [MarshalAs(UnmanagedType.LPStr)] string target, uint flags, uint effectFlags, void** code, void** errors);
    [DllImport("d3dcompiler_47.dll")] private static extern int D3DReflect(void* data, nuint size, Guid* id, void** reflection);

    /// <summary>Layout of a constant or structured buffer in compiled code: every field with its first byte, the length of the array and the bytes of one element.</summary>
    public static (Dictionary<string, int> fields, int elements, int bytes) Layout(byte[] code, string buffer, string variable)
    {
        var id = new Guid("8d536ca1-0cca-4956-a837-786963755584"); void* r = null; fixed (byte* p = code) if (D3DReflect(p, (nuint)code.Length, &id, &r) < 0) throw new Exception("D3DReflect failed");
        void* b = ((delegate* unmanaged[Stdcall]<void*, byte*, void*>)(*(void***)r)[5])(r, Name(buffer)); var fields = new Dictionary<string, int>(); var d = stackalloc byte[64]; new Span<byte>(d, 64).Clear();
        if (((delegate* unmanaged[Stdcall]<void*, byte*, int>)(*(void***)b)[0])(b, d) < 0) throw new Exception($"{buffer} is not in the compiled code");
        if (variable == "") // every variable of the buffer is a field
        {
            int n = *(int*)(d + 12), size = *(int*)(d + 16);
            for (uint i = 0; i < n; i++) { void* v = ((delegate* unmanaged[Stdcall]<void*, uint, void*>)(*(void***)b)[1])(b, i); ((delegate* unmanaged[Stdcall]<void*, byte*, int>)(*(void***)v)[0])(v, d); fields[Marshal.PtrToStringAnsi(*(nint*)d)!] = *(int*)(d + 8); }
            return (fields, 0, size);
        }
        void* one = ((delegate* unmanaged[Stdcall]<void*, byte*, void*>)(*(void***)b)[2])(b, Name(variable)); ((delegate* unmanaged[Stdcall]<void*, byte*, int>)(*(void***)one)[0])(one, d); int bytes = *(int*)(d + 12);
        void* type = ((delegate* unmanaged[Stdcall]<void*, void*>)(*(void***)one)[1])(one); var t = stackalloc int[12]; ((delegate* unmanaged[Stdcall]<void*, int*, int>)(*(void***)type)[0])(type, t); int elements = t[4], members = t[5];
        for (uint i = 0; i < members; i++) { void* m = ((delegate* unmanaged[Stdcall]<void*, uint, void*>)(*(void***)type)[1])(type, i); ((delegate* unmanaged[Stdcall]<void*, int*, int>)(*(void***)m)[0])(m, t); fields[Marshal.PtrToStringAnsi((nint)((delegate* unmanaged[Stdcall]<void*, uint, byte*>)(*(void***)type)[3])(type, i))!] = t[6]; }
        ((delegate* unmanaged[Stdcall]<void*, uint>)(*(void***)r)[2])(r); return (fields, elements, elements > 0 ? (bytes + 15) / 16 * 16 / elements : bytes);
    }
    private static byte* Name(string s) => (byte*)Marshal.StringToHGlobalAnsi(s); // a few bytes in a test, never freed
}

/// <summary>A hull made by hand. One character per cell would be unreadable in 3D, so tests write boxes.</summary>
sealed class Grid : IHull
{
    private readonly Dictionary<(int, int, int), (byte cell, byte matter)> cells = []; private int x0 = int.MaxValue, y0 = int.MaxValue, z0 = int.MaxValue, x1 = int.MinValue, y1 = int.MinValue, z1 = int.MinValue; public int Reads;
    public void Put(int x, int y, int z, byte cell = Cells.Whole, Matter matter = Matter.Metal) { cells[(x, y, z)] = (cell, (byte)matter); x0 = Math.Min(x0, x); y0 = Math.Min(y0, y); z0 = Math.Min(z0, z); x1 = Math.Max(x1, x); y1 = Math.Max(y1, y); z1 = Math.Max(z1, z); }
    /// <summary>Fill a box, both ends included. Air removes the blocks, as if never built.</summary>
    public Grid Box(int ax, int bx, int ay, int by, int az, int bz, byte cell = Cells.Whole) { for (int x = ax; x <= bx; x++) for (int y = ay; y <= by; y++) for (int z = az; z <= bz; z++) if (cell == Cells.Air) cells.Remove((x, y, z)); else Put(x, y, z, cell); return this; }
    /// <summary>A closed room: walls one thick, the box given is the outside.</summary>
    public Grid Room(int ax, int bx, int ay, int by, int az, int bz) => Box(ax, bx, ay, by, az, bz).Box(ax + 1, bx - 1, ay + 1, by - 1, az + 1, bz - 1, Cells.Air);
    public void Bounds(out int ax, out int ay, out int az, out int bx, out int by, out int bz) { ax = x0; ay = y0; az = z0; bx = x1; by = y1; bz = z1; }
    public byte Cell(int x, int y, int z) { Reads++; return cells.TryGetValue((x, y, z), out var c) ? c.cell : Cells.Air; }
    public void Column(int x, int y, int from, int to, byte[] cell, byte[] matter, int at) { for (int z = from; z <= to; z++) if (cells.TryGetValue((x, y, z), out var c)) { cell[at + z - from] = c.cell; matter[at + z - from] = c.matter; } }
}
