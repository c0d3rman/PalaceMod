using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using PalaceMod.Builder.Logic.Bodies;
using PalaceMod.Builder.Model.Logic;
using TMPro;
using UnityEngine;

/*
    The night timeline (docs/builder-primitives.md, section 1): a panel along the bottom of the Studio with the level's
    scheduled objects as rows and its nights as columns. A cell says what the object is that night and opens a small menu
    that changes it from that night on (or only then); a night's number shows the level as it is that night; the Routes
    row says which nights have a spawn line without a way to the castle.
*/
namespace PalaceMod.Builder.Studio.Logic
{
    internal sealed class ScheduleTimelinePanel : IStudioOverlay
    {
        public static readonly ScheduleTimelinePanel Instance = new();

        private const float G = ModDock.Gutter, StatusH = 40f, Left = G + 76f + G + 300f + G, Right = G + 340f + G;
        private const float RowH = 36f, LabelW = 210f, CellW = 66f, Gap = 4f, MaxRows = 6f;

        private static readonly Color OnColor = new(0.20f, 0.38f, 0.33f), OffColor = new(0.17f, 0.15f, 0.13f), MovedColor = new(0.22f, 0.32f, 0.46f),
            PhaseColor = new(0.36f, 0.27f, 0.47f), GoneColor = new(0.36f, 0.16f, 0.14f), BlockedColor = new(0.5f, 0.15f, 0.12f), ShownColor = new(0.55f, 0.44f, 0.2f);

        private static ModDockPanel panel;
        private static bool open, dirty, checkWhenReady;
        private static int first = 1, idleFrames;

        /// <summary>The night the map shows, or null for the level as it's placed.</summary>
        public static int? Night { get; private set; }
        public static bool IsOpen => open;

        // ---- Open, close, step -----------------------------------------------------------------------------------------

        public static void Open()
        {
            if (Studio.Mode != StudioMode.Edit) return;
            open = dirty = true;
            if (!NightProbe.Fresh) checkWhenReady = true;
        }

        public static void Close()
        {
            open = false;
            Step(null);
            panel?.SetVisible(false);
        }

        /// <summary>Shows the level as it is on a night (null: as it's placed).</summary>
        public static void Step(int? night)
        {
            if (night is int n) night = Mathf.Clamp(n, 1, NightProbe.NightCount);
            bool changed = night != Night;
            Night = night;
            dirty = true;
            if (Night is int now && open)
            {
                int columns = Columns(Width());
                if (now < first) first = now;
                else if (now >= first + columns) first = now - columns + 1;
            }
            Show();
            if (changed || Night != null) DrawRoutes();
        }

        private static void Show()
        {
            if (!StudioScene.Ready) return;
            if (Night is not int n) { if (StudioScene.NightView.Count > 0) StudioScene.ShowNight(null); return; }
            var view = new Dictionary<string, (Vector3 pos, float yaw)?>();
            foreach (var o in NightProbe.Objects.Where(o => o.HasSchedule || !o.StartsOn || o.StartAt != null))
            {
                if (StudioScene.Find(StudioKey(o)) is not { } item || item.IsCastle) continue;
                var s = ScheduleTimeline.StateAt(o, n);
                if (!s.On) { view[item.Key] = null; continue; }
                if (s.At == null) continue;
                var (pos, rot) = NightRoutes.PoseOf(o, s.At, item.Pos, Quaternion.Euler(0f, item.Yaw, 0f));
                view[item.Key] = (pos, rot.eulerAngles.y);
            }
            StudioScene.ShowNight(view);
        }

        private static void DrawRoutes()
        {
            if (!StudioScene.Ready) return;
            if (Night != null ? NightProbe.Fresh : StudioViewOptions.Routes && NightProbe.Fresh) StudioScene.ShowRoutes(NightProbe.Shown());
            else StudioScene.ShowRoutes([]);
        }

        public static void Check()
        {
            StudioShell.CheckPaths();
            if (Night == null && !StudioViewOptions.Routes) StudioScene.ShowRoutes([]);
            dirty = true;
        }

        /// <summary>After every edit, undo and redo (the scene has just been matched to the level again).</summary>
        public static void OnItemsChanged()
        {
            if (Studio.Mode != StudioMode.Edit) return;
            NightProbe.OnEdited();
            dirty = true;
            if (Night != null) { Show(); DrawRoutes(); }
        }

        public static void OnSelection() => dirty = true;

        public static bool Cancel()
        {
            if (!open) return false;
            if (Night != null) { Step(null); return true; }
            Close();
            return true;
        }

        // ---- Per frame (an overlay of the edit mode) ---------------------------------------------------------------------

        public void Draw()
        {
            // A level with schedules gets its nights checked once it's open, so its Problems are there without asking.
            if (NightProbe.Nights.Count == 0 && !checkWhenReady && ++idleFrames == 30 && NightProbe.AnySchedule) checkWhenReady = true;
            if (checkWhenReady && AstarPath.active != null && !Input.GetMouseButton(0) && !ModTextInput.Active)
            {
                checkWhenReady = false;
                Check();
            }
            if (!open) return;
            var dock = StudioDock.Dock;
            if (dock?.Root == null) return;
            if (panel == null)
            {
                panel = dock.AddPanel("Nights", new Vector2(0, 0), new Vector2(1, 0), new Vector2(Left, G + StatusH + G), new Vector2(-Right, G + StatusH + G + 200f));
                dirty = true;
            }
            // The rule editor takes the same room while it's open.
            bool show = !RuleEditor.IsShown;
            if (panel.Visible != show) { panel.SetVisible(show); dirty = true; }
            if (!show || panel.Body == null) return;
            if (panel.Body.childCount == 0) dirty = true;
            if (!dirty || ModTextInput.Active || Input.GetMouseButton(0)) return;
            dirty = false;
            Build();
        }

        public void Hide()
        {
            idleFrames = 0;
            checkWhenReady = false;
            Night = null;
            pinned.Clear();
            if (StudioScene.Ready && StudioScene.NightView.Count > 0) StudioScene.ShowNight(null);
            if (Studio.Mode != StudioMode.Edit || !StudioShell.Editing || StudioShell.Suspended?.Invoke() != true) NightProbe.Reset();
            panel?.SetVisible(false);
            dirty = true;
        }

        // ---- The grid --------------------------------------------------------------------------------------------------

        private static float Width() => panel?.Rect != null ? panel.Rect.rect.width - ModDockPanel.Padding * 2f : 1000f;
        private static int Columns(float width) => Mathf.Max(1, Mathf.FloorToInt((width - LabelW - 14f) / (CellW + Gap)));

        /// <summary>The scheduled objects, and the selected one so it can get its first change.</summary>
        private static List<ScheduledObject> Rows()
        {
            var rows = NightProbe.Objects.Where(o => o.HasSchedule).ToList();
            foreach (string key in pinned) if (rows.All(r => r.Key != key) && Describe(key) is { } o) rows.Add(o);
            if (Studio.Selection.Count == 1 && ForItem(Studio.Selection[0]) is { } picked && rows.All(r => r.Key != picked.Key)) rows.Add(picked);
            return rows;
        }

        private static readonly List<string> pinned = [];

        /// <summary>A row for something that can't be clicked on the map or is hard to find there: any spawn line (the
        /// level's own added ones aren't drawn in the editor) or placed thing.</summary>
        private static void PickRow(RectTransform near) => ModPopup.Open("Add a row", page =>
        {
            void Pick(string key, string label) => page.Row(LogicFields.Esc(label), null, (string)null, () => { pinned.Remove(key); pinned.Add(key); dirty = true; ModPopup.Current?.Close(); });
            page.Header("Spawn lines");
            foreach (var i in Studio.Items.Where(i => i.Kind == StudioItemKind.Line && !i.Removed)) Pick(i.Key, i.Name);
            foreach (var l in Studio.Level?.SpawnLines?.Add ?? []) if (l?.Id != null && Studio.Find("line:" + l.Id) == null) Pick("line:" + l.Id, l.Id);
            var places = Studio.Items.Where(i => i.Kind == StudioItemKind.Place).ToList();
            if (places.Count > 0) page.Header("Placed things");
            foreach (var i in places) Pick(i.Key, i.Name);
        }, near, width: 420f);

        /// <summary>A place or attached object by its schedule key, whether or not it has a schedule yet.</summary>
        public static ScheduledObject Describe(string key) => NightProbe.Objects.FirstOrDefault(o => o.Key == key)
            ?? (Studio.Find(key) != null ? ForItem(key) : key.StartsWith("line:") && Studio.Level?.SpawnLines?.Add?.Any(l => "line:" + l?.Id == key) == true ? ScheduleTimeline.Describe(key, key, new JObject(), null) : null);

        public static string StudioKey(ScheduledObject o) => o.Key == "castle" ? Studio.Items.FirstOrDefault(i => i.IsCastle)?.Key : o.Key;

        /// <summary>A Studio item as a schedule sees it (with no schedule yet, if so).</summary>
        public static ScheduledObject ForItem(string studioKey)
        {
            if (Studio.Find(studioKey) is not { } item || item.Kind == StudioItemKind.Group) return null;
            string key = LogicDoc.AttachKey(studioKey, item.IsCastle);
            return NightProbe.Objects.FirstOrDefault(o => o.Key == key)
                ?? (item.Kind == StudioItemKind.Place ? null : ScheduleTimeline.Describe(key, key, new JObject(), null));
        }

        private static string Name(ScheduledObject o) => !string.IsNullOrEmpty(o.Name) ? o.Name : Studio.Find(StudioKey(o))?.Name ?? o.Label;

        private static void Build()
        {
            var rows = Rows();
            float listH = Mathf.Clamp(rows.Count, 1f, MaxRows) * (RowH + Gap);
            float height = 46f + 2f * (RowH + Gap) + listH + ModDockPanel.Padding * 2f;
            panel.OffsetMax = new Vector2(-Right, G + StatusH + G + height);
            panel.Layout();
            panel.Clear();
            var body = panel.Body;
            float width = Width();
            int nights = NightProbe.NightCount, columns = Mathf.Min(Columns(width), nights);
            first = Mathf.Clamp(first, 1, Mathf.Max(1, nights - columns + 1));

            // Title and the buttons.
            string shown = Night is int s ? $"Showing night {s} and the day before it" : "Showing the level as it's placed";
            Text(body, "Title", $"Nights   {LogicFields.Dim(shown)}", 0f, 0f, width - 610f, 38f, 24f);
            float x = width;
            void Button(string label, float w, Action run, string tip, bool on = false)
            {
                x -= w;
                var t = ModTile.Create(body, "Nights " + label, new Vector2(w, 36f), null, label, 19f);
                t.Label.alignment = TextAlignmentOptions.Center;
                t.Place(new Vector2(x, 0f));
                t.SetOn(on);
                t.Applied += run;
                if (tip != null) ModTooltip.Attach(t, label, () => tip);
                x -= 6f;
            }
            Button("Close", 76f, Close, "Esc");
            Button("Check routes", 140f, Check, "Looks again for a way to the castle from every spawn line, on every night.");
            Button("+ Row", 80f, () => PickRow(null), "Adds a row for a spawn line or a placed thing. Whatever is selected on the map has one already.");
            Button("Next", 70f, () => Step((Night ?? 0) + 1), "Shows the level on the next night.");
            Button("Back", 70f, () => Step(Night is int n && n > 1 ? n - 1 : null), "Shows the level on the night before.");
            Button("As placed", 116f, () => Step(null), "Shows everything where it's placed, as you edit it.", Night == null);

            // Night numbers.
            float y = -46f;
            if (nights > columns)
            {
                Pager(body, "Nights earlier", "<", 0f, y, first > 1 ? () => { first = Mathf.Max(1, first - columns); dirty = true; } : null);
                Pager(body, "Nights later", ">", 42f, y, first + columns <= nights ? () => { first = Mathf.Min(nights - columns + 1, first + columns); dirty = true; } : null);
                Text(body, "Range", LogicFields.Dim($"of {nights}"), 90f, y, LabelW - 90f, RowH, 19f);
            }
            else Text(body, "Range", LogicFields.Dim("Night"), 4f, y, LabelW, RowH, 19f);
            for (int c = 0; c < columns; c++)
            {
                int n = first + c;
                var t = Cell(body, $"Night {n}", n.ToString(), c, y);
                if (Night == n) t.SetFill(ShownColor);
                t.Applied += () => Step(Night == n ? null : n);
                ModTooltip.Attach(t, $"Night {n}", () => Night == n ? "Back to the level as it's placed." : "Shows the level as it is that night and the day before it.");
            }
            y -= RowH + Gap;

            // Routes.
            Text(body, "Routes", "Routes", 4f, y, LabelW, RowH, 21f);
            for (int c = 0; c < columns; c++) RouteCell(body, first + c, c, y);
            y -= RowH + Gap;

            // Objects.
            if (rows.Count == 0)
            {
                Text(body, "Empty", LogicFields.Dim("Nothing changes by itself yet. Select a bridge, a spawn line, a slot or a prop, then click a night in its row."), 4f, y, width, RowH, 20f);
                panel.Refetch();
                return;
            }
            var list = ModScrollArea.Create(body, new Vector2(width, listH), StudioDock.Dock.Frame).Place(new Vector2(0f, y));
            for (int r = 0; r < rows.Count; r++) Row(list.Content, rows[r], r, columns);
            list.SetContentHeight(rows.Count * (RowH + Gap));
            int selected = rows.FindIndex(o => Studio.Selection.Contains(StudioKey(o)));
            if (selected >= MaxRows) list.ScrollTo((selected - MaxRows + 1) * (RowH + Gap));
            panel.Refetch();
        }

        private static void Row(Transform parent, ScheduledObject o, int r, int columns)
        {
            float y = -r * (RowH + Gap);
            string key = StudioKey(o);
            var label = ModTile.Create(parent, "Object " + o.Key, new Vector2(LabelW - Gap, RowH), null, LogicFields.Esc(Name(o)), 20f);
            label.Place(new Vector2(0f, y));
            label.Label.alignment = TextAlignmentOptions.Left;
            label.SetOn(key != null && Studio.Selection.Contains(key));
            label.Applied += () => { if (Studio.Find(key) == null) return; Studio.Select([key]); Studio.Frame([key]); };
            ModTooltip.Attach(label, Name(o), () => o.HasSchedule
                ? string.Join("\n", o.Entries.OfType<JObject>().Select(e => $"{ScheduleTimeline.When(e)}: {ScheduleTimeline.Do(e)}{(e["if"] != null ? $" if {e["if"]}" : "")}"))
                : "No changes yet: click a night to make one.");
            var states = ScheduleTimeline.Timeline(o, first + columns - 1);
            for (int c = 0; c < columns; c++)
            {
                int n = first + c;
                var s = states[n - 1];
                var t = Cell(parent, $"Cell {o.Key} {n}", LogicFields.Esc(ScheduleTimeline.Word(o, s) + (s.Signals.Count > 0 ? " *" : "")), c, y);
                t.SetFill(s.Gone ? GoneColor : !s.On ? OffColor : s.Phase != null ? PhaseColor : s.At != null && s.At != o.StartAt ? MovedColor : OnColor);
                t.SetMarker(s.Changes.Count > 0);
                t.SetBadge(s.Conditional ? "?" : null);
                t.Applied += () => Edit(o.Key, n, t.Rect);
                ModTooltip.Attach(t, $"{Name(o)}, night {n}", () => CellText(o, s));
            }
        }

        private static string CellText(ScheduledObject o, ScheduleState s)
        {
            var lines = new List<string> { char.ToUpperInvariant(ScheduleTimeline.Word(o, s)[0]) + ScheduleTimeline.Word(o, s).Substring(1) + "." };
            foreach (int i in s.Changes)
                if (o.Entries[i] is JObject e) lines.Add($"Changes {ScheduleTimeline.When(e)}: {ScheduleTimeline.Do(e)}{(e["if"] != null ? $", if {e["if"]}" : "")}");
            if (s.Conditional) lines.Add("If its conditions hold.");
            lines.Add("Click to change it from this night on.");
            return LogicFields.Esc(string.Join("\n", lines));
        }

        private static void RouteCell(Transform parent, int n, int column, float y)
        {
            var check = NightProbe.For(n);
            var blocked = check?.Blocked.ToList() ?? [];
            var t = Cell(parent, $"Route {n}", check == null ? "?" : blocked.Count == 0 ? "ok" : $"{blocked.Count} cut", column, y);
            if (check == null) t.SetDim(true);
            else if (blocked.Count > 0) { t.SetFill(BlockedColor); t.SetWarning(true); }
            t.Applied += () => { if (NightProbe.Fresh) Step(n); else { Check(); Step(n); } };
            ModTooltip.Attach(t, $"Routes on night {n}", () => check == null ? "Not checked since the level changed. Click to check."
                : LogicFields.Esc(string.Join("\n", check.Routes.Select(r => $"{r.Line}: {(r.Reachable ? $"{r.Length:0} m to the castle" : "no route to the castle")}{(check.Used.Contains(r.Line) ? "" : " (no enemies from it that night)")}")
                    .Concat(check.Closed.Select(l => $"{l}: closed")))));
        }

        private static ModTile Cell(Transform parent, string name, string text, int column, float y)
        {
            var t = ModTile.Create(parent, name, new Vector2(CellW, RowH), null, text, 19f);
            t.Label.alignment = TextAlignmentOptions.Center;
            t.Place(new Vector2(LabelW + column * (CellW + Gap), y));
            return t;
        }

        private static void Pager(Transform parent, string name, string text, float x, float y, Action run)
        {
            var t = ModTile.Create(parent, name, new Vector2(36f, RowH), null, text, 20f);
            t.Label.alignment = TextAlignmentOptions.Center;
            t.Place(new Vector2(x, y));
            if (run != null) t.Applied += run; else t.SetDim(true);
        }

        private static void Text(Transform parent, string name, string text, float x, float y, float w, float h, float size)
        {
            var t = GameWidgets.Text(parent, name, text, ModStyle.BodyFont, size, ModStyle.Gold, TextAlignmentOptions.MidlineLeft);
            t.enableWordWrapping = false;
            t.overflowMode = TextOverflowModes.Ellipsis;
            t.characterSpacing = 0f;
            t.raycastTarget = false;
            var r = t.rectTransform;
            r.anchorMin = r.anchorMax = r.pivot = new Vector2(0f, 1f);
            r.anchoredPosition = new Vector2(x, y);
            r.sizeDelta = new Vector2(w, h);
        }

        // ---- Editing a cell ----------------------------------------------------------------------------------------------

        private static bool onlyThatNight;

        /// <summary>The menu of a cell: what the object is from that night on.</summary>
        public static void Edit(string key, int night, RectTransform near)
        {
            onlyThatNight = false;
            ScheduledObject Now() => Describe(key);
            if (Now() is not { } start) return;
            ModPopup.Open($"{Name(start)}, night {night}", page =>
            {
                if (Now() is not { } o) return;
                var s = ScheduleTimeline.StateAt(o, night);
                string word = ScheduleTimeline.Word(o, s);
                void Option(string label, string what, bool isNow, string tip) =>
                    page.Row(label, isNow ? "now" : null, tip, () => { Set(o, night, what, onlyThatNight); ModPopup.Current?.Close(); });
                page.Toggle("Only this night", () => onlyThatNight, v => onlyThatNight = v, () => "Yes: it goes back the night after. No: it stays so until its next change.");
                Option("On", "enable", s.On && !s.Gone, null);
                Option(o.IsLine ? "Off (sends nobody)" : "Off", "disable", !s.On && !s.Gone, null);
                foreach (string at in o.Docks.Concat(o.Poses).Distinct())
                    Option("At " + LogicFields.Esc(at), at, word == at || (s.On && s.At == at), at == o.StartAt ? "Where it starts." : null);
                foreach (string phase in o.Phases) Option("Phase " + LogicFields.Esc(phase), phase, s.Phase == phase, null);
                page.TextInput("Send a signal", () => "", v => { if (string.IsNullOrWhiteSpace(v)) return; Set(o, night, v.Trim(), false); ModPopup.Current?.Close(); },
                    () => "Any other word is sent to the object's own rules (when: { signal: ... }).", 40, () => s.Signals.Count > 0 ? LogicFields.Esc(string.Join(", ", s.Signals)) : LogicFields.Dim("none"));
                if (s.Changes.Count > 0)
                    page.Button("No change this night", () => { Write(o, ScheduleEdit.NoChange(o, night), "No change"); ModPopup.Current?.Close(); }, "Takes away what changes just before this night.");
                if (Studio.Find(StudioKey(o)) != null) page.Button("All its changes...", () => { ModPopup.Current?.Close(); Studio.Select([StudioKey(o)]); StudioDock.ShowPanel("panel:" + LogicStudio.Tab); }, "The list in the Behaviour tab: repeats and conditions too.");
            }, near, width: 480f);
        }

        public static void Set(ScheduledObject o, int night, string what, bool only) =>
            Write(o, ScheduleEdit.Set(o, night, what, only), $"{Name(o)}: {what} on night {night}");

        private static void Write(ScheduledObject o, JArray entries, string label)
        {
            var owner = LogicOwner.ForItem(StudioKey(o)) ?? new LogicOwner { Kind = o.IsPlace ? OwnerKind.Place : OwnerKind.Attach, Id = o.Id, Title = o.Label };
            owner.Edit(label, n => SchedulePanel.Put(n, entries));
        }
    }
}
