using System.Collections.Generic;
using System.Reflection;
using BrilliantSkies.Core.ResourceAccess;
using BrilliantSkies.Effects;
using UnityEngine;

namespace FtdExplosionRealism.Game
{
    /// <summary>
    /// The nuclear blast does not ask the visualiser. It makes a copy of one prefab and puts it in place. While Active, that
    /// prefab is an empty object which tells us that it was made.
    /// </summary>
    internal sealed class NukeHook
    {
        private static readonly FieldInfo? Loaded = typeof(GameObjectLoader).GetField("_loaded", BindingFlags.Instance | BindingFlags.NonPublic), Cache = typeof(GameObjectLoader).GetField("_cache", BindingFlags.Instance | BindingFlags.NonPublic);
        private readonly GameObjectLoader? ours; private GameObjectLoader? before;
        /// <summary>Size of the game's nuclear blast: 500000 damage^0.3.</summary>
        public const float Size = 51.3f;
        /// <summary>Went off since it was last cleared. The game places them only after they wake, so read the place later in the frame.</summary>
        public static readonly List<Transform> Went = new List<Transform>(8);

        public NukeHook(Transform parent)
        {
            if (Loaded == null || Cache == null) { Log.Warn("the nuclear blast keeps the game's own look in this game version"); return; }
            var off = new GameObject("ftd-explosion-realism nuke"); off.SetActive(false); off.transform.SetParent(parent, false); // under an inactive parent the original stays asleep and its copies wake
            var mark = new GameObject("ftd-explosion-realism nuke mark"); mark.transform.SetParent(off.transform, false); mark.AddComponent<NukeMark>();
            ours = new GameObjectLoader("ftd-explosion-realism/nuke"); Cache.SetValue(ours, mark); Loaded.SetValue(ours, true);
        }

        public bool Active
        {
            get => before != null;
            set
            {
                if (ours == null || value == Active) return;
                if (value) { before = R_MuzzleFlashExplosion.NuclearExplosion; R_MuzzleFlashExplosion.NuclearExplosion = ours; }
                else { if (ReferenceEquals(R_MuzzleFlashExplosion.NuclearExplosion, ours)) R_MuzzleFlashExplosion.NuclearExplosion = before!; before = null; Went.Clear(); }
            }
        }

        /// <summary>The game's own picture after all, for a blast too far away for us. The same steps as in AprilFirst.Detonate.</summary>
        public void Stock(Vector3 at)
        {
            if (before == null) return; var o = before.InstantiateACopy(at, Quaternion.identity); if (o == null) return;
            Object.Destroy(o, 10f); o.transform.localScale = new Vector3(0.2f, 0.2f, 0.2f); foreach (var p in o.GetComponentsInChildren<ParticleSystem>()) { var m = p.main; m.simulationSpeed = 2f; m.loop = false; }
        }
    }

    internal sealed class NukeMark : MonoBehaviour { private void OnEnable() => NukeHook.Went.Add(transform); }
}
