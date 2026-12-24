using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using PalaceMod.Builder.Editor;
using PalaceMod.Builder.Logic.Bodies;
using PalaceMod.Builder.Model;
using PalaceMod.Builder.Model.Logic;
using PalaceMod.Builder.Studio.Entities;
using UnityEngine;

/*
    A slot template's look for the editors, built from the same models the runtime bakes (BodyVisual): on the building
    editor's stage with its footprint and front marked, and in the Level Studio as the placed building's stand-in.
*/
namespace PalaceMod.Builder.Studio.Buildings
{
    internal static class BuildingLook
    {
        private static readonly Color Front = new(0.96f, 0.82f, 0.35f);

        /// <summary>The building at a level (0: not built yet) with the parts standing then. The caller owns the object;
        /// note: what couldn't be drawn, or null.</summary>
        public static GameObject Build(SlotTemplateDef t, DesignPack pack, int level, IReadOnlyList<int> picks, bool marks, out string note)
        {
            var root = new GameObject("PalaceBuilder building preview");
            root.transform.position = new Vector3(0f, -5000f, 0f);
            var entry = pack != null ? BuilderServices.Packs?.Find(pack.Id) : null;
            note = null;
            var look = level < 1 ? t.Empty?.Visual : SlotTemplates.Gone(t, level, picks) ? null : SlotTemplates.Look(t, level, picks);
            foreach (var v in look ?? []) note = Model(root, v, entry, Vector3.zero, 0f) ?? note;
            foreach (int i in SlotTemplates.Parts(t, level, picks))
            {
                var part = t.Parts[i];
                var at = part.Offset is { Length: 3 } o ? new Vector3(o[0], o[1], o[2]) : Vector3.zero;
                if (pack?.FindEntity(part.Entity)?.Visual is { } v) note = Model(root, v, entry, at, part.RotY ?? 0f) ?? note;
            }
            if (marks) Marks(root, t);
            return root;
        }

        /// <summary>The scale that makes a model <paramref name="size"/> metres at its longest, as it's drawn; null (its own
        /// scale) when it's no longer than <paramref name="above"/>, or can't be drawn.</summary>
        public static float? FitScale(string mesh, DesignPack pack, float size, float above)
        {
            var root = new GameObject("PalaceBuilder measure");
            root.transform.position = new Vector3(0f, -5000f, 0f);
            try
            {
                if (Model(root, new VisualsDef { Mesh = mesh }, pack != null ? BuilderServices.Packs?.Find(pack.Id) : null, Vector3.zero, 0f) != null) return null;
                var b = BodyVisual.Bounds(root).size;
                float big = Mathf.Max(b.x, b.y, b.z);
                return big <= 0.01f || big <= above ? null : Mathf.Round(size / big * 1000f) / 1000f;
            }
            finally { Object.DestroyImmediate(root); }
        }

        private static string Model(GameObject root, VisualsDef v, PackEntry entry, Vector3 at, float yaw)
        {
            var one = new GameObject("model");
            one.transform.SetParent(root.transform, false);
            one.transform.SetLocalPositionAndRotation(at, Quaternion.Euler(0f, yaw, 0f));
            return BodyVisual.Build(one, JObject.FromObject(v), entry);
        }

        private static void Marks(GameObject root, SlotTemplateDef t)
        {
            var g = new GameObject("Marks");
            g.transform.SetParent(root.transform, false);
            var size = Size(root, t);
            float x = size.x / 2f, z = size.y / 2f;
            Line(g, "Footprint", t.Body?.Solid == false ? EntityLook.BodyColor : EntityLook.SolidColor, [new(-x, 0.04f, -z), new(x, 0.04f, -z), new(x, 0.04f, z), new(-x, 0.04f, z)], true);
            Line(g, "Front", Front, [new(-0.6f, 0.04f, z + 0.3f), new(0f, 0.04f, z + 1.1f), new(0.6f, 0.04f, z + 0.3f)], false);
        }

        private static void Line(GameObject g, string name, Color c, Vector3[] pts, bool loop) => EntityLook.Line(g, name, c, pts, loop, 0.05f);

        /// <summary>The ground it takes: its own box, else its look's.</summary>
        private static Vector2 Size(GameObject root, SlotTemplateDef t)
        {
            if (t.Body?.Box is { Length: 2 } box) return new Vector2(box[0], box[1]);
            var b = new Bounds();
            bool any = false;
            foreach (var r in root.GetComponentsInChildren<MeshRenderer>()) { if (any) b.Encapsulate(r.bounds); else b = r.bounds; any = true; }
            return any ? new Vector2(Mathf.Clamp(b.size.x, 1f, 40f), Mathf.Clamp(b.size.z, 1f, 40f)) : new Vector2(3f, 3f);
        }
    }
}
