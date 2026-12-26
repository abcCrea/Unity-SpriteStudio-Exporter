using System.IO;
using System.Linq;
using UnityEngine;

namespace SpriteStudioExporter
{
    public static class SpriteStudioTextureExporter
    {
        /// <summary>
        /// Copies a source PNG byte for byte. Other formats are re-encoded from the imported texture. Textures with mesh
        /// cells are padded to power-of-two sizes: for any other size Ss6Converter writes mesh texture coordinates in
        /// pixels, which SS6PlayerForCocos2d-x would read as 0..1.
        /// </summary>
        public static void Write(SsCellMap map, string folder, SsLog log)
        {
            string target = Path.Combine(folder, map.imageFile);
            int width = Mathf.NextPowerOfTwo(map.width), height = Mathf.NextPowerOfTwo(map.height);
            bool pad = (width != map.width || height != map.height) && map.cells.Any(c => c.meshPoints != null);
            if (!pad && map.sourcePath != null) { File.Copy(map.sourcePath, target, true); return; }
            Texture2D source = ReadSource(map, log);
            if (pad)
            {
                // Cells are measured from the top left, so space added on the right and at the bottom moves nothing.
                var padded = new Texture2D(width, height, TextureFormat.RGBA32, false);
                padded.SetPixels32(new Color32[width * height]);
                padded.SetPixels32(0, height - map.height, map.width, map.height, source.GetPixels32());
                Object.DestroyImmediate(source);
                source = padded;
                log.Info($"{map.imageFile}: padded with transparent pixels from {map.width}x{map.height} to {width}x{height}, which mesh parts need.");
                map.width = width;
                map.height = height;
            }
            File.WriteAllBytes(target, source.EncodeToPNG());
            Object.DestroyImmediate(source);
        }

        /// <summary>The full-resolution source as a readable texture. The caller destroys it.</summary>
        public static Texture2D ReadSource(SsCellMap map, SsLog log)
        {
            var copy = new Texture2D(map.width, map.height, TextureFormat.RGBA32, false);
            if (map.sourcePath != null) { copy.LoadImage(File.ReadAllBytes(map.sourcePath)); return copy; }
            log.Warn($"{map.name}: the source is not a PNG, so the imported texture was re-encoded.");
            var buffer = RenderTexture.GetTemporary(map.width, map.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            RenderTexture previous = RenderTexture.active;
            Graphics.Blit(map.texture, buffer);
            RenderTexture.active = buffer;
            copy.ReadPixels(new Rect(0, 0, map.width, map.height), 0, 0);
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(buffer);
            return copy;
        }
    }
}
