using System;
using System.Collections.Generic;
using BrilliantSkies.Core.Collections.Arrays;
using FtdExplosionRealism.Core;

namespace FtdExplosionRealism.Game
{
    /// <summary>
    /// The block grid of one craft or turret, for vents, pieces and fires. The game writes the grid on the main thread without a lock. So it is
    /// read there, or by the threads of a Crew while the main thread waits for them. Objects are reused from hull to hull.
    /// </summary>
    internal sealed class HullGrid : IHull
    {
        private AllConstruct? of; private BlockStorageDictionary3D<Block>? blocks; private int x0, y0, z0, x1 = -1, y1 = -1, z1 = -1;
        public AllConstruct? Of => of;
        public void Use(AllConstruct? construct)
        {
            of = construct; blocks = null; x0 = y0 = z0 = 0; x1 = y1 = z1 = -1; if (construct == null) return;
            var all = construct.AllBasicsRestricted; var low = all.GetMin(); var high = all.GetMax(); blocks = all.ElementStorage; x0 = low.x; y0 = low.y; z0 = low.z; x1 = high.x; y1 = high.y; z1 = high.z;
        }

        public void Bounds(out int x0, out int y0, out int z0, out int x1, out int y1, out int z1) { x0 = this.x0; y0 = this.y0; z0 = this.z0; x1 = this.x1; y1 = this.y1; z1 = this.z1; }

        /// <summary>The block in a cell, whole or killed, or null.</summary>
        public Block? At(int x, int y, int z) => blocks != null && blocks.TryRead(x, y, z, out var b) ? b : null;

        public byte Cell(int x, int y, int z) { var b = At(x, y, z); return b is null ? Cells.Air : b.IsAlive ? Cells.Whole : Cells.Broken; }

        public void Column(int x, int y, int z0, int z1, byte[] cell, byte[] matter, int at)
        {
            if (blocks == null || !blocks.TryReadTwoLayers(x, y, out var column)) return;
            Block? last = null; byte state = 0, stuff = 0; // a beam fills several cells in a row
            for (int z = z0; z <= z1; z++, at++)
            {
                if (!column.TryRead(z, out var b) || b is null) continue;
                if (!ReferenceEquals(b, last)) { last = b; state = b.IsAlive ? Cells.Whole : Cells.Broken; stuff = (byte)MatterOf(b); }
                cell[at] = state; matter[at] = stuff;
            }
        }

        /// <summary>Square of the distance in cells to the nearest block, whole or killed, at most 3 cells away in each direction.</summary>
        public int Near(int x, int y, int z, int reach)
        {
            if (!(At(x, y, z) is null)) return 0;
            int best = int.MaxValue; if (blocks == null) return best;
            for (int a = -reach; a <= reach; a++) for (int b = -reach; b <= reach; b++)
            {
                if (a * a + b * b >= best || !blocks.TryReadTwoLayers(x + a, y + b, out var column)) continue;
                for (int c = -reach; c <= reach; c++) { int d = a * a + b * b + c * c; if (d < best && column.TryRead(z + c, out var o) && !(o is null)) best = d; }
            }
            return best;
        }

        // ---- what blocks are made of ----

        private static readonly Dictionary<int, Matter> known = new Dictionary<int, Matter>(); // by the game's number for a material, which differs from run to run
        private static readonly Dictionary<Guid, Matter> stock = new Dictionary<Guid, Matter>
        {
            [new Guid("db8a891d-1ab0-4665-b643-0ab458289332")] = Matter.Metal, // metal
            [new Guid("323d0ea2-0a02-4ad9-84fb-6e03dc624d76")] = Matter.Metal, // heavy armour
            [new Guid("7e9a5541-27f7-432a-9a26-4e8320758b64")] = Matter.Metal, // lead
            [new Guid("1964fbbf-bdc4-419f-b6cf-a9788086e8d6")] = Matter.Alloy,
            [new Guid("76ce8df4-c475-4311-9701-947f1d5e88ae")] = Matter.Wood,
            [new Guid("9c6bda10-e97b-4696-b7e5-d58f56a22db4")] = Matter.Wood,  // cedar
            [new Guid("6bd9140f-e306-47bc-8191-d38f05f48309")] = Matter.Stone,
            [new Guid("4a0c9f04-3d3c-452e-baf8-874e93748fdc")] = Matter.Glass,
            [new Guid("90732896-593f-4491-afb6-9a6a9050e666")] = Matter.Glass,
            [new Guid("deea79e0-aaea-4c42-8743-31c1164b9534")] = Matter.Rubber,
            [new Guid("f0332c1e-0dd2-432a-85dc-ea3ef4ef82dc")] = Matter.Rubber
        };

        public static Matter MatterOf(Block b)
        {
            var id = b.item?.MaterialReference?.Reference; if (id is null) return Matter.Metal;
            if (known.TryGetValue(id.RuntimeId, out var m)) return m;
            if (!stock.TryGetValue(id.Guid, out m)) m = b.item!.ArmourClass < 15f ? Matter.Alloy : Matter.Metal; // machinery, and blocks of other mods
            known.Add(id.RuntimeId, m); return m;
        }

        // ---- what blocks burn with ----

        private static readonly Dictionary<Type, Cause> burns = new Dictionary<Type, Cause>();

        /// <summary>Magazine or Fuel for a block that stores either, else Shell. By the name of its class, because the game has no common sign for them.</summary>
        public static Cause CauseOf(Block b)
        {
            var type = b.GetType(); if (burns.TryGetValue(type, out var c)) return c;
            string n = type.Name; bool Has(string s) => n.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0;
            c = Has("Ammo") || Has("ShellRack") || Has("Magazine") ? Cause.Magazine : Has("Fuel") || Has("Refinery") ? Cause.Fuel : Cause.Shell;
            burns.Add(type, c); return c;
        }
    }
}
