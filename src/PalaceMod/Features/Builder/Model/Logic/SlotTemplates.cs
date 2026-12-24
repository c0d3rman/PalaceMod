using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PalaceMod.Builder.Model.Logic
{
    /// <summary>
    /// What's worked out from a slot template (SlotTemplateDefs.cs), without Unity: the list of purchases the game's
    /// slot gets (a repeated level written out), which parts stand and which look shows at a level, and the logic a
    /// placed template brings along (Compile).
    /// </summary>
    public static class SlotTemplates
    {
        public const int MaxLevels = 10, MaxRepeat = 30, MaxChoices = 4, MaxDays = 30;
        public const float DefaultHp = 20f;

        /// <summary>The purchases in order: every level once, the last one `repeat` times.</summary>
        public static List<SlotLevelDef> Purchases(SlotTemplateDef t)
        {
            var list = (t?.Levels ?? []).Where(l => l != null).Take(MaxLevels).ToList();
            if (list.Count == 0) return list;
            var last = list[list.Count - 1];
            for (int i = 1; i < Math.Min(MaxRepeat, last.Repeat ?? 1); i++) list.Add(last);
            return list;
        }

        /// <summary>A placed building's own costs, one per level, for each of its purchases: the last level's goes for all
        /// its repeats.</summary>
        public static List<UpgradeEdit> PlacedCosts(SlotTemplateDef t, List<UpgradeEdit> costs)
        {
            int levels = Math.Min(MaxLevels, t?.Levels?.Count(l => l != null) ?? 0), all = Purchases(t).Count;
            if (costs == null || all <= levels || costs.Count != levels) return costs;
            return [.. costs, .. Enumerable.Repeat(costs[levels - 1], all - levels)];
        }

        /// <summary>The steps a slot has behind it at a level: each purchase's own fields, then its picked choice's.
        /// picks[i] is the branch taken at purchase i (missing = the first).</summary>
        public static IEnumerable<SlotStep> Steps(SlotTemplateDef t, int level, IReadOnlyList<int> picks)
        {
            var levels = Purchases(t);
            for (int i = 0; i < level && i < levels.Count; i++)
            {
                yield return levels[i];
                if (Pick(levels[i], picks != null && i < picks.Count ? picks[i] : 0) is { } c) yield return c;
            }
        }

        public static SlotChoiceDef Pick(SlotLevelDef l, int pick) =>
            l?.Choices is { Count: > 0 } cs ? cs[Math.Min(Math.Max(0, pick), cs.Count - 1)] : null;

        /// <summary>The look at a level (at least 1): the latest one given, else the template's.</summary>
        public static List<VisualsDef> Look(SlotTemplateDef t, int level, IReadOnlyList<int> picks)
        {
            var look = t?.Visual;
            foreach (var s in Steps(t, level, picks)) if (s.Visual is { Count: > 0 }) look = s.Visual;
            return look;
        }

        /// <summary>Whether nothing stands there at a level: its last purchase (or the choice made) says so.</summary>
        public static bool Gone(SlotTemplateDef t, int level, IReadOnlyList<int> picks)
        {
            var levels = Purchases(t);
            if (level < 1 || level > levels.Count) return false;
            var l = levels[level - 1];
            return (Pick(l, picks != null && level - 1 < picks.Count ? picks[level - 1] : 0)?.Gone ?? l.Gone) == true;
        }

        /// <summary>A part's name: its own, or "part&lt;n&gt;" (1-based) without one.</summary>
        public static string PartName(SlotTemplateDef t, int i) => t.Parts[i]?.Name is { Length: > 0 } n ? n : "part" + (i + 1);

        /// <summary>Indexes of the parts standing at a level. A part some step shows waits for it; the others stand from
        /// the start. Later steps win over earlier ones.</summary>
        public static List<int> Parts(SlotTemplateDef t, int level, IReadOnlyList<int> picks)
        {
            if (t?.Parts == null) return [];
            var waits = new HashSet<string>(AllSteps(t).SelectMany(s => s.Show ?? []), StringComparer.Ordinal);
            var on = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < t.Parts.Count; i++) if (!waits.Contains(PartName(t, i))) on.Add(PartName(t, i));
            foreach (var s in Steps(t, level, picks))
            {
                foreach (var n in s.Hide ?? []) on.Remove(n);
                foreach (var n in s.Show ?? []) on.Add(n);
            }
            return Enumerable.Range(0, t.Parts.Count).Where(i => t.Parts[i]?.Entity != null && on.Contains(PartName(t, i))).ToList();
        }

        /// <summary>Every level and choice of a template.</summary>
        public static IEnumerable<SlotStep> AllSteps(SlotTemplateDef t)
        {
            foreach (var l in t?.Levels ?? [])
            {
                if (l == null) continue;
                yield return l;
                foreach (var c in l.Choices ?? []) if (c != null) yield return c;
            }
        }

        // ---- Costs and income ----------------------------------------------------------------------------------

        /// <summary>An income as amounts by resource ("gold" and level variables).</summary>
        public static Dictionary<string, int> Income(JToken income)
        {
            var d = new Dictionary<string, int>(StringComparer.Ordinal);
            if (income is JValue v && IsNumber(v)) d["gold"] = (int)Math.Round((double)v);
            else if (income is JObject o)
                foreach (var p in o.Properties())
                    if (IsNumber(p.Value)) d[p.Name.TrimStart('$')] = (int)Math.Round((double)p.Value);
            return d;
        }

        /// <summary>A purchase's income: its own and its choice's, added up.</summary>
        public static Dictionary<string, int> Income(SlotLevelDef l, int pick)
        {
            var d = Income(l?.Income);
            foreach (var kv in Income(Pick(l, pick)?.Income)) d[kv.Key] = (d.TryGetValue(kv.Key, out int n) ? n : 0) + kv.Value;
            return d;
        }

        private static bool IsNumber(JToken t) => t?.Type is JTokenType.Integer or JTokenType.Float;

        /// <summary>A level's `pay` as a list of PayDef objects ({ "wood": 2 } is short for [{ "var": "$wood", "amount": 2 }]).</summary>
        public static JArray Pay(JToken pay)
        {
            if (pay is JArray a) return new JArray(a.OfType<JObject>().Select(x => x.DeepClone()));
            var list = new JArray();
            if (pay is JObject o)
                foreach (var p in o.Properties()) list.Add(new JObject { ["var"] = "$" + p.Name.TrimStart('$'), ["amount"] = p.Value.DeepClone() });
            return list;
        }

        // ---- The logic a placed template brings ------------------------------------------------------------------

        /// <summary>The signal a building gets when purchase n (1-based) is done, or taken back; the compiled `do` and
        /// `undo` rules hear it.</summary>
        public static string DoneSignal(int level, string choice) => "slot-done-" + level + (choice != null ? "-" + choice : "");
        public static string UndoneSignal(int level, string choice) => "slot-undone-" + level + (choice != null ? "-" + choice : "");

        /// <summary>
        /// Adds what each placed template says about behaviour to the level's logic.attach["add:&lt;id&gt;"] (made when
        /// missing): its vars, labels and rules, its purchases' `pay`, and their `do` and `undo` as rules. What the level
        /// writes there itself wins. Runs on the runtime's copy of the pack (LogicPack.Expand); `_src` keeps the path in
        /// the template for errors and the trace.
        /// </summary>
        public static void Compile(JObject pack)
        {
            var defs = new Dictionary<string, (JObject Json, int Index)>(StringComparer.Ordinal);
            if (pack?["slotTemplates"] is not JArray list) return;
            for (int i = 0; i < list.Count; i++)
                if (list[i] is JObject o && (string)o["id"] is { } id && !defs.ContainsKey(id)) defs[id] = (o, i);
            foreach (var level in (pack["levels"] as JArray ?? []).OfType<JObject>())
                foreach (var add in (level["buildSlots"]?["add"] as JArray ?? []).OfType<JObject>())
                {
                    if ((string)add["template"] is not { } id || !defs.TryGetValue(id, out var def) || (string)add["id"] is not { } slot) continue;
                    if (level["logic"] is not JObject logic) level["logic"] = logic = new JObject();
                    if (logic["attach"] is not JObject attach) logic["attach"] = attach = new JObject();
                    if (attach["add:" + slot] is not JObject a) attach["add:" + slot] = a = new JObject();
                    Merge(a, def.Json, $"slotTemplates[{def.Index}]");
                }
        }

        private static void Merge(JObject a, JObject t, string path)
        {
            if (t["vars"] is JObject vars)
            {
                if (a["vars"] is not JObject own) a["vars"] = own = new JObject();
                foreach (var p in vars.Properties()) own[p.Name] ??= p.Value.DeepClone();
            }
            if (t["labels"] is JArray labels)
                a["labels"] = new JArray((a["labels"] as JArray ?? []).Concat(labels).Select(l => (string)l).Distinct());

            var rules = new JArray();
            if (t["rules"] is JArray tr)
                for (int i = 0; i < tr.Count; i++)
                    if (tr[i].DeepClone() is JObject r) { r[Presets.SourceField] ??= $"{path}.rules[{i}]"; rules.Add(r); }

            var def = t.ToObject<SlotTemplateDef>();
            var purchases = Purchases(def);
            var pay = new JArray();
            for (int n = 0; n < purchases.Count; n++)
            {
                int at = Math.Min(n, def.Levels.Count(l => l != null) - 1);
                foreach (JObject item in Pay(purchases[n].Pay)) { item["level"] = n + 1; pay.Add(item); }
                Rules(purchases[n], n + 1, null, $"{path}.levels[{at}]");
                for (int c = 0; c < (purchases[n].Choices?.Count ?? 0); c++)
                    if (purchases[n].Choices[c] is { } choice) Rules(choice, n + 1, choice.Id, $"{path}.levels[{at}].choices[{c}]");
            }
            if (pay.Count > 0) a["pay"] = new JArray((a["pay"] as JArray ?? []).Concat(pay));
            if (rules.Count > 0) a["rules"] = new JArray(rules.Concat(a["rules"] as JArray ?? []));

            void Rules(SlotStep s, int level, string choice, string src)
            {
                Rule(s.Do, DoneSignal(level, choice), src);
                Rule(s.Undo, UndoneSignal(level, choice), src + " (undo)");
            }

            void Rule(List<ActionDef> actions, string signal, string src)
            {
                if (actions == null || actions.Count == 0) return;
                rules.Add(new JObject
                {
                    ["when"] = new JObject { ["on"] = "signal", ["name"] = signal },
                    ["do"] = JArray.FromObject(actions, Serializer),
                    [Presets.SourceField] = src,
                });
            }
        }

        private static readonly JsonSerializer Serializer = JsonSerializer.Create(new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore });

        // ---- Library ----------------------------------------------------------------------------------------------

        /// <summary>Levels of a pack that place a template (by name or id).</summary>
        public static List<string> UsedBy(DesignPack pack, string id) =>
            (pack?.Levels ?? []).Where(l => l?.BuildSlots?.Add?.Any(a => a?.Template == id) == true).Select(l => l.Name ?? l.Id).ToList();

        /// <summary>The other half of a placed pair: the add this one names, or the one that names it.</summary>
        public static BuildSlotAdd Partner(LevelDef level, BuildSlotAdd a)
        {
            var adds = level?.BuildSlots?.Add;
            if (a?.Id == null || a.Template == null || adds == null) return null;
            return adds.Find(x => x != null && x != a && x.Template != null && (a.Pair != null ? x.Id == a.Pair : x.Pair == a.Id));
        }
    }
}
