using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace PalaceMod
{
    /// <summary>One group of native enemy buttons per entrance, just outside the map on its nearest side.
    /// Hovering a button replaces the map with the game's stats tooltip, so only the pins and lines belong to
    /// the map. The buttons stay put and the map itself stays clear for teleporting.</summary>
    internal sealed class SpawnMarkers
    {
        private static readonly Color Ink = Color.Lerp(ModStyle.KindColor(NotifyKind.Error), ModStyle.Bright, 0.25f);
        private const float SideGap = 32f, GroupGap = 16f, EdgeGap = 42f, IconOffset = 18f;

        private sealed class Entrance
        {
            public Vector2 Pin;
            public RectTransform Row, Stem;
            public List<List<ThronefallUIElement>> Lines;
        }

        private readonly RectTransform panel, layer;
        private readonly List<Entrance> left = [], right = [];
        private readonly float width;
        private float lastTop = float.NaN;

        public SpawnMarkers(RectTransform map, RectTransform panel, float leftEdge)
        {
            this.panel = panel;
            panel.anchorMin = panel.anchorMax = new Vector2(0.5f, 1f);
            panel.sizeDelta = map.rect.size;
            panel.position = map.TransformPoint(map.rect.center);
            width = panel.anchoredPosition.x - panel.rect.width / 2f - SideGap - leftEdge;

            layer = (RectTransform)new GameObject("PalaceMod Spawn Markers", typeof(RectTransform)).transform;
            layer.SetParent(map, false);
            layer.SetAsFirstSibling();
            layer.anchorMin = Vector2.zero;
            layer.anchorMax = Vector2.one;
            layer.offsetMin = layer.offsetMax = Vector2.zero;
        }

        public void Destroy()
        {
            if (layer == null) return;
            layer.gameObject.SetActive(false);
            Object.Destroy(layer.gameObject);
        }

        public Vector2 Pin(Vector3 world)
        {
            var point = Vector2.Scale(PauseMinimap.ToTexture(world) - Vector2.one * 0.5f, panel.rect.size);
            var limit = panel.rect.size / 2f - Vector2.one * 7f;
            return Vector2.Max(-limit, Vector2.Min(point, limit));
        }

        public void Add(Vector2 pin, RectTransform row, float rowWidth, List<List<ThronefallUIElement>> lines)
        {
            row.anchorMin = row.anchorMax = Vector2.one * 0.5f;
            row.pivot = new Vector2(pin.x < 0 ? 1f : 0f, 0.5f);
            row.sizeDelta = new Vector2(rowWidth, 0f);
            LayoutRebuilder.ForceRebuildLayoutImmediate(row);
            row.sizeDelta = new Vector2(rowWidth, LayoutUtility.GetPreferredHeight(row));
            LayoutRebuilder.ForceRebuildLayoutImmediate(row);

            var stem = ModStyle.AddRule(layer, 1f, 1.75f);
            stem.SetAsFirstSibling();
            stem.GetComponent<Image>().color = Ink;
            ModStyle.AddEmblem(layer, 13f, Ink).anchoredPosition = pin;
            var side = pin.x < 0 ? left : right;
            side.Add(new Entrance { Pin = pin, Row = row, Stem = stem, Lines = lines });
        }

        // The score breakdown sizes itself after the preview is built. Keep the icons below it, including
        // when a tooltip temporarily fades it out, so they don't move out from under the pointer.
        public bool Layout()
        {
            float top = panel.rect.yMax + EdgeGap;
            var score = Feature<PauseMenuScoreManager>.Instance?.VisiblePanel;
            if (score != null)
            {
                var corner = panel.InverseTransformPoint(score.TransformPoint(score.rect.min));
                if (corner.x < panel.rect.xMax + SideGap + width + 20f) top = Mathf.Min(top, corner.y - 20f);
            }
            if (Mathf.Approximately(lastTop, top)) return false;
            lastTop = top;
            Arrange(left, -1, panel.rect.yMax + EdgeGap);
            Arrange(right, 1, top);
            return true;
        }

        private void Arrange(List<Entrance> side, int direction, float top)
        {
            if (side.Count == 0) return;
            side.Sort((a, b) => b.Pin.y.CompareTo(a.Pin.y));
            float bottom = panel.rect.yMin - EdgeGap;
            float height = side.Sum(e => e.Row.rect.height) + GroupGap * (side.Count - 1);
            float scale = Mathf.Clamp01(Mathf.Min((top - bottom) / height, width / side.Max(e => e.Row.rect.width)));
            float x = direction * (panel.rect.xMax + SideGap);
            float stemX = x - direction * 16f;

            // Follow the pin heights in order. Reserve enough room below for all the groups still to come.
            float ceiling = top;
            for (int i = 0; i < side.Count; i++)
            {
                // When the score panel pushes rows below their pins, a nearer pin can lie across the line
                // to the highest one. Take the steepest upward line first, allowing space for the gem.
                float aim = ceiling - (side[i].Row.rect.height / 2f + IconOffset) * scale - 10f;
                if (side[i].Pin.y > aim)
                {
                    float Slope(Vector2 pin) => (pin.y - aim) / Mathf.Abs(stemX - pin.x);
                    int best = i;
                    for (int j = i + 1; j < side.Count; j++)
                        if (Slope(side[j].Pin) > Slope(side[best].Pin)) best = j;
                    if (best != i)
                    {
                        var next = side[best];
                        side.RemoveAt(best);
                        side.Insert(i, next);
                    }
                }
                var group = side[i];
                float half = group.Row.rect.height * scale / 2f;
                float y = Mathf.Clamp(group.Pin.y + IconOffset * scale, bottom + height * scale - half, ceiling - half);
                group.Row.localScale = new Vector3(scale, scale, 1f);
                group.Row.anchoredPosition = new Vector2(x, y);
                height -= group.Row.rect.height + GroupGap;
                ceiling = y - half - GroupGap * scale;

                var end = new Vector2(stemX, y - IconOffset * scale);
                var d = end - group.Pin;
                group.Stem.sizeDelta = new Vector2(d.magnitude, group.Stem.sizeDelta.y);
                group.Stem.anchoredPosition = (end + group.Pin) / 2f;
                group.Stem.localRotation = Quaternion.Euler(0, 0, Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg);
            }
        }

        public void Link(ThronefallUIElement nativeTop, ThronefallUIElement nativeBottom, ThronefallUIElement night,
            ThronefallUIElement rightExit, ThronefallUIElement downExit)
        {
            var buttons = left.Concat(right).SelectMany(e => e.Lines).SelectMany(line => line).ToList();
            ModNav.Spatial(buttons, b => panel.InverseTransformPoint(b.transform.position),
                [nativeTop ?? night, rightExit, night, downExit]);
            var first = left.Count != 0 ? left : right;
            if (nativeTop != null) nativeTop.rightNav = first[0].Lines[0][0];
            if (nativeBottom != null && nativeBottom != nativeTop) nativeBottom.rightNav = first[^1].Lines[^1][0];
        }
    }
}
