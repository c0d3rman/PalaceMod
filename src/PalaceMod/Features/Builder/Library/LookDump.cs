using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace PalaceMod.Builder.Library
{
    /// <summary>Dev: what makes the loaded map look as it does, as JSON: its lights, ambient light, fog, post-processing,
    /// and every material with how much ground it covers and which ColorAndLightManager field (if any) recolours it.</summary>
    internal static class LookDump
    {
        public static JObject Describe()
        {
            var scene = EnemySpawner.instance.gameObject.scene;
            var m = ColorAndLightManager.Instance;
            var managed = new Dictionary<Material, string>();
            foreach (var f in AccessTools.GetDeclaredFields(typeof(ColorAndLightManager)))
                if (f.FieldType == typeof(Material) && !f.IsStatic && f.GetValue(m) is Material mat && mat != null) managed[mat] = managed.TryGetValue(mat, out var o) ? o + "," + f.Name : f.Name;
            var use = new Dictionary<Material, (float Area, int Count, HashSet<string> Names)>();
            foreach (var r in UnityEngine.Object.FindObjectsOfType<Renderer>())
            {
                if (!r.enabled || r is ParticleSystemRenderer) continue;
                foreach (var mat in r.sharedMaterials)
                {
                    if (mat == null) continue;
                    if (!use.TryGetValue(mat, out var u)) u = (0f, 0, []);
                    if (u.Names.Count < 5) u.Names.Add(r.name + "/" + LayerMask.LayerToName(r.gameObject.layer));
                    use[mat] = (u.Area + r.bounds.size.x * r.bounds.size.z, u.Count + 1, u.Names);
                }
            }
            string C(Color c) => ColorUtility.ToHtmlStringRGBA(c) + (c.maxColorComponent > 1f ? $" hdr {c.r:0.##},{c.g:0.##},{c.b:0.##}" : "");
            return new JObject
            {
                ["scene"] = scene.name, ["scheme"] = m.CurrentColorScheme.name, ["time"] = DayNightCycle.Instance.CurrentTimestate.ToString(),
                ["ambient"] = new JObject { ["mode"] = RenderSettings.ambientMode.ToString(), ["light"] = C(RenderSettings.ambientLight), ["sky"] = C(RenderSettings.ambientSkyColor), ["equator"] = C(RenderSettings.ambientEquatorColor), ["ground"] = C(RenderSettings.ambientGroundColor), ["intensity"] = RenderSettings.ambientIntensity, ["reflections"] = RenderSettings.reflectionIntensity },
                ["fog"] = new JObject { ["on"] = RenderSettings.fog, ["mode"] = RenderSettings.fogMode.ToString(), ["color"] = C(RenderSettings.fogColor), ["density"] = RenderSettings.fogDensity, ["start"] = RenderSettings.fogStartDistance, ["end"] = RenderSettings.fogEndDistance },
                ["camera"] = Camera.main != null ? C(Camera.main.backgroundColor) + " " + Camera.main.clearFlags : null,
                ["lights"] = new JArray(UnityEngine.Object.FindObjectsOfType<Light>().Where(l => l.enabled).OrderBy(l => l.type == LightType.Directional ? 0 : 1).Select(l =>
                    $"{l.name} {l.type} {C(l.color)} x{l.intensity:0.##} rot {l.transform.eulerAngles} range {l.range:0.#} shadows {l.shadows} {l.shadowStrength:0.##}{(l == m.Sunlight ? " SUN" : "")}")),
                ["volumes"] = new JArray(Volumes()),
                ["materials"] = new JArray(use.OrderByDescending(u => u.Value.Area).Take(60).Select(u => new JObject
                {
                    ["name"] = u.Key.name, ["field"] = managed.TryGetValue(u.Key, out var f) ? f : null, ["area"] = Mathf.Round(u.Value.Area), ["count"] = u.Value.Count, ["on"] = string.Join(" | ", u.Value.Names),
                    ["shader"] = u.Key.shader.name,
                    ["colors"] = string.Join(" ", new[] { "_BaseColor", "_ColorDim", "_ColorDimExtra", "_UnityShadowColor", "_OutlineColor", "_Color" }.Where(u.Key.HasProperty).Select(p => p + "=" + C(u.Key.GetColor(p)))),
                    ["light"] = u.Key.HasProperty("_LightContribution") ? u.Key.GetFloat("_LightContribution") : null,
                    ["all"] = All(u.Key),
                    ["texture"] = u.Key.HasProperty("_BaseMap") && u.Key.GetTexture("_BaseMap") is { } t ? t.name : null,
                })),
            };
        }

        /// <summary>Every number, colour and keyword of a material, to tell whether two dumps match.</summary>
        private static string All(Material m)
        {
            var parts = new List<string> { string.Join(",", m.shaderKeywords.OrderBy(k => k, StringComparer.Ordinal)) };
            for (int i = 0; i < m.shader.GetPropertyCount(); i++)
            {
                string name = m.shader.GetPropertyName(i);
                switch (m.shader.GetPropertyType(i))
                {
                    case UnityEngine.Rendering.ShaderPropertyType.Float or UnityEngine.Rendering.ShaderPropertyType.Range: parts.Add($"{name}={m.GetFloat(name):0.####}"); break;
                    case UnityEngine.Rendering.ShaderPropertyType.Color: parts.Add($"{name}={ColorUtility.ToHtmlStringRGBA(m.GetColor(name))}"); break;
                }
            }
            return string.Join(" ", parts);
        }

        /// <summary>The post-processing volumes, read by name (the mod isn't built against the render pipeline).</summary>
        private static IEnumerable<string> Volumes()
        {
            var type = AccessTools.TypeByName("UnityEngine.Rendering.Volume");
            if (type == null) yield break;
            foreach (var v in UnityEngine.Object.FindObjectsOfType(type).Cast<Behaviour>())
            {
                object G(object o, string name) => o == null ? null : (AccessTools.Property(o.GetType(), name)?.GetValue(o) ?? AccessTools.Field(o.GetType(), name)?.GetValue(o));
                var profile = AccessTools.Field(type, "sharedProfile")?.GetValue(v);
                var parts = new List<string>();
                foreach (var c in G(profile, "components") as System.Collections.IEnumerable ?? Array.Empty<object>())
                {
                    var set = c.GetType().GetFields().Select(f => (f.Name, P: f.GetValue(c))).Where(x => x.P != null && G(x.P, "overrideState") is true).Select(x => $"{x.Name}={G(x.P, "value")}");
                    parts.Add($"{c.GetType().Name}{(G(c, "active") is false ? " (off)" : "")} {string.Join(", ", set)}");
                }
                yield return $"{v.name} [{v.gameObject.scene.name}] on={v.enabled} global={G(v, "isGlobal")} weight={G(v, "weight")} priority={G(v, "priority")} {(profile as UnityEngine.Object)?.name}: {string.Join("; ", parts)}";
            }
        }
    }
}
