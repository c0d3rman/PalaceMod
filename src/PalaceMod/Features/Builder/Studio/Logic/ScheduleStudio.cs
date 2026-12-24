using System;
using System.Collections.Generic;
using System.Linq;
using PalaceMod.Builder.Model.Logic;

/*
    Wires the night timeline and the night route check into the Studio (docs/builder-primitives.md, section 1), and the
    dev command that drives them.
*/
namespace PalaceMod.Builder.Studio.Logic
{
    internal sealed class ScheduleStudioManager : BaseManager
    {
        public override void Awake(Plugin plugin)
        {
            base.Awake(plugin);
            Studio.AddOverlay(ScheduleTimelinePanel.Instance);
            Studio.AddViewToggle("nights", "Night timeline", () => ScheduleTimelinePanel.IsOpen, v => { if (v) ScheduleTimelinePanel.Open(); else ScheduleTimelinePanel.Close(); });
            Studio.AddContextItems(ContextItems);
            Studio.AddCancelHandler(ScheduleTimelinePanel.Cancel);
            Studio.ItemsChanged += ScheduleTimelinePanel.OnItemsChanged;
            Studio.SelectionChanged += ScheduleTimelinePanel.OnSelection;
            DevCommands.Register("builder-schedule", "builder-schedule state | open | close | night <n|off> | set <key> <night> <what> [only] | cell <key> <night> | entry <index> | check   the Studio's night timeline", Run);
        }

        private static IEnumerable<(string label, Action run)> ContextItems(IReadOnlyList<string> keys)
        {
            if (keys.Count == 1 && ScheduleTimelinePanel.ForItem(keys[0]) != null) yield return ("Change on a night...", ScheduleTimelinePanel.Open);
        }

        private static string Run(string[] args)
        {
            if (Studio.Mode != StudioMode.Edit) throw new InvalidOperationException("the Studio isn't editing a level");
            ScheduledObject Find(string key) => ScheduleTimelinePanel.Describe(key) ?? throw new ArgumentException("no " + key);
            switch (args.FirstOrDefault() ?? "state")
            {
                case "state": return State();
                case "open": ScheduleTimelinePanel.Open(); return "open";
                case "close": ScheduleTimelinePanel.Close(); return "closed";
                case "night": ScheduleTimelinePanel.Step(args[1] == "off" ? null : int.Parse(args[1])); return State();
                case "set": ScheduleTimelinePanel.Set(Find(args[1]), int.Parse(args[2]), args[3], args.ElementAtOrDefault(4) == "only"); return State();
                case "cell": ScheduleTimelinePanel.Edit(Find(args[1]).Key, int.Parse(args[2]), null); return "menu open";
                case "entry": SchedulePanel.Open(LogicStudio.SelectedOwner(), int.Parse(args[1])); return "editor open";
                case "check": ScheduleTimelinePanel.Check(); return State();
            }
            throw new ArgumentException("builder-schedule state | open | close | night | set | cell | entry | check");
        }

        private static string State()
        {
            int nights = NightProbe.NightCount;
            return $"{(ScheduleTimelinePanel.IsOpen ? "open" : "closed")}, showing {(ScheduleTimelinePanel.Night is int n ? "night " + n : "as placed")}, {nights} nights, routes {(NightProbe.Fresh ? "fresh" : "stale")}\n"
                + string.Join("\n", NightProbe.Objects.Where(o => o.HasSchedule).Select(o => $"{o.Key}: {string.Join(" ", ScheduleTimeline.Timeline(o, nights).Select(s => $"{s.Night}:{ScheduleTimeline.Word(o, s)}"))}   {o.Entries.ToString(Newtonsoft.Json.Formatting.None)}"))
                + "\n" + string.Join("\n", NightProbe.Nights.Select(c => $"night {c.Night}: {string.Join(", ", c.Routes.Select(r => $"{r.Line} {(r.Reachable ? $"{r.Length:0} m" : "BLOCKED")}"))}{(c.Closed.Count > 0 ? "; closed " + string.Join(", ", c.Closed) : "")}"))
                + "\nproblems: " + string.Join(" | ", StudioDock.LevelIssues().Select(i => i.Message))
                + "\nview: " + string.Join("; ", StudioScene.NightView.Select(kv => $"{kv.Key} {(kv.Value is { } v ? $"at {v.pos}" : "hidden")}"));
        }
    }
}
