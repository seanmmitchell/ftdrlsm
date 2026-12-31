using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BrilliantSkies.Ui.Consoles;
using BrilliantSkies.Ui.Consoles.Examples;
using BrilliantSkies.Ui.Consoles.Interpretters;
using BrilliantSkies.Ui.Displayer;
using UnityEngine;

namespace ExplosionRealismProbe
{
    /// <summary>Opens the game's options as a player would, works our tab, and looks at what the mod makes of it and at the file.</summary>
    public sealed partial class Probe
    {
        private static void Do(object control, string field, params object[] with) => ((Delegate)Inner(control, field)).DynamicInvoke(with);
        private static object Inner(object o, string field) { for (var t = o.GetType(); t != null; t = t.BaseType) { var f = t.GetField(field, Any); if (f != null) return f.GetValue(o); } throw new MissingFieldException(o.GetType().Name, field); }
        private void Check(bool good, string what) => Say((good ? "ok    " : "WRONG ") + what);

        private FtdOptionsMenuUi menu; private ConsoleUiScreen tab;
        private IEnumerator OpenOptions()
        {
            menu = new FtdOptionsMenuUi(new OptionsMenu()); menu.ActivateGuiToggle(GuiActivateType.Force, GuiActivateToggleType.Type); yield return Pause(1f);
            var ours = menu.Windows[0].AllScreens.Where(s => s.Name.Display == "Explosions").ToList(); Check(ours.Count == 1, $"tabs of ours among {menu.Windows[0].AllScreens.Count}: {ours.Count}"); tab = ours[0]; menu.Windows[0].Screen = tab; yield return Pause(1f);
        }
        private IInterpretter Control(string kind, int number) => tab.Segments.SelectMany(s => s.Interpretters).Where(i => i != null && i.GetType().Name.StartsWith(kind)).ElementAt(number);

        private IEnumerator Options()
        {
            var picture = gameObject.AddComponent<Interface>(); picture.Begin(Screen.width, Screen.height); var s = Pull(mod, "Settings"); string file = Path.Combine(Path.GetDirectoryName(mod.GetType().Assembly.Location), "ftd-explosion-realism.json"), before = File.ReadAllText(file);
            float Of(string name) => (float)Pull(Pull(Stage, "limits"), name); object Set(string name) => Pull(s, name);
            Boom(12f, Spot(40f)); yield return Pause(1f); Shoot("blast-as-new"); yield return OpenOptions(); picture.Save = Path.Combine(Folder, "tab.png"); yield return Pause(1f); Say($"interface drawn {picture.Drawn} times, time runs at {Time.timeScale}");

            object had = Stage; Do(Control("SubjectiveFloatClampedWithBar", 0), "fnEffect", s, 0.5f); Do(Control("SubjectiveFloatClampedWithBar", 1), "fnEffect", s, 1.5f); yield return null; yield return null;
            Check(Of("Intensity") == 0.5f && Of("Amount") == 1.5f && ReferenceEquals(had, Stage), $"sliders reach the running mod without a restart: Intensity {Of("Intensity")}, Amount {Of("Amount")}");
            Do(Control("SubjectiveFloatClampedWithBar", 0), "fnEffect", s, 99f); yield return null; yield return null; Check(Of("Intensity") == 1.5f, $"99 typed in is taken as {Of("Intensity")}"); Do(Control("SubjectiveFloatClampedWithBar", 0), "fnEffect", s, 0.5f);
            string[] names = { "Enabled", "Lights", "Pieces", "Smoke", "Fires" }; for (int i = 1; i < names.Length; i++) { bool was = (bool)Set(names[i]); Do(Control("SubjectiveToggle", i), "fnEffect", s, !was); Check((bool)Set(names[i]) != was, $"{names[i]} goes from {was} to {Set(names[i])}"); Do(Control("SubjectiveToggle", i), "fnEffect", s, was); }
            Do(Control("SubjectiveToggle", 0), "fnEffect", s, false); yield return null; yield return null; Check(Stage == null, $"switched off: {Pull(mod, "Status")}"); Do(Control("SubjectiveToggle", 0), "fnEffect", s, true); yield return Pause(0.3f); Check(Stage != null, $"and on: {Pull(mod, "Status")}");
            var quality = s.GetType().GetField("Quality", Any).FieldType; had = Stage; Do(Control("DropDown", 0), "_select", s, Enum.Parse(quality, "Low")); yield return null; yield return null; Check(!ReferenceEquals(had, Stage) && (int)Pull(Pull(Stage, "limits"), "Large") == 1 && Of("Intensity") == 0.5f, "Low is running, and the sliders still count");
            Check(File.ReadAllText(file) == before, "nothing was written yet"); picture.Save = Path.Combine(Folder, "tab-changed.png"); yield return Pause(1f);
            menu.DeactivateGui(); yield return Pause(0.5f); string after = File.ReadAllText(file); Check(after.Contains("\"Low\"") && after.Contains("\"Intensity\": 0.5") && after.Contains("\"Amount\": 1.5"), "written when the options closed: " + after.Replace("\r", "").Replace("\n", " "));

            Do(Control("DropDown", 0), "_select", s, Enum.Parse(quality, "High")); yield return Pause(0.5f); NextSpot(); Boom(12f, Spot(40f)); yield return Pause(1f); Shoot("blast-at-half"); Stats("a blast at half");
            yield return OpenOptions(); Do(Control("Button", 0), "_fnEffect"); yield return null; yield return null; Check(Of("Intensity") == 1f && Of("Amount") == 1f && Set("Quality").ToString() == "High", "back to the defaults"); menu.DeactivateGui(); yield return Pause(0.5f); Check(File.ReadAllText(file).Contains("\"Intensity\": 1.0"), "and written");
            Say($"mod: {Pull(mod, "Status")}");
        }

        /// <summary>Catches the interface of the game in a texture. The highest depth is drawn first.</summary>
        private sealed class Interface : MonoBehaviour
        {
            internal string Save; internal int Drawn; private RenderTexture into, old; private Last last;
            internal void Begin(int w, int h) { into = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32); into.Create(); last = gameObject.AddComponent<Last>(); last.Of = this; }
            private void OnGUI() { GUI.depth = 10000; if (Event.current.type != EventType.Repaint) return; Drawn++; old = RenderTexture.active; RenderTexture.active = into; GL.Clear(true, true, new Color(0.25f, 0.35f, 0.45f)); }
            private sealed class Last : MonoBehaviour
            {
                internal Interface Of;
                private void OnGUI()
                {
                    GUI.depth = -10000; if (Event.current.type != EventType.Repaint) return;
                    if (Of.Save != null) { var t = new Texture2D(Of.into.width, Of.into.height, TextureFormat.RGB24, false); t.ReadPixels(new Rect(0, 0, t.width, t.height), 0, 0); t.Apply(); File.WriteAllBytes(Of.Save, t.EncodeToPNG()); Destroy(t); Of.Save = null; }
                    RenderTexture.active = Of.old;
                }
            }
        }
    }
}
