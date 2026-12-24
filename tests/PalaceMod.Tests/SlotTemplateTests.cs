using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using PalaceMod.Builder.Model;
using PalaceMod.Builder.Model.Logic;
using PalaceMod.Builder.Studio.Logic;

namespace PalaceMod.Tests
{
    public static class SlotTemplateTests
    {
        private static SlotTemplateDef T(string json) => JObject.Parse(json).ToObject<SlotTemplateDef>();

        private static readonly string Trap = @"{ 'id': 'trap', 'visual': { 'mesh': 'mesh:A' },
            'parts': [ { 'name': 'blades', 'entity': 'b' }, { 'name': 'fire', 'entity': 'f' }, { 'entity': 'always' } ],
            'levels': [ { 'cost': 2, 'show': ['blades'], 'income': 1 },
              { 'cost': 4, 'pay': { 'wood': 2 }, 'hide': ['blades'], 'income': { 'gold': 1, 'wood': 2 },
                'choices': [ { 'id': 'fire', 'show': ['fire'], 'visual': { 'mesh': 'mesh:B' }, 'do': [ { 'do': 'setVar', 'name': '$k', 'value': 1 } ] }, { 'id': 'none', 'income': { 'wood': 1 }, 'gone': true } ] } ] }".Replace('\'', '"');

        public static void RepeatsAreWrittenOut()
        {
            var t = T("{ \"levels\": [ { \"cost\": 1 }, { \"cost\": 2, \"repeat\": 3 } ] }");
            Assert.Equal("1,2,2,2", string.Join(",", SlotTemplates.Purchases(t).Select(l => l.Cost)), "purchases");
            var costs = SlotTemplates.PlacedCosts(t, [null, new UpgradeEdit { Cost = 9 }]);
            Assert.Equal(4, costs.Count, "one cost per purchase");
            Assert.Equal(9, costs[3].Cost, "the last level's cost goes for its repeats");
            Assert.Equal(1, SlotTemplates.PlacedCosts(t, [new UpgradeEdit { Cost = 5 }]).Count, "a cost for the first level alone stays alone");
        }

        public static void StateFollowsLevelsAndChoices()
        {
            var t = T(Trap);
            Assert.Equal("2", string.Join(",", SlotTemplates.Parts(t, 0, [])), "before it's built only the part no level shows");
            Assert.Equal("0,2", string.Join(",", SlotTemplates.Parts(t, 1, [])), "built");
            Assert.Equal("1,2", string.Join(",", SlotTemplates.Parts(t, 2, [0, 0])), "fire");
            Assert.Equal("2", string.Join(",", SlotTemplates.Parts(t, 2, [0, 1])), "the other choice");
            Assert.Equal("mesh:A", SlotTemplates.Look(t, 2, [0, 1])[0].Mesh, "a level without a look keeps the last one");
            Assert.Equal("mesh:B", SlotTemplates.Look(t, 2, [0, 0])[0].Mesh, "a choice's look");
            Assert.True(!SlotTemplates.Gone(t, 2, [0, 0]) && SlotTemplates.Gone(t, 2, [0, 1]), "gone by choice");
            var income = SlotTemplates.Income(t.Levels[1], 1);
            Assert.True(income["gold"] == 1 && income["wood"] == 3, "a level's and its choice's income add up");
        }

        public static void PlacedTemplatesBringTheirLogic()
        {
            var pack = JObject.Parse("{ \"slotTemplates\": [" + Trap + "], \"levels\": [ { \"buildSlots\": { \"add\": [ { \"id\": \"a\", \"template\": \"trap\" } ] }, \"logic\": { \"attach\": { \"add:a\": { \"name\": \"mine\" } } } } ] }");
            SlotTemplates.Compile(pack);
            var a = pack["levels"][0]["logic"]["attach"]["add:a"];
            Assert.Equal("mine", (string)a["name"], "what the level says stays");
            Assert.Equal("$wood", (string)a["pay"][0]["var"], "pay");
            Assert.Equal(2, (int)a["pay"][0]["level"], "pay's level");
            Assert.Equal("slot-done-2-fire", (string)a["rules"][0]["when"]["name"], "the choice's actions wait for its signal");
        }

        public static void PairsFindEachOther()
        {
            var level = new LevelDef { BuildSlots = new BuildSlotOverlay { Add = [new BuildSlotAdd { Id = "a", Template = "t" }, new BuildSlotAdd { Id = "b", Template = "t", Pair = "a" }, new BuildSlotAdd { Id = "c", Template = "t" }] } };
            var add = level.BuildSlots.Add;
            Assert.True(SlotTemplates.Partner(level, add[0]) == add[1] && SlotTemplates.Partner(level, add[1]) == add[0] && SlotTemplates.Partner(level, add[2]) == null, "partners");
        }

        // ---- The editor's side ---------------------------------------------------------------------------------------

        public static void StartersAreValid()
        {
            foreach (var s in SlotEditing.Starters)
            {
                var pack = new DesignPack { Id = "t", Name = "T", SlotTemplates = [SlotEditing.Make(s.Id, "x-" + s.Id, s.Label, new VisualsDef { Mesh = "mesh:Rock A" })] };
                var issues = Validator.Validate(pack).Where(i => i.Path != null && i.Path.StartsWith("slotTemplates")).ToList();
                Assert.Equal("", string.Join("; ", issues.Select(i => $"{s.Id} {i.Path}: {i.Message}")), "starter " + s.Id);
                var back = JObject.FromObject(pack.SlotTemplates[0]).ToObject<SlotTemplateDef>();
                Assert.Equal(SlotTemplates.Purchases(pack.SlotTemplates[0]).Count, SlotTemplates.Purchases(back).Count, "round trip " + s.Id);
            }
        }

        public static void SpotsAndSteps()
        {
            var t = T(Trap);
            Assert.Equal("empty,built,levels[1],levels[1].choices[0],levels[1].choices[1]", string.Join(",", SlotEditing.Spots(t).Select(s => s.Path)), "spots");
            var spot = SlotEditing.Spots(t)[4];
            Assert.True(spot.Level == 2 && spot.Picks.SequenceEqual(new[] { 0, 1 }), "a choice is shown with itself picked");
            Assert.True(SlotEditing.Indexes("levels[1].choices[0]") == (1, 0) && SlotEditing.Indexes("levels[2]") == (2, -1) && SlotEditing.Indexes("empty") == null && SlotEditing.Indexes("levels[x]") == null, "paths");
            Assert.True(SlotEditing.StepAt(t, "levels[7]") == null && SlotEditing.StepAt(t, "levels[0].choices[0]") == null, "missing steps");
            SlotEditing.SetLook(t, "empty", [new VisualsDef { Mesh = "mesh:R" }]);
            Assert.Equal("mesh:R", t.Empty.Visual[0].Mesh, "a look before it's built");
            SlotEditing.SetLook(t, "empty", []);
            Assert.True(t.Empty == null, "an emptied look goes");
        }

        public static void AmountsKeepTheirForm()
        {
            Assert.Equal("3", SlotEditing.WithAmount(null, "gold", 3).ToString(), "gold alone is a number");
            var both = SlotEditing.WithAmount(new JValue(3), "wood", 2);
            Assert.True((int)both["gold"] == 3 && (int)both["wood"] == 2, "gold and wood");
            Assert.Equal("3", SlotEditing.WithAmount(both, "wood", 0).ToString(), "back to a number");
            Assert.True(SlotEditing.WithAmount(new JObject { ["wood"] = 1 }, "wood", 0) == null, "nothing left");
            var list = SlotEditing.WithAmount(new JArray(new JObject { ["var"] = "$wood", ["amount"] = 1, ["label"] = "planks" }), "wood", 4);
            Assert.True((int)list[0]["amount"] == 4 && (string)list[0]["label"] == "planks", "a pay list keeps its words");
        }

        public static void StepActionsAreEditedAsRules()
        {
            var pack = new DesignPack { Id = "t", SlotTemplates = [T(Trap)] };
            string id = LogicDoc.StepId("trap", "levels[1].choices[0]");
            Assert.Equal("setVar", (string)LogicDoc.SlotStepNode(pack, id)["rules"][0]["do"][0]["do"], "what it does");
            LogicDoc.EditSlotStep(pack, id, n => ((JArray)n["rules"][1]["do"]).Add(new JObject { ["do"] = "setVar", ["name"] = "$k", ["value"] = 0 }));
            var choice = pack.SlotTemplates[0].Levels[1].Choices[0];
            Assert.True(choice.Do.Count == 1 && choice.Undo.Count == 1, "undo written, do kept");
            LogicDoc.EditSlotStep(pack, id, n => n["rules"][0]["if"] = "night > 2");
            Assert.Equal("if", (string)JObject.FromObject(choice.Do[0])["do"], "a condition becomes an if round the actions");
            LogicDoc.EditSlotStep(pack, id, n => n["rules"][0]["do"] = new JArray());
            Assert.True(choice.Do == null, "an emptied list goes");
        }
    }
}
