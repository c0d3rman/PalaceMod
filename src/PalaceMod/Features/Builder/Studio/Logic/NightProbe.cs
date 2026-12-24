using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using PalaceMod.Builder.Level;
using PalaceMod.Builder.Level.Templates;
using PalaceMod.Builder.Logic;
using PalaceMod.Builder.Logic.Bodies;
using PalaceMod.Builder.Model;
using PalaceMod.Builder.Model.Logic;
using Pathfinding;
using UnityEngine;
using Object = UnityEngine.Object;

/*
    Every night's routes while editing (docs/builder-primitives.md, section 1). The edit scene has no behaviour engine,
    so bridges and walls placed in the level are only markers in it: the path check knew nothing of them. This gives the
    graphs an invisible stand-in for every placed walkable or solid thing, at every pose, before the check's rescan, then
    asks NightRoutes for each night. Between checks the stand-ins are switched off, so the editor's ground is the map's
    own; an edit that only changes a schedule is answered from them at once, any other edit makes the answer stale.
*/
namespace PalaceMod.Builder.Studio.Logic
{
    internal static class NightProbe
    {
        private static readonly List<(NightRoutes.Thing thing, GameObject root)> things = [];
        private static string layout;            // what the level was when it was scanned, without its schedules
        private static bool scanned;

        /// <summary>Night 1.. as checked (empty before the first check).</summary>
        public static List<NightCheck> Nights { get; private set; } = [];
        /// <summary>The nights shown are the level's as it is now.</summary>
        public static bool Fresh { get; private set; }

        /// <summary>A night's routes, or null when they aren't known now. Without schedules every night is the first.</summary>
        public static NightCheck For(int night) => !Fresh ? null : Nights.FirstOrDefault(n => n.Night == night) ?? (AnySchedule ? null : Nights.FirstOrDefault());

        // ---- The draft as JSON (kept until the next edit) -------------------------------------------------------------

        private static JObject pack, level;
        private static List<ScheduledObject> objects;

        private static void Read()
        {
            if (objects != null) return;
            var lv = Studio.Level;
            pack = Studio.Draft != null && lv != null ? JObject.Parse(PackSerializer.WriteCompact(Model.Logic.Presets.Expand(Studio.Draft.Pack, []))) : [];
            level = (pack["levels"] as JArray)?.OfType<JObject>().FirstOrDefault(l => (string)l["id"] == lv.Id) ?? [];
            objects = ScheduleTimeline.Objects(pack, level);
        }

        public static List<ScheduledObject> Objects { get { Read(); return objects; } }

        public static bool AnySchedule => Studio.Level != null && Objects.Any(o => o.HasSchedule);

        /// <summary>How many nights the level has: its own, else its map's; never fewer than its schedules name.</summary>
        public static int NightCount
        {
            get
            {
                Read();
                int own = ScheduleTimeline.Nights(pack, level);
                if (own == 0) own = EnemySpawner.instance?.WaveCount ?? 0;
                if (own > 0) return own;
                return Mathf.Max(ScheduleTimeline.DefaultNights, objects.SelectMany(o => (o.Entries ?? []).OfType<JObject>())
                    .Select(e => Mathf.Max(ScheduleTimeline.Int(e, "afterNight") + 1 ?? 0, ScheduleTimeline.Int(e, "beforeNight") ?? 0)).DefaultIfEmpty(0).Max());
            }
        }

        private static HashSet<string> Used(int night)
        {
            if (ScheduleTimeline.Nights(pack, level) > 0) return ScheduleTimeline.LinesUsed(pack, level, night);
            var spawner = EnemySpawner.instance;
            return spawner == null || night > spawner.WaveCount ? []
                : new HashSet<string>(spawner.waves[night - 1].spawns.Where(s => s?.spawnLine != null && s.count > 0).Select(s => s.spawnLine.name));
        }

        /// <summary>What the graphs depend on: the level and its templates without schedules, waves and rules.</summary>
        private static string Layout()
        {
            Read();
            var l = (JObject)level.DeepClone();
            foreach (var f in new[] { "waveSet", "name", "description" }) l.Remove(f);
            var t = new JObject { ["level"] = l, ["entities"] = pack["entities"]?.DeepClone(), ["slots"] = pack["slotTemplates"]?.DeepClone() };
            foreach (var p in t.Descendants().OfType<JProperty>().Where(p => p.Name is "schedule" or "rules" or "vars" or "labels").ToList()) p.Remove();
            // An attach entry made only to hold a schedule, once empty, is no change to the ground.
            if (l["logic"] is JObject logic)
            {
                if (logic["attach"] is JObject a)
                {
                    foreach (var p in a.Properties().Where(p => p.Value is JObject o && !o.HasValues).ToList()) p.Remove();
                    if (!a.HasValues) logic.Remove("attach");
                }
                if (!logic.HasValues) l.Remove("logic");
            }
            // Which solid props are cuts instead of scanned ground depends on whether they have a schedule at all.
            t["cuts"] = new JArray(objects.Where(o => o.HasSchedule && o.Key.StartsWith("prop:", StringComparison.Ordinal)).Select(o => o.Key));
            return t.ToString(Newtonsoft.Json.Formatting.None);
        }

        // ---- Edits -------------------------------------------------------------------------------------------------------

        /// <summary>After every edit, undo and redo.</summary>
        public static void OnEdited()
        {
            objects = null;
            if (!scanned) { Fresh = false; return; }
            Fresh = false;
            if (Layout() != layout) return;
            Rerun();
        }

        /// <summary>The nights again on the graphs as they are (a schedule changed, nothing on the ground did).</summary>
        private static void Rerun()
        {
            foreach (var (thing, _) in things)
                if (Objects.FirstOrDefault(o => o.Key == thing.Object.Key) is { } now) thing.Object = now;
                else thing.Object = new ScheduledObject { Key = thing.Object.Key, Id = thing.Object.Id, Def = thing.Object.Def };   // it lost its last change
            // A line or a slot that has just got its first change has nothing on the ground to stand in for.
            foreach (var o in Objects.Where(o => o.HasSchedule && !o.IsPlace && things.All(t => t.thing.Object.Key != o.Key))) things.Add((new NightRoutes.Thing { Object = o }, null));
            Run();
        }

        // ---- The check ---------------------------------------------------------------------------------------------------

        /// <summary>Takes the stand-ins away (before a rescan, or when the edit scene goes).</summary>
        public static void Clear()
        {
            foreach (var (thing, root) in things)
            {
                if (root != null && root.GetComponent<DockedMover>() is { } docked) docked.Discard();
                if (thing.Body != null && Walkables.DeckOf(thing.Body) is { } deck)
                {
                    foreach (var g in deck.Ghosts.Values) { if (g.hide != null) Object.DestroyImmediate(g.hide.gameObject); if (g.ghost != null) Object.DestroyImmediate(g.ghost); }
                    if (deck.Hide != null) Object.DestroyImmediate(deck.Hide.gameObject);
                }
                if (thing.Cut != null) Object.DestroyImmediate(thing.Cut.gameObject);
                if (root != null) Object.DestroyImmediate(root);
            }
            if (things.Count > 0) Walkables.Clear();
            things.Clear();
            scanned = Fresh = false;
        }

        /// <summary>The edit scene or its level went: nothing of it is kept.</summary>
        public static void Reset()
        {
            Clear();
            objects = null;
            pack = level = null;
            layout = null;
            Nights = [];
        }

        /// <summary>Puts a stand-in for everything placed that enemies walk on or round, before the check's rescan. Solid
        /// props must have their blockers already (StudioShell.CheckPaths).</summary>
        public static void Build()
        {
            Clear();
            objects = null;
            foreach (var o in Objects)
            {
                try
                {
                    if (o.IsPlace) { if (o.Def["body"] is JObject body && (Flag(body["walkable"]) || Flag(body["solid"]))) things.Add(StandIn(o)); }
                    else if (o.HasSchedule)
                    {
                        var proxy = o.Key.StartsWith("prop:", StringComparison.Ordinal) ? StudioScene.Find(o.Key)?.Proxy : null;
                        things.Add((new NightRoutes.Thing { Object = o, Cut = proxy != null ? AttachedSwitch.MakePropCut(proxy) : null }, null));
                    }
                }
                catch (Exception e) { Log.For<ScheduleManager>().Caught($"A stand-in for {o.Key} failed", e); }
            }
            // Buildings of the pack's own that close the way until the player clears them (rubble): nobody knows on which
            // night that is, so they stand.
            foreach (var add in Studio.Level.BuildSlots?.Add ?? [])
            {
                if (add?.Template == null || Studio.Draft.Pack.SlotTemplates?.FirstOrDefault(t => t?.Id == add.Template) is not { Empty: not null } template) continue;
                if (StudioScene.Find("add:" + add.Id) is not { Removed: false } item) continue;
                try
                {
                    if (SlotChassis.EmptyCut(template, BuilderServices.Packs.Find(Studio.Draft.Pack.Id), item.Pos, item.Yaw) is not { } cut) continue;
                    if (things.Select(t => t.thing).FirstOrDefault(t => t.Object.Key == "add:" + add.Id) is { } thing) thing.Cut = cut;
                    else things.Add((new NightRoutes.Thing { Object = new ScheduledObject { Key = "add:" + add.Id, Id = add.Id, Def = [] }, Cut = cut }, null));
                }
                catch (Exception e) { Log.For<ScheduleManager>().Caught($"A stand-in for {add.Id} failed", e); }
            }
            layout = Layout();
            scanned = true;
        }

        private static bool Flag(JToken t) => t?.Type == JTokenType.Boolean && (bool)t;

        private static (NightRoutes.Thing, GameObject) StandIn(ScheduledObject o)
        {
            var pos = PlaceItems.Pos(o.Def);
            if (o.Def["pos"] is JArray { Count: 2 }) pos.y = Studio.Ground(pos);
            var go = new GameObject("PalaceBuilder night " + o.Id);
            go.SetActive(false);
            go.transform.SetParent(StudioScene.Root, false);
            go.transform.SetPositionAndRotation(pos, Quaternion.Euler(0f, (float?)o.Def["rotY"] ?? 0f, 0f));
            go.transform.localScale = Vector3.one * ((float?)o.Def["scale"] ?? 1f);
            // Its look only for its size (a deck is no wider than what's drawn), as the engine builds it.
            BodyVisual.Build(go, o.Def["visual"] as JObject, BuilderServices.Packs.Find(Studio.Draft.Pack.Id));
            var entity = new LogicEntity { Id = o.Id, Kind = "prop", Team = "neutral", Def = o.Def, Enabled = o.StartsOn };
            var body = go.AddComponent<BuilderBody>();
            body.Entity = entity;
            var shape = (JObject)o.Def["body"].DeepClone();
            shape.Remove("hittable");
            body.Setup(shape, "neutral", false);
            BuilderMover mover = null;
            DockedMover docked = null;
            if (o.Def["mover"] is JObject { } dm && dm["docks"] is JObject { Count: > 0 })
            {
                docked = go.AddComponent<DockedMover>();
                docked.StandIn = true;
                docked.Configure(entity, dm);
            }
            else if (o.Def["mover"] is JObject m)
            {
                mover = go.AddComponent<BuilderMover>();
                mover.enabled = false;
                mover.Configure(entity, m);
            }
            if (body.Walkable) Walkables.Add(body, mover, docked);
            foreach (var r in go.GetComponentsInChildren<Renderer>(true)) if (r.gameObject.layer != 6) r.enabled = false;
            if (go.transform.Find(BodyVisual.ChildName) is { } look) Object.DestroyImmediate(look.gameObject);
            go.SetActive(o.StartsOn);
            return (new NightRoutes.Thing { Object = o, Body = body }, go);
        }

        /// <summary>After the rescan: every night, and the routes to draw (the night being shown, else the first).</summary>
        public static List<PathCheck.Route> Check()
        {
            Run();
            return Shown();
        }

        public static List<PathCheck.Route> Shown()
        {
            var routes = (Nights.FirstOrDefault(n => n.Night == (ScheduleTimelinePanel.Night ?? 1)) ?? Nights.FirstOrDefault())?.Routes ?? [];
            // Where small enemies have a way of their own, both are drawn.
            return routes.Concat(routes.Where(r => r.Small is { Reachable: true } s && (!r.Reachable || s.Length < r.Length - 3f)).Select(r => r.Small)).ToList();
        }

        private static void Run()
        {
            Switch(true);
            try
            {
                AstarPath.active.navmeshUpdates.ForceUpdate();
                AstarPath.active.FlushWorkItems();
                var lines = StudioScene.Items.Where(i => i.Kind == StudioItemKind.Line).ToDictionary(i => i.Id);
                var nights = AnySchedule ? Enumerable.Range(1, NightCount) : [1];
                Nights = NightRoutes.Run(StudioScene.Scene, things.Select(t => t.thing).ToList(), nights, Used,
                    l => lines.TryGetValue(l.name, out var it) ? it.Pos : LayoutScene.LineCenter(l.transform),
                    l => !(lines.TryGetValue(l.name, out var it) && it.Removed), withPoints: true,
                    added: (Studio.Level.SpawnLines?.Add ?? []).Where(l => l?.Id != null && l.Ground && l.Pos is { Length: 3 }).Select(l => (l.Id, l.Large, LayoutScene.ToVector(l.Pos))).ToList());
                Fresh = true;
            }
            finally { Switch(false); }
            if (AnySchedule) Log.For<ScheduleManager>().Info($"Studio night routes ({NightRoutes.LastTimings}): {(NightRoutes.Problems(Nights) is { Count: > 0 } p ? string.Join("; ", p) : "every line reaches the castle every night")}");
        }

        /// <summary>The stand-ins as the level starts, or all off (their decks hidden from the graphs, no colliders).</summary>
        private static void Switch(bool on)
        {
            foreach (var (thing, root) in things)
            {
                if (root != null) root.SetActive(on && thing.Object.StartsOn);
                if (thing.Cut != null) thing.Cut.enabled = on && thing.Object.StartsOn;
            }
            if (on) return;
            AstarPath.active.navmeshUpdates.ForceUpdate();
            AstarPath.active.FlushWorkItems();
        }

        // ---- Problems ----------------------------------------------------------------------------------------------------

        /// <summary>The nights' blocked lines as problems of the level, or null when it has no schedule (one check then
        /// says it all).</summary>
        public static List<ValidationIssue> Issues(string prefix)
        {
            if (!AnySchedule) return null;
            if (Nights.Count == 0) return [];
            if (!Fresh) return [new ValidationIssue(Severity.Warning, prefix, "Night routes out of date: check them again in the night timeline")];
            return NightRoutes.Problems(Nights).Select(p => new ValidationIssue(Severity.Warning, prefix, char.ToUpperInvariant(p[0]) + p.Substring(1))).ToList();
        }
    }
}
