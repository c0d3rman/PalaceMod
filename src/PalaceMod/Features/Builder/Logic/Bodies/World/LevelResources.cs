using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using PalaceMod.Builder.Model.Logic;
using TMPro;
using UnityEngine;
using UnityEngine.TextCore;
using Object = UnityEngine.Object;

/*
    Level resources in play (docs/builder-primitives.md, section 2; the data is Model/Logic/ResourceDefs.cs). A
    resource is a level variable, so this holds no amounts: it draws them and moves them.
    - Icons: the base game's own silhouettes, or a PNG of the pack, as a sprite and inside text (prompts, labels).
    - Drops lie where the enemy fell, like its coins, until the king comes near or the night ends.
    - Whatever is gained counts at once; the icons then fly to the king, and the counter shows them as they land.
      So a rule at `dawn`, a price check or a savestate never sees an amount still in the air.
*/
namespace PalaceMod.Builder.Logic.Bodies
{
    internal static class LevelResources
    {
        private static readonly Log log = Log.For<LevelResourcesManager>();

        public static ResourceDef Find(string id) => id != null && LogicWorld.Current?.Resources.TryGetValue(id.TrimStart('$'), out var r) == true ? r : null;

        public static double Have(ResourceDef r) => LogicWorld.Current is { } w && w.GetVar(w.Level, r.Id) is { Kind: ValueKind.Number } v ? v.Num : 0;

        /// <summary>"2 Energy cores", with the icon before the name in rich text.</summary>
        public static string Text(ResourceDef r, double n, bool rich) => $"{n:0.##} {(rich ? Icon(r) : "")}{ResourceMath.Word(r, n)}";

        /// <summary>Adds to a resource; what was really added (the cap may stop some).</summary>
        public static double Give(ResourceDef r, double n)
        {
            var w = LogicWorld.Current;
            if (w == null) return 0;
            double before = Have(r);
            w.SetVar(w.Level, r.Id, Value.Number(before + n));
            return Have(r) - before;
        }

        // ------------------------------------------------------------------ icons

        private static readonly Dictionary<string, Sprite> sprites = [];
        private static readonly Dictionary<string, string> tags = [];

        public static Color Tint(ResourceDef r)
        {
            if (r.Icon?.StartsWith("asset:") == true) return Color.white;
            return r.Color != null && WorldCommon.TryColor(r.Color, out var c) ? c : new Color(0.98f, 0.9f, 0.72f);
        }

        /// <summary>The resource's icon, or null when its image is missing.</summary>
        public static Sprite Sprite(ResourceDef r) => Sprite(r.Icon ?? ResourceIcons.Default);

        /// <summary>A boost's picture: its own, else that of the first resource it costs, else a star.</summary>
        public static Sprite Sprite(BoostDef b) => Sprite(b.Icon ?? (b.Pay?.Keys.Select(Find).FirstOrDefault(r => r != null) is { } paid ? paid.Icon ?? ResourceIcons.Default : "star"));

        private static Sprite Sprite(string icon)
        {
            if (icon.StartsWith("asset:")) return WorldCommon.PackEntry is { } entry ? BuilderServices.Assets.GetSprite(entry, icon) : null;
            return BuiltIn(icon);
        }

        /// <summary>A built-in icon by name. The Craaghelm ones come from the game's own accessor, which hands them out
        /// only when the DLC is owned; otherwise their stand-in.</summary>
        public static Sprite BuiltIn(string name)
        {
            if (sprites.TryGetValue(name, out var s) && s != null) return s;
            var icon = ResourceIcons.Find(name);
            if (icon == null) return null;
            if (icon.Sprite != null)
            {
                foreach (var x in Resources.FindObjectsOfTypeAll<Sprite>()) if (x.name == icon.Sprite) { s = x; break; }
                if (s == null) log.Warn($"The game has no icon \"{icon.Sprite}\" loaded for \"{name}\"");
            }
            else s = (name == ResourceIcons.EnergyCore ? CraaghelmStaticResources.EnergyCoreIcon : CraaghelmStaticResources.MithrilIcon) ?? BuiltIn(icon.StandIn);
            if (s != null) sprites[name] = s;
            return s;
        }

        /// <summary>The icon as a TextMeshPro tag ("" when there is none). The tag names a sprite sheet of one made from
        /// the icon and registered with TextMeshPro, so it works in any of the game's texts.</summary>
        public static string Icon(ResourceDef r)
        {
            var sprite = Sprite(r);
            if (sprite == null) return "";
            string sheet = $"PalaceMod icon {sprite.name} {sprite.GetInstanceID()}";
            if (!tags.ContainsKey(sheet)) tags[sheet] = MakeSheet(sheet, sprite) ? sheet : "";
            return tags[sheet].Length == 0 ? "" : $"<sprite=\"{sheet}\" index=0 color=#{ColorUtility.ToHtmlStringRGB(Tint(r))}>";
        }

        private static bool MakeSheet(string name, Sprite sprite)
        {
            try
            {
                var native = Resources.Load<TMP_SpriteAsset>("Sprite Assets/keyboard_glyphs") ?? TMP_Settings.defaultSpriteAsset;
                var asset = ScriptableObject.CreateInstance<TMP_SpriteAsset>();
                asset.name = name;
                asset.hideFlags = HideFlags.HideAndDontSave;
                // A blank version makes TMP "upgrade" the asset from its legacy list, wiping the tables.
                AccessTools.Field(typeof(TMP_SpriteAsset), "m_Version").SetValue(asset, native.version);
                var rect = sprite.textureRect;
                int w = Mathf.RoundToInt(rect.width), h = Mathf.RoundToInt(rect.height);
                // The face's size is the icon's, so it draws at the height of the text around it.
                var face = native.faceInfo;
                face.pointSize = h;
                face.scale = 1f;
                face.lineHeight = h * 1.1f;
                face.ascentLine = h * 0.85f;
                face.baseline = 0f;
                face.descentLine = -h * 0.15f;
                AccessTools.Property(typeof(TMP_SpriteAsset), nameof(TMP_SpriteAsset.faceInfo)).SetValue(asset, face);
                asset.spriteSheet = sprite.texture;
                var material = new Material(native.material) { name = name + " Material", hideFlags = HideFlags.HideAndDontSave };
                material.SetTexture(ShaderUtilities.ID_MainTex, sprite.texture);
                asset.material = material;
                asset.materialHashCode = TMP_TextUtilities.GetHashCode(material.name);
                var glyph = new TMP_SpriteGlyph(0, new GlyphMetrics(w, h, 0, h * 0.85f, w * 1.1f), new GlyphRect((int)rect.x, (int)rect.y, w, h), 1f, 0);
                asset.spriteGlyphTable.Add(glyph);
                ((List<TMP_SpriteCharacter>)AccessTools.Field(typeof(TMP_SpriteAsset), "m_SpriteCharacterTable").GetValue(asset))
                    .Add(new TMP_SpriteCharacter(0xFFFE, asset, glyph) { name = "icon" });
                asset.UpdateLookupTables();
                MaterialReferenceManager.AddSpriteAsset(TMP_TextUtilities.GetHashCode(name), asset);
                return true;
            }
            catch (Exception e)
            {
                log.Error($"Couldn't make a text icon of \"{sprite.name}\"", e);
                return false;
            }
        }

        // ------------------------------------------------------------------ the counter

        private static readonly Dictionary<string, double> flying = [];

        /// <summary>The HUD counter's text: what has landed, and the cap.</summary>
        public static string Counter(ResourceDef r)
        {
            double shown = Math.Max(0, Have(r) - (flying.TryGetValue(r.Id, out var f) ? f : 0));
            string cap = r.Cap is int c ? $"<alpha=#90>/{c}<alpha=#FF>" : "";
            return $"{shown:0.##}{cap} {ResourceMath.Word(r, r.Cap ?? shown)}";
        }

        // ------------------------------------------------------------------ drops and flights

        private sealed class Loose
        {
            public ResourceDef Resource;
            public int Amount;
            public Transform At;
            public float Born;
        }

        private sealed class Flight
        {
            public ResourceDef Resource;
            public double Amount;       // credited already; the counter shows it on landing
            public Transform At;
            public float StartsAt, Speed;
        }

        private static readonly List<Loose> loose = [];
        private static readonly List<Flight> flights = [];
        private static float lastSound;
        private const float IconSize = 1.5f, Hover = 1.1f;
        private const int MaxIcons = 8;

        public static int OnGround(string id) => loose.Where(l => l.Resource.Id == id).Sum(l => l.Amount);

        /// <summary>Leaves <paramref name="amount"/> at a spot for the king to collect.</summary>
        public static void Drop(ResourceDef r, int amount, Vector3 at)
        {
            if (amount <= 0) return;
            if (Physics.Raycast(at + Vector3.up, Vector3.down, out var hit, 80f, LayerMask.GetMask("Default", "Terrain", "Ground"), QueryTriggerInteraction.Ignore)) at = hit.point;
            loose.Add(new Loose { Resource = r, Amount = amount, At = MakeIcon(r, at + Vector3.up * Hover), Born = Time.time });
            log.Debug($"{Text(r, amount, false)} dropped at {at:F0}");
        }

        /// <summary>Pays the king from a spot (a building at dawn, a drop picked up): counted now, then flown over.</summary>
        public static void Pay(ResourceDef r, int amount, Vector3 from)
        {
            double got = Give(r, amount);
            if (got <= 0) return;
            int icons = Math.Max(1, Math.Min(MaxIcons, (int)got));
            flying[r.Id] = (flying.TryGetValue(r.Id, out var f) ? f : 0) + got;
            for (int i = 0; i < icons; i++)
                flights.Add(new Flight
                {
                    Resource = r, Amount = got / icons, At = MakeIcon(r, from + Vector3.up * Hover + new Vector3(UnityEngine.Random.Range(-0.6f, 0.6f), 0f, UnityEngine.Random.Range(-0.6f, 0.6f))),
                    StartsAt = Time.time + 0.25f + i * 0.15f,
                });
        }

        private static Transform MakeIcon(ResourceDef r, Vector3 at)
        {
            var go = new GameObject("PalaceMod resource " + r.Id);
            go.transform.position = at;
            var image = go.AddComponent<SpriteRenderer>();
            image.sprite = Sprite(r);
            image.color = Tint(r);
            float size = image.sprite != null ? Mathf.Max(image.sprite.bounds.size.x, image.sprite.bounds.size.y) : 1f;
            go.transform.localScale = Vector3.one * (IconSize / Mathf.Max(0.01f, size));
            return go.transform;
        }

        /// <summary>Everything still on the ground comes to the king (the end of a night, as with coins).</summary>
        public static void CollectAll()
        {
            foreach (var l in loose.ToArray()) Collect(l);
        }

        private static void Collect(Loose l)
        {
            loose.Remove(l);
            var at = l.At != null ? l.At.position - Vector3.up * Hover : Vector3.zero;
            if (l.At != null) Object.Destroy(l.At.gameObject);
            Pay(l.Resource, l.Amount, at);
        }

        public static void Tick()
        {
            if (loose.Count == 0 && flights.Count == 0) return;
            var king = PlayerInteraction.instance;
            var cam = Camera.main;
            if (king == null || LogicWorld.Current == null) return;
            var target = king.transform.position + Vector3.up;
            for (int i = loose.Count - 1; i >= 0; i--)
            {
                var l = loose[i];
                if (cam != null) l.At.rotation = cam.transform.rotation;
                bool full = l.Resource.Cap is int cap && Have(l.Resource) >= cap;   // left lying until there is room
                if (!full && Time.time - l.Born > 0.6f && (l.At.position - target).sqrMagnitude < king.coinMagnetRadius * king.coinMagnetRadius) Collect(l);
            }
            for (int i = flights.Count - 1; i >= 0; i--)
            {
                var f = flights[i];
                if (cam != null) f.At.rotation = cam.transform.rotation;
                if (Time.time < f.StartsAt) continue;
                f.Speed += 60f * Time.deltaTime;
                f.At.position = Vector3.MoveTowards(f.At.position, target, f.Speed * Time.deltaTime);
                if ((f.At.position - target).sqrMagnitude > 0.5f) continue;
                flights.RemoveAt(i);
                Object.Destroy(f.At.gameObject);
                flying[f.Resource.Id] = flights.Any(x => x.Resource == f.Resource) ? flying[f.Resource.Id] - f.Amount : 0;
                if (Time.unscaledTime - lastSound > 0.05f)
                {
                    lastSound = Time.unscaledTime;
                    ThronefallAudioManager.Oneshot(ThronefallAudioManager.AudioOneShot.CoinCollect);
                }
            }
        }

        public static void Clear()
        {
            foreach (var t in loose.Select(l => l.At).Concat(flights.Select(f => f.At))) if (t != null) Object.Destroy(t.gameObject);
            loose.Clear();
            flights.Clear();
            flying.Clear();
        }

        // ------------------------------------------------------------------ savestates

        /// <summary>What lies on the ground (amounts held are level variables, saved with them).</summary>
        public static JToken Capture() => loose.Count == 0 ? null : new JArray(loose.Select(l =>
        {
            var p = l.At.position - Vector3.up * Hover;
            return new JArray(l.Resource.Id, l.Amount, p.x, p.y, p.z);
        }));

        public static void Restore(JToken state)
        {
            Clear();
            foreach (var a in (state as JArray)?.OfType<JArray>() ?? [])
                if (a.Count == 5 && Find((string)a[0]) is { } r) Drop(r, (int)a[1], new Vector3((float)a[2], (float)a[3], (float)a[4]));
        }
    }
}
