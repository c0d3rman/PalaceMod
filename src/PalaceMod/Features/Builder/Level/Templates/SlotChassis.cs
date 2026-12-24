using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Pathfinding;
using PalaceMod.Builder.Logic.Bodies;
using PalaceMod.Builder.Model;
using PalaceMod.Builder.Model.Logic;
using UnityEngine;
using Object = UnityEngine.Object;

/*
    Makes a real BuildSlot from a slot template (docs/builder-primitives.md, "Slot templates"): the game's standard
    house (its prompt, coins, cues, health bar, build effects, collapse) without what makes it a house (perk parts and
    tags), with upgrade data, looks, hit points and collision of the template's. TemplateSlot on it does what the
    game's slots don't have: work that takes days, parts, `gone`, pairs.
*/
namespace PalaceMod.Builder.Level.Templates
{
    internal static class SlotChassis
    {
        public const string NamePrefix = "PalaceBuilder/slot/";
        /// <summary>What TextTranslator answers for template slots, by the game's keys ("Building/PalaceBuilder/slot/...").</summary>
        internal static readonly Dictionary<string, string> Texts = new(StringComparer.Ordinal);

        private static readonly AccessTools.FieldRef<BuildSlot, GameObject> blueprintParent = AccessTools.FieldRefAccess<BuildSlot, GameObject>("bluepringParent");

        /// <summary>Builds the slot under holder (inactive), at the origin. Null when the game's house can't be loaded.</summary>
        public static SlotCopy.Result Build(DesignPack pack, SlotTemplateDef t, BuildSlotAdd add, Transform holder, List<string> notes)
        {
            var source = BuildingPrefabs.Load("house");
            if (source == null) { notes.Add("the game's house (the base of every template) isn't there"); return null; }
            var entry = pack?.Id != null ? BuilderServices.Packs.Find(pack.Id) : null;
            var purchases = SlotTemplates.Purchases(t);
            bool second = add?.Pair != null;

            var group = new GameObject("group");
            group.transform.SetParent(holder, false);
            var go = Object.Instantiate(source.gameObject, group.transform);
            go.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
            var slot = go.GetComponent<BuildSlot>();
            var built = slot.BuildingParent;
            var main = slot.MainMesh;

            foreach (var type in new[] { typeof(PerkDamageModifyerPlayerunitAuto), typeof(PerkRemoveDestroyedAtNightTag), typeof(PerkHpModifyer) })
                foreach (var c in go.GetComponentsInChildren(type, true)) Object.DestroyImmediate(c);
            foreach (var a in go.GetComponentsInChildren<AutoAttack>(true)) Object.DestroyImmediate(a.gameObject);
            var fused = main.gameObject;
            Object.DestroyImmediate(fused.GetComponent<BuildingMeshTracker>());
            foreach (var f in fused.GetComponents<MonoBehaviour>()) Object.DestroyImmediate(f);
            slot.buildingMeshTracker = fused.AddComponent<PlainMeshTracker>();

            var state = go.AddComponent<TemplateSlot>();
            state.Slot = slot;
            state.Def = t;
            state.Purchases = purchases;
            state.Second = second;
            state.Main = main;
            state.MainRenderer = main.GetComponent<MeshRenderer>();
            state.Blueprint = blueprintParent(slot);
            state.Pack = entry;
            state.ToMesh = main.transform.worldToLocalMatrix * go.transform.localToWorldMatrix;

            // Looks first: the body is as big as the first one.
            var first = state.Look(1, [], notes);
            var empty = t.Empty != null ? SlotLook.Get(t.Empty.Visual, entry, notes) : null;
            foreach (var step in SlotTemplates.AllSteps(t)) SlotLook.Get(step.Visual, entry, notes);
            var size = first?.Bounds ?? empty?.Bounds ?? new Bounds(Vector3.up, new Vector3(3f, 2f, 3f));
            var box = t.Body?.Box is { Length: 2 } b ? new Vector2(b[0], b[1]) : new Vector2(Mathf.Clamp(size.size.x, 1f, 40f), Mathf.Clamp(size.size.z, 1f, 40f));
            var middle = t.Body?.Box != null ? Vector2.zero : new Vector2(size.center.x, size.center.z);
            float height = t.Body?.Height ?? Mathf.Clamp(size.max.y, 0.5f, 40f);
            state.Box = box;
            Shape(slot, t, box, middle, height);

            var hp = built.GetComponent<Hp>();
            hp.maxHp = t.Hp ?? SlotTemplates.DefaultHp;
            state.Hp = hp;
            var tagged = built.GetComponent<TaggedObject>();
            bool hittable = Hittable(t);
            var tags = new List<TagManager.ETag> { TagManager.ETag.Building };
            if (hittable) tags.Insert(0, TagManager.ETag.PlayerOwned);
            if (hittable && SlotTemplates.AllSteps(t).Any(s => SlotTemplates.Income(s.Income).Values.Any(x => x > 0))) tags.Add(TagManager.ETag.InfrastructureEconomy);
            foreach (var name in t.Body?.Tags ?? []) if (Enum.TryParse(name, out TagManager.ETag tag) && !tags.Contains(tag)) tags.Add(tag);
            tagged.Tags.Clear();
            tagged.Tags.AddRange(tags);

            slot.buildingName = NamePrefix + (pack?.Id ?? "pack") + "/" + t.Id;
            slot.SetRequiredRootLevelDifference(-100);
            Upgrades(slot, state, t, purchases, second, entry, notes);
            Name(slot, t, purchases);

            if (empty != null)
            {
                var e = new GameObject("empty");
                e.transform.SetParent(group.transform, false);
                e.AddComponent<MeshFilter>().sharedMesh = empty.Mesh;
                e.AddComponent<MeshRenderer>().sharedMaterials = empty.Materials;
                if (t.Empty.Solid != false)
                {
                    var eb = EmptyBounds(t, empty);
                    var c = e.AddComponent<BoxCollider>();
                    c.center = eb.center;
                    c.size = new Vector3(eb.size.x, Mathf.Max(3f, eb.size.y), eb.size.z);
                    Cut(e.AddComponent<NavmeshCut>(), source.BuildingParent.GetComponentInChildren<NavmeshCut>(true), new Vector2(eb.size.x, eb.size.z), eb.center, Mathf.Max(4f, eb.size.y + 2f));
                }
                state.Empty = e;
                foreach (var r in state.Blueprint.GetComponentsInChildren<Renderer>(true)) r.enabled = false;
            }
            state.Bar = Bar(go.transform, height + 1.6f);
            main.sharedMesh = first?.In(state.ToMesh).Preview;
            state.MainRenderer.sharedMaterials = first?.Materials ?? [];
            return new SlotCopy.Result { Root = group, Slot = slot };
        }

        private static Bounds EmptyBounds(SlotTemplateDef t, SlotLook empty) => t.Body?.Box is { Length: 2 } b
            ? new Bounds(new Vector3(0f, empty.Bounds.center.y, 0f), new Vector3(b[0], empty.Bounds.size.y, b[1])) : empty.Bounds;

        /// <summary>The cut an unbuilt one makes in the graphs (rubble), on its own, for the Studio's route check; null when
        /// it closes nothing.</summary>
        public static NavmeshCut EmptyCut(SlotTemplateDef t, PackEntry pack, Vector3 pos, float yaw)
        {
            if (t?.Empty == null || t.Empty.Solid == false || SlotLook.Get(t.Empty.Visual, pack, null) is not { } empty) return null;
            var eb = EmptyBounds(t, empty);
            var go = new GameObject("PalaceBuilder uncleared");
            go.transform.SetPositionAndRotation(pos, Quaternion.Euler(0f, yaw, 0f));
            var cut = go.AddComponent<NavmeshCut>();
            Cut(cut, BuildingPrefabs.Load("house")?.BuildingParent.GetComponentInChildren<NavmeshCut>(true), new Vector2(eb.size.x, eb.size.z), eb.center, Mathf.Max(4f, eb.size.y + 2f));
            return cut;
        }

        public static bool Solid(SlotTemplateDef t) => t.Body?.Solid != false;
        /// <summary>Enemies attack it: as `hittable` says, else when it's solid.</summary>
        public static bool Hittable(SlotTemplateDef t) => t.Body?.Hittable ?? Solid(t);

        private static void Shape(BuildSlot slot, SlotTemplateDef t, Vector2 box, Vector2 middle, float height)
        {
            var go = slot.gameObject;
            var built = slot.BuildingParent;
            var size = new Vector3(box.x, height, box.y);
            var center = new Vector3(middle.x, height / 2f, middle.y);
            // The house's colliders: Damage (layer 8), Main (blocks walking) and the interactor's trigger.
            foreach (var c in go.GetComponentsInChildren<BoxCollider>(true))
            {
                bool interactor = c.GetComponent<BuildingInteractor>() != null, damage = c.gameObject.layer == 8;
                if (!interactor && (damage ? !Hittable(t) : !Solid(t))) { Object.DestroyImmediate(c); continue; }
                c.center = center;
                c.size = interactor ? new Vector3(Mathf.Max(2f, size.x), Mathf.Max(2.9f, size.y), Mathf.Max(2f, size.z)) : new Vector3(size.x, Mathf.Max(damage ? size.y : 2.9f, size.y), size.z);
            }
            foreach (var cut in built.GetComponentsInChildren<NavmeshCut>(true))
                if (Solid(t)) Cut(cut, cut, box + Vector2.one * 0.5f, center, Mathf.Max(3.3f, height + 1f));
                else Object.DestroyImmediate(cut);

            // Things that float over it, as far over its top as over the house's (3.9 m).
            foreach (Transform tr in go.GetComponentsInChildren<Transform>(true))
            {
                float up = tr.name switch { "Harvest Cue" => 2.7f, "Harvest Denied Cue " => 2.7f, "Upgrade Cue 3D" => 7.1f, "Coin Spawn" => 1.6f, "Healthbar" => 3.3f, _ => 0f };
                if (up > 0f) tr.localPosition = new Vector3(middle.x, height + up, middle.y);
                if (tr.name == "Main Ruin Mesh")
                {
                    // Local x and y are the ground (the mesh lies on its back).
                    var s = tr.localScale;
                    tr.localScale = new Vector3(s.x * box.x / 3.2f, s.y * box.y / 3.6f, s.z * Mathf.Clamp(height / 3.9f, 0.4f, 2f));
                }
            }
        }

        private static void Cut(NavmeshCut cut, NavmeshCut like, Vector2 size, Vector3 center, float height)
        {
            if (like != null && cut != like)
                foreach (var f in typeof(NavmeshCut).GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public))
                    if (!f.IsInitOnly) f.SetValue(cut, f.GetValue(like));
            cut.type = NavmeshCut.MeshType.Rectangle;
            cut.rectangleSize = size;
            cut.center = center;
            cut.height = height;
        }

        private static void Upgrades(BuildSlot slot, TemplateSlot state, SlotTemplateDef t, List<SlotLevelDef> purchases, bool second, PackEntry entry, List<string> notes)
        {
            slot.upgrades.Clear();
            for (int i = 0; i < purchases.Count; i++)
            {
                var l = purchases[i];
                var up = new BuildSlot.Upgrade { upgradeTooltip = "", cost = Math.Max(0, l.Cost ?? 0), upgradeBranches = [] };
                int n = Math.Max(1, l.Choices?.Count ?? 0);
                for (int c = 0; c < n; c++)
                {
                    var pick = l.Choices is { Count: > 0 } ? l.Choices[c] : null;
                    // The popup and the game's translation keys read the choice's name: unique per purchase.
                    var choice = new Choice($"{i + 1}-{pick?.Id ?? "built"}", pick?.Description ?? "");
                    if (pick != null) choice.icon = Icon(pick.Icon, entry);
                    var look = i > 0 ? (pick?.Visual ?? l.Visual) is { Count: > 0 } v ? SlotLook.Get(v, entry, notes) : null : null;
                    var branch = new BuildSlot.UpgradeBranch
                    {
                        choiceDetails = choice,
                        replacementMesh = look?.In(state.ToMesh).Preview,
                        // The second half of a pair is free and earns nothing of its own.
                        goldIncomeChange = second ? 0 : SlotTemplates.Income(l, c).TryGetValue("gold", out int g) ? g : 0,
                        hpChange = Mathf.RoundToInt((l.Hp ?? 0f) + (pick?.Hp ?? 0f)),
                    };
                    if (!second) SlotResources.SetBranchIncome(branch, SlotTemplates.Income(l, c).Where(kv => kv.Key != "gold").ToDictionary(kv => kv.Key, kv => kv.Value));
                    foreach (var name in (l.Show ?? []).Concat(pick?.Show ?? []).Distinct())
                        if (state.Ghost(name, notes) is { } ghost) branch.objectsToActivate.Add(ghost);
                    up.upgradeBranches.Add(branch);
                }
                slot.upgrades.Add(up);
            }
        }

        /// <summary>A choice's icon in the popup: an image of the pack or one of the level resources' built-in icons.</summary>
        private static Sprite Icon(string icon, PackEntry entry) =>
            (icon?.StartsWith("asset:") == true ? entry != null ? BuilderServices.Assets.GetSprite(entry, icon) : null : icon != null ? LevelResources.BuiltIn(icon) : null)
            ?? LevelResources.BuiltIn("star");

        private static void Name(BuildSlot slot, SlotTemplateDef t, List<SlotLevelDef> purchases)
        {
            string key = slot.LOCIDENTIFIER_NAME;
            Texts[key] = string.IsNullOrWhiteSpace(t.Name) ? t.Id : t.Name;
            for (int i = 0; i < purchases.Count; i++)
            {
                Texts[slot.GET_LOCIDENTIFIER_UPGRADE(i)] = purchases[i].Description ?? (i == 0 ? t.Description : null) ?? ""; // its name heads the prompt
                for (int c = 0; c < slot.upgrades[i].upgradeBranches.Count; c++)
                {
                    var pick = SlotTemplates.Pick(purchases[i], c);
                    var choice = slot.upgrades[i].upgradeBranches[c].choiceDetails;
                    Texts[slot.GET_LOCIDENTIFIER_CHOICENAME(choice)] = pick?.Label ?? pick?.Id ?? purchases[i].Name ?? Texts[key];
                    Texts[slot.GET_LOCIDENTIFIER_CHOICEDESCRIPTION(choice)] = pick?.Description ?? purchases[i].Description ?? "";
                }
            }
        }

        /// <summary>The training buildings' progress bar, for work that takes days.</summary>
        private static ProductionBar Bar(Transform slot, float y)
        {
            foreach (var (_, s) in BuildingPrefabs.All())
            {
                var bar = s.GetComponentInChildren<ProductionBar>(true);
                if (bar == null) continue;
                var copy = Object.Instantiate(bar.gameObject, slot);
                copy.name = "Work Bar";
                copy.transform.localPosition = new Vector3(0f, y, 0f);
                copy.SetActive(true);
                foreach (var m in copy.GetComponents<MonoBehaviour>()) if (m is not ProductionBar && m.GetType().Assembly == typeof(BuildSlot).Assembly && m is DayNightCycle.IDaytimeSensitive) Object.DestroyImmediate(m);
                return copy.GetComponent<ProductionBar>();
            }
            return null;
        }
    }

    /// <summary>A building whose mesh is never fused with its neighbours': the game's tracker has nothing to do.</summary>
    internal sealed class PlainMeshTracker : BuildingMeshTracker
    {
        public override void Unfreeze() { }
        public override void FreezeMeshWithDelay() { }
    }
}
