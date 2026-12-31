using System.Runtime.InteropServices;
using FtdExplosionRealism.Core;

namespace FtdExplosionRealism.Gpu
{
    // Every struct here has a twin in Shaders/Common.hlsli. Change both or neither. tests/LayoutTests.cs checks them.

    /// <summary>cbuffer Frame, b0. The game side fills ViewProj to Sea, Stage fills Step to Count, BlastGpu fills Screen.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct FrameData
    {
        public F44 ViewProj, InvViewProj;
        /// <summary>Where the camera is. w: seconds, wrapped at 3000.</summary>
        public F4 Eye;
        /// <summary>Towards the sun. w: 1 when the picture wants gamma, which it does in this game.</summary>
        public F4 Sun;
        /// <summary>Light in linear rgb. Set these two with Light().</summary>
        public F4 SunLight, Ambient;
        /// <summary>Linear rgb. w: density per metre, negative for squared fog.</summary>
        public F4 Fog;
        /// <summary>Metres per second. w: humidity, 0 to 1, which decides whether a pressure wave makes mist.</summary>
        public F4 Wind;
        /// <summary>Calm sea level, wave amplitude, 1 if there is a sea, 1 if the camera is under it.</summary>
        public F4 Sea;
        /// <summary>Seconds since the last picture (0 while paused, more than 0.1 when pictures are slow), parcels in the ring, sparks in the ring, cells in the scratch buffer.</summary>
        public F4 Step;
        /// <summary>Steps per ray, resolution divisor, picture number mod 64, clouds to draw.</summary>
        public F4 March;
        /// <summary>Lamps, fronts, marks, emitters in use.</summary>
        public F4 Count;
        /// <summary>Width, height, 1 / width, 1 / height.</summary>
        public F4 Screen;

        /// <summary>
        /// The game's daylight is nearly all flat ambient light, which makes smoke look like cotton wool, so part of it is
        /// moved to the sun. White smoke ends up as bright as a white block of the game, never brighter.
        /// </summary>
        public void Light(F4 sun, F4 ambient)
        {
            float sunny = (sun.X + sun.Y + sun.Z) / 3f, flat = (ambient.X + ambient.Y + ambient.Z) / 3f, moved = sunny > 0.02f ? 0.45f : 0f, k = sunny > 0.02f ? 1f + moved * flat / sunny : 1f;
            float total = flat * (1f - moved) + sunny * k * 0.9f, dim = total > 0.86f ? 0.86f / total : 1f;
            SunLight = new F4(sun.X * k * dim, sun.Y * k * dim, sun.Z * k * dim, 0f); dim *= 1f - moved; Ambient = new F4(ambient.X * 0.90f * dim, ambient.Y * dim, ambient.Z * 1.10f * dim, 0f);
        }
    }

    /// <summary>
    /// cbuffer CloudList, b1. One body of smoke, fire, dust and steam. Its parcels are stored relative to Origin, so a jump of
    /// the game's coordinates only changes Origin.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Cloud
    {
        /// <summary>w: age in seconds.</summary>
        public F4 Origin;
        /// <summary>First cell in the atlas, cells per side. 0 cells: not in use.</summary>
        public F4 Place;
        /// <summary>Size of its largest blast in metres, stamp (1 to 65535, new for every use of the slot), fade 1 to 0, seed 0 to 1.</summary>
        public F4 Look;
        /// <summary>Linear colour of its dust. w: metres from Origin beyond which parcels are left out of the box.</summary>
        public F4 Tint;
        /// <summary>Multiplier for how fast heat rises, height of the surface below relative to Origin, kind of that surface (0 none, 1 sea, 2 land), warmth of the rising cap: above 0 the cloud climbs and rolls as one, and Stage lets it die down.</summary>
        public F4 Floor;
        /// <summary>First cell in the scratch buffer or -1 when this picture keeps the old grid, steps per ray, the slot to draw as the n-th from far to near (n: this index), seconds since it was last rebuilt.</summary>
        public F4 Build;
    }

    /// <summary>cbuffer LampList, b2. A flash or fire that lights things. The game side makes a Unity light of each for hull and land; shaders use them for sea and smoke.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Lamp
    {
        /// <summary>w: metres it reaches.</summary>
        public F4 At;
        /// <summary>Linear rgb times strength; 1 at a tenth of the reach is daylight. w: radius of the glare in metres, 0 when it cannot be seen itself.</summary>
        public F4 Light;
    }

    /// <summary>cbuffer FrontList, b3. A pressure wave running outwards.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Front
    {
        /// <summary>w: radius now.</summary>
        public F4 At;
        /// <summary>Radius at the last picture, strength 0 to 1, thickness in metres, mist behind it 0 to 1 if the air is damp.</summary>
        public F4 Wave;
        /// <summary>Unit vector out of the half space it may fill, or zero for all round. w: seed.</summary>
        public F4 Side;
    }

    /// <summary>cbuffer MarkList, b4. What a blast leaves on the sea.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Mark
    {
        /// <summary>On the surface. w: age.</summary>
        public F4 At;
        /// <summary>Radius of the outermost ring, its height in metres, radius of the foam, amount of foam 0 to 1.</summary>
        public F4 Ring;
        /// <summary>Radius and strength of the pale patch under the pressure wave, the packed shift of the game's origin, size of the blast.</summary>
        public F4 Shock;
    }

    /// <summary>Below Ember it is a parcel: Smoke goes into the grid of its cloud, Wisp is drawn as a soft sprite. The rest are sparks, drawn sharp.</summary>
    public enum Kind : uint { Smoke = 0, Wisp = 1, Ember = 8, Shard = 9, Drop = 10, Grit = 11 }

    /// <summary>
    /// How births are laid out. Ball: from a ball, into a cone or all round. Ring: flat and outwards, around Way. Trail: along
    /// the flight of fragments, 24 per fragment. Kick: on whatever the picture shows where front number Carry.W passes.
    /// </summary>
    public enum Shape : uint { Ball = 0, Ring = 1, Trail = 2, Kick = 3 }

    /// <summary>cbuffer EmitterList, b5. Parcels or sparks to be born in this picture.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Emitter
    {
        /// <summary>Relative to the cloud's Origin. w: radius of the opening or ball they start in.</summary>
        public F4 At;
        /// <summary>Unit vector. w: 1 - cosine of the widest angle to it. 0 a line, 1 a half ball, 2 all round.</summary>
        public F4 Way;
        /// <summary>Slowest and fastest in m/s, random speed on top, seconds over which the births are spread.</summary>
        public F4 Speed;
        /// <summary>Velocity of what they come out of. w: number of the front for Kick, brake in 1/s for Ball and Ring (0: the usual 2.5).</summary>
        public F4 Carry;
        /// <summary>Smallest and largest radius at birth in metres, shortest and longest life in seconds.</summary>
        public F4 Body;
        /// <summary>Heat (1 is about 2300 K, a magazine a little more; below 0 it is weight, -1 falls like water), mass of each (see DESIGN), white 0 to 1, dust 0 to 1. What is neither white nor dust is soot.</summary>
        public F4 Stuff;
        /// <summary>First slot in the ring, how many, births of the same ring listed before this emitter.</summary>
        public uint First, Count, Start; public Kind Kind;
        public uint Cloud, Stamp, Seed; public Shape Shape;
    }

    /// <summary>cbuffer HearthList, b7. Part of a fire that lasts, up to 12 m across. The first is the furthest from the eye.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Hearth
    {
        /// <summary>The middle of its feet, which moves with the craft. Noise hangs on it. w: height of the sea there, below which nothing burns.</summary>
        public F4 At;
        /// <summary>Its box in the world. w: number of its first flame, and how many it has.</summary>
        public F4 Low, High;
        /// <summary>First cell in the fuel volume. w: steps per ray.</summary>
        public F4 Place;
        /// <summary>Unit vector in which it rises, bent by wind and speed. w: m/s at the foot.</summary>
        public F4 Way;
        /// <summary>Fade 0 to 1, seed 0 to 1, soot 0 to 1, repeats of the noise per metre.</summary>
        public F4 Look;
    }

    /// <summary>cbuffer FlameList, b8. One flame of a hearth.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Flame
    {
        /// <summary>Its foot. w: height in metres.</summary>
        public F4 At;
        /// <summary>Radius, strength 0 to 1, metres by which its tip is drawn aside in x and z.</summary>
        public F4 Body;
    }

    /// <summary>StructuredBuffer Puffs, t10. A tube of smoke between two knots of a plume, A the older one. Filled by Stage, put in order by BlastGpu.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Puff
    {
        /// <summary>w: radius.</summary>
        public F4 A, B;
        /// <summary>Unit vectors along the plume at both ends, across which it is cut from its neighbours. w: light swallowed per metre.</summary>
        public F4 CutA, CutB;
        /// <summary>Where the noise hangs: metres that the source has gone against its own smoke, from a random start. w: age in seconds.</summary>
        public F4 RootA, RootB;
        /// <summary>Repeats of the noise per metre, glow at the opening, steps per ray, how fast the glow fades, per second.</summary>
        public F4 Look;
        /// <summary>w: seconds that it lasts.</summary>
        public F4 Tint;
    }

    /// <summary>Everything the render thread needs for one picture. Filled on the main thread, by Stage and the game side.</summary>
    public sealed class Picture
    {
        public FrameData Frame; public Swell Tide; public SwellShape? Shape;
        public readonly Cloud[] Clouds = new Cloud[Limits.MostClouds];
        public readonly Lamp[] Lamps = new Lamp[Limits.MostLamps];
        public readonly Front[] Fronts = new Front[Limits.MostFronts];
        public readonly Mark[] Marks = new Mark[Limits.MostMarks];
        public readonly Emitter[] Emitters = new Emitter[Limits.MostEmitters];
        public readonly Hearth[] Hearths = new Hearth[Limits.MostHearths];
        public readonly Flame[] Flames = new Flame[Limits.MostHearths * Limits.MostFlames];
        public readonly Puff[] Puffs = new Puff[Limits.MostKnots];
        public int HearthCount, FlameCount, PuffCount;
        public int CloudCount, LampCount, FrontCount, MarkCount, EmitterCount, ParcelBirths, SparkBirths;

        /// <summary>Bytes of struct Parcel and struct Spark in Common.hlsli.</summary>
        public const int ParcelBytes = 64, SparkBytes = 48;
    }
}
