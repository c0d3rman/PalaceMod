using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using PalaceMod.Builder;
using PalaceMod.Builder.Bosses;
using PalaceMod.Builder.Level;
using PalaceMod.Builder.Studio;
using Pathfinding;
using UnityEngine;

namespace PalaceMod
{
    /// <summary>Lets Craaghelm's four bosses fight on any map: when one appears without the points, parts and waves its
    /// own map has for it, it gets them from the level (BossRig). On their own maps nothing changes.</summary>
    public class BossSupportManager : BaseManager
    {
        private static Log L => Log.For<BossSupportManager>();

        /// <summary>Where a boss without targets of its own is to walk now, by its movement script.</summary>
        private static readonly Dictionary<PathfindMovementEnemy, System.Func<Transform>> Goals = [];

        public override void Awake(Plugin plugin)
        {
            base.Awake(plugin);
            DevCommands.Register("bosses", "bosses [hurt <0-1>]   each Craaghelm boss in the level: phase, health, place, and the points it uses; hurt: take that part of its full health first", args =>
            {
                if (args.Length > 1 && args[0] == "hurt")
                {
                    float part = float.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture);
                    foreach (var tag in Object.FindObjectsOfType<TaggedObject>())
                        if (tag.Hp != null && tag.Tags.Contains(TagManager.ETag.Boss)) tag.Hp.TakeDamage(tag.Hp.maxHp * part);
                }
                return Describe();
            });
        }

        // ---- Lava Golem -------------------------------------------------------------------------------------------------

        [HarmonyPatch(typeof(LavaGolemPhasing), "Start")]
        private static class Golem_Start_Patch
        {
            private static void Prefix(LavaGolemPhasing __instance)
            {
                if (Usable(MapPointsCacher.LavaGolemToPhaseJumpPoints, 4) && Usable(MapPointsCacher.LavaGolemPhaseEndPoints, 3) &&
                    Lands(__instance.gameObject, MapPointsCacher.LavaGolemToPhaseJumpPoints)) return;
                var boss = __instance.gameObject;
                var castle = BossGround.Castle(boss).ToSpot();
                var at = boss.transform.position.ToSpot();
                var ground = BossGround.Find(boss);
                var ring = BossPoints.Ring(ground, castle);
                var rig = BossRig.Create(boss, "Lava Golem points", owned: false);
                // It climbs out near where it came in, then turns up on the other sides.
                var first = BossPoints.Nearest(ring, at.X, at.Z, at);
                var land = new List<Spot> { first };
                land.AddRange(BossPoints.Spread(ring, first, 3));
                // Each recovery is out beyond the place it will come back at.
                var rest = land.Skip(1).Select(p => BossPoints.Nearest(ground, p.X + (p.X - castle.X) * 0.4f, p.Z + (p.Z - castle.Z) * 0.4f, p)).ToList();
                SetStatic(typeof(MapPointsCacher), nameof(MapPointsCacher.LavaGolemToPhaseJumpPoints), land.Select((p, i) => rig.Point($"Phase {i + 1}", p.ToVector())).ToList());
                SetStatic(typeof(MapPointsCacher), nameof(MapPointsCacher.LavaGolemPhaseEndPoints), rest.Select((p, i) => rig.Point($"Rest {i + 1}", p.ToVector())).ToList());
                L.Info($"Lava Golem: lands at {string.Join(" ", land)}, recovers at {string.Join(" ", rest)}");
            }
        }

        [HarmonyPatch(typeof(LavaGolemPhasing), "PutToJumpState")]
        private static class Golem_Jump_Patch
        {
            // A landing is refused more than 0.1 m off the walkable ground, which moves as gates and walls fall.
            private static void Prefix(LavaGolemPhasing __instance, bool isToRegen, int ___regenedTimes)
            {
                var points = MapPointsCacher.LavaGolemToPhaseJumpPoints;
                if (!isToRegen && points != null && ___regenedTimes < points.Count) Resnap(__instance.gameObject, points[___regenedTimes]);
            }
        }

        // ---- Crystal Dragon ---------------------------------------------------------------------------------------------

        [HarmonyPatch(typeof(CrystalDragonPhasing), "Start")]
        private static class Dragon_Start_Patch
        {
            private const float FlyHeight = 100f;

            private static void Prefix(CrystalDragonPhasing __instance, PathfindMovementEnemy ___enemyPathfind)
            {
                bool own = MapPointCrystalDragon.FlyPoints is { Count: >= 3 } fly && fly.All(f => f.PointAir != null && f.PointLand != null) &&
                           MapPointCrystalDragon.CrystalPathPoints != null && MapPointCrystalDragon.CrystalPathPoints.All(p => p != null) &&
                           Lands(__instance.gameObject, fly.Select(f => f.PointLand));
                if (own && !MapPointCrystalDragon.FlyPoints.Any(f => IsOurs(f.PointLand))) return;
                var boss = __instance.gameObject;
                if (!own)
                {
                    var castle = BossGround.Castle(boss).ToSpot();
                    var at = boss.transform.position.ToSpot();
                    var ground = BossGround.Find(boss);
                    var rig = BossRig.Create(boss, "Crystal Dragon points", owned: false);
                    var way = BossPoints.Spiral(ground, castle, at, 5);
                    var land = BossPoints.Spread(BossPoints.Ring(ground, castle), at, 3);
                    SetStatic(typeof(MapPointCrystalDragon), nameof(MapPointCrystalDragon.CrystalPathPoints), way.Select((p, i) => rig.Point($"Way {i + 1}", p.ToVector())).ToList());
                    SetStatic(typeof(MapPointCrystalDragon), nameof(MapPointCrystalDragon.FlyPoints), land.Select((p, i) => new MapPointCrystalDragon.MapFlyPoint
                    {
                        PointLand = rig.Point($"Land {i + 1}", p.ToVector()),
                        PointAir = rig.Point($"Air {i + 1}", p.ToVector() + Vector3.up * FlyHeight),
                    }).ToList());
                    L.Info($"Crystal Dragon: walks by {string.Join(" ", way)}, flies to {string.Join(" ", land)}");
                }
                var mover = ___enemyPathfind != null ? ___enemyPathfind : __instance.GetComponent<PathfindMovementEnemy>();
                if (mover == null) return;
                // Its own way points are found by tag; ours belong to each dragon, so two of them don't mix theirs up.
                Goals[mover] = () =>
                {
                    int i = Priv.Get<int>(__instance, "crystalPathPointIndex");
                    var points = MapPointCrystalDragon.CrystalPathPoints;
                    return __instance.CurrentPhase == CrystalDragonPhasing.CrystalDragonPhase.CRYSTAL && points != null && i < points.Count ? points[i] : null;
                };
                // Its last way point is within reach of the castle on its own map; elsewhere it looks further.
                foreach (var p in mover.targetPriorities) if (p.mustHaveTags.Contains(TagManager.ETag.CastleCenter)) p.range = Mathf.Max(p.range, 10000f);
            }
        }

        [HarmonyPatch(typeof(CrystalDragonPhasing), "PutToFlyState")]
        private static class Dragon_Fly_Patch
        {
            private static void Prefix(CrystalDragonPhasing __instance, Transform flyPoint, bool checkLand)
            {
                if (checkLand) Resnap(__instance.gameObject, flyPoint);
            }
        }

        // ---- The Scrapper -----------------------------------------------------------------------------------------------

        [HarmonyPatch(typeof(TheScrapperController), "Start")]
        private static class Scrapper_Start_Patch
        {
            // Lines: 0 is the one it came by.
            private static readonly float[] Marks = [1f, 0.8f, 0.6f, 0.4f, 0.3f, 0.2f, 0.1f];
            private static readonly BossRig.Call[][] Waves =
            [
                [new("E Steam Centurion", 6, 0.24f, 3.5f, 0), new("E Steam Centurion", 6, 0.24f, 5.7f, 0), new("E Steam Centurion", 6, 0.24f, 7.9f, 0)],
                [new("E Crossbow Turrets", 12, 1f, 0f, 0), new("E Clockwork Oliphaunt", 2, 6f, 6.5f, 0)],
                [new("E Small Construct Insect", 30, 0.48f, 0f)],
                [new("E Medium Construct Insect", 20, 0.48f, 0f)],
                [new("E Medium Construct Insect", 15, 0.48f, 0f), new("E Gyro Blade", 10, 0.96f, 1.2f)],
                [new("E Gyro Blade", 20, 0.48f, 0f), new("E Forge Golems", 5, 1.6f, 1.84f)],
                [new("E Gyro Blade", 20, 0.48f, 0f), new("E Forge Golems", 5, 1.6f, 1.84f), new("E Small Construct Insect", 20, 0.48f, 0f)],
            ];

            private static void Prefix(TheScrapperController __instance)
            {
                if (__instance.jumpEntries != null || __instance.hp == null) return;
                var boss = __instance.gameObject;
                var at = boss.transform.position.ToSpot();
                var jumps = BossPoints.Spread(BossPoints.Ring(BossGround.Find(boss), BossGround.Castle(boss).ToSpot()), at, 4);
                var rig = BossRig.Create(boss, "Scrapper", owned: true);
                var entries = rig.Point("Jump points", Vector3.zero).gameObject.AddComponent<MapJumpEntries>();
                entries.nextPointSelectionType = MapJumpEntries.NextPointSelectionType.Cycle;
                for (int i = 0; i < jumps.Count; i++)
                {
                    var p = rig.Point($"Jump {i + 1}", jumps[i].ToVector());
                    p.SetParent(entries.transform, true);
                }
                __instance.jumpEntries = entries;
                rig.CallWaves(__instance.hp, Marks, Waves, Around(boss));
                L.Info($"The Scrapper: jumps to {string.Join(" ", jumps)}");
            }
        }

        // ---- Construct Colossus -----------------------------------------------------------------------------------------

        [HarmonyPatch(typeof(ConstructColossusController), "Awake")]
        private static class Colossus_Awake_Patch
        {
            private static readonly float[] Marks = [0.9f, 0.7f, 0.5f, 0.35f, 0.2f];
            private static readonly BossRig.Call[][] Waves =
            [
                [new("E Gear Grinder", 2, 0.8f, 0f, 0), new("E Steam Centurion", 10, 1.2f, 0f, 0), new("E Piston Lancers", 15, 1f, 1f, 0), new("E Cannoneer", 6, 1.4f, 6f, 0)],
                [new("E Buggy Tank", 5, 3.6f, 0f, 1), new("E Forge Golems", 6, 1.2f, 1f, 1), new("E Bolt Launchers", 15, 1.4f, 2f, 1), new("E Aegis Sentinel", 2, 6f, 0f, 1), new("E Quarry Drone", 2, 6f, 0f, 1)],
                [new("E Bolt Launchers", 12, 1.2f, 0f, 2), new("E Crossbow Turrets", 12, 0.8f, 0f, 2), new("E Aegis Sentinel", 2, 6f, 0f, 2), new("E Cannoneer", 8, 1.6f, 1f, 2)],
                [new("E Gear Grinder", 2, 0.8f, 0f, 3), new("E Steam Centurion", 10, 1.2f, 0f, 3), new("E Piston Lancers", 15, 1f, 1f, 3), new("E Cannoneer", 6, 1.4f, 6f, 3)],
                [new("E Buggy Tank", 5, 3.6f, 0f, 2), new("E Forge Golems", 5, 1.2f, 1f, 2), new("E Bolt Launchers", 15, 1.4f, 2f, 2), new("E Aegis Sentinel", 2, 6f, 0f, 2), new("E Quarry Drone", 2, 6f, 0f, 2)],
            ];
            /// <summary>What appears at each part when the Colossus reaches it.</summary>
            private static readonly BossRig.Call[][] AtPart =
            [
                [new("E Medium Construct Insect", 15, 0.12f, 1f), new("E Gyro Blade", 10, 0.24f, 2.2f)],
                [new("E Gyro Blade", 15, 0.12f, 1f), new("E Small Construct Insect", 20, 0.12f, 1f), new("E Medium Construct Insect", 5, 0.2f, 2.2f)],
                [new("E Gyro Blade", 15, 0.12f, 1f), new("E Small Construct Insect", 20, 0.12f, 1f), new("E Scythe Roller", 5, 0.2f, 2.2f)],
            ];

            private static void Prefix(ConstructColossusController __instance, List<ConstructColossusController.TargetItem> ____targets, List<ConstructColossusController.SpawnerItem> ____spawners)
            {
                if (____targets == null || ____targets.Count == 0 || ____targets.All(t => t.Target != null)) return;
                var boss = __instance.gameObject;
                var at = boss.transform.position.ToSpot();
                var spots = BossPoints.Spread(BossPoints.Ring(BossGround.Find(boss), BossGround.Castle(boss).ToSpot()), at, ____targets.Count);
                var rig = BossRig.Create(boss, "Colossus", owned: true);
                for (int i = 0; i < ____targets.Count; i++)
                {
                    var item = ____targets[i];
                    var part = BossPart.Create(rig, item.Attack, spots[i].ToVector(), out var renderers);
                    item.Target = part;
                    item.TargetRenderers = renderers;
                    item.ObjectsToActivate_PickUpStarted = Present(item.ObjectsToActivate_PickUpStarted);
                    item.ObjectsToActivate_PickUpProcessStarted = Present(item.ObjectsToActivate_PickUpProcessStarted);
                    item.ObjectsToActivate_PickUpFinished = Present(item.ObjectsToActivate_PickUpFinished);
                    // Not on the part itself: that is switched off once it's picked up, and the spawning with it.
                    var place = rig.Point($"Spawner {i + 1}", part.transform.position);
                    var spawner = place.gameObject.AddComponent<InstantEnemySpawn>();
                    spawner.wave = rig.MakeWave(AtPart[Mathf.Min(i, AtPart.Length - 1)], place);
                    ____spawners.Add(new ConstructColossusController.SpawnerItem { Target = part, Spawner = spawner });
                }
                // On its own map a camera cut starts the pick-up and the Colossus can't be hurt until it does; without
                // one it would wait forever.
                var pickUp = __instance.GetComponentInChildren<ConstructColossusPickUpHandler>(true);
                if (pickUp != null)
                {
                    Priv.Set(pickUp, "_waitForTransition", false);
                    Priv.Set(pickUp, "_canStartPickingUp", true);
                }
                var mover = boss.GetComponent<PathfindMovementEnemy>();
                if (mover != null)
                    Goals[mover] = () =>
                    {
                        int i = Priv.Get<int>(__instance, "_nextTargetIdx") - 1;
                        return Priv.Get<bool>(__instance, "stopPickup") || i < 0 || i >= ____targets.Count ? null : ____targets[i].Target.transform;
                    };
                if (boss.GetComponent<Hp>() is { } hp) rig.CallWaves(hp, Marks, Waves, Around(boss));
                L.Info($"Construct Colossus: its parts lie at {string.Join(" ", spots)}");
            }

            private static GameObject[] Present(GameObject[] list) => (list ?? []).Where(g => g != null).ToArray();
        }

        // ---- Movement ---------------------------------------------------------------------------------------------------

        [HarmonyPatch(typeof(PathfindMovementEnemy), "FindMoveToTarget")]
        private static class Goal_Patch
        {
            private static void Postfix(PathfindMovementEnemy __instance, ref Vector3 __result, ref TaggedObject ___seekToTaggedObj, ref bool ___currentlyWalkingHome, ref bool ___currentlyChasingPlayer, bool __runOriginal)
            {
                // A level that steers the boss itself (movement, moveTo) has skipped the original and keeps its say.
                if (Goals.Count == 0 || !__runOriginal || !Goals.TryGetValue(__instance, out var goal)) return;
                var to = goal();
                if (to == null) return;
                __result = to.position;
                ___seekToTaggedObj = to.GetComponent<TaggedObject>();
                ___currentlyWalkingHome = false;
                ___currentlyChasingPlayer = false;
            }
        }

        [HarmonyPatch(typeof(PathfindMovementEnemy), "Start")]
        private static class BackupGraph_Patch
        {
            // The Scrapper's second graph (walls as if their gates were open) is only on its own map; asking for a graph
            // that isn't there throws halfway through Start.
            private static void Prefix(PathfindMovementEnemy __instance)
            {
                string name = __instance.backupMovementGraph;
                if (string.IsNullOrEmpty(name) || HasGraph(name)) return;
                __instance.backupMovementGraph = HasGraph("Player Units S") ? "Player Units S" : HasGraph("Enemy Units L") ? "Enemy Units L" : name;
                L.Debug($"{__instance.name}: no graph \"{name}\" here, using \"{__instance.backupMovementGraph}\"");
            }

            private static bool HasGraph(string name)
            {
                foreach (var g in AstarPath.active?.data.graphs ?? []) if (g != null && g.name == name) return true;
                return false;
            }
        }

        // ---- Shared -----------------------------------------------------------------------------------------------------

        public override void Update()
        {
            if (Goals.Count == 0 || Time.frameCount % 60 != 0) return;
            foreach (var gone in Goals.Keys.Where(m => m == null).ToList()) Goals.Remove(gone);
        }

        /// <summary>Points the game's static list holds for the loaded map (a list left from the last map has only
        /// destroyed ones).</summary>
        private static bool Usable(List<Transform> points, int count) => points != null && points.Count >= count && points.All(p => p != null);

        /// <summary>Whether the map's own landing places are still on the ground: a custom level can have replaced it.</summary>
        private static bool Lands(GameObject boss, IEnumerable<Transform> points)
        {
            if (BuilderServices.Sessions.Current?.Level is not { } level || string.IsNullOrEmpty(level.Base) || level.Base == "map") return true;
            return points.All(p => (BossGround.Snap(boss, p.position) - p.position).magnitude < 3f);
        }

        private static bool IsOurs(Transform point) => point != null && point.GetComponentInParent<BossRig>() != null;

        private static void Resnap(GameObject boss, Transform point)
        {
            if (IsOurs(point)) point.position = BossGround.Snap(boss, point.position);
        }

        /// <summary>A short spawn line that moves with the boss, for the enemies that climb out of it.</summary>
        private static Transform Around(GameObject boss)
        {
            var line = new GameObject("PalaceMod wave spawns").transform;
            line.SetParent(boss.transform, false);
            foreach (float x in new[] { -3f, 3f })
            {
                var end = new GameObject("End").transform;
                end.SetParent(line, false);
                end.localPosition = new Vector3(x, 0f, 3f);
            }
            return line;
        }

        private static void SetStatic(System.Type type, string property, object value) => AccessTools.PropertySetter(type, property).Invoke(null, [value]);

        // ---- Dev --------------------------------------------------------------------------------------------------------

        private static string Describe()
        {
            var lines = new List<string>();
            void Add(Component boss, string phase, IEnumerable<Transform> points)
            {
                var hp = boss.GetComponent<Hp>();
                lines.Add($"{boss.name}: {phase}, hp {hp.HpValue:0}/{hp.maxHp:0}{(hp.invulnerable ? " invulnerable" : "")}, at {boss.transform.position.ToSpot()}, " +
                          $"points {string.Join(" ", (points ?? []).Select(p => p == null ? "gone" : p.position.ToSpot().ToString()))}");
            }
            foreach (var b in Object.FindObjectsOfType<LavaGolemPhasing>())
                Add(b, $"{Priv.Get<object>(b, "currentPhase")} after {Priv.Get<int>(b, "regenedTimes")} recoveries", MapPointsCacher.LavaGolemToPhaseJumpPoints);
            foreach (var b in Object.FindObjectsOfType<CrystalDragonPhasing>())
                Add(b, $"{b.CurrentPhase}, way point {Priv.Get<int>(b, "crystalPathPointIndex")}, flights {(Priv.Get<bool>(b, "point1Visited") ? 1 : 0) + (Priv.Get<bool>(b, "point2Visited") ? 1 : 0)}", MapPointCrystalDragon.CrystalPathPoints);
            foreach (var b in Object.FindObjectsOfType<TheScrapperController>())
                Add(b, $"size {b.currentPhase}{(b.jumpBehaviour.IsJumping ? " jumping" : "")}, waves called {Waves(b.hp)}", b.jumpEntries == null ? null : b.jumpEntries.transform.Cast<Transform>());
            foreach (var b in Object.FindObjectsOfType<ConstructColossusController>())
                Add(b, $"part {Priv.Get<int>(b, "_nextTargetIdx")}{(Priv.Get<bool>(b, "stopPickup") ? " (has all)" : "")}, attacks on {Priv.Get<List<ConstructColossusController.TargetItem>>(b, "_targets").Count(t => t.Attack.gameObject.activeSelf)}, waves called {Waves(b.GetComponent<Hp>())}",
                    Priv.Get<List<ConstructColossusController.TargetItem>>(b, "_targets").Select(t => t.Target == null ? null : t.Target.transform));
            return lines.Count > 0 ? string.Join("\n", lines) : "none";

            static int Waves(Hp hp)
            {
                foreach (var s in Object.FindObjectsOfType<SpawnerWithHpTrigger>())
                    if (Priv.Get<Hp>(s, "hp") == hp) return Priv.Get<int>(typeof(SpawnerWithTrigger), "currentWave", s) + 1;
                return 0;
            }
        }
    }
}
