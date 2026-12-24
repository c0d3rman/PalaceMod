using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using PalaceMod.Builder.Model;

/*
    What the player's game has to build with, worked out from a GameScan: maps, their colour schemes, scenery and
    building kinds, each with the DLC it needs. SceneryLibrary reads the meshes themselves from the player's install.

    Refs: a prop's base is "mesh:<name>" for scenery of the base game's maps. Scenery only a DLC's maps have is
    "mesh:<name>@<Map scene>", so a design says by itself what it needs, and a mesh the base game gets later can't take
    the name over. When one map has several different meshes of one name, all but the first end in "#<fingerprint>".
    A level saved before the DLC's scenery was listed has plain names, which keep meaning the base game's mesh.
    Pure C# so it's unit-testable.
*/
namespace PalaceMod.Builder.Library
{
    internal sealed class AssetRef
    {
        [JsonProperty("file")] public string File = null;
        [JsonProperty("pathId")] public long PathId = 0;
    }

    internal sealed class SceneryEntry
    {
        [JsonProperty("name")] public string Name = null;
        /// <summary>The base for a prop (see above); set by SceneryCatalog.</summary>
        [JsonProperty("ref", NullValueHandling = NullValueHandling.Ignore)] public string Ref;
        /// <summary>The DLC it needs, or null.</summary>
        [JsonProperty("dlc", NullValueHandling = NullValueHandling.Ignore)] public string Dlc;
        /// <summary>The scene whose colours it was made in: the base map that uses it most, or for a DLC's scenery the
        /// first of its maps that has it.</summary>
        [JsonProperty("home", NullValueHandling = NullValueHandling.Ignore)] public string Home;
        /// <summary>Scene name → how many times that map places it.</summary>
        [JsonProperty("maps")] public Dictionary<string, int> Maps = [];
        [JsonProperty("file")] public string File = null;
        [JsonProperty("pathId")] public long PathId = 0;
        /// <summary>The mesh's fingerprint (Fnv.Of): its geometry, whatever it's called and wherever it is.</summary>
        [JsonProperty("hash")] public string Hash = null;
        [JsonProperty("category")] public string Category;
        /// <summary>Material names, one per submesh, matched by name to the loaded level's own materials.</summary>
        [JsonProperty("materials")] public List<string> Materials = [];
        /// <summary>Where those materials are, for a level that doesn't load them.</summary>
        [JsonProperty("materialRefs")] public List<AssetRef> MaterialRefs = [];
        /// <summary>The maps' typical rotation without its yaw (x, y, z, w).</summary>
        [JsonProperty("upright")] public float[] Upright;
        /// <summary>The maps' typical scale.</summary>
        [JsonProperty("scale")] public float[] Scale;
        [JsonProperty("vertices")] public int Vertices;
        /// <summary>The mesh's own bounds size (before scale).</summary>
        [JsonProperty("size")] public float[] Size;
    }

    internal sealed class SchemeRef
    {
        [JsonProperty("file")] public string File = null;
        [JsonProperty("pathId")] public long PathId = 0;
        /// <summary>The asset's own name (checked when it's read).</summary>
        [JsonProperty("name")] public string Name = null;
        /// <summary>A DLC map's own materials for the landscape, by role (MapLook); null when the scheme is all there is.</summary>
        [JsonProperty("look", NullValueHandling = NullValueHandling.Ignore)] public Dictionary<string, AssetRef> Look = null;
    }

    /// <summary>A building kind: the game's Resources prefab for "building:&lt;id&gt;".</summary>
    internal sealed class BuildingKind
    {
        public string Id, Path, Name, Dlc;
    }

    internal sealed class SceneryCatalog
    {
        public const string Prefix = "mesh:";

        public string Unity;
        /// <summary>Scene names in build order.</summary>
        public List<string> Maps = [];
        public List<SceneryEntry> Meshes = [];
        public List<BuildingKind> Buildings = [];
        /// <summary>Scene name → where that map's Colorscheme asset is (read at runtime by MapColors).</summary>
        public Dictionary<string, SchemeRef> Colorschemes = new(StringComparer.Ordinal);
        /// <summary>Scene name → the DLC the map is part of; base maps aren't in it.</summary>
        public Dictionary<string, string> MapDlc = new(StringComparer.Ordinal);
        public Dictionary<string, List<string>> Shaders = [];

        private readonly Dictionary<string, SceneryEntry> byRef = new(StringComparer.Ordinal);

        /// <summary>Completes a scan's entries (which it takes over) with their refs and DLCs.</summary>
        public static SceneryCatalog From(GameScan scan)
        {
            var c = new SceneryCatalog { Unity = scan.Unity, Maps = scan.Maps.Select(m => m.Scene).ToList(), Shaders = scan.Shaders ?? [] };
            foreach (var m in scan.Maps)
            {
                if (scan.MapDlc.TryGetValue(m.Scene, out var dlc)) c.MapDlc[m.Scene] = dlc;
                if (m.Scheme != null) c.Colorschemes[m.Scene] = m.Scheme;
            }
            // The base maps first: their scenery has the plain names.
            foreach (var e in scan.Meshes.OrderBy(e => e.Maps.Keys.Any(m => !c.MapDlc.ContainsKey(m)) ? 0 : 1).ThenBy(e => e.Maps.Keys.Min(c.Maps.IndexOf)))
                c.Add(e);
            var dlcs = scan.MapDlc.Values.Distinct().ToList();
            foreach (var b in scan.Buildings) c.Add(b, dlcs);
            return c;
        }

        private void Add(SceneryEntry e)
        {
            var uses = e.Maps.OrderBy(kv => Maps.IndexOf(kv.Key)).ToList();
            var free = uses.Where(kv => !MapDlc.ContainsKey(kv.Key)).ToList();
            string plain = Prefix + e.Name, reference;
            if (free.Count > 0)
            {
                e.Dlc = null;
                e.Home = free.OrderByDescending(kv => kv.Value).First().Key;
                reference = byRef.ContainsKey(plain) ? plain + "@" + Short(free[0].Key) : plain;
            }
            else
            {
                e.Dlc = MapDlc[uses[0].Key];
                e.Home = uses[0].Key;
                // The same mesh, stored once per map: one entry for all of them.
                var twin = Meshes.FirstOrDefault(t => t.Dlc == e.Dlc && t.Name == e.Name && t.Hash == e.Hash);
                if (twin != null)
                {
                    foreach (var kv in uses) twin.Maps[kv.Key] = twin.Maps.TryGetValue(kv.Key, out int n) ? n + kv.Value : kv.Value;
                    return;
                }
                reference = plain + "@" + e.Home;
            }
            if (byRef.ContainsKey(reference)) reference = $"{(reference.Contains('@') ? reference : reference + "@" + Short(e.Home))}#{e.Hash}";
            if (byRef.ContainsKey(reference)) return;
            e.Ref = reference;
            byRef[reference] = e;
            Meshes.Add(e);
        }

        private const string DlcFolder = "dlc_";

        private void Add(ScannedBuilding b, List<string> dlcs)
        {
            // A DLC's prefabs are in a Resources folder named after it: "dlc_craaghelm/...".
            string dlc = null;
            int slash = b.Path.IndexOf('/');
            if (slash > 0 && b.Path.StartsWith(DlcFolder, StringComparison.OrdinalIgnoreCase))
            {
                string name = b.Path.Substring(DlcFolder.Length, slash - DlcFolder.Length);
                dlc = dlcs.FirstOrDefault(d => string.Equals(d, name, StringComparison.OrdinalIgnoreCase)) ?? char.ToUpperInvariant(name[0]) + name.Substring(1);
            }
            string id = BuildingRefs.IdOf(b.Path);
            if (Buildings.Any(o => o.Id == id)) id = Ids.FromName(b.Path);
            if (Buildings.Any(o => o.Id == id)) return;
            Buildings.Add(new BuildingKind { Id = id, Path = b.Path, Name = b.Name, Dlc = dlc });
        }

        /// <summary>A map's scene name from its scene or display name ("Neuland" or "Neuland(Tutorial)"), else null.</summary>
        public string MapOf(string map)
        {
            if (string.IsNullOrEmpty(map)) return null;
            if (Maps.Contains(map)) return map;
            return Maps.FirstOrDefault(m => Short(m) == Short(map)) ?? Maps.FirstOrDefault(m => DisplayMap(m) == map);
        }

        /// <summary>The scene name of a map with a colour scheme, from a scene or display name; null if there's none.</summary>
        public string SchemeMap(string map) => MapOf(map) is string m && Colorschemes.ContainsKey(m) ? m : null;

        /// <summary>What a level's or prop's "colors" says for a map: the base maps' names as players know them, a DLC
        /// map's scene name.</summary>
        public string ColorsValue(string scene) => MapDlc.ContainsKey(scene) ? scene : Short(scene);

        /// <summary>The map whose colours a library prop was made in: its "@Map", else the map that uses it most.</summary>
        public string DonorOf(string baseRef)
        {
            var e = Find(baseRef);
            if (e == null) return null;
            TryParseRef(baseRef, out _, out var map);
            return SchemeMap(map) ?? SchemeMap(e.Home);
        }

        public BuildingKind Building(string id) => id == null ? null : Buildings.FirstOrDefault(b => b.Id == id);

        /// <summary>The DLC a "mesh:", "building:" or map ref needs, or null.</summary>
        public string DlcOf(string reference)
        {
            if (string.IsNullOrEmpty(reference)) return null;
            if (reference.StartsWith(Prefix, StringComparison.Ordinal))
            {
                if (Find(reference) is { } e) return e.Dlc;
                // Not in this version of the game, but the map it names says what it needs.
                return TryParseRef(reference, out _, out var at) && MapOf(at) is string m && MapDlc.TryGetValue(m, out var d) ? d : null;
            }
            if (BuildingRefs.IsBuilding(reference)) return Building(reference.Substring(BuildingRefs.Prefix.Length))?.Dlc;
            return MapOf(reference) is string map && MapDlc.TryGetValue(map, out var dlc) ? dlc : null;
        }

        /// <summary>The entry a ref names: exactly, else by name (the base game's before a DLC's) and, when the ref has
        /// "@Map", by a map that uses it. A "#fingerprint" must match.</summary>
        public SceneryEntry Find(string baseRef)
        {
            if (baseRef == null) return null;
            if (byRef.TryGetValue(baseRef, out var exact)) return exact;
            if (!TryParseRef(baseRef, out var name, out var map, out var hash)) return null;
            var matches = Meshes.Where(m => m.Name == name);
            if (hash != null) matches = matches.Where(m => m.Hash == hash);
            if (map != null) matches = MapOf(map) is string scene ? matches.Where(m => m.Maps.ContainsKey(scene)) : [];
            return matches.FirstOrDefault();
        }

        /// <summary>Splits "mesh:&lt;name&gt;[@&lt;Map&gt;[#&lt;fingerprint&gt;]]". False if it isn't a mesh ref or the name is empty.</summary>
        public static bool TryParseRef(string baseRef, out string name, out string map) => TryParseRef(baseRef, out name, out map, out _);

        public static bool TryParseRef(string baseRef, out string name, out string map, out string hash)
        {
            name = map = hash = null;
            if (baseRef == null || !baseRef.StartsWith(Prefix, StringComparison.Ordinal)) return false;
            name = baseRef.Substring(Prefix.Length);
            int at = name.LastIndexOf('@');
            if (at >= 0)
            {
                map = name.Substring(at + 1);
                name = name.Substring(0, at);
                int mark = map.IndexOf('#');
                if (mark >= 0)
                {
                    hash = map.Substring(mark + 1);
                    map = map.Substring(0, mark);
                }
                if (map.Length == 0) map = null;
            }
            return name.Length > 0;
        }

        /// <summary>The names players know maps by, where the scene's name isn't it (set from the game's level list).</summary>
        public static readonly Dictionary<string, string> DisplayNames = new(StringComparer.Ordinal);

        /// <summary>A scene name as players know the map: "Neuland(Tutorial)" → "Neuland". In the game's language, so
        /// for showing only; Short is what designs hold.</summary>
        public static string DisplayMap(string scene) => scene != null && DisplayNames.TryGetValue(scene, out var known) ? known : Short(scene);

        /// <summary>A scene name without its bracket: "Neuland(Tutorial)" → "Neuland".</summary>
        public static string Short(string scene)
        {
            if (scene == null) return null;
            int paren = scene.IndexOf('(');
            return (paren > 0 ? scene.Substring(0, paren) : scene).Trim();
        }
    }
}
