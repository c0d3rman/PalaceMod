using System;
using System.Collections.Generic;
using System.Linq;
using Pathfinding;
using UnityEngine;
using UnityEngine.Rendering;

/*
    Craaghelm ships some floors and bridges with meshes scripts can't read (SunlessCity_floor, SinkingBridgeCenter):
    drawn, but a graph rescan leaves them out, so any edited level on Sunless City lost its whole floor. Their data is
    still on the graphics card: this reads it back and gives the renderer an identical, readable copy. The base game's
    maps have none.
*/
namespace PalaceMod.Builder.Level
{
    internal static class HostMeshes
    {
        // null: couldn't be read (said once).
        private static readonly Dictionary<Mesh, Mesh> copies = [];

        /// <summary>Makes every mesh the ground graphs are made from readable. Returns how many renderers changed.</summary>
        public static int MakeReadable()
        {
            if (AstarPath.active == null) return 0;
            foreach (var gone in copies.Where(kv => kv.Key == null).ToList())
            {
                copies.Remove(gone.Key);
                if (gone.Value != null) UnityEngine.Object.Destroy(gone.Value);
            }
            int layers = 0, n = 0;
            foreach (var g in AstarPath.active.data.graphs.OfType<RecastGraph>()) layers |= g.collectionSettings.layerMask.value;
            foreach (var f in UnityEngine.Object.FindObjectsOfType<MeshFilter>())
            {
                var mesh = f.sharedMesh;
                if (mesh == null || mesh.isReadable || (layers & (1 << f.gameObject.layer)) == 0) continue;
                if (!copies.TryGetValue(mesh, out var copy)) copies[mesh] = copy = Copy(mesh);
                if (copy == null) continue;
                f.sharedMesh = copy;
                n++;
            }
            if (n > 0) Log.For<BuilderManager>().Debug($"{n} renderers given readable copies of their meshes");
            return n;
        }

        internal static Mesh Copy(Mesh source)
        {
            try
            {
                var copy = new Mesh { name = source.name, indexFormat = source.indexFormat };
                copy.SetVertexBufferParams(source.vertexCount, source.GetVertexAttributes());
                const MeshUpdateFlags quiet = MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices;
                for (int s = 0; s < source.vertexBufferCount; s++)
                {
                    using var buffer = source.GetVertexBuffer(s);
                    var bytes = new byte[buffer.count * buffer.stride];
                    buffer.GetData(bytes);
                    copy.SetVertexBufferData(bytes, 0, 0, bytes.Length, s, quiet);
                }
                using (var buffer = source.GetIndexBuffer())
                {
                    copy.SetIndexBufferParams(buffer.count, source.indexFormat);
                    var bytes = new byte[buffer.count * buffer.stride];
                    buffer.GetData(bytes);
                    if (source.indexFormat == IndexFormat.UInt16)
                    {
                        var indices = new ushort[buffer.count];
                        Buffer.BlockCopy(bytes, 0, indices, 0, bytes.Length);
                        copy.SetIndexBufferData(indices, 0, 0, indices.Length, quiet);
                    }
                    else
                    {
                        var indices = new uint[buffer.count];
                        Buffer.BlockCopy(bytes, 0, indices, 0, bytes.Length);
                        copy.SetIndexBufferData(indices, 0, 0, indices.Length, quiet);
                    }
                }
                copy.subMeshCount = source.subMeshCount;
                for (int i = 0; i < source.subMeshCount; i++) copy.SetSubMesh(i, source.GetSubMesh(i), quiet);
                copy.bounds = source.bounds;
                return copy;
            }
            catch (Exception e)
            {
                Log.For<BuilderManager>().Warn($"The mesh {source.name} can't be read, so pathfinding will miss it: {e.Message}");
                return null;
            }
        }
    }
}
