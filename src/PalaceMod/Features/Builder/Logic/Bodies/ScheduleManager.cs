using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using PalaceMod.Builder;
using PalaceMod.Builder.Level;
using PalaceMod.Builder.Logic;
using PalaceMod.Builder.Logic.Bodies;
using PalaceMod.Builder.Model.Logic;
using UnityEngine;

/*
    Schedules in a running level (docs/builder-primitives.md, section 1): what the world's schedules switch on objects
    the level already has (AttachedSwitch) and what stands on a deck that goes, the check of every night's routes at
    level start (NightRoutes), and the dev command. Infrastructure: no settings; acts only in Builder sessions.
*/
namespace PalaceMod
{
    public class ScheduleManager : BaseManager
    {
        private LogicWorld checkedWorld;
        private int readyFrames;

        public override void Awake(Plugin plugin)
        {
            base.Awake(plugin);
            AttachedSwitch.Register();
            LogicWorld.ScheduleChanging += Ashore.Before;
            LogicWorld.ScheduleChanged += Ashore.After;
            DevCommands.Register("schedule", "schedule [status | timeline [nights] | routes [night]]   the level's schedules: what stands how now, every night, and the routes on each night", args =>
            {
                var w = LogicWorld.Current ?? throw new InvalidOperationException("no level with behaviour is running");
                switch (args.FirstOrDefault() ?? "status")
                {
                    case "status":
                        return $"night {w.ScheduleNight}: " + string.Join("; ", w.Scheduled.Select(s => $"{s.Object.Key} {(s.Entity.Enabled ? "on" : "off")}{(s.Entity.Go()?.GetComponent<DockedMover>() is { } dm ? " at " + (dm.At?.Name ?? "none") : "")} (planned {ScheduleTimeline.Word(s.Object, ScheduleTimeline.StateAt(s.Object, w.ScheduleNight))})"));
                    case "timeline":
                        int nights = args.Length > 1 ? int.Parse(args[1]) : EnemySpawner.instance?.WaveCount ?? ScheduleTimeline.DefaultNights;
                        return "\n" + string.Join("\n", w.Scheduled.Select(s => $"{s.Object.Key,-24} " + string.Join(" ", ScheduleTimeline.Timeline(s.Object, nights).Select(x => $"{x.Night}:{ScheduleTimeline.Word(s.Object, x)}"))));
                    case "routes":
                        var checks = NightRoutes.CheckLive(args.Length > 1 ? int.Parse(args[1]) : null, withPoints: true);
                        return NightRoutes.LastTimings + "\n" + string.Join("\n", checks.Select(c => $"night {c.Night}: {string.Join(", ", c.Routes.Select(r => $"{r.Line} {r.Way ?? "BLOCKED"}"))}{(c.Closed.Count > 0 ? $"; closed {string.Join(", ", c.Closed)}" : "")}"));
                }
                throw new ArgumentException("schedule status | timeline [nights] | routes [night]");
            });
        }

        /// <summary>Once per level, when its graphs are scanned: every night's routes, as a warning in the log.</summary>
        public override void Update()
        {
            var w = LogicWorld.Current;
            if (w == null) { checkedWorld = null; readyFrames = 0; return; }
            if (checkedWorld == w) return;
            if (!w.Scheduled.Any() && Walkables.Count == 0) { checkedWorld = w; return; }
            if (LevelOverlay.ScanAfterFrame >= 0 || Walkables.ScanPending || AstarPath.active == null || EnemySpawner.instance == null) { readyFrames = 0; return; }
            if (++readyFrames < 5) return;
            checkedWorld = w;
            // Standing buildings close roads on purpose (a resumed run): only the layout is judged.
            if (PathCheck.BuiltCutters(EnemySpawner.instance.gameObject.scene) > 0) return;
            var checks = NightRoutes.CheckLive();
            var problems = NightRoutes.Problems(checks);
            if (problems.Count == 0) { Log.Info($"every ground line has a route on every night ({NightRoutes.LastTimings})"); return; }
            Log.Warn($"Enemies without a route: {string.Join("; ", problems)}");
            // Told to the player as any layout that blocks its enemies is; nights without enemies there, and what an `if` may prevent, only in the log.
            var sure = checks.Where(c => !c.Conditional).SelectMany(c => c.Blocked.Where(r => c.Used.Contains(r.Line)).Select(r => (r.Line, c.Night))).GroupBy(x => x.Line)
                .Select(g => w.Scheduled.Any() ? $"{g.Key} (night {string.Join(", ", g.Select(x => x.Night))})" : g.Key).ToList();
            if (sure.Count > 0) Notify.Show($"This layout blocks enemies from {string.Join(", ", sure)}: they can't reach the castle", NotifyKind.Warning, 8f, "builder-paths");
        }

        /// <summary>The king and units on a deck that a schedule switches off or moves away from under the ground's level
        /// are put on the nearest ground instead of sinking with it.</summary>
        private static class Ashore
        {
            private static readonly List<(Transform t, Vector3 at)> riders = [];
            private static float top;

            public static void Before(LogicEntity e)
            {
                riders.Clear();
                if (e.Go()?.GetComponent<BuilderBody>() is not { Walkable: true } body || !body.isActiveAndEnabled || Walkables.DeckOf(body) is not { } deck) return;
                top = deck.Proxy.transform.position.y;
                foreach (var t in Walkables.Riders(deck)) riders.Add((t, t.position));
            }

            public static void After(LogicEntity e)
            {
                if (riders.Count == 0) return;
                var body = e.Go()?.GetComponent<BuilderBody>();
                bool gone = body == null || !body.isActiveAndEnabled || Walkables.DeckOf(body) is not { } deck || Mathf.Abs(deck.Proxy.transform.position.y - top) > 1.5f;
                if (gone)
                {
                    AstarPath.active?.navmeshUpdates.ForceUpdate();
                    AstarPath.active?.FlushWorkItems();
                    foreach (var (t, at) in riders)
                    {
                        if (t == null) continue;
                        // The king and the player's units on the castle's side, so nobody is stranded without the bridge.
                        bool enemy = t.GetComponent<TaggedObject>() is { } tagged && tagged.Tags.Contains(TagManager.ETag.EnemyOwned);
                        var ground = enemy ? default : BodyNav.NearestAtCastle(at, 40f);
                        if (ground.node == null) ground = BodyNav.NearestFree(at, BodyNav.GroundMask());
                        if (ground.node == null) { t.position = at; continue; }
                        if (t.GetComponent<PlayerMovement>() is { } king) king.TeleportTo(ground.position);
                        else { t.position = ground.position; t.GetComponent<PathfindMovement>()?.ClearCurrentPath(); }
                    }
                }
                riders.Clear();
            }
        }

        // ---- closed spawn lines --------------------------------------------------------------------------------------

        /// <summary>A closed line's group counts as sent, so the night can end.</summary>
        [HarmonyPatch(typeof(Spawn), nameof(Spawn.Update))]
        private static class ClosedLineSpawn
        {
            private static bool Prefix(Spawn __instance)
            {
                if (!AttachedSwitch.AnyClosed || !AttachedSwitch.Closed(__instance.spawnLine)) return true;
                WorldCommon.SpawnFinishedRef(__instance) = true;
                return false;
            }
        }

        [HarmonyPatch(typeof(EnemySpawner), nameof(EnemySpawner.PlaceMarkersForNextWave))]
        private static class ClosedLineMarkers
        {
            private static void Prefix(EnemySpawner __instance, out (Wave wave, List<Spawn> all) __state)
            {
                __state = default;
                int next = __instance.Wavenumber + 1;
                if (!AttachedSwitch.AnyClosed || next < 0 || next >= __instance.WaveCount) return;
                __state = (__instance.waves[next], AttachedSwitch.Open(__instance.waves[next]));
            }

            private static void Finalizer((Wave wave, List<Spawn> all) __state) { if (__state.all != null) __state.wave.spawns = __state.all; }
        }

        /// <summary>The coming night's preview: only what will come. Later nights show their groups, as a line may be open again.</summary>
        [HarmonyPatch(typeof(EnemySpawner), "GetWaveInfo")]
        private static class ClosedLinePreview
        {
            private static void Prefix(EnemySpawner __instance, int waveNumber, out (Wave wave, List<Spawn> all) __state)
            {
                __state = default;
                if (!AttachedSwitch.AnyClosed || waveNumber < 0 || waveNumber >= __instance.WaveCount) return;
                if (waveNumber != __instance.Wavenumber + (WorldCommon.IsNight ? 0 : 1)) return;
                __state = (__instance.waves[waveNumber], AttachedSwitch.Open(__instance.waves[waveNumber]));
            }

            private static void Finalizer((Wave wave, List<Spawn> all) __state) { if (__state.all != null) __state.wave.spawns = __state.all; }
        }
    }
}
