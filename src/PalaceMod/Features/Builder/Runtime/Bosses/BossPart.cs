using System.Linq;
using UnityEngine;

namespace PalaceMod.Builder.Bosses
{
    /// <summary>A part of the Construct Colossus lying on the ground: a still copy of the weapon it will mount (its own
    /// map has meshes for these, which no other map loads).</summary>
    internal static class BossPart
    {
        public static TaggedObject Create(BossRig rig, AutoAttack weapon, Vector3 at, out MeshRenderer[] renderers)
        {
            var go = new GameObject(weapon.name);
            go.SetActive(false);
            go.transform.SetParent(rig.transform, false);
            go.transform.position = at;

            var look = Object.Instantiate(weapon.gameObject, go.transform);
            foreach (var c in look.GetComponentsInChildren<Component>(true))
                if (c != null && c is not (Transform or MeshFilter or MeshRenderer)) Object.DestroyImmediate(c);
            look.transform.localScale = weapon.transform.lossyScale;
            look.transform.localRotation = Quaternion.identity;
            look.SetActive(true);
            renderers = look.GetComponentsInChildren<MeshRenderer>(true);

            // The Colossus finds it by the tag of its first list entry; NONE is one nothing else looks for.
            var tagged = go.AddComponent<TaggedObject>();
            tagged.Tags.Add(TagManager.ETag.NONE);
            go.SetActive(true);

            // The copy hangs where the weapon sits on the Colossus's body: set it down.
            var shown = renderers.Where(r => r.enabled && r.gameObject.activeInHierarchy).ToList();
            if (shown.Count > 0)
            {
                var box = shown[0].bounds;
                foreach (var r in shown) box.Encapsulate(r.bounds);
                look.transform.position += new Vector3(at.x - box.center.x, at.y - box.min.y, at.z - box.center.z);
            }
            return tagged;
        }
    }
}
