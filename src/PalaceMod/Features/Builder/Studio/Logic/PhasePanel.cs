using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using PalaceMod.Builder.Model;
using PalaceMod.Builder.Studio.Enemies;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/*
    The Enemy Studio's Phases tab (docs/builder-primitives.md, section 5): the enemy's health bar with a mark where each
    boss phase starts. Click the bar to add one there, drag a mark to move it, click one to edit it below. Phases without
    a mark (started by a signal or as another's next) sit under the bar.
*/
namespace PalaceMod.Builder.Studio.Logic
{
    internal static class PhasePanel
    {
        private static readonly Color[] Colours = [new(0.36f, 0.55f, 0.62f), new(0.66f, 0.45f, 0.24f), new(0.62f, 0.27f, 0.24f), new(0.46f, 0.36f, 0.58f), new(0.38f, 0.54f, 0.36f), new(0.60f, 0.52f, 0.28f)];
        private const float BarTop = 34f, BarH = 34f, MarkW = 58f, MarkH = 30f;

        private static string unit;
        private static int selected;

        private static string Esc(string s) => LogicFields.Esc(s);
        private static string Dim(string s) => LogicFields.Dim(s);

        public static int Selected { get => selected; set { selected = value; EnemyDock.RefreshInspector(); } }

        public static void Build(ModPage page)
        {
            var owner = EnemyMoves.Owner();
            if (owner == null) return;
            if (unit != owner.Id) { unit = owner.Id; selected = 0; }
            page.FieldIndent = Math.Min(page.FieldIndent, 190f);
            var node = owner.Read() ?? new JObject();
            var phases = node["phases"] as JArray ?? [];
            selected = Mathf.Clamp(selected, 0, Math.Max(0, phases.Count - 1));

            page.Toggle("Boss bar", () => HasBar(owner.Read()), on => owner.Edit(on ? "Boss bar" : "No boss bar", n => { if (on) n["bossBar"] = true; else n.Remove("bossBar"); }),
                () => "Its health at the top of the screen while it lives, with a mark for each phase.");
            if (HasBar(node))
                page.TextInput("   Name on it", () => (string)(owner.Read()?["bossBar"] as JObject)?["name"] ?? "", v => owner.Edit("Name the boss bar", n =>
                    n["bossBar"] = string.IsNullOrWhiteSpace(v) ? new JValue(true) : new JObject { ["name"] = v.Trim() }), () => "Empty: the enemy's own name.", 60,
                    () => (string)(owner.Read()?["bossBar"] as JObject)?["name"] is { } name ? Esc(name) : Dim("its own"));

            StudioDock.SmallHeader(page, "Phases");
            Strip(page, owner, phases);
            var loose = Enumerable.Range(0, phases.Count).Where(i => PhaseMath.Below(phases[i] as JObject) == null).ToList();
            if (loose.Count > 0)
                LogicFields.Buttons(page, loose.Select(i => ((i == selected ? "● " : "") + ((string)phases[i]["name"] ?? (string)phases[i]["id"] ?? "?"), (Action)(() => Selected = i), PhaseMath.Describe((JObject)phases[i], phases, StatusPanel.NameOf))).ToArray());
            LogicFields.Buttons(page, ("+ phase without a mark", () => Add(owner, null), "It starts when a signal of its id arrives, or as another phase's next."));
            if (phases.Count == 0) { page.Text(Dim("Click the bar to add a phase where its health drops to that point.")); return; }
            Phase(page, owner, selected, phases);
        }

        private static bool HasBar(JObject node) => node?["bossBar"] is JObject || node?["bossBar"]?.Type == JTokenType.Boolean && (bool)node["bossBar"];

        public static void Add(LogicOwner owner, double? below)
        {
            int at = 0;
            owner.Edit("Add phase", n => at = PhaseMath.Add(n, below));
            RuleEditor.Close();
            Selected = at;
        }

        /// <summary>Moves a phase's mark (null: takes it off the bar).</summary>
        public static void Move(LogicOwner owner, int index, double? below)
        {
            owner.OfPhase(index, null).Edit(below == null ? "Take the mark off" : "Move phase", p =>
            {
                if (below is double b) p["below"] = PhaseMath.Snap(b); else { p.Remove("below"); p.Remove("repeat"); }
            });
            Selected = index;
        }

        // ---- The strip ------------------------------------------------------------------------------------------------

        private static void Strip(ModPage page, LogicOwner owner, JArray phases)
        {
            var area = page.Custom("Phase strip", BarTop + BarH + 26f);
            LayoutRebuilder.ForceRebuildLayoutImmediate(page.Content);
            float width = page.Size.x - MarkW;   // half a mark's room at either end
            float left = MarkW / 2f;

            var bar = ModTile.Create(area, "Phase bar", new Vector2(width, BarH));
            bar.Place(new Vector2(left, -BarTop));
            bar.SetFill(new Color(0.22f, 0.13f, 0.12f));
            ModTooltip.Attach(bar, "Health", () => "Click where a new phase should start.");
            double Under(Vector2 screen) =>
                RectTransformUtility.ScreenPointToLocalPointInRectangle(area, screen, null, out var p) ? PhaseMath.At(p.x - area.rect.xMin - left, width) : 0.5;
            bar.Applied += () => Add(owner, Under(ModTile.MousePosition));

            foreach (var (index, from, to) in PhaseMath.Stretches(phases))
            {
                var c = Colours[index % Colours.Length];
                Box(area, "Stretch " + index, new Vector2(left + (float)to * width + 1f, -BarTop - 5f), new Vector2(Mathf.Max(0f, (float)(from - to) * width - 2f), BarH - 10f), index == selected ? c : new Color(c.r, c.g, c.b, 0.55f));
            }
            foreach (var (text, at) in new[] { ("0", 0f), ("50 %", 0.5f), ("100 %", 1f) }) Caption(area, text, left + at * width, -BarTop - BarH - 2f);

            foreach (var (index, from, _) in PhaseMath.Stretches(phases))
            {
                int i = index;
                var phase = (JObject)phases[i];
                var mark = ModTile.Create(area, "Phase mark " + (string)phase["id"], new Vector2(MarkW, MarkH), null, PhaseMath.Percent(from), 17f);
                mark.Label.alignment = TextAlignmentOptions.Center;
                mark.Place(new Vector2(left + (float)from * width - MarkW / 2f, 0f));
                mark.SetOn(i == selected);
                var stem = Box(area, "Stem", new Vector2(left + (float)from * width - 1.5f, -MarkH), new Vector2(3f, BarTop + BarH - MarkH + 2f), i == selected ? ModStyle.Bright : ModStyle.Gold);
                ModTooltip.Attach(mark, (string)phase["name"] ?? (string)phase["id"], () => PhaseMath.Describe(phase, phases, StatusPanel.NameOf) + "\nClick to edit, drag to move.");
                mark.Draggable = true;
                mark.Applied += () => Selected = i;
                mark.Dragging += screen =>
                {
                    float x = left + (float)Under(screen) * width;
                    mark.SetText(PhaseMath.Percent(Under(screen)));
                    mark.Place(new Vector2(x - MarkW / 2f, 0f));
                    stem.anchoredPosition = new Vector2(x - 1.5f, stem.anchoredPosition.y);
                };
                mark.Dropped += screen => Move(owner, i, Under(screen));
            }
        }

        private static RectTransform Box(Transform parent, string name, Vector2 topLeft, Vector2 size, Color color)
        {
            var o = new GameObject(name, typeof(RectTransform), typeof(Image));
            o.transform.SetParent(parent, false);
            var image = o.GetComponent<Image>();
            image.color = color;
            image.raycastTarget = false;
            var rt = (RectTransform)o.transform;
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = topLeft;
            rt.sizeDelta = size;
            return rt;
        }

        private static void Caption(Transform parent, string text, float x, float y)
        {
            var o = new GameObject("Caption", typeof(RectTransform), typeof(TextMeshProUGUI));
            o.transform.SetParent(parent, false);
            var t = o.GetComponent<TextMeshProUGUI>();
            t.font = ModStyle.BodyFont ?? t.font;
            t.text = text;
            t.fontSize = 16f;
            t.color = ModStyle.Dim;
            t.alignment = TextAlignmentOptions.Top;
            t.raycastTarget = false;
            var rt = t.rectTransform;
            rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0.5f, 1f);
            rt.anchoredPosition = new Vector2(x, y);
            rt.sizeDelta = new Vector2(80f, 22f);
        }

        // ---- The selected phase -----------------------------------------------------------------------------------------

        private static ParamUi N(string name, string label) => new() { Name = name, Label = label, Kind = ParamKind.Number };

        private static void Phase(ModPage page, LogicOwner owner, int index, JArray phases)
        {
            var phase = (JObject)phases[index];
            string title = (string)phase["name"] ?? (string)phase["id"] ?? "?";
            var me = owner.OfPhase(index, $"{owner.Title} · {title}");
            var scope = me.Scope(LogicCatalog.Event("phase"));
            JObject Now() => me.Read() ?? new JObject();
            StudioDock.SmallHeader(page, Esc(title));
            page.Text(Dim(Esc(PhaseMath.Describe(phase, phases, StatusPanel.NameOf))));
            page.TextInput("Name", () => (string)Now()["name"] ?? "", v => me.Edit("Name phase", p => { if (string.IsNullOrWhiteSpace(v)) p.Remove("name"); else p["name"] = v.Trim(); }),
                () => "Shown on the boss bar while it's in this phase (empty: nothing is).", 40, () => (string)Now()["name"] is { } n ? Esc(n) : Dim("none"));
            page.TextInput("Id", () => (string)Now()["id"] ?? "", v =>
            {
                bool ok = false;
                string id = Ids.FromName(v ?? "");
                owner.Edit("Rename phase", n => ok = PhaseMath.Rename(n, index, id));
                if (!ok) Notify.Show($"\"{id}\" can't be this phase's id (it's taken, or \"none\")", NotifyKind.Warning, 3f, "logic");
            }, () => "A signal by this name starts it, and other phases name it as their next.", 40, () => Esc((string)Now()["id"] ?? "?"));
            page.Toggle("Starts at a mark", () => PhaseMath.Below(Now()) != null, on => Move(owner, index, on ? 0.5 : null), () => "Off: only by a signal of its id, or as another phase's next.");
            if (PhaseMath.Below(phase) != null)
            {
                page.Number("   Below (% health)", () => (float)Math.Round((PhaseMath.Below(Now()) ?? 0.5) * 100), v => Move(owner, index, v / 100.0), 1f, 100f, 1f, v => v >= 100f ? "from the start" : v.ToString("0") + " %",
                    () => "It starts when its health drops below this. 100: as soon as it appears.");
                page.Toggle("   Every time", () => Now()["repeat"]?.Type == JTokenType.Boolean && (bool)Now()["repeat"], on => me.Edit("Set repeat", p => { if (on) p["repeat"] = true; else p.Remove("repeat"); }),
                    () => "Off: once in its life. On: again each time it's healed above the mark and hurt below it.");
            }

            StudioDock.SmallHeader(page, "Ends");
            void Until(string field, JToken v, string label) => me.Edit(label, p =>
            {
                if (p["until"] is not JObject u) p["until"] = u = new JObject();
                if (v == null) u.Remove(field); else u[field] = v;
                if (u.Count == 0) { p.Remove("until"); p.Remove("next"); }
            }, "until:" + field);
            LogicFields.NumberField(page, "After (s)", N("seconds", "Seconds"), () => Now()["until"]?["seconds"], (v, l) => Until("seconds", v, l), scope, "Seconds it lasts. With several ends, the first one counts; with none it lasts until another phase starts.");
            page.Number("At (% health)", () => (float)Math.Round(((double?)Now()["until"]?["hp"] ?? 0) * 100), v => Until("hp", v < 1f ? null : new JValue(PhaseMath.Snap(v / 100.0)), "Set end"), 0f, 100f, 1f, v => v < 1f ? Dim("—") : v.ToString("0") + " %",
                () => "When its health gets here: falls to it, or is healed up to it if it was lower when the phase began. 0: not by health.", () => Until("hp", null, "Set end"));
            LogicFields.ExprField(page, "On signal", new ParamUi { Name = "signal", Label = "Signal", Kind = ParamKind.Text }, () => Now()["until"]?["signal"], (v, l) => Until("signal", v, l), null, "When it gets this signal.");
            if (phase["until"] != null)
            {
                var others = phases.OfType<JObject>().Where((_, i) => i != index).Select(p => (string)p["id"]).Where(id => id != null).ToList();
                page.Choice("Then", others.Select(id => Esc(id)).Prepend("Its normal self").ToList(), () => others.IndexOf((string)Now()["next"]) + 1,
                    i => me.Edit("Set next phase", p => { if (i == 0) p.Remove("next"); else p["next"] = others[i - 1]; }), tooltip: () => "What follows when it ends.");
            }

            StudioDock.SmallHeader(page, "While it lasts it has");
            var statuses = phase["statuses"] as JArray ?? [];
            if (statuses.Count == 0) page.Text(Dim("No statuses."));
            for (int i = 0; i < statuses.Count; i++)
            {
                int s = i;
                string id = (string)statuses[i];
                StudioDock.DetailRow(page, Esc(StatusPanel.NameOf(id)), Esc(StatusPanel.Describe(LogicDoc.StatusNode(LogicOwner.DraftPack, id))), false, null, () => LogicStudio.FocusOn(LogicOwner.Status(id)), () => "Click to edit the status itself.");
                LogicFields.Action(page, Dim("   Remove"), () => me.Edit("Remove status", p => { ((JArray)p["statuses"]).RemoveAt(s); if (LogicDoc.IsEmpty(p["statuses"])) p.Remove("statuses"); }));
            }
            LogicFields.Buttons(page, ("+ status", () => LogicStudio.OpenSide("Status…", p => StatusPanel.Picker(p, id => me.Edit("Add status", x =>
            {
                if (x["statuses"] is not JArray a) x["statuses"] = a = new JArray();
                if (a.All(t => (string)t != id)) a.Add(id);
            }))), "Armour, speed, size, invulnerable… for as long as the phase lasts."));
            EnemyMoves.Attacks(page, me);
            EnemyMoves.Movement(page, me);
            StudioDock.SmallHeader(page, "Look");
            void Look(string field, JToken v, string label) => me.Edit(label, p =>
            {
                if (p["visual"] is not JObject vis) p["visual"] = vis = new JObject();
                if (v == null) vis.Remove(field); else vis[field] = v;
                if (vis.Count == 0) p.Remove("visual");
            });
            LogicFields.ExprField(page, "Tint", new ParamUi { Name = "tint", Label = "Tint", Kind = ParamKind.Text }, () => Now()["visual"]?["tint"], (v, l) => Look("tint", v, l), null, "A colour over it, #rrggbb.");
            LogicFields.ExprField(page, "Effect", new ParamUi { Name = "fx", Label = "Effect", Kind = ParamKind.Text }, () => Now()["visual"]?["fx"], (v, l) => Look("fx", v, l), null, "An effect shown on it (fire_small, ward…).");

            StudioDock.SmallHeader(page, "Does");
            for (int i = 0; i < LogicOwner.PhaseLists.Length; i++)
            {
                int list = i;
                var actions = phase[LogicOwner.PhaseLists[i]] as JArray ?? [];
                string what = actions.Count == 0 ? "nothing yet" : string.Join(", ", actions.OfType<JObject>().Select(a => RuleText.Action(a, LogicCatalog.Event("phase"))));
                StudioDock.DetailRow(page, i == 0 ? "When it starts" : "When it ends", Esc(what), RuleEditor.IsOpen && me.Equals(RuleEditor.Owner) && RuleEditor.Rule == i, null, () => LogicStudio.OpenRule(me, list), () => what + "\nClick to edit.");
            }
            LogicFields.Buttons(page, ("Delete phase", () => { RuleEditor.Close(); owner.Edit("Delete phase", n => PhaseMath.Remove(n, index)); Selected = Math.Max(0, index - 1); }, null));
        }

        // ---- Dev --------------------------------------------------------------------------------------------------------

        /// <summary>`builder-logic phase …`: what the strip's mouse does.</summary>
        public static string Dev(string[] a)
        {
            var owner = EnemyMoves.Owner() ?? throw new InvalidOperationException("the Enemy Studio isn't open");
            static double F(string s) => double.Parse(s, System.Globalization.CultureInfo.InvariantCulture);
            switch (a.FirstOrDefault())
            {
                case "add": Add(owner, a.Length > 1 ? F(a[1]) : null); break;
                case "move": Move(owner, selected, F(a[1])); break;
                case "select": Selected = int.Parse(a[1]); break;
                case "do" or "exit": LogicStudio.OpenRule(owner.OfPhase(selected, owner.Title + " · phase"), a[0] == "do" ? 0 : 1); break;
                case null: break;
                default: throw new ArgumentException("phase [add [below] | move <below> | select <index> | do | exit]");
            }
            EnemyDock.PanelTab = "phases";
            EnemyDock.RefreshInspector();
            return $"phase {selected}: " + (owner.Read()?["phases"] as JArray)?.ToString(Newtonsoft.Json.Formatting.None);
        }
    }
}
