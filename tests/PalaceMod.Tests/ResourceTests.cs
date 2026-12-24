using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using PalaceMod.Builder.Logic;
using PalaceMod.Builder.Model;
using PalaceMod.Builder.Model.Logic;

namespace PalaceMod.Tests
{
    /// <summary>Level resources (Model/Logic/ResourceDefs.cs): checks, arithmetic, and the level variable they are.</summary>
    public static class ResourceTests
    {
        private static JObject Cases()
        {
            var dir = new DirectoryInfo(System.AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "tests", "resource-cases.json"))) dir = dir.Parent;
            return JObject.Parse(File.ReadAllText(Path.Combine(dir!.FullName, "tests", "resource-cases.json")));
        }

        private static string Paths(IEnumerable<ValidationIssue> issues, Severity s) =>
            string.Join("\n", issues.Where(i => i.Severity == s).Select(i => i.Path).OrderBy(p => p, System.StringComparer.Ordinal));

        private static string List(JToken t) => string.Join("\n", t.Select(x => (string)x));

        public static void GoodPackIsClean() =>
            Assert.Equal("", string.Join("\n", Validator.Validate(PackSerializer.Read(Cases()["good"].ToString(), null)).Select(i => $"{i.Path}: {i.Message}")), "no issues");

        public static void EveryProblemIsReported()
        {
            var cases = Cases();
            var issues = Validator.Validate(PackSerializer.Read(cases["bad"].ToString(), null));
            Assert.Equal(List(cases["errors"]), Paths(issues, Severity.Error), "errors");
            Assert.Equal(List(cases["warnings"]), Paths(issues, Severity.Warning), "warnings");
        }

        public static void IncomeAddsUpOverLevels()
        {
            var ups = new List<UpgradeEdit> { new() { Income = new() { ["wood"] = 2 }, Pay = new() { ["wood"] = 9 } }, null, new() { Income = new() { ["wood"] = -1, ["cores"] = 1 } } };
            Assert.Equal(0, ResourceMath.IncomeAt(ups, 0).Count, "unbuilt");
            Assert.Equal(2, ResourceMath.IncomeAt(ups, 2)["wood"], "level 2 keeps level 1's");
            Assert.Equal(1, ResourceMath.IncomeAt(ups, 5)["wood"], "level 3 on");
            Assert.Equal(1, ResourceMath.IncomeAt(ups, 3)["cores"], "a second resource");
            Assert.Equal(9, ResourceMath.PayAt(ups, 1)["wood"], "the build's price");
            Assert.Null(ResourceMath.PayAt(ups, 2), "a level without a price");
            Assert.Null(ResourceMath.PayAt(ups, 4), "past the last level");
        }

        public static void DropsRollAndNamesFollowTheAmount()
        {
            Assert.Equal(1, ResourceMath.Rolled(new DropDef(), 0.99), "always, one");
            Assert.Equal(3, ResourceMath.Rolled(new DropDef { Amount = 3, Chance = 0.25 }, 0.2), "hit");
            Assert.Equal(0, ResourceMath.Rolled(new DropDef { Amount = 3, Chance = 0.25 }, 0.25), "miss");
            var r = new ResourceDef { Id = "cores", Name = "Core", Plural = "Cores" };
            Assert.Equal("Core Cores wood", $"{ResourceMath.Word(r, 1)} {ResourceMath.Word(r, 2)} {ResourceMath.Word(new ResourceDef { Id = "wood" }, 2)}", "words");
        }

        public static void PricesAndIncomeSurviveTheStudiosTidying()
        {
            var lv = new LevelDef { BuildSlots = new BuildSlotOverlay { Edit = [new BuildSlotEdit { Ref = "House", Upgrades = [null, new UpgradeEdit { Pay = new() { ["wood"] = 1 } }] }, new BuildSlotEdit { Ref = "Mill", Upgrades = [new UpgradeEdit()] }] } };
            PalaceMod.Builder.Studio.StudioMath.Prune(lv);
            Assert.Equal(1, lv.BuildSlots.Edit.Count, "the empty edit goes, the priced one stays");
            Assert.Equal(1, lv.BuildSlots.Edit[0].Upgrades[1].Pay["wood"], "its price");
        }

        public static void TheStudioKeepsAResourcesPicture()
        {
            var pack = new DesignPack { Id = "p", Levels = [new LevelDef { Id = "a", Logic = new LogicDef { Resources = [new ResourceDef { Id = "mana", Icon = "asset:gem" }] } }],
                Assets = new() { ["gem"] = new AssetDef { Path = "assets/gem.png" }, ["other"] = new AssetDef { Path = "assets/other.png" } } };
            Assert.Equal("gem", string.Join(",", PalaceMod.Builder.Studio.Play.TestPacks.Edit(pack, "a").Assets.Keys), "only the picture the level names");
        }

        public static void AResourceIsALevelVariableWithACap()
        {
            var logic = JObject.Parse(@"{""resources"":[{""id"":""cores"",""start"":3,""cap"":5}],""vars"":{""souls"":0}}");
            var w = new LogicWorld();
            w.Load(logic, null, null, null, "levels[0]");
            Assert.Equal(3.0, w.Evaluate("$cores").Num, "start");
            w.SetVar(w.Level, "$cores", Value.Number(9));
            Assert.Equal(5.0, w.Evaluate("$cores").Num, "capped");
            w.SetVar(w.Level, "cores", Value.Number(-2));
            Assert.Equal(0.0, w.Evaluate("$cores").Num, "never below 0");
            w.SetVar(w.Level, "souls", Value.Number(-2));
            Assert.Equal(-2.0, w.Evaluate("$souls").Num, "other variables are untouched");

            w.SetVar(w.Level, "cores", Value.Number(4));
            var snap = w.Capture();
            ((JArray)logic["resources"]).Add(new JObject { ["id"] = "wood", ["start"] = 2 });
            var again = new LogicWorld();
            again.Load(logic, null, null, null, "levels[0]");
            again.Restore(snap);
            Assert.Equal(4.0, again.Evaluate("$cores").Num, "restored");
            Assert.Equal(2.0, again.Evaluate("$wood").Num, "declared after the save: its start value");
        }
    }
}
