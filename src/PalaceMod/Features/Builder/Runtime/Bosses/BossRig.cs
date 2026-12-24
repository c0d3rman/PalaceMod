using System.Collections.Generic;
using System.Linq;
using PalaceMod.Builder.Level;
using UnityEngine;
using UnityEngine.SceneManagement;

/*
    What Craaghelm's bosses expect to find beside them, built from the level they were put in.

    The four bosses are ordinary prefabs, but on their own maps the scene holds the other half of the fight, and the
    prefab's links to it are empty:
    - Lava Golem: four places to land and three to recover at (MapPointsCacher).
    - Crystal Dragon: three landing places with a point in the air each, and a way round the map (MapPointCrystalDragon).
    - The Scrapper: a list of places to jump to, and seven waves it calls as its health drops.
    - Construct Colossus: three parts lying on the map that it fetches one after the other (each one a new attack),
      enemies that appear at each part, and five waves called by its health.

    A rig is one object in the level's scene holding those. The Scrapper's and the Colossus's belong to that boss and go
    with it (so its waves stop, and the level can be saved again); the Golem's and the Dragon's points are shared by all
    of their kind, since the game keeps them in static lists.
    The waves are the ones the bosses call on their own maps, through the level's own spawn lines.
*/
namespace PalaceMod.Builder.Bosses
{
    internal sealed class BossRig : MonoBehaviour
    {
        /// <summary>The boss this rig belongs to; null for the shared points.</summary>
        public GameObject Boss;
        private bool owned;

        public static BossRig Create(GameObject boss, string name, bool owned)
        {
            var go = new GameObject("PalaceMod boss " + name);
            if (boss.scene.IsValid()) SceneManager.MoveGameObjectToScene(go, boss.scene);
            var rig = go.AddComponent<BossRig>();
            rig.Boss = owned ? boss : null;
            rig.owned = owned;
            return rig;
        }

        private void Update()
        {
            if (owned && Boss == null) Destroy(gameObject);
        }

        public Transform Point(string name, Vector3 at)
        {
            var t = new GameObject(name).transform;
            t.SetParent(transform, false);
            t.position = at;
            return t;
        }

        // ---- Waves ----------------------------------------------------------------------------------------------------

        /// <summary>One group of a called wave. Line: null = at the boss, else the n-th ground spawn line counted from
        /// the one nearest the boss (round again when the level has fewer).</summary>
        internal readonly struct Call
        {
            public readonly string Unit;
            public readonly int Count;
            public readonly float Interval, Delay;
            public readonly int? Line;
            public Call(string unit, int count, float interval, float delay, int? line = null) { Unit = unit; Count = count; Interval = interval; Delay = delay; Line = line; }
        }

        /// <summary>Calls a wave each time the boss's health falls to the next mark.</summary>
        public void CallWaves(Hp hp, float[] marks, Call[][] waves, Transform atBoss)
        {
            var go = new GameObject("Waves");
            go.SetActive(false);
            go.transform.SetParent(transform, false);
            var caller = go.AddComponent<SpawnerWithHpTrigger>();
            Priv.Set(caller, "hp", hp);
            Priv.Set(caller, "hpSegments", marks.ToList());
            Priv.Set(typeof(SpawnerWithTrigger), "waves", caller, waves.Select(w => MakeWave(w, atBoss)).ToList());
            go.SetActive(true);
        }

        public Wave MakeWave(IEnumerable<Call> calls, Transform atBoss)
        {
            var wave = new Wave { difficultyMulti = Difficulty() };
            foreach (var c in calls)
            {
                var prefab = BuilderServices.Catalog.FindUnit(c.Unit)?.Prefab;
                if (prefab == null) { Log.For<BossSupportManager>().Warn($"A boss's wave has no \"{c.Unit}\" to spawn"); continue; }
                wave.spawns.Add(new Spawn(prefab, c.Line is int n ? Line(n, prefab) ?? atBoss : atBoss, c.Count, c.Interval, 0, c.Delay));
            }
            return wave;
        }

        /// <summary>Tonight's difficulty, so a level's easier or harder night covers what its boss calls.</summary>
        private static float Difficulty()
        {
            var waves = EnemySpawner.instance != null ? EnemySpawner.instance.waves : null;
            int n = EnemySpawner.instance != null ? EnemySpawner.instance.Wavenumber : -1;
            return waves != null && n >= 0 && n < waves.Count ? waves[n].difficultyMulti : 1f;
        }

        private List<EnemySpawnLine> lines;

        private Transform Line(int n, GameObject prefab)
        {
            var at = Boss != null ? Boss.transform.position : transform.position;
            lines ??= LayoutScene.Lines(gameObject.scene).Where(LayoutScene.IsGroundLine)
                .OrderBy(l => (LayoutScene.LineCenter(l.transform) - at).sqrMagnitude).ToList();
            bool large = prefab.GetComponentInChildren<TaggedObject>(true) is { } t && t.Tags.Contains(TagManager.ETag.LargeUnit);
            var fit = large && lines.Any(l => l.canSpawnBigGround) ? lines.Where(l => l.canSpawnBigGround).ToList() : lines;
            return fit.Count == 0 ? null : fit[n % fit.Count].transform;
        }
    }
}
