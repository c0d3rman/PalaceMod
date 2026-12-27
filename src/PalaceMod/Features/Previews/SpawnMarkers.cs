using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace PalaceMod
{
    /// <summary>Letters beside the selected night's entrances. The pin stays on the spawn line even when two
    /// entrances need their letters on different sides. The whole layer sits behind the teleport cursor.</summary>
    internal sealed class SpawnMarkers
    {
        private static readonly Color Ink = Color.Lerp(ModStyle.KindColor(NotifyKind.Error), ModStyle.Bright, 0.25f);
        private const float Diameter = 32f;
        private readonly RectTransform layer;
        private readonly MPUIKIT.MPImage template;
        private readonly List<(string Key, Vector2 Pin)> pins = [];
        private static readonly int[] Angles = [0, 45, -45, 90, -90, 135, -135, 180];

        public static SpawnMarkers Create(RectTransform map)
        {
            var source = GameWidgets.PauseTooltip?.selectionTitle?.GetComponentInParent<MPUIKIT.MPImage>(true);
            return source != null && map.rect.width > Diameter && map.rect.height > Diameter ? new SpawnMarkers(map, source) : null;
        }

        private SpawnMarkers(RectTransform map, MPUIKIT.MPImage source)
        {
            template = source;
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

        public string AddGroup(int index, string label, List<Transform> lines)
        {
            string key = index < 26 ? ((char)('A' + index)).ToString() : (index + 1).ToString();
            foreach (var world in lines.Select(SpawnLocations.MarkerPosition).Distinct())
            {
                var uv = PauseMinimap.ToTexture(world);
                var point = Vector2.Scale(uv - Vector2.one * 0.5f, layer.rect.size);
                // Some flying enemies start outside the terrain shown on the map.
                pins.Add((key, Inset(point, 7f)));
            }
            return $"<color=#{ModStyle.Hex(Ink)}>{key}</color>  {label}";
        }

        // Lay out the letters once all the pins are known, so a letter doesn't hide a neighbouring entrance.
        public void Draw()
        {
            var occupied = new List<Vector2>();
            foreach (var (key, pin) in pins)
            {
                var center = LabelPosition(pin, occupied);
                occupied.Add(center);

                var stem = ModStyle.AddRule(layer, Vector2.Distance(pin, center), 2f);
                stem.SetAsFirstSibling();
                stem.GetComponent<Image>().color = Ink;
                stem.anchoredPosition = (pin + center) / 2f;
                stem.localRotation = Quaternion.Euler(0, 0, Mathf.Atan2(center.y - pin.y, center.x - pin.x) * Mathf.Rad2Deg);
                ModStyle.AddEmblem(layer, 12f, Ink).anchoredPosition = pin;
                Badge(key, center);
            }
        }

        private Vector2 Inset(Vector2 point, float margin)
        {
            var limit = layer.rect.size / 2f - Vector2.one * margin;
            return Vector2.Max(-limit, Vector2.Min(point, limit));
        }

        // Prefer the side away from the centre of the map. At the edge or next to another label, try either side in turn.
        private Vector2 LabelPosition(Vector2 pin, List<Vector2> occupied)
        {
            float angle = Mathf.Atan2(pin.y, pin.x);
            for (int ring = 1; ring <= 2; ring++)
                foreach (int offset in Angles)
                {
                    float a = angle + offset * Mathf.Deg2Rad;
                    var p = Inset(pin + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * (ring * Diameter), Diameter / 2f + 1);
                    if (pins.All(other => Vector2.Distance(p, other.Pin) >= 24f) &&
                        occupied.All(q => Vector2.Distance(p, q) >= Diameter + 2)) return p;
                }
            return Inset(pin, Diameter / 2f);
        }

        private void Badge(string key, Vector2 center)
        {
            var obj = GameWidgets.Clone(template, layer, $"Spawn {key}", keepChildren: false);
            foreach (var c in obj.GetComponents<Component>())
                if (c is LayoutGroup or ContentSizeFitter or LayoutElement) Object.DestroyImmediate(c);
            var rect = (RectTransform)obj.transform;
            rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.one * 0.5f;
            rect.localScale = Vector3.one;
            rect.sizeDelta = Vector2.one * Diameter;
            rect.anchoredPosition = center;
            var badge = obj.GetComponent<MPUIKIT.MPImage>();
            badge.raycastTarget = false;
            badge.color = ModStyle.Panel;
            badge.OutlineColor = Ink;
            badge.OutlineWidth = 2f;
            var shape = badge.Rectangle;
            shape.CornerRadius = Vector4.one * (Diameter / 2f);
            badge.Rectangle = shape;

            var label = GameWidgets.Text(rect, "Letter", key, ModStyle.BoldFont, 25f, ModStyle.Bright, TextAlignmentOptions.Midline);
            label.margin = Vector4.zero;
            label.textWrappingMode = TextWrappingModes.NoWrap;
            label.rectTransform.anchorMin = Vector2.zero;
            label.rectTransform.anchorMax = Vector2.one;
            label.rectTransform.offsetMin = label.rectTransform.offsetMax = Vector2.zero;
            obj.SetActive(true);
        }
    }
}
