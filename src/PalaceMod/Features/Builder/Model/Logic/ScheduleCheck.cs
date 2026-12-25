using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

/*
    The offline checks of a `schedule` (LogicValidator calls it for places, templates and attached objects).
    agent-kit/palace_schedule.py's `check` is its port: keep the messages the same.
*/
namespace PalaceMod.Builder.Model.Logic
{
    public static class ScheduleCheck
    {
        private static readonly string[] Everywhere = ["enable", "disable", "toggle", "destroy"];

        /// <param name="o">The object, described from its JSON (its template's fields under its own).</param>
        /// <param name="path">The schedule's JSON path.</param>
        /// <param name="rules">The rules it carries (its own and its template's): the signals they hear are fine to send.</param>
        /// <param name="nights">How many nights the level has; 0 when that isn't known.</param>
        public static void Run(IReadOnlyList<ScheduleDef> schedule, ScheduledObject o, string path, IEnumerable<RuleDef> rules, int nights,
            Action<string, string> error, Action<string, string> warn, Action<string, string> condition)
        {
            if (schedule == null) return;
            var hears = new HashSet<string>(StringComparer.Ordinal);
            bool hearsAny = false;
            foreach (var r in rules ?? [])
            {
                if (r?.Preset != null) hearsAny = true;   // what a preset's rules hear isn't known here
                if (r?.When?.On != "signal") continue;
                if (r.When.Params?["name"] is JValue { Type: JTokenType.String } n) hears.Add((string)n);
                else hearsAny = true;
            }
            foreach (var (component, inputs) in new[] { ("mover", "mover"), ("area", "area"), ("interact", "interact") })
                if (o.Def?[component] is JObject && LogicSchema.Inputs.TryGetValue(inputs, out var names)) hears.UnionWith(names);

            for (int i = 0; i < schedule.Count; i++)
            {
                var e = schedule[i];
                string p = $"{path}[{i}]";
                if (e == null) { error(p, "is empty"); continue; }
                int moments = new object[] { e.AfterNight, e.BeforeNight, e.Every }.Count(x => x != null);
                if (moments != 1) error(p, "needs exactly one of afterNight, beforeNight or every");
                Night(e.AfterNight, p + ".afterNight", nights - 1, "nothing comes after the last night");
                Night(e.BeforeNight, p + ".beforeNight", nights, "the level has no such night");
                if (e.Every is int every && every < 1) error(p + ".every", "must be 1 or more nights");
                if (e.Every == null && (e.From != null || e.Until != null)) error(p + (e.From != null ? ".from" : ".until"), "from and until go with every");
                if (e.From is int from && from < 1) error(p + ".from", "nights count from 1");
                if (e.Every != null && e.Until is int until && until < (e.From ?? e.Every)) error(p + ".until", $"is before its first night ({e.From ?? e.Every}): it never runs");
                if (e.If != null) condition(e.If, p + ".if");
                string name = e.Do?.Trim();
                if (string.IsNullOrEmpty(name)) { error(p + ".do", "needs what to do: enable, disable, a pose, a dock, a phase or a signal's name"); continue; }
                if (ScheduleTimeline.Effect(o, name) != ScheduleEffect.Signal || hearsAny || hears.Contains(name)) continue;
                var known = Everywhere.Concat(o.States).Concat(hears).Distinct().ToList();
                warn(p + ".do", $"nothing here answers \"{name}\"" + ExprChecker.Suggest(name, known) + $" (it knows {string.Join(", ", known)}, or add a rule that hears the signal)");
            }

            void Night(int? n, string p, int last, string late)
            {
                if (n is not int v) return;
                if (v < 1) error(p, "nights count from 1");
                else if (nights > 0 && v > last) warn(p, $"never runs: the level has {nights} nights, and {late}");
            }
        }

        /// <summary>Enemies sent from a spawn line on a night its schedule has it closed: (night, what to say).</summary>
        public static IEnumerable<(int Night, string Message)> ClosedLines(ScheduledObject o, Func<int, IEnumerable<string>> linesUsed, int nights)
        {
            if (!o.IsLine || !o.HasSchedule) yield break;
            string line = o.Key.Substring(5);
            foreach (var s in ScheduleTimeline.Timeline(o, Math.Max(1, nights)))
                if (!s.On && s.Night <= nights && linesUsed(s.Night).Contains(line))
                    yield return (s.Night, $"night {s.Night} sends enemies from {line}, but its schedule has it off that night: they won't come");
        }
    }
}
