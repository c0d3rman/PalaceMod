using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using BepInEx;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

/*
    Public savestate API. Other features (e.g. "retry the last night") build on this; see CLAUDE.md.

        var dusk = SaveStates.Latest(SaveStates.CurrentLevel, SaveStateKind.AutoDusk);   // right before the last night
        if (dusk != null && SaveStates.CanRestore(dusk, out _)) SaveStates.Restore(dusk);
        SaveStates.AutoCaptured += state => ...;

    States live on disk under BepInEx/PalaceMod/SaveStates/<level>/<id>.json (+ .png thumbnail), never in the game's
    own save folder. Restoring reloads the level from the captured data and then puts back everything the game's save
    format misses; it takes about a second, and Restored fires when it's done.
*/
namespace PalaceMod
{
    /// <summary>A savestate on disk: metadata plus its data, loaded on first use.</summary>
    public sealed class SaveStateInfo
    {
        internal SaveStateData Data { get; private set; }

        public string Id { get; }
        /// <summary>What the state is filed under: the scene name, or for a Builder level "Builder/&lt;pack&gt;/&lt;level&gt;".</summary>
        public string Level => Data.level;
        /// <summary>The scene the state was captured in (the host map for a Builder level).</summary>
        public string Scene => string.IsNullOrEmpty(Data.scene) ? Data.level : Data.scene;
        /// <summary>The Builder level (and its version) the state was captured in; null for vanilla levels.</summary>
        public Builder.Model.LevelPin Builder => Data.builder;
        public string Name => Data.name;
        public SaveStateKind Kind { get; }
        /// <summary>EnemySpawner.Wavenumber when captured: -1 on the first day; n during night n+1 and the day after it.</summary>
        public int Wave => Data.wave;
        public int WaveCount => Data.waveCount;
        /// <summary>The night number a player would call it (1-based): the night being fought, or the next one if day.</summary>
        public int NightNumber => Data.night ? Data.wave + 1 : Data.wave + 2;
        public bool IsNight => Data.night;
        public int Gold => Data.gold;
        /// <summary>Energy cores, banked and on the ground (0 outside Craaghelm).</summary>
        public int EnergyCores => Data.energyCores;
        public int Score => Data.score;
        public int UnitsAlive => Data.unitsAlive;
        public int EnemiesAlive => Data.enemiesAlive;
        public DateTime CreatedUtc { get; }
        public string JsonPath { get; }
        public string ThumbnailPath => Path.ChangeExtension(JsonPath, ".png");

        /// <summary>"Night 3" during a night, "Day 3" during the day before night 3.</summary>
        public string Moment => IsNight ? $"Night {NightNumber}" : $"Day {NightNumber}";

        internal SaveStateInfo(string jsonPath, SaveStateData data)
        {
            JsonPath = jsonPath;
            Id = Path.GetFileNameWithoutExtension(jsonPath);
            Data = data;
            Kind = Enum.TryParse(data.kind, out SaveStateKind kind) ? kind : SaveStateKind.Manual;
            CreatedUtc = DateTime.TryParse(data.createdUtc, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t)
                ? t : File.GetLastWriteTimeUtc(jsonPath);
        }

        public override string ToString() => $"{Name} ({Kind}, {Level}, {Moment}, {Gold}g)";
    }

    public static class SaveStates
    {
        /// <summary>Folder holding all savestates (one subfolder per level).</summary>
        public static string Root => Path.Combine(Paths.BepInExRootPath, "PalaceMod", "SaveStates");

        /// <summary>What the active level's states are filed under, or null outside a level: its scene name, or in a
        /// Builder session "Builder/&lt;pack&gt;/&lt;level&gt;" (so a custom level's states never mix with its host map's).</summary>
        public static string CurrentLevel => DayNightCycle.Instance != null && EnemySpawner.instance != null ? StateUtil.LevelKey(SceneManager.GetActiveScene().name) : null;

        /// <summary>Raised after any state is captured and written (all kinds).</summary>
        public static event Action<SaveStateInfo> Captured;
        /// <summary>Raised after an automatic dawn or dusk state is captured.</summary>
        public static event Action<SaveStateInfo> AutoCaptured;
        /// <summary>Raised when a restore starts (before the level reloads).</summary>
        public static event Action<SaveStateInfo> Restoring;
        /// <summary>Raised when a restore has finished and the player is back in control.</summary>
        public static event Action<SaveStateInfo> Restored;
        /// <summary>Raised when states are added, removed or renamed (for UIs).</summary>
        public static event Action Changed;

        /// <summary>True from Restore until the restored level is fully set up.</summary>
        public static bool IsRestoring => StateRestorer.Busy;

        /// <summary>The state most recently captured or loaded in this level this session (for "load last state").</summary>
        public static SaveStateInfo Last { get; internal set; }

        // ---- Queries ------------------------------------------------------------------------------------------------

        private static readonly Dictionary<string, (DateTime Stamp, SaveStateInfo Info)> cache = [];

        private static readonly JsonSerializerSettings JsonSettings = new()
        {
            ObjectCreationHandling = ObjectCreationHandling.Replace,
            MissingMemberHandling = MissingMemberHandling.Ignore,
            Formatting = Formatting.None,
        };

        /// <summary>All states for a level (default: the current one), newest first. Unreadable files are skipped.</summary>
        public static IReadOnlyList<SaveStateInfo> List(string level = null)
        {
            level ??= CurrentLevel;
            if (string.IsNullOrEmpty(level)) return [];
            string dir = LevelFolder(level);
            if (!Directory.Exists(dir)) return [];
            var result = new List<SaveStateInfo>();
            foreach (string file in Directory.GetFiles(dir, "*.json"))
            {
                var info = Read(file);
                if (info != null) result.Add(info);
            }
            return result.OrderByDescending(s => s.CreatedUtc).ToList();
        }

        /// <summary>Newest state of a kind for a level (default: the current one), or null.</summary>
        public static SaveStateInfo Latest(string level = null, SaveStateKind? kind = null) =>
            List(level).FirstOrDefault(s => kind == null || s.Kind == kind);

        /// <summary>Finds a state of the current level by id or (case-insensitive) name.</summary>
        public static SaveStateInfo Find(string idOrName, string level = null) =>
            List(level).FirstOrDefault(s => s.Id == idOrName) ??
            List(level).FirstOrDefault(s => string.Equals(s.Name, idOrName, StringComparison.OrdinalIgnoreCase));

        // ---- Capture / restore --------------------------------------------------------------------------------------

        /// <summary>Whether the current moment can be captured; reason says why not.</summary>
        public static bool CanCapture(out string reason) => StateCapture.CanCapture(out reason);

        /// <summary>Captures the current moment and writes it to disk. Throws InvalidOperationException with a
        /// player-facing reason when it can't (see CanCapture).</summary>
        /// <param name="name">Display name; null picks one ("State 3", "Quick save", "Dawn 4"...).</param>
        public static SaveStateInfo Capture(string name = null, SaveStateKind kind = SaveStateKind.Manual)
        {
            if (!Feature<SaveStatesManager>.On) throw new InvalidOperationException("Gameplay-changing features are turned off (Settings > Mods > General)");
            if (!CanCapture(out string reason)) throw new InvalidOperationException(reason);
            string level = CurrentLevel;
            var data = StateCapture.Capture();
            data.kind = kind.ToString();
            data.name = name ?? DefaultName(level, kind, data);
            var info = Write(level, kind, data);
            Last = info;
            Prune(level);
            Log.For<SaveStatesManager>().Info($"Captured {info} -> {info.JsonPath}; {StateRestorer.Summary()}");
            Captured?.Invoke(info);
            if (kind is SaveStateKind.AutoDawn or SaveStateKind.AutoDusk) AutoCaptured?.Invoke(info);
            Changed?.Invoke();
            return info;
        }

        /// <summary>Whether a state can be loaded now; reason says why not.</summary>
        public static bool CanRestore(SaveStateInfo state, out string reason) => StateRestorer.CanRestore(state, out reason);

        /// <summary>Starts loading a state into the current level (same level only). Marks the run with
        /// GameplayImpact. Throws InvalidOperationException with a player-facing reason when it can't.</summary>
        public static void Restore(SaveStateInfo state)
        {
            if (!Feature<SaveStatesManager>.On) throw new InvalidOperationException("Gameplay-changing features are turned off (Settings > Mods > General)");
            if (!CanRestore(state, out string reason)) throw new InvalidOperationException(reason);
            StateRestorer.Begin(state);
        }

        /// <summary>Loads a state as a retry of the same run (Retry Night): marked with <paramref name="reason"/>, and the
        /// game keeps saving the run afterwards, as after its own retry-day. Throws like Restore.</summary>
        internal static void RestoreAsRetry(SaveStateInfo state, string reason)
        {
            if (!Feature<SaveStatesManager>.On) throw new InvalidOperationException("Gameplay-changing features are turned off (Settings > Mods > General)");
            if (!CanRestore(state, out string why)) throw new InvalidOperationException(why);
            StateRestorer.Begin(state, retry: reason);
        }

        public static void Delete(SaveStateInfo state)
        {
            TryDelete(state.JsonPath);
            TryDelete(state.ThumbnailPath);
            cache.Remove(state.JsonPath);
            if (Last == state) Last = null;
            Thumbnails.Forget(state);
            Changed?.Invoke();
        }

        public static void Rename(SaveStateInfo state, string name)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("name is empty");
            state.Data.name = name.Trim();
            WriteJson(state.JsonPath, state.Data);
            Changed?.Invoke();
        }

        /// <summary>Replaces a state's contents with the current moment, keeping its name and kind.</summary>
        public static SaveStateInfo Overwrite(SaveStateInfo state)
        {
            var fresh = Capture(state.Name, state.Kind);
            if (fresh.JsonPath != state.JsonPath) Delete(state);
            return fresh;
        }

        /// <summary>Captures the current moment in memory and loads it straight back with a different loadout, so
        /// perks and the weapon are applied as at level start while buildings, units, gold and mod state stay. Keeps
        /// an undo state when savestates are on. Throws InvalidOperationException with a player-facing reason.</summary>
        internal static void RestoreWithLoadout(ICollection<Equippable> loadout)
        {
            if (!CanCapture(out string reason)) throw new InvalidOperationException(reason);
            string level = CurrentLevel;
            var data = StateCapture.Capture();
            data.kind = SaveStateKind.Manual.ToString();
            data.name = "Loadout change";
            var names = loadout.Where(e => e != null).Select(e => e.displayName).ToList();
            data.native.loadout = names;
            // Retry-day from here should keep the new loadout too.
            if (data.hasDawn) data.dawn.loadout = [.. names];
            data.loadoutChanged = true;
            // Never written: the path only gives the state an id.
            var info = new SaveStateInfo(Path.Combine(LevelFolder(level), "loadout-change.json"), data);
            if (!StateRestorer.CanRestore(info, out reason)) throw new InvalidOperationException(reason);
            StateRestorer.Begin(info, backup: Feature<SaveStatesManager>.On, asLoadoutChange: true);
        }

        // ---- Mod state ----------------------------------------------------------------------------------------------

        private sealed class StateProvider
        {
            public string Id;
            public Func<JToken> Capture;
            public Action<JToken> Restore;
        }

        private static readonly List<StateProvider> providers = [];
        private static readonly JsonSerializer Serializer = JsonSerializer.Create(new JsonSerializerSettings
        {
            ObjectCreationHandling = ObjectCreationHandling.Replace,
            MissingMemberHandling = MissingMemberHandling.Ignore,
        });

        /// <summary>
        /// Keeps a feature's in-level state in every savestate. <paramref name="capture"/> runs at each capture and
        /// returns a plain serializable object (public fields; V3 for vectors, PathOf names for scene objects), or
        /// null for nothing to keep. <paramref name="restore"/> runs once a load has rebuilt the level (units,
        /// buildings, king and enemies are back, and every manager has seen the new level), before Restored fires.
        /// It isn't called for states saved without this id (older states), so the feature keeps what the reload
        /// gave it. Call in Awake. Both run whether or not the feature is enabled.
        /// </summary>
        public static void RegisterState<T>(string id, Func<T> capture, Action<T> restore) where T : class
        {
            if (string.IsNullOrEmpty(id) || capture == null || restore == null) throw new ArgumentException("id, capture and restore are required");
            providers.RemoveAll(p => p.Id == id);
            providers.Add(new StateProvider
            {
                Id = id,
                Capture = () => capture() is T value ? JToken.FromObject(value, Serializer) : null,
                Restore = token => restore(token.ToObject<T>(Serializer)),
            });
        }

        internal static void CaptureMods(SaveStateData data)
        {
            foreach (var provider in providers)
            {
                try
                {
                    var token = provider.Capture();
                    if (token != null) data.mods[provider.Id] = token;
                }
                catch (Exception e) { Log.For<SaveStatesManager>().Error($"Capturing \"{provider.Id}\" state failed; the state is saved without it", e); }
            }
        }

        internal static void RestoreMods(SaveStateData data)
        {
            if (data.mods == null || data.mods.Count == 0) return;
            int restored = 0;
            foreach (var provider in providers)
            {
                if (!data.mods.TryGetValue(provider.Id, out var token) || token == null || token.Type == JTokenType.Null) continue;
                try
                {
                    provider.Restore(token);
                    restored++;
                }
                catch (Exception e) { Log.For<SaveStatesManager>().Error($"Restoring \"{provider.Id}\" state failed", e); }
            }
            Log.For<SaveStatesManager>().Debug($"Restored mod state: {restored}/{data.mods.Count} ({string.Join(", ", data.mods.Keys)})");
        }

        /// <summary>A scene object's stable name, to find it again after a load with FindByPath.</summary>
        public static string PathOf(Component component) => component == null ? null : new ScenePaths().Of(component.transform);

        /// <summary>Every T in the level (inactive ones included) by its PathOf name.</summary>
        public static Dictionary<string, T> FindByPath<T>() where T : Component =>
            new ScenePaths().Index(UnityEngine.Object.FindObjectsOfType<T>(true));

        internal static void RaiseRestoring(SaveStateInfo s) => Restoring?.Invoke(s);
        internal static void RaiseRestored(SaveStateInfo s) => Restored?.Invoke(s);

        // ---- Disk ---------------------------------------------------------------------------------------------------

        // A Builder key ("Builder/<pack>/<level>") is a folder per part.
        internal static string LevelFolder(string level)
        {
            static string Safe(string part) => new(part.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == '\\' ? '_' : c).ToArray());
            var parts = Builder.Model.LevelPin.IsKey(level) ? level.Split(['/'], 3) : [level];
            return Path.Combine([Root, .. parts.Select(p => p is "" or "." or ".." ? "_" + p : Safe(p))]);
        }

        private static SaveStateInfo Read(string file)
        {
            try
            {
                var stamp = File.GetLastWriteTimeUtc(file);
                if (cache.TryGetValue(file, out var hit) && hit.Stamp == stamp) return hit.Info;
                var data = JsonConvert.DeserializeObject<SaveStateData>(File.ReadAllText(file), JsonSettings);
                if (data == null || data.format > SaveStateData.CurrentFormat || string.IsNullOrEmpty(data.level)) return null;
                var info = new SaveStateInfo(file, data);
                cache[file] = (stamp, info);
                return info;
            }
            catch (Exception e)
            {
                Log.For<SaveStatesManager>().Warn($"Skipping unreadable {file}: {e.Message}");
                return null;
            }
        }

        private static SaveStateInfo Write(string level, SaveStateKind kind, SaveStateData data)
        {
            string dir = LevelFolder(level);
            Directory.CreateDirectory(dir);
            // The quick and night-start slots are one file each that every capture replaces; everything else gets a new file.
            string id = kind == SaveStateKind.Quick ? "quick" : kind == SaveStateKind.NightStart ? "night-start" : $"{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{kind.ToString().ToLowerInvariant()}";
            string json = Path.Combine(dir, id + ".json");
            WriteJson(json, data);
            string png = Path.ChangeExtension(json, ".png");
            TryDelete(png);
            Thumbnails.ForgetPath(png);
            cache.Remove(json);
            // The thumbnail is the frame being drawn now, so it's written at the end of this frame.
            Plugin.Instance.StartCoroutine(StateCapture.WriteThumbnail(png, bytes =>
            {
                if (bytes == null || !File.Exists(json)) return;
                WriteAtomic(png, bytes);
                Thumbnails.ForgetPath(png);
                Changed?.Invoke();
            }));
            return Read(json) ?? throw new IOException($"couldn't read back {json}");
        }

        private static void WriteJson(string path, SaveStateData data) =>
            WriteAtomic(path, System.Text.Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(data, JsonSettings)));

        private static void WriteAtomic(string path, byte[] bytes)
        {
            string tmp = path + ".tmp";
            File.WriteAllBytes(tmp, bytes);
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (Exception e) { Log.For<SaveStatesManager>().Warn($"Couldn't delete {path}: {e.Message}"); }
        }

        // Keeps the newest N automatic states (dawn and dusk together) and the newest few undo states.
        private static void Prune(string level)
        {
            var all = List(level);
            int history = Feature<SaveStatesManager>.Instance?.AutoHistory ?? 40;
            foreach (var old in all.Where(s => s.Kind is SaveStateKind.AutoDawn or SaveStateKind.AutoDusk).Skip(history)) Delete(old);
            foreach (var old in all.Where(s => s.Kind == SaveStateKind.BeforeLoad).Skip(3)) Delete(old);
        }

        private static string DefaultName(string level, SaveStateKind kind, SaveStateData data)
        {
            int night = data.night ? data.wave + 1 : data.wave + 2;
            switch (kind)
            {
                case SaveStateKind.Quick: return "Quick save";
                case SaveStateKind.AutoDawn: return $"Dawn of day {night}";
                case SaveStateKind.AutoDusk:
                case SaveStateKind.NightStart: return $"Before night {night}";
                case SaveStateKind.BeforeLoad: return "Before last load";
            }
            var used = new HashSet<string>(List(level).Select(s => s.Name), StringComparer.OrdinalIgnoreCase);
            for (int i = 1; ; i++)
            {
                string candidate = $"State {i}";
                if (!used.Contains(candidate)) return candidate;
            }
        }
    }
}
