using System;

namespace FtdExplosionRealism.Core
{
    /// <summary>
    /// Writes all pieces as one mesh: one run of indices per material, then one for the glowing edges. Corners are relative to an anchor
    /// near the camera. Writes only into the memory it is given.
    /// </summary>
    public sealed class PieceWriter
    {
        /// <summary>Number of the run with the glowing edges.</summary>
        public const int Glow = PieceLimits.MostLooks;
        /// <summary>For each run: first index and how many.</summary>
        public readonly int[] First = new int[PieceLimits.MostLooks + 1], Length = new int[PieceLimits.MostLooks + 1];
        public int Vertices { get; private set; } public int Indices { get; private set; }
        /// <summary>Box around everything written, relative to the anchor. Shadows: a piece is within ShadowRange.</summary>
        public V3 Low { get; private set; } public V3 High { get; private set; } public bool Shadows { get; private set; }
        /// <summary>Pieces left out of the last mesh because it was full.</summary>
        public int Skipped { get; private set; }

        /// <summary>One piece that is shown: its shape, or the plain lump in its place, and where. Next: the next one of the same material.</summary>
        private struct Item { public PieceShape Shape; public int Piece, Next; public bool Far, Hot; public V3 At, X, Y, Z; /* where its corners and indices go, and those of its glowing edge */ public int V, I, RimV, RimI; }
        private Item[] items = Array.Empty<Item>(); private readonly int[] head = new int[PieceLimits.MostLooks];
        /// <summary>Of a full circle seen from the eye. Smaller pieces are drawn as plain lumps: about 5 pixels at 1080 lines.</summary>
        private const float Tiny = 0.0045f;

        public unsafe void Write(Pieces pieces, V3 anchor, V3 eye, Span<PieceVertex> vertices, Span<ushort> indices)
        {
            Array.Clear(First, 0, First.Length); Array.Clear(Length, 0, Length.Length); Vertices = Indices = Skipped = 0; Low = High = default; Shadows = false; if (pieces.Count == 0 || !anchor.Finite) return;
            if (items.Length < pieces.List.Length) { items = new Item[pieces.List.Length]; run = new int[pieces.List.Length]; } int mostV = Math.Min(Math.Min(vertices.Length, pieces.Limits.Vertices), 65535), mostI = Math.Min(indices.Length, pieces.Limits.Indices), n = Choose(pieces, anchor, eye, mostV, mostI); if (n == 0) return;
            // First where each goes, then all at the same time.
            int v = 0, t = 0, count = 0; for (int look = 0; look < head.Length; look++) { First[look] = t; for (int k = head[look]; k >= 0; k = items[k].Next) { ref var o = ref items[k]; o.V = v; o.I = t; v += o.Shape.Corners.Length; t += o.Shape.Triangles.Length; run[count++] = k; } Length[look] = t - First[look]; }
            First[Glow] = t; for (int i = 0; i < count; i++) { ref var o = ref items[run[i]]; if (!o.Hot) continue; o.RimV = v; o.RimI = t; v += o.Shape.Rim.Length; t += o.Shape.RimTriangles.Length; } Length[Glow] = t - First[Glow]; Vertices = v; Indices = t;
            fixed (PieceVertex* v0 = vertices) fixed (ushort* i0 = indices)
            {
                toV = v0; toI = i0; of = pieces; this.count = count; int parts = Math.Min((count + Share - 1) / Share, 16); this.parts = parts;
                if (Crew != null && count >= Few) Crew.Run(part, parts); else for (int i = 0; i < parts; i++) Part(i); of = null; toV = null; toI = null;
            }
        }

        /// <summary>Threads that help, or null. The owner ends them.</summary>
        public Crew? Crew;
        private const int Share = 24, Few = 48; private int[] run = Array.Empty<int>(); private readonly Action<int> part; private unsafe PieceVertex* toV; private unsafe ushort* toI; private Pieces? of; private int count, parts;
        public PieceWriter() { part = Part; }
        private void Part(int which) { for (int i = count * which / parts, end = count * (which + 1) / parts; i < end; i++) { ref var o = ref items[run[i]]; Body(o); if (o.Hot) Rim(o); } }

        private unsafe void Body(in Item o)
        {
            var pieces = of!; uint* lies = stackalloc uint[4]; var v = toV + o.V; var t = toI + o.I;
            var s = o.Shape; ref var c = ref pieces.List[o.Piece]; int count = s.Corners.Length; float burnt = c.Char * (0.9f + 0.1f * (c.Seed >> 5 & 7) / 7f); uint skin = Paint(c.Paint, burnt, true), bare = Paint(c.Paint, burnt * 0.95f + 0.05f, false), plain = Paint(c.Paint, burnt, true); /* no two crumbs are equally black */
            // How a texture runs over a face depends only on the axis it is seen along.
            lies[0] = Pack(o.Z, c.Half.Z * c.Scale); lies[1] = lies[2] = lies[3] = Pack(o.X, c.Half.X * c.Scale);
            // This is the hot loop, and the game's old compiler keeps nothing of a struct in registers: hence plain numbers and pointers that walk.
            float ax = o.At.X, ay = o.At.Y, az = o.At.Z, xx = o.X.X, xy = o.X.Y, xz = o.X.Z, yx = o.Y.X, yy = o.Y.Y, yz = o.Y.Z, zx = o.Z.X, zy = o.Z.Y, zz = o.Z.Z; var end = v + count;
            fixed (V3* corners = s.Corners) fixed (V3* round = s.Normals) fixed (bool* skins = s.Skin) fixed (byte* faces = s.Face) fixed (Pieces.Corner* cached = &pieces.Skin[o.Piece * PieceLimits.MostCorners])
            {
                var corner = (float*)corners; var from = (float*)cached; bool* painted = skins; byte* face = faces; if (o.Far)
                {
                    for (int i = 0; i < count; i++, v++) { V3 p = corners[i], r = round[i]; v->At = o.At + o.X * p.X + o.Y * p.Y + o.Z * p.Z; v->Normal = Pack(o.X * (r.X / (c.Half.X * c.Scale)) + o.Y * (r.Y / (c.Half.Y * c.Scale)) + o.Z * (r.Z / (c.Half.Z * c.Scale)), 1f) & 0xffffffu; v->Tangent = lies[1]; v->Colour = plain; v->Uv = 0x38003800u; }
                }
                else
                {
                    float kx = 127f / MathF.Max(c.Half.X * c.Scale, 1e-4f), ky = 127f / MathF.Max(c.Half.Y * c.Scale, 1e-4f), kz = 127f / MathF.Max(c.Half.Z * c.Scale, 1e-4f), nxx = xx * kx, nxy = xy * kx, nxz = xz * kx, nyx = yx * ky, nyy = yy * ky, nyz = yz * ky, nzx = zx * kz, nzy = zy * kz, nzz = zz * kz;
                    for (; v < end; v++, corner += 3, from += 4)
                    {
                        float px = corner[0], py = corner[1], pz = corner[2]; v->At.X = ax + xx * px + yx * py + zx * pz; v->At.Y = ay + xy * px + yy * py + zy * pz; v->At.Z = az + xz * px + yz * py + zz * pz; px = from[0]; py = from[1]; pz = from[2];
                        v->Normal = (uint)((int)(nxx * px + nyx * py + nzx * pz) & 255 | ((int)(nxy * px + nyy * py + nzy * pz) & 255) << 8 | ((int)(nxz * px + nyz * py + nzz * pz) & 255) << 16); v->Tangent = lies[*face++]; v->Colour = *painted++ ? skin : bare; v->Uv = *(uint*)(from + 3);
                    }
                }
            }
            fixed (ushort* from = s.Triangles) Copy(from, s.Triangles.Length, (ushort)o.V, ref t);
        }

        private unsafe void Rim(in Item o)
        {
            uint* lies = stackalloc uint[4]; float* widths = stackalloc float[4]; var v = toV + o.RimV; var t = toI + o.RimI;
            ref var c = ref of!.List[o.Piece]; var s = o.Shape; uint cool = Fire(c.Heat * 0.3f - 0.05f), up = Pack(o.Y, c.Half.Y * c.Scale), along = Pack(o.X, c.Half.X * c.Scale); V3 a = o.At, x = o.X, y = o.Y, z = o.Z;
            // It glows here and there, not as one even line around the break. Where it is cold the band has no width, because its material is black without light.
            for (int i = 0; i < 4; i++) { float h = c.Heat * (i == 0 ? 1.1f : i == 1 ? 0.25f : i == 2 ? 0.9f : 0.6f); lies[i] = Fire(h); widths[i] = Math.Clamp((h - 0.25f) * 4f, 0f, 1f); }
            fixed (V3* corner = s.Rim) for (int i = 0, m = s.Rim.Length; i < m; i++, v++)
            {
                var p = corner[i]; bool inner = s.RimInner[i]; var edge = inner ? corner[i ^ 1] : p; uint spot = (Spot(edge) ^ c.Seed) & 3; if (inner) p = edge + (p - edge) * widths[spot]; // corners come in pairs, hot and cool, in either order
                v->At = a + x * p.X + y * p.Y + z * p.Z; v->Normal = up & 0xffffffu; v->Tangent = along; v->Colour = inner ? cool : lies[spot]; v->Uv = 0;
            }
            fixed (ushort* from = s.RimTriangles) Copy(from, s.RimTriangles.Length, (ushort)o.RimV, ref t);
        }

        /// <summary>The same for corners that lie at one place, so that the light runs on from one part of an edge to the next.</summary>
        private static uint Spot(V3 p) { uint h = (uint)((int)(p.X * 50f) * 73856093 ^ (int)(p.Y * 50f) * 19349663 ^ (int)(p.Z * 50f) * 83492791); return h ^ h >> 13; }

        /// <summary>Indices, each moved up by so much. Two at a time: their sum never reaches 65536.</summary>
        private static unsafe void Copy(ushort* from, int count, ushort at, ref ushort* to)
        {
            uint two = at | (uint)at << 16; var a = (uint*)from; var b = (uint*)to; for (var end = a + count / 2; a < end;) *b++ = *a++ + two; if ((count & 1) != 0) to[count - 1] = (ushort)(from[count - 1] + at); to += count;
        }

        /// <summary>
        /// What is shown and how. When it is too much for the mesh, more of the small ones become plain lumps and glowing edges go first;
        /// what then still finds no room is left out.
        /// </summary>
        private int Choose(Pieces pieces, V3 anchor, V3 eye, int mostV, int mostI)
        {
            for (float tiny = Tiny; ; tiny *= 2f)
            {
                int n = 0, usedV = 0, usedI = 0, left = pieces.Count; bool last = tiny > 0.05f, full = false; Skipped = 0; V3 low = default, high = default; for (int i = 0; i < head.Length; i++) head[i] = -1;
                for (int i = 0; i < pieces.List.Length && left > 0; i++)
                {
                    ref var c = ref pieces.List[i]; if (!c.Used) continue; left--; if (!(c.Scale > 0.01f)) continue; pieces.Place(i, out var at, out var q); float size = c.Radius * c.Scale, far = MathF.Max((at - eye).Length, 0.5f), seen = size / far; at -= anchor;
                    if (!at.Finite || at.Length > 1e5f) continue; bool lump = seen < tiny; var s = pieces.Shapes.All[lump ? pieces.Shapes.All[c.Shape].Far : c.Shape]; bool hot = !lump && c.Heat > 0.23f && s.Rim.Length > 0 && tiny < Tiny * 3f; int v = s.Corners.Length + (hot ? s.Rim.Length : 0), t = s.Triangles.Length + (hot ? s.RimTriangles.Length : 0);
                    if (usedV + v > mostV || usedI + t > mostI) { full = true; Skipped++; if (last) continue; break; } usedV += v; usedI += t;
                    ref var o = ref items[n]; o.Shape = s; o.Piece = i; o.Far = lump; o.Hot = hot; o.At = at; int look = Math.Min((int)c.Look, head.Length - 1); o.Next = head[look]; head[look] = n;
                    // The three axes of the piece, stretched. Written out, because this is done for every piece in every frame.
                    float x2 = q.X * 2f, y2 = q.Y * 2f, z2 = q.Z * 2f, xx = q.X * x2, yy = q.Y * y2, zz = q.Z * z2, xy = q.X * y2, xz = q.X * z2, yz = q.Y * z2, wx = q.W * x2, wy = q.W * y2, wz = q.W * z2, hx = c.Half.X * c.Scale, hy = c.Half.Y * c.Scale, hz = c.Half.Z * c.Scale;
                    o.X = new V3((1f - yy - zz) * hx, (xy + wz) * hx, (xz - wy) * hx); o.Y = new V3((xy - wz) * hy, (1f - xx - zz) * hy, (yz + wx) * hy); o.Z = new V3((xz + wy) * hz, (yz - wx) * hz, (1f - xx - yy) * hz);
                    if (n++ == 0) { low = high = at; } low = new V3(MathF.Min(low.X, at.X - size), MathF.Min(low.Y, at.Y - size), MathF.Min(low.Z, at.Z - size)); high = new V3(MathF.Max(high.X, at.X + size), MathF.Max(high.Y, at.Y + size), MathF.Max(high.Z, at.Z + size)); if (far < pieces.Limits.ShadowRange) Shadows = true;
                }
                if (full && !last) { Shadows = false; continue; } Low = low; High = high; return n;
            }
        }

        /// <summary>An axis that was stretched, as four signed bytes with w = 1.</summary>
        private static uint Pack(V3 v, float stretched) { float k = 127f / MathF.Max(stretched, 1e-4f); return (uint)((int)(v.X * k) & 255 | ((int)(v.Y * k) & 255) << 8 | ((int)(v.Z * k) & 255) << 16 | 127 << 24); }

        /// <summary>Two halves in one number.</summary>
        internal static uint Halves(float u, float v) => Half(u) | Half(v) << 16;
        private static uint Half(float f) { int b = BitConverter.SingleToInt32Bits(f), e = (b >> 23 & 255) - 112; return e <= 0 ? 0u : e > 30 ? 0x7bffu : (uint)(b >> 16 & 0x8000 | e << 10 | b >> 13 & 0x3ff); }

        /// <summary>
        /// Light of a hot edge: yellow, orange, red, nothing. Alpha is how strong it is. Blue stays 0, and the lowest three bits too, because the
        /// game's shader reads switches in them. Alpha is never full and never 0, or it throws the corner away.
        /// </summary>
        public static uint Fire(float heat)
        {
            float h = Math.Clamp(heat, 0f, 1f); uint r = (uint)(Math.Clamp(h * 3f, 0.05f, 1f) * 255f) & 0xf8u, g = (uint)(Math.Clamp(h * 1.05f - 0.10f, 0f, 0.86f) * 255f) & 0xf8u, a = (uint)(Math.Clamp(h * 2f, 0.04f, 0.96f) * 255f) & 0xf8u; return r | g << 8 | a << 24;
        }

        /// <summary>
        /// Colour of a corner for the game's shaders, which hide switches in the lowest three bits of each channel: red 3 is the usual smoothness and
        /// 0 is dull, green is damage, blue makes edges shine. They throw away a corner that is black and has no paint, so there is always some paint.
        /// </summary>
        public static uint Paint(uint paint, float burnt, bool skin)
        {
            burnt = Math.Clamp(burnt, 0f, 1f); float a = (paint >> 24) / 255f, r0 = paint & 0xff, g0 = paint >> 8 & 0xff, b0 = paint >> 16 & 0xff, grey = (r0 + g0 + b0) / 3f * burnt * 0.07f + 36f * burnt, k = 1f - burnt; // coal has no colour
            a = skin ? a : a * 0.15f; a += (1f - a) * burnt; uint r = (uint)(r0 * k + grey) & 0xf8u, g = (uint)(g0 * k + grey) & 0xf8u, b = (uint)(b0 * k + grey) & 0xf8u, w = Math.Clamp((uint)(a * 255f), 8u, 252u) & 0xf8u;
            return r | (burnt > 0.5f ? 0u : 3u) | g << 8 | b << 16 | w << 24;
        }
    }
}
