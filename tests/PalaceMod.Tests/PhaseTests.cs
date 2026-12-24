using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PalaceMod.Builder.Logic;
using PalaceMod.Builder.Model;
using PalaceMod.Builder.Model.Logic;

namespace PalaceMod.Tests
{
    /// <summary>Boss phases (Runtime/Phases.cs), and what the validator says about them.</summary>
    public static class PhaseTests
    {
        /// <summary>Which statuses are on, as phases put them there.</summary>
        private sealed class Statuses : IStatModifiers
        {
            public readonly List<string> On = [];
            public void Add(LogicEntity e, StatModifier m) { }
            public double Get(LogicEntity e, string stat) => double.NaN;
            public int Stacks(LogicEntity e, string status) => On.Count(s => s == status);
            public void ApplyStatus(LogicEntity e, string status, double? seconds, int stacks, LogicEntity source) { if (!On.Contains(status)) On.Add(status); }
            public void RemoveStatus(LogicEntity e, string status) => On.Remove(status);
            public JToken Capture(LogicEntity e) => null;
            public void Restore(LogicEntity e, JToken state) { }
        }

        private const string Log = """{ "do": "listAdd", "name": "$log", "value": "'""";
        private static string Say(string s) => Log + s + "'\" }";

        private static readonly string Boss = $$"""
            { "boss": { "rules": [ { "when": "phase", "do": [ { "do": "listAdd", "name": "$events", "value": "event.name" } ] } ],
              "phases": [
                { "id": "guard", "below": 0.75, "statuses": ["armoured"], "until": { "seconds": 5 }, "do": [{{Say("guard")}}], "exit": [{{Say("guard-out")}}] },
                { "id": "shell", "below": 0.5, "statuses": ["armoured", "still"], "until": { "hp": 0.6, "signal": "crack" }, "next": "rage", "do": [{{Say("shell")}}], "exit": [{{Say("shell-out")}}] },
                { "id": "rage", "statuses": ["fast"], "do": [{{Say("rage")}}, { "do": "wait", "seconds": 1 }, {{Say("rage-later")}}] } ] } }
            """;

        private static (LogicWorld w, LogicEntity e, FakeBody body, Statuses statuses) New(string templates = null)
        {
            var w = new LogicWorld();
            LogicWorld.Current = w;
            LogicServices.Factory = new FakeFactory();
            LogicServices.Game = new FakeGame();
            LogicServices.Spatial = null;
            LogicServices.Areas = null;
            var statuses = new Statuses();
            LogicServices.Stats = statuses;
            w.Load(JObject.Parse("""{ "vars": { "log": [], "events": [] } }"""), JObject.Parse(templates ?? Boss).Properties().Select(p => (p.Name, (JObject)p.Value)), null, null, "levels[0]");
            var e = Add(w, "one");
            w.BeginLevel();
            Run(w, 0.1);
            return (w, e, (FakeBody)e.Body, statuses);
        }

        private static LogicEntity Add(LogicWorld w, string id)
        {
            var e = w.Describe("boss", new JObject { ["entity"] = "boss", ["id"] = id }, id, "enemy", null);
            e.Body = new FakeBody();
            w.Add(e);
            return e;
        }

        private static void Run(LogicWorld w, double seconds) { for (int i = 0; i < (int)Math.Round(seconds * 60); i++) w.Tick(1.0 / 60); }

        private static void Hit(LogicWorld w, LogicEntity e, float to)
        {
            var b = (FakeBody)e.Body;
            float was = b.Hp;
            b.Hp = to;
            w.Raise(to < was ? "damaged" : "healed", e, null, Math.Abs(was - to), null, null);
            w.Tick(1.0 / 60);
        }

        private static string Said(LogicWorld w, string var = "log") => string.Join(" ", w.GetVar(w.Level, var).AsList.Select(v => v.Str));

        public static void MarksStartPhasesAndUntilEndsThem()
        {
            var (w, e, _, st) = New();
            Assert.Equal("none", e.Phases.Id, "no phase at full health");
            Hit(w, e, 75);
            Assert.Equal("none", e.Phases.Id, "at the mark isn't below it");
            Hit(w, e, 70);
            Assert.Equal("guard", e.Phases.Id, "below 75 %");
            Assert.Equal("armoured", string.Join(",", st.On), "its status");
            Run(w, 5.1);
            Assert.Equal("none", e.Phases.Id, "over after 5 s, with no next");
            Assert.Equal(0, st.On.Count, "its status is gone");
            Assert.Equal("guard guard-out", Said(w), "do, then exit");
            Assert.Equal("guard none", Said(w, "events"), "the phase event");
            LogicServices.Stats = null;
        }

        public static void AHitPastTwoMarksGoesThroughBoth()
        {
            var (w, e, _, st) = New();
            Hit(w, e, 40);
            Assert.Equal("shell", e.Phases.Id, "the deeper one stays");
            Assert.Equal("guard guard-out shell", Said(w), "the one on the way still ran");
            Assert.Equal("armoured,still", string.Join(",", st.On.OrderBy(x => x)), "a status both have stays");
            Hit(w, e, 0);
            Assert.Equal("none", e.Phases.Id, "dead");
            Assert.Equal("guard guard-out shell", Said(w), "no exit on death");
            LogicServices.Stats = null;
        }

        public static void AKillingHitStartsNothing()
        {
            var (w, e, _, _) = New();
            Hit(w, e, 0);
            Assert.Equal("", Said(w), "no phase on the way to 0");
            LogicServices.Stats = null;
        }

        public static void HealingAboveAMarkDoesntRearmItUnlessRepeat()
        {
            var (w, e, _, _) = New();
            Hit(w, e, 70); Run(w, 5.1);
            Hit(w, e, 100); Hit(w, e, 70);
            Assert.Equal("guard guard-out", Said(w), "once per life");
            LogicServices.Stats = null;

            (w, e, _, _) = New(Boss.Replace("\"below\": 0.75,", "\"below\": 0.75, \"repeat\": true,"));
            Hit(w, e, 70);
            Hit(w, e, 100); Hit(w, e, 70);
            Assert.Equal("guard", Said(w), "it's still in it: nothing starts again");
            Run(w, 5.1);
            Hit(w, e, 100); Run(w, 0.1); Hit(w, e, 70);
            Assert.Equal("guard guard-out guard", Said(w), "repeat: healed above, it starts again");
            LogicServices.Stats = null;
        }

        public static void UntilHpWaitsForTheWayItHasToGo()
        {
            var (w, e, _, st) = New();
            Hit(w, e, 45);
            Hit(w, e, 30);
            Assert.Equal("shell", e.Phases.Id, "until hp 0.6 from below: more damage doesn't end it");
            Hit(w, e, 65); Run(w, 0.05);
            Assert.Equal("rage", e.Phases.Id, "healed to 60 %: on to next");
            Assert.Equal("fast", string.Join(",", st.On), "next's statuses in place of its own");
            Assert.Equal("guard guard-out shell shell-out rage", Said(w), "in order");
            LogicServices.Stats = null;
        }

        public static void SignalsStartAndEndPhases()
        {
            var (w, e, _, _) = New();
            var other = Add(w, "two");
            w.Signal("shell", [e], 0, null); Run(w, 0.05);
            Assert.Equal("shell", e.Phases.Id, "a signal of its id starts it at full health");
            Assert.Equal("none", other.Phases.Id, "only the one it was sent to");
            w.Signal("shell", [e], 0, null); Run(w, 0.05);
            Assert.Equal("shell", Said(w), "already in it: nothing happens");
            w.Signal("crack", [e], 0, null); Run(w, 0.05);
            Assert.Equal("rage", e.Phases.Id, "until.signal ends it");
            Hit(w, e, 45);
            Assert.Equal("shell", e.Phases.Id, "the signal didn't use up its mark");
            LogicServices.Stats = null;
        }

        public static void ABroadcastStartsEveryBossesPhase()
        {
            var (w, e, _, _) = New();
            var other = Add(w, "two");
            w.Signal("rage", null, 0, null); Run(w, 0.05);
            Assert.Equal("rage rage", e.Phases.Id + " " + other.Phases.Id, "both heard it");
            LogicServices.Stats = null;
        }

        public static void DeathDropsWhatThePhaseStillHadToDo()
        {
            var (w, e, _, st) = New();
            w.Signal("rage", [e], 0, null); Run(w, 0.3);
            Hit(w, e, 0); Run(w, 2);
            Assert.Equal("rage", Said(w), "what waited doesn't run");
            Assert.Equal("none", e.Phases.Id, "no phase");
            Assert.Equal(0, st.On.Count, "no status left");
            LogicServices.Stats = null;
        }

        public static void BossesKeepTheirOwnPhases()
        {
            var (w, e, _, _) = New();
            var other = Add(w, "two");
            Run(w, 0.05);
            Hit(w, e, 70);
            Run(w, 3);
            Hit(w, other, 70);
            Run(w, 2.5);
            Assert.Equal("none", e.Phases.Id, "the first is through its 5 s");
            Assert.Equal("guard", other.Phases.Id, "the second is in its own");
            LogicServices.Stats = null;
        }

        public static void FromTheStartAndASaveMidPhase()
        {
            var (w, e, _, _) = New(Boss.Replace("\"below\": 0.75,", "\"below\": 1,"));
            Assert.Equal("guard", e.Phases.Id, "below 1: from the start");
            Run(w, 2);
            Hit(w, e, 90);
            var save = w.Capture();

            var (w2, e2, body, _) = New(Boss.Replace("\"below\": 0.75,", "\"below\": 1,"));
            body.Hp = 90;
            var entered = new List<string>();
            PhaseServices.Enter = (_, def) => entered.Add((string)def["id"]);
            try { w2.Restore((JObject)save.DeepClone()); } finally { PhaseServices.Enter = null; }
            Assert.Equal("guard", e2.Phases.Id, "back in its phase");
            Assert.Equal("guard", string.Join(",", entered), "its attacks, movement and look were put back");
            Assert.Equal("guard", Said(w2), "its `do` didn't run again");
            Run(w2, 2.7);
            Assert.Equal("guard", e2.Phases.Id, "still in it at 4.9 s");
            Run(w2, 0.4);
            Assert.Equal("none", e2.Phases.Id, "over at 5 s, counting from before the save");
            Assert.Equal("guard guard-out", Said(w2), "and its mark stays used");
            LogicServices.Stats = null;
        }

        private static List<ValidationIssue> Check(string unit)
        {
            var pack = PackSerializer.Read("""{ "format": "palace-builder", "version": 3, "id": "a.b", "name": "P", "statuses": [ { "id": "armoured" } ], "units": [ """ + unit + " ] }", null);
            var issues = new List<ValidationIssue>();
            LogicValidator.Validate(pack, null, issues);
            return issues;
        }

        public static void TheValidatorNamesWhatIsWrong()
        {
            string U(string rest) => "{ \"id\": \"boss\", \"name\": \"B\", \"side\": \"enemy\", \"base\": \"vanilla:E Melee\", " + rest + " }";
            Assert.Equal("", string.Join("; ", Check(U("""
                "bossBar": { "name": "The Warden" }, "phases": [
                  { "id": "a", "name": "A", "below": 0.5, "statuses": ["armoured"], "attacks": [ { "weapon": "inherit", "replace": true } ], "movement": { "mode": "hold" },
                    "visual": { "tint": "red" }, "until": { "seconds": "=3 + 2", "hp": 0.25, "signal": "x" }, "next": "b", "do": [ { "do": "heal", "amount": 5 } ], "exit": [ { "do": "message", "text": "x" } ] },
                  { "id": "b" } ]
                """)).Select(i => i.ToString())), "all of it is fine");
            var bad = Check(U("""
                "bossBar": 3, "phases": [ { "id": "a", "below": 1.5, "statuses": ["armored"], "next": "c", "until": {}, "do": [ { "do": "heel" } ], "speed": 3 }, { "id": "a", "below": 0.5 }, { "id": "none", "below": 0.5, "next": "a" } ]
                """)).Select(i => i.Path).ToList();
            foreach (var path in new[] { "units[0].bossBar", "units[0].phases[0].below", "units[0].phases[0].statuses[0]", "units[0].phases[0].next", "units[0].phases[0].until", "units[0].phases[1].id",
                         "units[0].phases[2].id", "units[0].phases[2].below", "units[0].phases[2].next", "units[0].phases[0].speed" })
                Assert.True(bad.Contains(path), $"{path} is reported ({string.Join(", ", bad)})");
            Assert.True(bad.Any(p => p.StartsWith("units[0].phases[0].do[0]")), "its actions are checked");
        }

        public static void ReferencesInPhasesAreFound()
        {
            var u = JsonConvert.DeserializeObject<UnitDef>("""{ "id": "boss", "phases": [ { "id": "a", "do": [ { "do": "spawn", "entity": "imp" } ], "exit": [ { "do": "spawnGroup", "entity": "vanilla:E Melee" } ], "attacks": [ { "launch": { "entity": "orb" } } ] } ] }""");
            Assert.True(LogicRefs.TemplateRefs(u).Contains("imp") && LogicRefs.TemplateRefs(u).Contains("orb"), string.Join(",", LogicRefs.TemplateRefs(u)));
            LogicRefs.Rewrite(u, id => id == "imp" ? "imp-2" : id == "orb" ? "orb-2" : null);
            Assert.True(LogicRefs.TemplateRefs(u).Contains("imp-2") && LogicRefs.TemplateRefs(u).Contains("orb-2"), string.Join(",", LogicRefs.TemplateRefs(u)));
            Assert.True(LevelEffects.Of(u).Contains("spawnGroup"), "a phase that calls a wave affects the level");
        }
    }
}
