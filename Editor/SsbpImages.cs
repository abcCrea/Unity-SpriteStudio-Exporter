using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace SpriteStudioExporter
{
    /// <summary>
    /// Finds the PNG files of an .ssbp: first where the file says, then by name alone in the given folders. Copies such as
    /// "atlas (2).png" are tried too. By name, only an image with the size the cells were cut for is taken; when several fit,
    /// the one that leaves the fewest cells empty.
    /// </summary>
    public class SsbpImages
    {
        private readonly Dictionary<string, string> found = new Dictionary<string, string>();

        public SsbpImages(SsbpReader ssbp, params string[] folders)
        {
            folders = folders.Where(f => !string.IsNullOrEmpty(f) && Directory.Exists(f)).Distinct().ToArray();
            foreach (IGrouping<string, SsbpReader.Cell> cells in ssbp.cells.GroupBy(c => c.image))
            {
                string[] exact = folders.Select(f => Path.Combine(f, cells.Key)).Where(File.Exists).ToArray();
                Vector2Int? expected = ExpectedSize(cells);
                found[cells.Key] = exact.FirstOrDefault(p => expected == null || Fits(PngSize(p), expected.Value))
                    ?? folders.Select(f => ByName(f, Path.GetFileNameWithoutExtension(cells.Key), cells.ToArray())).FirstOrDefault(p => p != null)
                    ?? exact.FirstOrDefault();               // resized on purpose
            }
        }

        public string[] Missing => found.Where(f => f.Value == null).Select(f => f.Key).ToArray();

        /// <summary>The file, or null when it was not found.</summary>
        public string Find(string image) => found.TryGetValue(image, out string path) ? path : null;

        private static string ByName(string folder, string name, SsbpReader.Cell[] cells)
        {
            Vector2Int? expected = ExpectedSize(cells);
            string[] fitting = Directory.GetFiles(folder, name + "*.png")
                .Where(p => { string n = Path.GetFileNameWithoutExtension(p); return n.Equals(name, StringComparison.OrdinalIgnoreCase) || n.StartsWith(name + " (", StringComparison.OrdinalIgnoreCase); })
                .OrderBy(p => p.Length).ThenBy(p => p, StringComparer.OrdinalIgnoreCase)
                .Where(p => expected == null || Fits(PngSize(p), expected.Value)).ToArray();
            return fitting.Length < 2 ? fitting.FirstOrDefault() : fitting.OrderBy(p => EmptyCells(p, cells)).First();
        }

        private static int EmptyCells(string path, SsbpReader.Cell[] cells)
        {
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                if (!texture.LoadImage(File.ReadAllBytes(path))) return int.MaxValue;
                Color32[] pixels = texture.GetPixels32();
                int w = texture.width, h = texture.height;
                return cells.Count(c =>
                {
                    int right = Mathf.Min(w, Mathf.RoundToInt(c.uv.z * w)), bottom = Mathf.Min(h, Mathf.RoundToInt(c.uv.w * h));
                    for (int y = Mathf.Max(0, Mathf.RoundToInt(c.uv.y * h)); y < bottom; y++)       // from the top
                        for (int x = Mathf.Max(0, Mathf.RoundToInt(c.uv.x * w)); x < right; x++)
                            if (pixels[(h - 1 - y) * w + x].a > 0) return false;
                    return true;
                });
            }
            finally { UnityEngine.Object.DestroyImmediate(texture); }
        }

        private static bool Fits(Vector2Int size, Vector2Int expected) => Mathf.Abs(size.x - expected.x) <= 2 && Mathf.Abs(size.y - expected.y) <= 2;

        /// <summary>Cells store both their pixels and their part of the texture, which gives the texture size.</summary>
        private static Vector2Int? ExpectedSize(IEnumerable<SsbpReader.Cell> cells)
        {
            SsbpReader.Cell c = cells.Where(x => x.uv.z > x.uv.x && x.uv.w > x.uv.y).OrderByDescending(x => Mathf.Min(x.width, x.height)).FirstOrDefault();
            return c == null ? (Vector2Int?)null : new Vector2Int(Mathf.RoundToInt(c.width / (c.uv.z - c.uv.x)), Mathf.RoundToInt(c.height / (c.uv.w - c.uv.y)));
        }

        private static Vector2Int PngSize(string path)
        {
            var head = new byte[24];
            using (FileStream f = File.OpenRead(path)) if (f.Read(head, 0, 24) < 24) return Vector2Int.zero;
            int At(int i) => head[i] << 24 | head[i + 1] << 16 | head[i + 2] << 8 | head[i + 3];
            return new Vector2Int(At(16), At(20));
        }
    }
}
