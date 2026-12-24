using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using PalaceMod.Builder.Level;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

/*
    The cross-map scenery library: every scenery mesh of every map, placeable on any map.

    What there is comes from GameContent. A mesh is read from the player's own install (Application.dataPath,
    AssetFileReader) the first time it's needed, copied into a new readable Mesh and kept for the game session; nothing
    is shipped with the mod or written to the game's files. Each is drawn with the loaded level's own material of the
    same name (the FlatKit materials that ColorAndLightManager recolours per level), so library props take the host
    map's colours; a material only its own map has is rebuilt from the files (FileMaterials). An entry that can't be
    read is hidden from the browser and logged once; a level that uses it gets the usual "no scenery" warning. A DLC's
    scenery is only listed and drawn for a player who has the DLC.

    Resolution of a prop base "mesh:<name>[@Map]": the host scene's own scenery first (so levels made before the
    library look the same), then the library.
*/
namespace PalaceMod.Builder.Library
{
    internal static class SceneryLibrary
    {
        /// <summary>Marks a material this library made, so a map's own of that name is never mistaken for it.</summary>
        internal const string OwnSuffix = " (PalaceMod)";

        private static readonly Dictionary<string, Mesh> meshes = new(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> failed = new(StringComparer.Ordinal);
        private static readonly Dictionary<string, AssetFileReader> open = new(StringComparer.Ordinal);
        private static float openUntil;

        private static PalaceMod.Log Log => PalaceMod.Log.For<BuilderManager>();

        /// <summary>Everything the game has, including what this player can't use; Available is what they can.</summary>
        public static SceneryCatalog Catalog => GameContent.Catalog;

        public static IEnumerable<SceneryEntry> Available => Catalog.Meshes.Where(m => GameContent.Has(m.Dlc) && !failed.ContainsKey(m.Ref));

        public static IReadOnlyDictionary<string, string> Failed => failed;

        /// <summary>An entry's mesh, read from the install the first time it's needed. Null if it can't be used (Failed
        /// says why, logged once).</summary>
        public static Mesh MeshOf(SceneryEntry entry)
        {
            if (entry == null || failed.ContainsKey(entry.Ref)) return null;
            if (meshes.TryGetValue(entry.Ref, out var m) && m != null) return m;
            if (!GameContent.Has(entry.Dlc)) return null;
            try
            {
                var raw = Reader(entry.File).ReadMesh(entry.PathId);
                // The catalogue is of these very files; a mesh that isn't the one it saw is never drawn in its place.
                if (raw.Name != entry.Name || Fnv.Of(raw) != entry.Hash) throw new InvalidDataException($"object {entry.PathId} is another mesh (\"{raw.Name}\"): the game's files changed while it ran");
                return meshes[entry.Ref] = ToMesh(raw);
            }
            catch (Exception e)
            {
                failed[entry.Ref] = e.Message;
                Log.Warn($"Scenery library: \"{entry.Ref}\" ({entry.File}:{entry.PathId}) can't be used: {e.Message}");
                return null;
            }
        }

        /// <summary>The files read lately stay open for a few seconds: a gallery asks for hundreds of meshes in a row.</summary>
        private static AssetFileReader Reader(string file)
        {
            openUntil = Time.unscaledTime + 3f;
            if (!open.TryGetValue(file, out var r)) open[file] = r = new AssetFileReader(Path.Combine(DataFolder, file));
            return r;
        }

        /// <summary>Closes the files once they've been idle; called every frame.</summary>
        public static void Tick()
        {
            if (open.Count == 0 || Time.unscaledTime < openUntil) return;
            foreach (var r in open.Values) r.Dispose();
            open.Clear();
        }

        /// <summary>Where the player's game keeps its asset files: Thronefall_Data on Windows and Linux
        /// (Application.dataPath), Contents/Resources/Data inside the app on a Mac (dataPath is Contents there).</summary>
        internal static string DataFolder
        {
            get
            {
                string data = Application.dataPath;
                string mac = Path.Combine(data, "Resources", "Data");
                return File.Exists(Path.Combine(data, "globalgamemanagers")) || !Directory.Exists(mac) ? data : mac;
            }
        }

        /// <summary>A readable Mesh with the raw buffers copied in as they are.</summary>
        internal static Mesh ToMesh(RawMesh raw)
        {
            var mesh = new Mesh { name = raw.Name, hideFlags = HideFlags.DontUnloadUnusedAsset };
            try
            {
                var used = raw.Channels.Select((c, i) => (c, i)).Where(x => x.c.Dimension > 0).ToList();
                var attrs = used.Select(x => new VertexAttributeDescriptor((VertexAttribute)x.i, (VertexAttributeFormat)x.c.Format, x.c.Dimension, x.c.Stream)).ToArray();
                mesh.SetVertexBufferParams(raw.VertexCount, attrs);
                var streams = raw.Streams();
                foreach (var (c, i) in used)
                {
                    int offset = mesh.GetVertexAttributeOffset((VertexAttribute)i);
                    if (offset != c.Offset) throw new InvalidDataException($"attribute {(VertexAttribute)i} is at {offset} here, {c.Offset} in the file");
                }
                for (int s = 0; s < streams.Length; s++)
                {
                    if (streams[s].stride == 0) continue;
                    if (mesh.GetVertexBufferStride(s) != streams[s].stride) throw new InvalidDataException($"stream {s} stride {mesh.GetVertexBufferStride(s)}, {streams[s].stride} in the file");
                    mesh.SetVertexBufferData(raw.VertexData, streams[s].offset, 0, streams[s].stride * raw.VertexCount, s, MeshUpdateFlags.DontRecalculateBounds);
                }

                int indexSize = raw.Index32 ? 4 : 2;
                int indexCount = raw.IndexBuffer.Length / indexSize;
                mesh.SetIndexBufferParams(indexCount, raw.Index32 ? IndexFormat.UInt32 : IndexFormat.UInt16);
                if (raw.Index32)
                {
                    var idx = new int[indexCount];
                    Buffer.BlockCopy(raw.IndexBuffer, 0, idx, 0, indexCount * 4);
                    mesh.SetIndexBufferData(idx, 0, 0, indexCount, MeshUpdateFlags.DontRecalculateBounds);
                }
                else
                {
                    var idx = new ushort[indexCount];
                    Buffer.BlockCopy(raw.IndexBuffer, 0, idx, 0, indexCount * 2);
                    mesh.SetIndexBufferData(idx, 0, 0, indexCount, MeshUpdateFlags.DontRecalculateBounds);
                }

                mesh.subMeshCount = raw.SubMeshes.Count;
                for (int i = 0; i < raw.SubMeshes.Count; i++)
                {
                    var sm = raw.SubMeshes[i];
                    mesh.SetSubMesh(i, new SubMeshDescriptor((int)(sm.FirstByte / indexSize), (int)sm.IndexCount, (MeshTopology)sm.Topology)
                    {
                        baseVertex = (int)sm.BaseVertex,
                        firstVertex = (int)sm.FirstVertex,
                        vertexCount = (int)sm.VertexCount,
                        bounds = new Bounds(new Vector3(sm.Center[0], sm.Center[1], sm.Center[2]), 2f * new Vector3(sm.Extent[0], sm.Extent[1], sm.Extent[2])),
                    }, MeshUpdateFlags.DontRecalculateBounds);
                }
                mesh.RecalculateBounds();
                return mesh;
            }
            catch
            {
                UnityEngine.Object.Destroy(mesh);
                throw;
            }
        }

        // ---- Materials ---------------------------------------------------------------------------------------------

        private static int materialScene = -1;
        private static readonly Dictionary<string, Material> materials = new(StringComparer.Ordinal);
        private static readonly Dictionary<string, float> missing = new(StringComparer.Ordinal);

        /// <summary>The loaded level's material by name: ColorAndLightManager's (the ones it recolours) first, then any
        /// loaded material of that name. Null if the level has none.</summary>
        public static Material LiveMaterial(string name)
        {
            int scene = SceneManager.GetActiveScene().handle;
            if (scene != materialScene)
            {
                materials.Clear();
                missing.Clear();
                materialScene = scene;
                var light = UnityEngine.Object.FindObjectOfType<ColorAndLightManager>();
                if (light != null)
                    foreach (var f in typeof(ColorAndLightManager).GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public))
                        if (f.FieldType == typeof(Material) && f.GetValue(light) is Material m && m != null && !materials.ContainsKey(m.name))
                            materials[m.name] = m;
            }
            if (name == null) return null;
            if (materials.TryGetValue(name, out var found) && found != null) return found;
            // Looking through everything loaded is slow, and a gallery asks for the same missing name again and again.
            if (missing.TryGetValue(name, out float until) && Time.unscaledTime < until) return null;
            found = Resources.FindObjectsOfTypeAll<Material>().FirstOrDefault(m => m != null && m.name == name);
            if (found != null) materials[name] = found;
            else missing[name] = Time.unscaledTime + 5f;
            return found;
        }

        /// <summary>A placeable base for a library entry in the loaded level, or null (why says what's missing).</summary>
        public static PropBase BaseOf(SceneryEntry entry, out string why)
        {
            why = null;
            if (!GameContent.Has(entry.Dlc)) { why = Dlc.Missing(entry.Ref, entry.Dlc); return null; }
            var mesh = MeshOf(entry);
            if (mesh == null) { why = failed.TryGetValue(entry.Ref, out var f) ? f : "not loaded"; return null; }
            var mats = new Material[Math.Max(1, mesh.subMeshCount)];
            for (int i = 0; i < mats.Length; i++)
            {
                string name = i < entry.Materials.Count ? entry.Materials[i] : entry.Materials.LastOrDefault();
                // A material this level doesn't load is rebuilt from the files, or falls back to the rock material, which
                // every level recolours.
                mats[i] = LiveMaterial(name) ?? FileMaterials.Get(i < entry.MaterialRefs.Count ? entry.MaterialRefs[i] : entry.MaterialRefs.LastOrDefault()) ?? LiveMaterial("Mountain");
                if (mats[i] == null) { why = $"no material \"{name}\" in this level"; return null; }
            }
            var u = entry.Upright;
            var s = entry.Scale;
            return new PropBase
            {
                Id = entry.Ref,
                Name = entry.Name.Replace('_', ' ').Trim(),
                Mesh = mesh,
                Materials = mats,
                Upright = u != null && u.Length == 4 ? new Quaternion(u[0], u[1], u[2], u[3]).normalized : Quaternion.identity,
                Scale = s != null && s.Length == 3 ? new Vector3(s[0], s[1], s[2]) : Vector3.one,
                Count = 0,
            };
        }

        // ---- Resolution --------------------------------------------------------------------------------------------

        private static int hostScene = -1, hostFrame = -1;
        private static Dictionary<string, PropBase> hostBases = [];

        /// <summary>A prop base for "mesh:&lt;name&gt;[@Map]" in a loaded scene: the host's own scenery first, then the
        /// library. Null if neither has it.</summary>
        public static PropBase Resolve(Scene scene, string baseRef) => Resolve(scene, baseRef, out _);

        public static PropBase Resolve(Scene scene, string baseRef, out string why)
        {
            why = null;
            if (!SceneryCatalog.TryParseRef(baseRef, out var name, out var map, out var hash)) { why = "not a \"mesh:<name>\" ref"; return null; }
            if (hash == null && OnHost(scene, map))
            {
                var host = HostBases(scene);
                if (host.TryGetValue(SceneryCatalog.Prefix + name, out var b)) return b;
            }
            // A plain name on a DLC's map means that map's own mesh before any other's.
            var entry = (map == null ? Catalog.Find($"{SceneryCatalog.Prefix}{name}@{scene.name}") : null) ?? Catalog.Find(baseRef);
            if (entry == null) { why = "not on this map or in the library"; return null; }
            return BaseOf(entry, out why);
        }

        /// <summary>Whether Resolve takes this ref from the host's own scenery (not the library).</summary>
        public static bool IsHostMesh(Scene scene, string baseRef)
        {
            if (!SceneryCatalog.TryParseRef(baseRef, out var name, out var map, out var hash) || hash != null) return false;
            if (!OnHost(scene, map)) return false;
            return HostBases(scene).ContainsKey(SceneryCatalog.Prefix + name);
        }

        /// <summary>Whether a ref's "@Map" is the loaded map (or it has none). One with a fingerprint says which of
        /// several meshes of a name it means, which the scene's objects can't tell.</summary>
        private static bool OnHost(Scene scene, string map) => map == null || map == scene.name || map == SceneryCatalog.Short(scene.name);

        /// <summary>The host's scenery by id, cached for the frame (LayoutScene.Props walks every mesh in the scene).</summary>
        private static Dictionary<string, PropBase> HostBases(Scene scene)
        {
            if (!scene.IsValid()) return [];
            if (scene.handle != hostScene || Time.frameCount != hostFrame)
            {
                hostScene = scene.handle;
                hostFrame = Time.frameCount;
                hostBases = LayoutScene.Props(scene).GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.First());
            }
            return hostBases;
        }
    }
}
