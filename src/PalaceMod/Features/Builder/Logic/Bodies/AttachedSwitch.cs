using System.Collections.Generic;
using System.Linq;
using PalaceMod.Builder.Level;
using Pathfinding;
using UnityEngine;
using Object = UnityEngine.Object;

/*
    enable/disable on an object the level already has, when it carries a `schedule` (docs/builder-primitives.md,
    section 1). Without a schedule those inputs only stop the object's rules, as they always have; with one the object
    itself opens and closes:

    - a spawn line: closed, its groups send nobody (they count as sent, so the night still ends), and the night
      preview and the spawn markers leave them out;
    - a build slot or the castle: closed, it can't be built or upgraded, and an empty slot is hidden (the `building`
      action's lock);
    - a prop: gone while it's off. A solid one is taken out of the scanned ground and blocks through a navmesh cut
      instead, which can be switched without a rescan.
*/
namespace PalaceMod.Builder.Logic.Bodies
{
    internal static class AttachedSwitch
    {
        private static readonly HashSet<Transform> closed = [];
        private static readonly Dictionary<GameObject, NavmeshCut> propCuts = [];

        public static void Register()
        {
            LogicActions.RegisterInput("enable", (e, _) => Switched(e));
            LogicActions.RegisterInput("disable", (e, _) => Switched(e));
            LogicWorld.Started += Begin;
            LogicWorld.Ending += _ => Clear();
        }

        /// <summary>A spawn line its schedule has closed.</summary>
        public static bool Closed(Transform line) => closed.Count > 0 && line != null && closed.Contains(line);
        public static bool AnyClosed => closed.Count > 0;

        public static NavmeshCut PropCut(GameObject prop) => prop != null && propCuts.TryGetValue(prop, out var c) ? c : null;

        private static void Clear()
        {
            closed.Clear();
            foreach (var c in propCuts.Values) if (c != null) Object.Destroy(c.gameObject);
            propCuts.Clear();
        }

        private static void Begin(LogicWorld w)
        {
            foreach (var (e, _) in w.Scheduled)
                if (e.Kind == "prop" && e.Go() is { } go && go.GetComponent<BuilderBody>() == null && MakePropCut(go) is { } cut)
                {
                    propCuts[go] = cut;
                    Walkables.RequestScan();   // the ground under it, without its blocker
                }
        }

        private static bool Switched(LogicEntity e)
        {
            var w = LogicWorld.Current;
            if (w == null || !w.HasSchedule(e) || e.Go() is not { } go || go.GetComponent<BuilderBody>() != null) return false;
            switch (e.Kind)
            {
                case "line":
                    if (e.Enabled) closed.Remove(go.transform); else closed.Add(go.transform);
                    // By day the markers of the coming night change with it.
                    var spawner = EnemySpawner.instance;
                    if (spawner != null && !WorldCommon.IsNight && !spawner.SpawningInProgress && spawner.Wavenumber + 1 < spawner.WaveCount) spawner.Refresh();
                    return true;
                case "building":
                case "castle":
                    // A savestate restores the locks itself, once the slots have their levels back (WorldVerbs.Restore).
                    if (!w.Restoring && WorldVerbs.SlotOf(e) is { } slot) WorldVerbs.Lock(slot, !e.Enabled);
                    return true;
                case "prop":
                    go.SetActive(e.Enabled);
                    if (PropCut(go) is { } cut)
                    {
                        cut.enabled = e.Enabled;
                        if (e.Enabled) { cut.ForceUpdate(); BodyNav.PushOut(BodyVisual.Bounds(go)); }
                    }
                    return true;
            }
            return false;
        }

        /// <summary>
        /// A solid prop as a navmesh cut of its blocker's footprint, its blocker no longer scanned (its collider still
        /// stops the king). Null when the prop isn't solid.
        /// </summary>
        public static NavmeshCut MakePropCut(GameObject prop)
        {
            var blocker = prop.transform.Find(LayoutScene.BlockerName);
            var mesh = blocker != null ? blocker.GetComponent<MeshFilter>()?.sharedMesh : null;
            if (mesh == null) return null;
            var b = mesh.bounds;
            var corners = new Vector3[8];
            for (int i = 0; i < 8; i++)
                corners[i] = blocker.TransformPoint(b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1)));
            // The box turned like the blocker's most level axis: props stand upright by an x rotation of their mesh.
            var axis = new[] { blocker.right, blocker.up, blocker.forward }.Select(a => new Vector3(a.x, 0f, a.z)).OrderByDescending(a => a.sqrMagnitude).First();
            var turn = Quaternion.LookRotation(axis.sqrMagnitude > 1e-4f ? axis : Vector3.forward);
            var local = corners.Select(c => Quaternion.Inverse(turn) * c).ToArray();
            var min = local.Aggregate(Vector3.Min);
            var max = local.Aggregate(Vector3.Max);
            var holder = new GameObject("PalaceBuilder scheduled prop");
            holder.transform.SetPositionAndRotation(turn * ((min + max) / 2f), turn);
            var cut = holder.AddComponent<NavmeshCut>();
            cut.type = NavmeshCut.MeshType.Rectangle;
            cut.rectangleSize = new Vector2(max.x - min.x, max.z - min.z);
            cut.height = Mathf.Max(max.y - min.y, 1f) + 1f;
            cut.useRotationAndScale = true;
            cut.graphMask = BodyNav.GroundMask();
            cut.enabled = prop.activeInHierarchy;
            if (blocker.GetComponent<MeshRenderer>() is { } r) r.enabled = false;
            return cut;
        }

        // ---- a closed line's groups --------------------------------------------------------------------------------

        /// <summary>The wave without the groups of closed lines while the game reads it; put the list back after.</summary>
        public static List<Spawn> Open(Wave wave)
        {
            if (wave?.spawns == null || closed.Count == 0 || !wave.spawns.Any(s => s != null && Closed(s.spawnLine))) return null;
            var all = wave.spawns;
            wave.spawns = all.Where(s => s == null || !Closed(s.spawnLine)).ToList();
            return all;
        }
    }
}
