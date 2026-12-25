using System;
using System.Collections.Generic;
using System.Linq;
using PalaceMod.Builder.Model;
using PalaceMod.Builder.Sharing;

namespace PalaceMod.Tests
{
    /// <summary>What a level may use depends on the installed game and the DLCs the player owns: the validator's
    /// refusals and what a shared pack says it needs.</summary>
    public static class ContentTests
    {
        /// <summary>A game with one base map, one DLC map and a building of each.</summary>
        internal sealed class Game : IValidationContext, IDlcContext, IContentContext
        {
            public bool Owned;
            public bool HasVanillaUnit(string id, string side) => NeededDlc("vanilla:" + id) == null || Owned;
            public bool HasVanillaWeapon(string id) => true;
            public bool HasHost(string scene) => scene == "Nordfels" || (scene == "Craaghelm_map02" && Owned);
            public IReadOnlyCollection<string> SpawnLines(string scene) => null;
            public bool HasPackUnit(string packId, string unitId) => false;
            public IReadOnlyCollection<string> BuildingKinds => Owned ? ["mill", "dwarf-brewery"] : ["mill"];
            public IReadOnlyCollection<string> ColorMaps => Owned ? ["Neuland", "Nordfels", "Craaghelm_map02"] : ["Neuland", "Nordfels"];
            public string MapOf(string map) => map switch { "Neuland" or "Neuland(Tutorial)" => "Neuland(Tutorial)", "Nordfels" => map, "Craaghelm_map02" or "Myrkforst" => "Craaghelm_map02", _ => null };
            public string NeededDlc(string r) => r is "building:dwarf-brewery" or "Craaghelm_map02" or "Myrkforst" or "vanilla:E Drone" || r?.EndsWith("@Craaghelm_map02") == true ? "Craaghelm" : null;
            public string DlcOf(string id) => Owned ? null : NeededDlc(id) ?? NeededDlc("vanilla:" + id);
        }

        internal static DesignPack Pack(string level, string host = "Nordfels") => PackSerializer.Read(
            $@"{{ ""format"": ""palace-builder"", ""version"": {DesignPack.CurrentVersion}, ""id"": ""t.p"", ""name"": ""T"", ""levels"": [ {{ ""id"": ""l"", ""name"": ""L"", ""host"": ""{host}"", {level} }} ] }}", []);

        private static List<string> Errors(DesignPack p, bool owned) =>
            Validator.Validate(p, new Game { Owned = owned }).Where(i => i.Severity == Severity.Error).Select(i => $"{i.Path}: {i.Message}").ToList();

        private const string Mixed = @"""colors"": ""Craaghelm_map02"",
            ""buildSlots"": { ""add"": [ { ""id"": ""b"", ""base"": ""building:dwarf-brewery"", ""pos"": [0, 0, 0] }, { ""id"": ""m"", ""base"": ""building:mill"", ""pos"": [9, 0, 0] } ] },
            ""props"": [ { ""id"": ""g"", ""base"": ""mesh:Gear@Craaghelm_map02"", ""pos"": [5, 0, 5] }, { ""id"": ""r"", ""base"": ""mesh:Rock A"", ""pos"": [5, 0, 9], ""colors"": ""Neuland(Tutorial)"" } ]";

        public static void DlcContentNeedsTheDlc()
        {
            var p = Pack(Mixed);
            Assert.Equal("", string.Join("; ", Errors(p, owned: true)));
            var e = Errors(p, owned: false);
            Assert.Equal(3, e.Count, string.Join("; ", e));
            foreach (var what in new[] { "building:dwarf-brewery", "mesh:Gear@Craaghelm_map02", "Craaghelm_map02" })
                Assert.True(e.Any(m => m.EndsWith($": \"{what}\" needs the Craaghelm DLC, which isn't available here")), $"{what}: {string.Join("; ", e)}");
        }

        public static void TemplateModelsNeedTheDlc()
        {
            // Every scenery model of a slot template of the pack's own, pointed at a DLC mesh.
            var fx = Newtonsoft.Json.Linq.JObject.Parse(System.IO.File.ReadAllText(LogicTests.RepoFile("tests/logic-examples/54-player-trap.json")));
            string json = System.Text.RegularExpressions.Regex.Replace(fx["pack"].ToString(), "\"mesh:[^\"]*\"", "\"mesh:Gear@Craaghelm_map02\"");
            var p = PackSerializer.Read(json, []);
            Assert.True(!Errors(p, owned: true).Any(m => m.Contains("Gear")), "owned");
            Assert.True(Errors(p, owned: false).Any(m => m.StartsWith("slotTemplates") && m.Contains("needs the Craaghelm DLC")), string.Join("; ", Errors(p, owned: false)));
        }

        public static void UnknownContentIsNamed()
        {
            var e = Errors(Pack(@"""colors"": ""Atlantis"", ""buildSlots"": { ""add"": [ { ""id"": ""b"", ""base"": ""building:igloo"", ""pos"": [0, 0, 0] } ] }"), owned: false);
            Assert.Equal(2, e.Count, string.Join("; ", e));
            Assert.True(e.Any(m => m.Contains("no building kind \"igloo\" (kinds: mill)")) && e.Any(m => m.Contains("must be a map (Neuland, Nordfels)")), string.Join("; ", e));
            // Without a game to ask, only the form is checked.
            Assert.True(!Validator.Validate(Pack(@"""colors"": ""Atlantis""")).Any(i => i.Severity == Severity.Error), "no game");
        }

        public static void SharedPackNamesItsDlc()
        {
            var game = new Game();
            Assert.Equal("Craaghelm", string.Join(",", PackDlc.Of(Pack(Mixed), game)));
            Assert.Equal("", string.Join(",", PackDlc.Of(Pack(@"""colors"": ""Nordfels"""), game)));
            Assert.Equal("Craaghelm", string.Join(",", PackDlc.Of(Pack(@"""base"": null", "Craaghelm_map02"), game)));
            Assert.Equal("Needs the Craaghelm DLC", PackDlc.Describe(["Craaghelm"]));
            try
            {
                PackDlc.Game = game;
                var back = new ShareCodec().Decode(new ShareCodec().Encode(Pack(Mixed)), []);
                Assert.Equal("Craaghelm", string.Join(",", back.Requires.Dlc));
                // Re-shared after the DLC's things were taken out: no longer said.
                back.Levels[0].Colors = null;
                back.Levels[0].Props = null;
                back.Levels[0].BuildSlots = null;
                Assert.True(ShareCodec.ForSharing(back).Requires.Dlc == null, "dropped when it's no longer needed");
                Assert.True(PackArchive.ThunderstoreReadme(Pack(Mixed)).Contains("Needs the Craaghelm DLC."), "the read-me says so");
            }
            finally { PackDlc.Game = null; }
        }
    }
}
