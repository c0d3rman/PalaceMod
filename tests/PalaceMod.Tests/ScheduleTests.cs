using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using PalaceMod.Builder.Logic;
using PalaceMod.Builder.Model;
using PalaceMod.Builder.Model.Logic;

namespace PalaceMod.Tests
{
    /// <summary>`schedule`: the timeline, editing it cell by cell, its checks, and the rules it runs as.</summary>
    public static class ScheduleTests
    {
        private const string Span = """
            { "id": "span", "kind": "prop", "pos": [0, 0, 0], "body": { "box": [14, 18], "walkable": true },
              "mover": { "pose": { "sunk": { "offset": [0, -8, 0] }, "up": { "offset": [0, 0, 0] } } } }
            """;

        private static ScheduledObject Obj(string schedule, string json = "{ \"id\": \"x\", \"kind\": \"prop\", \"pos\": [0,0,0] }", string key = null)
        {
            var o = JObject.Parse(json);
            o["schedule"] = JArray.Parse(schedule);
            return ScheduleTimeline.Describe(key ?? "place:" + o["id"], (string)o["id"], o, null);
        }

        private static string Words(ScheduledObject o, int nights) => string.Join(" ", ScheduleTimeline.Timeline(o, nights).Select(s => ScheduleTimeline.Word(o, s)));

        public static void MomentsAndRepeats()
        {
            // The contract's example: sunk at the dawn after 3, back on before 7, off after 4, 6, 8, 10.
            var o = Obj("""[ { "afterNight": 3, "do": "sunk" }, { "beforeNight": 7, "do": "enable" }, { "every": 2, "from": 4, "until": 10, "do": "disable" } ]""", Span);
            Assert.Equal("up up up sunk off off sunk sunk off off off off", Words(o, 12), "every entry at its moment; a dawn runs before the day");
            Assert.Equal("off on off on off", Words(Obj("""[ { "beforeNight": 1, "do": "disable" }, { "every": 1, "from": 1, "do": "toggle" } ]"""), 5), "toggle each dawn");
            Assert.Equal("on on off", Words(Obj("""[ { "every": 2, "do": "disable" } ]"""), 3), "from defaults to every");
            Assert.Equal("gone gone", string.Join(" ", ScheduleTimeline.Timeline(Obj("""[ { "beforeNight": 2, "do": "destroy" }, { "beforeNight": 3, "do": "enable" } ]"""), 3).Skip(1).Select(s => s.Gone ? "gone" : "there")), "destroyed for good");
        }

        /// <summary>The same cases agent-kit/palace_schedule.py's tests read, so the two timelines agree.</summary>
        public static void SharedTimelines()
        {
            foreach (var c in JArray.Parse(System.IO.File.ReadAllText(LogicTests.RepoFile("tests/schedule-timelines.json"))).OfType<JObject>())
            {
                var o = ScheduleTimeline.Objects((JObject)c["pack"], (JObject)c["level"])[0];
                Assert.Equal((string)c["words"], Words(o, 10), c["name"].ToString());
                Assert.Equal((string)c["when"], string.Join("; ", o.Entries.OfType<JObject>().Select(ScheduleTimeline.When)), c["name"].ToString());
            }
        }

        public static void PosesDocksPhasesAndSignals()
        {
            var ferry = Obj("""[ { "afterNight": 1, "do": "south" }, { "afterNight": 2, "do": "horn" }, { "afterNight": 3, "do": "rage" } ]""",
                """{ "id": "f", "pos": [0,0,0], "mover": { "docks": { "north": {}, "south": {} }, "at": "north" }, "phases": [ { "id": "rage" } ] }""");
            Assert.Equal("north south south rage", Words(ferry, 4));
            Assert.Equal("horn", ScheduleTimeline.StateAt(ferry, 3).Signals.Single(), "anything else is a signal, sent once");
            Assert.Equal(0, ScheduleTimeline.StateAt(ferry, 4).Signals.Count);
            Assert.Equal("south", ScheduleTimeline.StateAt(ferry, 4).At, "a phase doesn't move it");
        }

        public static void AnIfIsMarked()
        {
            var o = Obj("""[ { "beforeNight": 2, "do": "disable", "if": "$x > 1" }, { "beforeNight": 4, "do": "enable" } ]""");
            Assert.Equal("False True True True", string.Join(" ", ScheduleTimeline.Timeline(o, 4).Select(s => s.Conditional.ToString())));
        }

        public static void TemplatesAndPlacesMerge()
        {
            var pack = JObject.Parse("""{ "entities": [ { "id": "gate", "kind": "prop", "schedule": [ { "beforeNight": 2, "do": "disable" } ] } ] }""");
            var level = JObject.Parse("""{ "logic": { "places": [ { "id": "a", "entity": "gate", "pos": [0,0] }, { "id": "b", "entity": "gate", "pos": [1,0], "active": false, "schedule": [ { "beforeNight": 3, "do": "enable" } ] } ], "attach": { "line:West": { "schedule": [ { "beforeNight": 5, "do": "enable" } ] } } } }""");
            var all = ScheduleTimeline.Objects(pack, level);
            Assert.Equal("on off off", Words(all[0], 3), "the template's schedule");
            Assert.Equal("off off on", Words(all[1], 3), "the place's own replaces it, and active: false starts it off");
            Assert.True(all[2].IsLine && all[2].Label == "West", "an attached line");
        }

        private static ScheduledObject With(ScheduledObject o, JArray entries) => ScheduleTimeline.Describe(o.Key, o.Id, Merge(o.Def, entries), null);
        private static JObject Merge(JObject def, JArray entries) { var d = (JObject)def.DeepClone(); d["schedule"] = entries; return d; }

        public static void EditingCells()
        {
            var o = Obj("[]", Span);
            o = With(o, ScheduleEdit.Set(o, 4, "sunk"));
            Assert.Equal("up up up sunk sunk", Words(o, 5));
            o = With(o, ScheduleEdit.Set(o, 5, "up"));
            Assert.Equal("up up up sunk up up", Words(o, 6));
            o = With(o, ScheduleEdit.Set(o, 2, "disable", onlyThatNight: true));
            Assert.Equal("up off up sunk up", Words(o, 5), "one night only");
            o = With(o, ScheduleEdit.Set(o, 4, "up"));
            Assert.Equal("up off up up up", Words(o, 5), "back to what the night before had: the change is gone");
            Assert.True(!o.Entries.Any(e => (string)e["do"] == "sunk"), "no entry left for it");
            o = With(o, ScheduleEdit.Set(o, 2, "sunk"));
            Assert.Equal("up sunk sunk sunk up", Words(o, 5), "a pose on a night it was off switches it on: " + o.Entries.ToString(Newtonsoft.Json.Formatting.None));
        }

        public static void EditingARepeatKeepsItsOtherNights()
        {
            var o = Obj("""[ { "every": 2, "from": 1, "until": 9, "do": "toggle" } ]""");
            Assert.Equal("on off off on on off off on on off", Words(o, 10));
            o = With(o, ScheduleEdit.NoChange(o, 6));
            Assert.Equal("on off off on on on on off off on", Words(o, 10));
            Assert.Equal("""[{"every":2,"from":1,"until":3,"do":"toggle"},{"every":2,"from":7,"until":9,"do":"toggle"}]""", o.Entries.ToString(Newtonsoft.Json.Formatting.None));
            o = With(o, ScheduleEdit.NoChange(o, 8));
            Assert.Equal("""{"afterNight":9,"do":"toggle"}""", o.Entries[1].ToString(Newtonsoft.Json.Formatting.None), "a repeat of one night is an afterNight");
        }

        public static void EveryCellEditGivesWhatWasAsked()
        {
            var rnd = new Random(5);
            string[] all = ["enable", "disable", "sunk", "up"];
            for (int round = 0; round < 400; round++)
            {
                var o = Obj("[]", Span);
                for (int step = 0; step < 8; step++)
                {
                    int n = rnd.Next(1, 9);
                    string what = all[rnd.Next(4)];
                    bool only = rnd.Next(2) == 0;
                    var before = ScheduleTimeline.Timeline(o, 10);
                    var next = With(o, ScheduleEdit.Set(o, n, what, only));
                    var now = ScheduleTimeline.Timeline(next, 10);
                    string where = $"{what} on {n}{(only ? " only" : "")}: {o.Entries} -> {next.Entries}";
                    Assert.True(what switch { "enable" => now[n - 1].On, "disable" => !now[n - 1].On, _ => now[n - 1].On && now[n - 1].At == what }, where);
                    for (int k = 1; k < n; k++) Assert.True(now[k - 1].SameAs(before[k - 1]), "earlier nights keep their state: " + where);
                    if (only) for (int k = n + 1; k <= 10; k++) Assert.True(now[k - 1].SameAs(before[k - 1]), $"night {k} keeps its state: " + where);
                    o = next;
                }
            }
        }

        // ---- checks ----------------------------------------------------------------------------------------------------

        private static List<string> Issues(string logic, string nights = "[{},{},{},{}]")
        {
            var issues = new List<ValidationIssue>();
            var pack = PackSerializer.Read("""
                { "format": "palace-builder", "version": 3, "id": "a.p", "name": "p", "waveSets": [ { "id": "w", "host": "Nordfels", "nights": NIGHTS } ],
                  "levels": [ { "id": "l", "host": "Nordfels", "waveSet": "w", "logic": LOGIC } ] }
                """.Replace("NIGHTS", nights).Replace("LOGIC", logic), issues);
            LogicValidator.Validate(pack, null, issues);
            return issues.Where(i => i.Path != null && i.Path.Contains("schedule")).Select(i => $"{i.Severity} {i.Path}: {i.Message}").ToList();
        }

        public static void Checks()
        {
            string Place(string schedule) => """{ "places": [ { "id": "span", "kind": "prop", "pos": [0,0,0], "mover": { "pose": { "sunk": {} } }, "schedule": SCHEDULE } ] }""".Replace("SCHEDULE", schedule);
            Assert.Equal("", string.Join("\n", Issues(Place("""[ { "afterNight": 3, "do": "sunk" }, { "every": 2, "from": 1, "until": 3, "do": "toggle", "if": "night > 1" }, { "beforeNight": 1, "do": "stop" } ]"""))), "a good schedule");
            void Has(string schedule, string text) { var l = Issues(Place(schedule)); Assert.True(l.Any(x => x.Contains(text)), $"{schedule}: \"{text}\" in [{string.Join("; ", l)}]"); }
            Has("""[ { "do": "sunk" } ]""", "exactly one of");
            Has("""[ { "afterNight": 1, "beforeNight": 2, "do": "sunk" } ]""", "exactly one of");
            Has("""[ { "afterNight": 1 } ]""", "needs what to do");
            Has("""[ { "afterNight": 4, "do": "sunk" } ]""", "never runs");
            Has("""[ { "beforeNight": 0, "do": "sunk" } ]""", "count from 1");
            Has("""[ { "every": 0, "do": "sunk" } ]""", "1 or more");
            Has("""[ { "every": 2, "from": 5, "until": 4, "do": "sunk" } ]""", "it never runs");
            Has("""[ { "afterNight": 1, "do": "sunken" } ]""", "nothing here answers \"sunken\"");
            Has("""[ { "afterNight": 1, "do": "sunk", "if": "night +" } ]""", ".if");
        }

        public static void AClosedLineWithEnemies()
        {
            var l = Issues("""{ "attach": { "line:West": { "schedule": [ { "beforeNight": 1, "do": "disable" }, { "beforeNight": 3, "do": "enable" } ] } } }""",
                """[ { "spawns": [ { "unit": "E Melee", "count": 2, "line": "East" } ] }, { "spawns": [ { "unit": "E Melee", "count": 2, "line": "West" } ] }, { "spawns": [ { "unit": "E Melee", "count": 2, "line": "West" } ] } ]""");
            Assert.True(l.Count == 1 && l[0].Contains("night 2 sends enemies from West"), string.Join("; ", l));
        }

        public static void SurvivesThePackFormat()
        {
            var pack = PackSerializer.Read("""{ "format": "palace-builder", "version": 3, "id": "a.p", "name": "p", "levels": [ { "id": "l", "host": "Nordfels", "logic": { "places": [ { "id": "a", "kind": "prop", "pos": [0,0,0], "schedule": [ { "afterNight": 3, "do": "sunk", "note": "kept" } ] } ] } } ] }""", null);
            var s = JObject.Parse(PackSerializer.WriteCompact(pack)).SelectToken("levels[0].logic.places[0].schedule[0]");
            Assert.Equal("""{"afterNight":3,"do":"sunk","note":"kept"}""", s.ToString(Newtonsoft.Json.Formatting.None));
        }

        // ---- running ---------------------------------------------------------------------------------------------------

        private static LogicWorld World(FakeGame game, string rules = "[]")
        {
            var w = new LogicWorld();
            LogicWorld.Current = w;
            LogicServices.Game = game;
            LogicServices.Factory = new FakeFactory();
            w.Load(JObject.Parse("""{ "vars": { "seen": "'?'", "n": 0 }, "rules": RULES }""".Replace("RULES", rules)), [], null, null, "level");
            return w;
        }

        private static LogicEntity Add(LogicWorld w, string json)
        {
            var p = JObject.Parse(json);
            var e = w.Describe(null, p, (string)p["id"], null, null);
            w.Add(e);
            return e;
        }

        private static void Dawn(LogicWorld w, FakeGame g, int ended)
        {
            g.Night = ended + 1;
            w.ScheduleNight = g.Night;
            w.Raise("dawn", w.Level, null, ended, null, null);
            w.Raise("day", w.Level, null, ended + 1, null, null);
            w.Tick(0.1);
        }

        public static void RunsWhileItsObjectIsOff()
        {
            var g = new FakeGame();
            var w = World(g, """[ { "when": "dawn", "do": [ { "do": "setVar", "name": "$seen", "value": "@gate.enabled ? 'on' : 'off'" } ] } ]""");
            var e = Add(w, """{ "id": "gate", "schedule": [ { "beforeNight": 1, "do": "disable" }, { "afterNight": 2, "do": "enable" }, { "beforeNight": 4, "do": "bell" } ], "rules": [ { "when": { "on": "signal", "name": "bell" }, "do": [ { "do": "addVar", "name": "$n" } ] } ] }""");
            w.BeginLevel();
            w.Tick(0.1);
            Assert.True(!e.Enabled, "off from the start");
            Dawn(w, g, 1);
            Assert.True(!e.Enabled, "still off on night 2");
            Assert.Equal("off", w.GetVar(w.Level, "seen").Str);
            Dawn(w, g, 2);
            Assert.True(e.Enabled, "an object that's off switches itself on");
            Assert.Equal("on", w.GetVar(w.Level, "seen").Str, "the level's dawn rules see it already");
            Dawn(w, g, 3);
            Assert.Equal(1.0, w.GetVar(w.Level, "n").Num, "any other name is a signal its rules hear");
        }

        public static void CatchesUpAndKeepsItsStateInASave()
        {
            const string gate = """{ "id": "gate", "schedule": [ { "beforeNight": 2, "do": "disable" }, { "afterNight": 3, "do": "enable" }, { "beforeNight": 5, "do": "disable", "if": "false" }, { "beforeNight": 3, "do": "bell" } ], "rules": [ { "when": { "on": "signal", "name": "bell" }, "do": [ { "do": "addVar", "name": "$n" } ] } ] }""";
            var g = new FakeGame { Night = 3 };
            var w = World(g);
            var e = Add(w, gate);
            w.BeginLevel(3);
            w.Tick(0.1);
            Assert.True(!e.Enabled, "a run that starts on night 3 has night 2's change");
            Assert.Equal(0.0, w.GetVar(w.Level, "n").Num, "but not its signals");
            var saved = w.Capture();
            w.CatchUpSchedules(5);
            Assert.True(e.Enabled, "nights passed over: on after 3, and the false condition kept it on");

            var w2 = World(g);
            var e2 = Add(w2, gate);
            bool switched = false;
            LogicActions.RegisterInput("disable", (x, _) => { if (x == e2) switched = w2.Restoring; return false; });
            w2.Restore(saved);
            w2.SettleSchedules(3);
            Assert.True(!e2.Enabled && switched, "restored off, and its body told so");
            Assert.Equal(3, w2.ScheduleNight);
            Dawn(w2, g, 3);
            Assert.True(e2.Enabled, "and it goes on from there");
        }
    }
}
