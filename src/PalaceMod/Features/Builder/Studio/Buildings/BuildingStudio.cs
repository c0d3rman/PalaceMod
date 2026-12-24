using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using PalaceMod.Builder.Editor;
using PalaceMod.Builder.Library;
using PalaceMod.Builder.Model;
using PalaceMod.Builder.Model.Logic;
using PalaceMod.Builder.Studio.Enemies;
using PalaceMod.Builder.Studio.Entities;
using PalaceMod.Builder.Studio.Logic;
using UnityEngine;

/*
    The building editor (docs/builder-ux.md, "Building editor"): the Entity Studio editing a slot template (pack
    `slotTemplates[]`) instead of a thing. It shares that studio's stage, dock, undo, portraits and Back: while a building
    is edited EntityStudio.Active is true and EntityStudio.Entity is null, and the few places that differ ask On.

    Two selections: the look shown on the stage and edited by the palette (Spot: not built yet, built, or after a level
    or choice) with the model picked in it, and the level or choice the Levels tab edits (Step). BuildingPanels draws the
    palette and the inspector, BuildingLook the stage's model.
*/
namespace PalaceMod.Builder.Studio.Buildings
{
    internal static class BuildingStudio
    {
        private static bool on;
        private static string id;
        private static string spot = SlotEditing.Built, step = SlotEditing.LevelPath(0);

        /// <summary>The studio edits a building (or chooses the start of a new one: Id null).</summary>
        public static bool On => on && EntityStudio.Active;
        public static string Id => On ? id : null;
        public static PackDraft Draft => EnemyStudio.Draft;
        public static SlotTemplateDef Building => On ? Draft?.Pack.FindSlotTemplate(id) : null;
        public static int Index => id == null ? -1 : Draft?.Pack.SlotTemplates?.FindIndex(t => t?.Id == id) ?? -1;
        public static IEnumerable<SlotTemplateDef> All => Draft?.Pack.SlotTemplates?.Where(t => t?.Id != null) ?? [];

        public static readonly (string id, string label)[] PanelTabs = [("look", "Look"), ("levels", "Levels"), ("parts", "Parts"), ("behaviour", "Rules")];

        /// <summary>The model of the shown look that the Look tab's fields edit; -1: the palette adds one.</summary>
        public static int Model { get; set; }

        private static readonly JsonSerializerSettings Json = new() { NullValueHandling = NullValueHandling.Ignore };

        // ---- Open and switch ------------------------------------------------------------------------------------------

        /// <summary>Opens the studio on a building of a draft (null: the list of starts). In place over a running Level
        /// Studio, else on its own arena.</summary>
        public static bool Open(PackDraft d, string buildingId, Action<string> onReturn, out string error)
        {
            if (buildingId != null && d?.Pack.FindSlotTemplate(buildingId) == null) { error = $"no building \"{buildingId}\""; return false; }
            if (!EntityStudio.Open(d, null, null, onReturn, out error)) return false;
            Choose(buildingId);
            return true;
        }

        /// <summary>From the Level Studio: "Edit building", "New building".</summary>
        public static void OpenFromLevel(string buildingId)
        {
            if (EnemyStudio.Active) { Enter(buildingId); return; }
            if (!Open(Studio.Draft, buildingId, _ => { }, out string error)) Notify.Show("Can't edit the building: " + error, NotifyKind.Warning, 4f, "builder-building");
        }

        /// <summary>Switches the open studio to a building (null: the list of starts).</summary>
        public static void Enter(string buildingId)
        {
            if (!EnemyStudio.Active) return;
            EntityStudio.Enter(null, EntityStudio.ReturnUnit, null, fireDone: false);
            Choose(buildingId);
            EnemyStage.ResetView();
        }

        private static void Choose(string buildingId)
        {
            on = true;
            id = buildingId;
            step = SlotEditing.LevelPath(0);
            Model = 0;
            spot = Building is { } t && t.Visual == null && t.Empty?.Visual != null ? SlotEditing.Empty : SlotEditing.Built;
            EnemyDock.PaletteTab = "buildings";
            if (PanelTabs.All(t => t.id != EnemyDock.PanelTab)) EnemyDock.PanelTab = "look";
            if (!EnemyStudio.Active) return; // still opening its arena: Enter there builds the model
            RuleEditor.Close();
            EntityStudio.RebuildModel(true);
            EnemyDock.RefreshAll();
        }

        /// <summary>The studio left buildings (another thing, an enemy, or closed).</summary>
        public static void Reset()
        {
            on = false;
            id = null;
        }

        /// <summary>Per frame: a building that's gone (Delete, or undo of its creation) falls back to another.</summary>
        public static void Tick()
        {
            if (id != null && Building == null) Choose(All.FirstOrDefault()?.Id);
        }

        // ---- What's shown and edited ------------------------------------------------------------------------------------

        public static SlotEditing.Spot Spot
        {
            get
            {
                var spots = SlotEditing.Spots(Building);
                return spots.Find(s => s.Path == spot) ?? spots[1];
            }
        }

        public static string Step => SlotEditing.StepAt(Building, step) != null ? step : SlotEditing.LevelPath(0);

        public static void Show(string path)
        {
            spot = path;
            Model = 0;
            if (SlotEditing.Indexes(path) != null) step = path;
            EntityStudio.RebuildModel(true);
            EnemyDock.RefreshAll();
        }

        /// <summary>Edits a level or choice, and shows the building as it leaves it.</summary>
        public static void SelectStep(string path)
        {
            RuleEditor.Close();
            step = path;
            spot = SlotEditing.Spots(Building).Any(s => s.Path == path) ? path : SlotEditing.Built;
            Model = 0;
            EntityStudio.RebuildModel(true);
            EnemyDock.RefreshAll();
        }

        /// <summary>The shown look's own models (null: it keeps the look before it).</summary>
        public static List<VisualsDef> OwnLook => SlotEditing.Look(Building, Spot.Path);

        public static VisualsDef PickedModel => OwnLook is { } l && Model >= 0 && Model < l.Count ? l[Model] : null;

        /// <summary>The palette's pick: the selected model becomes this one, or a new one is added (null: taken out).</summary>
        public static void PickModel(string mesh, string name)
        {
            string at = Spot.Path;
            int i = Model;
            if (mesh == null)
            {
                Edit("Remove model", t => { var l = SlotEditing.Look(t, at)?.ToList(); if (l != null && i >= 0 && i < l.Count) l.RemoveAt(i); SlotEditing.SetLook(t, at, l); }, structural: true);
                Model = Math.Max(0, i - 1);
                return;
            }
            bool add = PickedModel == null;
            float? scale = EntityStudio.FitScale(mesh, "building", 9f);
            Edit($"Model: {name}", t =>
            {
                var l = SlotEditing.Look(t, at)?.ToList() ?? [];
                if (add || i >= l.Count) l.Add(new VisualsDef { Mesh = mesh, MeshScale = scale });
                else { l[i].Mesh = mesh; l[i].MeshScale = scale; }
                SlotEditing.SetLook(t, at, l);
            }, structural: true);
            if (add) Model = (OwnLook?.Count ?? 1) - 1;
            EnemyDock.RefreshInspector();
        }

        public static void EditModel(string label, Action<VisualsDef> change, string coalesce = null)
        {
            string at = Spot.Path;
            int i = Model;
            Edit(label, t => { if (SlotEditing.Look(t, at) is { } l && i >= 0 && i < l.Count) change(l[i]); }, coalesce: coalesce == null ? null : $"{coalesce}:{at}:{i}");
        }

        /// <summary>One undo step on the building.</summary>
        public static void Edit(string label, Action<SlotTemplateDef> change, bool structural = false, string coalesce = null)
        {
            if (Building == null) return;
            string target = id;
            Draft.Edit(label, p => { if (p.FindSlotTemplate(target) is { } t) change(t); }, structural, coalesce);
        }

        // ---- Buildings ----------------------------------------------------------------------------------------------------

        private static string FreeId(PackDraft d, string name)
        {
            var taken = new HashSet<string>(d.Pack.SlotTemplates?.Select(t => t?.Id).Where(x => x != null) ?? []);
            if (d.IsLibrary && DesignLibrary.Store is { } lib) taken.UnionWith(lib.LogicIds(LibraryStore.LogicKind.Slot));
            return EditorCatalog.UniqueId(Ids.FromName(name), taken);
        }

        /// <summary>Adds a building of a kind (one undo step) and returns its id.</summary>
        public static string Create(PackDraft d, string starter)
        {
            if (d == null) return null;
            var kind = SlotEditing.FindStarter(starter) ?? SlotEditing.Starters[0];
            string name = kind.Id == "building" ? "New building" : "New " + kind.Label.Split(' ').Last().ToLowerInvariant();
            string newId = FreeId(d, name);
            VisualsDef look = null;
            try
            {
                var available = SceneryLibrary.Available.ToList();
                var entry = kind.Meshes.Select(h => available.Find(x => x.Name.StartsWith(h, StringComparison.OrdinalIgnoreCase))).FirstOrDefault(x => x != null);
                if (entry != null && SceneryLibrary.MeshOf(entry) is { } mesh)
                {
                    float big = Mathf.Max(mesh.bounds.size.x, mesh.bounds.size.y, mesh.bounds.size.z);
                    look = new VisualsDef { Mesh = entry.Ref, MeshScale = big > 0.01f ? Mathf.Round(kind.Size / big * 1000f) / 1000f : null };
                }
            }
            catch (Exception e) { Log.For<BuilderManager>().Debug($"Building editor: first look: {e.Message}"); }
            var made = SlotEditing.Make(kind.Id, newId, name, look);
            d.Edit("New building", p => (p.SlotTemplates ??= []).Add(made), structural: true);
            return d.Pack.FindSlotTemplate(newId) != null ? newId : null;
        }

        public static void New(string starter)
        {
            if (Create(Draft, starter) is { } made) Enter(made);
        }

        public static void Duplicate()
        {
            if (Building is not { } t) return;
            string name = (t.Name ?? t.Id) + " Copy", newId = FreeId(Draft, name);
            var copy = JsonConvert.DeserializeObject<SlotTemplateDef>(JsonConvert.SerializeObject(t, Json), Json);
            copy.Id = newId;
            copy.Name = name;
            Draft.Edit("Duplicate building", p => p.SlotTemplates.Add(copy), structural: true);
            Enter(newId);
        }

        public static void Delete()
        {
            int i = Index;
            if (i < 0) return;
            Draft.Edit("Delete building", p => p.SlotTemplates.RemoveAt(i), structural: true);
            Enter(All.FirstOrDefault()?.Id);
        }

        /// <summary>The stage's key: rebuilt when the building, its parts' things or what's shown changed.</summary>
        public static string ModelKey() =>
            Building is not { } t ? "building -" : $"building {id}|{Spot.Path}|{JsonConvert.SerializeObject(t, Json)}|" +
                string.Join("|", (t.Parts ?? []).Select(p => JsonConvert.SerializeObject(Draft.Pack.FindEntity(p?.Entity)?.Visual, Json)));

        public static string Describe() =>
            $"building studio {Draft?.Pack.Id}/{id ?? "(starts)"} name={Building?.Name ?? "-"} shows={Spot.Path} model={Model} step={Step} fromLevel={EnemyStudio.FromLevel}; palette={EnemyDock.PaletteTab} panel={EnemyDock.PanelTab}; " +
            $"stage={(EnemyStage.Model != null ? EnemyStage.ModelBounds.size.ToString() : "none")}{(EntityStudio.ModelError != null ? " error=" + EntityStudio.ModelError : "")}; dirty={Draft?.Dirty} undo={Draft?.History.UndoLabel ?? "-"}";
    }
}
