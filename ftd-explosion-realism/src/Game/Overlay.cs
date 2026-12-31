using UnityEngine;

namespace FtdExplosionRealism.Game
{
    /// <summary>Separate component, because an OnGUI method costs time every frame even when it draws nothing. Below ftd-water-realism's box.</summary>
    internal sealed class Overlay : MonoBehaviour
    {
        internal Director Director = null!;
        private float until; private bool flashing;

        internal void Flash() { until = Time.unscaledTime + 3f; if (!enabled) { flashing = true; enabled = true; } }
        private void Update() { if (flashing && Time.unscaledTime > until) { flashing = false; enabled = false; } }
        private void OnDisable() => flashing = false;

        private void OnGUI()
        {
            var d = Director; var s = d.Settings; string text = $"ftd-explosion-realism {(s.Enabled ? "on" : "off")} | {s.Quality} | {d.Status}";
            if (!flashing) text += $"\nmain {d.MainMs:F2} ms   render thread {d.RenderMs:F2} ms   GPU {d.GpuMs:F2} ms\nblasts {d.Stage?.Blasts ?? 0}   clouds {d.Stage?.CloudsInUse ?? 0}   refused {d.Stage?.Dropped ?? 0}   crowd {d.Stage?.Crowding ?? 1f:F2}   vents found {d.Blasts.VentsFound}\nsmoke from {d.Smoke.Count} places   plumes {d.Stage?.PlumesKnown ?? 0}   knots {d.Stage?.KnotsUsed ?? 0}\npieces {d.Pieces.Status}: {d.Pieces.Count}   refused {d.Pieces.Refused}   draws {d.Pieces.Draws}   {d.Pieces.Ms:F2} ms\nburning craft {d.Fires.Craft}   blocks {d.Fires.Cells}   fires {d.Stage?.FiresShown ?? 0} of {d.Stage?.FiresKnown ?? 0}\nCtrl+{s.Key} on/off   Ctrl+Shift+{s.Key} quality   Shift+{s.Key} hide";
            GUI.Box(new Rect(12, 84, 470, flashing ? 26 : 128), text);
        }
    }
}
