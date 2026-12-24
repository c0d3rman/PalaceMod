using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using PalaceMod.Builder.Logic;
using PalaceMod.Builder.Logic.Bodies;
using PalaceMod.Builder.Logic.Bodies.Phases;
using PalaceMod.Builder.Logic.Bodies.Steering;
using UnityEngine;
using Object = UnityEngine.Object;

/*
    The game side of boss phases (Runtime/Phases.cs): a phase's attacks, movement and look on the unit while it lasts,
    and the boss bar (BossBars.cs).

    - Attacks are BuilderAttacks of their own that go when the phase ends. With `replace` on one of them, the unit's
      other attacks (the game's and its template's) rest meanwhile.
    - Movement is one overlay on the unit's `movement`, where setMovement puts its own: what an action sets during the
      phase is laid over it.
    - The look is a status's `visual`.
*/
namespace PalaceMod
{
    public class LogicPhasesManager : BaseManager
    {
        private sealed class Given
        {
            public GameObject Go;
            public readonly List<BuilderAttack> Attacks = [], Resting = [];
            public readonly List<AutoAttack> Off = [];
            public StatusVisuals.Applied Look;
        }

        private static readonly Dictionary<LogicEntity, Given> given = [];

        public override void Awake(Plugin plugin)
        {
            base.Awake(plugin);
            PhaseServices.Enter = Enter;
            PhaseServices.Leave = Leave;
            DevCommands.Register("logic-phase", "logic-phase [status | bars | <entity> <phase>]   boss phases: where each unit is in them, what the boss bars show, or start one", Dev);
        }

        public override void Update()
        {
            Sync();
            BossBars.Tick();
        }

        public override void OnDestroy() => Clear();

        private static LogicWorld owner;

        // A restore brings phases back while the new world loads, before WorldSession.Reset would run.
        private static void Sync()
        {
            if (ReferenceEquals(owner, LogicWorld.Current)) return;
            owner = LogicWorld.Current;
            Clear();
        }

        private static void Clear()
        {
            given.Clear();
            BossBars.Clear();
        }

        private static void Enter(LogicEntity e, JObject phase)
        {
            Sync();
            Leave(e);
            var go = e.Go();
            if (go == null) return;
            var g = given[e] = new Given { Go = go };
            if (phase["attacks"] is JArray attacks) Attacks(e, g, attacks, $"{e.Template ?? e.Id} phase {(string)phase["id"]}");
            if (phase["movement"] is JObject { Count: > 0 } move && LogicSteeringManager.For(e, go) is { } st)
            {
                st.PhaseMovement = (JObject)move.DeepClone();
                st.MovementOverlays.Add((st.PhaseMovement, double.PositiveInfinity));
                Moved(st);
            }
            if (phase["visual"] is JObject look) g.Look = StatusVisuals.Apply(e, look);
        }

        private static void Attacks(LogicEntity e, Given g, JArray attacks, string source)
        {
            var own = g.Go.GetComponents<BuilderAttack>().Where(a => !a.OfPhase).ToList();
            bool alone = false;
            for (int i = 0; i < attacks.Count; i++)
            {
                if (attacks[i] is not JObject o) continue;
                string path = $"{source}.attacks[{i}]";
                var def = (JObject)o.DeepClone();
                alone |= (bool?)def["replace"] == true;
                def.Remove("replace");   // for the phase only, below
                try
                {
                    var a = BuilderAttack.Add(e, g.Go, def, path);
                    a.OfPhase = true;
                    g.Attacks.Add(a);
                }
                catch (LogicError ex) { SteerLog.Once(path, $"{path}: {ex.Message}"); }
            }
            if (!alone) return;
            foreach (var a in own) if (!a.Resting) { a.Resting = true; g.Resting.Add(a); }
            foreach (var a in g.Go.GetComponents<AutoAttack>()) if (LogicSteeringManager.Suppress(a)) g.Off.Add(a);
        }

        private static void Leave(LogicEntity e)
        {
            if (LogicSteeringManager.Get(e.Go()) is { PhaseMovement: { } layer } st)
            {
                st.PhaseMovement = null;
                st.MovementOverlays.RemoveAll(o => o.fields == layer);
                Moved(st);
            }
            if (!given.TryGetValue(e, out var g)) return;
            given.Remove(e);
            StatusVisuals.Remove(g.Look);
            foreach (var a in g.Off) LogicSteeringManager.Unsuppress(a);
            foreach (var a in g.Resting) if (a != null) a.Resting = false;
            foreach (var a in g.Attacks)
            {
                if (a == null) continue;
                a.Resting = true;   // it's only gone at the end of the frame
                Object.Destroy(a);
            }
        }

        private static void Moved(SteerState st)
        {
            st.MovementChanged();
            _ = st.Move;
            SteerMovement.ApplyBase(st);
            SteerMovement.Repath(st);
        }

        private static string Dev(string[] args)
        {
            var world = LogicWorld.Current ?? throw new InvalidOperationException("no level is running");
            if (args.FirstOrDefault() == "bars") return BossBars.Status();
            if (args.Length == 2)
            {
                var e = DevParams.Resolve(args[0], new LogicContext { World = world, Self = world.Level })?.FirstOrDefault() ?? throw new ArgumentException($"no entity for {args[0]}");
                if (e.Phases == null) throw new ArgumentException($"{e.Id} has no phases");
                return world.StartPhase(e, args[1]) ? $"{e.Id}: {e.Phases.Id}" : $"{e.Id} has no phase \"{args[1]}\" ({string.Join(", ", e.Phases.All.Select(p => p.Id))})";
            }
            return string.Join("\n", world.Phased.Select(e =>
            {
                var r = e.Phases;
                given.TryGetValue(e, out var g);
                var st = LogicSteeringManager.Get(e.Go());
                double left = r.Length is double len ? len - (world.LocalTime(e) - r.Since) : double.NaN;
                return $"{e.Id} hp={e.Body?.Hp:0.#}/{e.Body?.MaxHp:0.#} phase={r.Id}{(double.IsNaN(left) ? "" : $" left={left:0.0}s")} passed=[{string.Join(",", r.Passed)}] " +
                       $"attacks=+{g?.Attacks.Count ?? 0} resting={(g?.Resting.Count ?? 0) + (g?.Off.Count ?? 0)} look={(g?.Look != null ? "yes" : "no")} movement={(st?.PhaseMovement != null ? st.PhaseMovement.ToString(Newtonsoft.Json.Formatting.None) : "-")}";
            }).DefaultIfEmpty("no unit with phases"));
        }
    }
}
