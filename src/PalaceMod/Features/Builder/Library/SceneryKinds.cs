using System;
using System.Collections.Generic;
using System.Linq;

/*
    The kinds the palette sorts scenery into, told from a mesh's name (and, for trees, its material): the first kind
    with a word in the name wins, so the order matters ("Graveyard Tower" is a tower, "Gravewall" a grave).
*/
namespace PalaceMod.Builder.Library
{
    internal static class SceneryKinds
    {
        public const string Other = "Other";

        private static readonly (string Kind, string[] Words)[] Rules =
        [
            ("Towers", ["tower"]),
            ("Graves", ["grave", "tomb", "coffin", "sarcophag"]),
            ("Trees", ["tree", "mushroom", "shroom", "fung", "agave", "bush", "root", "plant"]),
            ("Machines", ["gear", "rail", "pipe", "elevator", "chain", "engine", "piston", "valve", "minecart", "wagon", "crane", "cog", "foundry", "furnace", "steam"]),
            ("Walls", ["wall", "gate", "column", "pillar", "stair", "brick", "engraving", "fence", "arch", "barrier"]),
            ("Rocks", ["rock", "stone", "stalag", "stalac", "crystal", "icicle", "boulder", "spiky", "shard"]),
            ("Buildings", ["building", "house", "platform", "roof", "statue", "ancestor"]),
        ];

        /// <summary>Every kind in palette order.</summary>
        public static readonly string[] All = ["Trees", "Rocks", "Walls", "Towers", "Graves", "Buildings", "Machines", Other];

        public static int Order(string kind)
        {
            int i = Array.IndexOf(All, kind);
            return i < 0 ? All.Length : i;
        }

        public static string Of(string name, IEnumerable<string> materials)
        {
            string n = (name ?? "").ToLowerInvariant();
            foreach (var (kind, words) in Rules) if (words.Any(w => n.Contains(w))) return kind;
            return materials?.FirstOrDefault()?.StartsWith("Trees", StringComparison.Ordinal) == true ? "Trees" : Other;
        }
    }
}
