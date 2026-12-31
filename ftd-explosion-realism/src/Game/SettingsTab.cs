using System;
using System.Collections.Generic;
using System.Linq;
using BrilliantSkies.Ui.Consoles;
using BrilliantSkies.Ui.Consoles.Examples;
using BrilliantSkies.Ui.Consoles.Getters;
using BrilliantSkies.Ui.Consoles.Interpretters.Simple;
using BrilliantSkies.Ui.Consoles.Interpretters.Subjective;
using BrilliantSkies.Ui.Consoles.Interpretters.Subjective.Choices;
using BrilliantSkies.Ui.Consoles.Interpretters.Subjective.Numbers;
using BrilliantSkies.Ui.Consoles.Segments;
using BrilliantSkies.Ui.Layouts.DropDowns;
using BrilliantSkies.Ui.Tips;
using FtdExplosionRealism.Core;

namespace FtdExplosionRealism.Game
{
    /// <summary>
    /// The mod's own tab in the game's options. The Director reads the settings every frame, so all of it shows at once.
    /// The file is written when the options close, not at every step of a slider.
    /// </summary>
    internal sealed class SettingsTab : SuperScreen<Settings>
    {
        private readonly Director director; private bool changed;

        private SettingsTab(ConsoleWindow window, Director director) : base(window, director.Settings)
        {
            this.director = director; Name = new Content("Explosions", new ToolTip("Size, quality and parts of ftd-explosion-realism.", 200f));
        }

        /// <summary>The game asks everyone in this list for a tab whenever its options open. Gives back what takes ours out again. Kept apart, so that a game without the list only costs the tab.</summary>
        internal static Action Offer(Director director)
        {
            Func<ConsoleWindow, ConsoleUiScreen> make = w => new SettingsTab(w, director); FtdOptionsMenuUi.ExtraScreens.Add(make); return () => FtdOptionsMenuUi.ExtraScreens.Remove(make);
        }

        public override void Build()
        {
            CreateHeader("ftd-explosion-realism");
            var top = CreateStandardSegment(); top.SpaceBelow = 10f;
            top.AddInterpretter(SubjectiveDisplay<Settings>.Quick(_focus, M.m<Settings>((Func<Settings, string>)(s => $"Changes show at once. Now: {(s.Enabled ? director.Status : "off")}."))));
            Switch(top, "Realistic explosions", "Off: every explosion is the game's own.", (s, on) => s.Enabled = on, s => s.Enabled);

            CreateHeader("How much");
            var much = CreateStandardSegment(); much.SpaceBelow = 10f;
            Slider(much, "Intensity: {0}", "How large explosions are shown. Below 1 they also give less light. Damage stays the same.", Settings.LeastIntensity, Settings.MostIntensity, (s, x) => s.Intensity = x, s => s.Intensity);
            Slider(much, "Amount of fire, smoke and sparks: {0}", "How many bits of fire, smoke and spark an explosion is made of. Its size stays the same. Less is faster.", Settings.LeastAmount, Settings.MostAmount, (s, x) => s.Amount = x, s => s.Amount);
            much.AddInterpretter(StringDisplay.Quick("Quality", "How fine explosions are, and what they cost the graphics card. A change clears what is burning in the air right now."));
            var menu = new DropDownMenuAlt<Quality>(); menu.SetItems(((Quality[])Enum.GetValues(typeof(Quality))).Select(q => new DropDownMenuAltItem<Quality> { Name = q.ToString(), ObjectForAction = q, ToolTip = "" }).ToArray());
            much.AddInterpretter(new DropDown<Settings, Quality>(_focus, menu, (s, q) => s.Quality == q, (s, q) => { if (s.Quality == q) return; s.Quality = q; changed = true; }));

            CreateHeader("Parts");
            var parts = CreateStandardSegment(); parts.SpaceBelow = 10f;
            Switch(parts, "Flashes light hulls and land", "Off: explosions light only their own smoke.", (s, on) => s.Lights = on, s => s.Lights);
            Switch(parts, "Blocks break into pieces", "Off: the game's own single piece.", (s, on) => s.Pieces = on, s => s.Pieces);
            Switch(parts, "Solid smoke from missiles, jets and engines", "Off: the game's own flat smoke.", (s, on) => s.Smoke = on, s => s.Smoke);
            Switch(parts, "Realistic fires on craft", "Off: the game's own flames.", (s, on) => s.Fires = on, s => s.Fires);

            var end = CreateStandardSegment();
            end.AddInterpretter(Button.Quick("Back to the defaults", new ToolTip("Sets everything on this tab as it was when the mod was new.", 200f), () => { _focus.Reset(); changed = true; }));
            end.AddInterpretter(StringDisplay.Quick($"Ctrl+{_focus.Key}: on or off. Ctrl+Shift+{_focus.Key}: next quality. Shift+{_focus.Key}: what it costs."));
        }

        public override void OnDeactivateGui() { base.OnDeactivateGui(); if (!changed) return; changed = false; _focus.Save(); }

        private void Switch(ScreenSegmentStandard to, string name, string tip, Action<Settings, bool> set, Func<Settings, bool> get) =>
            to.AddInterpretter(SubjectiveToggle<Settings>.Quick(_focus, name, new ToolTip(tip, 200f), (s, on) => { set(s, on); changed = true; }, get));

        private void Slider(ScreenSegmentStandard to, string name, string tip, float least, float most, Action<Settings, float> set, Func<Settings, float> get) =>
            to.AddInterpretter(SubjectiveFloatClampedWithBar<Settings>.Quick(_focus, least, most, 0.05f, M.m<Settings>(get), name, (s, x) => { set(s, x); s.Tidy(); changed = true; }, new ToolTip(tip, 200f)));
    }
}
