using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

/*
    Materials of maps that aren't loaded. The base maps' scenery is all drawn with a handful of materials every level
    has, but a DLC's maps have their own; on another map those are rebuilt here from the player's files: the values and
    keywords as stored, on the game's own shader, found through a loaded material that uses it (GameScan.Shaders).
    They keep their own colours whatever the level's scheme, as they do on their own map.
*/
namespace PalaceMod.Builder.Library
{
    internal static class FileMaterials
    {
        private static readonly Dictionary<(string, long), Material> made = [];
        private static readonly Dictionary<string, Shader> shaders = new(StringComparer.Ordinal);

        /// <summary>The material at a place in the game's files, or null (logged once).</summary>
        public static Material Get(AssetRef at)
        {
            if (at?.File == null || at.PathId == 0) return null;
            if (made.TryGetValue((at.File, at.PathId), out var m)) return m;
            try
            {
                using var file = new AssetFileReader(Path.Combine(SceneryLibrary.DataFolder, at.File));
                m = Make(file.ReadMaterial(at.PathId));
            }
            catch (Exception e) when (e is IOException or InvalidDataException)
            {
                Log.For<BuilderManager>().Warn($"Scenery library: couldn't read the material {at.File}:{at.PathId}: {e.Message}");
            }
            return made[(at.File, at.PathId)] = m;
        }

        private static Material Make(RawMaterial raw)
        {
            string key = $"{raw.ShaderFile}:{raw.ShaderId}";
            if (!shaders.TryGetValue(key, out var shader) || shader == null)
            {
                if (GameContent.Catalog.Shaders.TryGetValue(key, out var users))
                {
                    var names = new HashSet<string>(users, StringComparer.Ordinal);
                    shader = Resources.FindObjectsOfTypeAll<Material>().FirstOrDefault(m => m != null && m.shader != null && names.Contains(m.name))?.shader;
                }
                if (shader == null)
                {
                    // Nothing loaded uses it: the shader all the rock and building materials share is close.
                    shader = SceneryLibrary.LiveMaterial("Mountain")?.shader;
                    Log.For<BuilderManager>().Debug($"Scenery library: no loaded material uses {raw.Name}'s shader ({key}); drawn with {(shader != null ? shader.name : "none")}");
                    if (shader == null) return null;
                }
                else shaders[key] = shader;
            }
            var mat = new Material(shader)
            {
                name = raw.Name + SceneryLibrary.OwnSuffix, hideFlags = HideFlags.DontUnloadUnusedAsset,
                shaderKeywords = raw.Keywords.ToArray(), enableInstancing = raw.Instancing, renderQueue = raw.Queue,
            };
            foreach (var kv in raw.Floats) if (mat.HasProperty(kv.Key)) mat.SetFloat(kv.Key, kv.Value);
            foreach (var kv in raw.Ints) if (mat.HasProperty(kv.Key)) mat.SetInteger(kv.Key, kv.Value);
            foreach (var kv in raw.Colors) if (mat.HasProperty(kv.Key)) mat.SetColor(kv.Key, new Color(kv.Value[0], kv.Value[1], kv.Value[2], kv.Value[3]));
            foreach (var pass in raw.DisabledPasses) mat.SetShaderPassEnabled(pass, false);
            return mat;
        }
    }
}
