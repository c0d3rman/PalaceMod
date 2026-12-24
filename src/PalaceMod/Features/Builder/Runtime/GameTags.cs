using System;
using System.Collections.Generic;
using System.Linq;

namespace PalaceMod.Builder
{
    /// <summary>The game's tags by name, as designs write them.</summary>
    internal static class GameTags
    {
        /// <summary>Tags game 2.17 dropped, with the numbers they had. Nothing in the game ever read them, but designs
        /// mark their own units with them ("foe and not Undead"). The game stores tags as bits and never reused these.</summary>
        private static readonly Dictionary<string, TagManager.ETag> Dropped = new(StringComparer.Ordinal)
        {
            ["Undead"] = (TagManager.ETag)49, ["Vampire"] = (TagManager.ETag)50,
        };

        public static IEnumerable<string> Names => Enum.GetNames(typeof(TagManager.ETag)).Union(Dropped.Keys);

        public static bool TryParse(string name, out TagManager.ETag tag) =>
            (Enum.TryParse(name, false, out tag) && Enum.IsDefined(typeof(TagManager.ETag), tag)) || Dropped.TryGetValue(name, out tag);

        public static TagManager.ETag Parse(string name) => TryParse(name, out var tag) ? tag : throw new ArgumentException($"unknown tag \"{name}\"");

        /// <summary>The game keeps one list of objects per declared tag and throws for any other.</summary>
        public static void AddLists(Dictionary<TagManager.ETag, List<TaggedObject>> lists)
        {
            foreach (var tag in Dropped.Values)
                if (!lists.ContainsKey(tag)) lists.Add(tag, []);
        }
    }
}
