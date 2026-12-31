using System;
using System.Runtime.InteropServices;

namespace FtdExplosionRealism.Gpu
{
    public enum Format
    {
        Unknown = 0, Rgba32F = 2, Rgba16F = 10, Rg32F = 16, D32S8Typeless = 19, D32S8 = 20, R32X8 = 21, Rgb10A2 = 24, Rg11B10F = 26, Rgba8Typeless = 27, Rgba8 = 28,
        Rgba8Srgb = 29, Rg16F = 34, R32Typeless = 39, D32 = 40, R32F = 41, R32U = 42, D24S8Typeless = 44, D24S8 = 45, R24X8 = 46, R16Typeless = 53, R16F = 54,
        D16 = 55, R16 = 56, R8 = 61, Bgra8 = 87, Bgra8Typeless = 90, Bgra8Srgb = 91
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct TextureDesc
    {
        public uint Width, Height, Mips, Layers; public Format Format; public uint Samples, SampleQuality, Usage, Bind, CpuAccess, Misc;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BufferDesc { public uint Bytes, Usage, Bind, CpuAccess, Misc, Stride; }

    [StructLayout(LayoutKind.Sequential)]
    public struct Viewport { public float X, Y, Width, Height, Near, Far; }

    public sealed class GpuException : Exception { public GpuException(string what, int hr) : base($"{what} failed: 0x{hr:X8}") { } }

    /// <summary>A COM reference that is released exactly once.</summary>
    public unsafe class ComObject : IDisposable
    {
        internal void* P;
        internal ComObject(void* p) { P = p; }
        public bool Alive => P != null;
        public virtual void Dispose() { Release(ref P); }
        internal static void Release(ref void* p) { if (p != null) { ((delegate* unmanaged[Stdcall]<void*, uint>)(*(void***)p)[2])(p); p = null; } }
        internal static void AddRef(void* p) => ((delegate* unmanaged[Stdcall]<void*, uint>)(*(void***)p)[1])(p);
    }

    /// <summary>A texture or buffer with whichever views it was created for.</summary>
    public sealed unsafe class Resource : ComObject
    {
        internal void* Srv, Uav, Rtv, Dsv;
        /// <summary>Of a volume, Layers is the depth. Of a buffer, all is zero.</summary>
        public TextureDesc Desc;
        public int Count;
        internal bool Solid;
        internal Resource(void* p) : base(p) { }
        public int Width => (int)Desc.Width;
        public int Height => (int)Desc.Height;
        public override void Dispose() { Release(ref Srv); Release(ref Uav); Release(ref Rtv); Release(ref Dsv); base.Dispose(); }
    }

    /// <summary>
    /// The small part of Direct3D 11 this mod needs, called through COM vtables. It works on the device the
    /// game already owns, so it needs no native plugin and no Unity editor to build shaders.
    /// Creation is safe from any thread. Everything that uses the context must run on the render thread.
    /// </summary>
    public sealed unsafe class GpuDevice : IDisposable
    {
        private const uint BindVertexless = 0, BindConstant = 4, BindShader = 8, BindTarget = 32, BindDepth = 64, BindUnordered = 128;
        private void* device, context, context1, ours;
        private static readonly Guid Device1Id = new Guid("a04bfb29-08ef-43d6-a49c-a9bdbdcbe686"), Context1Id = new Guid("bb2c6faa-b5fb-4082-8e6b-388b8cfa90e1"),
            DeviceId = new Guid("db6f6ddb-ac77-4e88-8253-819df9bbf140");

        /// <param name="nativeResource">Any resource created by the device, for example a Unity texture's native pointer.</param>
        public static GpuDevice FromResource(IntPtr nativeResource)
        {
            void* d = null;
            var r = (void*)nativeResource;
            ((delegate* unmanaged[Stdcall]<void*, void**, void>)Vt(r)[3])(r, &d);
            if (d == null) throw new GpuException("GetDevice", -1);
            return new GpuDevice(d);
        }

        /// <summary>A device of our own, for tests and the lab. On the processor it is slow but leaves the graphics card alone.</summary>
        public static GpuDevice Create(bool debug, bool onProcessor = false)
        {
            void* d = null, c = null; int level;
            int hr = D3D11CreateDevice(null, onProcessor ? 5 : 1, null, debug ? 2u : 0u, null, 0, 7, &d, &level, &c);
            if (hr < 0) throw new GpuException("D3D11CreateDevice", hr);
            ComObject.Release(ref c);
            return new GpuDevice(d);
        }

        [DllImport("d3d11.dll")]
        private static extern int D3D11CreateDevice(void* adapter, int driver, void* software, uint flags, int* levels, uint levelCount, uint sdk, void** device, int* level, void** context);

        private GpuDevice(void* d)
        {
            device = d;
            void* c = null, d1 = null, c1 = null, s = null;
            ((delegate* unmanaged[Stdcall]<void*, void**, void>)Vt(d)[40])(d, &c);
            context = c;
            context1 = c1 = Query(c, Context1Id);
            d1 = Query(d, Device1Id);
            // Our own full set of pipeline state. Swapping it in and out leaves the game's state exactly as it was.
            int level = ((delegate* unmanaged[Stdcall]<void*, int>)Vt(d)[37])(d); int got; var id = DeviceId;
            uint single = ((delegate* unmanaged[Stdcall]<void*, uint>)Vt(d)[38])(d) & 1u;
            int hr = ((delegate* unmanaged[Stdcall]<void*, uint, int*, uint, uint, Guid*, int*, void**, int>)Vt(d1)[47])(d1, single, &level, 1, 7, &id, &got, &s);
            ComObject.Release(ref d1);
            Check(hr, "CreateDeviceContextState");
            ours = s;
        }

        private static void** Vt(void* p) => *(void***)p;

        private static void* Query(void* p, Guid id)
        {
            void* r = null;
            Check(((delegate* unmanaged[Stdcall]<void*, Guid*, void**, int>)Vt(p)[0])(p, &id, &r), "QueryInterface");
            return r;
        }

        internal static void Check(int hr, string what) { if (hr < 0) throw new GpuException(what, hr); }

        public void Dispose() { ComObject.Release(ref ours); ComObject.Release(ref context1); ComObject.Release(ref context); ComObject.Release(ref device); }

        // ---- creation ----

        public Resource Texture(int width, int height, Format format, bool write = false, bool target = false, bool depth = false, int mips = 1, void* pixels = null, int pixelBytes = 0)
        {
            var d = new TextureDesc { Width = (uint)width, Height = (uint)height, Mips = (uint)mips, Layers = 1, Format = depth ? Format.R32Typeless : format, Samples = 1,
                Bind = BindShader | (write ? BindUnordered : 0) | (target || mips != 1 ? BindTarget : 0) | (depth ? BindDepth : 0), Misc = mips != 1 ? 1u : 0u };
            void** init = stackalloc void*[2]; init[0] = pixels; init[1] = (void*)(width * pixelBytes);
            var t = new Resource(MakeTexture(d, pixels != null && mips == 1 ? init : null)) { Desc = d };
            Srv(t, depth ? Format.R32F : format, mips == 0 ? -1 : mips);
            if (write) { var v = stackalloc uint[5]; v[0] = (uint)format; v[1] = 4; v[2] = v[3] = v[4] = 0; t.Uav = View(8, t.P, v, "CreateUnorderedAccessView"); }
            if (target) t.Rtv = View(9, t.P, null, "CreateRenderTargetView");
            if (depth) { var v = stackalloc uint[8]; v[0] = (uint)Format.D32; v[1] = 3; v[2] = v[3] = v[4] = v[5] = v[6] = v[7] = 0; t.Dsv = View(10, t.P, v, "CreateDepthStencilView"); }
            return t;
        }

        /// <summary>A 3D texture that shaders read and write.</summary>
        public Resource Volume(int width, int height, int depth, Format format)
        {
            var t = new Resource(MakeVolume(width, height, depth, format, 0, BindShader | BindUnordered, 0)) { Solid = true, Desc = new TextureDesc { Width = (uint)width, Height = (uint)height, Layers = (uint)depth, Mips = 1, Format = format, Samples = 1 } };
            var v = stackalloc uint[6]; v[0] = (uint)format; v[1] = 8; v[2] = 0; v[3] = 1; v[4] = v[5] = 0;
            t.Srv = View(7, t.P, v, "CreateShaderResourceView");
            v[2] = v[3] = 0; v[4] = (uint)depth; t.Uav = View(8, t.P, v, "CreateUnorderedAccessView");
            return t;
        }

        private void* MakeVolume(int width, int height, int depth, Format format, uint usage, uint bind, uint access)
        {
            var d = stackalloc uint[9]; d[0] = (uint)width; d[1] = (uint)height; d[2] = (uint)depth; d[3] = 1; d[4] = (uint)format; d[5] = usage; d[6] = bind; d[7] = access; d[8] = 0; void* r = null;
            Check(((delegate* unmanaged[Stdcall]<void*, uint*, void**, void**, int>)Vt(device)[6])(device, d, null, &r), $"CreateTexture3D {width}x{height}x{depth} {format}");
            return r;
        }

        /// <summary>A shader-readable texture that another one can be copied into, including depth buffers.</summary>
        public Resource CopyTarget(in TextureDesc like, bool linear = false)
        {
            var d = like; d.Usage = 0; d.CpuAccess = 0; d.Misc = 0; d.Bind = BindShader; d.Mips = 1;
            Format view = like.Format;
            switch (like.Format)
            {
                case Format.D32S8Typeless: case Format.D32S8: d.Format = Format.D32S8Typeless; view = Format.R32X8; break;
                case Format.R32Typeless: case Format.D32: d.Format = Format.R32Typeless; view = Format.R32F; break;
                case Format.D24S8Typeless: case Format.D24S8: d.Format = Format.D24S8Typeless; view = Format.R24X8; break;
                case Format.R16Typeless: case Format.D16: d.Format = Format.R16Typeless; view = Format.R16; break;
                case Format.Rgba8Typeless: view = linear ? Format.Rgba8Srgb : Format.Rgba8; break;
                case Format.Bgra8Typeless: view = linear ? Format.Bgra8Srgb : Format.Bgra8; break;
            }
            var t = new Resource(MakeTexture(d, null)) { Desc = d };
            Srv(t, view, 1);
            return t;
        }

        /// <summary>A view of a texture someone else owns.</summary>
        public Resource Wrap(IntPtr native, bool linear)
        {
            var p = (void*)native; ComObject.AddRef(p);
            var t = new Resource(p); TextureDesc d; GetDesc(p, &d); t.Desc = d;
            uint typed = Typed((uint)d.Format, linear);
            if (typed == (uint)d.Format) t.Srv = View(7, p, null, "CreateShaderResourceView");
            else { var v = stackalloc uint[6]; v[0] = typed; v[1] = d.Misc == 4 || (d.Misc & 4) != 0 ? 9u : 4u; v[2] = 0; v[3] = uint.MaxValue; v[4] = v[5] = 0; t.Srv = View(7, p, v, "CreateShaderResourceView"); }
            return t;
        }

        // Unity creates most textures without a fixed format and picks one per view, so we have to as well.
        private static uint Typed(uint f, bool linear) => f switch
        {
            9 => 10, 19 => 21, 39 => 41, 44 => 46, 27 => linear ? 29u : 28u, 70 => linear ? 72u : 71u, 73 => linear ? 75u : 74u, 76 => linear ? 78u : 77u, 90 => linear ? 91u : 87u, 94 => 95, 97 => linear ? 99u : 98u, _ => f
        };

        private void Srv(Resource t, Format format, int mips)
        {
            var v = stackalloc uint[6]; v[0] = (uint)format; v[1] = 4; v[2] = 0; v[3] = mips == 1 ? 1u : uint.MaxValue; v[4] = v[5] = 0;
            t.Srv = View(7, t.P, v, "CreateShaderResourceView");
        }

        /// <summary>For tests: new buffers and flat textures, but not volumes, are filled with this byte instead of whatever was there, so that reading it before writing shows every time. 0: off.</summary>
        public byte Litter;

        private void* MakeTexture(TextureDesc d, void** init)
        {
            void* r = null; byte[]? junk = null; if (Litter != 0 && init == null && d.Mips == 1 && d.Layers == 1) { junk = new byte[d.Width * 16 * d.Height]; for (int i = 0; i < junk.Length; i++) junk[i] = Litter; }
            fixed (byte* first = junk) { void** rows = stackalloc void*[2]; rows[0] = first; rows[1] = (void*)(d.Width * 16); if (first != null) init = rows; Check(((delegate* unmanaged[Stdcall]<void*, TextureDesc*, void**, void**, int>)Vt(device)[5])(device, &d, init, &r), $"CreateTexture2D {d.Width}x{d.Height} {d.Format}"); }
            return r;
        }

        private void* View(int slot, void* resource, uint* desc, string what)
        {
            void* r = null;
            Check(((delegate* unmanaged[Stdcall]<void*, void*, uint*, void**, int>)Vt(device)[slot])(device, resource, desc, &r), what);
            return r;
        }

        /// <summary>Structured buffer readable by shaders, and writable unless write is false.</summary>
        public Resource Structured(int count, int stride, void* data = null, bool write = true)
        {
            var b = new Resource(MakeBuffer(new BufferDesc { Bytes = (uint)(count * stride), Bind = BindShader | (write ? BindUnordered : 0), Misc = 64, Stride = (uint)stride }, data)) { Count = count };
            var v = stackalloc uint[6]; v[0] = 0; v[1] = 1; v[2] = 0; v[3] = (uint)count; v[4] = v[5] = 0;
            b.Srv = View(7, b.P, v, "CreateShaderResourceView");
            if (write) { v[3] = (uint)count; v[4] = 0; b.Uav = View(8, b.P, v, "CreateUnorderedAccessView"); }
            return b;
        }

        /// <summary>Raw buffer that can also hold draw and dispatch arguments.</summary>
        public Resource Arguments(uint[] initial) { fixed (uint* data = initial) return Raw(initial.Length, data, 16); }

        /// <summary>Raw buffer of so many whole numbers. Its content is unknown until it is cleared.</summary>
        public Resource Raw(int words) => Raw(words, null, 0);

        private Resource Raw(int words, void* data, uint misc)
        {
            var b = new Resource(MakeBuffer(new BufferDesc { Bytes = (uint)words * 4, Bind = BindShader | BindUnordered, Misc = misc | 32 }, data)) { Count = words };
            var v = stackalloc uint[6]; v[0] = (uint)Format.R32Typeless; v[1] = 11; v[2] = 0; v[3] = (uint)words; v[4] = 1; v[5] = 0;
            b.Srv = View(7, b.P, v, "CreateShaderResourceView");
            v[1] = 1;
            b.Uav = View(8, b.P, v, "CreateUnorderedAccessView");
            return b;
        }

        public Resource Constants(int bytes) => new Resource(MakeBuffer(new BufferDesc { Bytes = (uint)(bytes + 15 & ~15), Usage = 2, Bind = BindConstant, CpuAccess = 0x10000 }, null)) { Count = bytes };

        private void* MakeBuffer(BufferDesc d, void* data)
        {
            void* r = null; void** init = stackalloc void*[2]; init[0] = data; init[1] = null; byte[]? junk = null; if (Litter != 0 && data == null) { junk = new byte[d.Bytes]; for (int i = 0; i < junk.Length; i++) junk[i] = Litter; }
            fixed (byte* first = junk) { if (first != null) init[0] = data = first; Check(((delegate* unmanaged[Stdcall]<void*, BufferDesc*, void**, void**, int>)Vt(device)[3])(device, &d, data == null ? null : init, &r), $"CreateBuffer {d.Bytes}"); }
            return r;
        }

        public ComObject VertexShader(byte[] code) => Shader(12, code);
        public ComObject PixelShader(byte[] code) => Shader(15, code);
        public ComObject ComputeShader(byte[] code) => Shader(18, code);

        private ComObject Shader(int slot, byte[] code)
        {
            void* r = null;
            fixed (byte* b = code)
                Check(((delegate* unmanaged[Stdcall]<void*, void*, nuint, void*, void**, int>)Vt(device)[slot])(device, b, (nuint)code.Length, null, &r), "Create shader");
            return new ComObject(r);
        }

        /// <param name="address">1 repeats, 3 clamps.</param>
        public ComObject Sampler(bool smooth, int address, int anisotropy = 1)
        {
            var d = stackalloc uint[13]; for (int i = 0; i < 13; i++) d[i] = 0;
            d[0] = anisotropy > 1 ? 0x55u : smooth ? 0x15u : 0u; d[1] = d[2] = d[3] = (uint)address; d[5] = (uint)anisotropy; d[6] = 1; ((float*)d)[12] = float.MaxValue;
            void* r = null; Check(((delegate* unmanaged[Stdcall]<void*, uint*, void**, int>)Vt(device)[23])(device, d, &r), "CreateSamplerState");
            return new ComObject(r);
        }

        /// <summary>Colour is src * a + dst * b, using D3D11_BLEND values. Pass 0, 0 for no blending. Alpha follows the same rule, but is only written when channels is above 7.</summary>
        public ComObject Blend(uint source, uint destination, uint channels = 7)
        {
            var d = stackalloc uint[66]; for (int i = 0; i < 66; i++) d[i] = 0;
            d[2] = source == 0 ? 0u : 1u; d[3] = source == 0 ? 2u : source; d[4] = destination == 0 ? 1u : destination; d[5] = 1;
            d[6] = channels > 7 ? 2u : 1u; d[7] = channels > 7 ? d[4] : 2u; d[8] = 1; d[9] = channels; // leave alpha alone, the game may use it
            void* r = null; Check(((delegate* unmanaged[Stdcall]<void*, uint*, void**, int>)Vt(device)[20])(device, d, &r), "CreateBlendState");
            return new ComObject(r);
        }

        /// <param name="compare">D3D11_COMPARISON_FUNC. Unity's depth is reversed, so nearer is 7 (greater or equal).</param>
        public ComObject DepthState(bool test, bool write, uint compare)
        {
            var d = stackalloc uint[13]; for (int i = 0; i < 13; i++) d[i] = 0;
            d[0] = test ? 1u : 0u; d[1] = write ? 1u : 0u; d[2] = compare; d[5] = d[6] = d[7] = 1; d[8] = 8; d[9] = d[10] = d[11] = 1; d[12] = 8;
            void* r = null; Check(((delegate* unmanaged[Stdcall]<void*, uint*, void**, int>)Vt(device)[21])(device, d, &r), "CreateDepthStencilState");
            return new ComObject(r);
        }

        /// <param name="cull">1 none, 2 front, 3 back.</param>
        public ComObject Raster(uint cull)
        {
            var d = stackalloc uint[10]; for (int i = 0; i < 10; i++) d[i] = 0;
            d[0] = 3; d[1] = cull; // no depth clipping: the sea reaches past the far plane
            void* r = null; Check(((delegate* unmanaged[Stdcall]<void*, uint*, void**, int>)Vt(device)[22])(device, d, &r), "CreateRasterizerState");
            return new ComObject(r);
        }

        // ---- render thread only ----

        private void* theirs;

        /// <summary>Swap in our pipeline state, keeping the render target the game has bound.</summary>
        public Target Begin()
        {
            void* rtv = null, dsv = null, old = null; uint n = 1; var t = new Target();
            ((delegate* unmanaged[Stdcall]<void*, uint, void**, void**, void>)Vt(context)[89])(context, 1, &rtv, &dsv);
            Viewport v; ((delegate* unmanaged[Stdcall]<void*, uint*, Viewport*, void>)Vt(context)[95])(context, &n, &v);
            ((delegate* unmanaged[Stdcall]<void*, void*, void**, void>)Vt(context1)[131])(context1, ours, &old);
            theirs = old;
            t.Rtv = rtv; t.Dsv = dsv; t.View = v;
            if (rtv != null) { var rd = stackalloc uint[5]; ((delegate* unmanaged[Stdcall]<void*, uint*, void>)Vt(rtv)[8])(rtv, rd); t.ViewFormat = (Format)rd[0]; t.Colour = ResourceOf(rtv); TextureDesc d; GetDesc(t.Colour, &d); t.ColourDesc = d; }
            if (dsv != null) { t.Depth = ResourceOf(dsv); TextureDesc d; GetDesc(t.Depth, &d); t.DepthDesc = d; }
            return t;
        }

        public void End(ref Target t)
        {
            void* mine = null;
            ((delegate* unmanaged[Stdcall]<void*, void*, void**, void>)Vt(context1)[131])(context1, theirs, &mine);
            ComObject.Release(ref mine); ComObject.Release(ref theirs);
            ComObject.Release(ref t.Colour); ComObject.Release(ref t.Depth); ComObject.Release(ref t.Rtv); ComObject.Release(ref t.Dsv);
        }

        /// <summary>Our own picture as a target, for the lab.</summary>
        public static Target TargetOf(Resource colour, Resource depth) => new Target { Rtv = colour.Rtv, Dsv = depth.Dsv, Colour = colour.P, Depth = depth.P, ColourDesc = colour.Desc, DepthDesc = depth.Desc, View = new Viewport { Width = colour.Width, Height = colour.Height, Far = 1f } };

        private static void* ResourceOf(void* view) { void* r = null; ((delegate* unmanaged[Stdcall]<void*, void**, void>)Vt(view)[7])(view, &r); return r; }
        private static void GetDesc(void* texture, TextureDesc* d) => ((delegate* unmanaged[Stdcall]<void*, TextureDesc*, void>)Vt(texture)[10])(texture, d);

        private void Copy(void* to, void* from) => ((delegate* unmanaged[Stdcall]<void*, void*, void*, void>)Vt(context)[47])(context, to, from);
        public void Copy(Resource to, Resource from) => Copy(to.P, from.P);
        public void CopyColour(Resource to, in Target t) => Copy(to.P, t.Colour);
        public void CopyDepth(Resource to, in Target t) => Copy(to.P, t.Depth);

        public void Upload<T>(Resource constants, in T value) where T : unmanaged
        {
            fixed (T* v = &value)
            {
                void** m = stackalloc void*[2];
                Check(((delegate* unmanaged[Stdcall]<void*, void*, uint, int, uint, void**, int>)Vt(context)[14])(context, constants.P, 0, 4, 0, m), "Map");
                Buffer.MemoryCopy(v, m[0], constants.Count, sizeof(T));
                ((delegate* unmanaged[Stdcall]<void*, void*, uint, void>)Vt(context)[15])(context, constants.P, 0);
            }
        }

        /// <summary>Fill a constant buffer from the front of an array.</summary>
        public void Upload<T>(Resource constants, T[] values, int count) where T : unmanaged
        {
            if (count <= 0) return;
            fixed (T* v = values)
            {
                void** m = stackalloc void*[2];
                Check(((delegate* unmanaged[Stdcall]<void*, void*, uint, int, uint, void**, int>)Vt(context)[14])(context, constants.P, 0, 4, 0, m), "Map");
                Buffer.MemoryCopy(v, m[0], constants.Count, (long)count * sizeof(T));
                ((delegate* unmanaged[Stdcall]<void*, void*, uint, void>)Vt(context)[15])(context, constants.P, 0);
            }
        }

        public void Update(Resource to, void* data, int rowBytes) =>
            ((delegate* unmanaged[Stdcall]<void*, void*, uint, void*, void*, uint, uint, void>)Vt(context)[48])(context, to.P, 0, null, data, (uint)rowBytes, 0);

        /// <summary>Only the first bytes of a buffer. The rest keeps what it held.</summary>
        public void UpdateFront(Resource to, void* data, int bytes)
        {
            var box = stackalloc uint[6] { 0, 0, 0, (uint)bytes, 1, 1 }; ((delegate* unmanaged[Stdcall]<void*, void*, uint, void*, void*, uint, uint, void>)Vt(context)[48])(context, to.P, 0, box, data, 0, 0);
        }

        public void Mips(Resource t) => ((delegate* unmanaged[Stdcall]<void*, void*, void>)Vt(context)[54])(context, t.Srv);

        public void Compute(ComObject shader, int x, int y, int z = 1)
        {
            ((delegate* unmanaged[Stdcall]<void*, void*, void**, uint, void>)Vt(context)[69])(context, shader.P, null, 0);
            ((delegate* unmanaged[Stdcall]<void*, uint, uint, uint, void>)Vt(context)[41])(context, (uint)x, (uint)y, (uint)z);
        }

        public void ComputeIndirect(ComObject shader, Resource arguments, int offset)
        {
            ((delegate* unmanaged[Stdcall]<void*, void*, void**, uint, void>)Vt(context)[69])(context, shader.P, null, 0);
            ((delegate* unmanaged[Stdcall]<void*, void*, uint, void>)Vt(context)[42])(context, arguments.P, (uint)offset);
        }

        public void CsRead(int slot, Resource? r) => SetView(67, slot, r == null ? null : r.Srv);
        public void VsRead(int slot, Resource? r) => SetView(25, slot, r == null ? null : r.Srv);
        public void PsRead(int slot, Resource? r) => SetView(8, slot, r == null ? null : r.Srv);
        private void SetView(int method, int slot, void* v) => ((delegate* unmanaged[Stdcall]<void*, uint, uint, void**, void>)Vt(context)[method])(context, (uint)slot, 1, &v);
        public void CsWrite(int slot, Resource? r) { void* v = r == null ? null : r.Uav; ((delegate* unmanaged[Stdcall]<void*, uint, uint, void**, uint*, void>)Vt(context)[68])(context, (uint)slot, 1, &v, null); }

        /// <summary>Bind to all three stages we use.</summary>
        public void Constant(int slot, Resource r)
        {
            void* v = r.P;
            foreach (int m in ConstantSlots) ((delegate* unmanaged[Stdcall]<void*, uint, uint, void**, void>)Vt(context)[m])(context, (uint)slot, 1, &v);
        }
        public void Sampler(int slot, ComObject s)
        {
            void* v = s.P;
            foreach (int m in SamplerSlots) ((delegate* unmanaged[Stdcall]<void*, uint, uint, void**, void>)Vt(context)[m])(context, (uint)slot, 1, &v);
        }
        private static readonly int[] ConstantSlots = { 7, 16, 71 }, SamplerSlots = { 10, 26, 70 };

        public void Targets(in Target t, bool depth)
        {
            void* r = t.Rtv; ((delegate* unmanaged[Stdcall]<void*, uint, void**, void*, void>)Vt(context)[33])(context, 1, &r, depth ? t.Dsv : null);
            var v = t.View; SetViewport(v);
        }

        public void Targets(Resource? colour, Resource? depth)
        {
            void* r = colour == null ? null : colour.Rtv; ((delegate* unmanaged[Stdcall]<void*, uint, void**, void*, void>)Vt(context)[33])(context, 1, &r, depth == null ? null : depth.Dsv);
            var size = (colour ?? depth)!; SetViewport(new Viewport { Width = size.Width, Height = size.Height, Far = 1f });
        }

        /// <summary>Two pictures at once, of the same size. The blend state counts for both.</summary>
        public void TwoTargets(Resource first, Resource second)
        {
            void** r = stackalloc void*[2]; r[0] = first.Rtv; r[1] = second.Rtv; ((delegate* unmanaged[Stdcall]<void*, uint, void**, void*, void>)Vt(context)[33])(context, 2, r, null);
            SetViewport(new Viewport { Width = first.Width, Height = first.Height, Far = 1f });
        }

        /// <summary>Draw into the upper left part of the target only.</summary>
        public void Area(int width, int height) => SetViewport(new Viewport { Width = width, Height = height, Far = 1f });

        /// <summary>
        /// Let go of every target, input and output. A pipeline state of our own remembers its last targets, and a texture
        /// that is still bound as one reads as zero without a word. So this runs before End.
        /// </summary>
        public void Unbind()
        {
            void** none = stackalloc void*[16]; for (int i = 0; i < 16; i++) none[i] = null;
            ((delegate* unmanaged[Stdcall]<void*, uint, void**, void*, void>)Vt(context)[33])(context, 0, null, null);
            ((delegate* unmanaged[Stdcall]<void*, uint, uint, void**, uint*, void>)Vt(context)[68])(context, 0, 8, none, null);
            ((delegate* unmanaged[Stdcall]<void*, uint, uint, void**, void>)Vt(context)[67])(context, 0, 16, none);
            ((delegate* unmanaged[Stdcall]<void*, uint, uint, void**, void>)Vt(context)[25])(context, 0, 16, none);
            ((delegate* unmanaged[Stdcall]<void*, uint, uint, void**, void>)Vt(context)[8])(context, 0, 16, none);
        }

        private void SetViewport(Viewport v) => ((delegate* unmanaged[Stdcall]<void*, uint, Viewport*, void>)Vt(context)[44])(context, 1, &v);

        public void Clear(Resource colour, float r, float g, float b, float a) { var c = stackalloc float[4] { r, g, b, a }; ((delegate* unmanaged[Stdcall]<void*, void*, float*, void>)Vt(context)[50])(context, colour.Rtv, c); }
        public void ClearDepth(Resource depth, float value) => ((delegate* unmanaged[Stdcall]<void*, void*, uint, float, byte, void>)Vt(context)[53])(context, depth.Dsv, 1, value, 0);
        /// <summary>Set all to zero. Buffers need the call for whole numbers (51): Direct3D silently ignores the other one (52) for them.</summary>
        public void ClearWritable(Resource r) { var c = stackalloc float[4]; c[0] = c[1] = c[2] = c[3] = 0f; ((delegate* unmanaged[Stdcall]<void*, void*, float*, void>)Vt(context)[r.Desc.Width == 0 ? 51 : 52])(context, r.Uav, c); }

        public void Pipeline(ComObject vs, ComObject? ps, ComObject blend, ComObject depth, ComObject raster, int topology = 4)
        {
            ((delegate* unmanaged[Stdcall]<void*, void*, void**, uint, void>)Vt(context)[11])(context, vs.P, null, 0);
            ((delegate* unmanaged[Stdcall]<void*, void*, void**, uint, void>)Vt(context)[9])(context, ps == null ? null : ps.P, null, 0);
            ((delegate* unmanaged[Stdcall]<void*, void*, float*, uint, void>)Vt(context)[35])(context, blend.P, null, uint.MaxValue);
            ((delegate* unmanaged[Stdcall]<void*, void*, uint, void>)Vt(context)[36])(context, depth.P, 0);
            ((delegate* unmanaged[Stdcall]<void*, void*, void>)Vt(context)[43])(context, raster.P);
            ((delegate* unmanaged[Stdcall]<void*, int, void>)Vt(context)[24])(context, topology);
        }

        /// <summary>All geometry is generated from the vertex id, so there are no vertex buffers.</summary>
        public void Draw(int vertices, int instances = 1) => ((delegate* unmanaged[Stdcall]<void*, uint, uint, uint, uint, void>)Vt(context)[21])(context, (uint)vertices, (uint)instances, 0, 0);
        public void DrawIndirect(Resource arguments, int offset) => ((delegate* unmanaged[Stdcall]<void*, void*, uint, void>)Vt(context)[40])(context, arguments.P, (uint)offset);
        /// <summary>Reset all state on a device that is ours alone.</summary>
        public void Default() => ((delegate* unmanaged[Stdcall]<void*, void>)Vt(context)[110])(context);
        public void Flush() => ((delegate* unmanaged[Stdcall]<void*, void>)Vt(context)[111])(context);

        // ---- timing and read back ----

        public ComObject TimeQuery(bool disjoint)
        {
            var d = stackalloc uint[2]; d[0] = disjoint ? 3u : 2u; d[1] = 0; void* r = null;
            Check(((delegate* unmanaged[Stdcall]<void*, uint*, void**, int>)Vt(device)[24])(device, d, &r), "CreateQuery");
            return new ComObject(r);
        }
        public void BeginQuery(ComObject q) => ((delegate* unmanaged[Stdcall]<void*, void*, void>)Vt(context)[27])(context, q.P);
        public void EndQuery(ComObject q) => ((delegate* unmanaged[Stdcall]<void*, void*, void>)Vt(context)[28])(context, q.P);
        public bool QueryResult(ComObject q, void* data, int bytes, bool flush = false) =>
            ((delegate* unmanaged[Stdcall]<void*, void*, void*, uint, uint, int>)Vt(context)[29])(context, q.P, data, (uint)bytes, flush ? 0u : 1u) == 0;

        /// <summary>Waits for the GPU. For tests and screenshots only.</summary>
        public byte[] ReadBack(Resource r, int texelBytes)
        {
            bool buffer = r.Desc.Width == 0; void* staging; int row, rows, layers = 1;
            if (buffer) { row = r.Count * texelBytes; rows = 1; staging = MakeBuffer(new BufferDesc { Bytes = (uint)row, Usage = 3, CpuAccess = 0x20000 }, null); }
            else if (r.Solid) { row = r.Width * texelBytes; rows = r.Height; layers = (int)r.Desc.Layers; staging = MakeVolume(r.Width, rows, layers, r.Desc.Format, 3, 0, 0x20000); }
            else { var d = r.Desc; d.Usage = 3; d.Bind = 0; d.CpuAccess = 0x20000; d.Misc = 0; row = r.Width * texelBytes; rows = r.Height; staging = MakeTexture(d, null); }
            try
            {
                Copy(staging, r.P);
                byte* m = stackalloc byte[16];
                Check(((delegate* unmanaged[Stdcall]<void*, void*, uint, int, uint, void*, int>)Vt(context)[14])(context, staging, 0, 1, 0, m), "Map staging");
                var result = new byte[row * rows * layers]; byte* from = *(byte**)m; uint pitch = *(uint*)(m + 8), slab = *(uint*)(m + 12);
                for (int z = 0; z < layers; z++) for (int y = 0; y < rows; y++) Marshal.Copy((IntPtr)(from + (buffer ? 0 : (long)z * slab + (long)y * pitch)), result, (z * rows + y) * row, row);
                ((delegate* unmanaged[Stdcall]<void*, void*, uint, void>)Vt(context)[15])(context, staging, 0);
                return result;
            }
            finally { ComObject.Release(ref staging); }
        }

        public int RemovedReason => ((delegate* unmanaged[Stdcall]<void*, int>)Vt(device)[39])(device);
    }

    /// <summary>What the game had bound when our callback ran.</summary>
    public unsafe struct Target
    {
        internal void* Rtv, Dsv, Colour, Depth;
        public Viewport View;
        /// <summary>Format of the bound view, which decides whether the hardware converts to sRGB.</summary>
        public Format ViewFormat;
        public TextureDesc ColourDesc, DepthDesc;
        public bool HasColour => Colour != null;
        public bool HasDepth => Depth != null;
    }
}
