using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace SpriteStudioExporter
{
    /// <summary>Writes one .ssce per texture, with the sprite rectangles, pivots and meshes.</summary>
    public static class SpriteStudioCellMapWriter
    {
        public static void Write(SsCellMap map, string folder, SpriteStudioVersionProfile profile)
        {
            SpriteStudioXml.Write(Path.Combine(folder, map.name + ".ssce"), "SpriteStudioCellMap", profile.cellMap, x =>
            {
                x.El("name", map.name);
                x.El("exportPath", "");
                x.El("generator", "SpriteStudio");
                x.El("packed", 0);
                x.El("imagePath", map.imageFile);
                x.El("pixelSize", map.width + " " + map.height);
                x.El("overrideTexSettings", 0);
                x.El("wrapMode", "clamp");
                x.El("filterMode", "linear");
                x.El("imagePathAtImport", "");
                x.El("packInfoFilePath", "");
                x.TexturePacking();
                x.El("cells", () =>
                {
                    foreach (SsCell c in map.cells)
                        x.El("cell", () =>
                        {
                            void Points(string name, IEnumerable<Vector2> points) => x.El(name, () => { foreach (Vector2 p in points) x.El("value", SpriteStudioXml.N(p)); });
                            bool mesh = c.meshPoints != null;
                            List<int> outline = mesh ? Outline(c.triangles) : new List<int>();
                            x.El("name", c.name);
                            x.El("pos", c.x + " " + c.y);
                            x.El("size", c.width + " " + c.height);
                            x.El("pivot", SpriteStudioXml.N(c.pivot));
                            x.El("rotated", 0);
                            x.El("orgImageName", "");
                            x.El("posStable", 0);
                            x.El("ismesh", mesh ? 1 : 0);
                            x.El("divtype", mesh ? "polyline" : "unknown");
                            Points("innerPoint", mesh ? c.meshPoints.Where((_, i) => !outline.Contains(i)) : Enumerable.Empty<Vector2>());
                            Points("outerPoint", outline.Select(i => c.meshPoints[i]));
                            Points("meshPointList", mesh ? c.meshPoints : Enumerable.Empty<Vector2>());
                            x.El("meshTriList", () =>
                            {
                                for (int t = 0; mesh && t < c.triangles.Length; t += 3) x.El("value", $"{c.triangles[t]} {c.triangles[t + 1]} {c.triangles[t + 2]}");
                            });
                        });
                });
            });
        }

        /// <summary>The longest boundary loop of the mesh, which SpriteStudio shows as its editable outline.</summary>
        public static List<int> Outline(ushort[] triangles)
        {
            var edges = new HashSet<(int, int)>();
            for (int t = 0; t < triangles.Length; t += 3)
                for (int e = 0; e < 3; e++) edges.Add((triangles[t + e], triangles[t + (e + 1) % 3]));
            var next = edges.Where(e => !edges.Contains((e.Item2, e.Item1))).GroupBy(e => e.Item1).ToDictionary(g => g.Key, g => g.First().Item2);
            var best = new List<int>();
            while (next.Count > 0)
            {
                var loop = new List<int>();
                int at = next.Keys.First();
                while (next.TryGetValue(at, out int to)) { loop.Add(at); next.Remove(at); at = to; }
                if (loop.Count > best.Count) best = loop;
            }
            return best;
        }
    }
}
