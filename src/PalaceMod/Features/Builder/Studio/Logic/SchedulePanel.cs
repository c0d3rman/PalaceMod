using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using PalaceMod.Builder.Model.Logic;

/*
    The Schedule section of the Behaviour tab: the selected thing's changes on set nights as a list, each opening a small
    editor (after or before a night, or every few nights; what it does; an optional condition). The night timeline
    (ScheduleTimelinePanel) edits the same list cell by cell.
*/
namespace PalaceMod.Builder.Studio.Logic
{
    internal static class SchedulePanel
    {
        public static void Put(JObject node, JArray entries)
        {
            if (entries == null || entries.Count == 0) node.Remove("schedule");
            else node["schedule"] = entries;
        }

        /// <summary>The level page's way into the timeline.</summary>
        public static void LevelRow(ModPage page)
        {
            StudioDock.SmallHeader(page, "Nights");
            int n = NightProbe.Objects.Count(o => o.HasSchedule);
            LogicFields.Action(page, "Night timeline...", ScheduleTimelinePanel.Open, "What changes by itself on which night, and every night's routes.", n == 0 ? null : n == 1 ? "1 thing" : $"{n} things");
        }

        /// <summary>The owner as a schedule sees it: a template's fields under a place's own.</summary>
        private static ScheduledObject Read(LogicOwner owner)
        {
            var node = owner.Effective() ?? new JObject();
            return ScheduleTimeline.Describe(owner.Kind == OwnerKind.Place ? "place:" + owner.Id : owner.Id, owner.Id, node, null);
        }

        public static void Build(ModPage page, LogicOwner owner)
        {
            StudioDock.SmallHeader(page, "Schedule");
            var o = Read(owner);
            var entries = o.Entries ?? [];
            if (entries.Count == 0) page.Text(LogicFields.Dim("Changes by itself on set nights: off after night 3, back before night 7."));
            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i] is not JObject e) continue;
                int index = i;
                string what = ScheduleTimeline.Do(e);
                StudioDock.DetailRow(page, LogicFields.Esc(Say(o, what)), LogicFields.Esc(ScheduleTimeline.When(e) + (e["if"] != null ? $", if {e["if"]}" : "")), false, null,
                    () => Open(owner, index), () => "Click to change it.");
            }
            LogicFields.Buttons(page, ("+ Change", () => Add(owner), "Adds a change on a night."),
                ("Timeline", owner.IsTemplate ? null : ScheduleTimelinePanel.Open, "All the level's changes, night by night."));
        }

        private static string Say(ScheduledObject o, string what) => what switch
        {
            null or "" => "Nothing yet",
            "enable" => "On",
            "disable" => "Off",
            "toggle" => "On or off, the other way",
            "destroy" => "Destroyed",
            _ => ScheduleTimeline.Effect(o, what) switch { ScheduleEffect.Place => "At " + what, ScheduleEffect.Phase => "Phase " + what, _ => "Signal " + what },
        };

        private static void Add(LogicOwner owner)
        {
            var o = Read(owner);
            int last = (o.Entries ?? []).OfType<JObject>().Select(e => ScheduleTimeline.Int(e, "afterNight") ?? ScheduleTimeline.Int(e, "beforeNight") ?? 0).DefaultIfEmpty(0).Max();
            // A change after the last night never happens.
            if (Studio.Level != null) last = Math.Max(0, Math.Min(last, NightProbe.NightCount - 2));
            string what = o.Docks.Concat(o.Poses).FirstOrDefault(p => p != o.StartAt) ?? (ScheduleTimeline.StateAt(o, last + 2).On ? "disable" : "enable");
            Edit(owner, "Add a change", list => list.Add(new JObject { ["afterNight"] = last + 1, ["do"] = what }));
            Open(owner, (o.Entries?.Count ?? 0));
        }

        private static void Edit(LogicOwner owner, string label, Action<JArray> change, string coalesce = null)
        {
            // A place without its own list takes its template's first, then has its own.
            var list = (Read(owner).Entries?.DeepClone() as JArray) ?? [];
            change(list);
            owner.Edit(label, n => Put(n, list), coalesce);
        }

        private static readonly string[] Moments = ["After a night", "Before a night", "Every few nights"];

        /// <summary>One change's editor.</summary>
        public static void Open(LogicOwner owner, int index) => ModPopup.Open("Change on a night", page =>
        {
            var o = Read(owner);
            if (o.Entries == null || index >= o.Entries.Count || o.Entries[index] is not JObject e) { page.Text("That change is gone."); return; }
            void Change(string label, Action<JObject> change)
            {
                Edit(owner, label, list => { if (index < list.Count && list[index] is JObject x) change(x); }, $"schedule:{owner.Kind}:{owner.Id}:{index}");
                ModPopup.Current?.Refresh();
            }
            int Get(string field, int or) => ScheduleTimeline.Int((JObject)Read(owner).Entries?.ElementAtOrDefault(index), field) ?? or;

            int moment = e["beforeNight"] != null ? 1 : e["every"] != null ? 2 : 0;
            page.Choice("When", Moments, () => moment, i => Change("Set when", x =>
            {
                int night = ScheduleTimeline.Int(x, "afterNight") ?? ScheduleTimeline.Int(x, "beforeNight") ?? ScheduleTimeline.Int(x, "from") ?? 1;
                var rest = x.Properties().Where(p => p.Name is not ("afterNight" or "beforeNight" or "every" or "from" or "until")).ToList();
                x.RemoveAll();
                if (i == 0) x["afterNight"] = night;
                else if (i == 1) x["beforeNight"] = night;
                else { x["every"] = 2; x["from"] = night; }
                foreach (var p in rest) x[p.Name] = p.Value;
            }), tooltip: () => "After a night: at its dawn. Before a night: as the day before it starts (before night 1: from the start).");
            if (moment == 2)
            {
                page.Number("Every (nights)", () => Get("every", 1), (int v) => Change("Set every", x => x["every"] = v), 1, 99);
                page.Number("From night", () => Get("from", Get("every", 1)), (int v) => Change("Set from", x => x["from"] = v), 1, 99, tooltip: () => "The first night it runs after.");
                page.Number("Until night", () => Get("until", 0), (int v) => Change("Set until", x => { if (v == 0) x.Remove("until"); else x["until"] = v; }), 0, 99, format: v => v == 0 ? "no end" : v.ToString(),
                    tooltip: () => "The last night it may run after.");
            }
            else
            {
                string field = moment == 1 ? "beforeNight" : "afterNight";
                page.Number("Night", () => Get(field, 1), (int v) => Change("Set the night", x => x[field] = v), 1, 99);
            }

            var names = new List<string> { "enable", "disable", "toggle", "destroy" };
            names.AddRange(o.States);
            string what = ScheduleTimeline.Do(e) ?? "";
            bool signal = !names.Contains(what);
            var labels = names.Select(n => LogicFields.Esc(Say(o, n))).Append("Send a signal").ToList();
            page.Choice("It becomes", labels, () => signal ? names.Count : names.IndexOf(what), i => Change("Set what", x => x["do"] = i < names.Count ? names[i] : "signal"));
            if (signal)
                page.TextInput("Signal", () => what, v => { if (!string.IsNullOrWhiteSpace(v)) Change("Set the signal", x => x["do"] = v.Trim()); }, () => "Sent to its own rules; one that's off doesn't hear it.", 40);
            var cond = new ParamUi { Name = "if", Label = "If", Kind = ParamKind.Condition, Desc = "A yes/no formula, asked at that moment; the change is skipped when it's no. Empty: always." };
            LogicFields.Param(page, "Only if", cond, () => (Read(owner).Entries?.ElementAtOrDefault(index) as JObject)?["if"], (v, l) => Change("Set the condition", x => { if (v == null || (string)v == "") x.Remove("if"); else x["if"] = v; }), owner.Scope(null));
            page.Button("Remove", () => { Edit(owner, "Remove a change", list => { if (index < list.Count) list.RemoveAt(index); }); ModPopup.Current?.Close(); });
        }, width: 560f);
    }
}
