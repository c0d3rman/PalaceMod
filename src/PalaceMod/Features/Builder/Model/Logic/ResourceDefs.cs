using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/*
    Level resources (docs/builder-primitives.md, section 2): wood, mana, energy cores. `logic.resources` declares one;
    it is the level variable `$<id>`, so `pay`, conditions, expressions, `addVar` and savestates need nothing new. The
    declaration adds what the player sees (a HUD counter, a name and an icon in prompts) and the cap; `drops`,
    `upgrades[].income` / `upgrades[].pay` and `boosts` say where it comes from and goes to. Plain data and arithmetic,
    no Unity: the game side is Logic/Bodies/World/LevelResources.cs and SlotResources.cs.
*/
namespace PalaceMod.Builder.Model.Logic
{
    /// <summary>One of a level's resources (`logic.resources[]`).</summary>
    public sealed class ResourceDef
    {
        /// <summary>The level variable it is: "cores" is $cores.</summary>
        [JsonProperty("id")] public string Id { get; set; }
        /// <summary>What one is called; default: the id.</summary>
        [JsonProperty("name")] public string Name { get; set; }
        /// <summary>What several are called; default: the name.</summary>
        [JsonProperty("plural")] public string Plural { get; set; }
        /// <summary>A name in ResourceIcons, or "asset:&lt;key&gt;" (a PNG in the pack).</summary>
        [JsonProperty("icon")] public string Icon { get; set; }
        /// <summary>"#rrggbb": the built-in icon's colour (an imported image keeps its own).</summary>
        [JsonProperty("color")] public string Color { get; set; }
        [JsonProperty("start")] public int? Start { get; set; }
        /// <summary>The most the king can hold; null = no limit.</summary>
        [JsonProperty("cap")] public int? Cap { get; set; }
        [JsonExtensionData] public IDictionary<string, JToken> Extra { get; set; }
    }

    /// <summary>What an enemy leaves behind when it dies: on a unit (`drops`), or on a wave group (each of its enemies).</summary>
    public sealed class DropDef
    {
        [JsonProperty("resource")] public string Resource { get; set; }
        [JsonProperty("amount")] public int? Amount { get; set; }
        /// <summary>0..1, rolled once per enemy; null = always.</summary>
        [JsonProperty("chance")] public double? Chance { get; set; }
        [JsonExtensionData] public IDictionary<string, JToken> Extra { get; set; }
    }

    /// <summary>A paid, temporary status on a building (`logic.attach[slot].boosts[]`), bought at the building by day.</summary>
    public sealed class BoostDef
    {
        [JsonProperty("id")] public string Id { get; set; }
        [JsonProperty("label")] public string Label { get; set; }
        [JsonProperty("description")] public string Description { get; set; }
        /// <summary>Gold, paid with <see cref="Pay"/>.</summary>
        [JsonProperty("cost")] public int? Cost { get; set; }
        /// <summary>Resource id → amount.</summary>
        [JsonProperty("pay")] public Dictionary<string, int> Pay { get; set; }
        /// <summary>"night" (default: until the next dawn) or seconds.</summary>
        [JsonProperty("for")] public JToken For { get; set; }
        [JsonProperty("status")] public string Status { get; set; }
        /// <summary>Its picture when the king picks between several: like a resource's icon. None: that of the resource it costs.</summary>
        [JsonProperty("icon")] public string Icon { get; set; }
        [JsonExtensionData] public IDictionary<string, JToken> Extra { get; set; }
    }

    /// <summary>The built-in icons: white silhouettes the base game ships, tinted with the resource's colour. The
    /// Craaghelm ones are drawn by the game only when that DLC is owned; without it the resource shows its stand-in.</summary>
    public static class ResourceIcons
    {
        public sealed class Icon
        {
            public string Name, Sprite, StandIn;
            public Icon(string name, string sprite, string standIn = null) { Name = name; Sprite = sprite; StandIn = standIn; }
        }

        public const string EnergyCore = "energyCore", Mithril = "mithril", Default = "chest";

        public static readonly Icon[] All =
        [
            new("wood", "timeber_scaffolding"), new("ore", "017-coal"), new("mana", "potion"), new("flask", "potion-2"),
            new("oil", "011-oil"), new("frost", "010-ice-crystal"), new("bolt", "lightning-bolt"), new("food", "007-pumpkin"),
            new("scroll", "ancient-scroll"), new("feather", "feather"), new("chest", "013-treasure-chest"), new("skull", "023-skull"),
            new("star", "star"), new("crown", "crown"), new("medal", "004-medal"), new("anchor", "003-anchor"),
            new(EnergyCore, null, "bolt"), new(Mithril, null, "ore"),
        ];

        public static Icon Find(string name) => Array.Find(All, i => i.Name == name);
        public static string[] Names => All.Select(i => i.Name).ToArray();
    }

    /// <summary>The arithmetic: names, caps, and what the levels of a slot add up to.</summary>
    public static class ResourceMath
    {
        public const string Night = "night";

        public static string Word(ResourceDef r, double n) =>
            n == 1 ? r.Name ?? r.Id : r.Plural ?? r.Name ?? r.Id;

        /// <summary>A resource never goes below 0 or above its cap.</summary>
        public static double Clamp(ResourceDef r, double n) => Math.Max(0, r.Cap is int cap ? Math.Min(cap, n) : n);

        /// <summary>Adds a map's amounts into <paramref name="into"/>.</summary>
        public static void Add(Dictionary<string, int> into, IReadOnlyDictionary<string, int> map)
        {
            foreach (var kv in map ?? new Dictionary<string, int>()) into[kv.Key] = (into.TryGetValue(kv.Key, out int n) ? n : 0) + kv.Value;
        }

        /// <summary>What a slot built to <paramref name="level"/> pays each dawn: `income` is a change per level, as the
        /// game's own gold income is, so the levels add up. Totals of 0 or less are left out.</summary>
        public static Dictionary<string, int> IncomeAt(IReadOnlyList<UpgradeEdit> upgrades, int level)
        {
            var sum = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < level && i < (upgrades?.Count ?? 0); i++) Add(sum, upgrades[i]?.Income);
            return sum;
        }

        /// <summary>What buying level <paramref name="level"/> (1 = the build) costs besides gold.</summary>
        public static Dictionary<string, int> PayAt(IReadOnlyList<UpgradeEdit> upgrades, int level) =>
            level >= 1 && level <= (upgrades?.Count ?? 0) ? upgrades[level - 1]?.Pay : null;

        /// <summary>How many of a drop an enemy leaves, for a roll in [0, 1).</summary>
        public static int Rolled(DropDef d, double roll) => roll < (d.Chance ?? 1) ? d.Amount ?? 1 : 0;

        /// <summary>A boost's length: null = until dawn, else seconds.</summary>
        public static double? Seconds(BoostDef b) => b.For?.Type is JTokenType.Integer or JTokenType.Float ? (double)b.For : null;
    }

    /// <summary>The offline checks (palace_logic.py mirrors them).</summary>
    public static class ResourceValidator
    {
        public static void Check(DesignPack pack, Action<string, string> error, Action<string, string> warn, Action<string, string> checkImage)
        {
            // Units and wave sets are shared between levels: a drop needs one level of the pack that knows it. A
            // library item checked on its own has no levels, and nothing to say.
            var declared = new HashSet<string>((pack.Levels ?? []).SelectMany(Ids), StringComparer.Ordinal);
            bool anyLevel = (pack.Levels?.Count ?? 0) > 0;
            void Drops(List<DropDef> drops, string p)
            {
                for (int i = 0; i < (drops?.Count ?? 0); i++)
                {
                    var d = drops[i];
                    string dp = $"{p}[{i}]";
                    if (string.IsNullOrEmpty(d?.Resource)) { error(dp + ".resource", "needs a resource's id"); continue; }
                    if (anyLevel && !declared.Contains(d.Resource))
                        warn(dp + ".resource", $"no level in this pack declares the resource \"{d.Resource}\" (logic.resources), so nothing drops");
                    if (d.Amount is < 1 or > 100) error(dp + ".amount", "must be between 1 and 100");
                    if (d.Chance is double c && !(c > 0 && c <= 1)) error(dp + ".chance", "must be above 0 and at most 1");
                }
            }
            void Icon(string icon, string ip)
            {
                if (icon == null) return;
                if (icon.StartsWith("asset:")) checkImage(icon, ip);
                else if (ResourceIcons.Find(icon) == null) error(ip, $"no icon \"{icon}\" (built in: {string.Join(", ", ResourceIcons.Names)}; or \"asset:<key>\")");
            }
            for (int i = 0; i < (pack.Units?.Count ?? 0); i++) Drops(pack.Units[i]?.Drops, $"units[{i}].drops");
            for (int i = 0; i < (pack.WaveSets?.Count ?? 0); i++)
                for (int n = 0; n < (pack.WaveSets[i]?.Nights?.Count ?? 0); n++)
                    for (int s = 0; s < (pack.WaveSets[i].Nights[n]?.Spawns?.Count ?? 0); s++)
                        Drops(pack.WaveSets[i].Nights[n].Spawns[s]?.Drops, $"waveSets[{i}].nights[{n}].spawns[{s}].drops");

            for (int i = 0; i < (pack.Levels?.Count ?? 0); i++)
            {
                var l = pack.Levels[i];
                if (l == null) continue;
                string p = $"levels[{i}]";
                var ids = new HashSet<string>(StringComparer.Ordinal);
                for (int r = 0; r < (l.Logic?.Resources?.Count ?? 0); r++)
                {
                    var res = l.Logic.Resources[r];
                    string rp = $"{p}.logic.resources[{r}]";
                    if (res == null) { error(rp, "is empty"); continue; }
                    if (!IsId(res.Id)) error(rp + ".id", "must be letters, digits and '_', starting with a letter (it is the level variable $id)");
                    else if (res.Id == "gold") error(rp + ".id", "gold is the game's own; pick another id");
                    else if (!ids.Add(res.Id)) error(rp + ".id", $"\"{res.Id}\" is used twice");
                    else if (l.Logic.Vars?.ContainsKey(res.Id) == true) error(rp + ".id", $"\"{res.Id}\" is also in logic.vars; a resource is its own variable (its start value is `start`)");
                    Icon(res.Icon, rp + ".icon");
                    if (res.Color != null && !ParamForms.TryParseColor(res.Color, out _, out _, out _, out _)) error(rp + ".color", $"\"{res.Color}\" isn't a colour (use {ParamForms.ColorHelp})");
                    if (res.Cap is < 1 or > 1000000) error(rp + ".cap", "must be between 1 and 1000000");
                    if (res.Start is < 0 or > 1000000) error(rp + ".start", "must be between 0 and 1000000");
                    else if (res.Start > res.Cap) error(rp + ".start", $"is above the cap ({res.Cap})");
                }

                void Map(Dictionary<string, int> map, string mp, int least, string gold)
                {
                    foreach (var kv in map ?? [])
                    {
                        if (kv.Key == "gold") error($"{mp}.gold", gold);
                        else if (!ids.Contains(kv.Key)) error($"{mp}.{kv.Key}", $"no resource \"{kv.Key}\" in this level (logic.resources)");
                        else if (kv.Value < least || kv.Value > 10000) error($"{mp}.{kv.Key}", $"must be between {least} and 10000");
                    }
                }
                void Upgrades(List<UpgradeEdit> list, string up)
                {
                    for (int u = 0; u < (list?.Count ?? 0); u++)
                    {
                        Map(list[u]?.Pay, $"{up}[{u}].pay", 1, "gold goes in `cost`");
                        Map(list[u]?.Income, $"{up}[{u}].income", -10000, "a building's gold income is the game's own; list resources here");
                    }
                }
                for (int j = 0; j < (l.BuildSlots?.Edit?.Count ?? 0); j++) Upgrades(l.BuildSlots.Edit[j]?.Upgrades, $"{p}.buildSlots.edit[{j}].upgrades");
                for (int j = 0; j < (l.BuildSlots?.Add?.Count ?? 0); j++) Upgrades(l.BuildSlots.Add[j]?.Upgrades, $"{p}.buildSlots.add[{j}].upgrades");

                foreach (var kv in l.Logic?.Attach ?? [])
                {
                    var boosts = kv.Value?.Boosts;
                    if (boosts == null) continue;
                    string bp = $"{p}.logic.attach[\"{kv.Key}\"].boosts";
                    if (!(kv.Key == "castle" || kv.Key.StartsWith("slot:") || kv.Key.StartsWith("add:"))) error(bp, "boosts go on a building (slot:, add: or castle)");
                    if (boosts.Count > 4) error(bp, "at most 4 boosts (the game's choice popup shows 4)");
                    var boostIds = new HashSet<string>(StringComparer.Ordinal);
                    for (int b = 0; b < boosts.Count; b++)
                    {
                        var x = boosts[b];
                        string xp = $"{bp}[{b}]";
                        if (string.IsNullOrEmpty(x?.Id) || !boostIds.Add(x.Id)) { error(xp + ".id", "each boost needs its own id"); if (x == null) continue; }
                        if (string.IsNullOrEmpty(x.Status)) error(xp + ".status", "needs the status it gives the building");
                        else if (pack.Statuses?.Any(s => s?.Id == x.Status) != true) error(xp + ".status", $"no status \"{x.Status}\" in this pack");
                        if (x.Cost is < 0 or > 10000) error(xp + ".cost", "must be between 0 and 10000");
                        Map(x.Pay, xp + ".pay", 1, "gold goes in `cost`");
                        Icon(x.Icon, xp + ".icon");
                        if (ResourceMath.Seconds(x) is double sec) { if (sec < 1 || sec > 3600) error(xp + ".for", "must be \"night\" or 1 to 3600 seconds"); }
                        else if (x.For != null && !(x.For.Type == JTokenType.String && (string)x.For == ResourceMath.Night)) error(xp + ".for", "must be \"night\" or 1 to 3600 seconds");
                    }
                }
            }
        }

        public static IEnumerable<string> Ids(LevelDef l) => (l?.Logic?.Resources ?? []).Where(r => r?.Id != null).Select(r => r.Id);

        private static bool IsId(string s) => !string.IsNullOrEmpty(s) && s.Length <= 32 && (char.IsLetter(s[0]) && s[0] < 128) && s.All(c => c < 128 && (char.IsLetterOrDigit(c) || c == '_'));
    }
}
