using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

/*
    On-disk shape of a savestate: plain classes with public fields, written with Newtonsoft.Json (Unity's JsonUtility
    skips nested types from plugin assemblies). Unity's Vector3/Quaternion are stored as V3/Q4.

    A state is the game's own mid-level save data captured at that moment (every SaveLoadEntity's OnSave: buildings,
    upgrades, building HP and tags, gold, wave, score, research timers, shrine XP, ...) plus what the native format
    misses: time within the day/night, enemies, spawn progress, units, king, coins on the ground, RNG, per-day stats.
*/
namespace PalaceMod
{
    public enum SaveStateKind
    {
        /// <summary>Saved by the player from the savestates menu (or the API with no kind).</summary>
        Manual,
        /// <summary>The single quick-save slot (quick save key).</summary>
        Quick,
        /// <summary>Taken automatically shortly after each sunrise.</summary>
        AutoDawn,
        /// <summary>Taken automatically right before each night starts (still daytime).</summary>
        AutoDusk,
        /// <summary>Taken automatically right before a state is loaded, so a load can be undone.</summary>
        BeforeLoad,
        /// <summary>Retry night's own slot, taken when a night starts (still daytime) while the automatic dusk states
        /// are off. One file, overwritten each night; not listed in the savestates menu.</summary>
        NightStart,
    }

    [Serializable]
    internal class SaveStateData
    {
        public const int CurrentFormat = 1;

        public int format = CurrentFormat;
        public string modVersion;
        public string gameVersion;

        // Metadata (also shown in the browser).
        public string name;
        public string kind;
        /// <summary>What the state is filed under: the scene name, or "Builder/&lt;pack&gt;/&lt;level&gt;" (LevelPin.Key).</summary>
        public string level;
        /// <summary>The scene it was captured in (null in states from before Builder levels had states: level is the scene).</summary>
        public string scene;
        /// <summary>The Builder level and its version, for states captured in a custom session; null otherwise.</summary>
        public Builder.Model.LevelPin builder;
        public string createdUtc;
        /// <summary>EnemySpawner.Wavenumber at capture: -1 on the first day, n during night n+1 and the day after it.</summary>
        public int wave;
        public int waveCount;
        public bool night;
        public int gold;
        public int score;
        public int unitsAlive;
        public int enemiesAlive;

        public NativeSave native = new();
        public bool hasDawn;
        public NativeSave dawn = new();

        public string randomState;
        public LevelStats stats = new();
        public TimeData time = new();
        public KingData king = new();
        public List<HpData> playerHp = [];
        public List<UnitData> units = [];
        public List<FlagData> knockedOutTonight = [];
        /// <summary>Temple upgrades bought that day (active tonight). The game's own save writes them as already
        /// used, so a load would otherwise lose tonight's effect.</summary>
        public List<string> templesTonight = [];
        public List<EnemyData> enemies = [];
        public List<V3> freeCoins = [];
        /// <summary>Energy cores (Craaghelm's second currency) in total, and the ones lying on the ground.</summary>
        public int energyCores;
        public List<V3> freeEnergyCores = [];
        /// <summary>Enemies a death has queued but the game hasn't put on the map yet (EnemySpawner.QueueDeathSpawn).</summary>
        public List<DeathSpawnData> deathSpawns = [];
        /// <summary>Buildings an energy core has powered up for the coming night, or that fire tonight (Ancient Cannon).</summary>
        public List<string> poweredUp = [];
        /// <summary>Paths and bridges (CutOpenPathInteractor): whether each was already toggled today.</summary>
        public List<FlagData> pathsToggled = [];
        public bool hasSpawner;
        public SpawnerData spawner = new();

        /// <summary>Other features' in-level state (SaveStates.RegisterState), by id. Empty in states saved before
        /// this existed; those features then keep what the level reload gave them.</summary>
        public Dictionary<string, JToken> mods = [];

        /// <summary>In memory only: the loadout was swapped after capture (debug menu), so health is restored as a
        /// fraction of the reloaded maximum (perks change maximums) and the king's attack cooldowns start fresh.</summary>
        [JsonIgnore] public bool loadoutChanged;
    }

    [Serializable]
    internal struct V3
    {
        public float x, y, z;
        public static implicit operator V3(Vector3 v) => new() { x = v.x, y = v.y, z = v.z };
        public static implicit operator Vector3(V3 v) => new(v.x, v.y, v.z);
    }

    [Serializable]
    internal struct Q4
    {
        public float x, y, z, w;
        public static implicit operator Q4(Quaternion q) => new() { x = q.x, y = q.y, z = q.z, w = q.w };
        public static implicit operator Quaternion(Q4 q) => q.x == 0f && q.y == 0f && q.z == 0f && q.w == 0f ? Quaternion.identity : new(q.x, q.y, q.z, q.w);
    }

    [Serializable]
    internal class NativeSave
    {
        public List<IntEntry> ints = [];
        public List<FloatEntry> floats = [];
        public List<BoolEntry> bools = [];
        public List<StringEntry> strings = [];
        public List<IntArrayEntry> intArrays = [];
        public List<IntArrayEntry> tagArrays = [];
        public List<string> loadout = [];
        public bool hadRestarts;
        public int etSeed;
        public int highestScoreThisRun;
        public bool runComplete;
    }

    [Serializable] internal class IntEntry { public string key; public int value; }
    [Serializable] internal class FloatEntry { public string key; public float value; }
    [Serializable] internal class BoolEntry { public string key; public bool value; }
    [Serializable] internal class StringEntry { public string key; public string value; }
    [Serializable] internal class IntArrayEntry { public string key; public int[] value; }

    [Serializable]
    internal class LevelStats
    {
        public bool valid;
        public int highscore;
        public List<int> dayToDayScore = [];
        public List<int> dayToDayNetworth = [];
        /// <summary>PlayerInteraction's running total of gold earned (feeds the next day's net-worth entry).</summary>
        public int networth;
    }

    [Serializable]
    internal class TimeData
    {
        public float currentNightLength;
        public float remainingAutoDayTime;
        public float remainingAutoNightTime;
    }

    [Serializable]
    internal class KingData
    {
        public bool valid;
        public V3 position;
        public Q4 meshRotation;
        public float hp;
        public float maxHp;
        public float knockedOutFor;
        public bool quickReviveAvailable = true;
        public float manualCooldown;
        public float autoCooldown;
    }

    [Serializable]
    internal class HpData
    {
        public string path;
        public float hp;
        public float maxHp;
    }

    [Serializable]
    internal class UnitData
    {
        public string path;
        public V3 position;
        public Q4 rotation;
        public float hp;
        public float maxHp;
        public V3 home;
        public bool hold;
        public bool follow;
        public int[] groups = [];
    }

    [Serializable]
    internal class FlagData
    {
        public string path;
        public bool value;
    }

    [Serializable]
    internal class EnemyData
    {
        /// <summary>Prefab name for spawned enemies; empty for enemies placed in the scene.</summary>
        public string prefab;
        /// <summary>Hierarchy path for enemies placed in the scene; empty for spawned ones.</summary>
        public string scenePath;
        public V3 position;
        public Q4 rotation;
        public List<EnemyHp> hps = [];
        public float[] damage = [];
        public float[] cooldowns = [];
        public float[] speeds = [];
        /// <summary>Where each mover walks back to (a thief's escape point); empty in older states.</summary>
        public V3[] homes = [];
        /// <summary>For thieves: time left at the target (negative once it has stolen) and the gold it carries.</summary>
        public bool thief;
        public float thiefHold;
        public int thiefStolen;
        /// <summary>Custom levels: what its wave group leaves in level resources (JSON), or empty.</summary>
        public string drops;
        /// <summary>Its entity in a custom level's behaviour (Builder RestoredEnemies); null without one, and in older states.</summary>
        public string logicId;
    }

    [Serializable]
    internal class DeathSpawnData
    {
        public string prefab;
        public V3 position;
        public Q4 rotation;
        public bool elite;
    }

    [Serializable]
    internal class EnemyHp
    {
        /// <summary>Which part of a multi-unit enemy (riders spawned as a group): names below its root, "" for the
        /// root itself, null in older states. The position is that part's own.</summary>
        public string path;
        public V3 position;
        public float hp;
        public float maxHp;
        public float hpOriginal;
        public int coins;
        public bool elite;
        public bool afterlife;
    }

    [Serializable]
    internal class SpawnerData
    {
        public int wavenumber;
        public bool spawning;
        public float lastSpawnPeriodDuration;
        public float lastSpawnPeriodClock;
        public float timeSinceSpawningEnded;
        public int totalEnemiesSpawnedThisWave;
        public List<SpawnData> spawns = [];
    }

    [Serializable]
    internal class SpawnData
    {
        public float wait;
        public int spawned;
        public bool finished;
        public int[] coins = [];
    }
}
