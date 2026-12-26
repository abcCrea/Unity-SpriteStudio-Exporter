using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace SpriteStudioExporter
{
    /// <summary>Moves every cell of a character into one power-of-two texture, so the export has a single PNG and cell map.</summary>
    public static class SpriteStudioAtlasBuilder
    {
        public const int MaxSize = 4096;
        private const int Margin = 2;      // real neighbouring pixels kept around a cell, so its edges filter as before

        /// <summary>Writes the atlas and points the cells at it. Returns false, changing nothing, when they do not fit.</summary>
        public static bool Build(SsCharacter c, string folder, SsLog log)
        {
            // Mesh and plain cells of the same sprite share their pixels.
            var groups = c.cellMaps.SelectMany(m => m.cells).GroupBy(x => (x.map, x.source, x.width, x.height)).ToArray();
            Vector2Int[] sizes = groups.Select(g => new Vector2Int(g.Key.width + Margin * 2, g.Key.height + Margin * 2)).ToArray();
            if (!Pack(sizes, MaxSize, out Vector2Int size, out Vector2Int[] places))
            {
                log.Warn($"The sprites do not fit into one {MaxSize}x{MaxSize} atlas, so each source texture is exported separately.");
                return false;
            }
            var atlas = new SsCellMap { name = c.name + "_Atlas", imageFile = c.name + "_Atlas.png", index = 0, width = size.x, height = size.y };
            var pixels = new Color32[size.x * size.y];
            foreach (var byMap in groups.Select((g, i) => (g, i)).GroupBy(e => e.g.Key.map))
            {
                Texture2D texture = SpriteStudioTextureExporter.ReadSource(byMap.Key, log);
                Color32[] source = texture.GetPixels32();
                int width = texture.width, height = texture.height;
                UnityEngine.Object.DestroyImmediate(texture);
                foreach (var (g, i) in byMap)
                {
                    RectInt from = g.Key.source;
                    float stepX = from.width / (float)g.Key.width, stepY = from.height / (float)g.Key.height;
                    for (int y = 0; y < sizes[i].y; y++)
                        for (int x = 0; x < sizes[i].x; x++)
                            pixels[(size.y - 1 - places[i].y - y) * size.x + places[i].x + x] =
                                Average(source, width, height, from.x + (x - Margin) * stepX, from.y + (y - Margin) * stepY, stepX, stepY);
                    foreach (SsCell cell in g)
                    {
                        cell.map = atlas;
                        cell.x = places[i].x + Margin;
                        cell.y = places[i].y + Margin;
                        atlas.cells.Add(cell);
                    }
                }
            }
            var output = new Texture2D(size.x, size.y, TextureFormat.RGBA32, false);
            output.SetPixels32(pixels);
            File.WriteAllBytes(Path.Combine(folder, atlas.imageFile), output.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(output);
            bool shrunk = groups.Any(g => g.Key.width != g.Key.source.width || g.Key.height != g.Key.source.height);
            log.Info($"{atlas.imageFile}: packed {groups.Length} sprites from {c.cellMaps.Count} textures into {size.x}x{size.y} {(shrunk ? "at a smaller size" : "without resizing them")}.");
            c.cellMaps.Clear();
            c.cellMaps.Add(atlas);
            return true;
        }

        /// <summary>The mean of an area measured from the top left, weighted by opacity. An area of one whole pixel returns that pixel.</summary>
        private static Color32 Average(Color32[] source, int width, int height, float left, float top, float w, float h)
        {
            const float tiny = 1e-3f;
            float r = 0, g = 0, b = 0, a = 0, plainR = 0, plainG = 0, plainB = 0, inside = 0;
            for (int y = Mathf.Max(0, Mathf.FloorToInt(top + tiny)); y < Mathf.Min(height, top + h - tiny); y++)
                for (int x = Mathf.Max(0, Mathf.FloorToInt(left + tiny)); x < Mathf.Min(width, left + w - tiny); x++)
                {
                    float share = (Mathf.Min(x + 1, left + w) - Mathf.Max(x, left)) * (Mathf.Min(y + 1, top + h) - Mathf.Max(y, top));
                    Color32 p = source[(height - 1 - y) * width + x];
                    float weight = share * p.a;
                    r += p.r * weight; g += p.g * weight; b += p.b * weight; a += weight;
                    plainR += p.r * share; plainG += p.g * share; plainB += p.b * share; inside += share;
                }
            if (inside <= 0) return default;
            byte Whole(float v) => (byte)Mathf.Clamp(Mathf.RoundToInt(v), 0, 255);
            // Transparent pixels keep a color too, so that filtering does not darken the edges beside them.
            return a > 0 ? new Color32(Whole(r / a), Whole(g / a), Whole(b / a), Whole(a / (w * h)))
                : new Color32(Whole(plainR / inside), Whole(plainG / inside), Whole(plainB / inside), 0);
        }

        /// <summary>Finds the smallest power-of-two size that holds all rectangles. Places are measured from the top left.</summary>
        public static bool Pack(Vector2Int[] sizes, int maxSize, out Vector2Int size, out Vector2Int[] places)
        {
            var orders = new Func<Vector2Int, int>[] { s => s.y, s => s.x * s.y, s => Mathf.Max(s.x, s.y), s => s.x };
            long area = sizes.Sum(s => (long)s.x * s.y);
            var candidates = new List<Vector2Int>();
            for (int w = 32; w <= maxSize; w *= 2)
                for (int h = 32; h <= maxSize; h *= 2)
                    if ((long)w * h >= area) candidates.Add(new Vector2Int(w, h));
            foreach (Vector2Int candidate in candidates.OrderBy(v => (long)v.x * v.y).ThenBy(v => Mathf.Max(v.x, v.y)).ThenByDescending(v => v.x))
                foreach (Func<Vector2Int, int> order in orders)
                {
                    places = Skyline(sizes, Enumerable.Range(0, sizes.Length).OrderByDescending(i => order(sizes[i])), candidate);
                    if (places == null) continue;
                    size = candidate;
                    return true;
                }
            size = default; places = null;
            return false;
        }

        /// <summary>Puts each rectangle where its lower edge ends up highest, tracking the filled height of every column.</summary>
        private static Vector2Int[] Skyline(Vector2Int[] sizes, IEnumerable<int> order, Vector2Int bounds)
        {
            var places = new Vector2Int[sizes.Length];
            var line = new List<(int x, int y, int width)> { (0, 0, bounds.x) };
            foreach (int i in order)
            {
                Vector2Int s = sizes[i];
                var best = new Vector2Int(-1, int.MaxValue);
                for (int n = 0; n < line.Count && line[n].x + s.x <= bounds.x; n++)
                {
                    int top = 0;
                    for (int k = n; k < line.Count && line[k].x < line[n].x + s.x; k++) top = Mathf.Max(top, line[k].y);
                    if (top + s.y <= bounds.y && top < best.y) best = new Vector2Int(line[n].x, top);
                }
                if (best.x < 0) return null;
                places[i] = best;
                int right = best.x + s.x;
                var next = new List<(int x, int y, int width)>();
                foreach (var part in line)
                {
                    if (part.x == best.x) next.Add((best.x, best.y + s.y, s.x));
                    int from = part.x >= best.x && part.x < right ? right : part.x, to = part.x + part.width;
                    if (to > from) next.Add((from, part.y, to - from));
                }
                line = next;
            }
            return places;
        }
    }
}
