using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BepInEx;
using Newtonsoft.Json.Linq;
using PalaceMod.Builder.Model;
using UnityEngine.SceneManagement;

/*
    The running game's catalogue of maps, scenery, colours and building kinds, and which of it this player can use.

    The scan (GameScan) starts in the background with the mod, or its result is read back from
    PalaceBuilder/cache/game-content.json while the game's files are the same, so it's there long before an editor
    opens; the first use waits for it if it isn't. The game's files hold every DLC's content for everyone: what the
    player doesn't own is left out of every list, and using it is refused by name (Dlc.Missing).
*/
namespace PalaceMod.Builder.Library
{
    /// <summary>The game's DLCs, by the names it gives them itself, so a later one is known without new code.</summary>
    internal static class Dlc
    {
        private static IEnumerable<IDlcProvider.DlcId> All =>
            Enum.GetValues(typeof(IDlcProvider.DlcId)).Cast<IDlcProvider.DlcId>().Where(d => d != IDlcProvider.DlcId.UNKNOWN);

        public static string NameOf(IDlcProvider.DlcId id)
        {
            if (IDlcProvider.DlcIdStringNames.TryGetValue(id, out var name) && !string.IsNullOrEmpty(name)) return name;
            string s = id.ToString().ToLowerInvariant();
            return char.ToUpperInvariant(s[0]) + s.Substring(1);
        }

        /// <summary>The DLC a map is part of, or null.</summary>
        public static string OfMap(string scene)
        {
            if (string.IsNullOrEmpty(scene)) return null;
            foreach (var id in All) if (DlcConfiguration.IsDlcMap(id, scene)) return NameOf(id);
            return null;
        }

        /// <summary>Whether the player can use a DLC's content (null: the base game's).</summary>
        public static bool IsAvailable(string dlc)
        {
            if (dlc == null) return true;
            foreach (var id in All) if (NameOf(id) == dlc) return DlcConfiguration.IsDlcAvailable(id);
            return false;
        }

        /// <summary>The available DLCs in one string: changes when one is bought or the store's service comes up.</summary>
        public static string Owned => string.Join(",", All.Where(d => DlcConfiguration.IsDlcAvailable(d)).Select(NameOf));

        public static string Missing(string what, string dlc) => $"\"{what}\" needs the {dlc} DLC, which isn't available here";
    }

    internal static class GameContent
    {
        private static Task<GameScan> scanning;
        private static SceneryCatalog catalog;

        private static PalaceMod.Log Log => PalaceMod.Log.For<BuilderManager>();

        private static string CacheFile => Path.Combine(Paths.BepInExRootPath, "PalaceBuilder", "cache", "game-content.json");

        /// <summary>Starts reading the game's files in the background (main thread; safe to call again).</summary>
        public static void Begin()
        {
            if (scanning != null) return;
            string data = SceneryLibrary.DataFolder, cache = CacheFile;
            var dlc = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < SceneManager.sceneCountInBuildSettings; i++)
            {
                string scene = Path.GetFileNameWithoutExtension(SceneUtility.GetScenePathByBuildIndex(i));
                if (Dlc.OfMap(scene) is string name) dlc[scene] = name;
            }
            scanning = Task.Run(() => Read(data, cache, dlc));
        }

        private static GameScan Read(string data, string cache, Dictionary<string, string> dlc)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var scan = GameScan.Load(cache, GameScan.KeyOf(data, dlc));
            if (scan != null)
            {
                Log.Info($"Game content: {scan.Meshes.Count} scenery meshes of {scan.Maps.Count} maps, read from the cache in {clock.ElapsedMilliseconds} ms");
                return scan;
            }
            scan = GameScan.Run(data, dlc, w => Log.Warn("Game content: " + w));
            Log.Info($"Game content: {scan.Meshes.Count} scenery meshes, {scan.Buildings.Count} buildings and {scan.Maps.Count(m => m.Scheme != null)} colour schemes of {scan.Maps.Count} maps, read from the game's files in {clock.ElapsedMilliseconds} ms");
            try { scan.Save(cache); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn($"Game content: can't write {cache}: {e.Message}"); }
            return scan;
        }

        /// <summary>Whether the files are read, so using the catalogue won't wait.</summary>
        public static bool Ready => catalog != null || (scanning != null && scanning.IsCompleted);

        /// <summary>What the player can use, for the agent kit.</summary>
        public static JObject ToJson() => new()
        {
            ["format"] = "palace-agent-content",
            ["dlc"] = new JArray(Catalog.MapDlc.Values.Distinct().Where(Has)),
            ["maps"] = new JArray(Catalog.Maps.Where(HasMap).Select(m => new JObject
            {
                ["scene"] = m, ["name"] = SceneryCatalog.DisplayMap(m),
                ["colors"] = Catalog.Colorschemes.ContainsKey(m) ? Catalog.ColorsValue(m) : null,
                ["dlc"] = Catalog.MapDlc.TryGetValue(m, out var dlc) ? dlc : null,
            })),
            ["meshes"] = new JArray(SceneryLibrary.Available.Select(e => new JObject
            {
                ["name"] = e.Name, ["ref"] = e.Ref, ["dlc"] = e.Dlc, ["home"] = e.Home, ["category"] = e.Category,
                ["maps"] = JObject.FromObject(e.Maps.Where(kv => HasMap(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value)),
                ["materials"] = new JArray(e.Materials), ["upright"] = new JArray(e.Upright), ["scale"] = new JArray(e.Scale),
                ["vertices"] = e.Vertices,
                // As it stands at a prop's scale 1, along the mesh's own axes ("upright" turns them).
                ["size"] = new JArray(e.Size.Select((s, i) => (float)Math.Round(s * Math.Abs(e.Scale[i]), 2))),
            })),
        };

        /// <summary>Everything the game's files hold, owned or not. Waits for the scan if it's still running.</summary>
        public static SceneryCatalog Catalog
        {
            get
            {
                if (catalog != null) { NameMaps(); return catalog; }
                Begin();
                try
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    var scan = scanning.Result;
                    if (clock.ElapsedMilliseconds > 50) Log.Info($"Game content: waited {clock.ElapsedMilliseconds} ms for the game's files");
                    catalog = SceneryCatalog.From(scan);
                }
                catch (Exception e)
                {
                    Log.Error("Couldn't read the game's maps, scenery and buildings", (e as AggregateException)?.InnerException ?? e);
                    catalog = new SceneryCatalog();
                }
                NameMaps();
                return catalog;
            }
        }

        /// <summary>The names players know the DLC's maps by; their scenes are only numbered.</summary>
        private static void NameMaps()
        {
            if (SceneryCatalog.DisplayNames.Count > 0 || catalog.MapDlc.Count == 0 || !Builder.Catalog.GameReady) return;
            foreach (var l in LevelProgressManager.instance.levelInfos)
                if (l != null && l.sceneName != null && catalog.MapDlc.ContainsKey(l.sceneName))
                    SceneryCatalog.DisplayNames[l.sceneName] = Builder.Catalog.MapName(l);
        }

        /// <summary>Whether the player can use an entry of the catalogue.</summary>
        public static bool Has(string dlc) => Dlc.IsAvailable(dlc);

        public static IEnumerable<BuildingKind> Buildings => Catalog.Buildings.Where(b => Has(b.Dlc));

        /// <summary>Scene names of the maps whose colours the player can use, in build order.</summary>
        public static IEnumerable<string> ColorMaps => Catalog.Maps.Where(m => Catalog.Colorschemes.ContainsKey(m) && HasMap(m));

        public static bool HasMap(string scene) => !Catalog.MapDlc.TryGetValue(scene, out var dlc) || Has(dlc);
    }
}
