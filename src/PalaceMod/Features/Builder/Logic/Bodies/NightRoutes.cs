using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Newtonsoft.Json.Linq;
using PalaceMod.Builder.Level;
using PalaceMod.Builder.Model.Logic;
using Pathfinding;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

/*
    Which ground spawn lines have a route to the castle on night n, given every schedule (docs/builder-primitives.md,
    section 1). The graphs already hold every deck at every pose (Walkables' ghosts) and each solid thing is a navmesh
    cut, so a night is only a matter of which cuts are on: this switches them as ScheduleTimeline says for each night,
    asks PathCheck, and puts them back, all inside one frame and without a rescan. Nights in the same state are
    checked once. It runs on the level being played (its live bodies) and in the Studio (stand-ins, NightProbe).
*/
namespace PalaceMod.Builder.Logic.Bodies
{
    internal sealed class NightCheck
    {
        public int Night;
        public List<PathCheck.Route> Routes = [];
        /// <summary>Lines their schedule has closed that night (not checked).</summary>
        public List<string> Closed = [];
        /// <summary>Lines the night's waves send enemies from.</summary>
        public HashSet<string> Used = [];
        /// <summary>A schedule entry with an `if` has a part in this night's state.</summary>
        public bool Conditional;

        public IEnumerable<PathCheck.Route> Blocked => Routes.Where(r => !r.Reachable);

        public string Problem(PathCheck.Route r) =>
            $"night {Night}: {(r.Small is { Reachable: true } ? "large enemies from " + r.Line + " have" : r.Line + " has")} no route to the castle{(Used.Contains(r.Line) ? "" : " (no enemies from it that night)")}{(Conditional ? ", if every schedule condition holds" : "")}";
    }

    internal static class NightRoutes
    {
        /// <summary>A scheduled object with its body on the graphs (null for a line, a slot or a look).</summary>
        internal sealed class Thing
        {
            public ScheduledObject Object;
            public BuilderBody Body;
            /// <summary>A scheduled solid prop's cut (AttachedSwitch).</summary>
            public NavmeshCut Cut;
        }

        /// <summary>How long the last check took and how many different states it looked at (dev).</summary>
        public static string LastTimings = "";

        /// <summary>The nights asked for (1-based). Throws nothing: a failure leaves the graphs as they were.</summary>
        public static List<NightCheck> Run(Scene scene, IReadOnlyList<Thing> things, IEnumerable<int> nights, Func<int, HashSet<string>> used = null,
            Func<EnemySpawnLine, Vector3> lineStart = null, Func<EnemySpawnLine, bool> include = null, bool withPoints = false,
            IReadOnlyList<(string name, bool large, Vector3 at)> added = null)
        {
            var list = new List<NightCheck>();
            var astar = AstarPath.active;
            if (astar == null || !scene.IsValid()) return list;
            var sw = Stopwatch.StartNew();
            var seen = new Dictionary<string, List<PathCheck.Route>>(StringComparer.Ordinal);
            var scheduled = things.Where(t => t.Object.HasSchedule).ToList();
            var stand = new Dictionary<Thing, (NavmeshCut cut, bool was, NavmeshCut probe)>();
            bool touched = false;
            try
            {
                foreach (int n in nights)
                {
                    var states = scheduled.ToDictionary(t => t, t => ScheduleTimeline.StateAt(t.Object, n));
                    var closed = scheduled.Where(t => t.Object.IsLine && !states[t].On).Select(t => t.Object.Key.Substring(5)).ToList();
                    var check = new NightCheck
                    {
                        Night = n, Closed = closed, Used = used?.Invoke(n) ?? [],
                        Conditional = scheduled.Any(t => states[t].Conditional && (t.Body != null || t.Cut != null || t.Object.IsLine)),
                    };
                    string key = string.Join("|", scheduled.Where(t => t.Body != null || t.Cut != null).Select(t => $"{t.Object.Key}={states[t].On}@{states[t].At}"));
                    if (!seen.TryGetValue(key, out var routes))
                    {
                        foreach (var t in scheduled) if (Show(t, states[t], stand)) touched = true;
                        if (touched) { DockedMover.RefreshAll(); Flush(); }
                        seen[key] = routes = PathCheck.Check(scene, lineStart, withPoints, include, added);
                        foreach (var r in routes) if (r.Graph == PathCheck.LargeGraph) r.Small = PathCheck.OnSmall(r, scene, withPoints);
                    }
                    check.Routes = routes.Where(r => !closed.Contains(r.Line)).ToList();
                    list.Add(check);
                }
            }
            catch (Exception e)
            {
                Log.For<ScheduleManager>().Error("Checking the routes night by night failed", e);
            }
            finally
            {
                foreach (var (cut, was, probe) in stand.Values)
                {
                    if (probe != null) { probe.enabled = false; Object.Destroy(probe.gameObject); }
                    if (cut != null) { cut.enabled = was; if (was) cut.ForceUpdate(); }
                }
                DockedMover.EndPreview();
                foreach (var t in scheduled) if (t.Body != null && Walkables.DeckOf(t.Body) is { } d) Walkables.Refresh(d);
                if (touched) Flush();
            }
            LastTimings = $"{list.Count} nights, {seen.Count} different states, {sw.ElapsedMilliseconds} ms";
            return list;
        }

        private static void Flush()
        {
            AstarPath.active.navmeshUpdates.ForceUpdate();
            AstarPath.active.FlushWorkItems();
        }

        /// <summary>Put a thing's cuts in a night's state; false when it has none.</summary>
        private static bool Show(Thing t, ScheduleState s, Dictionary<Thing, (NavmeshCut cut, bool was, NavmeshCut probe)> stand)
        {
            bool any = false;
            if (t.Body != null && Walkables.DeckOf(t.Body) is { } deck) { Walkables.ShowAs(deck, s.On, s.At); any = true; }
            var real = t.Cut != null ? t.Cut : t.Body != null ? t.Body.Cut : null;
            if (real == null) return any;
            if (!stand.TryGetValue(t, out var pair))
            {
                pair = (real, real.enabled, Copy(real));
                real.enabled = false;
                stand[t] = pair;
            }
            if (t.Body != null)
            {
                var (pos, rot) = PlaceAt(t, s.At);
                pair.probe.transform.SetPositionAndRotation(pos, rot);
            }
            pair.probe.enabled = s.On;
            if (s.On) pair.probe.ForceUpdate();
            return true;
        }

        private static NavmeshCut Copy(NavmeshCut c)
        {
            var holder = new GameObject("PalaceBuilder night check");
            holder.transform.SetPositionAndRotation(c.transform.position, c.transform.rotation);
            holder.transform.localScale = c.transform.lossyScale;
            var cut = holder.AddComponent<NavmeshCut>();
            cut.type = c.type;
            cut.rectangleSize = c.rectangleSize;
            cut.circleRadius = c.circleRadius;
            cut.circleResolution = c.circleResolution;
            cut.height = c.height;
            cut.center = c.center;
            cut.useRotationAndScale = c.useRotationAndScale;
            cut.graphMask = c.graphMask;
            cut.enabled = false;
            return cut;
        }

        /// <summary>Where a body stands at a pose or dock (its own place when it has none by that name).</summary>
        public static (Vector3 pos, Quaternion rot) PlaceAt(Thing t, string at)
        {
            var home = t.Body.transform;
            var place = t.Object.Def;
            var pos = Point(place["pos"], home.position) ?? home.position;
            var rot = Quaternion.Euler(0f, (float?)place["rotY"] ?? 0f, 0f);
            return at == null ? (home.position, home.rotation) : PoseOf(t.Object, at, pos, rot);
        }

        /// <summary>A pose's or dock's place for an object put at pos/rot.</summary>
        public static (Vector3 pos, Quaternion rot) PoseOf(ScheduledObject o, string at, Vector3 pos, Quaternion rot)
        {
            var mover = o.Def?["mover"] as JObject;
            var pose = (at == null ? null : mover?["docks"]?[at] ?? (mover?["pose"] ?? mover?["poses"])?[at]) as JObject;
            if (pose == null) return (pos, rot);
            if (Point(pose["pos"], pos) is Vector3 p)
            {
                pos = p;
                // A dock given as [x, z] rests on the ground there (DockedMover.Place).
                if (mover["docks"]?[at] != null && pose["pos"] is JArray { Count: 2 } && BodyGround.Below(new Vector3(p.x, 0f, p.z), out float ground)) pos.y = ground;
            }
            else if (Point(pose["offset"], Vector3.zero) is Vector3 off) pos += off;
            if (pose["rotY"]?.Type is JTokenType.Integer or JTokenType.Float) rot = Quaternion.Euler(0f, (float)pose["rotY"], 0f);
            return (pos, rot);
        }

        /// <summary>[x, z] (at the height of from) or [x, y, z].</summary>
        private static Vector3? Point(JToken t, Vector3 from) => t is not JArray { Count: 2 or 3 } a ? null
            : a.Count == 2 ? new Vector3((float)a[0], from.y, (float)a[1]) : new Vector3((float)a[0], (float)a[1], (float)a[2]);

        // ---- the level being played ----------------------------------------------------------------------------------

        /// <summary>The running level's scheduled objects with their live bodies.</summary>
        public static List<Thing> Live(LogicWorld w) => w.Scheduled.Select(s => new Thing
        {
            Object = s.Object,
            Body = s.Entity.Go()?.GetComponent<BuilderBody>(),
            Cut = AttachedSwitch.PropCut(s.Entity.Go()) ?? UnclearedCut(s.Entity.Go()),
        }).ToList();

        /// <summary>What an unbuilt building of the level's own closes until it's cleared (rubble), if it still stands.</summary>
        private static NavmeshCut UnclearedCut(GameObject go) =>
            go != null && go.GetComponentInChildren<Level.Templates.TemplateSlot>(true) is { Empty: { activeSelf: true } empty } ? empty.GetComponent<NavmeshCut>() : null;

        /// <summary>The running level, nights 1.. (or one of them), as each will be.</summary>
        public static List<NightCheck> CheckLive(int? only = null, bool withPoints = false)
        {
            var w = LogicWorld.Current;
            var spawner = EnemySpawner.instance;
            if (spawner == null) return [];
            var nights = only is int n ? [n] : Enumerable.Range(1, Mathf.Max(1, spawner.WaveCount));
            return Run(spawner.gameObject.scene, w != null ? Live(w) : [], nights, i => UsedBy(spawner, i), withPoints: withPoints);
        }

        private static HashSet<string> UsedBy(EnemySpawner spawner, int night) =>
            night < 1 || night > spawner.WaveCount ? [] : new HashSet<string>(spawner.waves[night - 1].spawns.Where(s => s?.spawnLine != null && s.count > 0).Select(s => s.spawnLine.name));

        /// <summary>What's wrong on which nights, in words: lines with enemies first, one entry per line and night.</summary>
        public static List<string> Problems(IEnumerable<NightCheck> checks) =>
            checks.SelectMany(c => c.Blocked.OrderBy(r => c.Used.Contains(r.Line) ? 0 : 1).Select(c.Problem)).ToList();
    }
}
