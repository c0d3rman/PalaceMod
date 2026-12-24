using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PalaceMod.Builder.Editor;
using PalaceMod.Builder.Logic.Bodies;
using PalaceMod.Builder.Model;
using PalaceMod.Builder.Model.Logic;
using UnityEngine;

/*
    Editing level resources (Model/Logic/ResourceDefs.cs): the level's list (name, icon, colour, start, cap), what
    enemies and wave groups drop, what a building's levels cost and pay in them, and a building's paid boosts.
*/
namespace PalaceMod.Builder.Studio.Logic
{
    internal static class ResourcePanels
    {
        private static readonly JsonSerializer Json = JsonSerializer.Create(new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore });

        private static string Esc(string s) => LogicFields.Esc(s);
        private static string Dim(string s) => LogicFields.Dim(s);
        private static string NameOf(ResourceDef r) => r.Name ?? LogicCatalog.Humanize(r.Id ?? "?");

        private static List<ResourceDef> Declared() => Studio.Level?.Logic?.Resources?.Where(r => r?.Id != null).ToList() ?? [];

        /// <summary>Every resource an enemy or a wave group could drop: the open level's, else those of the whole pack, else of every library level.</summary>
        private static List<ResourceDef> Known(DesignPack pack)
        {
            var here = Declared();
            if (here.Count > 0) return here;
            IEnumerable<LevelDef> levels = pack?.Levels?.Count > 0 ? pack.Levels : DesignLibrary.Store is { } lib ? lib.LevelIds.Select(lib.Level) : [];   // the Enemy Studio's draft holds no level
            return levels.SelectMany(l => l?.Logic?.Resources ?? []).Where(r => r?.Id != null).GroupBy(r => r.Id).Select(g => g.First()).ToList();
        }

        private static Sprite IconOf(ResourceDef r)
        {
            string icon = r?.Icon ?? ResourceIcons.Default;
            return icon.StartsWith("asset:") ? null : LevelResources.BuiltIn(icon);
        }

        // ---- The level's list --------------------------------------------------------------------------------------

        public static void Level(ModPage page)
        {
            StudioDock.SmallHeader(page, "Resources");
            var list = Declared();
            if (list.Count == 0) page.Text(Dim("Gold only. Add wood, mana or cores: enemies drop them, buildings pay them at dawn, builds and boosts cost them."));
            foreach (var r in list)
            {
                string id = r.Id;
                string more = string.Join(" · ", new[] { $"${id}", r.Start is > 0 ? $"starts at {r.Start}" : null, r.Cap != null ? $"holds {r.Cap}" : null }.Where(s => s != null));
                StudioDock.DetailRow(page, Esc(NameOf(r)), Esc(more), false, IconOf(r), () => Open(id), () => "Its name, icon, colour, start and cap.");
            }
            LogicFields.Buttons(page, ("+ Resource", Add, "A new kind of item the king collects, with a counter in the HUD."));
        }

        private static void Add()
        {
            var taken = new HashSet<string>(Declared().Select(r => r.Id));
            foreach (var p in (LogicOwner.LevelLogic()?["vars"] as JObject)?.Properties() ?? []) taken.Add(p.Name);
            string id = LogicDoc.NameFor("wood", taken);
            LogicOwner.Level().Edit("Add resource", n =>
            {
                if (n["resources"] is not JArray a) n["resources"] = a = new JArray();
                a.Add(new JObject { ["id"] = id, ["name"] = LogicCatalog.Humanize(id), ["icon"] = "wood" });
            });
            Open(id);
        }

        private static void Set(string id, string label, Action<JObject> change, string coalesce = null) => LogicOwner.Level().Edit(label, n =>
        {
            if ((n["resources"] as JArray)?.OfType<JObject>().FirstOrDefault(x => (string)x["id"] == id) is { } o) change(o);
        }, coalesce);

        private static void Put(string id, string field, string label, JToken v, string coalesce = null) =>
            Set(id, label, o => { if (v == null) o.Remove(field); else o[field] = v; }, coalesce);

        private static JToken Text(string v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();

        public static void Open(string id) => LogicStudio.OpenSide("Resource", page =>
        {
            ResourceDef R() => Declared().Find(r => r.Id == id);
            if (R() == null) { page.Text(Dim("It's gone.")); return; }
            page.TextInput("Name", () => R()?.Name ?? "", v => Put(id, "name", "Rename resource", Text(v)), () => "One of them: Energy core. The counter and the prompts use it.", 32, () => Esc(R() is { } r ? NameOf(r) : ""));
            page.TextInput("Several", () => R()?.Plural ?? "", v => Put(id, "plural", "Set plural", Text(v)), () => "More than one: Energy cores. Empty: the same as the name.", 32,
                () => R()?.Plural is string p ? Esc(p) : Dim("as the name"));
            page.Number("Starts at", () => R()?.Start ?? 0, v => Put(id, "start", "Set start", v == 0 ? null : v, "resource-start:" + id), 0, 9999, tooltip: () => "How many the king has on day 1.");
            page.Number("Holds", () => R()?.Cap ?? 0, v => Put(id, "cap", "Set cap", v == 0 ? null : v, "resource-cap:" + id), 0, 9999, format: v => v == 0 ? Dim("any number") : $"{v}",
                tooltip: () => "The most the king can carry; more is lost. 0: no limit.", onClear: () => Put(id, "cap", "Remove cap", null));
            page.TextInput("Colour", () => R()?.Color ?? "", v => Put(id, "color", "Set colour", Text(v)), () => "Tints the icon and the counter: #7fd6ff, or a name like gold.", 24,
                () => R()?.Color is string c ? Esc(c) : Dim("white"));
            page.Text(Dim($"In rules and formulas: <b>${Esc(id)}</b>"));

            LogicFields.Section(page, "Icon", LogicFields.WhenColor);
            string now = R()?.Icon ?? ResourceIcons.Default;
            IconTiles(page, now, icon => Put(id, "icon", "Set icon", icon));
            LogicFields.Buttons(page, ("Remove resource", () =>
            {
                RuleEditor.Close();
                LogicOwner.Level().Edit("Remove resource", n => (n["resources"] as JArray)?.OfType<JObject>().FirstOrDefault(x => (string)x["id"] == id)?.Remove());
            }, "Prices, income and drops that use it are kept and shown as problems until you change them."));
        });

        /// <summary>The icons to pick from: the game's, then the library's own pictures.</summary>
        private static void IconTiles(ModPage page, string now, Action<string> pick)
        {
            // The DLC's two only where they're its own pictures (or already chosen): their stand-ins are in the list.
            var icons = ResourceIcons.All.Where(i => i.StandIn == null || i.Name == now || LevelResources.BuiltIn(i.Name) != LevelResources.BuiltIn(i.StandIn)).Select(i => (Id: i.Name, Icon: LevelResources.BuiltIn(i.Name), Label: (string)null))
                .Concat((LogicOwner.DraftPack?.Assets ?? []).Where(a => a.Value?.Path?.EndsWith(".png", StringComparison.OrdinalIgnoreCase) == true).Select(a => (Id: "asset:" + a.Key, Icon: (Sprite)null, Label: a.Key))).ToList();
            const int perRow = 6;
            const float size = 62f, gap = 6f;
            var area = page.Custom("Icons", (icons.Count + perRow - 1) / perRow * (size + gap));
            for (int i = 0; i < icons.Count; i++)
            {
                var (icon, sprite, label) = icons[i];
                var tile = ModTile.Create(area, "Icon " + icon, new Vector2(size, size), sprite, label ?? (sprite == null ? icon : null), 15f);
                tile.Place(new Vector2(i % perRow * (size + gap), -(i / perRow) * (size + gap)));
                tile.SetOn(icon == now);
                tile.Applied += () => pick(icon);
                string tip = icon is ResourceIcons.EnergyCore or ResourceIcons.Mithril
                    ? "The Craaghelm DLC's own icon; players without the DLC see a similar one from the base game." : null;
                ModTooltip.Attach(tile, LogicCatalog.Humanize(label ?? icon), () => tip ?? (label != null ? "A picture of yours." : ""));
            }
            page.Text(Dim("Your own: put a .png in the library's assets and it shows here."));
        }

        // ---- Drops -------------------------------------------------------------------------------------------------

        /// <summary>Who drops what: rows for a list of drops, changed through <paramref name="edit"/> (one undo step).</summary>
        public static void Drops(ModPage page, DesignPack pack, string indent, Func<List<DropDef>> get, Action<string, Action<List<DropDef>>> edit)
        {
            var known = Known(pack);
            var list = get() ?? [];
            for (int i = 0; i < list.Count; i++)
            {
                int idx = i;
                DropDef D() => get() is { } l && idx < l.Count ? l[idx] : null;
                void Change(string label, Action<DropDef> c) => edit(label, l => { if (idx < l.Count) c(l[idx]); });
                var ids = known.Select(r => r.Id).ToList();
                if (D()?.Resource is string own && !ids.Contains(own)) ids.Add(own);
                page.Choice(indent + "Drops", ids.Select(id => known.Find(r => r.Id == id) is { } r ? Esc(NameOf(r)) : $"{Esc(id)} (no level has it)").ToList(), () => ids.IndexOf(D()?.Resource),
                    v => Change("Set dropped resource", d => d.Resource = ids[v]), null, () => "Which resource each of them leaves when it dies.");
                page.Number(indent + "   How many", () => D()?.Amount ?? 1, v => Change("Set drop amount", d => d.Amount = v == 1 ? null : v), 1, 100, tooltip: () => "From each enemy.");
                page.Number(indent + "   Chance", () => (int)Math.Round((D()?.Chance ?? 1) * 100), v => Change("Set drop chance", d => d.Chance = v == 100 ? null : v / 100.0), 1, 100, 5, v => $"{v}%", () => "How often an enemy drops it.");
                LogicFields.Action(page, Dim(indent + "   Remove drop"), () => edit("Remove drop", l => { if (idx < l.Count) l.RemoveAt(idx); }), null, "×");
            }
            if (known.Count > 0)
                LogicFields.Action(page, indent + "+ drop", () => edit("Add drop", l => l.Add(new DropDef { Resource = known[0].Id })), "Leaves a level resource when it dies; the king picks it up, or it comes in at dawn.");
            else if (list.Count == 0) page.Text(Dim(indent + "Drops: give a level a resource first (its Behaviour tab, nothing selected)."));
        }

        /// <summary>The Enemy Studio's: what this enemy drops wherever it appears.</summary>
        public static void UnitDrops(ModPage page, LogicOwner owner)
        {
            StudioDock.SmallHeader(page, "Drops");
            Drops(page, LogicOwner.DraftPack, "", () => (owner.Read()?["drops"] as JArray)?.ToObject<List<DropDef>>(), (label, change) => owner.Edit(label, n =>
            {
                var l = (n["drops"] as JArray)?.ToObject<List<DropDef>>() ?? [];
                change(l);
                if (l.Count == 0) n.Remove("drops"); else n["drops"] = JArray.FromObject(l, Json);
            }));
        }

        // ---- A building's levels: price and income -----------------------------------------------------------------

        /// <summary>Under a slot's gold price of one level: what it costs and adds in the level's resources.</summary>
        public static void SlotLevel(ModPage page, IReadOnlyList<StudioItem> slots, int level)
        {
            var resources = Declared();
            if (resources.Count == 0) return;
            string Sum(bool income) => string.Join(", ", resources.Select(r => (r, n: Common(slots, level, income, r.Id, out bool mixed), mixed)).Where(x => x.n != 0 || x.mixed)
                .Select(x => x.mixed ? "mixed" : $"{(income ? x.n.ToString("+0;-0") : x.n.ToString())} {ResourceMath.Word(x.r, x.n)}"));
            string pay = Sum(false), gain = Sum(true);
            string text = pay.Length + gain.Length == 0 ? Dim("none") : Esc(string.Join(" · ", new[] { pay.Length > 0 ? "costs " + pay : null, gain.Length > 0 ? gain + " each dawn" : null }.Where(s => s != null)));
            StudioDock.DetailRow(page, "   Resources", text, false, null, () => ModPopup.Open(level == 0 ? "The build" : $"Upgrade {level}", p =>
            {
                foreach (var r in resources)
                {
                    string id = r.Id;
                    p.Number($"Costs {Esc(ResourceMath.Word(r, 2))}", () => Common(slots, level, false, id, out _), v => StudioEdits.SetResource(slots, level, false, id, v), 0, 999,
                        tooltip: () => "Paid with the gold; the build is refused while the king has fewer.");
                    p.Number($"{Esc(ResourceMath.Word(r, 2))} each dawn", () => Common(slots, level, true, id, out _), v => StudioEdits.SetResource(slots, level, true, id, v), -99, 99, format: v => v.ToString("+0;-0;0"),
                        tooltip: () => "What this level adds to what the building pays at dawn. Levels add up.");
                }
            }), () => "What this level costs besides gold, and what it adds to the building's pay each dawn.");
        }

        private static int Common(IReadOnlyList<StudioItem> slots, int level, bool income, string id, out bool mixed) =>
            StudioMath.Common(slots.Select(s => StudioEdits.Resource(s, level, income, id)), out mixed);

        // ---- Boosts ------------------------------------------------------------------------------------------------

        /// <summary>The paid boosts of a building.</summary>
        public static void Boosts(ModPage page, LogicOwner owner)
        {
            StudioDock.SmallHeader(page, "Boosts");
            List<BoostDef> List() => (owner.Read()?["boosts"] as JArray)?.ToObject<List<BoostDef>>() ?? [];
            void Edit(string label, Action<List<BoostDef>> change) => owner.Edit(label, n =>
            {
                var l = (n["boosts"] as JArray)?.ToObject<List<BoostDef>>() ?? [];
                change(l);
                if (l.Count == 0) n.Remove("boosts"); else n["boosts"] = JArray.FromObject(l, Json);
            });
            var list = List();
            if (list.Count == 0) page.Text(Dim("None. A boost is a status the king buys for this building by day, for the coming night."));
            var resources = Declared();
            for (int i = 0; i < list.Count; i++)
            {
                int idx = i;
                BoostDef B() => List() is { } l && idx < l.Count ? l[idx] : null;
                void Change(string label, Action<BoostDef> c) => Edit(label, l => { if (idx < l.Count) c(l[idx]); });
                page.TextInput($"{i + 1}. Name", () => B()?.Label ?? "", v => Change("Name boost", b => b.Label = string.IsNullOrWhiteSpace(v) ? null : v.Trim()), () => "What the prompt calls it.", 32, () => Esc(B()?.Label ?? B()?.Id));
                page.TextInput("   What it does", () => B()?.Description ?? "", v => Change("Describe boost", b => b.Description = string.IsNullOrWhiteSpace(v) ? null : v.Trim()), () => "A line in the prompt.", 120,
                    () => B()?.Description is string d ? Esc(d) : Dim("none"));
                StudioDock.DetailRow(page, "   Gives", Esc(LogicOwner.DraftPack?.FindStatus(B()?.Status)?.Name ?? B()?.Status ?? "choose a status"), false, null,
                    () => LogicStudio.OpenSide("Boost: which status?", p => StatusPanel.Picker(p, id => Change("Set boost status", b => b.Status = id))), () => "The status the building gets: faster shots, more range, a shield…");
                page.Toggle("   Until dawn", () => ResourceMath.Seconds(B() ?? new BoostDef()) == null, v => Change("Set boost length", b => b.For = v ? ResourceMath.Night : 30), () => "No: it lasts a number of seconds from the purchase.");
                if (B() is { } now && ResourceMath.Seconds(now) != null)
                    page.Number("   Seconds", () => (int)Math.Round(ResourceMath.Seconds(B() ?? now) ?? 30), v => Change("Set boost seconds", b => b.For = v), 1, 3600, 5);
                page.Number("   Costs gold", () => B()?.Cost ?? 0, v => Change("Set boost price", b => b.Cost = v == 0 ? null : v), 0, 999);
                foreach (var r in resources)
                {
                    string id = r.Id;
                    page.Number($"   Costs {Esc(ResourceMath.Word(r, 2))}", () => B()?.Pay is { } p && p.TryGetValue(id, out int n) ? n : 0, v => Change("Set boost price", b =>
                    {
                        b.Pay ??= new();
                        if (v == 0) b.Pay.Remove(id); else b.Pay[id] = v;
                        if (b.Pay.Count == 0) b.Pay = null;
                    }), 0, 999);
                }
                if (list.Count > 1)
                    StudioDock.DetailRow(page, "   Picture", B()?.Icon is string pic ? Esc(LogicCatalog.Humanize(pic.Replace("asset:", ""))) : Dim("the resource's"), false, B() is { } shown ? LevelResources.Sprite(shown) : null,
                        () => LogicStudio.OpenSide("Boost: which picture?", p => IconTiles(p, B()?.Icon, icon => Change("Set boost picture", b => b.Icon = b.Icon == icon ? null : icon))),
                        () => "Shown when the king picks between several boosts. Pick the lit one again to go back to the resource's.");
                LogicFields.Action(page, Dim("   Remove boost"), () => Edit("Remove boost", l => { if (idx < l.Count) l.RemoveAt(idx); }), null, "×");
            }
            if (list.Count < 4)
                LogicFields.Action(page, "+ boost", () => LogicStudio.OpenSide("Boost: which status?", p => StatusPanel.Picker(p, status => Edit("Add boost", l =>
                {
                    string id = LogicDoc.NameFor("boost", new HashSet<string>(l.Select(b => b.Id)));
                    l.Add(new BoostDef { Id = id, Label = LogicOwner.DraftPack?.FindStatus(status)?.Name ?? LogicCatalog.Humanize(status), Status = status, For = ResourceMath.Night,
                        Pay = resources.Count > 0 ? new() { [resources[0].Id] = 1 } : null });
                }))), "Offered at the building by day once nothing more can be built there.");
        }
    }
}
