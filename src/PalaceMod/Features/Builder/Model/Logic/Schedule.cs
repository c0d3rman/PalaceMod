using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/*
    `schedule` (docs/builder-primitives.md, section 1): things that change by themselves on set nights.

    An entry has a moment (afterNight, beforeNight, or every/from/until) and a `do`: enable, disable, toggle, destroy,
    a mover's pose or dock, a unit's phase, or any other text, which is sent as a signal. ScheduleTimeline works out an
    object's state on any night without playing; the runtime compiles the same entries to rules (Logic/Runtime/
    Schedules.cs). Everything here reads plain JSON, so a dock or a phase is known by its name wherever its block is
    typed. Pure: no Unity, compiled into the unit tests; agent-kit/palace_schedule.py is its Python port.
*/
namespace PalaceMod.Builder.Model.Logic
{
    /// <summary>One change on set nights. Exactly one of afterNight, beforeNight and every.</summary>
    public sealed class ScheduleDef
    {
        /// <summary>Runs at the dawn after this night.</summary>
        [JsonProperty("afterNight")] public int? AfterNight { get; set; }
        /// <summary>Runs at the start of the day before this night (1 = as the level starts).</summary>
        [JsonProperty("beforeNight")] public int? BeforeNight { get; set; }
        /// <summary>Repeats at the dawn after nights from, from + every, ... up to until.</summary>
        [JsonProperty("every")] public int? Every { get; set; }
        /// <summary>The first night of a repeat (default: every).</summary>
        [JsonProperty("from")] public int? From { get; set; }
        /// <summary>The last night a repeat may run after (default: no end).</summary>
        [JsonProperty("until")] public int? Until { get; set; }
        /// <summary>enable | disable | toggle | destroy, a pose, dock or phase of the object, or a signal's name.</summary>
        [JsonProperty("do")] public string Do { get; set; }
        /// <summary>A bool expression; the change is skipped while it's false.</summary>
        [JsonProperty("if")] public string If { get; set; }
        [JsonExtensionData] public IDictionary<string, JToken> Extra { get; set; }
    }

    public enum ScheduleEffect { Enable, Disable, Toggle, Destroy, Place, Phase, Signal }

    /// <summary>What an object is on one night: during it, and the day before it.</summary>
    public sealed class ScheduleState
    {
        public int Night;
        public bool On = true;
        /// <summary>Destroyed by an entry: nothing brings it back.</summary>
        public bool Gone;
        /// <summary>The pose or dock it's at; null = where it was placed.</summary>
        public string At;
        public string Phase;
        /// <summary>Other names sent since the night before (signals), in order.</summary>
        public List<string> Signals = [];
        /// <summary>Indices of the entries that run between the night before and this one.</summary>
        public List<int> Changes = [];
        /// <summary>An entry with an `if` had a part in this state: it's what holds when every `if` does.</summary>
        public bool Conditional;

        /// <summary>The same on/off, place and phase (what a player sees of it).</summary>
        public bool SameAs(ScheduleState o) => o != null && On == o.On && Gone == o.Gone && At == o.At && Phase == o.Phase;
        public ScheduleState Copy(int night) => new() { Night = night, On = On, Gone = Gone, At = At, Phase = Phase, Conditional = Conditional };
    }

    /// <summary>An object of a level that can have a schedule: a place or an attached object, with what it's made of.</summary>
    public sealed class ScheduledObject
    {
        /// <summary>"place:&lt;id&gt;" or an attach key ("slot:...", "line:...", "castle").</summary>
        public string Key;
        public string Id, Name;
        /// <summary>The place's or attach's fields over its template's.</summary>
        public JObject Def;
        public JArray Entries;
        public bool StartsOn = true;
        public string[] Poses = [], Docks = [], Phases = [];
        /// <summary>Phases with an `until`: they end by themselves, so they show only on the night they start.</summary>
        public string[] ShortPhases = [];
        /// <summary>The pose or dock it starts at (null: where it was placed, which is none of them).</summary>
        public string StartAt;

        public bool HasSchedule => Entries is { Count: > 0 };
        public bool IsPlace => Key.StartsWith("place:", StringComparison.Ordinal);
        public bool IsLine => Key.StartsWith("line:", StringComparison.Ordinal);
        public string Label => !string.IsNullOrEmpty(Name) ? Name : IsPlace ? Id : Key.Contains(':') ? Key.Substring(Key.IndexOf(':') + 1) : Key;
        /// <summary>Everything a `do` can name that shows in the timeline.</summary>
        public IEnumerable<string> States => Poses.Concat(Docks).Concat(Phases).Distinct();
    }

    public static class ScheduleTimeline
    {
        /// <summary>The nights the timeline looks at when a level has no nights of its own.</summary>
        public const int DefaultNights = 10;

        // ---- Entries -------------------------------------------------------------------------------------------------

        public static int? Int(JObject e, string field) => e?[field] is JValue v && v.Type is JTokenType.Integer or JTokenType.Float ? (int)Math.Round((double)e[field]) : null;

        public static string Do(JObject e) => e?["do"] is JValue { Type: JTokenType.String } v ? ((string)v).Trim() : null;

        /// <summary>Whether an entry runs between night - 1 and night, and whether at dawn (else at the day's start).</summary>
        public static bool Runs(JObject e, int night, out bool atDawn)
        {
            atDawn = true;
            if (Int(e, "afterNight") is int a) return a == night - 1 && night > 1;
            if (Int(e, "beforeNight") is int b) { atDawn = false; return b == night; }
            if (Int(e, "every") is int every && every > 0)
            {
                int after = night - 1, from = Int(e, "from") ?? every;
                return after >= 1 && after >= from && after <= (Int(e, "until") ?? int.MaxValue) && (after - from) % every == 0;
            }
            return false;
        }

        /// <summary>The entries (index) that run between night - 1 and night, in the order they run.</summary>
        public static IEnumerable<int> At(JArray entries, int night)
        {
            for (int pass = 0; pass < 2; pass++)
                for (int i = 0; i < (entries?.Count ?? 0); i++)
                    if (entries[i] is JObject e && Runs(e, night, out bool dawn) && dawn == (pass == 0)) yield return i;
        }

        public static ScheduleEffect Effect(ScheduledObject o, string name) => name switch
        {
            "enable" => ScheduleEffect.Enable,
            "disable" => ScheduleEffect.Disable,
            "toggle" => ScheduleEffect.Toggle,
            "destroy" => ScheduleEffect.Destroy,
            _ => Array.IndexOf(o.Docks, name) >= 0 || Array.IndexOf(o.Poses, name) >= 0 ? ScheduleEffect.Place
                : Array.IndexOf(o.Phases, name) >= 0 ? ScheduleEffect.Phase : ScheduleEffect.Signal,
        };

        /// <summary>An entry in words: "after night 3", "before night 7", "every 2 nights from 4 to 10".</summary>
        public static string When(JObject e)
        {
            if (Int(e, "afterNight") is int a) return $"after night {a}";
            if (Int(e, "beforeNight") is int b) return b == 1 ? "from the start" : $"before night {b}";
            if (Int(e, "every") is not int every) return "never";
            int from = Int(e, "from") ?? every;
            string step = every == 1 ? "every night" : $"every {every} nights";
            return $"{step} from {from}{(Int(e, "until") is int until ? $" to {until}" : "")}";
        }

        // ---- Objects -------------------------------------------------------------------------------------------------

        /// <summary>Every place and attached object of a level (pack and level as JSON), scheduled or not.</summary>
        public static List<ScheduledObject> Objects(JObject pack, JObject level)
        {
            var list = new List<ScheduledObject>();
            var logic = level?["logic"] as JObject;
            foreach (var place in (logic?["places"] as JArray ?? []).OfType<JObject>())
                if ((string)place["id"] is string id) list.Add(Describe($"place:{id}", id, place, Template(pack, (string)place["entity"])));
            foreach (var a in (logic?["attach"] as JObject ?? new JObject()).Properties())
                if (a.Value is JObject o) list.Add(Describe(a.Name, a.Name, o, null));
            return list;
        }

        private static JObject Template(JObject pack, string id)
        {
            if (id == null) return null;
            if (id.StartsWith("@@", StringComparison.Ordinal)) id = id.Substring(2);
            foreach (var list in new[] { "entities", "units" })
                foreach (var t in (pack?[list] as JArray ?? []).OfType<JObject>())
                    if ((string)t["id"] == id) return t;
            return null;
        }

        /// <summary>A place or attached object as a schedule sees it: its own fields over its template's.</summary>
        public static ScheduledObject Describe(string key, string id, JObject own, JObject template)
        {
            var def = template != null ? (JObject)template.DeepClone() : new JObject();
            foreach (var p in own.Properties()) def[p.Name] = p.Value.DeepClone();
            var mover = def["mover"] as JObject;
            var poses = mover?["pose"] as JObject ?? mover?["poses"] as JObject;
            var docks = mover?["docks"] as JObject;
            var o = new ScheduledObject
            {
                Key = key, Id = id, Def = def, Name = own["name"]?.Type == JTokenType.String ? (string)own["name"] : null,
                Entries = def["schedule"] as JArray,
                StartsOn = own["active"]?.Type != JTokenType.Boolean || (bool)own["active"],
                Poses = poses?.Properties().Select(p => p.Name).ToArray() ?? [],
                Docks = docks?.Properties().Select(p => p.Name).ToArray() ?? [],
                Phases = (def["phases"] as JArray)?.OfType<JObject>().Select(p => (string)p["id"]).Where(x => x != null).ToArray() ?? [],
            };
            o.ShortPhases = (def["phases"] as JArray)?.OfType<JObject>().Where(p => p["until"] is JObject { HasValues: true }).Select(p => (string)p["id"]).Where(x => x != null).ToArray() ?? [];
            if (o.Docks.Length > 0)
                o.StartAt = mover["at"]?.Type == JTokenType.String && Array.IndexOf(o.Docks, (string)mover["at"]) >= 0 ? (string)mover["at"]
                    : docks.Properties().FirstOrDefault(p => p.Value is JObject v && IsPlacement(v, own))?.Name ?? o.Docks[0];
            else if (o.Poses.Length > 0)
            {
                o.StartAt = poses.Properties().LastOrDefault(p => p.Value is JObject v && IsPlacement(v, own))?.Name;
                // A walkable mover with no pose at its placement is put in its first one (Walkables.Add).
                if (o.StartAt == null && Flag(def["body"]?["walkable"])) o.StartAt = o.Poses[0];
            }
            return o;
        }

        private static bool Flag(JToken t) => t?.Type == JTokenType.Boolean && (bool)t;

        private static double[] Numbers(JToken t) =>
            t is JArray a && a.Count >= 2 && a.All(x => x.Type is JTokenType.Integer or JTokenType.Float) ? a.Select(x => (double)x).ToArray() : null;

        /// <summary>A pose that leaves the object where (and turned as) it was placed.</summary>
        private static bool IsPlacement(JObject pose, JObject place)
        {
            double yaw = place["rotY"]?.Type is JTokenType.Integer or JTokenType.Float ? (double)place["rotY"] : 0;
            if (pose["rotY"]?.Type is JTokenType.Integer or JTokenType.Float && Math.Abs(Math.IEEERemainder((double)pose["rotY"] - yaw, 360)) >= 1) return false;
            if (Numbers(pose["pos"]) is { } p)
            {
                if (Numbers(place["pos"]) is not { } at) return false;
                double dy = p.Length == 3 && at.Length == 3 ? p[1] - at[1] : 0;
                double dx = p[0] - at[0], dz = p[^1] - at[^1];
                return dx * dx + dy * dy + dz * dz < 0.01;
            }
            return Numbers(pose["offset"]) is not { } off || off.Sum(v => v * v) < 0.01;
        }

        // ---- State ---------------------------------------------------------------------------------------------------

        /// <summary>The object's state on a night (1 = the first): from the start of the day before it to its end.</summary>
        public static ScheduleState StateAt(ScheduledObject o, int night) => Timeline(o, night)[^1];

        /// <summary>The object's state on nights 1..nights.</summary>
        public static List<ScheduleState> Timeline(ScheduledObject o, int nights)
        {
            var list = new List<ScheduleState>();
            var now = new ScheduleState { On = o.StartsOn, At = o.StartAt };
            for (int n = 1; n <= Math.Max(1, nights); n++)
            {
                now = now.Copy(n);
                if (Array.IndexOf(o.ShortPhases, now.Phase) >= 0) now.Phase = null;
                foreach (int i in At(o.Entries, n))
                {
                    var e = (JObject)o.Entries[i];
                    string name = Do(e);
                    if (string.IsNullOrEmpty(name)) continue;
                    now.Changes.Add(i);
                    if (now.Gone) continue;
                    var before = now.Copy(n);
                    Apply(now, Effect(o, name), name);
                    if (e["if"] != null && !now.SameAs(before)) now.Conditional = true;
                }
                list.Add(now);
            }
            return list;
        }

        private static void Apply(ScheduleState s, ScheduleEffect effect, string name)
        {
            switch (effect)
            {
                case ScheduleEffect.Enable: s.On = true; break;
                case ScheduleEffect.Disable: s.On = false; break;
                case ScheduleEffect.Toggle: s.On = !s.On; break;
                case ScheduleEffect.Destroy: s.On = false; s.Gone = true; break;
                case ScheduleEffect.Place: s.At = name; break;
                case ScheduleEffect.Phase: if (s.On) s.Phase = name; break;   // one that's off doesn't hear it
                default: s.Signals.Add(name); break;
            }
        }

        /// <summary>A cell of the timeline in a word or two: "on", "off", "gone", a pose, dock or phase.</summary>
        public static string Word(ScheduledObject o, ScheduleState s)
        {
            if (s.Gone) return "gone";
            if (!s.On) return "off";
            return s.Phase ?? s.At ?? "on";
        }

        /// <summary>How many nights a level (JSON) has: its own wave set's.</summary>
        public static int Nights(JObject pack, JObject level)
        {
            string id = (string)level?["waveSet"];
            foreach (var set in (pack?["waveSets"] as JArray ?? []).OfType<JObject>())
                if ((string)set["id"] == id && set["nights"] is JArray nights) return nights.Count;
            return 0;
        }

        /// <summary>The lines a night's enemies come from (their own `line`), in the wave set's order.</summary>
        public static HashSet<string> LinesUsed(JObject pack, JObject level, int night)
        {
            var used = new HashSet<string>(StringComparer.Ordinal);
            string id = (string)level?["waveSet"];
            foreach (var set in (pack?["waveSets"] as JArray ?? []).OfType<JObject>())
                if ((string)set["id"] == id && set["nights"] is JArray nights && night >= 1 && night <= nights.Count && nights[night - 1]?["spawns"] is JArray spawns)
                    foreach (var s in spawns.OfType<JObject>())
                        if ((string)s["line"] is string line && (s["count"] == null || (double)s["count"] > 0)) used.Add(line);
            return used;
        }
    }

    /// <summary>Editing a schedule cell by cell (the Studio's timeline): the entries that make night n what was asked.</summary>
    public static class ScheduleEdit
    {
        /// <summary>
        /// Makes the object `what` (enable, disable, a pose, dock, phase or signal) from night n on, until its next
        /// change; with onlyThatNight, only on night n (it goes back at the next). Entries of the same sort that ran at
        /// that moment are replaced; repeats keep their other nights. Returns the new list.
        /// </summary>
        public static JArray Set(ScheduledObject o, int night, string what, bool onlyThatNight = false)
        {
            var before = night > 1 ? ScheduleTimeline.StateAt(o, night - 1) : new ScheduleState { On = o.StartsOn, At = o.StartAt };
            var was = ScheduleTimeline.StateAt(o, night);
            var after = ScheduleTimeline.StateAt(o, night + 1);
            var effect = ScheduleTimeline.Effect(o, what);
            var list = Clear(o, night, effect);
            // A place or phase shows only while the object is on: asking for one switches it on too.
            if (effect is ScheduleEffect.Place or ScheduleEffect.Phase)
            {
                list = Clear(With(o, list), night, ScheduleEffect.Enable);
                if (!before.On) Add(list, night, "enable");
            }
            if (!AlreadyIs(before, effect, what)) Add(list, night, what);
            if (onlyThatNight && effect != ScheduleEffect.Signal)
            {
                // The next night keeps what it was: only what this edit changed is put back.
                var now = ScheduleTimeline.StateAt(With(o, list), night + 1);
                if (now.On != after.On) Add(list, night + 1, after.On ? "enable" : "disable");
                if (now.At != after.At && (after.At ?? was.At) is string at) Add(list, night + 1, at);
                if (now.Phase != after.Phase && after.Phase != null) Add(list, night + 1, after.Phase);
            }
            return Sorted(list);
        }

        /// <summary>Nothing changes before night n any more: it stays as the night before left it.</summary>
        public static JArray NoChange(ScheduledObject o, int night)
        {
            var list = o.Entries != null ? (JArray)o.Entries.DeepClone() : [];
            foreach (int i in ScheduleTimeline.At(o.Entries, night).OrderByDescending(i => i)) Without(list, i, night);
            return Sorted(list);
        }

        /// <summary>The entries without those of one sort (on/off, place, phase, or that signal) that run before night n.</summary>
        private static JArray Clear(ScheduledObject o, int night, ScheduleEffect effect)
        {
            var list = o.Entries != null ? (JArray)o.Entries.DeepClone() : [];
            foreach (int i in ScheduleTimeline.At(o.Entries, night).OrderByDescending(i => i))
                if (Sort(ScheduleTimeline.Effect(o, ScheduleTimeline.Do((JObject)o.Entries[i]))) == Sort(effect) && effect != ScheduleEffect.Signal)
                    Without(list, i, night);
            return list;
        }

        private static int Sort(ScheduleEffect e) => e switch
        {
            ScheduleEffect.Place => 1,
            ScheduleEffect.Phase => 2,
            ScheduleEffect.Signal => 3,
            _ => 0,
        };

        /// <summary>Drops entry i, or for a repeat only its run before night n (the rest stays as up to two repeats).</summary>
        private static void Without(JArray list, int i, int night)
        {
            var e = (JObject)list[i];
            if (e["afterNight"] != null || e["beforeNight"] != null) { list.RemoveAt(i); return; }
            int every = ScheduleTimeline.Int(e, "every") ?? 1, from = ScheduleTimeline.Int(e, "from") ?? every, at = night - 1;
            var later = (JObject)e.DeepClone();
            later["from"] = at + every;
            var earlier = (JObject)e.DeepClone();
            earlier["from"] = from;
            earlier["until"] = at - every;
            list.RemoveAt(i);
            if (at + every <= (ScheduleTimeline.Int(e, "until") ?? int.MaxValue)) list.Insert(i, Simple(later));
            if (at - every >= from) list.Insert(i, Simple(earlier));
        }

        /// <summary>A repeat that runs once is an afterNight.</summary>
        private static JObject Simple(JObject e)
        {
            int every = ScheduleTimeline.Int(e, "every") ?? 1, from = ScheduleTimeline.Int(e, "from") ?? every;
            if (ScheduleTimeline.Int(e, "until") is not int until || from + every <= until) return e;
            var one = new JObject { ["afterNight"] = from };
            foreach (var p in e.Properties()) if (p.Name is not ("every" or "from" or "until")) one[p.Name] = p.Value.DeepClone();
            return one;
        }

        private static bool AlreadyIs(ScheduleState s, ScheduleEffect effect, string what) => effect switch
        {
            ScheduleEffect.Enable => s.On,
            ScheduleEffect.Disable => !s.On,
            ScheduleEffect.Place => s.At == what,
            ScheduleEffect.Phase => s.Phase == what,
            _ => false,
        };

        private static void Add(JArray list, int night, string what) => list.Add(new JObject { ["beforeNight"] = night, ["do"] = what });

        private static ScheduledObject With(ScheduledObject o, JArray entries) => new()
        {
            Key = o.Key, Id = o.Id, Name = o.Name, Def = o.Def, Entries = entries, StartsOn = o.StartsOn, StartAt = o.StartAt,
            Poses = o.Poses, Docks = o.Docks, Phases = o.Phases,
        };

        /// <summary>By the night they (first) run, keeping the order of entries that run at the same moment.</summary>
        private static JArray Sorted(JArray list) => new(list.OrderBy(t => t is JObject e
            ? ScheduleTimeline.Int(e, "afterNight") * 2 + 1 ?? ScheduleTimeline.Int(e, "beforeNight") * 2
                ?? (ScheduleTimeline.Int(e, "from") ?? ScheduleTimeline.Int(e, "every") ?? 0) * 2 + 1
            : 0));
    }
}
