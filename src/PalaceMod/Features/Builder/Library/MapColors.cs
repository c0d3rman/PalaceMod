using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using PalaceMod.Builder.Level;
using UnityEngine;

/*
    Other maps' colour schemes, for a level ("colors" on the level: the whole map recoloured, like the game's Eternal
    Trials schemes) or one prop ("colors" on a prop: it keeps the colours of the map it comes from).

    Every map recolours the same shared FlatKit materials in ColorAndLightManager.ApplyColorScheme from its Colorscheme
    asset, so a library prop drawn with the host's material takes the host's colours. A map's Colorscheme is read from
    the player's install (catalog "colorschemes", AssetFileReader.ReadColorscheme) into a new Colorscheme, cached for the
    game session, shading overrides included. A prop with its own colours gets clones of its materials coloured from that scheme the same way
    ApplyColorScheme does it; their outlines follow the host's sunlight through the day like the originals. A level's
    scheme goes through the game's own EasySwitchEntireColorSchemeTo (or is in place before ColorAndLightManager.Start).

    A DLC's maps draw their landscape with materials of their own, so their schemes also carry a look (MapLook): those
    materials, read from the player's files, by role. Their colours replace the scheme's environment colours (which the
    minimap and splashes read too), and the shared materials take their shading as well, put back on after every change
    the game makes to them (WearLook) and undone when the level is left or changes scheme.
*/
namespace PalaceMod.Builder.Library
{
    internal static class MapColors
    {
        private static PalaceMod.Log Log => PalaceMod.Log.For<BuilderManager>();

        private static readonly Dictionary<string, Colorscheme> schemes = new(StringComparer.Ordinal);
        private static readonly HashSet<string> failed = new(StringComparer.Ordinal);

        /// <summary>A main map's colour scheme (scene or display name), read from the install once; null if it can't
        /// be read (logged once).</summary>
        public static Colorscheme Scheme(string map)
        {
            var cat = SceneryLibrary.Catalog;
            string key = cat.SchemeMap(map);
            if (key == null || failed.Contains(key) || !GameContent.HasMap(key)) return null;
            if (schemes.TryGetValue(key, out var s) && s != null) return s;
            var r = cat.Colorschemes[key];
            try
            {
                using var file = new AssetFileReader(Path.Combine(SceneryLibrary.DataFolder, r.File));
                if (file.UnityVersion != cat.Unity) throw new InvalidDataException($"{r.File} is from Unity {file.UnityVersion}; the catalog is for {cat.Unity}");
                var raw = file.ReadColorscheme(r.PathId, r.Name);
                s = ScriptableObject.CreateInstance<Colorscheme>();
                s.name = "PalaceMod " + r.Name;
                s.hideFlags = HideFlags.DontUnloadUnusedAsset;
                foreach (var kv in raw.Colors)
                {
                    var f = typeof(Colorscheme).GetField(kv.Key, BindingFlags.Instance | BindingFlags.Public);
                    if (f == null || f.FieldType != typeof(Color) || f.IsInitOnly) continue;
                    f.SetValue(s, new Color(kv.Value[0], kv.Value[1], kv.Value[2], kv.Value[3]));
                }
                foreach (var kv in raw.Switches) typeof(Colorscheme).GetField(kv.Key)?.SetValue(s, kv.Value);
                foreach (var kv in raw.Overrides)
                {
                    // The building block is fields of the scheme itself; the others are a struct each.
                    var field = typeof(Colorscheme).GetField(kv.Key);
                    object block = field != null ? field.GetValue(s) : s;
                    foreach (var (name, values) in kv.Value)
                        if (block.GetType().GetField(name) is { } f) f.SetValue(block, ValueOf(f.FieldType, values));
                    field?.SetValue(s, block);
                }
                if (r.Look != null)
                {
                    var look = new Dictionary<string, Material>(StringComparer.Ordinal);
                    foreach (var (role, at) in r.Look)
                        if (FileMaterials.Get(at) is { } m && m != null) look[role] = m;
                    foreach (var (role, light, mid) in Environment)
                        if (look.TryGetValue(role, out var m))
                        {
                            typeof(Colorscheme).GetField(light).SetValue(s, m.GetColor("_BaseColor"));
                            if (mid != null) typeof(Colorscheme).GetField(mid).SetValue(s, m.GetColor("_ColorDim"));
                        }
                    looks[s] = look;
                }
                schemes[key] = s;
                return s;
            }
            catch (Exception e)
            {
                failed.Add(key);
                Log.Warn($"Can't read {key}'s colour scheme ({r.File}:{r.PathId}): {e.Message}");
                return null;
            }
        }

        /// <summary>The scheme colours each role of a look stands for (light, mid).</summary>
        private static readonly (string Role, string Light, string Mid)[] Environment =
        [
            (MapLook.Ground, nameof(Colorscheme.groundColor), null), (MapLook.Ground, nameof(Colorscheme.groundColorHigh), null),
            (MapLook.Low, nameof(Colorscheme.groundColorLow), null), (MapLook.Earth, nameof(Colorscheme.earthLightColor), nameof(Colorscheme.earthMidColor)),
            (MapLook.Sand, nameof(Colorscheme.sandColor), null), (MapLook.Road, nameof(Colorscheme.roadColor), null),
            (MapLook.Rock, nameof(Colorscheme.rockLightColor), nameof(Colorscheme.rockMidColor)), (MapLook.Tree, nameof(Colorscheme.treeLightColor), nameof(Colorscheme.treeMidColor)),
            (MapLook.Water, nameof(Colorscheme.waterLightColor), nameof(Colorscheme.waterSecondaryColor)),
        ];

        /// <summary>Scheme → its look's materials by role, for the schemes that have one.</summary>
        private static readonly Dictionary<Colorscheme, Dictionary<string, Material>> looks = [];

        private static Material LookOf(Colorscheme scheme, string field, out bool flat)
        {
            string role = MapLook.Roles.FirstOrDefault(r => r.Fields.Contains(field)).Role;
            flat = MapLook.IsFlat(role);
            return role != null && looks.TryGetValue(scheme, out var look) && look.TryGetValue(role, out var m) ? m : null;
        }

        private static object ValueOf(Type type, float[] v) =>
            type == typeof(Color) ? new Color(v[0], v[1], v[2], v[3])
            : type == typeof(bool) ? v[0] != 0f
            : type.IsEnum ? Enum.ToObject(type, (int)v[0])
            : Convert.ChangeType(v[0], type);

        // ---- One prop ----------------------------------------------------------------------------------------------

        /// <summary>The ColorAndLightManager materials a prop can use and the scheme colours ApplyColorScheme gives
        /// each (light, mid); shadow is always globalShadowColor.</summary>
        private static readonly (string Field, Func<Colorscheme, Color> Light, Func<Colorscheme, Color> Mid)[] Recoloured =
        [
            ("buildingMaterial", s => s.buildingLightColor, s => s.buildingMidColor),
            ("buildingMaterialShadow", s => s.buildingLightColor, s => s.buildingMidColor),
            ("groundMaterial", s => s.groundColor, s => s.globalShadowColor),
            ("groundPatches", s => s.groundColorLow, s => s.globalShadowColor),
            ("groundHigh", s => s.groundColorHigh, s => s.globalShadowColor),
            ("groundLow", s => s.groundColorLow, s => s.globalShadowColor),
            ("earthMaterial", s => s.earthLightColor, s => s.earthMidColor),
            ("sandMaterial", s => s.sandColor, s => s.globalShadowColor),
            ("treeMaterial", s => s.treeLightColor, s => s.treeMidColor),
            ("rockMaterial", s => s.rockLightColor, s => s.rockMidColor),
            ("roadMaterial", s => s.roadColor, s => s.globalShadowColor),
            ("coinMaterial", s => s.coinLightColor, s => s.coinMidColor),
            ("waterMaterial", s => s.waterLightColor, s => s.waterSecondaryColor),
            ("oceanMaterial", s => s.waterLightColor, s => s.waterSecondaryColor),
        ];

        private static ColorAndLightManager owner;
        private static readonly Dictionary<Material, int> slotOf = [];
        private static readonly Dictionary<(Material, string), (Material Clone, Colorscheme Scheme)> clones = [];

        private static readonly HashSet<Material> ownOutline = [];   // clones whose outline is a look's, not the scheme's

        /// <summary>A prop's materials in a map's colours: each material ColorAndLightManager recolours is replaced by
        /// a clone coloured from that scheme; the rest (and everything, if the scheme can't be read) stay as they are.</summary>
        public static Material[] Recolor(Material[] materials, string map)
        {
            if (materials == null || map == null) return materials;
            var scheme = Scheme(map);
            if (scheme == null || !Bind()) return materials;
            string key = SceneryLibrary.Catalog.SchemeMap(map);
            var result = (Material[])materials.Clone();
            for (int i = 0; i < result.Length; i++)
            {
                var m = result[i];
                if (m == null || !slotOf.TryGetValue(m, out int slot)) continue;
                if (!clones.TryGetValue((m, key), out var c) || c.Clone == null)
                {
                    var r = Recoloured[slot];
                    var clone = new Material(m) { name = $"{m.name} ({SceneryCatalog.DisplayMap(key)})" };
                    clone.SetColor("_BaseColor", r.Light(scheme));
                    clone.SetColor("_ColorDim", r.Mid(scheme));
                    clone.SetColor("_ColorDimExtra", scheme.globalShadowColor);
                    clone.SetColor("_UnityShadowColor", scheme.globalShadowColor);
                    if (LookOf(scheme, r.Field, out bool flat) is { } own)
                    {
                        FileMaterials.CopyLook(own, clone, flat);
                        ownOutline.Add(clone);
                    }
                    c = (clone, scheme);
                    clones[(m, key)] = c;
                    Outline(clone, scheme);
                }
                result[i] = c.Clone;
            }
            return result;
        }

        /// <summary>Draws a prop (made with LayoutScene.MakeProp from b) in a map's colours, or the level's (null).</summary>
        public static void Paint(GameObject prop, PropBase b, string map)
        {
            var r = prop != null ? prop.GetComponent<MeshRenderer>() : null;
            if (r == null || b == null) return;
            r.sharedMaterials = map == null ? b.Materials : Recolor(b.Materials, map);
        }

        /// <summary>The map a prop base's colours come from: a library entry's "@Map" or home map, else (the host's own
        /// scenery) the host.</summary>
        public static string DonorOf(UnityEngine.SceneManagement.Scene scene, string baseRef)
        {
            var cat = SceneryLibrary.Catalog;
            // The host's own mesh wins over the library's (SceneryLibrary.Resolve), so its colours are the host's.
            if (SceneryLibrary.IsHostMesh(scene, baseRef)) return cat.SchemeMap(scene.name);
            return cat.DonorOf(baseRef) ?? cat.SchemeMap(scene.name);
        }

        /// <summary>Tracks the loaded level's ColorAndLightManager: which material is which, and its colour changes
        /// (the clones' outlines follow its light). False outside a level.</summary>
        private static bool Bind()
        {
            var m = ColorAndLightManager.Instance;
            if (m == null) return false;
            if (m == owner) return true;
            foreach (var c in clones.Values) if (c.Clone != null) UnityEngine.Object.Destroy(c.Clone);
            clones.Clear();
            ownOutline.Clear();
            slotOf.Clear();
            owner = m;
            for (int i = 0; i < Recoloured.Length; i++)
                if (AccessTools.Field(typeof(ColorAndLightManager), Recoloured[i].Field)?.GetValue(m) is Material mat && mat != null && !slotOf.ContainsKey(mat))
                    slotOf[mat] = i;
            m.OnColorChange.AddListener(OnColorChange);
            return true;
        }

        private static void OnColorChange()
        {
            foreach (var c in clones.Values) if (c.Clone != null) Outline(c.Clone, c.Scheme);
        }

        /// <summary>The outline as AdjustAllOutlineColorsBasedOnLight sets it: the scheme's shadow, tinted by the
        /// host's current sunlight as much as the material takes light.</summary>
        private static void Outline(Material clone, Colorscheme scheme)
        {
            if (ownOutline.Contains(clone)) return;
            var light = owner != null && owner.Sunlight != null ? owner.Sunlight.color : Color.white;
            float k = clone.HasProperty("_LightContribution") ? clone.GetFloat("_LightContribution") : 0f;
            clone.SetColor("_OutlineColor", Color.Lerp(scheme.globalShadowColor, scheme.globalShadowColor * light, k));
        }

        // ---- The whole level ---------------------------------------------------------------------------------------

        private static ColorAndLightManager levelOwner;
        private static Colorscheme hostScheme;
        private static string levelMap;

        /// <summary>Gives the loaded level a map's colour scheme (null: back to the host's own). Safe to call every
        /// edit; it only switches when the map changes. Before ColorAndLightManager.Start it just sets the scheme Start
        /// will apply.</summary>
        public static void ApplyLevel(string map)
        {
            var m = ColorAndLightManager.Instance;
            if (m == null) return;
            var field = Traverse.Create(m).Field("colorscheme");
            if (m != levelOwner)
            {
                levelOwner = m;
                hostScheme = field.GetValue<Colorscheme>();
                levelMap = null;
            }
            string key = map == null ? null : SceneryLibrary.Catalog.SchemeMap(map);
            if (key == levelMap) return;
            var target = key == null ? hostScheme : Scheme(key);
            if (target == null || hostScheme == null) return;
            if (target != hostScheme) target.particlesToAttachToPlayer = hostScheme.particlesToAttachToPlayer;   // keep the host's weather
            levelMap = key;
            // A DLC's scheme also changes how the shared building and troop materials are shaded, which other schemes
            // leave alone: put that back before the next scheme, and when the level is left.
            m.OnColorChange.RemoveListener(WearLook);
            RestoreShading();
            if (target != hostScheme && (target.needToOverride || target.needToOverrideAlly || target.needToOverrideAllyRanged || looks.ContainsKey(target))) KeepShading(m);
            if (target != hostScheme && looks.ContainsKey(target))
            {
                worn = target;
                Dress(m, looks[target]);
                m.OnColorChange.AddListener(WearLook);
            }
            bool started = Traverse.Create(m).Field("initialColorscheme").GetValue<Colorscheme>() != null;
            if (!started) { field.SetValue(target); return; }
            try { m.EasySwitchEntireColorSchemeTo(target); }
            catch (Exception e) { Log.Caught($"Switching to {key ?? "the host's"} colours", e); }
        }

        private static Colorscheme worn;

        /// <summary>Puts the level's borrowed look back on the landscape's materials. ColorAndLightManager writes its flat
        /// scheme colours to them on every switch and outline colours through dusk and dawn, then fires OnColorChange;
        /// whoever copies from those materials on that event calls this first (listeners run in no fixed order).</summary>
        public static void WearLook()
        {
            var m = ColorAndLightManager.Instance;
            if (worn == null || m == null || m != levelOwner) return;
            foreach (var (to, from, flat) in wearing) if (to != null && from != null) FileMaterials.CopyLook(from, to, flat);
        }

        private static readonly List<(Material To, Material From, bool Flat)> wearing = [];

        /// <summary>Pairs the loaded map's materials with the look's: the shared ones, and on a DLC's map its own.</summary>
        private static void Dress(ColorAndLightManager m, Dictionary<string, Material> look)
        {
            var seen = new HashSet<Material>();
            void Pair(Material to, Material from, string role)
            {
                if (to == null || !seen.Add(to)) return;
                Keep(to);
                wearing.Add((to, from, MapLook.IsFlat(role)));
            }
            foreach (var (role, fields) in MapLook.Roles)
                if (look.TryGetValue(role, out var from))
                    foreach (var f in fields) Pair(AccessTools.Field(typeof(ColorAndLightManager), f)?.GetValue(m) as Material, from, role);
            if (!SceneryLibrary.Catalog.Colorschemes.TryGetValue(m.gameObject.scene.name, out var host) || host.Look == null) return;
            var loaded = Resources.FindObjectsOfTypeAll<Material>().Where(x => x != null).ToLookup(x => x.name);
            foreach (var (role, _) in MapLook.Roles)
                if (look.TryGetValue(role, out var from) && host.Look.TryGetValue(role, out var at) && FileMaterials.Get(at) is { } own)
                    foreach (var to in loaded[own.name[..^SceneryLibrary.OwnSuffix.Length]]) Pair(to, from, role);
        }

        private static readonly string[] ShadedFields = ["buildingMaterial", "allyMaterial", "allyRangedMaterial"];
        private static readonly List<(Material Material, Material Before)> shading = [];

        private static void KeepShading(ColorAndLightManager m)
        {
            foreach (var name in ShadedFields)
                if (AccessTools.Field(typeof(ColorAndLightManager), name)?.GetValue(m) is Material mat && mat != null) Keep(mat);
            UnityEngine.SceneManagement.SceneManager.sceneUnloaded -= OnUnloaded;
            UnityEngine.SceneManagement.SceneManager.sceneUnloaded += OnUnloaded;
        }

        private static void Keep(Material mat) => shading.Add((mat, new Material(mat) { hideFlags = HideFlags.HideAndDontSave }));

        private static void RestoreShading()
        {
            worn = null;
            wearing.Clear();
            foreach (var (mat, before) in shading)
            {
                if (mat != null && before != null) mat.CopyPropertiesFromMaterial(before);
                if (before != null) UnityEngine.Object.Destroy(before);
            }
            shading.Clear();
        }

        private static void OnUnloaded(UnityEngine.SceneManagement.Scene scene)
        {
            if (levelOwner != null || shading.Count == 0) return;
            RestoreShading();   // the level the scheme was for is gone
            // The next level may have coloured the shared materials already.
            if (ColorAndLightManager.Instance is { } next && next != null) next.ApplayColorScheme();
        }
    }
}
