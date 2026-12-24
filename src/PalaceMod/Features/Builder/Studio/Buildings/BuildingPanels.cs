using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using PalaceMod.Builder.Model;
using PalaceMod.Builder.Model.Logic;
using PalaceMod.Builder.Studio.Enemies;
using PalaceMod.Builder.Studio.Entities;
using PalaceMod.Builder.Studio.Logic;
using UnityEngine;

/*
    The building editor's panels, drawn into the Enemy Studio's dock in place of a thing's (EntityPanels hands over):

    - palette "Buildings": the draft's buildings, "+ New" (the list of starts), Duplicate, Delete;
    - inspector: Look (the shown look's models, the ground it takes), Levels (what each purchase costs, takes, gives and
      does, and its choices), Parts (things that come with it, and its other half) and Rules;
    - bottom left: which state of the building the stage shows;
    - readout: the whole building in a few lines, and who uses it.
*/
namespace PalaceMod.Builder.Studio.Buildings
{
    internal static class BuildingPanels
    {
        private static string Dim(string s) => LogicFields.Dim(s);
        private static string Esc(string s) => LogicFields.Esc(s);
        private static string Gold(string s) => $"<color=#{ModStyle.Hex(ModStyle.Gold)}>{s}</color>";
        private static SlotTemplateDef T => BuildingStudio.Building;

        // ---- Palette --------------------------------------------------------------------------------------------------

        private static float deleteArmed = -10f;

        /// <summary>"3 · 4 gold" and what else is worth saying in one line.</summary>
        public static string Summary(SlotTemplateDef t)
        {
            var levels = (t?.Levels ?? []).Where(l => l != null).ToList();
            var parts = new List<string> { levels.Count == 0 ? "no levels" : string.Join("·", levels.Select(l => l.Cost ?? 0)) + " gold" };
            if (levels.Any(l => l.Days > 0)) parts.Add("takes days");
            if (levels.Any(l => l.Choices?.Count > 0)) parts.Add("a choice");
            if (levels.Any(l => l.Repeat > 1)) parts.Add("repeats");
            if (t?.Pair != null) parts.Add("a pair");
            return string.Join(", ", parts);
        }

        public static void Palette(ModPage page)
        {
            var all = BuildingStudio.All.ToList();
            var cur = BuildingStudio.Building;
            StudioDock.SmallHeader(page, "Your buildings");
            if (all.Count == 0) page.Text(Dim("None yet. A building of your own has its own levels, prices, looks and rules; levels place it like any other."));
            EnemyDock.Grid(page, "Building", all.Cast<object>().Append("new").ToList(), 82f, o => o is SlotTemplateDef t
                    ? (t.Id, EntityStudio.Portrait(EntityStudio.BuildingKey(t.Id)), EnemyDock.Short(t.Name ?? t.Id), null, t == cur, t.Name ?? t.Id, $"{Summary(t)}\nId: {t.Id}")
                    : ("new", null, "+ New", null, BuildingStudio.On && cur == null, "New building", "A building, a trap, rubble to clear, a pair of tunnels or a workshop."),
                o => BuildingStudio.Enter((o as SlotTemplateDef)?.Id));
            if (cur == null) return;
            page.Button("Duplicate", BuildingStudio.Duplicate, "Makes a copy of this building to vary.");
            var users = SlotTemplates.UsedBy(BuildingStudio.Draft?.Pack, cur.Id);
            ModRow row = null;
            row = page.Row("Delete", null, users.Count == 0 ? "Deletes this building." : "Deletes this building. Placed in: " + string.Join(", ", users) + " (they show a problem until it's taken off).", () =>
            {
                if (Time.unscaledTime - deleteArmed > 3f) { deleteArmed = Time.unscaledTime; row.SetLabel("Delete: press again"); return; }
                deleteArmed = -10f;
                BuildingStudio.Delete();
            });
        }

        /// <summary>Above the palette's models: which look, and which model of it, a pick changes.</summary>
        public static void LookTarget(ModPage page)
        {
            string at = BuildingStudio.Spot.Label;
            page.Text(BuildingStudio.PickedModel is { } m ? $"Changes {Gold(Esc(ModelName(m)))} {Dim("· " + Esc(at))}" : $"Adds a model {Dim("· " + Esc(at))}");
        }

        // ---- Inspector --------------------------------------------------------------------------------------------------

        public static void Inspector(ModPage page, Action<IReadOnlyList<(string id, string label)>, Func<string>, Action<string>> tabs)
        {
            if (T == null) { Starts(page); return; }
            if (BuildingStudio.PanelTabs.All(t => t.id != EnemyDock.PanelTab)) EnemyDock.PanelTab = "look";
            tabs(BuildingStudio.PanelTabs, () => EnemyDock.PanelTab, id => { EnemyDock.PanelTab = id; EnemyDock.RefreshInspector(); });
            switch (EnemyDock.PanelTab)
            {
                case "levels": Levels(page); break;
                case "parts": Parts(page); break;
                case "behaviour": Behaviour(page); break;
                default: Look(page); break;
            }
        }

        private static void Starts(ModPage page)
        {
            StudioDock.SmallHeader(page, "New building");
            page.Text(Dim("What is it like? Each start is a whole building to change."));
            foreach (var s in SlotEditing.Starters)
            {
                var start = s;
                page.Button(s.Label, () => BuildingStudio.New(start.Id), s.Description);
                page.Text(Dim(s.Description));
            }
        }

        /// <summary>Which state is shown (and which look the fields edit).</summary>
        private static void SpotField(ModPage page, string label)
        {
            var spots = SlotEditing.Spots(T);
            page.Choice(label, spots.Select(s => s.Label).ToList(), () => spots.FindIndex(s => s.Path == BuildingStudio.Spot.Path), i => BuildingStudio.Show(spots[i].Path),
                tooltip: () => "The state of the building the stage shows. Each can have a look of its own; one without keeps the look before it.");
        }

        private static string ModelName(VisualsDef v)
        {
            string s = v?.Mesh ?? "(no model)";
            int colon = s.IndexOf(':');
            return colon >= 0 ? s.Substring(colon + 1) : s;
        }

        private static void Look(ModPage page)
        {
            var t = T;
            page.TextInput("Name", () => T?.Name, v => BuildingStudio.Edit("Rename building", x => x.Name = string.IsNullOrWhiteSpace(v) ? null : v.Trim()), () => "What the build prompt and the upgrade popup call it.", 40);
            page.TextInput("About", () => T?.Description, v => BuildingStudio.Edit("Describe building", x => x.Description = string.IsNullOrWhiteSpace(v) ? null : v.Trim()), () => "What it is, for the palette and the build prompt.", 200);
            SpotField(page, "Shows");
            var spot = BuildingStudio.Spot;
            var own = BuildingStudio.OwnLook;
            StudioDock.SmallHeader(page, "Models");
            if (own == null)
                page.Text(Dim(spot.Path == SlotEditing.Empty ? "None: the game's plain blueprint mark on the ground. Add a model for something that stands there before it's built (rubble)."
                    : spot.Path == SlotEditing.Built ? "None yet." : "Keeps the look before it."));
            for (int i = 0; i < (own?.Count ?? 0); i++)
            {
                int index = i;
                LogicFields.Action(page, (index == BuildingStudio.Model ? "> " : "") + Esc(ModelName(own[i])), () => { BuildingStudio.Model = index; EnemyDock.RefreshAll(); }, "Select it to place, turn and size it below.");
            }
            LogicFields.Buttons(page,
                ("+ model", () => { BuildingStudio.Model = -1; EnemyDock.PaletteTab = "look"; EnemyDock.RefreshAll(); }, "Adds a model to this look: pick it in the palette on the left."),
                ("Change", BuildingStudio.PickedModel == null ? null : () => { EnemyDock.PaletteTab = "look"; EnemyDock.RefreshAll(); }, "Swaps the selected model: pick another in the palette."),
                ("Remove", BuildingStudio.PickedModel == null ? null : () => { BuildingStudio.PickModel(null, null); EnemyDock.RefreshAll(); }, "Takes the selected model out."));
            if (own == null && spot.Level > 1 && SlotTemplates.Look(t, spot.Level, spot.Picks) is { } before)
                LogicFields.Action(page, "Start from the look before it", () => BuildingStudio.Edit("Copy the look", x => SlotEditing.SetLook(x, spot.Path, before.Select(v => JObject.FromObject(v).ToObject<VisualsDef>()).ToList()), structural: true), "Copies those models here, to change them for this level.");
            if (BuildingStudio.PickedModel != null)
            {
                StudioDock.SmallHeader(page, Esc(ModelName(BuildingStudio.PickedModel)));
                EntityPanels.ModelFit(page, () => BuildingStudio.PickedModel, BuildingStudio.EditModel);
            }
            if (spot.Path == SlotEditing.Empty && own != null)
                page.Toggle("Blocks the way", () => T?.Empty?.Solid != false, v => BuildingStudio.Edit("Set blocking", x => { if (x.Empty != null) x.Empty.Solid = v ? null : false; }, structural: true),
                    () => "The king, troops and enemies go round it until the first level is done.");

            StudioDock.SmallHeader(page, "Ground");
            page.Number("Width", () => T?.Body?.Box is { Length: 2 } b ? b[0] : 0f, x => Box(0, x), 0f, 40f, 0.5f, x => x <= 0f ? Dim("as big as it looks") : $"{x:0.#} m",
                () => "The ground it takes, side to side (the outline on the stage). Empty: as big as its look.", () => BuildingStudio.Edit("Fit the ground", x => { if (x.Body != null) x.Body.Box = null; }));
            page.Number("Depth", () => T?.Body?.Box is { Length: 2 } b ? b[1] : 0f, x => Box(1, x), 0f, 40f, 0.5f, x => x <= 0f ? Dim("as big as it looks") : $"{x:0.#} m",
                () => "Front to back. The arrow on the stage marks the front.", () => BuildingStudio.Edit("Fit the ground", x => { if (x.Body != null) x.Body.Box = null; }));
            page.Toggle("Units go round it", () => T?.Body?.Solid != false, v => BuildingStudio.Edit("Set solid", x => (x.Body ??= new SlotBodyDef()).Solid = v ? null : false, structural: true), () => "No: everyone walks over it once it's built (a trap).");
            page.Toggle("Enemies attack it", () => T is { } x && (x.Body?.Hittable ?? x.Body?.Solid != false), v => BuildingStudio.Edit("Set attackable", x => (x.Body ??= new SlotBodyDef()).Hittable = v == (x.Body?.Solid != false) ? null : v, structural: true),
                () => "Whether enemies can hit it. A knocked-out building is repaired at dawn.");
        }

        private static void Box(int axis, float size) => BuildingStudio.Edit("Set the ground", t =>
        {
            var body = t.Body ??= new SlotBodyDef();
            if (size <= 0f) { body.Box = null; return; }
            var box = body.Box is { Length: 2 } had ? (float[])had.Clone() : new[] { size, size };
            box[axis] = Mathf.Max(0.5f, size);
            body.Box = box;
        }, coalesce: "box" + axis);

        // ---- Levels -------------------------------------------------------------------------------------------------------

        private static void Levels(ModPage page)
        {
            var levels = T.Levels ?? [];
            page.Number("Hit points", () => T?.Hp ?? SlotTemplates.DefaultHp, x => BuildingStudio.Edit("Set hit points", t => t.Hp = Mathf.Abs(x - SlotTemplates.DefaultHp) < 0.01f ? null : x, coalesce: "hp"), 1f, 2000f, 5f,
                x => x.ToString("0"), () => "Once it's built; a level can add to them. A house has 20.");
            StudioDock.SmallHeader(page, "Levels");
            for (int i = 0; i < levels.Count; i++)
            {
                if (levels[i] == null) continue;
                StepRow(page, SlotEditing.LevelPath(i), LevelLine(levels[i]));
                for (int c = 0; c < (levels[i].Choices?.Count ?? 0); c++) StepRow(page, SlotEditing.ChoicePath(i, c), levels[i].Choices[c]?.Description);
            }
            LogicFields.Buttons(page,
                ("+ level", levels.Count >= SlotTemplates.MaxLevels ? null : AddLevel, "Another upgrade after the last one."),
                ("Remove", levels.Count > 1 || SlotEditing.Indexes(BuildingStudio.Step)?.Choice >= 0 ? RemoveStep : null, "Takes the selected level or choice out."));
            Step(page, BuildingStudio.Step);
        }

        private static void StepRow(ModPage page, string path, string detail) =>
            StudioDock.DetailRow(page, Esc((SlotEditing.Indexes(path)?.Choice >= 0 ? "    " : "") + SlotEditing.StepLabel(T, path)), Esc(detail ?? ""), BuildingStudio.Step == path, null,
                () => BuildingStudio.SelectStep(path), () => "Click to edit it below.");

        private static string LevelLine(SlotLevelDef l)
        {
            var parts = new List<string> { (l.Cost ?? 0) + " gold" };
            foreach (var kv in Amounts(l.Pay, false)) parts.Add($"{kv.Value} {kv.Key}");
            if (l.Days > 0) parts.Add(l.Days == 1 ? "1 day" : l.Days + " days");
            foreach (var kv in SlotTemplates.Income(l.Income)) parts.Add($"+{kv.Value} {kv.Key} a day");
            if (l.Repeat > 1) parts.Add($"up to {l.Repeat} times");
            if (l.Gone == true) parts.Add("then it's gone");
            return string.Join(" · ", parts);
        }

        private static void AddLevel()
        {
            int at = T.Levels?.Count ?? 0;
            BuildingStudio.Edit("Add level", t =>
            {
                t.Levels ??= [];
                // Only the last level can repeat or clear the place.
                if (t.Levels.Count > 0 && t.Levels[t.Levels.Count - 1] is { } last) { last.Repeat = null; last.Gone = null; }
                t.Levels.Add(new SlotLevelDef { Cost = 5 });
            }, structural: true);
            BuildingStudio.SelectStep(SlotEditing.LevelPath(at));
        }

        private static void RemoveStep()
        {
            if (SlotEditing.Indexes(BuildingStudio.Step) is not var (l, c)) return;
            BuildingStudio.Edit(c >= 0 ? "Remove choice" : "Remove level", t =>
            {
                if (c < 0) { t.Levels.RemoveAt(l); return; }
                var level = t.Levels[l];
                level.Choices.RemoveAt(c);
                // One option left is no choice.
                if (level.Choices.Count < 2) level.Choices = null;
            }, structural: true);
            BuildingStudio.SelectStep(SlotEditing.LevelPath(c >= 0 ? l : Math.Max(0, l - 1)));
        }

        private static void Edit(string path, string label, Action<SlotStep> change, bool structural = false, string coalesce = null) =>
            BuildingStudio.Edit(label, t => { if (SlotEditing.StepAt(t, path) is { } s) change(s); }, structural, coalesce == null ? null : coalesce + ":" + path);

        private static string Text(string v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();

        private static void Step(ModPage page, string path)
        {
            if (SlotEditing.StepAt(T, path) is not { } step || SlotEditing.Indexes(path) is not var (l, c)) return;
            SlotStep Now() => SlotEditing.StepAt(T, path);
            StudioDock.SmallHeader(page, Esc(SlotEditing.StepLabel(T, path)));
            if (step is SlotLevelDef level)
            {
                SlotLevelDef L() => Now() as SlotLevelDef;
                page.TextInput("Name", () => L()?.Name, v => Edit(path, "Name level", s => ((SlotLevelDef)s).Name = Text(v), structural: true), () => "What this purchase is called in the prompt (\"Clear it\"). Empty: just the building's name.", 40);
                page.TextInput("Says", () => L()?.Description, v => Edit(path, "Describe level", s => s.Description = Text(v)), () => "The line under it in the build prompt.", 200);
                page.Number("Cost", () => L()?.Cost ?? 0, x => Edit(path, "Set cost", s => ((SlotLevelDef)s).Cost = x, coalesce: "cost"), 0, 999, 1, x => $"{x} gold", () => "Gold, paid coin by coin as for any building.");
                AmountRows(page, "Price", path, s => ((SlotLevelDef)s).Pay, (s, v) => ((SlotLevelDef)s).Pay = v, false);
                page.Number("Work", () => L()?.Days ?? 0, x => Edit(path, "Set days", s => ((SlotLevelDef)s).Days = x == 0 ? null : x, structural: true, coalesce: "days"), 0, SlotTemplates.MaxDays, 1, x => x == 0 ? "done at once" : x == 1 ? "1 day" : $"{x} days",
                    () => "How many dawns until it's done. Its look, income, parts and actions wait until then, and nothing else can be bought there meanwhile.");
            }
            else if (step is SlotChoiceDef)
            {
                SlotChoiceDef C() => Now() as SlotChoiceDef;
                page.TextInput("Name", () => C()?.Label, v => Edit(path, "Name choice", s => ((SlotChoiceDef)s).Label = Text(v), structural: true), () => "Its title in the upgrade popup.", 40);
                page.TextInput("Says", () => C()?.Description, v => Edit(path, "Describe choice", s => s.Description = Text(v)), () => "What the popup says about it.", 200);
                var icons = ResourceIcons.Names.Concat((BuildingStudio.Draft?.Pack.Assets ?? []).Where(a => IsImage(a.Value?.Path ?? a.Value?.Url)).Select(a => ContentRef.Asset(a.Key))).ToList();
                page.Choice("Icon", icons, () => Math.Max(0, icons.IndexOf(C()?.Icon ?? "star")), i => Edit(path, "Set icon", s => ((SlotChoiceDef)s).Icon = icons[i], coalesce: "icon"), tooltip: () => "Its picture in the popup: the game's own, or an image of this pack.");
            }
            page.Number("Income", () => SlotTemplates.Income(Now()?.Income).TryGetValue("gold", out int g) ? g : 0, x => Edit(path, "Set income", s => s.Income = SlotEditing.WithAmount(s.Income, "gold", x), coalesce: "income"), -99, 99, 1,
                x => x == 0 ? "none" : $"{x} gold a day", () => "What it adds to the building's income at dawn.");
            AmountRows(page, "Income", path, s => s.Income, (s, v) => s.Income = v, true);
            page.Number("Adds hit points", () => Now()?.Hp ?? 0f, x => Edit(path, "Set added hit points", s => s.Hp = x == 0f ? null : x, coalesce: "stephp"), 0f, 2000f, 5f, x => x == 0f ? "none" : "+" + x.ToString("0"), () => "On top of what the building had.");
            bool lastLevel = l == T.Levels.Count - 1;
            if (lastLevel && step is SlotLevelDef { Choices: null } && step.Gone != true)
                page.Number("Can be bought", () => (Now() as SlotLevelDef)?.Repeat ?? 1, x => Edit(path, "Set repeats", s => ((SlotLevelDef)s).Repeat = x <= 1 ? null : x, coalesce: "repeat"), 1, SlotTemplates.MaxRepeat, 1, x => x <= 1 ? "once" : $"{x} times", () => "The last level can be bought again and again: a workshop.");
            if (lastLevel)
                page.Toggle("Then it's gone", () => Now()?.Gone == true, v => Edit(path, "Set gone", s => s.Gone = v ? true : null, structural: true), () => "Nothing stands there once it's done: rubble that's cleared.");

            // Parts that come and go.
            var names = Enumerable.Range(0, T.Parts?.Count ?? 0).Select(i => SlotTemplates.PartName(T, i)).Distinct().ToList();
            if (names.Count > 0) StudioDock.SmallHeader(page, "Its parts");
            foreach (var n in names)
            {
                string name = n;
                page.Choice(name, ["No change", "Appears", "Goes"], () => Now()?.Show?.Contains(name) == true ? 1 : Now()?.Hide?.Contains(name) == true ? 2 : 0, i => Edit(path, "Set part " + name, s =>
                {
                    s.Show = With(s.Show, name, i == 1);
                    s.Hide = With(s.Hide, name, i == 2);
                }, structural: true), tooltip: () => "A part some level makes appear isn't there before; the others stand from the start.");
            }

            StudioDock.SmallHeader(page, "What it does");
            Actions(page, path, 0, step.Do, "When it's done");
            Actions(page, path, 1, step.Undo, "When it's undone");
            if (step.Do is { Count: > 0 } && step.Undo is not { Count: > 0 }) page.Text(Dim("Without actions that take it back, the player can't undo this purchase."));

            if (c < 0 && step is SlotLevelDef { Repeat: null } lv && (lv.Choices?.Count ?? 0) < SlotTemplates.MaxChoices)
                LogicFields.Buttons(page, ((lv.Choices?.Count ?? 0) == 0 ? "+ choice of two" : "+ choice", () => AddChoice(l), "The player picks one in the upgrade popup; each choice has its own look, income, parts and actions."));
        }

        private static bool IsImage(string path) => path != null && (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase));

        private static List<string> With(List<string> list, string name, bool on)
        {
            var l = (list ?? []).Where(x => x != name).ToList();
            if (on) l.Add(name);
            return l.Count == 0 ? null : l;
        }

        private static void AddChoice(int level)
        {
            int first = T.Levels[level].Choices?.Count ?? 0;
            BuildingStudio.Edit("Add choice", t =>
            {
                var list = t.Levels[level].Choices ??= [];
                do
                {
                    int n = list.Count + 1;
                    while (list.Any(x => x?.Id == "choice" + n)) n++;
                    list.Add(new SlotChoiceDef { Id = "choice" + n, Label = "Choice " + n });
                } while (list.Count < 2);
            }, structural: true);
            BuildingStudio.SelectStep(SlotEditing.ChoicePath(level, first));
        }

        private static void Actions(ModPage page, string path, int rule, List<ActionDef> actions, string title)
        {
            string what = actions is { Count: > 0 } ? string.Join(", ", actions.Select(a => RuleText.Action(JObject.FromObject(a)))) : "nothing";
            var owner = LogicOwner.SlotStep(BuildingStudio.Id, path);
            bool open = RuleEditor.IsOpen && owner.Equals(RuleEditor.Owner) && RuleEditor.Rule == rule;
            StudioDock.DetailRow(page, title, Esc(what), open, null, () => LogicStudio.OpenRule(owner, rule), () => "Opens its list of actions: change a variable, spawn something, switch a gate. \"This\" is the building.");
        }

        // ---- Amounts by resource --------------------------------------------------------------------------------------------

        private static Dictionary<string, int> Amounts(JToken t, bool income)
        {
            if (income) return SlotTemplates.Income(t).Where(kv => kv.Key != "gold").ToDictionary(kv => kv.Key, kv => kv.Value);
            var d = new Dictionary<string, int>();
            foreach (var o in SlotTemplates.Pay(t).OfType<JObject>())
                if (((string)o["var"])?.TrimStart('$') is { Length: > 0 } name) d[name] = o["amount"]?.Type is JTokenType.Integer or JTokenType.Float ? (int)o["amount"] : 1;
            return d;
        }

        private static void AmountRows(ModPage page, string what, string path, Func<SlotStep, JToken> get, Action<SlotStep, JToken> set, bool income)
        {
            foreach (var kv in Amounts(get(SlotEditing.StepAt(T, path)), income))
            {
                string name = kv.Key;
                page.Number($"{what}: {name}", () => SlotEditing.StepAt(T, path) is { } s && Amounts(get(s), income).TryGetValue(name, out int n) ? n : 0,
                    x => Edit(path, $"Set {what.ToLowerInvariant()} in {name}", s => set(s, SlotEditing.WithAmount(get(s), name, x)), structural: x == 0, coalesce: what + name), 0, 999, 1,
                    x => income ? $"{x} a day" : x.ToString(), () => $"In the level's own \"{name}\". 0 takes it out.");
            }
            page.TextInput(income ? "+ income in" : "+ price in", () => "", v =>
            {
                string name = v?.Trim().TrimStart('$');
                if (string.IsNullOrEmpty(name) || name == "gold") return;
                Edit(path, $"Add {what.ToLowerInvariant()} in {name}", s => set(s, SlotEditing.WithAmount(get(s), name, 1)), structural: true);
            }, () => income ? "Pays a resource of the level each dawn as well: type its id (wood)." : "Costs something of the level's own as well: type the resource's or variable's id (wood).", 40, () => Dim("a resource…"));
        }

        // ---- Parts and the other half -----------------------------------------------------------------------------------------

        private static void Parts(ModPage page)
        {
            var owner = LogicOwner.Slot(BuildingStudio.Id);
            page.Text(Dim("Things that belong to the building: they stand where you put them, turn and move with it, and are copied with it. A level can make one appear or go (Levels)."));
            if (T.Parts is { Count: > 0 }) PartsPanel.LinkedParts(page, owner, null);
            else LogicFields.Buttons(page, ("+ attached thing", () => PartsPanel.AddLinkedPart(owner), "A thing of yours: a flame, an area that hurts, a gate."));
            for (int i = 0; i < (T.Parts?.Count ?? 0); i++)
            {
                int index = i;
                page.Number($"Turn {SlotTemplates.PartName(T, i)}", () => T?.Parts?.ElementAtOrDefault(index)?.RotY ?? 0f, x => BuildingStudio.Edit("Turn part", t => t.Parts[index].RotY = Mathf.Abs(x) < 0.01f ? null : x, coalesce: "partturn" + index),
                    -360f, 360f, 15f, x => $"{x:0}°", () => "Which way it faces, against the building's front.");
            }

            StudioDock.SmallHeader(page, "Other half");
            page.Toggle("Comes as a pair", () => T?.Pair != null, v => BuildingStudio.Edit(v ? "Make it a pair" : "Make it single", t => t.Pair = v ? new SlotPairDef { Offset = [14f, 0f, 0f] } : null, structural: true),
                () => "Placing it places two: bought, undone, knocked out and repaired as one.");
            if (T.Pair == null) return;
            page.Toggle("King walks through", () => T?.Pair?.Travel != false, v => BuildingStudio.Edit("Set walking through", t => { if (t.Pair != null) t.Pair.Travel = v ? null : false; }), () => "He goes in at the front of one half and comes out at the front of the other.");
            string[] axes = ["to the right", "ahead"];
            for (int a = 0; a < 2; a++)
            {
                int k = a * 2;
                page.Number("New half " + axes[a], () => T?.Pair?.Offset is { Length: 3 } o ? o[k] : 0f, x => BuildingStudio.Edit("Move the other half", t =>
                {
                    if (t.Pair == null) return;
                    var o = t.Pair.Offset is { Length: 3 } had ? (float[])had.Clone() : new float[3];
                    o[k] = x;
                    t.Pair.Offset = o;
                }, coalesce: "pair" + k), -200f, 200f, 1f, x => $"{x:0.#} m", () => "Where the second half starts when you place the building; move it in the level afterwards.");
            }
            page.Number("Reach", () => T?.Pair?.Radius ?? 1.6f, x => BuildingStudio.Edit("Set reach", t => { if (t.Pair != null) t.Pair.Radius = Mathf.Abs(x - 1.6f) < 0.01f ? null : x; }, coalesce: "pairr"), 0.5f, 10f, 0.1f, x => $"{x:0.#} m", () => "How near the front the king has to come.");
        }

        private static void Behaviour(ModPage page)
        {
            var owner = LogicOwner.Slot(BuildingStudio.Id);
            page.FieldIndent = Math.Min(page.FieldIndent, 150f);
            BehaviourPanel.Variables(page, owner, "Variables", "Numbers, yes/no, text or positions this building keeps (self.$name).");
            page.TextInput("Labels", () => string.Join(", ", T?.Labels ?? []), v => BuildingStudio.Edit("Set labels", t =>
            {
                var l = (v ?? "").Split(',').Select(x => x.Trim().TrimStart('#')).Where(x => x.Length > 0).Distinct().ToList();
                t.Labels = l.Count == 0 ? null : l;
            }), () => "Words to find it by in filters (#trap), with commas between.", 120);
            BehaviourPanel.Rules(page, owner, "Rules");
            page.Text(Dim("What one level does is under Levels; these run at every level."));
        }

        // ---- Bottom left and readout --------------------------------------------------------------------------------------------

        public static void Shown(ModPage page)
        {
            StudioDock.SmallHeader(page, "On the stage");
            if (T == null) { page.Text(Dim("Pick a start first.")); return; }
            SpotField(page, "Shows");
            page.Text(Dim(T.Body?.Solid == false ? "Outline: the ground it takes (walked over). Arrow: its front." : "Outline: the ground it takes. Arrow: its front."));
        }

        public static void Readout(ModPage page)
        {
            if (T is not { } t) { StudioDock.SmallHeader(page, "New building"); page.Text(Dim("Pick a start in the panel on the right.")); return; }
            StudioDock.SmallHeader(page, $"{Esc(t.Name ?? t.Id)} {Dim("· Building")}");
            var lines = new List<string>();
            for (int i = 0; i < (t.Levels?.Count ?? 0); i++) if (t.Levels[i] is { } l) lines.Add($"{Gold(Esc(SlotEditing.StepLabel(t, SlotEditing.LevelPath(i))))}  {Esc(LevelLine(l))}");
            lines.Add($"Hit points {Gold((t.Hp ?? SlotTemplates.DefaultHp).ToString("0"))}   Parts {Gold((t.Parts?.Count ?? 0).ToString())}   Rules {Gold((t.Rules?.Count ?? 0).ToString())}");
            if (EntityStudio.ModelError != null) lines.Add($"<color=#{ModStyle.Hex(ModStyle.KindColor(NotifyKind.Error))}>{Esc(EntityStudio.ModelError)}</color>");
            page.Text(string.Join("\n", lines));
            var users = SlotTemplates.UsedBy(BuildingStudio.Draft?.Pack, t.Id);
            StudioDock.SmallHeader(page, "Placed in");
            page.Text(users.Count == 0 ? Dim("No level yet: place it from a level's Slots palette.") : Esc(string.Join("\n", users)));
        }
    }
}
