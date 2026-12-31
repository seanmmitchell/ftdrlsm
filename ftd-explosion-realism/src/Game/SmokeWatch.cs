using System;
using System.Collections.Generic;
using System.Reflection;
using BrilliantSkies.Core.Constants;
using BrilliantSkies.Core.Particles;
using BrilliantSkies.Effects.Regulation;
using BrilliantSkies.Effects.Regulation.Particles;
using BrilliantSkies.Ftd.Missiles;
using FtdExplosionRealism.Core;
using FtdExplosionRealism.Gpu;
using UnityEngine;

namespace FtdExplosionRealism.Game
{
    /// <summary>
    /// The game draws smoke as flat pictures: behind missiles and jets, over smoke generators, engines and steam vents. This finds what
    /// smokes, has the stage draw the same smoke as solid plumes, and hides the pictures. Those go on living unseen, so nothing else in
    /// the game changes, and all of them show again as soon as we stop. Main thread only, no memory made per frame once a source is known.
    /// </summary>
    internal sealed class SmokeWatch
    {
        private enum Kind : byte { Rocket, Launch, Jet, Generator, Steam }

        /// <summary>One particle system that travels with what it belongs to.</summary>
        private sealed class Source
        {
            public ParticleSystemWrapper Of = null!; public ParticleSystem System = null!; public Transform Place = null!; public ParticleSystemRenderer? Skin; public TrailRenderer? Ribbon; public Kind Is;
            public int Key; public bool Ours, Fresh; public Vector3 At, Speed; public float Look; public Smoke Smoke; public float Push; public bool Dry;
        }

        /// <summary>
        /// One particle system for all engines, or all steam vents. The game moves it to each opening in turn and lets one particle out. So it cannot be
        /// hidden for the openings that are ours alone: their particles are shrunk to nothing instead, and those of all others stay as they are.
        /// Read, Counted: when the particles were last looked at, and the new ones last counted. Left: some are not ours, so it has to be drawn. Least: the game's smallest size on the screen.
        /// </summary>
        private sealed class Shared { public ParticleSystem System = null!; public ParticleSystemRenderer? Skin; public ParticleSystem.Particle[] All = new ParticleSystem.Particle[1024]; public bool Steam, Fresh = true, Left; public float Read, Counted, Least; }

        /// <summary>An opening of an engine or a steam vent, or a few that lie close together, found through the particles that came out of it.</summary>
        private struct Vent { public MainConstruct Of; public Vector3 Local, Way; public float Rate, Last, Spread, Size, Floor; public int Key, Count; public bool Steam, Dry; }

        private const int Most = 112, MostVents = 64; private const float Close = 1.7f, ReadEvery = 0.1f, LookEvery = 0.2f, Tiny = 1f / 65536f, Shrunk = 1e-3f; // Tiny is a power of two, so the old size comes back to the last bit
        // Every particle system that the game may switch off when the computer is too slow is in this list. New ones come last.
        private static readonly FieldInfo? List = typeof(ProcessorLoadingParticleSystemManager).GetField("_particles", BindingFlags.Instance | BindingFlags.NonPublic);

        private readonly Dictionary<ParticleSystemWrapper, Source?> known = new Dictionary<ParticleSystemWrapper, Source?>(2048); private readonly List<Source> sources = new List<Source>(512); private readonly List<Shared> shared = new List<Shared>(4);
        private readonly Vent[] vents = new Vent[MostVents]; private int ventCount;
        private readonly List<MainConstruct> craft = new List<MainConstruct>(64); private List<ParticleSystemWrapper>? list; private float nextSurvey, reach; private int nextKey = 1; private bool blind = List == null;

        /// <summary>How many sources smoke with our smoke now.</summary>
        public int Count { get; private set; } public int Vents => ventCount;

        public SmokeWatch() { if (blind) Log.Warn("the smoke of missiles and engines cannot be found in this game version, so the game's own stays"); }

        /// <summary>Once per frame, before the stage takes its step.</summary>
        public void Step(bool wanted, Stage stage, Surroundings around, Vector3 eye, float range, float seconds)
        {
            Count = 0; if (blind) return; if (!wanted) { if (known.Count > 0) Release(); return; }
            if (list == null || Time.unscaledTime >= nextSurvey) { var all = ProcessorLoadingParticleSystemManager.Instance; list = all == null ? null : List!.GetValue(all) as List<ParticleSystemWrapper>; if (list == null) return; } if (reach <= 0f) reach = range;
            for (int i = list.Count - 1; i >= 0; i--) { var w = list[i]; if (known.ContainsKey(w)) break; Meet(w); }
            if (Time.unscaledTime >= nextSurvey) { nextSurvey = Time.unscaledTime + 0.5f; Survey(eye, range); }
            if (seconds <= 0f) return; // paused: the stage keeps what it has
            for (int i = 0; i < sources.Count; i++) if (sources[i].Ours) Follow(sources[i], stage, around, seconds);
            for (int i = 0; i < shared.Count; i++) if (shared[i].Left || Time.time - shared[i].Read >= ReadEvery) Read(shared[i], eye, range); // every frame while it is drawn, so that nothing of ours shows even once
            FollowVents(stage, around);
        }

        private int NewKey() { int k = nextKey++; if (nextKey > 1 << 30) nextKey = 1; return k; }

        // What it is can be told by its name and by what it hangs on. Asked once, because a name makes memory.
        private void Meet(ParticleSystemWrapper w)
        {
            known[w] = null; var s = w.GetSystem(); if (s == null) return; string name = s.name; var skin = s.GetComponent<ParticleSystemRenderer>();
            if (name.StartsWith("FuelEngineSmoke") || name.StartsWith("SteamVenting")) { var both = new Shared { System = s, Skin = skin, Steam = name[0] == 'S', Read = Time.time, Counted = Time.time }; if (skin != null) { skin.forceRenderingOff = true; both.Least = skin.minParticleSize; skin.minParticleSize = 0f; } shared.Add(both); return; }
            Kind kind; TrailRenderer? ribbon = null;
            if (name == "Smoke") { var fx = s.GetComponentInParent<AdvancedJetEffects>(true); if (fx == null) return; if (s.GetComponentInParent<Missile>(true) != null) { kind = Kind.Rocket; ribbon = fx.GetComponent<TrailRenderer>(); } else kind = Kind.Jet; } // the ribbon glows for a hundred metres behind a missile, right through its smoke
            else if (name == "InitSmoke") kind = Kind.Launch; else if (name.StartsWith("GenSmoke")) kind = Kind.Generator; else if (name.StartsWith("SteamSmoke")) kind = Kind.Steam; else return;
            var o = new Source { Of = w, System = s, Place = s.transform, Skin = skin, Ribbon = ribbon, Is = kind, Key = NewKey() }; known[w] = o; sources.Add(o); if ((o.Place.position - Eye).sqrMagnitude < reach * reach) Take(o, true);
        }

        private Vector3 Eye;

        private static void Take(Source o, bool ours) { if (o.Ours == ours) return; o.Ours = ours; o.Fresh = true; o.Look = 0f; if (o.Skin != null) o.Skin.forceRenderingOff = ours; if (!ours && o.Ribbon != null) o.Ribbon.forceRenderingOff = false; }

        /// <summary>Twice a second: forget what is gone, and decide what is near enough to be ours. With too many, only the nearest are.</summary>
        private void Survey(Vector3 eye, float range)
        {
            Eye = eye; int near = 0; for (int i = sources.Count - 1; i >= 0; i--)
            {
                var o = sources[i]; if (o.System == null) { known.Remove(o.Of); int last = sources.Count - 1; sources[i] = sources[last]; sources.RemoveAt(last); continue; }
                float far = (o.Place.position - eye).sqrMagnitude, limit = reach * (o.Ours ? 1.05f : 1f); bool ours = far < limit * limit; Take(o, ours); if (ours && o.System.isPlaying) near++;
            }
            reach = near > Most ? Mathf.Max(reach * 0.85f, 50f) : near < Most * 3 / 4 ? Mathf.Min(reach * 1.1f, range) : Mathf.Min(reach, range);
            for (int i = shared.Count - 1; i >= 0; i--) if (shared[i].System == null) shared.RemoveAt(i);
            if (known.Count > list!.Count + 1024) { known.Clear(); foreach (var o in sources) known[o.Of] = o; foreach (var w in list) if (!known.ContainsKey(w)) known[w] = null; } // most of what was, is no more
            craft.Clear(); if (shared.Count > 0) lock (StaticConstructablesManager.LOCK) foreach (var c in StaticConstructablesManager.Constructables) if (c != null && !c.Destroyed && c.myTransform != null && c.AABB != null && c.AABB.ShortestDistanceFromPoint(eye) < range) craft.Add(c);
            for (int i = ventCount - 1; i >= 0; i--) { var of = vents[i].Of; if (of.Destroyed || of.AABB == null || of.AABB.ShortestDistanceFromPoint(eye) < range * 1.05f) continue; vents[i] = vents[--ventCount]; vents[ventCount].Of = null!; } // too far away now: the game's smoke takes over, and the place is free
        }

        private void Follow(Source o, Stage stage, Surroundings around, float seconds)
        {
            if (o.System == null) return; var at = o.Place.position;
            if (o.Fresh) { o.Fresh = false; o.Speed = default; } else o.Speed += ((at - o.At) / seconds - o.Speed) * Mathf.Min(1f, seconds * 8f); // it moves in physics steps, so single frames jump
            o.At = at; var e = o.System.emission; if (!e.enabled || !o.System.isPlaying || !o.Place.gameObject.activeInHierarchy) { o.Look = 0f; return; }
            float rate = e.rateOverTime.constant; if (!(rate > 0.5f)) return;
            if (Time.time >= o.Look) { o.Look = Time.time + LookEvery; Look(o, rate, around); }
            if (!o.Dry) return; if (o.Ribbon != null) o.Ribbon.forceRenderingOff = true; // under water the game shows none, or bubbles
            stage.Puff(o.Key, BlastTracker.V(at), BlastTracker.V(o.Place.forward * o.Push + (o.Is >= Kind.Generator ? o.Speed : default)), o.Smoke); Count++; // what leaves a motor is so fast that the speed of the craft does not matter
        }

        // How wide, how dense and what colour, from what the game set for its own pictures. A picture is a soft ball, so its smoke is about half as wide as it is.
        private static void Look(Source o, float rate, Surroundings around)
        {
            var w = o.Of; var m = o.System.main; float size = Sound(m.startSize.constantMax, 0.2f, 40f, 1f), life = Sound(m.startLifetime.constantMax, 0.2f, 30f, 2f); var colour = m.startColor.color; float over = Mathf.Min(around.OverSea(o.At), around.OverLand(o.At)), floor = o.At.y - over; o.Dry = over > -0.2f;
            switch (o.Is)
            {
                case Kind.Rocket: o.Smoke = Smoke.Rocket(Mathf.Clamp(size * 0.5f, 0.12f, 4f), Mathf.Clamp(life * 4.5f, 4f, 14f)); o.Smoke.Thick *= Mathf.Clamp(Mathf.Sqrt(rate / 140f), 0.35f, 1.3f); o.Smoke.Colour = Linear(colour, 0.93f); o.Push = Mathf.Clamp(5f + 0.05f * o.Speed.magnitude, 5f, 14f); break;
                case Kind.Launch: o.Smoke = Smoke.Rocket(Mathf.Clamp(size * 0.16f, 0.15f, 4f), 5f); o.Smoke.Grow *= 2.2f; o.Smoke.Thick *= 0.7f; o.Smoke.Colour = Linear(colour, 0.6f); o.Push = Mathf.Clamp(w.StartSpeed, 4f, 20f); break;
                case Kind.Jet: o.Smoke = Smoke.Rocket(Mathf.Clamp(size * 0.2f, 0.12f, 4f), Mathf.Clamp(life, 2f, 7f)); o.Smoke.Thick *= 0.24f * Mathf.Clamp(rate / 200f, 0.1f, 1.3f); o.Smoke.Heat = 0f; o.Smoke.Colour = Linear(colour, 0.7f); o.Push = 14f; break;
                default:
                    bool steam = o.Is == Kind.Steam; if (o.Skin != null && o.Skin.sharedMaterial is Material skin && skin != null && skin.HasProperty(Tint)) { var t = skin.GetColor(Tint); colour = new Color(colour.r * t.r * 2f, colour.g * t.g * 2f, colour.b * t.b * 2f, colour.a * Mathf.Min(t.a * 2f, 1f)); }
                    float push = Sound(m.startSpeed.constantMax, 0f, 60f, 5f); o.Smoke = Smoke.Funnel(Mathf.Clamp(size * (steam ? 0.22f : 0.42f), 0.1f, 6f), (steam ? 1.3f : 1.5f * Mathf.Clamp01(colour.a * 1.2f)) * Mathf.Clamp(rate / 20f, 0.25f, 1.4f), Mathf.Clamp(life * (steam ? 2f : 3.5f), 2f, 16f), Linear(colour, steam ? 0.8f : 0.17f)); // the game's own picture of dark smoke starts at a quarter of the colour
                    o.Smoke.Rise = Mathf.Clamp(1f - 2f * m.gravityModifier.constantMax, -4f, 6f); o.Smoke.Grow *= 1.7f; o.Push = push * 0.45f; break; // the game's puffs swell and stop soon after they leave
            }
            o.Smoke.Floor = floor;
        }

        private static readonly int Tint = Shader.PropertyToID("_TintColor");
        private static float Sound(float x, float least, float most, float otherwise) => x > 0f && x < 1e6f ? Mathf.Clamp(x, least, most) : otherwise;
        private static V3 Linear(Color c, float k) => new V3(Part(c.r, k), Part(c.g, k), Part(c.b, k));
        private static float Part(float c, float k) => Mathf.Clamp(Mathf.Pow(Mathf.Clamp01(c), 2.2f) * k, 0.02f, 0.85f);

        // ---- engines and steam vents ----

        private void Read(Shared s, Vector3 eye, float range)
        {
            float now = Time.time, since = now - s.Read; s.Read = now; bool left = false, changed = false; int n = s.System == null ? 0 : s.System.particleCount;
            if (n > 0)
            {
                if (n > s.All.Length) s.All = new ParticleSystem.Particle[Mathf.NextPowerOfTwo(n)]; // all of them have to fit, or writing them back would lose some
                n = s.System!.GetParticles(s.All); bool deep = s.System.main.startSize3D;
                for (int i = 0; i < n; i++)
                {
                    ref var p = ref s.All[i]; if (p.startSize < Shrunk) continue; float age = p.startLifetime - p.remainingLifetime; // a new one may have lived through a whole frame already. Asking twice does no harm: what is ours is shrunk, and so counted once
                    bool ours = age >= 0f && age < since + 0.05f ? Came(p.position - p.totalVelocity * age, p.totalVelocity, age, s.Steam, p.startSize) : s.Fresh && (p.position - eye).sqrMagnitude < range * range; // what hung in the air before we came makes room for ours
                    if (ours) { Resize(ref p, Tiny, deep); changed = true; } else left = true;
                }
                if (changed) s.System.SetParticles(s.All, n);
                s.Fresh = false;
            }
            s.Left = left; if (s.Skin != null) s.Skin.forceRenderingOff = !left;
            if (now - s.Counted >= ReadEvery) { if (ventCount > 0) Settle(s.Steam, now - s.Counted); s.Counted = now; }
        }

        // To set the size in 3D marks a particle for good, so only where the game does it too.
        private static void Resize(ref ParticleSystem.Particle p, float by, bool deep) { if (deep) p.startSize3D *= by; else p.startSize *= by; }

        // The game's own picture again, as if we had never been there.
        private static void GiveBack(Shared s)
        {
            if (s.Skin != null) { s.Skin.forceRenderingOff = false; s.Skin.minParticleSize = s.Least; } if (s.System == null || s.System.particleCount == 0) return;
            if (s.System.particleCount > s.All.Length) s.All = new ParticleSystem.Particle[Mathf.NextPowerOfTwo(s.System.particleCount)];
            int n = s.System.GetParticles(s.All); bool deep = s.System.main.startSize3D; for (int i = 0; i < n; i++) if (s.All[i].startSize < Shrunk) Resize(ref s.All[i], 1f / Tiny, deep);
            s.System.SetParticles(s.All, n);
        }

        // One particle came out here, this long ago. Meanwhile the craft has moved on. False: this opening is not ours, because it is too far away or we have no place for it.
        private bool Came(Vector3 at, Vector3 way, float age, bool steam, float size)
        {
            int best = -1; float nearest = Close * Close; Vector3 local = default;
            for (int i = 0; i < ventCount; i++) { ref var v = ref vents[i]; if (v.Steam != steam || v.Of.Destroyed || v.Of.myTransform == null) continue; var l = v.Of.myTransform.InverseTransformPoint(at + v.Of.Velocity * age); float d = (l - v.Local).sqrMagnitude; if (d < nearest) { nearest = d; best = i; local = l; } }
            if (best < 0)
            {
                if (ventCount == MostVents) return false; MainConstruct? of = null; float close = 3f;
                foreach (var c in craft) { if (c.Destroyed || c.myTransform == null || c.AABB == null) continue; float d = c.AABB.ShortestDistanceFromPoint(at + c.Velocity * age); if (d < close) { close = d; of = c; } }
                if (of == null) return false; local = of.myTransform.InverseTransformPoint(at + of.Velocity * age); best = ventCount++; vents[best] = new Vent { Of = of, Local = local, Way = of.myTransform.InverseTransformDirection(way), Steam = steam, Size = size, Key = NewKey(), Floor = -1e6f, Dry = true };
            }
            ref var o = ref vents[best]; float part = o.Rate > 0f ? 0.06f : 0.5f; o.Local += (local - o.Local) * part; o.Way += (o.Of.myTransform.InverseTransformDirection(way) - o.Way) * part; o.Spread += ((local - o.Local).sqrMagnitude - o.Spread) * part; o.Size += (size - o.Size) * 0.1f; o.Count++; o.Last = Time.time; return true;
        }

        private void Settle(bool steam, float since) { float part = 1f - Mathf.Exp(-since * 1.5f); for (int i = 0; i < ventCount; i++) { ref var v = ref vents[i]; if (v.Steam != steam) continue; float rate = v.Count / since; v.Count = 0; v.Rate += (rate - v.Rate) * (v.Rate > 0f ? part : 1f); } }

        private void FollowVents(Stage stage, Surroundings around)
        {
            for (int i = ventCount - 1; i >= 0; i--)
            {
                ref var v = ref vents[i]; float quiet = Time.time - v.Last; if (quiet > 3f || v.Of.Destroyed || v.Of.myTransform == null) { vents[i] = vents[--ventCount]; vents[ventCount].Of = null!; continue; }
                if (quiet > Mathf.Clamp(3f / Mathf.Max(v.Rate, 0.1f), 0.6f, 2.5f)) continue;
                var body = v.Of.myTransform; var at = body.TransformPoint(v.Local); if ((Time.frameCount + i) % 12 == 0) { float over = Mathf.Min(around.OverSea(at), around.OverLand(at)); v.Floor = at.y - over; v.Dry = over > -0.2f; } if (!v.Dry) continue;
                float wide = (v.Steam ? 0.18f * v.Size : 0.28f) + Mathf.Sqrt(Mathf.Max(v.Spread, 0f)) * 0.9f; var smoke = v.Steam ? Smoke.Funnel(wide, 1f, 4.5f, new V3(0.75f, 0.76f, 0.78f)) : Smoke.Funnel(wide, 0.25f + 0.09f * Mathf.Min(v.Rate, 12f), 6.5f, new V3(0.10f, 0.095f, 0.09f)); smoke.Floor = v.Floor;
                stage.Puff(v.Key, BlastTracker.V(at), BlastTracker.V(body.TransformDirection(v.Way) + v.Of.Velocity), smoke); Count++;
            }
        }

        public void Shift(Vector3 by) { Eye += by; foreach (var o in sources) o.At += by; for (int i = 0; i < ventCount; i++) vents[i].Floor += by.y; }

        /// <summary>Show all pictures of the game again and forget everything.</summary>
        public void Release()
        {
            foreach (var o in sources) { if (o.Skin != null) o.Skin.forceRenderingOff = false; if (o.Ribbon != null) o.Ribbon.forceRenderingOff = false; } foreach (var s in shared) GiveBack(s);
            sources.Clear(); shared.Clear(); known.Clear(); craft.Clear(); list = null; for (int i = 0; i < ventCount; i++) vents[i].Of = null!; ventCount = Count = 0; reach = nextSurvey = 0f;
        }
    }
}
