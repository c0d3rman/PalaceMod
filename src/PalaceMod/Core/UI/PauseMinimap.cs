using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace PalaceMod
{
    /// <summary>The pause menu's map and its projection, shared by spawn previews and click-to-teleport.</summary>
    internal static class PauseMinimap
    {
        // The pause menu's minimap: the image that shows the minimap renderer's texture.
        public static RectTransform Find(PauseUILoadoutHelper pause)
        {
            var renderer = MinimapRenderer.instance;
            if (renderer == null || renderer.renderTexture == null) return null;
            foreach (var image in pause.GetComponentsInChildren<RawImage>(true))
                if (image.texture == renderer.renderTexture) return image.rectTransform;
            return null;
        }

        private static readonly AccessTools.FieldRef<MinimapRenderer, Matrix4x4> mapMatrix = AccessTools.FieldRefAccess<MinimapRenderer, Matrix4x4>("worldToRenderTextureMatrix");

        // A world position on the minimap's texture: 0..1 from its bottom left (the matrix gives pixels from the top left).
        public static Vector2 ToTexture(Vector3 world)
        {
            var minimap = MinimapRenderer.instance;
            var pixel = mapMatrix(minimap) * new Vector4(world.x, world.y, world.z, 1f);
            return new Vector2(pixel.x / minimap.renderTexture.width, 1f - pixel.y / minimap.renderTexture.height);
        }

        // The other way round, for a height (the camera is orthographic, so the matrix is linear in x and z).
        public static Vector3 GroundAt(Vector2 uv, float y)
        {
            var minimap = MinimapRenderer.instance;
            var m = mapMatrix(minimap);
            float px = uv.x * minimap.renderTexture.width - m.m01 * y - m.m03;
            float py = (1f - uv.y) * minimap.renderTexture.height - m.m11 * y - m.m13;
            float det = m.m00 * m.m12 - m.m02 * m.m10;
            return new Vector3((px * m.m12 - m.m02 * py) / det, y, (m.m00 * py - px * m.m10) / det);
        }
    }
}
