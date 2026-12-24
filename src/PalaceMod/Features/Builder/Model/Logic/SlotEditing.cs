using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

/*
    What the Studio's building editor works with (Studio/Buildings): the buildings "New building" starts from, the
    looks a building can have (before it's built, built, after each level or choice) and the level or choice a path
    names. Plain data, no Unity.
*/
namespace PalaceMod.Builder.Model.Logic
{
    public static class SlotEditing
    {
        // ---- Levels and choices -----------------------------------------------------------------------------------

        public static string LevelPath(int level) => $"levels[{level}]";
        public static string ChoicePath(int level, int choice) => $"levels[{level}].choices[{choice}]";

        /// <summary>The indexes in "levels[1]" or "levels[1].choices[0]" (choice -1 for a level); null for anything else.</summary>
        public static (int Level, int Choice)? Indexes(string path)
        {
            var parts = (path ?? "").Split('.');
            if (parts.Length is < 1 or > 2 || Index(parts[0], "levels") is not int level) return null;
            if (parts.Length == 1) return (level, -1);
            return Index(parts[1], "choices") is int choice ? (level, choice) : null;
        }

        private static int? Index(string part, string name) =>
            part.StartsWith(name + "[", StringComparison.Ordinal) && part.EndsWith("]", StringComparison.Ordinal)
            && int.TryParse(part.Substring(name.Length + 1, part.Length - name.Length - 2), out int i) && i >= 0 ? i : null;

        /// <summary>The level or choice a path names, or null.</summary>
        public static SlotStep StepAt(SlotTemplateDef t, string path)
        {
            if (Indexes(path) is not var (l, c) || t?.Levels == null || l >= t.Levels.Count) return null;
            var level = t.Levels[l];
            if (c < 0) return level;
            return level?.Choices != null && c < level.Choices.Count ? level.Choices[c] : null;
        }

        /// <summary>"Build", "Level 2: Bigger saw", "Level 2 › Fire pit".</summary>
        public static string StepLabel(SlotTemplateDef t, string path)
        {
            if (Indexes(path) is not var (l, c) || StepAt(t, path) is not { } step) return path;
            string level = l == 0 ? "Build" : "Level " + (l + 1);
            if (step is SlotChoiceDef choice) return level + " › " + (choice.Label ?? choice.Id ?? "choice " + (c + 1));
            return string.IsNullOrWhiteSpace((step as SlotLevelDef)?.Name) ? level : level + ": " + ((SlotLevelDef)step).Name;
        }

        // ---- Looks --------------------------------------------------------------------------------------------------

        public const string Empty = "empty", Built = "built";

        public sealed class Spot
        {
            /// <summary>"empty", "built", or the path of a level or choice.</summary>
            public string Path;
            public string Label;
            /// <summary>The level it's shown at (0: not built yet) and the choices made on the way.</summary>
            public int Level;
            public List<int> Picks = [];
        }

        /// <summary>Every state of a building that can have a look of its own, in order.</summary>
        public static List<Spot> Spots(SlotTemplateDef t)
        {
            var list = new List<Spot> { new() { Path = Empty, Label = "Not built yet" }, new() { Path = Built, Label = "Built", Level = 1 } };
            var levels = t?.Levels ?? [];
            for (int l = 0; l < levels.Count && l < SlotTemplates.MaxLevels; l++)
            {
                if (levels[l] == null) continue;
                // The first level's look is the building's own unless an author gave it another by hand.
                if (l > 0 || levels[l].Visual is { Count: > 0 }) list.Add(new Spot { Path = LevelPath(l), Label = StepLabel(t, LevelPath(l)), Level = l + 1 });
                for (int c = 0; c < (levels[l].Choices?.Count ?? 0); c++)
                    list.Add(new Spot { Path = ChoicePath(l, c), Label = StepLabel(t, ChoicePath(l, c)), Level = l + 1, Picks = [.. Enumerable.Repeat(0, l), c] });
            }
            return list;
        }

        /// <summary>The look a spot has of its own (null: it keeps the one before).</summary>
        public static List<VisualsDef> Look(SlotTemplateDef t, string path) => path switch
        {
            Empty => t?.Empty?.Visual,
            Built => t?.Visual,
            _ => StepAt(t, path)?.Visual,
        };

        /// <summary>Gives a spot a look; null or an empty list takes it away.</summary>
        public static void SetLook(SlotTemplateDef t, string path, List<VisualsDef> look)
        {
            if (look is { Count: 0 }) look = null;
            if (path == Built) t.Visual = look;
            else if (path == Empty)
            {
                if (look != null) (t.Empty ??= new SlotEmptyDef()).Visual = look;
                else if (t.Empty != null)
                {
                    t.Empty.Visual = null;
                    if (t.Empty.Extra is not { Count: > 0 }) t.Empty = null;
                }
            }
            else if (StepAt(t, path) is { } step) step.Visual = look;
        }

        // ---- Amounts ------------------------------------------------------------------------------------------------

        /// <summary>A price or an income by resource with one amount changed (0: taken out): a plain number when only gold
        /// is left, else { "gold": 1, "wood": 2 }; null when nothing is left. A `pay` list keeps its form.</summary>
        public static JToken WithAmount(JToken now, string name, int amount)
        {
            if (now is JArray list)
            {
                var copy = (JArray)list.DeepClone();
                var item = copy.OfType<JObject>().FirstOrDefault(o => ((string)o["var"])?.TrimStart('$') == name);
                if (amount <= 0) item?.Remove();
                else if (item != null) item["amount"] = amount;
                else copy.Add(new JObject { ["var"] = "$" + name, ["amount"] = amount });
                return copy.Count == 0 ? null : copy;
            }
            var o = now is JObject had ? (JObject)had.DeepClone() : new JObject();
            if (now is JValue v && v.Type is JTokenType.Integer or JTokenType.Float) o["gold"] = v.DeepClone();
            string key = o.Property("$" + name) != null ? "$" + name : name;
            if (amount == 0) o.Remove(key);
            else o[key] = amount;
            if (!o.Properties().Any()) return null;
            return o.Count == 1 && o["gold"] != null ? o["gold"] : o;
        }

        // ---- New buildings --------------------------------------------------------------------------------------------

        public sealed class Starter
        {
            public string Id, Label, Description;
            /// <summary>Mesh names to try for its look, in order.</summary>
            public string[] Meshes;
            /// <summary>How big its model is made, in metres.</summary>
            public float Size;
        }

        public static readonly Starter[] Starters =
        [
            new() { Id = "building", Label = "Building", Description = "Pays gold each dawn, with one upgrade.", Meshes = ["Defense Tower lvl 1", "House", "Hut"], Size = 5f },
            new() { Id = "clearing", Label = "Something to clear", Description = "Blocks the way until the king pays to have it cleared, over two days.", Meshes = ["Rock A", "Rock", "Stone"], Size = 6f },
            new() { Id = "trap", Label = "Trap", Description = "Enemies walk over it and get hurt; its upgrade is a choice of two.", Meshes = ["Stepping Stone", "Icicle Sharp", "Rock"], Size = 4f },
            new() { Id = "tunnel", Label = "Paired tunnel", Description = "Two ends bought as one: the king walks in at one and out at the other.", Meshes = ["Totend Gate Segment", "Gate", "Rock A"], Size = 4f },
            new() { Id = "workshop", Label = "Workshop", Description = "Built once, then used again and again for a price.", Meshes = ["Defense Tower lvl 1", "House", "Hut"], Size = 5f },
        ];

        public static Starter FindStarter(string id) => Array.Find(Starters, s => s.Id == id);

        /// <summary>A new building of a kind. <paramref name="look"/>: its model (null: none).</summary>
        public static SlotTemplateDef Make(string starter, string id, string name, VisualsDef look)
        {
            var t = new SlotTemplateDef { Id = id, Name = name };
            var looks = look != null ? new List<VisualsDef> { look } : null;
            switch (starter)
            {
                case "clearing":
                    t.Empty = new SlotEmptyDef { Visual = looks };
                    t.Levels = [new SlotLevelDef { Name = "Clear it", Cost = 3, Days = 2, Gone = true }];
                    break;
                case "trap":
                    t.Visual = looks;
                    t.Body = new SlotBodyDef { Box = [5f, 5f], Height = 1f, Solid = false };
                    t.Vars = new Dictionary<string, JToken> { ["damage"] = 5, ["push"] = false };
                    t.Levels =
                    [
                        new SlotLevelDef { Cost = 2 },
                        new SlotLevelDef
                        {
                            Cost = 4,
                            Choices =
                            [
                                new SlotChoiceDef { Id = "sharp", Label = "Sharper", Icon = "skull", Description = "Three times the damage.", Do = [Set("damage", 15)], Undo = [Set("damage", 5)] },
                                new SlotChoiceDef { Id = "heavy", Label = "Knocks back", Icon = "bolt", Description = "Pushes enemies off it.", Do = [Set("push", true)], Undo = [Set("push", false)] },
                            ],
                        },
                    ];
                    t.Rules =
                    [
                        Rule("{ \"note\": \"hurts what stands on it\", \"when\": { \"on\": \"every\", \"seconds\": 1 }, \"if\": \"self.level > 0 and count('enemy', 3) > 0\", " +
                             "\"do\": [ { \"do\": \"damage\", \"target\": \"all('enemy', 3)\", \"amount\": \"=self.$damage\" }, " +
                             "{ \"do\": \"if\", \"cond\": \"self.$push\", \"then\": [ { \"do\": \"push\", \"target\": \"all('enemy', 3)\", \"force\": 3, \"from\": \"self\" } ] } ] }"),
                    ];
                    break;
                case "tunnel":
                    t.Visual = looks;
                    t.Hp = 30;
                    t.Levels = [new SlotLevelDef { Cost = 4 }];
                    t.Pair = new SlotPairDef { Offset = [14f, 0f, 0f] };
                    break;
                case "workshop":
                    t.Visual = looks;
                    t.Vars = new Dictionary<string, JToken> { ["made"] = 0 };
                    t.Levels = [new SlotLevelDef { Cost = 4 }, new SlotLevelDef { Name = "Make one", Cost = 1, Repeat = 10, Do = [Add("made", 1)], Undo = [Add("made", -1)] }];
                    break;
                default:
                    t.Visual = looks;
                    t.Levels = [new SlotLevelDef { Cost = 3, Income = 1 }, new SlotLevelDef { Cost = 5, Income = 1, Hp = 10 }];
                    break;
            }
            return t;
        }

        private static ActionDef Set(string name, JToken value) => Action(new JObject { ["do"] = "setVar", ["name"] = name, ["value"] = value });
        private static ActionDef Add(string name, int value) => Action(new JObject { ["do"] = "addVar", ["name"] = name, ["value"] = value });
        private static ActionDef Action(JObject o) => o.ToObject<ActionDef>();
        private static RuleDef Rule(string json) => JObject.Parse(json).ToObject<RuleDef>();
    }
}
