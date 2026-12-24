using System.Collections.Generic;
using System.Linq;
using PalaceMod.Builder.Assets;
using UnityEngine;

/*
    The barriers of a docked mover's empty docks (DockedMover): one along each stretch of a dock's edge that meets the
    ground, a wall for the king with a row of posts and a bar to show it. Units don't need it (the graphs end there).
    It belongs to the dock, not the deck, so it stays when the deck is switched off, and it opens when any deck lies
    behind it (a dock two decks share).
*/
namespace PalaceMod.Builder.Logic.Bodies
{
    internal static class DockGates
    {
        internal sealed class Gate
        {
            public GameObject Root;
            public Vector3 Inside;       // a point on the deck's side of the edge
            public bool Closed => Root != null && Root.activeSelf;
            public void Set(bool closed) { if (Root != null && Root.activeSelf != closed) Root.SetActive(closed); }
        }

        private const float Thick = 0.4f, High = 1.6f, PostEvery = 2.5f;

        public static void Build(DockedMover.Dock d, bool visible)
        {
            foreach (var g in d.Gates) if (g.Root != null) Object.Destroy(g.Root);
            d.Gates.Clear();
            foreach (var run in d.Top.Runs)
            {
                var along = run.B - run.A; along.y = 0f;
                float len = along.magnitude;
                float low = Mathf.Min(0f, run.Step), high = Mathf.Max(0f, run.Step);
                var root = new GameObject("PalaceBuilder dock barrier") { layer = Level.LayoutScene.ObstacleLayer };
                var mid = (run.A + run.B) / 2f;
                root.transform.SetPositionAndRotation(new Vector3(mid.x, d.Y, mid.z), Quaternion.LookRotation(along / len, Vector3.up));
                root.transform.SetParent(d.Ghost.transform, true);
                var s = d.Ghost.transform.lossyScale;
                root.transform.localScale = new Vector3(1f / s.x, 1f / s.y, 1f / s.z);
                var c = root.AddComponent<BoxCollider>();
                float bottom = low - 0.3f, top = high + High;
                c.size = new Vector3(Thick, top - bottom, len + 0.6f);
                c.center = new Vector3(0f, (top + bottom) / 2f, 0f);
                if (visible) Look(root.transform, len, run.Step);
                root.SetActive(false);
                d.Gates.Add(new Gate { Root = root, Inside = new Vector3(mid.x, d.Y, mid.z) - run.Outward * 0.5f });
            }
        }

        /// <summary>Posts and a bar, standing on the ground outside the edge.</summary>
        private static void Look(Transform root, float len, float step)
        {
            var parts = AssetVisuals.SceneryParts("mesh:Graveyard Wall Post", out _);
            var mat = parts?.FirstOrDefault().Materials?.FirstOrDefault();
            if (mat == null) return;
            int posts = Mathf.Max(2, Mathf.CeilToInt(len / PostEvery) + 1);
            float inset = Mathf.Min(0.2f, len / 4f);
            for (int i = 0; i < posts; i++)
                Box(root, new Vector3(0f, step + 0.55f, Mathf.Lerp(-len / 2f + inset, len / 2f - inset, i / (posts - 1f))), new Vector3(0.22f, 1.1f, 0.22f), mat);
            Box(root, new Vector3(0f, step + 0.85f, 0f), new Vector3(0.12f, 0.16f, len), mat);
            Box(root, new Vector3(0f, step + 0.45f, 0f), new Vector3(0.12f, 0.16f, len), mat);
        }

        private static void Box(Transform root, Vector3 at, Vector3 size, Material mat)
        {
            // Not on a layer the graphs rasterize: a scan while the barrier is up must not see it.
            var go = new GameObject("PalaceBuilder barrier part") { layer = 0 };
            go.transform.SetParent(root, false);
            go.transform.localPosition = at;
            go.transform.localScale = size;
            go.AddComponent<MeshFilter>().sharedMesh = Walkables.BoxMesh();
            go.AddComponent<MeshRenderer>().sharedMaterial = mat;
        }

        /// <summary>A dock's own rails and ramps are solid for the king only while a deck is there.</summary>
        public static void SetSolid(DockedMover.Dock d, bool on)
        {
            if (d.Top?.Edges == null) return;
            foreach (var c in d.Top.Edges.GetComponentsInChildren<Collider>(true)) c.enabled = on;
        }
    }
}
