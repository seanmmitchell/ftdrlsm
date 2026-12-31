using System;
using System.Collections.Generic;
using FtdWaterRealism.Core;

namespace FtdWaterRealism.Gpu
{
    public sealed class WaterOptions
    {
        public int Grid = 512, Drops = 65536, DeckCells = 400_000, Levels = 11, DeckSteps = 2;
        public float Cell = 0.5f, Spray = 1f;
    }

    /// <summary>The whole effect on the GPU: fluid, spray and drawing. No Unity types, so the lab and tests run the same code.</summary>
    public sealed unsafe class WaterGpu : IDisposable
    {
        public const int MaxCrafts = 4, DropBytes = 48; private const int AirCells = 128 * 16 * 128;
        private const float Step = 1f / 60f;
        private readonly GpuDevice g; private readonly WaterOptions o; private readonly Func<string, byte[]> code;
        private readonly List<IDisposable> owned = new List<IDisposable>();
        private readonly Dictionary<string, ComObject> compute = new Dictionary<string, ComObject>();
        private readonly ComObject smooth, tile, sharp, wrap, solid, over, add, near, test, always, twoSided, cullA, cullB;
        private readonly ComObject seaVs, seaPs, deckVs, deckPs, fallVs, fallPs, wetVs, wetPs, veilVs, veilPs, fullVs, overPs, dropVs, dropPs, overSkyPs, dropSkyPs, fallSkyPs, seenPs, seenSeaPs;
        private bool sprayed, poured; private FrameData shown; // of the picture being taken, for the part that comes after the sky
        private readonly Resource frameCb, craftCb, rippleCb, hullsCb, hash, around, foam, sprayTex, sky, drops, alive, count, waves;
        private readonly Resource[] start = new Resource[2], ripple = new Resource[2], half = new Resource[3]; private readonly Resource move, churn, skyRows; private readonly Resource[] skySeen = new Resource[2]; private bool learnt;
        private Resource sea, seaNext, hull, hullOld;
        private Resource? scene, sceneDepth, veil, land; private Resource air, airOld; private int landCells, landVersion = -1;
        private int gridX, gridZ; private bool gridKnown, patterns, skyKnown, clean; private float cell; private float owed, rippleWind = -1f, rippleX, rippleZ;
        public readonly GpuClock Clock;

        /// <summary>How much spray hangs in the air around the ship, in 256ths of a metre.</summary>
        public Resource Air => airOld;
        public Resource Around => around; public Resource Sea => sea; public Resource Counters => count; public Resource DropList => drops; public Resource SkyMap => sky; public Resource FoamTexture => foam; public Resource SprayTexture => sprayTex;
        public Resource HullDepth => hullOld; public Resource WindWaves => move;
        /// <summary>Metres from the middle of the sea grid to its rim.</summary>
        public float Reach => o.Grid * cell * 0.5f;
        /// <summary>Whether a ship this far from the camera still leads the grid.</summary>
        public bool Covers(float dx, float dz) => MathF.Abs(dx) + MathF.Abs(dz) <= o.Grid * cell;
        public static Resource DeckOf(CraftBody b) => b.Deck;

        public WaterGpu(GpuDevice gpu, WaterOptions options, Func<string, byte[]> shader, float[] waveHash)
        {
            g = gpu; o = options; code = shader; cell = o.Cell;
            foreach (var n in new[] { "SeaHull", "SeaVelocity", "SeaHeight", "SeaSurface", "DeckVelocity", "DeckShare", "DeckHeight", "DeckFace", "BedFromBlocks", "BedFromAbove", "SeaWaves", "RippleStart", "RippleStep", "RippleRows",
                "RippleColumns", "RippleDone", "FoamPattern", "SprayPattern", "SprayHull", "SprayLand", "SpraySea", "SprayDeck", "SprayReset", "SprayMove", "SprayHit", "SkyFromCube", "SkyClear", "SkyLearn", "SkyRows", "SkyFill" }) compute[n] = Own(g.ComputeShader(code(n)));
            seaVs = Own(g.VertexShader(code("SeaVertex"))); seaPs = Own(g.PixelShader(code("SeaPixel"))); deckVs = Own(g.VertexShader(code("DeckVertex"))); deckPs = Own(g.PixelShader(code("DeckPixel")));
            fallVs = Own(g.VertexShader(code("FallVertex"))); fallPs = Own(g.PixelShader(code("FallPixel"))); wetVs = Own(g.VertexShader(code("WetVertex"))); wetPs = Own(g.PixelShader(code("WetPixel")));
            veilVs = Own(g.VertexShader(code("VeilVertex"))); veilPs = Own(g.PixelShader(code("VeilPixel"))); fullVs = Own(g.VertexShader(code("FullVertex"))); overPs = Own(g.PixelShader(code("VeilOver"))); seenPs = Own(g.PixelShader(code("SeenDepth"))); seenSeaPs = Own(g.PixelShader(code("SeenSea"))); overSkyPs = Own(g.PixelShader(code("VeilOverSky"))); dropSkyPs = Own(g.PixelShader(code("DropPixelSky"))); fallSkyPs = Own(g.PixelShader(code("FallPixelSky"))); dropVs = Own(g.VertexShader(code("DropVertex"))); dropPs = Own(g.PixelShader(code("DropPixel")));
            smooth = Own(g.Sampler(true, 3)); tile = Own(g.Sampler(true, 1, 4)); sharp = Own(g.Sampler(false, 3)); wrap = Own(g.Sampler(true, 1));
            solid = Own(g.Blend(0, 0)); over = Own(g.Blend(2, 6)); add = Own(g.Blend(2, 2, 15));
            near = Own(g.DepthState(true, true, 7)); test = Own(g.DepthState(true, false, 7)); always = Own(g.DepthState(false, false, 8));
            twoSided = Own(g.Raster(1)); cullA = Own(g.Raster(2)); cullB = Own(g.Raster(3));
            frameCb = Own(g.Constants(sizeof(FrameData))); craftCb = Own(g.Constants(sizeof(CraftData))); hullsCb = Own(g.Constants(sizeof(HullsData))); rippleCb = Own(g.Constants(sizeof(RippleData)));
            fixed (float* h = waveHash) hash = Own(g.Structured(256, 4, h, write: false));
            int n0 = o.Grid;
            sea = g.Texture(n0, n0, Format.Rgba16F, write: true); seaNext = g.Texture(n0, n0, Format.Rgba16F, write: true); around = Own(g.Texture(n0, n0, Format.Rgba16F, write: true));
            hull = g.Texture(n0, n0, Format.R32F, write: true); hullOld = g.Texture(n0, n0, Format.R32F, write: true);
            for (int i = 0; i < 2; i++) { start[i] = Own(g.Texture(256, 256, Format.Rgba32F, write: true)); ripple[i] = Own(g.Texture(256, 256, Format.Rgba16F, write: true, mips: 0)); }
            for (int i = 0; i < 3; i++) half[i] = Own(g.Texture(256, 256, Format.Rgba32F, write: true));
            move = Own(g.Texture(256, 256, Format.Rgba16F, write: true, mips: 0)); churn = Own(g.Texture(256, 256, Format.R32F, write: true));
            foam = Own(g.Texture(1024, 1024, Format.Rgba8, write: true, mips: 0)); sprayTex = Own(g.Texture(1024, 1024, Format.Rgba8, write: true, mips: 0));
            sky = Own(g.Texture(256, 128, Format.Rgba16F, write: true, mips: 0)); skyRows = Own(g.Texture(64, 1, Format.Rgba16F, write: true));
            for (int i = 0; i < 2; i++) skySeen[i] = Own(g.Texture(256, 64, Format.Rgba16F, write: true));
            drops = Own(g.Structured(o.Drops, DropBytes)); alive = Own(g.Structured(o.Drops, 4)); count = Own(g.Arguments(new uint[] { 0, 0, 0, 0, 6, 0, 0, 0, 18, 0, 0, 0 }));
            air = g.Structured(AirCells, 4); airOld = g.Structured(AirCells, 4);
            waves = Own(g.Texture(131, 131 * o.Levels, Format.Rg32F, write: true));
            Clock = new GpuClock(g);
        }

        private T Own<T>(T x) where T : IDisposable { owned.Add(x); return x; }
        public void Dispose() { foreach (var x in owned) x.Dispose(); sea.Dispose(); seaNext.Dispose(); hull.Dispose(); hullOld.Dispose(); scene?.Dispose(); sceneDepth?.Dispose(); depths?.Dispose(); veil?.Dispose(); land?.Dispose(); air.Dispose(); airOld.Dispose(); Clock.Dispose(); }

        /// <summary>New memory holds whatever was there before. Not in the constructor: that runs on the game's main thread, while its render thread draws with the same device context.</summary>
        private void Clean() { clean = true; foreach (var r in new[] { sea, seaNext, around, hull, hullOld, drops, alive, air, airOld, churn, skySeen[0], skySeen[1] }) g.ClearWritable(r); }

        private void Bind(ref FrameData f) { if (!clean) Clean(); g.Upload(frameCb, f); g.Constant(0, frameCb); g.Constant(1, craftCb); g.Sampler(0, smooth); g.Sampler(1, tile); g.Sampler(2, sharp); g.Sampler(3, wrap); g.CsRead(15, hash); g.VsRead(15, hash); g.PsRead(15, hash); }

        // ---- fluid ----

        public void Simulate(FrameInput input)
        {
            var f = input.Data;
            if (input.Land == null) landCells = 0; else if (input.LandVersion != landVersion) Ashore(input);
            f.Land = new F4(input.LandX, input.LandZ, input.LandSize, landCells);
            Bind(ref f);
            if (!patterns) Patterns();
            Ripples(f, input.Seconds);
            Clock.Mark("ripples");
            if (input.Seen >= 0 && input.Crafts[input.Seen] is { } seen) { using var picture = g.Wrap(input.Above, false); BedFrom(seen, picture, input.AboveFar, input.AboveNear); }
            if (input.NewOrigin) { gridKnown = false; freshDrops = true; } // before anything may return, or it is lost and the ship's foam stays where the ship no longer is
            if (input.Seconds <= 0f) return;
            owed = MathF.Min(owed + input.Seconds, Step * 3.5f);
            int steps = (int)(owed / Step + 0.02f); owed -= steps * Step; if (owed < 0f) owed = 0f;
            if (steps == 0) return;
            float span = steps * Step;
            bool sudden = false; for (int c = 0; c < MaxCrafts; c++) if (input.Crafts[c] is { } b && !b.Follow(input.Poses[c], span, input.Speeds[c])) sudden = true;
            foreach (var b in input.Crafts) if (b != null && Array.IndexOf(before, b) < 0) sudden = true;
            foreach (var b in before) if (b != null && Array.IndexOf(input.Crafts, b) < 0) sudden = true;
            for (int c = 0; c < MaxCrafts; c++) before[c] = input.Crafts[c];

            // Long ships get larger cells, so that the grid always covers hull, bow wave and wake.
            float need = o.Cell; if (input.Crafts[0] is { } big) need = MathF.Max(need, MathF.Ceiling(MathF.Max(big.Map.Width, big.Map.Length) * big.Map.Size * 1.55f / o.Grid * 8f) / 8f);
            if (need != cell) { cell = need; gridKnown = false; }
            // Keep the grid under the nearest craft, a little behind it so the wake stays in view.
            float cx = f.Eye.X, cz = f.Eye.Z; var lead = input.Crafts[0]; if (lead != null && !Covers(lead.Pose.Px - cx, lead.Pose.Pz - cz)) lead = null; // too far off to matter
            if (lead != null) { float back = MathF.Min(o.Grid * cell * 0.18f, MathF.Sqrt(lead.VelX * lead.VelX + lead.VelZ * lead.VelZ) * 3f); cx = lead.Pose.Px - lead.Pose.Fx * back; cz = lead.Pose.Pz - lead.Pose.Fz * back; }
            int x = (int)MathF.Floor(cx / cell / 8f) * 8 - o.Grid / 2, z = (int)MathF.Floor(cz / cell / 8f) * 8 - o.Grid / 2;
            if (!gridKnown) { gridKnown = true; g.ClearWritable(sea); g.ClearWritable(around); g.ClearWritable(airOld); gridX = x + o.Grid * 4; gridZ = z; }
            float speed = lead == null ? 0f : MathF.Sqrt(lead.VelX * lead.VelX + lead.VelZ * lead.VelZ);
            float depth = MathF.Min(MathF.Max(speed * speed / 88f, 2.4f), 6f); // makes the wake open at the angle of a real one

            for (int s = 0; s < steps; s++)
            {
                float part = (s + 1f) / steps; f.Sudden.X = sudden && s == 0 ? 1f : 0f;
                f.Grid = new F4(x, z, cell, o.Grid); f.GridOld = new F4(gridX, gridZ, Step, depth);
                f.Wave.W = input.WaveTimeOld + (input.Data.Wave.W - input.WaveTimeOld) * part; f.Eye.W = input.Data.Eye.W - (1f - part) * span;
                g.Upload(frameCb, f);
                StepSea(input, part, 1f / steps);
                StepDecks(input, part, 1f / steps);
                StepSpray(input, part, 1f / steps);
                (hull, hullOld) = (hullOld, hull); gridX = x; gridZ = z;
            }
            Clock.Mark("spray");
        }

        private void Ashore(FrameInput input)
        {
            var map = input.Land!; int n = input.LandCells; landVersion = input.LandVersion; landCells = 0;
            foreach (float h in map) if (h > -8f) { landCells = n; break; } // open sea costs nothing
            if (landCells == 0) return;
            if (land != null && land.Width != n) { land.Dispose(); land = null; }
            land ??= g.Texture(n, n, Format.R32F); fixed (float* p = map) g.Update(land, p, n * 4);
        }

        private void StepSea(FrameInput input, float part, float share)
        {
            int n = o.Grid / 8;
            g.ClearWritable(hull); g.CsWrite(1, hull);
            for (int c = 0; c < MaxCrafts; c++)
            {
                var b = input.Crafts[c]; if (b == null) continue;
                Load(b, part, share, 1f); g.CsRead(3, b.Shape);
                var size = Region(b); g.Compute(compute["SeaHull"], (size.x + 7) / 8, (size.z + 7) / 8);
            }
            g.CsWrite(1, null);
            g.CsRead(1, hullOld); g.CsRead(2, hull); g.CsRead(5, foam); g.CsRead(6, airOld); g.CsRead(7, landCells > 0 ? land : null);
            Pass("SeaVelocity", sea, seaNext, n, n);
            Pass("SeaHeight", seaNext, sea, n, n); g.CsRead(5, null); g.CsRead(6, null);
            Pass("SeaSurface", sea, around, n, n);
            g.CsRead(1, null); g.CsRead(2, null); g.CsRead(3, null); g.CsRead(7, null);
            Clock.Mark("sea");
        }

        private void Pass(string shader, Resource from, Resource to, int x, int y)
        {
            g.CsRead(0, null); g.CsWrite(0, to); g.CsRead(0, from); g.Compute(compute[shader], x, y); g.CsWrite(0, null); g.CsRead(0, null);
        }

        private void StepDecks(FrameInput input, float part, float share)
        {
            for (int c = 0; c < MaxCrafts; c++)
            {
                var b = input.Crafts[c]; if (b == null) continue;
                int w = (b.Width + 7) / 8, l = (b.Length + 7) / 8;
                if (b.Fresh) { b.Fresh = false; g.ClearWritable(b.Deck); g.ClearWritable(b.Wet); g.ClearWritable(b.WetNext); }
                if (!b.BedKnown) { b.BedKnown = true; Load(b, part, share, 1f); g.CsRead(5, b.Shape); g.CsWrite(3, b.Bed); g.Compute(compute["BedFromBlocks"], w, l); g.CsWrite(3, null); g.CsRead(5, null); }
                Load(b, part, share, 1f / o.DeckSteps);
                g.CsRead(1, b.Bed); g.CsRead(2, around); g.CsRead(7, foam);
                for (int k = 0; k < o.DeckSteps; k++)
                {
                    Pass("DeckVelocity", b.Deck, b.DeckNext, w, l);
                    g.CsWrite(1, b.Share); g.CsRead(0, b.DeckNext); g.Compute(compute["DeckShare"], w, l); g.CsWrite(1, null);
                    g.CsRead(3, b.Share); g.CsRead(4, b.Wet); g.CsWrite(2, b.WetNext);
                    Pass("DeckHeight", b.DeckNext, b.Deck, w, l);
                    g.CsWrite(2, null); g.CsRead(3, null); g.CsRead(4, null);
                    b.SwapWet();
                }
                if (part >= 0.999f) Pass("DeckFace", b.Deck, b.Face, w, l);
                g.CsRead(1, null); g.CsRead(2, null); g.CsRead(7, null);
            }
            Clock.Mark("deck");
        }

        /// <summary>
        /// Take the deck's true shape from a picture of the ship's depth, seen straight down along its own up axis, one
        /// pixel per cell, first row at the stern. Far and near are the local heights of depth 0 and 1.
        /// </summary>
        public void BedFrom(CraftBody b, Resource depth, float far, float near)
        {
            Load(b, 1f, 1f, 1f, far, near); g.Constant(1, craftCb); g.CsRead(5, b.Shape); g.CsRead(6, depth); g.CsWrite(3, b.Bed);
            g.Compute(compute["BedFromAbove"], (b.Width + 7) / 8, (b.Length + 7) / 8); g.CsWrite(3, null); g.CsRead(5, null); g.CsRead(6, null); b.BedKnown = true;
        }

        private void StepSpray(FrameInput input, float part, float share)
        {
            if (freshDrops) { freshDrops = false; g.ClearWritable(drops); }
            g.CsWrite(0, drops); g.CsWrite(1, count); g.CsWrite(2, alive); g.CsRead(2, around); g.CsRead(7, landCells > 0 ? land : null); g.CsRead(8, foam);
            if (input.Data.SeaPlane.W > 0f) g.Compute(compute["SpraySea"], 8, 8);
            if (landCells > 0) g.Compute(compute["SprayLand"], o.Grid / 8, o.Grid / 8);
            for (int c = 0; c < MaxCrafts; c++)
            {
                var b = input.Crafts[c]; if (b == null) continue;
                Load(b, part, share, 1f); g.CsRead(0, hullOld); g.CsRead(1, hull); g.CsRead(3, b.Shape); g.CsRead(4, b.Deck); g.CsRead(5, b.Bed);
                var size = Region(b); g.Compute(compute["SprayHull"], (size.x + 7) / 8, (size.z + 7) / 8);
                g.Compute(compute["SprayDeck"], (b.Width + 7) / 8, (b.Length + 7) / 8);
            }
            g.Compute(compute["SprayReset"], 1, 1);
            g.ClearWritable(air); g.CsWrite(4, air); g.CsRead(6, airOld); g.Compute(compute["SprayMove"], o.Drops / 64, 1); g.CsWrite(4, null); g.CsRead(6, null); (air, airOld) = (airOld, air);
            for (int c = 0; c < MaxCrafts; c++)
            {
                var b = input.Crafts[c]; if (b == null) continue;
                Load(b, part, share, 1f); g.CsRead(3, b.Shape); g.CsWrite(3, b.Wet); g.Compute(compute["SprayHit"], o.Drops / 64, 1); g.CsWrite(3, null);
            }
            for (int i = 0; i < 3; i++) g.CsWrite(i, null); for (int i = 0; i < 9; i++) g.CsRead(i, null);
        }

        private bool freshDrops = true; private readonly CraftBody?[] before = new CraftBody?[MaxCrafts];
        private (int x, int z) region0;
        private (int x, int z) Region(CraftBody b) => region0;

        private void Load(CraftBody b, float part, float share, float slice, float z = 0f, float w = 0f)
        {
            Pose now = Mix(b.Old, b.Pose, part), old = Mix(b.Old, b.Pose, part - share); var m = b.Map; CraftData d = default; d.Set(now, old);
            d.Map = new F4(m.OriginX, m.OriginZ, m.Size, b.Fine); d.Cells = new F4(m.Width, m.Length, b.Width, b.Length);
            float gravity = MathF.Min(MathF.Max(9.81f + b.AccY, 2f), 25f);
            d.Push = new F4(-Limit(b.AccX * now.Rx + b.AccZ * now.Rz), -Limit(b.AccX * now.Fx + b.AccZ * now.Fz), gravity, Step * slice);
            // World rectangle around the hull, for the passes that run on the sea grid.
            float x0 = m.OriginX - m.Size, z0 = m.OriginZ - m.Size, x1 = m.OriginX + m.Width * m.Size, z1 = m.OriginZ + m.Length * m.Size, minX = 1e9f, minZ = 1e9f, maxX = -1e9f, maxZ = -1e9f;
            for (int i = 0; i < 8; i++)
            {
                float lx = (i & 1) == 0 ? x0 : x1, ly = (i & 2) == 0 ? b.Low : b.High, lz = (i & 4) == 0 ? z0 : z1, wx = now.WorldX(lx, ly, lz), wz = now.WorldZ(lx, ly, lz);
                minX = MathF.Min(minX, wx); maxX = MathF.Max(maxX, wx); minZ = MathF.Min(minZ, wz); maxZ = MathF.Max(maxZ, wz);
            }
            int cx = (int)MathF.Floor(minX / cell) - 2, cz = (int)MathF.Floor(minZ / cell) - 2;
            region0 = (Math.Min((int)MathF.Ceiling(maxX / cell) + 3 - cx, o.Grid), Math.Min((int)MathF.Ceiling(maxZ / cell) + 3 - cz, o.Grid));
            d.Region = new F4(cx, cz, z, w); d.Extent = new F4(b.Low, b.High, Step, o.Spray);
            g.Upload(craftCb, d);
        }

        private static float Limit(float a) => MathF.Min(MathF.Max(a, -12f), 12f);
        private static Pose Mix(in Pose a, in Pose b, float t)
        {
            if (t >= 0.999f) return b;
            float s = 1f - t; return new Pose { Px = a.Px * s + b.Px * t, Py = a.Py * s + b.Py * t, Pz = a.Pz * s + b.Pz * t, Rx = a.Rx * s + b.Rx * t, Ry = a.Ry * s + b.Ry * t, Rz = a.Rz * s + b.Rz * t,
                Ux = a.Ux * s + b.Ux * t, Uy = a.Uy * s + b.Uy * t, Uz = a.Uz * s + b.Uz * t, Fx = a.Fx * s + b.Fx * t, Fy = a.Fy * s + b.Fy * t, Fz = a.Fz * s + b.Fz * t };
        }

        private void Patterns()
        {
            patterns = true;
            g.CsWrite(0, foam); g.Compute(compute["FoamPattern"], 128, 128); g.CsWrite(0, null); g.Mips(foam);
            g.CsWrite(0, sprayTex); g.Compute(compute["SprayPattern"], 128, 128); g.CsWrite(0, null); g.Mips(sprayTex);
        }

        /// <summary>Sky seen by reflections. Pass null for a plain clear sky.</summary>
        public void Reflect(Resource? cube, ref FrameData f)
        {
            Bind(ref f); g.CsWrite(0, sky); g.CsRead(0, cube); g.Compute(compute[cube == null ? "SkyClear" : "SkyFromCube"], 32, 16); g.CsWrite(0, null); g.CsRead(0, null); g.Mips(sky); skyKnown = true;
        }

        /// <summary>
        /// Call it when the game has laid its sky, haze and clouds over the picture. Adds the spray and falling water that are seen against the sky,
        /// which they would have covered. Now and then it also notes the sky that the picture shows.
        /// </summary>
        /// <remarks>
        /// Seen from under water there is nothing to add. The game then draws its own sea after Draw, and that lies in front of all
        /// spray, so Draw has already done both parts.
        /// </remarks>
        public void Finish(FrameInput input, in Target t, bool learn)
        {
            if (learn) { Keep(ref scene, t.ColourDesc, input.Linear); g.CopyColour(scene!, t); } // before there is spray in it
            if ((sprayed || poured) && sceneDepth != null && sceneDepth.Width == t.DepthDesc.Width && sceneDepth.Height == t.DepthDesc.Height)
            {
                Bind(ref shown); Holds(input); g.Targets(t, true); g.PsRead(1, sceneDepth); g.PsRead(5, foam); g.PsRead(6, sky);
                if (poured) Pour(input, fallSkyPs, t);
            }
            else sprayed = false;
            if (sprayed)
            {
                g.VsRead(10, drops); g.VsRead(11, alive); g.PsRead(0, veil); g.Pipeline(fullVs, overSkyPs, over, always, twoSided); g.Draw(3);
                g.PsRead(0, null); g.Pipeline(dropVs, dropSkyPs, over, test, twoSided); g.DrawIndirect(count, 32);
            }
            sprayed = poured = false; g.PsRead(1, null); g.PsRead(5, null); g.PsRead(6, null); g.VsRead(10, null); g.VsRead(11, null); for (int i = 16; i < 24; i++) { g.PsRead(i, null); g.VsRead(i, null); }
            if (learn) LearnSky(input, t);
        }

        private void Pour(FrameInput input, ComObject pixel, in Target t)
        {
            falling = pixel; g.VsRead(2, around); g.VsRead(5, foam);
            pour ??= b =>
            {
                if (b.EdgeCount == 0) return;
                g.VsRead(7, b.Deck); g.VsRead(8, b.Bed); g.VsRead(12, b.Edges); g.Pipeline(fallVs, falling!, over, test, twoSided, 5); g.Draw(20, b.EdgeCount);
            };
            Each(input, pour, t); g.VsRead(7, null); g.VsRead(8, null); g.VsRead(12, null);
        }
        private Action<CraftBody>? pour; private ComObject? falling;

        private void LearnSky(FrameInput input, in Target t)
        {
            var f = input.Data; f.Screen = new F4(t.ColourDesc.Width, t.ColourDesc.Height, 1f / t.ColourDesc.Width, 1f / t.ColourDesc.Height); f.Sun.W = input.Linear ? 0f : 1f; Bind(ref f);
            Keep(ref sceneDepth, t.DepthDesc, false); g.CopyDepth(sceneDepth!, t);
            (skySeen[0], skySeen[1]) = (skySeen[1], skySeen[0]); learnt = true;
            g.CsRead(0, scene); g.CsRead(1, sceneDepth); g.CsRead(9, skySeen[1]); g.CsWrite(0, skySeen[0]); g.Compute(compute["SkyLearn"], 32, 8); g.CsWrite(0, null); g.CsRead(0, null); g.CsRead(1, null);
            SkyFromSeen();
        }

        private void SkyFromSeen()
        {
            g.CsRead(9, skySeen[0]); g.CsWrite(0, skyRows); g.Compute(compute["SkyRows"], 1, 1); g.CsWrite(0, null);
            g.CsRead(10, skyRows); g.CsWrite(0, sky); g.Compute(compute["SkyFill"], 32, 16); g.CsWrite(0, null); g.CsRead(9, null); g.CsRead(10, null); g.Mips(sky);
        }

        private void Ripples(in FrameData f, float seconds)
        {
            float amp = f.Wave.X, wind = MathF.Min(1f + amp * 3.9f, 22f), len = MathF.Sqrt(2f); float dx = -(f.WaveDir.X + f.WaveDir.Y) / len, dz = -(f.WaveDir.X - f.WaveDir.Y) / len;
            bool fresh = MathF.Abs(wind - rippleWind) > 0.6f || MathF.Abs(dx - rippleX) + MathF.Abs(dz - rippleZ) > 0.08f; if (fresh) { rippleWind = wind; rippleX = dx; rippleZ = dz; }
            float slope = 0.0008f + 0.0036f * wind; // the wind raises longer waves the harder it blows
            F4 a = new F4(61f, 1.0f, 1.2f + 0.85f * wind, slope * 0.80f), b = new F4(7.9f, 0.07f, 1.0f, slope * 0.55f);
            if (fresh)
                for (int i = 0; i < 2; i++) { g.Upload(rippleCb, new RippleData { Patch = i == 0 ? a : b, Wind = new F4(dx, dz, 11 + i, 0f) }); g.Constant(2, rippleCb); g.CsWrite(0, start[i]); g.Compute(compute["RippleStart"], 32, 32); g.CsWrite(0, null); }
            g.Upload(rippleCb, new RippleData { Patch = a, Wind = new F4(dx, dz, 0f, seconds), PatchB = b }); g.Constant(2, rippleCb);
            g.CsRead(0, start[0]); g.CsRead(2, start[1]); g.CsWrite(1, half[0]); g.CsWrite(2, half[1]); g.Compute(compute["RippleStep"], 32, 32); g.CsWrite(1, null); g.CsWrite(2, null); g.CsRead(0, null); g.CsRead(2, null);
            for (int i = 0; i < 2; i++)
            {
                g.CsRead(1, half[i]); g.CsWrite(1, half[2]); g.Compute(compute["RippleRows"], 1, 256); g.CsWrite(1, null); g.CsRead(1, null);
                g.CsRead(1, half[2]); g.CsWrite(1, half[i]); g.Compute(compute["RippleColumns"], 1, 256); g.CsWrite(1, null); g.CsRead(1, null);
            }
            g.CsRead(1, half[0]); g.CsRead(2, half[1]); g.CsWrite(0, ripple[0]); g.CsWrite(2, ripple[1]); g.CsWrite(3, move); g.CsWrite(4, churn); g.Compute(compute["RippleDone"], 32, 32);
            g.CsWrite(0, null); g.CsWrite(2, null); g.CsWrite(3, null); g.CsWrite(4, null); g.CsRead(1, null); g.CsRead(2, null); g.Mips(ripple[0]); g.Mips(ripple[1]); g.Mips(move);
        }

        // ---- drawing ----

        public void Draw(FrameInput input, in Target t)
        {
            bool below = input.Data.SunLight.W > 0f; var f = input.Data; f.Grid = new F4(gridX, gridZ, cell, gridKnown ? o.Grid : 0); f.GridOld = new F4(gridX, gridZ, owed, 1f);
            f.Screen = new F4(t.ColourDesc.Width, t.ColourDesc.Height, 1f / t.ColourDesc.Width, 1f / t.ColourDesc.Height);
            f.Sun.W = input.Linear ? 0f : 1f;
            if (input.SkyCube != IntPtr.Zero) { using var cube = g.Wrap(input.SkyCube, input.Linear); if ((cube.Desc.Misc & 4) != 0) { Reflect(cube, ref f); if (learnt) SkyFromSeen(); } }
            if (!skyKnown) Reflect(null, ref f);
            Bind(ref f);
            Keep(ref scene, t.ColourDesc, input.Linear); Keep(ref sceneDepth, t.DepthDesc, false); g.CopyDepth(sceneDepth!, t);
            g.VsRead(2, around);
            g.PsRead(1, sceneDepth); g.PsRead(2, around); g.PsRead(3, ripple[0]); g.PsRead(4, ripple[1]); g.PsRead(5, foam); g.PsRead(6, sky);
            if (input.DrawSea) MeshWaves();
            bool tell = input.Depths != IntPtr.Zero; if (tell && (depths == null || depthsOf != input.Depths)) { depths?.Dispose(); depths = g.WrapTarget(depthsOf = input.Depths, Format.R32F); }
            tell = tell && depths!.Width == t.ColourDesc.Width && depths.Height == t.ColourDesc.Height;
            if (tell) { g.Targets(depths, null); g.Pipeline(fullVs, seenPs, solid, always, twoSided); g.Draw(3); }
            tell &= !below;
            Clock.Mark("copy");
            var far = Flipped(f.ViewProj) ? cullA : cullB; // draw only the far sides of the box, whichever way up the picture is
            g.CopyColour(scene!, t); g.PsRead(0, scene);

            if (input.DrawDeck) Each(input, b => { g.Targets(target, false); g.Pipeline(wetVs, wetPs, solid, always, far); g.PsRead(8, b.Bed); g.PsRead(9, b.Wet); g.PsRead(16, b.Inside); g.Draw(36); }, t);
            Clock.Mark("wet hull");
            g.Targets(t, true);
            Holds(input);
            if (input.DrawSea) { g.VsRead(14, waves); g.VsRead(3, move); g.VsRead(5, foam); g.Pipeline(seaVs, seaPs, solid, near, twoSided, 5); g.Draw(2 * (128 + 1), 128 * o.Levels); }
            Clock.Mark("draw sea");
            if (input.DrawDeck)
                Each(input, b =>
                {
                    g.VsRead(5, foam); g.VsRead(7, b.Deck); g.VsRead(8, b.Bed); g.VsRead(13, b.Face);
                    g.Pipeline(deckVs, deckPs, solid, near, twoSided, 5); g.Draw(2 * b.Width, b.Length - 1);
                }, t);
            if (input.DrawDeck) { Pour(input, fallPs, t); if (below) Pour(input, fallSkyPs, t); }
            shown = f; poured = input.DrawDeck && !below;
            Clock.Mark("draw deck");
            sprayed = false;
            if (tell) { g.CopyDepth(sceneDepth!, t); g.Targets(depths, null); g.Pipeline(fullVs, seenSeaPs, solid, always, twoSided); g.Draw(3); g.Targets(t, true); }
            if (input.DrawSpray && !freshDrops)
            {
                // Clouds of spray are soft, so half the resolution is enough. Their thickness adds up first and is lit and laid over the picture once.
                g.CopyDepth(sceneDepth!, t); // now with the sea in it
                int w = (int)((t.ColourDesc.Width + 1) / 2), h = (int)((t.ColourDesc.Height + 1) / 2);
                if (veil != null && (veil.Width != w || veil.Height != h)) { veil.Dispose(); veil = null; }
                veil ??= g.Texture(w, h, Format.Rgba16F, target: true);
                g.VsRead(10, drops); g.VsRead(11, alive); g.PsRead(0, sprayTex);
                g.Targets(veil, null); g.Clear(veil, 0f, 0f, 0f, 0f); g.Pipeline(veilVs, veilPs, add, always, twoSided); g.DrawIndirect(count, 16);
                g.Targets(t, true); g.PsRead(0, veil); g.Pipeline(fullVs, overPs, over, always, twoSided); g.Draw(3);
                if (below) { g.Pipeline(fullVs, overSkyPs, over, always, twoSided); g.Draw(3); }
                g.PsRead(0, null); g.Pipeline(dropVs, dropPs, over, test, twoSided); g.DrawIndirect(count, 32);
                if (below) { g.Pipeline(dropVs, dropSkyPs, over, test, twoSided); g.DrawIndirect(count, 32); }
                sprayed = !below;
            }
            for (int i = 0; i < 24; i++) { if (i == 15) continue; g.PsRead(i, null); g.VsRead(i, null); }
            Clock.Mark("draw spray");
        }

        private Resource? depths; private IntPtr depthsOf;

        // The sea is one sheet that passes through every ship. This tells its pixels, and the spray, where a ship keeps them out.
        private void Holds(FrameInput input)
        {
            HullsData h = default;
            for (int c = 0; c < MaxCrafts; c++)
            {
                var b = input.Crafts[c]; var inside = b?.Inside; g.PsRead(16 + c, inside); g.VsRead(16 + c, inside); g.PsRead(20 + c, input.DrawDeck ? b?.Bed : null); if (b == null) continue; // nothing bound reads as open to the sea
                var p = input.Poses[c]; var m = b.Map; float* v = h.V + c * 20;
                v[0] = p.Rx; v[1] = p.Ry; v[2] = p.Rz; v[3] = p.Px; v[4] = p.Ux; v[5] = p.Uy; v[6] = p.Uz; v[7] = p.Py; v[8] = p.Fx; v[9] = p.Fy; v[10] = p.Fz; v[11] = p.Pz;
                v[12] = m.OriginX; v[13] = m.OriginZ; v[14] = m.Size; v[15] = b.Floor; v[16] = m.Width; v[17] = m.Length; v[19] = input.DrawDeck ? b.Fine : 0; // without water on deck the sea is not to be left out there
                float x = input.Data.Eye.X - p.Px, y = input.Data.Eye.Y - p.Py, z = input.Data.Eye.Z - p.Pz;
                // Under a roof, or deep in a shaft or a hold that is open at the top. The eye of someone who stands behind a bulwark is outside.
                float right = x * p.Rx + y * p.Ry + z * p.Rz, up = x * p.Ux + y * p.Uy + z * p.Uz, ahead = x * p.Fx + y * p.Fy + z * p.Fz; int room = b.Room(right, up, ahead);
                if (room == 2 || room == 1 && b.Room(right, up + 2.5f, ahead) > 0) h.V[18] = 1f;
            }
            g.Upload(hullsCb, h); g.Constant(3, hullsCb);
        }

        private void MeshWaves() { g.CsWrite(0, waves); g.Compute(compute["SeaWaves"], 17, (131 * o.Levels + 7) / 8); g.CsWrite(0, null); }
        /// <summary>Only the wave heights of the sea mesh, for tests.</summary>
        public void MeshWaves(FrameInput input) { var f = input.Data; Bind(ref f); MeshWaves(); }
        public Resource Waves => waves;

        private static bool Flipped(in F44 m)
        {
            // Sign of the determinant of the part that turns world directions into screen x, y and distance.
            float ax = m.A.X, ay = m.A.Y, aw = m.A.W, bx = m.B.X, by = m.B.Y, bw = m.B.W, cx = m.C.X, cy = m.C.Y, cw = m.C.W;
            return ax * (by * cw - bw * cy) - bx * (ay * cw - aw * cy) + cx * (ay * bw - aw * by) < 0f;
        }

        private Target target;
        private void Each(FrameInput input, Action<CraftBody> draw, in Target t)
        {
            target = t;
            for (int c = 0; c < MaxCrafts; c++) { var b = input.Crafts[c]; if (b == null || b.Fresh) continue; Show(b, input.Poses[c]); draw(b); }
        }

        // The picture shows the ship where it is now, which can be a fraction of a step past the simulated pose.
        private void Show(CraftBody b, in Pose at) { var pose = b.Pose; var old = b.Old; b.Pose = b.Old = at; Load(b, 1f, 1f, 1f, b.Floor); b.Pose = pose; b.Old = old; }

        private void Keep(ref Resource? r, in TextureDesc like, bool linear)
        {
            if (r != null && (r.Desc.Width != like.Width || r.Desc.Height != like.Height)) { r.Dispose(); r = null; }
            r ??= g.CopyTarget(like, linear);
        }
    }

    /// <summary>GPU time per stage, read back a few frames later so it never stalls.</summary>
    public sealed unsafe class GpuClock : IDisposable
    {
        private const int Frames = 6, Most = 40;
        private readonly GpuDevice g; private readonly ComObject[,] stamps = new ComObject[Frames, Most]; private readonly ComObject[] spans = new ComObject[Frames];
        private readonly string[,] names = new string[Frames, Most]; private readonly int[] used = new int[Frames]; private int frame; private bool open;
        public readonly Dictionary<string, double> Ms = new Dictionary<string, double>(); public double Total; public bool Enabled;

        public GpuClock(GpuDevice gpu) { g = gpu; for (int f = 0; f < Frames; f++) { spans[f] = g.TimeQuery(true); for (int i = 0; i < Most; i++) stamps[f, i] = g.TimeQuery(false); } }

        public void Begin()
        {
            if (!Enabled) return;
            int f = frame % Frames; if (used[f] > 0) Read(f);
            used[f] = 0; g.BeginQuery(spans[f]); open = true; Mark("");
        }
        public void Mark(string name) { if (!open) return; int f = frame % Frames; if (used[f] >= Most) return; names[f, used[f]] = name; g.EndQuery(stamps[f, used[f]++]); }
        public void End() { if (!open) return; g.EndQuery(spans[frame % Frames]); open = false; frame++; }

        private void Read(int f)
        {
            ulong* span = stackalloc ulong[2]; if (!g.QueryResult(spans[f], span, 16) || (uint)span[1] != 0) return;
            ulong last = 0, first = 0; var sum = new Dictionary<string, double>();
            for (int i = 0; i < used[f]; i++)
            {
                ulong t; if (!g.QueryResult(stamps[f, i], &t, 8)) return;
                if (i == 0) first = t; else { sum.TryGetValue(names[f, i], out double had); sum[names[f, i]] = had + (t - last) * 1000.0 / span[0]; }
                last = t;
            }
            foreach (var p in sum) Ms[p.Key] = Ms.TryGetValue(p.Key, out double old) ? old + (p.Value - old) * 0.1 : p.Value;
            double total = (last - first) * 1000.0 / span[0]; Total = Total == 0 ? total : Total + (total - Total) * 0.1;
        }
        public void Dispose() { foreach (var s in stamps) s.Dispose(); foreach (var s in spans) s.Dispose(); }
    }
}
