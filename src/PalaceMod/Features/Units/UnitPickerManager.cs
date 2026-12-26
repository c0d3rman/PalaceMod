using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

/*
    Click one of your units' tiles in the pause menu to command just those units: the menu closes and they follow the
    king. Whoever was following him and isn't on the tile is set down where he stands, which is what the game's own
    "select all melee" keys do on the way to a new selection. Shift-click marks a tile (the gem) and leaves the menu open,
    so several can be combined; closing the menu in any way then adds the marked units to those already following.

    Nothing is selected while the menu is open. CommandUnits ignores input while paused, so a command key (or a mouse
    button bound to one) still down when time starts again would read as a fresh press and place the units right away;
    the menu therefore closes once those are up.
*/
namespace PalaceMod
{
    public class UnitPickerManager : BaseManager
    {
        public override string FeatureSection => "Unit picker";
        public override string FeatureDescription =>
            "Click one of your units in the pause menu to command all units on that tile. Shift-click to combine several tiles, then close the menu.";

        private const string MarkName = "PalaceMod Picked";
        private const string Hint = "<i>Click to command them. Shift-click to add them to others.</i>";
        private const string NoticeKey = "unit-picker";

        // The game actions that select or place units, or act on a building, the moment play resumes.
        private static readonly string[] PlayActions = ["Command Units", "Command Units Toggle", "Smart Command Units", "Interact"];

        private static readonly AccessTools.FieldRef<CommandUnits, bool> toggledOn = AccessTools.FieldRefAccess<CommandUnits, bool>("commandUnitsToggledOn");

        private readonly HashSet<TaggedObject> picked = [];
        private bool adding;    // Shift was used: keep the units already following
        private bool closing;   // a plain click: close the menu as soon as no command key is down
        private int clickFrame;

        public override void Awake(Plugin plugin)
        {
            base.Awake(plugin);
            DevCommands.Register("unitpick", "unitpick [list | <tile> [add]]   the pause menu's unit tiles, or click one (add = with Shift); who's following", RunDevCommand);
        }

        protected override void OnFeatureDisabled()
        {
            Clear();
            foreach (var tile in Tiles()) ShowMark(tile);
        }

        private void Clear()
        {
            picked.Clear();
            adding = closing = false;
        }

        public override void Update()
        {
            if (picked.Count == 0) return;
            if (!InMatch)
            {
                Clear();
                return;
            }
            var frames = UIFrameManager.instance;
            if (frames.ActiveFrame != null && !closing) return;
            if (Time.frameCount <= clickFrame || PlayActions.Any(a => Plugin.Input?.GetButton(a) == true)) return;
            if (frames.ActiveFrame != null) frames.CloseAllFrames();
            Command();
        }

        private static bool InMatch =>
            UIFrameManager.instance != null && CommandUnits.instance != null && PlayerMovement.instance != null &&
            LocalGamestate.Instance != null && LocalGamestate.Instance.CurrentState == LocalGamestate.State.InMatch &&
            !SceneTransitionManager.instance.SceneTransitionIsRunning;

        // ---- Clicks -----------------------------------------------------------------------------------------------

        private void Click(TFUIPlayerUnit tile, bool add)
        {
            if (!InMatch || closing) return;
            if (!TeleporterManager.KingAlive(PlayerMovement.instance))
            {
                Notify.Show("Not while the king is down.", NotifyKind.Warning, key: NoticeKey);
                return;
            }
            var units = UnitsOn(tile);
            if (add && IsPicked(units))
            {
                picked.ExceptWith(units);
                if (picked.Count == 0) adding = false;
                ShowMark(tile);
                return;
            }
            if (!units.Any(Alive))
            {
                Notify.Show("None of them are standing right now.", NotifyKind.Warning, key: NoticeKey);
                return;
            }
            picked.UnionWith(units);
            adding |= add;
            closing = !add;
            clickFrame = Time.frameCount;
            ShowMark(tile);
        }

        private static bool Alive(TaggedObject unit) => unit != null && unit.Hp != null && unit.Hp.Alive;

        private bool IsPicked(List<TaggedObject> units) => units.Count > 0 && units.All(picked.Contains);

        /// <summary>The units a tile stands for: the upgrade marks' own split, else the game's grouping by icon and name.</summary>
        private static List<TaggedObject> UnitsOn(TFUIPlayerUnit tile)
        {
            var units = UpgradesViewManager.UnitsBehind(tile.Data);
            if (units != null) return units.Where(u => u != null).ToList();
            var all = new List<TaggedObject>();
            TagManager.instance.FindAllTaggedObjectsWithTags(all, [TagManager.ETag.PlayerUnit], []);
            return all.Where(u => u.GetComponent<ScreenMarkerIcon>() is { } marker && marker != null &&
                marker.sprite == tile.Data.unitIcon && marker.UnitName == tile.Data.unitName).ToList();
        }

        // ---- Commanding -------------------------------------------------------------------------------------------

        private void Command()
        {
            var units = picked.Where(Alive).ToList();
            bool keep = adding;
            Clear();
            var command = CommandUnits.instance;
            if (units.Count == 0 || !TeleporterManager.KingAlive(PlayerMovement.instance)) return;

            var following = command.PlayerUnitsCommanding;
            if (!keep && following.Any(f => f != null && !units.Contains(f.GetComponent<TaggedObject>())))
            {
                command.commanding = true; // it only places units while this is set
                command.PlaceCommandedUnitsAndCalculateTargetPositions(_smartCommand: false);
            }
            toggledOn(command) = false; // a toggled-on command mode would go on collecting units around the king
            foreach (var unit in units) command.OnUnitAdd(unit, _smartCommand: false);
            command.commanding = following.Count > 0;
            Log.Info($"Commanding {units.Count} picked unit(s), {following.Count} following");
            if (following.Count == 0) Notify.Show("Units can't be commanded here.", NotifyKind.Warning, key: NoticeKey);
        }

        // ---- Tiles ------------------------------------------------------------------------------------------------

        private static IEnumerable<TFUIPlayerUnit> Tiles()
        {
            var pause = GameWidgets.PauseHelper;
            return pause == null ? [] : pause.unitsPreview.GetComponentsInChildren<TFUIPlayerUnit>(true);
        }

        private void ShowMark(TFUIPlayerUnit tile)
        {
            if (tile.IconImg == null) return;
            var parent = tile.IconImg.transform.parent;
            var mark = parent.Find(MarkName);
            bool show = picked.Count > 0 && IsPicked(UnitsOn(tile));
            if (mark == null && show)
            {
                var rect = ModStyle.AddEmblem(parent, 16f);
                rect.name = MarkName;
                rect.anchorMin = rect.anchorMax = new Vector2(0f, 1f);
                rect.anchoredPosition = new Vector2(5f, -5f);
            }
            else if (mark != null) mark.gameObject.SetActive(show);
        }

        [HarmonyPatch(typeof(TFUIPlayerUnit), nameof(TFUIPlayerUnit.SetDataSimple))]
        private static class TFUIPlayerUnit_SetDataSimple
        {
            private static void Postfix(TFUIPlayerUnit __instance, UnitInfo e)
            {
                var self = Feature<UnitPickerManager>.Instance;
                if (self == null || e == null) return;
                if (e.unitDescription?.EndsWith(Hint, StringComparison.Ordinal) != true)
                    e.unitDescription = string.IsNullOrEmpty(e.unitDescription) ? Hint : e.unitDescription + "\n\n" + Hint;
                __instance.onApply.AddListener(() =>
                {
                    if (Feature<UnitPickerManager>.On) self.Click(__instance, ModNumber.ShiftHeld);
                });
                self.ShowMark(__instance); // the menu rebuilds its tiles when it's opened again from a submenu
            }
        }

        // ---- Dev command ------------------------------------------------------------------------------------------

        private string RunDevCommand(string[] args)
        {
            if (!InMatch) throw new InvalidOperationException("not in a level");
            var tiles = Tiles().ToList();
            if (args.Length > 0 && args[0] != "list")
            {
                if (!IsEnabled) throw new InvalidOperationException("Unit picker is disabled");
                if (UIFrameManager.instance.ActiveFrame != GameWidgets.PauseFrame) throw new InvalidOperationException("the pause menu isn't open");
                Click(tiles[int.Parse(args[0])], args.Length > 1 && args[1] == "add");
            }
            static string Count(IEnumerable<string> names) => string.Join(", ", names.GroupBy(n => n).Select(g => $"{g.Key} x{g.Count()}").DefaultIfEmpty("nobody"));
            var lines = tiles.Select((t, i) => $"{i}: {t.Data.unitName} x{t.Data.unitCount}, {UnitsOn(t).Count(Alive)} alive{(IsPicked(UnitsOn(t)) ? ", picked" : "")} [{t.name}]").ToList();
            lines.Add($"following (commanding {CommandUnits.instance.commanding}): {Count(CommandUnits.instance.PlayerUnitsCommanding.Where(u => u != null).Select(u => u.name))}");
            return string.Join("\n", lines);
        }
    }
}
