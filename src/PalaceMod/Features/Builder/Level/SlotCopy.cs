using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using PalaceMod.Builder.Model;
using UnityEngine;
using UnityEngine.Events;

/*
    A copy of a build slot with what it needs beside it. Most slots hold everything they use, but some keep part of
    themselves next to the slot, under a shared parent: Grundsteg's Geyser Trap ("Geyzers": the slot, whose trap script
    points at three geysers in a sibling cluster), spike and tar traps, drawbridges (lever and path cut), the lava
    river, rubble blockades (the script on the parent points at the slot), a tunnel's two doors. Copying the slot alone
    left the copy pointing at the source's own geysers, so it never fired.

    The group is found from the serialized references between scripts: climbing from the slot, a parent belongs to the
    group when a script inside the slot points at something else under it, or a script elsewhere under it points into
    the slot. The climb stops at a parent that holds a build slot with no such link to this one (the map's BUILDINGS).
    Instantiating the group's root lets Unity remap every reference inside it. Works on scene slots and on prefabs.
*/
namespace PalaceMod.Builder.Level
{
    internal static class SlotCopy
    {
        internal sealed class Result
        {
            /// <summary>What to name, place and reparent: the slot itself, or the parent it shares with its companions.</summary>
            public GameObject Root;
            public BuildSlot Slot;
            /// <summary>Other build slots in the copy (a tunnel's second door).</summary>
            public List<BuildSlot> Others = [];

            /// <summary>Moves the whole copy so the slot stands at a pose.</summary>
            public void Place(Vector3 pos, Quaternion rot)
            {
                var root = Root.transform;
                var slot = Slot.transform;
                if (root != slot)
                {
                    var turn = rot * Quaternion.Inverse(slot.rotation);
                    root.rotation = turn * root.rotation;
                    root.position += pos - slot.position;
                }
                else root.SetPositionAndRotation(pos, rot);
            }
        }

        /// <summary>Copies a slot and its companions under holder (inactive, so nothing wakes up yet).</summary>
        public static Result Clone(BuildSlot source, Transform holder)
        {
            var group = Group(source);
            var path = PathTo(source.transform, group);
            // The world scale is kept: a group's root may sit under a scaled parent.
            var go = UnityEngine.Object.Instantiate(group.gameObject, holder);
            go.transform.localScale = group.lossyScale;
            go.transform.SetPositionAndRotation(group.position, group.rotation);
            var t = go.transform;
            foreach (int i in path) t = t.GetChild(i);
            // By place: one building has a disabled second slot script on the same object.
            var slot = t.GetComponents<BuildSlot>()[Array.IndexOf(source.GetComponents<BuildSlot>(), source)];
            return new Result { Root = go, Slot = slot, Others = go.GetComponentsInChildren<BuildSlot>(true).Where(s => s.transform != slot.transform).ToList() };
        }

        /// <summary>The object to copy for a slot: itself, or the highest parent that belongs to it (see the file comment).</summary>
        public static Transform Group(BuildSlot slot)
        {
            var best = slot.transform;
            var own = OutRefs(slot.transform, null);
            for (var up = slot.transform.parent; up != null; up = up.parent)
            {
                var others = up.GetComponentsInChildren<BuildSlot>(true).Where(s => !s.transform.IsChildOf(slot.transform)).ToList();
                if (others.Any(o => !Linked(o, slot, own))) break;
                bool linked = own.Any(t => Under(t, up) && !Under(t, best)) ||
                    OutRefs(up, best).Any(t => Under(t, best));
                if (linked) best = up;
            }
            return best;
        }

        /// <summary>Whether another slot is this one's partner: a script in either points at the other (what unlocks what
        /// doesn't count: BuildSlot's own fields are left out).</summary>
        private static bool Linked(BuildSlot other, BuildSlot slot, HashSet<Transform> own) =>
            own.Any(t => Under(t, other.transform)) || OutRefs(other.transform, null).Any(t => Under(t, slot.transform));

        private static bool Under(Transform t, Transform root) => t != null && t.IsChildOf(root);

        private static List<int> PathTo(Transform t, Transform root)
        {
            var path = new List<int>();
            for (; t != root; t = t.parent) path.Add(t.GetSiblingIndex());
            path.Reverse();
            return path;
        }

        // ---- Serialized references ---------------------------------------------------------------------------------

        /// <summary>The transforms that game scripts under root (outside skip) point at.</summary>
        private static HashSet<Transform> OutRefs(Transform root, Transform skip)
        {
            var found = new HashSet<Transform>();
            foreach (var m in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (m == null || skip != null && m.transform.IsChildOf(skip)) continue;
                Walk(m, m.GetType(), found, 0, m is BuildSlot);
            }
            return found;
        }

        private static readonly Dictionary<Type, FieldInfo[]> fields = [];

        /// <summary>The fields Unity saves in a scene: public or [SerializeField], not [NonSerialized]. [HideInInspector]
        /// ones are filled in at runtime in this game and skipped.</summary>
        private static FieldInfo[] Fields(Type t)
        {
            if (fields.TryGetValue(t, out var known)) return known;
            var list = new List<FieldInfo>();
            for (var c = t; c != null && c != typeof(MonoBehaviour) && c != typeof(object); c = c.BaseType)
                foreach (var f in c.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (f.IsNotSerialized || f.IsInitOnly || f.IsDefined(typeof(HideInInspector), true)) continue;
                    if (!f.IsPublic && !f.IsDefined(typeof(SerializeField), true)) continue;
                    if (f.FieldType.IsPrimitive || f.FieldType.IsEnum || f.FieldType == typeof(string)) continue;
                    list.Add(f);
                }
            return fields[t] = list.ToArray();
        }

        private static void Walk(object o, Type type, HashSet<Transform> found, int depth, bool slot = false)
        {
            foreach (var f in Fields(type))
            {
                if (slot && f.Name == "activatorBuilding") continue;
                Value(f.GetValue(o), found, depth);
            }
        }

        private static void Value(object v, HashSet<Transform> found, int depth)
        {
            switch (v)
            {
                case null: return;
                case GameObject go: if (go != null) found.Add(go.transform); return;
                case Component c: if (c != null) found.Add(c.transform); return;
                case UnityEngine.Object: return;   // assets
                case UnityEventBase e:
                    for (int i = 0; i < e.GetPersistentEventCount(); i++) Value(e.GetPersistentTarget(i), found, depth);
                    return;
                case IList list:
                    if (depth > 4) return;
                    foreach (var x in list) Value(x, found, depth + 1);
                    return;
            }
            var t = v.GetType();
            if (depth > 4 || t.IsPrimitive || t.Namespace?.StartsWith("UnityEngine") == true || !t.IsSerializable) return;
            Walk(v, t, found, depth + 1);
        }

        /// <summary>Dev: every slot of a scene that is copied with something beside it.</summary>
        public static string Describe(UnityEngine.SceneManagement.Scene scene)
        {
            var lines = LayoutScene.Slots(scene).Where(s => !LayoutScene.IsCastle(s)).Select(s => (s, g: Group(s))).Where(x => x.g != x.s.transform)
                .Select(x => $"{x.s.name}: copied as \"{x.g.name}\" ({string.Join(", ", x.g.Cast<Transform>().Select(c => c.name))})").ToList();
            return lines.Count == 0 ? "every slot stands alone" : string.Join("\n", lines);
        }
    }
}
