using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

/*
    Boss phases (a unit's `phases`; docs/builder-primitives.md, section 5): the pure part. Which phase a unit is in, what
    starts and ends one, and the actions on the way. Statuses go through the stats service; a phase's attacks, movement
    and look are the game side's (PhaseServices, Logic/Bodies/Phases).

    - A mark (`below`) works once: healing above it and dropping again doesn't start the phase again, unless `repeat`.
    - A hit past several marks goes through those phases in order in one go, each with its `do` and `exit`, so nothing a
      level hangs on a phase is lost; the unit ends in the last. A hit that kills starts none.
    - A phase that starts takes over from the active one, whose `exit` runs first.
    - A death ends the phase without `exit`, and drops what its actions still had waiting (`wait`, `repeat.every`).
*/
namespace PalaceMod.Builder.Logic
{
    /// <summary>What the game side does for phases (null in tests).</summary>
    public static class PhaseServices
    {
        /// <summary>Give the unit the phase's attacks, movement and look, in place of those of any phase it had.</summary>
        public static Action<LogicEntity, JObject> Enter;
        /// <summary>Take them away again.</summary>
        public static Action<LogicEntity> Leave;
    }

    public sealed class Phase
    {
        public string Id, Next, UntilSignal;
        public double? Below, UntilHp;
        public bool Repeat;
        public List<string> Statuses = [];
        public JObject Def;
        internal Func<LogicContext, Value> Seconds;
        internal ActionList Do, Exit;
        internal string Path;
    }

    /// <summary>A unit's phases and where it is in them.</summary>
    public sealed class PhaseRun
    {
        public List<Phase> All = [];
        public Phase Now;
        /// <summary>When it began, on the unit's own clock, and how long it lasts (null: no time limit).</summary>
        public double Since;
        public double? Length;
        /// <summary>`until.hp` waits for the health to rise to the mark, not to fall to it.</summary>
        public bool Rising;
        /// <summary>Phases whose mark was used.</summary>
        public readonly HashSet<string> Passed = new(StringComparer.Ordinal);

        public string Id => Now?.Id ?? "none";
    }

    public sealed partial class LogicWorld
    {
        private readonly List<LogicEntity> phased = [];

        /// <summary>Entities with phases, in the order they appeared.</summary>
        public IReadOnlyList<LogicEntity> Phased => phased;

        private void SetUpPhases(LogicEntity e, JArray defs, string path)
        {
            if (defs == null || defs.Count == 0) return;
            var run = new PhaseRun();
            for (int i = 0; i < defs.Count; i++)
            {
                if (defs[i] is not JObject o || (string)o["id"] is not { Length: > 0 } id) continue;
                string p = $"{path}[{i}]";
                try
                {
                    var until = o["until"] as JObject;
                    run.All.Add(new Phase
                    {
                        Id = id, Path = p, Def = o, Next = (string)o["next"], Below = (double?)o["below"], Repeat = (bool?)o["repeat"] ?? false,
                        Statuses = (o["statuses"] as JArray)?.Select(s => (string)s).Where(s => s != null).ToList() ?? [],
                        UntilHp = (double?)until?["hp"], UntilSignal = (string)until?["signal"],
                        Seconds = until?["seconds"] is { Type: not JTokenType.Null } s ? CompiledParams.FromToken(s, p + ".until.seconds") : null,
                        Do = o["do"] is JArray d ? ActionCompiler.CompileList(d, p + ".do") : null,
                        Exit = o["exit"] is JArray x ? ActionCompiler.CompileList(x, p + ".exit") : null,
                    });
                }
                catch (Exception ex) when (ex is LogicError or InvalidCastException or FormatException or ArgumentException) { CompileErrors.Add($"{p}: {ex.Message}"); }
            }
            e.Phases = run;
            phased.Add(e);
        }

        private static double? HpShare(LogicEntity e) => e.Alive && e.Body is { MaxHp: > 0 } b ? b.Hp / b.MaxHp : null;

        /// <summary>Every step, and on each hit: marks passed, then the end of the active phase.</summary>
        private void TickPhases(LogicEntity e, bool hit = false, int depth = 0)
        {
            var run = e.Phases;
            if (HpShare(e) is not double hp)
            {
                if (run.Now != null && !e.Alive) Depart(e, run);
                return;
            }
            if (!e.Enabled) return;
            foreach (var p in run.All) if (p.Repeat && p != run.Now && p.Below is double b && hp >= b && b < 1) run.Passed.Remove(p.Id);
            // OrderBy is stable: phases at the same mark go in list order.
            var due = run.All.Where(p => p.Below is double b && (b >= 1 ? hp <= b : hp < b) && !run.Passed.Contains(p.Id)).OrderByDescending(p => p.Below).ToList();
            foreach (var p in due) run.Passed.Add(p.Id);
            foreach (var p in due)
            {
                if (!e.Alive) return;
                if (p != run.Now) StartPhase(e, p, depth);
            }
            if (due.Count > 0 || hit || run.Now is not { } now) return;
            if (run.Length is double len && LocalTime(e) - run.Since >= len - 1e-9 || now.UntilHp is double mark && (run.Rising ? hp >= mark : hp <= mark))
                EndPhase(e, depth);
        }

        /// <summary>The unit got a signal: it starts the phase of that name, or ends the one that waits for it.</summary>
        private void PhaseSignal(LogicEntity e, string name, int depth)
        {
            if (e.Phases is not { } run || !e.Alive || !e.Enabled) return;
            if (run.All.Find(p => p.Id == name) is { } p) { if (p != run.Now) StartPhase(e, p, depth); }
            else if (run.Now?.UntilSignal == name && name != null) EndPhase(e, depth);
        }

        /// <summary>Start a phase by its id; false if the unit has none by it.</summary>
        public bool StartPhase(LogicEntity e, string id)
        {
            if (e.Phases?.All.Find(p => p.Id == id) is not { } p) return false;
            if (p != e.Phases.Now) StartPhase(e, p, 0);
            return true;
        }

        private void StartPhase(LogicEntity e, Phase p, int depth)
        {
            var run = e.Phases;
            LeavePhase(e, p, depth);
            if (!e.Alive) return;   // its exit killed it
            run.Now = p;
            run.Since = LocalTime(e);
            double hp = HpShare(e) ?? 0;
            run.Rising = p.UntilHp > hp;
            run.Length = null;
            try { if (p.Seconds != null) run.Length = Math.Max(0, Values.ToNumber(p.Seconds(PhaseContext(e, p, depth)), p.Path + ".until.seconds")); }
            catch (LogicError ex) { ReportError(e, p.Path + ".until.seconds", ex.Message); }
            foreach (var s in p.Statuses)
                try { LogicServices.Stats?.ApplyStatus(e, s, Lasting, 1, e); }
                catch (LogicError ex) { ReportError(e, p.Path + ".statuses", ex.Message); }
            PhaseServices.Enter?.Invoke(e, p.Def);
            TraceAdd(e.Id, "phase " + p.Id, p.Path, "phase", TraceOutcome.Fired, null, hp, null);
            Raise("phase", e, null, hp, null, p.Id, depth + 1);
            RunList(p.Do, PhaseContext(e, p, depth));
        }

        /// <summary>`until` was met: on to `next`, or back to its normal self.</summary>
        private void EndPhase(LogicEntity e, int depth)
        {
            var run = e.Phases;
            if (run.Now.Next is { } next && run.All.Find(p => p.Id == next) is { } then && then != run.Now) { StartPhase(e, then, depth); return; }
            LeavePhase(e, null, depth);
            if (e.Alive) Raise("phase", e, null, HpShare(e) ?? 0, null, run.Id, depth + 1);
        }

        private void LeavePhase(LogicEntity e, Phase to, int depth)
        {
            var run = e.Phases;
            if (run.Now is not { } old) return;
            Depart(e, run, to);
            RunList(old.Exit, PhaseContext(e, old, depth));
        }

        private void Depart(LogicEntity e, PhaseRun run, Phase to = null)
        {
            var old = run.Now;
            run.Now = null;
            var own = (e.Def?["statuses"] as JArray)?.Select(s => (string)s).ToList();
            foreach (var s in old.Statuses)
                if (to?.Statuses.Contains(s) != true && own?.Contains(s) != true) LogicServices.Stats?.RemoveStatus(e, s);
            PhaseServices.Leave?.Invoke(e);
        }

        /// <summary>Longer than any level: a phase's statuses last as long as it does, not their own duration.</summary>
        private const double Lasting = 1e7;

        private LogicContext PhaseContext(LogicEntity e, Phase p, int depth) => new()
        {
            World = this, Self = e, Subject = e, Depth = depth, RuleLabel = $"{e.Id} / phase {p.Id}", WhileAlive = e,
            Event = new LogicEvent { Name = "phase", Subject = e, Value = HpShare(e) ?? 0, Text = p.Id, Depth = depth },
        };

        // ------------------------------------------------------------------ savestates

        private JObject PhaseState(LogicEntity e)
        {
            var run = e.Phases;
            var o = new JObject { ["passed"] = new JArray(run.Passed.OrderBy(x => x, StringComparer.Ordinal)) };
            if (run.Now == null) return o;
            o["id"] = run.Now.Id;
            o["for"] = LocalTime(e) - run.Since;
            o["length"] = run.Length;
            o["rising"] = run.Rising;
            return o;
        }

        /// <summary>Back into its phase, without the actions it began with. Its statuses come back with the others.</summary>
        private void RestorePhase(LogicEntity e, JObject o)
        {
            if (e.Phases is not { } run) return;
            if (run.Now != null) Depart(e, run);
            run.Passed.Clear();
            foreach (var id in o["passed"] as JArray ?? []) run.Passed.Add((string)id);
            if (run.All.Find(p => p.Id == (string)o["id"]) is not { } now) return;
            run.Now = now;
            run.Since = LocalTime(e) - ((double?)o["for"] ?? 0);
            run.Length = (double?)o["length"];
            run.Rising = (bool?)o["rising"] ?? false;
            PhaseServices.Enter?.Invoke(e, now.Def);
        }

        /// <summary>The unit has a new body (`convert`): the phase goes on with it.</summary>
        internal void PhaseBodyChanged(LogicEntity e)
        {
            if (e.Phases?.Now is { } now) PhaseServices.Enter?.Invoke(e, now.Def);
        }
    }
}
