using System;
using System.Collections.Generic;
using System.Linq;

/*
    What a map's Colorscheme leaves out. The base maps draw their ground, rock, water and roads with the shared materials
    ColorAndLightManager recolours, so the scheme alone is their look. Craaghelm's maps draw theirs with materials of
    their own ("_Fungal_Ground", "Foundry_platform") that the scheme never touches, and its environment colours are
    leftovers (mint and white ground, the same on most of the eight). So a DLC map's scheme carries a look as well: for each part
    of the landscape (a role) where the map's own material for it is in the game's files. MapColors reads those from the
    player's install and gives the host's shared material for that role the same colours and shading.

    Named is the choice for the maps this mod knows; a role a map isn't given falls back as in Fallback. A map it doesn't
    know (a later DLC's) gets its ground, rock and water by size (Guess).
*/
namespace PalaceMod.Builder.Library
{
    internal static class MapLook
    {
        public const string Ground = "ground", Low = "low", Earth = "earth", Sand = "sand", Road = "road", Rock = "rock", Tree = "tree", Water = "water";

        /// <summary>The ColorAndLightManager materials each role stands for.</summary>
        public static readonly (string Role, string[] Fields)[] Roles =
        [
            (Ground, ["groundMaterial", "groundHigh"]),
            (Low, ["groundLow", "groundPatches"]),
            (Earth, ["earthMaterial"]),
            (Sand, ["sandMaterial"]),
            (Road, ["roadMaterial"]),
            (Rock, ["rockMaterial"]),
            (Tree, ["treeMaterial"]),
            (Water, ["waterMaterial", "waterfallMaterial", "oceanMaterial", "oceanMaterialAlt"]),
        ];

        /// <summary>Ground lies flat, and a map's own floors are shaded for that map's sun: under a lower one they'd turn
        /// to their shadow colour, whole or in specks. These roles keep the host's shading by facing.</summary>
        public static bool IsFlat(string role) => role is Ground or Low or Sand or Road;

        /// <summary>Where a role without a material of its own gets its look; one that isn't here (tree, water) keeps the
        /// scheme's colours, which are right on the maps that use the shared material for it.</summary>
        private static readonly Dictionary<string, string> Fallback = new() { [Low] = Ground, [Earth] = Rock, [Sand] = Low, [Road] = Low };

        // "ground" is what the castle stands on. The maps without trees give theirs an accent of the map.
        private static readonly Dictionary<string, Dictionary<string, string>> Named = new(StringComparer.Ordinal)
        {
            ["Craaghelm_map01"] = new() { [Ground] = "EchoingGate_Ground", [Rock] = "Mountain Lvl1", [Earth] = "__Craaghelm_Ground 2", [Road] = "__Craaghelm_Ground 2" },
            ["Craaghelm_map02"] = new() { [Ground] = "_Fungal_Hill", [Low] = "_Fungal_Ground", [Rock] = "Fungal_Stalagmite", [Earth] = "_Fungal_Ground", [Road] = "_Fungal_path", [Tree] = "_Fungal_Tree" },
            ["Craaghelm_map03"] = new() { [Ground] = "Foundry_platform", [Low] = "Foundry_platform bridge", [Rock] = "Foundry_Barrier", [Earth] = "Foundry_Rocks", [Road] = "Foundry_platform_02", [Tree] = "Foundry_Rocks", [Water] = "Lava River New No lines" },
            ["Craaghelm_map04"] = new() { [Ground] = "CryatalCave_floor", [Low] = "CryatalCave_floor_02", [Rock] = "Crystal_rocks", [Earth] = "Crystal_rocksPool", [Tree] = "CrystalCave_shard_02", [Water] = "Crystal_water" },
            ["Craaghelm_map05"] = new() { [Ground] = "Deepbridge_structures_nooutline", [Low] = "DeepBridge_floor", [Rock] = "MountainLvl7", [Earth] = "DeepBridge", [Road] = "DeepBridge_floor 1", [Tree] = "Deepbridge_pillars", [Water] = "Lava River New Map05" },
            ["Craaghelm_map06"] = new() { [Ground] = "SunlessCity_floor", [Low] = "SunlessCity_engraving", [Rock] = "SunlessCity_rocks", [Earth] = "SunlessCity_buildings", [Road] = "SunlessCity_engraving", [Tree] = "SunlessCity_buildings_02" },
            ["Craaghelm_map07"] = new() { [Ground] = "CoreElevator_platform", [Low] = "Coreelevator_wall", [Rock] = "Coreelevator_wall", [Earth] = "CoreElevator_gear_02", [Road] = "Sinking Bridge Building Material Map 07", [Tree] = "CoreElevator_gear" },
            ["Craaghelm_map08"] = new() { [Ground] = "HeartofSteam_floor_Explosion", [Low] = "GroundMap8", [Rock] = "HeartofSteam_walls", [Earth] = "Mountain Lvl8", [Road] = "HeartofSteam_Rails", [Tree] = "HeartofSteam_crystal", [Water] = "Lava River New No lines Map 08" },
        };

        /// <summary>A material a map draws: where it is, on which layers, and how much of the map it covers from above.</summary>
        internal sealed class Drawn
        {
            public AssetRef At;
            public string Name;
            public bool Shared;            // a base map draws it too: its scheme colours it
            public double Ground, Obstacle, Water, Other;
        }

        /// <summary>Role → material for a map, from everything it draws.</summary>
        public static Dictionary<string, AssetRef> Of(string scene, IReadOnlyList<Drawn> drawn)
        {
            var look = Guess(drawn);
            if (Named.TryGetValue(scene, out var named))
            {
                var found = named.Select(kv => (Role: kv.Key, At: drawn.FirstOrDefault(d => d.Name == kv.Value)?.At)).Where(x => x.At != null).ToList();
                // An update that renamed the materials: the guess is better than half a look.
                if (found.Any(x => x.Role == Ground) && found.Any(x => x.Role == Rock)) look = found.ToDictionary(x => x.Role, x => x.At);
            }
            foreach (var (role, from) in Fallback)
                if (!look.ContainsKey(role) && look.TryGetValue(from, out var at)) look[role] = at;
            return look.Count == 0 ? null : look;
        }

        /// <summary>By size: the widest material on the ground layer, the widest on the obstacle layer, the widest that's
        /// water (or lava). One a base map also draws is left to the scheme.</summary>
        public static Dictionary<string, AssetRef> Guess(IReadOnlyList<Drawn> drawn)
        {
            static bool IsWater(Drawn d) => d.Water > 0 || new[] { "water", "lava", "river", "ocean" }.Any(w => d.Name.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
            var look = new Dictionary<string, AssetRef>();
            var ground = drawn.Where(d => d.Ground > 0 && !IsWater(d)).OrderByDescending(d => d.Ground).ToList();
            void Add(string role, Drawn d) { if (d != null && !d.Shared) look[role] = d.At; }
            Add(Ground, ground.FirstOrDefault());
            Add(Low, ground.Skip(1).FirstOrDefault());
            Add(Rock, drawn.Where(d => d.Obstacle > 0 && !IsWater(d) && d != ground.FirstOrDefault()).OrderByDescending(d => d.Obstacle).FirstOrDefault());
            Add(Water, drawn.Where(IsWater).OrderByDescending(d => d.Ground + d.Obstacle + d.Water + d.Other).FirstOrDefault());
            return look;
        }
    }
}
