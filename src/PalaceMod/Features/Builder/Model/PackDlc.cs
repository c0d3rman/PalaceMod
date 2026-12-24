using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

/*
    The DLCs a design needs. The game's files are the same for everyone, so the Builder can tell what belongs to a DLC
    whether or not the player owns it (Runtime/Catalog); this finds every use of such content in a pack. A shared pack
    carries the result ("requires": {"dlc": ["Craaghelm"]}) so it can be named before anything is opened.
*/
namespace PalaceMod.Builder.Model
{
    /// <summary>Optional game context: what a level can be built with, read from the installed game; ICatalog
    /// implements it. The lists hold only what this player can use, and are null while unknown.</summary>
    public interface IContentContext
    {
        /// <summary>Kind ids for "building:&lt;kind&gt;".</summary>
        IReadOnlyCollection<string> BuildingKinds { get; }
        /// <summary>Maps whose colour scheme a level or prop can take, as "colors" says them.</summary>
        IReadOnlyCollection<string> ColorMaps { get; }
        /// <summary>The scene name of a map from what "colors" or a mesh's "@Map" says, or null.</summary>
        string MapOf(string map);
        /// <summary>The DLC that a "mesh:", "building:" or "vanilla:" ref or a map needs, owned or not; null for none.</summary>
        string NeededDlc(string reference);
    }

    public static class PackDlc
    {
        /// <summary>The running game's catalog (set at startup); null in tests.</summary>
        public static IContentContext Game;

        /// <summary>The DLCs a pack's designs use, by name.</summary>
        public static List<string> Of(DesignPack pack, IContentContext content)
        {
            var found = new SortedSet<string>(StringComparer.Ordinal);
            if (pack == null || content == null) return [];
            foreach (var value in JObject.Parse(PackSerializer.WriteCompact(pack)).Descendants().OfType<JValue>())
            {
                if (value.Type != JTokenType.String) continue;
                string s = (string)value;
                bool map = value.Parent is JProperty { Name: "host" or "colors" };
                bool reference = s.StartsWith("mesh:", StringComparison.Ordinal) || s.StartsWith("vanilla:", StringComparison.Ordinal) || BuildingRefs.IsBuilding(s);
                if ((map || reference) && content.NeededDlc(s) is string dlc) found.Add(dlc);
            }
            return found.ToList();
        }

        /// <summary>Writes what a pack needs into it, for sharing. Without a game to ask, what it says stays.</summary>
        public static void Stamp(DesignPack pack, IContentContext content)
        {
            if (content == null) return;
            var needs = Of(pack, content);
            if (needs.Count > 0) (pack.Requires ??= new Requirements()).Dlc = needs;
            else if (pack.Requires != null) pack.Requires.Dlc = null;
        }

        /// <summary>"Needs the Craaghelm DLC", or null.</summary>
        public static string Describe(IReadOnlyCollection<string> dlcs) =>
            dlcs == null || dlcs.Count == 0 ? null : $"Needs the {string.Join(" and ", dlcs)} DLC";
    }
}
