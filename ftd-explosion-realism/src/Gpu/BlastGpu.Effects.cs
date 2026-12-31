using System;
using FtdExplosionRealism.Core;

namespace FtdExplosionRealism.Gpu
{
    /// <summary>Everything that is not a cloud, a plume or a fire that lasts: sparks, wisps, pressure waves, marks and light on the sea, glare. BlastGpu calls these in the order below.</summary>
    public sealed unsafe partial class BlastGpu
    {
        private ComObject glareVs = null!, sparkVs = null!, sparkPs = null!, wispVs = null!, wispPs = null!, seaPs = null!, wavePs = null!, glareBright = null!, glareDown = null!, glareUp = null!, glareOver = null!, soft = null!, screen = null!, more = null!;
        private Resource seenWisps = null!, seenSparks = null!, draws = null!;
        private readonly Resource?[] glare = new Resource?[4]; // 1/4 of the picture, then half of that each time
        private float parcelsLeft, wispsLeft, sparksLeft, hotLeft; // seconds until the last one that was born is gone for certain. At 0 their passes are skipped

        /// <summary>From the constructor, on any thread: create only, never use the context.</summary>
        private void MakeEffects(Func<string, byte[]> shader)
        {
            foreach (var n in new[] { "EmitSparks", "MoveSparks", "EmitWisps", "MoveWisps", "ListShown" }) compute[n] = Own(g.ComputeShader(shader(n)));
            ComObject Ps(string n) => Own(g.PixelShader(shader(n)));
            glareVs = Own(g.VertexShader(shader("GlareVertex"))); sparkVs = Own(g.VertexShader(shader("SparkVertex"))); sparkPs = Ps("SparkPixel"); wispVs = Own(g.VertexShader(shader("WispVertex"))); wispPs = Ps("WispPixel");
            seaPs = Ps("SeaPixel"); wavePs = Ps("WavePixel"); glareBright = Ps("GlareBright"); glareDown = Ps("GlareDown"); glareUp = Ps("GlareUp"); glareOver = Ps("GlareOver");
            soft = Own(g.Blend(2, 6)); screen = Own(g.Blend(2, 4)); more = Own(g.Blend(2, 2)); // these never touch the alpha of the game's picture
            seenWisps = Own(g.Structured(limits.Parcels + Groups(limits.Parcels) * 2, 4)); seenSparks = Own(g.Structured(limits.Sparks + Groups(limits.Sparks) * 2, 4)); draws = Own(g.Arguments(new uint[] { 0, 1, 0, 0, 0, 1, 0, 0 }));
        }

        /// <summary>Release what depends on the size of the picture. The rest is owned.</summary>
        private void DropEffects() { for (int i = 0; i < glare.Length; i++) { glare[i]?.Dispose(); glare[i] = null; } }

        /// <summary>Parcels is bound for writing at u0, reach at u1, boxes at u2. Births of all wisps, whatever their shape, and all their movement, before the clouds move.</summary>
        private void SimulateEffects(Picture p)
        {
            float dt = p.Frame.Step.X; bool born = false; wispsLeft = MathF.Max(0f, wispsLeft - dt); sparksLeft = MathF.Max(0f, sparksLeft - dt); parcelsLeft = MathF.Max(0f, parcelsLeft - dt); hotLeft = MathF.Max(0f, hotLeft - dt);
            for (int i = 0; i < p.EmitterCount; i++)
            {
                ref var e = ref p.Emitters[i]; float until = e.Speed.W + e.Body.W + 0.1f; if (e.Kind < Kind.Ember) parcelsLeft = MathF.Max(parcelsLeft, until + 0.5f); if (e.Stuff.X > 0.3f && e.Kind < Kind.Ember) hotLeft = MathF.Max(hotLeft, e.Speed.W + 2.5f);
                if (e.Kind >= Kind.Ember) sparksLeft = MathF.Max(sparksLeft, until + 1f); // 1: a splash lives on
                else if (e.Kind == Kind.Wisp || e.Shape == Shape.Trail || e.Shape == Shape.Kick) { wispsLeft = MathF.Max(wispsLeft, until); born = true; }
            }
            var none = stackalloc uint[8] { 0, 1, 0, 0, 0, 1, 0, 0 }; g.Update(draws, none, 32); if (wispsLeft <= 0f) return;
            if (born) { g.CsRead(5, sceneDepth); g.Compute(compute["EmitWisps"], Groups(p.ParcelBirths), 1); g.CsRead(5, null); }
            g.CsRead(1, LightMap); g.CsWrite(4, seenWisps); g.Compute(compute["MoveWisps"], Groups(limits.Parcels), 1); List(limits.Parcels, 0); g.CsRead(1, null); Clock.Mark("wisps");
        }

        private void MoveSparks(Picture p)
        {
            if (sparksLeft <= 0f) return;
            g.CsWrite(0, Sparks); if (p.SparkBirths > 0) g.Compute(compute["EmitSparks"], Groups(p.SparkBirths), 1);
            g.CsWrite(4, seenSparks); g.Compute(compute["MoveSparks"], Groups(limits.Sparks), 1); List(limits.Sparks, 16); g.CsWrite(0, null);
        }

        // What MoveWisps or MoveSparks marked at u4, as a list in the order of the ring. at: byte in draws where its length goes.
        private void List(int slots, int at)
        {
            g.Upload(passCb, new F4(BitConverter.Int32BitsToSingle(slots), BitConverter.Int32BitsToSingle(at), 0f, 0f)); g.CsWrite(5, draws); g.Compute(compute["ListShown"], Groups(slots), 1); g.CsWrite(4, null); g.CsWrite(5, null);
        }

        /// <summary>Marks and lamp light on the sea, then pressure waves, straight onto the picture. Returns whether anything was drawn.</summary>
        private bool UnderSmoke(Picture p, in Target t)
        {
            bool sea = p.Frame.Sea.Z > 0.5f && p.Frame.Sea.W < 0.5f && p.MarkCount + p.LampCount > 0, waves = p.FrontCount > 0; if (!sea && !waves) return false;
            g.Targets(t, false); g.PsRead(2, noise); g.PsRead(5, sceneDepth);
            if (sea) { g.Upload(passCb, new F4(BitConverter.Int32BitsToSingle(solidFresh ? 1 : 0), 0f, 0f, 0f)); g.PsRead(4, scene); g.PsRead(9, solidFresh ? solidDepth : null); solidFresh = false; g.Pipeline(fullVs, seaPs, solid, always, anySide); g.Draw(3); Clock.Mark("sea"); }
            if (waves) { if (sea) { g.PsRead(4, null); g.CopyColour(scene!, t); } g.PsRead(4, scene); g.Pipeline(fullVs, wavePs, solid, always, anySide); g.Draw(3); Clock.Mark("waves"); }
            g.PsRead(4, null); return true;
        }

        private bool HasWisps(Picture p) => wispsLeft > 0f;

        /// <summary>Half and halfFar are bound as targets and hold clouds, plumes and flames. Wisps are added here.</summary>
        private void InSmoke(Picture p, in Target t)
        {
            if (wispsLeft <= 0f) return;
            g.PsRead(2, noise); g.PsRead(5, sceneDepth); g.PsRead(8, rawFar); /* halfFar is being drawn on */ g.VsRead(0, Parcels); g.VsRead(1, seenWisps); g.Pipeline(wispVs, wispPs, over, always, anySide); g.DrawIndirect(draws, 0);
            g.PsRead(8, null); g.VsRead(0, null); g.VsRead(1, null); Clock.Mark("draw wisps");
        }

        /// <summary>Last, at full resolution: glare, then sharp sparks.</summary>
        private void OverSmoke(Picture p, in Target t)
        {
            bool fire = p.HearthCount > 0, smoke = p.Frame.March.W > 0f || wispsLeft > 0f || fire || puffs > 0;
            if (p.LampCount > 0 || fire || hotLeft > 0f && smoke) Glare(p, t, smoke);
            if (sparksLeft <= 0f) return;
            g.Upload(passCb, new F4(BitConverter.Int32BitsToSingle(smoke ? 1 : 0), 0f, 0f, 0f)); g.Targets(t, true); g.VsRead(0, Sparks); g.VsRead(1, seenSparks); g.VsRead(6, smoke ? half : null); g.VsRead(7, smoke ? halfFar : null); g.PsRead(2, noise);
            g.Pipeline(sparkVs, sparkPs, soft, test, anySide); g.DrawIndirect(draws, 16); g.VsRead(0, null); g.VsRead(1, null); g.VsRead(6, null); g.VsRead(7, null); Clock.Mark("draw sparks");
        }

        private void Glare(Picture p, in Target t, bool smoke)
        {
            int w = ((int)t.ColourDesc.Width + 3) / 4, h = ((int)t.ColourDesc.Height + 3) / 4, n = glare.Length;
            if (glare[0] != null && (glare[0]!.Width != w || glare[0]!.Height != h)) for (int i = 0; i < n; i++) { glare[i]!.Dispose(); glare[i] = null; }
            for (int i = 0; i < n; i++) glare[i] ??= g.Texture(Math.Max(1, w >> i), Math.Max(1, h >> i), Format.Rgba16F, target: true);
            if (smoke)
            {
                Pass(half!, glare[0]!, glareBright, solid); for (int i = 1; i < n; i++) Pass(glare[i - 1]!, glare[i]!, glareDown, solid);
                for (int i = n - 1; i > 0; i--) Pass(glare[i]!, glare[i - 1]!, glareUp, more);
            }
            else { g.Targets(glare[0], null); g.Clear(glare[0]!, 0f, 0f, 0f, 0f); }
            g.Targets(t, false); g.VsRead(5, sceneDepth); g.PsRead(6, glare[0]); g.Pipeline(glareVs, glareOver, screen, always, anySide); g.Draw(3); g.PsRead(6, null); g.VsRead(5, null); Clock.Mark("glare");

            void Pass(Resource from, Resource to, ComObject how, ComObject blend)
            {
                g.PsRead(6, null); g.Targets(to, null); g.Upload(passCb, new F4(1f / to.Width, 1f / to.Height, 1f / from.Width, 1f / from.Height)); g.PsRead(6, from); g.Pipeline(fullVs, how, blend, always, anySide); g.Draw(3);
            }
        }
    }
}
