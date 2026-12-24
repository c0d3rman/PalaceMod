using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using PalaceMod.Builder.Level;
using PalaceMod.Builder.Model;
using PalaceMod.Builder.Model.Logic;
using PalaceMod.Economy;
using UnityEngine;

/*
    The pack's own buildings (slot templates) in the Level Studio: they stand in StudioScene's natives as
    "template:<id>", so placing, moving, copying, costs and requirements work as for any slot kind. A paired building is
    placed as two linked halves, and its halves are copied and deleted together.
*/
namespace PalaceMod.Builder.Studio.Buildings
{
    internal static class BuildingSlots
    {
        public const string Prefix = "template:";

        private static readonly Dictionary<string, string> built = new(StringComparer.Ordinal);
        private static readonly JsonSerializerSettings Json = new() { NullValueHandling = NullValueHandling.Ignore };

        private static DesignPack Pack => Studio.Draft?.Pack;

        /// <summary>Brings the natives in line with the pack's buildings: new and changed ones get a new entry (which
        /// remakes the stand-ins placed from it), deleted ones go.</summary>
        public static void Refresh(Dictionary<string, NativeSlot> natives, Transform looks)
        {
            var defs = (Pack?.SlotTemplates ?? []).Where(t => t?.Id != null).GroupBy(t => t.Id).ToDictionary(g => Prefix + g.Key, g => g.First());
            foreach (var name in natives.Values.Where(n => n.Template != null && !defs.ContainsKey(n.Name)).Select(n => n.Name).ToList()) Drop(natives, name);
            foreach (var kv in defs)
            {
                var t = kv.Value;
                string key = JsonConvert.SerializeObject(t, Json) + string.Join("|", (t.Parts ?? []).Select(p => JsonConvert.SerializeObject(Pack.FindEntity(p?.Entity)?.Visual, Json)));
                if (natives.ContainsKey(kv.Key) && built.TryGetValue(kv.Key, out var was) && was == key) continue;
                Drop(natives, kv.Key);
                var kept = looks.Find("look " + kv.Key);
                if (kept != null) UnityEngine.Object.DestroyImmediate(kept.gameObject);
                // What stands there before it's built, else the finished building.
                var look = BuildingLook.Build(t, Pack, t.Empty?.Visual != null ? 0 : 1, [], marks: false, out string note);
                if (note != null) Log.For<BuilderManager>().Warn($"Building {t.Id}: {note}");
                LayoutScene.Strip(look);
                look.name = "look " + kv.Key;
                look.transform.SetParent(looks, false);
                natives[kv.Key] = new NativeSlot
                {
                    Name = kv.Key, Template = t.Id, Type = string.IsNullOrWhiteSpace(t.Name) ? t.Id : t.Name, Rot = Quaternion.identity, CanBase = true, CanMove = true, Standard = true,
                    Costs = (t.Levels ?? []).Where(l => l != null).Take(SlotTemplates.MaxLevels).Select(l => l.Cost ?? 0).ToList(), Look = look,
                };
                built[kv.Key] = key;
            }
        }

        private static void Drop(Dictionary<string, NativeSlot> natives, string name)
        {
            if (natives.TryGetValue(name, out var n) && n.Look != null) UnityEngine.Object.DestroyImmediate(n.Look);
            natives.Remove(name);
            built.Remove(name);
        }

        // ---- Placing ----------------------------------------------------------------------------------------------------

        public static StudioPlaceable Kind(string id)
        {
            var n = StudioScene.Native(Prefix + id);
            if (n?.Look == null) return null;
            return new StudioPlaceable
            {
                Id = "slot:" + n.Name,
                Name = n.Type,
                Icon = Icon(id, n.Type),
                MakeGhost = parent => UnityEngine.Object.Instantiate(n.Look, parent),
                Place = (pos, yaw) => Place(id, pos, yaw),
            };
        }

        public static void Arm(string id)
        {
            if (Kind(id) is not { } p) return;
            StudioShell.Arm(p, 180f);
        }

        /// <summary>Places a building (both halves of a pair) as one undo step; returns the first one's key.</summary>
        public static string Place(string id, Vector3 pos, float yaw)
        {
            if (Pack?.FindSlotTemplate(id) is not { } t) return null;
            var keys = new List<string>();
            Studio.Edit($"Add {t.Name ?? t.Id}", lv =>
            {
                keys.Clear();
                lv.BuildSlots ??= new BuildSlotOverlay();
                lv.BuildSlots.Add ??= [];
                string Add(Vector3 at, float turn, string pair)
                {
                    string slot = StudioEdits.UniqueId("slot", lv);
                    lv.BuildSlots.Add.Add(new BuildSlotAdd
                    {
                        Id = slot, Template = id, Pair = pair, Pos = LayoutScene.FromVector(at), RotY = LayoutScene.Round(Mathf.Repeat(turn, 360f)), Requires = LevelRequirements.CastleLevel(1),
                    });
                    Studio.RunPlaceHooks(lv, "add:" + slot);
                    keys.Add("add:" + slot);
                    return slot;
                }
                string first = Add(pos, yaw, null);
                if (t.Pair == null) return;
                var o = t.Pair.Offset is { Length: 3 } off ? new Vector3(off[0], off[1], off[2]) : new Vector3(14f, 0f, 0f);
                Add(StudioScene.Ground(pos + Quaternion.Euler(0f, yaw, 0f) * o), yaw + (t.Pair.RotY ?? 0f), first);
            });
            foreach (var k in keys) Studio.RaiseItemPlaced(k);
            return keys.FirstOrDefault();
        }

        /// <summary>Adds the other halves of the paired buildings in a list.</summary>
        public static void WithPartners(List<StudioItem> items)
        {
            var lv = Studio.Level;
            foreach (var i in items.Where(i => i.Kind == StudioItemKind.Added).ToList())
                if (SlotTemplates.Partner(lv, lv?.BuildSlots?.Add?.Find(a => a?.Id == i.Id)) is { } other && StudioScene.Find("add:" + other.Id) is { } half && !items.Contains(half)) items.Add(half);
        }

        // ---- Palette and inspector ------------------------------------------------------------------------------------------

        private static Sprite Icon(string id, string type) =>
            Entities.EntityStudio.PortraitFor(Pack?.Id, Entities.EntityStudio.BuildingKey(id)) ?? PlannerIcons.Kind(type) ?? ModStyle.AssetSprite("studio_place.png");

        public static void Palette(ModPage page)
        {
            StudioDock.SmallHeader(page, "Your buildings");
            string armed = StudioShell.Tool == StudioShell.Place ? StudioShell.Place.Armed?.Id : null;
            foreach (var n in StudioScene.Natives.Where(n => n.Template != null).OrderBy(n => n.Type, StringComparer.OrdinalIgnoreCase))
            {
                string id = n.Template;
                int onMap = Studio.Level?.BuildSlots?.Add?.Count(a => a?.Template == id) ?? 0;
                var row = page.Row($"{ModFields.TMPEscape(n.Type)}  <size=75%><color=#{ModStyle.Hex(ModStyle.Dim)}>{StudioPalette.CostChain(n.Costs)}</color></size>", $"×{onMap}",
                    () => Pack?.FindSlotTemplate(id) is { } t ? $"Place it{(t.Pair != null ? ": both halves" : "")}. {t.Description}\n{BuildingPanels.Summary(t)}. Select a placed one to edit the building." : "", () => Arm(id), Icon(id, n.Type));
                StudioDock.Compact(row, armed == "slot:" + n.Name, 60f, page.Size.x);
            }
            Logic.LogicFields.Buttons(page,
                ("+ New building", () => BuildingStudio.OpenFromLevel(null), "A building of your own: rubble to clear, a trap, a pair of tunnels, a workshop, or anything else with its own levels, prices, looks and rules."),
                ("Edit", StudioScene.Natives.Any(n => n.Template != null) ? () => BuildingStudio.OpenFromLevel(Selected() ?? StudioScene.Natives.First(n => n.Template != null).Template) : null, "Opens the building editor on the selected building, else the first."));
            StudioDock.SmallHeader(page, "The game's");
        }

        /// <summary>The building the selection is placed from, or null.</summary>
        private static string Selected() => Studio.Selection.Select(k => StudioScene.NativeFor(StudioScene.Find(k))?.Template).FirstOrDefault(x => x != null);

        /// <summary>The inspector's rows for a placed building of one's own.</summary>
        public static void Inspector(ModPage page, IReadOnlyList<StudioItem> items)
        {
            var ids = items.Select(i => StudioScene.NativeFor(i)?.Template).Distinct().ToList();
            if (ids.Count != 1 || ids[0] is not { } id) return;
            page.Button("Edit this building", () => BuildingStudio.OpenFromLevel(id), "Its levels, looks, parts and rules, for every one placed from it.");
            if (items.Count != 1) return;
            var lv = Studio.Level;
            if (SlotTemplates.Partner(lv, lv?.BuildSlots?.Add?.Find(a => a?.Id == items[0].Id)) is { } other)
                page.Row("Other half", ModFields.TMPEscape(StudioScene.Find("add:" + other.Id)?.Name ?? other.Id), "Selects it. The two are bought and undone as one; deleting or copying one takes both.", () => StudioSelection.Select(["add:" + other.Id], SelectOp.Replace));
        }

        /// <summary>The gold each level of a placed building of one's own adds (its first choice's where it has one; the
        /// other half of a pair adds none), or null for any other slot.</summary>
        public static IReadOnlyList<int> Income(StudioItem item)
        {
            if (StudioScene.NativeFor(item)?.Template is not { } id || Pack?.FindSlotTemplate(id) is not { } t) return null;
            if (Studio.Level?.BuildSlots?.Add?.Find(a => a?.Id == item.Id)?.Pair != null) return [];
            return SlotTemplates.Purchases(t).Select(l => SlotTemplates.Income(l, 0).TryGetValue("gold", out int g) ? g : 0).ToList();
        }

        public static IEnumerable<(string label, Action run)> ContextItems(IReadOnlyList<string> keys)
        {
            var ids = keys.Select(k => StudioScene.NativeFor(StudioScene.Find(k))?.Template).Distinct().ToList();
            if (ids.Count == 1 && ids[0] is { } id) yield return ("Edit building…", () => BuildingStudio.OpenFromLevel(id));
        }
    }
}
