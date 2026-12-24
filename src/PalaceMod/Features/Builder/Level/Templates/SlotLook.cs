using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using PalaceMod.Builder.Assets;
using PalaceMod.Builder.Logic.Bodies;
using PalaceMod.Builder.Model;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

/*
    The looks of slot templates: a list of models (VisualsDef: scenery, units, imported assets) baked into one mesh with
    one submesh per material, because the game's building has a single main mesh (BuildSlot.mainMesh) that upgrades
    replace. Preview is the same shape as one submesh: the game draws an upgrade's preview with submesh 0 only.
    The meshes are in the slot's own space (x right, y up, z to the front); SlotChassis turns the main mesh to fit.
*/
namespace PalaceMod.Builder.Level.Templates
{
    internal sealed class SlotLook
    {
        public Mesh Mesh, Preview;
        public Material[] Materials;
        public Bounds Bounds;

        private static readonly Dictionary<string, SlotLook> cache = new(StringComparer.Ordinal);
        private static readonly Dictionary<Mesh, Mesh> readable = [];
        private static readonly JsonSerializerSettings Json = new() { NullValueHandling = NullValueHandling.Ignore };

        /// <summary>The look of a list of models, or null when none of them can be drawn. Notes say what's missing.</summary>
        public static SlotLook Get(List<VisualsDef> visuals, PackEntry pack, List<string> notes)
        {
            if (visuals == null || visuals.Count == 0) return null;
            string key = (pack?.Id ?? "") + "\n" + JsonConvert.SerializeObject(visuals, Json);
            if (cache.TryGetValue(key, out var look) && look.Mesh != null) return look;
            look = Bake(visuals, pack, notes);
            if (look != null) cache[key] = look;
            return look;
        }

        /// <summary>Frees the meshes (a scene change: nothing uses them any more).</summary>
        public static void Clear()
        {
            foreach (var l in cache.Values)
            {
                if (l.Mesh != null) Object.Destroy(l.Mesh);
                if (l.Preview != null && l.Preview != l.Mesh) Object.Destroy(l.Preview);
            }
            foreach (var m in readable.Values) if (m != null) Object.Destroy(m);
            cache.Clear();
            readable.Clear();
        }

        private static SlotLook Bake(List<VisualsDef> visuals, PackEntry pack, List<string> notes)
        {
            var byMaterial = new List<(Material Mat, List<CombineInstance> Parts)>();
            var temp = new List<Object>();
            var holder = new GameObject("PalaceBuilder look");
            holder.SetActive(false);
            try
            {
                foreach (var v in visuals)
                {
                    // BodyVisual knows every kind of model reference, the tint and the transforms.
                    var one = new GameObject("model");
                    one.transform.SetParent(holder.transform, false);
                    if (BodyVisual.Build(one, Newtonsoft.Json.Linq.JObject.FromObject(v), pack) is { } note) { notes?.Add(note); continue; }
                    foreach (var f in one.GetComponentsInChildren<MeshFilter>(true))
                    {
                        var mesh = Readable(f.sharedMesh);
                        var mats = f.GetComponent<MeshRenderer>().sharedMaterials;
                        if (mesh == null || mats.Length == 0) { notes?.Add($"{v.Mesh}: its mesh can't be read"); continue; }
                        for (int s = 0; s < mesh.subMeshCount; s++)
                        {
                            if (mesh.GetTopology(s) != MeshTopology.Triangles) continue;
                            var mat = mats[Math.Min(s, mats.Length - 1)];
                            int at = byMaterial.FindIndex(x => x.Mat == mat);
                            if (at < 0) { byMaterial.Add((mat, [])); at = byMaterial.Count - 1; }
                            byMaterial[at].Parts.Add(new CombineInstance { mesh = mesh, subMeshIndex = s, transform = f.transform.localToWorldMatrix });
                        }
                    }
                }
                if (byMaterial.Count == 0) return null;
                var pieces = new List<CombineInstance>();
                foreach (var (_, parts) in byMaterial)
                {
                    var piece = Combine(parts, true);
                    temp.Add(piece);
                    pieces.Add(new CombineInstance { mesh = piece, transform = Matrix4x4.identity });
                }
                var look = new SlotLook { Mesh = Combine(pieces, false), Materials = byMaterial.Select(x => x.Mat).ToArray() };
                look.Preview = pieces.Count == 1 ? look.Mesh : Combine(pieces, true);
                look.Mesh.name = "PalaceBuilder building";
                look.Preview.name = "PalaceBuilder building preview";
                look.Bounds = look.Mesh.bounds;
                return look;
            }
            finally
            {
                foreach (var o in temp) Object.Destroy(o);
                Object.Destroy(holder);
            }
        }

        private static Mesh Combine(List<CombineInstance> parts, bool merge)
        {
            var mesh = new Mesh { indexFormat = parts.Sum(p => (long)p.mesh.vertexCount) > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.CombineMeshes(parts.ToArray(), merge, true, false);
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Mesh Readable(Mesh mesh)
        {
            if (mesh == null || mesh.isReadable) return mesh;
            if (!readable.TryGetValue(mesh, out var copy) || copy == null) readable[mesh] = copy = HostMeshes.Copy(mesh);
            return copy;
        }

        /// <summary>The same look in another space (the main mesh's: the game's building meshes lie on their back).</summary>
        public SlotLook In(Matrix4x4 toLocal)
        {
            string key = "in\n" + toLocal + "\n" + Mesh.GetInstanceID();
            if (cache.TryGetValue(key, out var known) && known.Mesh != null) return known;
            var turned = new SlotLook { Materials = Materials, Bounds = Bounds, Mesh = Turn(Mesh, toLocal) };
            turned.Preview = Preview == Mesh ? turned.Mesh : Turn(Preview, toLocal);
            return cache[key] = turned;
        }

        private static Mesh Turn(Mesh m, Matrix4x4 by)
        {
            var parts = Enumerable.Range(0, m.subMeshCount).Select(i => new CombineInstance { mesh = m, subMeshIndex = i, transform = by }).ToList();
            var t = Combine(parts, false);
            t.name = m.name;
            return t;
        }
    }
}
