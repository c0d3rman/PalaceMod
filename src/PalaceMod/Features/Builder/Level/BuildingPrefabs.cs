using System;
using System.Collections.Generic;
using System.Linq;
using PalaceMod.Builder.Library;
using PalaceMod.Builder.Model;
using UnityEngine;

/*
    The game's standard buildings (Model.BuildingRefs, listed by Library/GameContent): every player building kind is a Resources prefab holding the
    whole build slot (BuildSlot with its upgrade tree, blueprint and built looks, interactor, troops, upgrade effects),
    and each map's slots of that kind are instances of it. A level adds a kind its host lacks by instantiating the
    prefab exactly like a cloned host slot ("building:mill" on Frostsee): LevelOverlay for play, the Studio's palette
    for the editor. The prefab carries no map-specific wiring (activator, upgrade cap), so the overlay gives it its
    requirement (castle level 1 by default).
*/
namespace PalaceMod.Builder.Level
{
    internal static class BuildingPrefabs
    {
        private static readonly Dictionary<string, BuildSlot> cache = new(StringComparer.Ordinal);

        /// <summary>The prefab's BuildSlot for a kind id (not instantiated; never activate or edit it), or null.</summary>
        public static BuildSlot Load(string id)
        {
            if (id == null) return null;
            var kind = GameContent.Catalog.Building(id);
            if (!GameContent.Has(kind?.Dlc)) return null;
            if (cache.TryGetValue(id, out var s) && s != null) return s;
            string path = kind?.Path ?? BuildingRefs.PathOf(id);
            if (path == null) return null;
            var go = Resources.Load<GameObject>(path);
            // Some prefabs are a small scene around the slot (a drawbridge and its lever).
            // One has a disabled leftover slot script beside the real one.
            var found = go != null ? go.GetComponentsInChildren<BuildSlot>(true) : [];
            s = found.FirstOrDefault(x => x.enabled) ?? found.FirstOrDefault();
            if (s == null) Log.For<BuilderManager>().Warn($"No standard building \"{path}\" in the game's resources");
            cache[id] = s;
            return s;
        }

        /// <summary>The prefab's BuildSlot for a "building:&lt;kind&gt;" base, or null.</summary>
        public static BuildSlot ForBase(string baseRef)
        {
            var r = ContentRef.Parse(baseRef ?? "");
            return r.Kind == RefKind.Building ? Load(r.Id) : null;
        }

        /// <summary>Puts right in a copy of a standard building what its map would have: a leftover slot script goes,
        /// and a slot without a mesh tracker (the drawbridges' prefabs: building one threw) gets one that does nothing,
        /// so its meshes just aren't combined with the level's.</summary>
        public static void Complete(BuildSlot slot)
        {
            foreach (var other in slot.GetComponents<BuildSlot>())
                if (other != slot && !other.enabled) UnityEngine.Object.DestroyImmediate(other);
            if (slot.buildingMeshTracker == null)
                slot.buildingMeshTracker = slot.GetComponentInChildren<BuildingMeshTracker>(true) ?? slot.gameObject.AddComponent<UncombinedMesh>();
        }

        /// <summary>The Studio's stand-in for a standard building, with what's placed beside it (a tunnel's other door, a
        /// drawbridge's lever; SlotCopy).</summary>
        public static GameObject Look(BuildSlot slot, Transform parent, string name)
        {
            var look = LayoutScene.Proxy(slot.gameObject, parent, name);
            var group = SlotCopy.Group(slot);
            if (group == slot.transform) return look;
            var own = slot.transform;
            while (own.parent != group) own = own.parent;
            foreach (Transform beside in group)
            {
                if (beside == own || !beside.gameObject.activeSelf || beside.GetComponentInChildren<Renderer>() == null) continue;
                var copy = LayoutScene.Proxy(beside.gameObject, look.transform, beside.name);
                copy.transform.localPosition = slot.transform.InverseTransformPoint(beside.position);
                copy.transform.localRotation = Quaternion.Inverse(slot.transform.rotation) * beside.rotation;
            }
            return look;
        }

        /// <summary>Where the building's other slots stand from it (a tunnel's second door) when it faces north, and
        /// which way they face.</summary>
        public static List<(Vector3 Offset, float Yaw)> OtherSlots(BuildSlot slot)
        {
            var group = SlotCopy.Group(slot);
            if (group == slot.transform) return [];
            float yaw = slot.transform.eulerAngles.y;
            return group.GetComponentsInChildren<BuildSlot>(true).Where(s => !s.transform.IsChildOf(slot.transform)).Select(s => s.transform)
                .Select(t => (Quaternion.Euler(0f, -yaw, 0f) * (t.position - slot.transform.position), t.eulerAngles.y - yaw)).ToList();
        }

        /// <summary>Every standard building the player can use that loads, with its kind id.</summary>
        public static IEnumerable<(string Id, BuildSlot Slot)> All() =>
            GameContent.Buildings.Select(k => (k.Id, Load(k.Id))).Where(k => k.Item2 != null).ToList();

        /// <summary>What a kind is called: the building's own name, or, when the game gives several kinds that name
        /// ("House" is also the dwarves'), the prefab's ("Dwarf House").</summary>
        public static string TypeName(string id, BuildSlot slot)
        {
            var kind = GameContent.Catalog.Building(id);
            if (kind?.Dlc == null || GameContent.Catalog.Buildings.Count(b => b.Name == kind.Name) < 2) return LayoutScene.TypeName(slot);
            // "Dwarf Draw Bridge S", "TunnelPair Reskins_FreeTunnel2", "DwarfHouse Variant" as words.
            string name = slot.transform.root.name;
            int bracket = name.IndexOf('[');
            if (bracket > 0) name = name.Substring(0, bracket);
            name = System.Text.RegularExpressions.Regex.Replace(name.Replace("Reskins_", " ").Replace('_', ' ').Replace("Variant", ""), "(?<=[a-z])(?=[A-Z0-9])", " ");
            return string.Join(" ", name.Split([' '], StringSplitOptions.RemoveEmptyEntries));
        }

        /// <summary>Dev (`builder-level buildings`): each standard building's tree, and how the loaded map's own slots of
        /// that kind differ from it (costs, income, choices, HP, cap, children).</summary>
        public static string Describe(UnityEngine.SceneManagement.Scene scene)
        {
            var host = scene.IsValid() && scene.isLoaded ? LayoutScene.Slots(scene) : [];
            var sb = new System.Text.StringBuilder();
            foreach (var (id, s) in All())
            {
                sb.AppendLine($"{id}: \"{s.buildingName}\" ({LayoutScene.TypeName(s)}) {Tree(s)} cap={s.RequiredRootLevelDifference} startDeactivated={s.StartDeactivated} children={Count(s)}{(s.buildingMeshTracker == null ? " no mesh tracker" : "")}{(s.GetComponents<BuildSlot>().Length > 1 ? " leftover slot script" : "")}");
                var same = host.Where(h => h.buildingName == s.buildingName && LayoutScene.CanBeBase(h)).ToList();
                if (same.Count == 0) { sb.AppendLine("    map: none"); continue; }
                foreach (var g in same.GroupBy(h => $"{Tree(h)} cap={h.RequiredRootLevelDifference} children={Count(h)}"))
                    sb.AppendLine($"    map x{g.Count()}: {(g.Key == $"{Tree(s)} cap={s.RequiredRootLevelDifference} children={Count(s)}" ? "same" : g.Key)} (e.g. {g.First().name})");
            }
            return sb.ToString();
        }

        /// <summary>Dev: child objects only in the standard building ("-") or only in the map's first slot of its kind ("+").</summary>
        public static string Diff(UnityEngine.SceneManagement.Scene scene, string id)
        {
            var s = Load(id) ?? throw new ArgumentException("no standard building " + id);
            var h = LayoutScene.Slots(scene).FirstOrDefault(x => x.buildingName == s.buildingName && LayoutScene.CanBeBase(x)) ?? throw new ArgumentException("the map has none");
            List<string> Paths(BuildSlot b) => b.GetComponentsInChildren<Transform>(true).Select(t => PathOf(t, b.transform) + " [" + string.Join(",", t.GetComponents<Component>().Select(c => c.GetType().Name)) + "]").ToList();
            var a = Paths(s);
            var b = Paths(h);
            var sb = new System.Text.StringBuilder($"{id} vs {h.name}\n");
            foreach (var p in a.Except(b)) sb.AppendLine("- " + p);
            foreach (var p in b.Except(a)) sb.AppendLine("+ " + p);
            return sb.ToString();
        }

        private static string PathOf(Transform t, Transform root)
        {
            var parts = new List<string>();
            for (; t != null && t != root; t = t.parent) parts.Add(t.name);
            parts.Reverse();
            return string.Join("/", parts);
        }

        private static string Tree(BuildSlot s) => string.Join(" | ", s.OwnUpgrades.Select(u =>
            $"{u.cost}{(u.disableInThisMode ? "(off)" : "")}:" + string.Join("/", (u.upgradeBranches ?? []).Select(b =>
                $"{(b.choiceDetails != null ? b.choiceDetails.name : "?")}+{b.goldIncomeChange}g+{b.hpChange}hp"))));

        private static int Count(BuildSlot s) => s.GetComponentsInChildren<Transform>(true).Length;
    }

    /// <summary>A mesh tracker for a building whose meshes aren't combined.</summary>
    internal sealed class UncombinedMesh : BuildingMeshTracker
    {
        public override void Unfreeze() { }
        public override void FreezeMeshWithDelay() { }
    }
}
