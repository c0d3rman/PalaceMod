using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

/*
    Boss bars (a unit's `bossBar`): name and health at the top centre of the screen, with a mark where each phase starts
    (`below`; one that was used is dim) and the name of the phase it's in. One under the other for several bosses, in the
    order they appeared; past three the last says how many more there are. The mod's messages move under them. Hidden
    while a menu is open, like the level's HUD lines, whose panel it shares.
*/
namespace PalaceMod.Builder.Logic.Bodies.Phases
{
    internal static class BossBars
    {
        private const int Most = 3;
        private const float Top = 20f, Gap = 6f, Width = 560f, PadX = 20f, BarHeight = 12f, BarBottom = 12f;
        private static readonly Color Health = new(0.72f, 0.25f, 0.20f), Lost = new(0.86f, 0.62f, 0.42f, 0.8f), Track = new(0f, 0f, 0f, 0.55f);

        private sealed class Bar
        {
            public LogicEntity E;
            public string Name, Shown;
            public float Trail = 1f, Height;
            public GameObject Panel;
            public RectTransform Fill, Loss;
            public readonly List<(Phase phase, Image image)> Marks = [];
        }

        private static readonly List<Bar> bars = [];
        private static float nextScan;
        private static int more;

        public static void Tick()
        {
            var world = LogicWorld.Current;
            if (!WorldSession.Active || world == null || !WorldCommon.InMatch) { if (bars.Count > 0) Clear(); return; }
            if (Time.unscaledTime >= nextScan) { nextScan = Time.unscaledTime + 0.25f; Scan(world); }
            if (bars.Count == 0) return;
            bool show = UIFrameManager.instance == null || UIFrameManager.instance.ActiveFrame == null;
            WorldOverlay.Sync();
            float y = Top;
            foreach (var b in bars)
            {
                if (b.Panel == null && !Build(b)) return;
                b.Panel.SetActive(show && b.E.Alive);
                if (!b.Panel.activeSelf) continue;
                Refresh(b, b == bars[bars.Count - 1] ? more : 0);
                ((RectTransform)b.Panel.transform).anchoredPosition = new Vector2(0f, -y);
                y += b.Height + Gap;
            }
            NotificationManager.Above = y > Top ? y - Top : 0f;
        }

        private static void Scan(LogicWorld world)
        {
            var bosses = world.Entities.Where(e => e.Alive && e.Enabled && Wanted(e)).OrderBy(e => e.SpawnTime).ToList();
            more = Mathf.Max(0, bosses.Count - Most);
            if (bosses.Count > Most) bosses.RemoveRange(Most, bosses.Count - Most);
            foreach (var b in bars.Where(b => !bosses.Contains(b.E)).ToList()) { Drop(b); bars.Remove(b); }
            foreach (var e in bosses)
                if (bars.All(b => b.E != e)) bars.Add(new Bar { E = e, Name = NameOf(e), Trail = Share(e) });
            if (bars.Count == 0) NotificationManager.Above = 0f;
        }

        private static bool Wanted(LogicEntity e) => e.Def?["bossBar"] is { } b && (b is JObject || b.Type == JTokenType.Boolean && (bool)b);

        private static string NameOf(LogicEntity e) => (string)(e.Def["bossBar"] as JObject)?["name"] ?? (string)e.Def["name"] ?? e.Name ?? e.Template;

        private static float Share(LogicEntity e) => e.Body is { MaxHp: > 0 } b ? Mathf.Clamp01(b.Hp / b.MaxHp) : 0f;

        private static bool Build(Bar b)
        {
            var panel = LevelHud.NewPanel("PalaceMod boss bar", b.Name);
            if (panel == null) return false;
            b.Panel = panel;
            var rt = (RectTransform)panel.transform;
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 1f);
            b.Height = rt.sizeDelta.y + BarHeight + BarBottom - 4f;
            rt.sizeDelta = new Vector2(Width, b.Height);
            var track = Box(rt, "Track", Track);
            track.anchorMin = Vector2.zero; track.anchorMax = new Vector2(1f, 0f); track.pivot = new Vector2(0.5f, 0f);
            track.offsetMin = new Vector2(PadX, BarBottom); track.offsetMax = new Vector2(-PadX, BarBottom + BarHeight);
            b.Loss = Box(track, "Lost", Lost);
            b.Fill = Box(track, "Health", Health);
            foreach (var p in b.E.Phases?.All ?? [])
            {
                if (p.Below is not double at || at <= 0 || at >= 1) continue;
                var m = Box(track, "Mark " + p.Id, ModStyle.Bright);
                m.anchorMin = new Vector2((float)at, 0f); m.anchorMax = new Vector2((float)at, 1f);
                m.offsetMin = new Vector2(-1.5f, -4f); m.offsetMax = new Vector2(1.5f, 4f);
                b.Marks.Add((p, m.GetComponent<Image>()));
            }
            b.Shown = null;
            return true;
        }

        private static RectTransform Box(Transform parent, string name, Color color)
        {
            var o = new GameObject(name, typeof(RectTransform), typeof(Image));
            o.transform.SetParent(parent, false);
            var image = o.GetComponent<Image>();
            image.color = color;
            image.raycastTarget = false;
            var rt = (RectTransform)o.transform;
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
            rt.offsetMin = rt.offsetMax = Vector2.zero;
            return rt;
        }

        private static void Refresh(Bar b, int others)
        {
            float hp = Share(b.E);
            // What a hit took shows for a moment before it goes.
            b.Trail = hp >= b.Trail ? hp : Mathf.MoveTowards(b.Trail, hp, Mathf.Max(0.12f, (b.Trail - hp) * 2f) * Time.deltaTime);
            b.Fill.anchorMax = new Vector2(hp, 1f);
            b.Loss.anchorMax = new Vector2(b.Trail, 1f);
            var run = b.E.Phases;
            foreach (var (p, image) in b.Marks) image.color = run.Passed.Contains(p.Id) ? new Color(ModStyle.Dim.r, ModStyle.Dim.g, ModStyle.Dim.b, 0.8f) : ModStyle.Bright;
            string phase = (string)run?.Now?.Def["name"];
            string text = b.Name + (string.IsNullOrEmpty(phase) ? "" : $"  <color=#{ColorUtility.ToHtmlStringRGB(ModStyle.Bright)}>{phase}</color>") + (others > 0 ? $"  <color=#{ColorUtility.ToHtmlStringRGB(ModStyle.Dim)}>+{others} more</color>" : "");
            if (text == b.Shown) return;
            b.Shown = text;
            var label = b.Panel.GetComponentInChildren<TextMeshProUGUI>(true);
            label.text = text;
            label.alignment = TextAlignmentOptions.Top;
            label.enableWordWrapping = false;
            label.overflowMode = TextOverflowModes.Ellipsis;
            var rt = label.rectTransform;
            rt.anchoredPosition = new Vector2(PadX, rt.anchoredPosition.y);
            rt.sizeDelta = new Vector2(Width - 2f * PadX, rt.sizeDelta.y);
        }

        private static void Drop(Bar b) { if (b.Panel != null) Object.Destroy(b.Panel); }

        public static void Clear()
        {
            foreach (var b in bars) Drop(b);
            bars.Clear();
            more = 0;
            nextScan = 0f;
            NotificationManager.Above = 0f;
        }

        public static string Status() => bars.Count == 0 ? "no boss bar" : string.Join("\n", bars.Select(b =>
            $"{b.E.Id}: \"{b.Shown}\" {Share(b.E):0.##} marks=[{string.Join(", ", b.Marks.Select(m => $"{m.phase.Below:0.##}{(b.E.Phases.Passed.Contains(m.phase.Id) ? " used" : "")}"))}] {(b.Panel != null && b.Panel.activeSelf ? "shown" : "hidden")}")) + (more > 0 ? $"\n+{more} more" : "");
    }
}
