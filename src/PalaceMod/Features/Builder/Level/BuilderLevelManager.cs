using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using PalaceMod.Builder;
using PalaceMod.Builder.Editor;
using PalaceMod.Builder.Level;
using UnityEngine;

/*
    Builder stage 2 (docs/builder-design.md, "Level overlays"): installs the level overlay, runs the one pathfinding
    rescan after a custom level starts, and registers the `builder-level` dev command. The level Studio (where levels
    are edited) is StudioManager. Part of the Builder feature: it follows Builder.Enabled.
*/
namespace PalaceMod
{
    public class BuilderLevelManager : BaseManager
    {
        public override void Awake(Plugin plugin)
        {
            base.Awake(plugin);
            BuilderServices.Overlay = new LevelOverlay();
            RegisterDevCommand();
        }

        // An enemy starts by snapping to the nearest walkable point of its graph (PathfindMovementEnemy.SnapToNavmesh),
        // but A* only looks AstarPath.maxNearestNodeDistance (100 m) far and otherwise returns +infinity: an enemy
        // spawned further than that from its graph (a custom flier line out over the sea, beyond the map's flier
        // surface) is put at an infinite position, never dies and the night never ends. Snap it to its graph's nearest
        // point at any distance instead, and make that its home too (Start set home to the spawn point just before:
        // an idle enemy walks home, and a path to a point off the graph goes nowhere, so it would stand at the edge).
        // Vanilla spawns are always within reach, so they take the game's own path.
        [HarmonyLib.HarmonyPatch(typeof(PathfindMovementEnemy), nameof(PathfindMovementEnemy.SnapToNavmesh))]
        private static class SnapToNavmesh_Patch
        {
            private static bool Prefix(PathfindMovementEnemy __instance, Pathfinding.NNConstraint ___nearestConstraint, ref Vector3 ___homePosition)
            {
                var astar = AstarPath.active;
                if (astar == null || ___nearestConstraint == null) return true;
                var pos = __instance.transform.position;
                if (astar.GetNearest(pos, ___nearestConstraint).node != null) return true;
                var any = new Pathfinding.NNConstraint { constrainDistance = false, graphMask = ___nearestConstraint.graphMask };
                var hit = astar.GetNearest(pos, any);
                if (hit.node == null) return true;
                __instance.transform.position = hit.position;
                if ((___homePosition - pos).sqrMagnitude < 1f) ___homePosition = hit.position;
                // Rounded, so a wave of them collapses into one line plus a count.
                float off = Mathf.Round((hit.position - pos).magnitude / 10f) * 10f;
                Log.For<BuilderManager>().Warn($"{__instance.name.Replace("(Clone)", "").Trim()} spawned ~{off:0} m from its walkable graph: moved onto it (its spawn line is off the graph)");
                return false;
            }
        }

        // Islands stay pruned through navmesh cuts (a building placed, upgraded or destroyed rebuilds its tiles from the
        // scan's mesh, islands included): see GroundGraphs.RepruneTiles. The prefix keeps the tiles the rebuild clears.
        [HarmonyLib.HarmonyPatch(typeof(Pathfinding.Graphs.Navmesh.NavmeshUpdates.NavmeshUpdateSettings), nameof(Pathfinding.Graphs.Navmesh.NavmeshUpdates.NavmeshUpdateSettings.ReloadDirtyTilesImmediately))]
        private static class CutReload_Patch
        {
            private static void Prefix(Pathfinding.NavmeshBase ___graph, List<Vector2Int> ___dirtyTileCoordinates, out Vector2Int[] __state)
            {
                __state = GroundGraphs.HasIslands(___graph) && ___dirtyTileCoordinates.Count > 0 ? ___dirtyTileCoordinates.ToArray() : null;
            }

            private static void Postfix(Pathfinding.NavmeshBase ___graph, Vector2Int[] __state)
            {
                if (__state != null) GroundGraphs.RepruneTiles(___graph, __state);
            }
        }

        public override void Update()
        {
            if (LevelOverlay.ScanAfterFrame >= 0 && Time.frameCount >= LevelOverlay.ScanAfterFrame) ScanAfterLevelStart();
            GroundGraphs.RunPendingScan();
        }

        // Once per custom level start, after Start has run (slots placed, removed ones gone): rebuild the graphs with
        // the new props, check every ground spawn line still reaches the castle, and put unit homes and the king's start
        // on walkable ground.
        private static void ScanAfterLevelStart()
        {
            LevelOverlay.ScanAfterFrame = -1;
            LoopTraceManager.Note("level start rescan");
            var scene = LayoutScene.Host(LevelOverlay.ScanHost);
            if (!scene.IsValid() || !scene.isLoaded || AstarPath.active == null) return;
            try
            {
                long ms = PathCheck.Rescan();
                var routes = PathCheck.Check(scene);
                // On the graphs the level plays on: barracks units standing in water or on a cliff get walkable homes.
                UnitHomes.Settle(scene);
                // The king's start likewise (a field or prop over the host's spot).
                KingStart.Settle(scene);
                Log.For<BuilderManager>().Info($"level start rescan took {ms} ms; paths: {PathCheck.Describe(routes)}; {UnitHomes.LastSettle}; {KingStart.LastSettle}");
                var blocked = routes.Where(r => !r.Reachable).Select(r => r.Line).ToList();
                int standing = PathCheck.BuiltCutters(scene);
                if (blocked.Count > 0 && standing > 0)
                    Log.For<BuilderManager>().Info($"{string.Join(", ", blocked)} closed by the {standing} buildings standing (a resumed or retried run): not a layout problem");
                else if (blocked.Count > 0 && GroundGraphs.DecksToCome)
                    Log.For<BuilderManager>().Info($"{string.Join(", ", blocked)}: no route yet; checked again once the walkable decks are on the ground (ScheduleManager)");
                else if (blocked.Count > 0)
                    Notify.Show($"This layout blocks enemies from {string.Join(", ", blocked)}: they can't reach the castle", NotifyKind.Warning, 8f, "builder-paths");
            }
            catch (Exception e)
            {
                Log.For<BuilderManager>().Error("Rescan after the layout failed", e);
            }
        }

        // A gold mine a layout adds (a copy of a host slot or the standard building) has a building Hp that's never been
        // set up when the mine is built: on the map's own slots the level load leaves it set up, on a copy its
        // TaggedObject only appears in Hp.Start, the frame after the build at the earliest. MineShaft.Update reads
        // buildingHP.TaggedObj every frame once built, so a build that runs before it in a frame (the agent bridge's
        // `build`, the sandbox's) threw a NullReferenceException. Skip that frame.
        [HarmonyLib.HarmonyPatch(typeof(MineShaft), "Update")]
        private static class MineShaft_Update
        {
            private static bool Prefix(MineShaft __instance)
            {
                if (__instance.MyBuildSlot == null || __instance.MyBuildSlot.Level <= 0) return true;
                var hp = __instance.buildingInteractor != null ? __instance.buildingInteractor.buildingHP : null;
                if (hp != null && hp.TaggedObj != null) return true;
                Log.For<BuilderManager>().Debug($"Skipped a frame of {__instance.name}'s mine shaft: its building {(hp == null ? "has no Hp" : "isn't set up yet")}");
                return false;
            }
        }

        // `builder-level` is kept for its graph and spike tools; its editing subcommands are aliases of `builder-studio`.
        private void RegisterDevCommand()
        {
            DevCommands.Register("builder-level",
                "builder-level paths | graphs | enemies | islands [on|off] | spike ... | buildings [kind] | beside | traps | mines | <any builder-studio subcommand>   level tools (editing: see builder-studio)", args =>
            {
                string sub = args.FirstOrDefault()?.ToLowerInvariant();
                switch (sub)
                {
                    case "paths":
                    {
                        var scene = LayoutScene.Host(BuilderServices.Sessions.Current?.HostScene);
                        return PathCheck.Describe(PathCheck.Check(scene));
                    }
                    case "graphs":
                        return "\n" + PathCheck.DescribeGraphs() + "\n" + string.Join("\n", PathCheck.Check(Builder.Studio.StudioShell.Editing ? Builder.Studio.StudioScene.Scene : LayoutScene.Host(BuilderServices.Sessions.Current?.HostScene)).Select(r => $"{r.Line} on {r.Graph}: {r.Detail}"));
                    case "enemies":
                        // Where every live enemy is (an infinite or NaN position is one the pathfinding lost).
                        return "\n" + string.Join("\n", UnityEngine.Object.FindObjectsOfType<PathfindMovementEnemy>().Select(e =>
                        {
                            var p = e.transform.position;
                            return $"{e.name.Replace("(Clone)", "").Trim()} at ({p.x:0.0}, {p.y:0.0}, {p.z:0.0})";
                        }));
                    case "navdump":
                    {
                        // navdump <graph name part, _ for spaces> <file>: the graph's walkable triangles as JSON [[x,y,z]x3, ...] (dev).
                        if (args.Length < 3 || AstarPath.active == null) return "navdump <graph> <file>";
                        var g = AstarPath.active.data.graphs.FirstOrDefault(x => x != null && x.name.IndexOf(args[1].Replace('_', ' '), StringComparison.OrdinalIgnoreCase) >= 0);
                        if (g == null) return "no such graph";
                        var sb = new System.Text.StringBuilder("[");
                        int n = 0;
                        g.GetNodes(node =>
                        {
                            if (!node.Walkable || node is not Pathfinding.TriangleMeshNode t) return;
                            if (n++ > 0) sb.Append(',');
                            var a = (Vector3)t.GetVertex(0); var b = (Vector3)t.GetVertex(1); var c = (Vector3)t.GetVertex(2);
                            sb.Append(FormattableString.Invariant($"[[{a.x:0.00},{a.y:0.00},{a.z:0.00}],[{b.x:0.00},{b.y:0.00},{b.z:0.00}],[{c.x:0.00},{c.y:0.00},{c.z:0.00}],{t.Area}]"));
                        });
                        sb.Append(']');
                        System.IO.File.WriteAllText(args[2], sb.ToString());
                        return $"{n} triangles of {g.name} -> {args[2]}";
                    }
                    case "islands":
                        // islands [on|off]: walkable island nodes per ground graph; on/off switches the re-prune after cuts (dev A/B).
                        if (args.Length > 1) GroundGraphs.RepruneOff = args[1].Equals("off", StringComparison.OrdinalIgnoreCase);
                        return $"\nre-prune after cuts {(GroundGraphs.RepruneOff ? "off" : "on")}\n" + GroundGraphs.DescribeIslands();
                    case "spike":
                        return LevelSpike.Run(args.Length > 1 ? args[1] : "");
                    case "mines":
                    {
                        // Each mine shaft's building Hp: whether it's been set up (see MineShaft_Update).
                        static string Where(Component c) => c == null ? "null" : $"{c.transform.root.name}/{c.name} (active {c.gameObject.activeInHierarchy})";
                        return string.Join("\n", UnityEngine.Object.FindObjectsOfType<MineShaft>(true).Select(m =>
                        {
                            var hp = m.buildingInteractor != null ? m.buildingInteractor.buildingHP : null;
                            return $"{Where(m)}: level {(m.MyBuildSlot != null ? m.MyBuildSlot.Level : -1)}, hp {Where(hp)} set up={hp != null && hp.TaggedObj != null}";
                        }));
                    }
                    case "beside":
                        // What each of the map's slots is copied with (SlotCopy).
                        return "\n" + SlotCopy.Describe(EnemySpawner.instance.gameObject.scene);
                    case "traps":
                        // Every trap of the map: its state, targets in reach and where its own hit areas are.
                        return "\n" + string.Join("\n", UnityEngine.Object.FindObjectsOfType<AutoAttackTrap>().Select(t =>
                            $"{t.GetComponentInParent<BuildSlot>()?.name ?? t.name}: {t.State}, {t.Targets.Count} in reach, hits at " +
                            string.Join(" ", (Priv.Get<List<TrapController>>(t, "_traps") ?? []).Select(x => x == null ? "none" : $"{x.transform.position:0.0}{(x.gameObject.activeInHierarchy ? "" : " (off)")}"))));
                    case "buildings":
                        return "\n" + (args.Length > 1 ? BuildingPrefabs.Diff(EnemySpawner.instance.gameObject.scene, args[1]) : BuildingPrefabs.Describe(EnemySpawner.instance != null ? EnemySpawner.instance.gameObject.scene : default));
                    default:
                        return Builder.Studio.StudioDev.Run(args);
                }
            });
        }
    }
}
