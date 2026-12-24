using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using PalaceMod.Builder.Model.Logic;

/*
    `schedule` at runtime (docs/builder-primitives.md, section 1; the data and its timeline: Model/Logic/Schedule.cs).

    Each entry is a rule of its object: afterNight and every hear `dawn`, beforeNight hears `day` (night 1:
    `levelStart`), and it sends its object the `do` as a signal, delivered at once, so the level's own dawn and day
    rules (which run after every schedule) see the new state. Two things set it apart from a written rule: it runs
    while its object is switched off or silenced, and it catches up when nights were passed over (a run resumed on a
    later day, `waves startNight`), sending only what still shows: on or off, the last pose or dock, the last phase.
*/
namespace PalaceMod.Builder.Logic
{
    /// <summary>One schedule entry as a rule carries it.</summary>
    internal sealed class ScheduledChange
    {
        public JObject Entry;
        public string Do;

        /// <summary>Whether the moment an event marks is this entry's (`dawn` has the night that ended, `day` the
        /// coming one).</summary>
        public bool RunsOn(LogicEvent e, int scheduleNight) => e.Name switch
        {
            "dawn" => ScheduleTimeline.Runs(Entry, (int)e.Value + 1, out bool dawn) && dawn,
            "day" => ScheduleTimeline.Runs(Entry, (int)e.Value, out bool dawn) && !dawn,
            "levelStart" => scheduleNight <= 1 && ScheduleTimeline.Runs(Entry, 1, out _),
            _ => false,
        };
    }

    public sealed partial class LogicWorld
    {
        private readonly List<(LogicEntity e, ScheduledObject o, List<CompiledRule> rules)> scheduled = [];

        /// <summary>The night (the running one, or by day the coming one) the schedules stand at.</summary>
        public int ScheduleNight { get; internal set; } = 1;

        /// <summary>The placed and attached objects with a schedule, with what the timeline knows of them.</summary>
        public IEnumerable<(LogicEntity Entity, ScheduledObject Object)> Scheduled => scheduled.Where(s => !s.e.Destroyed).Select(s => (s.e, s.o));

        /// <summary>A saved state is being put back: `enable`/`disable` inputs then only restore what they switched.</summary>
        public bool Restoring { get; private set; }

        /// <summary>Whether an object has a schedule: then switching it off closes it for real (AttachedSwitch).</summary>
        public bool HasSchedule(LogicEntity e) => scheduled.Any(s => s.e == e);

        private void AttachSchedule(LogicEntity e, JObject place, JObject template, string placePath, string templatePath)
        {
            bool own = place?["schedule"] is JArray;
            if (!own && template?["schedule"] is not JArray) return;
            var o = ScheduleTimeline.Describe(e.Id.IndexOf(':') > 0 || e.Id == "castle" || place == null ? e.Id : "place:" + e.Id, e.Id, place ?? new JObject(), template);
            var rules = new List<CompiledRule>();
            for (int i = 0; i < o.Entries.Count; i++)
            {
                if (o.Entries[i] is not JObject entry) continue;
                string path = $"{(own ? placePath : templatePath)}.schedule[{i}]", name = ScheduleTimeline.Do(entry);
                var r = new CompiledRule
                {
                    Index = i, Path = path, Note = $"{ScheduleTimeline.When(entry)}: {name}",
                    Event = ScheduleTimeline.Int(entry, "beforeNight") is int n ? n == 1 ? "levelStart" : "day" : "dawn",
                    Schedule = new ScheduledChange { Entry = entry, Do = name },
                };
                r.When = new JObject { ["on"] = r.Event };
                try
                {
                    if (string.IsNullOrEmpty(name)) throw new LogicError("a schedule entry needs a \"do\"");
                    if (entry["if"] is JValue cond && cond.Type != JTokenType.Null) r.Conditions.Add(RuleCompiler.Cond(cond, path + ".if"));
                }
                catch (LogicError err) { r.CompileError = err.Message; CompileErrors.Add($"{path}: {err.Message}"); }
                rules.Add(r);
                AddInstance(e, r, null);
            }
            // A template's schedule also runs on copies spawned later, from then on; only what stands in the level
            // has a state on nights passed over.
            if (rules.Count > 0 && place != null) scheduled.Add((e, o, rules));
        }

        /// <summary>
        /// Bring every scheduled object to a night that came without its dawns: entries of the nights after
        /// <see cref="ScheduleNight"/> up to it run in order, and each object gets what they add up to.
        /// </summary>
        public void CatchUpSchedules(int night, bool fromStart = false)
        {
            int from = fromStart ? 1 : ScheduleNight + 1;
            ScheduleNight = night;
            foreach (var (e, o, rules) in scheduled.ToList())
            {
                if (e.Destroyed) continue;
                bool on = e.Enabled, gone = false;
                string at = null, phase = null;
                for (int n = from; n <= night && !gone; n++)
                    foreach (int i in ScheduleTimeline.At(o.Entries, n))
                    {
                        var r = rules.FirstOrDefault(x => x.Index == i);
                        if (r == null || r.CompileError != null) continue;
                        var ev = new LogicEvent { Name = r.Event, Subject = Level, Value = r.Event == "dawn" ? n - 1 : n };
                        try { if (r.Conditions.Any(c => !c(new LogicContext { World = this, Self = e, Event = ev, Subject = Level }))) continue; }
                        catch (LogicError err) { TraceAdd(e.Id, r.Label, r.Path, r.Event, TraceOutcome.Error, err.Message, n, null); continue; }
                        switch (ScheduleTimeline.Effect(o, r.Schedule.Do))
                        {
                            case ScheduleEffect.Enable: on = true; break;
                            case ScheduleEffect.Disable: on = false; break;
                            case ScheduleEffect.Toggle: on = !on; break;
                            case ScheduleEffect.Destroy: gone = true; break;
                            case ScheduleEffect.Place: at = r.Schedule.Do; break;
                            case ScheduleEffect.Phase: phase = r.Schedule.Do; break;
                        }
                        TraceAdd(e.Id, r.Label, r.Path, r.Event, TraceOutcome.Fired, r.Note + " (caught up)", n, null);
                        if (gone) break;
                    }
                if (gone) { Change(e, "destroy", night); continue; }
                if (at != null) Change(e, at, night);
                if (phase != null) Change(e, phase, night);
                if (on != e.Enabled) Change(e, on ? "enable" : "disable", night);
            }
        }

        /// <summary>After a restore: catch up a state saved before the level had schedules, and take away what an entry
        /// had destroyed (the level's setup brought it back).</summary>
        public void SettleSchedules(int night)
        {
            if (ScheduleNight != night) CatchUpSchedules(night);
            foreach (var (e, o, _) in scheduled.ToList())
                if (!e.Destroyed && ScheduleTimeline.StateAt(o, night) is { Gone: true, Conditional: false }) Change(e, "destroy", night);
        }

        /// <summary>A schedule is about to change an object, and has (what stands on it is looked after: ScheduleManager).</summary>
        public static event Action<LogicEntity> ScheduleChanging, ScheduleChanged;

        private void Change(LogicEntity e, string name, double night, int depth = 0)
        {
            // On or off, never a mover's own toggle (running or stopped).
            if (name == "toggle") name = e.Enabled ? "disable" : "enable";
            ScheduleChanging?.Invoke(e);
            DeliverSignal(e, new LogicEvent { Name = "signal", Text = name, Subject = e, Other = e, Value = night, Depth = depth, Seq = ++seq });
            ScheduleChanged?.Invoke(e);
        }

        /// <summary>Put back a saved on/off state, with what it switches (the body, a spawn line, a slot).</summary>
        private void RestoreEnabled(LogicEntity e, bool on)
        {
            if (e.Enabled == on) return;
            Restoring = true;
            try { SetEnabled(e, on, null); }
            finally { Restoring = false; }
        }
    }
}
