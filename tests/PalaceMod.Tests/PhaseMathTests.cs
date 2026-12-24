using System.Linq;
using Newtonsoft.Json.Linq;
using PalaceMod.Builder.Studio.Logic;

namespace PalaceMod.Tests
{
    /// <summary>The Enemy Studio's phase strip (Studio/Logic/PhaseMath.cs).</summary>
    public static class PhaseMathTests
    {
        private static string Ids(JObject u) => string.Join(",", ((JArray)u["phases"] ?? []).Select(p => $"{p["id"]}{(p["below"] == null ? "" : "@" + (double)p["below"])}"));

        public static void APointOnTheBarIsAWholePercent()
        {
            Assert.Equal(0.5, PhaseMath.At(200, 400));
            Assert.Equal(0.34, PhaseMath.At(134.7f, 400));
            Assert.Equal(1.0, PhaseMath.At(900, 400), "past the end");
            Assert.Equal(0.01, PhaseMath.At(-5, 400), "a mark can't sit at 0");
        }

        public static void AddingKeepsTheMarksInOrderAndIdsFree()
        {
            var u = new JObject();
            Assert.Equal(0, PhaseMath.Add(u, 0.5));
            Assert.Equal(1, PhaseMath.Add(u, 0.2));
            Assert.Equal(2, PhaseMath.Add(u, null));
            Assert.Equal(0, PhaseMath.Add(u, 0.8));
            Assert.Equal("phase-4@0.8,phase-1@0.5,phase-2@0.2,phase-3", Ids(u));
            PhaseMath.Remove(u, 1);
            PhaseMath.Add(u, 0.1);
            Assert.Equal(4, ((JArray)u["phases"]).Select(p => (string)p["id"]).Distinct().Count(), "no id twice");
        }

        public static void StretchesRunFromMarkToMark()
        {
            var phases = JArray.Parse("""[ { "id": "a", "below": 0.25 }, { "id": "b" }, { "id": "c", "below": 0.75 } ]""");
            Assert.Equal("2:0.75-0.25 0:0.25-0", string.Join(" ", PhaseMath.Stretches(phases).Select(s => $"{s.Index}:{s.From}-{s.To}")));
            Assert.Equal(0, PhaseMath.Stretches(null).Count);
        }

        public static void RenamingAndRemovingFollowNext()
        {
            var u = JObject.Parse("""{ "phases": [ { "id": "a", "next": "b" }, { "id": "b" } ] }""");
            Assert.True(PhaseMath.Rename(u, 1, "rage"), "a free id is taken");
            Assert.Equal("rage", (string)u["phases"][0]["next"]);
            Assert.True(!PhaseMath.Rename(u, 1, "a") && !PhaseMath.Rename(u, 1, "none") && !PhaseMath.Rename(u, 1, ""), "taken, reserved and empty ids are refused");
            PhaseMath.Remove(u, 1);
            Assert.Equal("a", Ids(u));
            Assert.True(u["phases"][0]["next"] == null, "nothing follows a phase that's gone");
        }

        public static void ThePhaseIsDescribed()
        {
            var phases = JArray.Parse("""[ { "id": "a", "below": 0.5, "statuses": ["x"], "attacks": [{}], "until": { "seconds": 8, "hp": 0.3 }, "next": "b" }, { "id": "b" }, { "id": "c" }, { "id": "d", "below": 1 } ]""");
            string D(int i) => PhaseMath.Describe((JObject)phases[i], phases, s => "Armour");
            Assert.Equal("Below 50 % · Armour · 1 attack · 8 s or until 30 % → b", D(0));
            Assert.Equal("After a", D(1));
            Assert.Equal("On signal \"c\"", D(2));
            Assert.Equal("From the start", D(3));
        }
    }
}
