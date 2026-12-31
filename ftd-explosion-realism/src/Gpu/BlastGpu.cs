using System;
using System.Collections.Generic;
using FtdExplosionRealism.Core;

namespace FtdExplosionRealism.Gpu
{
    /// <summary>
    /// Simulates and draws one picture's worth of blasts. The constructor may run on any thread and only creates things.
    /// Render runs on the render thread, between GpuDevice.Begin and End, with the game's picture bound.
    /// </summary>
    public sealed unsafe partial class BlastGpu : IDisposable
    {
        private readonly GpuDevice g; private readonly Limits limits; private readonly List<IDisposable> owned = new List<IDisposable>();
        private readonly Dictionary<string, ComObject> compute = new Dictionary<string, ComObject>();
        private readonly ComObject fullVs, overPs, boxVs, marchPs, smooth, wrap, solid, whole, over, test, always, anySide, calmPs;
        private readonly Resource frameCb, cloudCb, lampCb, frontCb, markCb, emitterCb, passCb, tideCb, latticeCb, reach, scratch, noise; private SwellShape? shape;
        private Resource? scene, sceneDepth, raw, rawFar, half, halfFar; private TextureDesc sceneIs, depthIs; // raw: clouds, plumes and flames as marched, half: the same without grain, then with wisps
        private bool ready; private int head;
        public GpuClock Clock { get; private set; } = null!;

        // For tests and the lab.
        public Resource Parcels { get; } public Resource Sparks { get; } public Resource Atlas { get; } public Resource LightMap { get; } public Resource Boxes { get; }
        public Resource? Half => half;

        public BlastGpu(GpuDevice gpu, Limits limits, Func<string, byte[]> shader)
        {
            g = gpu; this.limits = limits;
            try
            {
                foreach (var n in new[] { "EmitParcels", "MoveParcels", "FitBoxes", "Paint", "MakeNoise", "Fill", "Wipe", "Shade" }) compute[n] = Own(g.ComputeShader(shader(n)));
                fullVs = Own(g.VertexShader(shader("FullVertex"))); overPs = Own(g.PixelShader(shader("OverPixel"))); boxVs = Own(g.VertexShader(shader("BoxVertex"))); marchPs = Own(g.PixelShader(shader("MarchPixel"))); calmPs = Own(g.PixelShader(shader("CalmPixel")));
                smooth = Own(g.Sampler(true, 3)); wrap = Own(g.Sampler(true, 1));
                solid = Own(g.Blend(0, 0)); whole = Own(g.Blend(0, 0, 15)); /* solid leaves the alpha of the game's picture alone */ over = Own(g.Blend(2, 6, 15)); test = Own(g.DepthState(true, false, 7)); always = Own(g.DepthState(false, false, 8)); anySide = Own(g.Raster(1));
                frameCb = Own(g.Constants(sizeof(FrameData))); cloudCb = Own(g.Constants(sizeof(Cloud) * Limits.MostClouds)); lampCb = Own(g.Constants(sizeof(Lamp) * Limits.MostLamps)); frontCb = Own(g.Constants(sizeof(Front) * Limits.MostFronts));
                markCb = Own(g.Constants(sizeof(Mark) * Limits.MostMarks)); emitterCb = Own(g.Constants(sizeof(Emitter) * Limits.MostEmitters)); passCb = Own(g.Constants(16)); tideCb = Own(g.Constants(sizeof(Swell))); latticeCb = Own(g.Constants(1024));
                Parcels = Own(g.Structured(limits.Parcels, Picture.ParcelBytes)); Sparks = Own(g.Structured(limits.Sparks, Picture.SparkBytes));
                reach = Own(g.Structured(Limits.MostClouds * 16, 4)); Boxes = Own(g.Structured(Limits.MostClouds * 4, 16)); scratch = Own(g.Raw(limits.CellsPerPicture * 4));
                Atlas = Own(g.Volume(limits.AtlasWidth, limits.Cells, limits.Cells, Format.Rgba16F)); LightMap = Own(g.Volume(limits.AtlasWidth / 2, limits.Cells / 2, limits.Cells / 2, Format.Rgba16F)); noise = Own(g.Volume(64, 64, 64, Format.R16F));
                MakeEffects(shader); MakeFires(shader); MakePlumes(shader);
                Clock = Own(new GpuClock(g));
            }
            catch { Dispose(); throw; } // nobody else could: the caller never gets this object
        }

        private T Own<T>(T x) where T : IDisposable { owned.Add(x); return x; }
        public void Dispose() { foreach (var x in owned) x.Dispose(); scene?.Dispose(); sceneDepth?.Dispose(); solidDepth?.Dispose(); DropHalf(); DropEffects(); }

        private Resource? solidDepth; private TextureDesc solidIs; private bool solidFresh;
        /// <summary>Keeps the depth of hulls and land alone. Call before any sea is drawn, once per picture.</summary>
        public void KeepSolid(in Target t) { Keep(ref solidDepth, ref solidIs, t.DepthDesc); g.CopyDepth(solidDepth!, t); solidFresh = true; }

        public void Render(Picture p, in Target t)
        {
            Budget(p, t); Idle = Unseen(p); if (Idle) { Clock.Rest(); return; }
            Clock.Begin();
            Keep(ref scene, ref sceneIs, t.ColourDesc); Keep(ref sceneDepth, ref depthIs, t.DepthDesc); g.CopyColour(scene!, t); g.CopyDepth(sceneDepth!, t); Clock.Mark("copies");
            p.Frame.Screen = new F4(t.View.Width, t.View.Height, 1f / t.View.Width, 1f / t.View.Height);
            g.Upload(frameCb, p.Frame); g.Upload(cloudCb, p.Clouds, Limits.MostClouds); g.Upload(lampCb, p.Lamps, p.LampCount); g.Upload(frontCb, p.Fronts, p.FrontCount); g.Upload(markCb, p.Marks, p.MarkCount); g.Upload(emitterCb, p.Emitters, p.EmitterCount);
            g.Upload(tideCb, p.Tide); if (p.Shape != null && !ReferenceEquals(p.Shape, shape)) { shape = p.Shape; g.Upload(latticeCb, shape.Lattice, 256); }
            g.Constant(0, frameCb); g.Constant(1, cloudCb); g.Constant(2, lampCb); g.Constant(3, frontCb); g.Constant(4, markCb); g.Constant(5, emitterCb); g.Constant(6, passCb); g.Constant(9, tideCb); g.Constant(10, latticeCb); g.Sampler(0, smooth); g.Sampler(1, wrap);
            if (!ready) Prepare();
            Simulate(p); Draw(p, t);
            Clock.End();
        }

        /// <summary>The last picture needed nothing at all from the card.</summary>
        public bool Idle { get; private set; }

        /// <summary>Only smoke that nobody sees, such as the exhaust of a ship behind the camera. Then the picture need not even be copied.</summary>
        private bool Unseen(Picture p) => puffs == 0 && p.Frame.March.W == 0f && p.EmitterCount + p.LampCount + p.FrontCount + p.MarkCount + p.HearthCount == 0 && parcelsLeft <= 0f && wispsLeft <= 0f && sparksLeft <= 0f && hotLeft <= 0f;

        /// <summary>
        /// Steps per ray for each cloud: fewer for a small one on the screen, and all shrink together when the picture would cost more
        /// than its budget. A cloud's radius is only guessed here, because its true box never leaves the GPU.
        /// </summary>
        private void Budget(Picture p, in Target t)
        {
            float h = t.View.Height / limits.Divide, screen = h * t.View.Width / limits.Divide, zoom = new V3(p.Frame.ViewProj.A.Y, p.Frame.ViewProj.B.Y, p.Frame.ViewProj.C.Y).Length * h * 0.5f, all = 0f; int n = (int)p.Frame.March.W; var eye = p.Frame.Eye.Xyz;
            for (int k = 0; k < n; k++)
            {
                ref var c = ref p.Clouds[(int)p.Clouds[k].Build.Z]; float r = c.Look.X * (1.2f + 0.4f * MathF.Sqrt(c.Origin.W) * Math.Clamp(7f / c.Look.X, 1f, 4f)) /* a small one rises and spreads further for its size */, far = (c.Origin.Xyz - eye).Length, wide = r * zoom / MathF.Max(far, r), near = r * zoom / MathF.Max(far - 0.7f * r, r); // close by, its near side covers more than its middle
                c.Build.Y = Math.Clamp(10f + wide * 0.4f, 10f, limits.RaySteps); all += MathF.Min(4f * near * near, screen) * c.Build.Y;
            }
            float cut = limits.RayBudget * 1e6f / MathF.Max(all, 1f); if (cut < 1f) for (int k = 0; k < n; k++) { ref var c = ref p.Clouds[(int)p.Clouds[k].Build.Z]; c.Build.Y = MathF.Max(8f, c.Build.Y * cut); }
            BudgetFires(p, zoom, screen); SortPlumes(p, zoom, screen);
        }

        // New memory holds whatever was there before.
        private void Prepare()
        {
            foreach (var r in new[] { Parcels, Sparks, reach, Boxes, Atlas, LightMap, scratch }) g.ClearWritable(r);
            g.CsWrite(1, reach); g.CsWrite(2, Boxes); g.Compute(compute["FitBoxes"], 1, 1); g.CsWrite(1, null); // sets the reach to "nothing yet"
            g.CsWrite(2, noise); g.Compute(compute["MakeNoise"], 16, 16, 16); g.CsWrite(2, null); ready = true;
        }

        private void Simulate(Picture p)
        {
            g.CsWrite(0, Parcels); g.CsWrite(1, reach); g.CsWrite(2, Boxes);
            if (p.ParcelBirths > 0) g.Compute(compute["EmitParcels"], Groups(p.ParcelBirths), 1);
            SimulateEffects(p);
            if (parcelsLeft <= 0f && p.Frame.March.W == 0f) { g.CsWrite(0, null); g.CsWrite(1, null); g.CsWrite(2, null); MoveSparks(p); Clock.Mark("sparks"); KindleFires(p); return; } // only plumes and fires: every parcel is dead, and moving the dead changes nothing
            g.Compute(compute["MoveParcels"], Groups(limits.Parcels), 1); g.Compute(compute["FitBoxes"], 1, 1); g.CsWrite(1, null); g.CsWrite(2, null); Clock.Mark("move");
            for (int e = p.EmitterCount - 1; e >= 0; e--) if (p.Emitters[e].Kind < Kind.Ember && p.Emitters[e].Start + p.Emitters[e].Count == p.ParcelBirths) head = (int)((p.Emitters[e].First + p.Emitters[e].Count) % limits.Parcels);
            g.Upload(passCb, new F4(BitConverter.Int32BitsToSingle(head), 0f, 0f, 0f)); g.CsRead(3, Boxes); g.CsWrite(3, scratch); g.Compute(compute["Paint"], Groups(limits.Parcels), 1); g.CsWrite(0, null); Clock.Mark("paint");
            g.CsWrite(0, Atlas); Each(p, "Fill", 1); g.CsWrite(0, null); Each(p, "Wipe", 2); g.CsWrite(3, null); Clock.Mark("fill");
            g.CsRead(0, Atlas); g.CsWrite(1, LightMap); Each(p, "Shade", 2); g.CsWrite(1, null); g.CsRead(0, null); g.CsRead(3, null); Clock.Mark("light");
            MoveSparks(p); Clock.Mark("sparks"); KindleFires(p);
        }

        private static int Groups(int n) => (n + 63) / 64;

        /// <summary>One dispatch for every cloud whose grid is rebuilt in this picture.</summary>
        private void Each(Picture p, string shader, int coarser)
        {
            for (int i = 0; i < p.CloudCount; i++)
            {
                var c = p.Clouds[i]; if (c.Place.W <= 0f || c.Build.X < 0f) continue;
                g.Upload(passCb, new F4(BitConverter.Int32BitsToSingle(i), 0f, 0f, 0f)); int n = ((int)c.Place.W / coarser + 3) / 4; g.Compute(compute[shader], n, n, n);
            }
        }

        private void Draw(Picture p, in Target t)
        {
            int w = (t.ColourDesc.Width == 0 ? 1 : (int)t.ColourDesc.Width + limits.Divide - 1) / limits.Divide, h = ((int)t.ColourDesc.Height + limits.Divide - 1) / limits.Divide;
            if (half != null && (half.Width != w || half.Height != h)) DropHalf();
            if (half == null) { raw = g.Texture(w, h, Format.Rgba16F, target: true); rawFar = g.Texture(w, h, Format.Rgba16F, target: true); half = g.Texture(w, h, Format.Rgba16F, target: true); halfFar = g.Texture(w, h, Format.Rgba16F, target: true); }
            int clouds = (int)p.Frame.March.W;
            if (UnderSmoke(p, t)) g.CopyColour(scene!, t); // smoke is laid over what was just drawn
            if (clouds > 0 || HasWisps(p) || p.HearthCount > 0 || puffs > 0)
            {
                g.TwoTargets(raw!, rawFar!); g.Clear(raw!, 0f, 0f, 0f, 0f); g.Clear(rawFar!, 0f, 0f, 0f, 0f);
                g.VsRead(3, Boxes); g.PsRead(0, Atlas); g.PsRead(1, LightMap); g.PsRead(2, noise); g.PsRead(3, Boxes); g.PsRead(5, sceneDepth);
                g.Pipeline(boxVs, marchPs, over, always, anySide); if (clouds > 0) g.Draw(36, clouds); Clock.Mark("march"); DrawPlumes(); DrawFires(p);
                g.TwoTargets(half, halfFar!); g.PsRead(6, raw); g.PsRead(7, rawFar); g.Pipeline(fullVs, calmPs, whole, always, anySide); g.Draw(3); g.PsRead(6, null); g.PsRead(7, null); Clock.Mark("calm"); InSmoke(p, t);
                g.Targets(t, false); g.PsRead(4, scene); g.PsRead(6, half); g.PsRead(7, halfFar); g.Pipeline(fullVs, overPs, solid, always, anySide); g.Draw(3); g.PsRead(6, null); g.PsRead(7, null); Clock.Mark("over");
            }
            OverSmoke(p, t);
        }

        private void DropHalf() { raw?.Dispose(); rawFar?.Dispose(); half?.Dispose(); halfFar?.Dispose(); raw = rawFar = half = halfFar = null; }

        // A copy between unlike textures does nothing and says nothing. was: what the copy was made for.
        private void Keep(ref Resource? r, ref TextureDesc was, in TextureDesc like)
        {
            if (r != null && (was.Width != like.Width || was.Height != like.Height || was.Format != like.Format || was.Samples != like.Samples)) { r.Dispose(); r = null; }
            if (r == null) { r = g.CopyTarget(like); was = like; }
        }
    }
}
