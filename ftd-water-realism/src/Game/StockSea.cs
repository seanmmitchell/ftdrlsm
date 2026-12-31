using System.Collections.Generic;
using System.Reflection;
using BrilliantSkies.Environments.Oceans.Hydrofoam;
using BrilliantSkies.Environments.Oceans.Hydrofoam.Cams;
using BrilliantSkies.Environments.Oceans.Hydrofoam.Drawing;
using BrilliantSkies.Environments.Oceans.Hydrofoam.Meshes;
using UnityEngine;

namespace FtdWaterRealism.Game
{
    /// <summary>
    /// Stops the game drawing its own sea surface while ours is shown, along with the extra cameras that only
    /// feed it. Its wave state keeps running untouched, since buoyancy and multiplayer depend on it.
    /// </summary>
    internal sealed class StockSea
    {
        private const BindingFlags Inner = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly FieldInfo? Meshes = typeof(HydroformComponent).GetField("_meshes", Inner), Reflect = typeof(HydroformComponent).GetField("_reflectCam", Inner),
            Height = typeof(HydroformComponent).GetField("_heightCam", Inner), Drawer = typeof(HydroformComponent).GetField("_drawer", Inner),
            List = typeof(MeshCreator).GetField("<mMeshList>k__BackingField", Inner), Brim = typeof(MeshCreator).GetField("<mBrimMesh>k__BackingField", Inner), Sky = typeof(Draw).GetField("_currentCubemap", Inner);

        private sealed class NoCamera : IReflectCam, IHeightCam
        {
            public bool IsOneOfYours(Camera cam) => false;
            public void UpdateReflection(float plane, float height, float amplitude, bool enable) { }
            public Camera GetCamera() => null!;
            public void UpdateHeightCam(float height, bool enable) { }
        }

        private readonly NoCamera none = new NoCamera();
        private HydroformComponent? hidden;
        private MeshCreator? creator;
        private List<Mesh> empty = new List<Mesh>();
        private object? list, reflect, height; private Mesh? brim;

        public bool Hidden => hidden != null;
        public static bool Possible => Meshes != null && Reflect != null && Height != null && List != null && Brim != null;

        public void Hide(HydroformComponent sea)
        {
            if (!ReferenceEquals(sea, hidden)) { Show(); hidden = sea; creator = (MeshCreator)Meshes!.GetValue(sea); reflect = Reflect!.GetValue(sea); height = Height!.GetValue(sea); Reflect.SetValue(sea, none); Height.SetValue(sea, none); }
            var current = List!.GetValue(creator);
            if (!ReferenceEquals(current, empty)) { list = current; List.SetValue(creator, empty); }
            else if (empty.Count > 0) { list = empty; empty = new List<Mesh>(); List.SetValue(creator, empty); } // the game rebuilt its mesh into our list
            // A second, flat sea that reaches to the horizon, drawn while the camera is above the waves. It would lie in every ship without air pumps.
            if (Brim!.GetValue(creator) is Mesh flat && flat != null) { brim = flat; Brim.SetValue(creator, null); }
        }

        public void Show()
        {
            if (hidden == null) return;
            if (list != null) List!.SetValue(creator, list);
            if (brim != null) Brim!.SetValue(creator, brim);
            Reflect!.SetValue(hidden, reflect); Height!.SetValue(hidden, height);
            hidden = null; creator = null; list = reflect = height = null; brim = null;
        }

        public static Cubemap? SkyOf(HydroformComponent sea) => Drawer?.GetValue(sea) is { } d ? Sky?.GetValue(d) as Cubemap : null;
    }
}
