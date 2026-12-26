using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SpriteStudioExporter
{
    /// <summary>
    /// SpriteStudio 5 has no meshes, only quads whose corners can move. This cuts each mesh sprite into a grid of quads and
    /// moves the shared corners so that the grid follows the mesh. Grids are refined until they follow it within
    /// <see cref="Tolerance"/>, or until the parts a player can hold run out.
    /// </summary>
    public class Ss5MeshTiler
    {
        public const float Tolerance = .5f;             // export pixels
        /// <summary>Corner offsets are whole numbers, so tiles are drawn at 1/8 scale to place corners on 1/8 pixels.</summary>
        public const int Precision = 8;
        private static readonly int[] TileSizes = { 100000, 256, 192, 144, 112, 88, 72, 60, 52, 44, 38, 32, 28, 24, 20, 16 };

        public struct Tile { public int column, row; public RectInt rect; }     // rect in cell pixels from the top left

        /// <summary>One mesh part with the grid chosen for it. Corners are stored row by row, in 1/8 pixels.</summary>
        public class Mesh
        {
            public SsPart part;
            public SsCell cell;
            public Grid grid;
            public float error;
            internal bool[] mask;
            internal int[] inked;                       // summed area table of visible pixels
            internal int level;
            internal readonly List<(int animation, int frame, Vector2[] points)> poses = new List<(int, int, Vector2[])>();
            public readonly Dictionary<(int animation, int frame), Vector2Int[]> corners = new Dictionary<(int, int), Vector2Int[]>();
        }

        public readonly List<Mesh> meshes = new List<Mesh>();
        public int Slots { get; private set; }          // most tiles visible on one frame

        /// <param name="inkOf">Which pixels of a mesh cell are visible, row by row from the top left.</param>
        public Ss5MeshTiler(SsCharacter c, int maxTiles, Func<SsCell, bool[]> inkOf, SsLog log)
        {
            foreach (SsPart part in c.parts.Where(p => p.type == SsPartType.Mesh)) Collect(c, part, inkOf);
            foreach (Mesh m in meshes) Refit(m, 0);
            Slots = Count(null, 0);
            if (Slots > maxTiles) throw new SsExportException($"{c.name} has too many parts for the SS5 player: {Slots} meshes are visible at once and only {maxTiles} parts are left.");
            var open = new HashSet<Mesh>(meshes);
            while (true)
            {
                Mesh worst = open.Where(m => m.error > Tolerance).OrderByDescending(m => m.error).FirstOrDefault();
                if (worst == null) break;
                int next = worst.level + 1;
                if (next >= TileSizes.Length || Count(worst, next) > maxTiles) { open.Remove(worst); continue; }
                Refit(worst, next);
            }
            Slots = Count(null, 0);
            foreach (Mesh m in meshes)
            {
                foreach (var pose in m.poses) m.corners[(pose.animation, pose.frame)] = m.grid.Fit(pose.points).Select(p => new Vector2Int(Mathf.RoundToInt(p.x * Precision), Mathf.RoundToInt(p.y * Precision))).ToArray();
                m.poses.Clear();
                log.Info($"  {m.part.name}: {m.grid.tiles.Length} tiles of about {m.grid.Width(0)}x{m.grid.Height(0)} px, largest difference from the mesh {m.error:0.00} px.");
            }
        }

        private void Collect(SsCharacter c, SsPart part, Func<SsCell, bool[]> inkOf)
        {
            var mesh = new Mesh { part = part };
            for (int a = 0; a < c.animations.Count; a++)
                for (int f = 0; f < c.animations[a].frameCount; f++)
                {
                    SsFrame frame = c.animations[a].frames[part.index][f];
                    if (!frame.visible || frame.cell == null) continue;
                    mesh.cell = frame.cell;             // the extractor does not allow it to change
                    mesh.poses.Add((a, f, SsPoseEvaluator.MeshPoints(c, part, SsPoseEvaluator.Matrices(c, c.animations[a], f))));
                }
            if (mesh.cell == null) return;
            mesh.mask = inkOf(mesh.cell);
            int w = mesh.cell.width, h = mesh.cell.height;
            mesh.inked = new int[(w + 1) * (h + 1)];
            for (int y = 0; y < h; y++)
                for (int x = 0, row = 0; x < w; x++)
                {
                    if (mesh.mask[y * w + x]) row++;
                    mesh.inked[(y + 1) * (w + 1) + x + 1] = mesh.inked[y * (w + 1) + x + 1] + row;
                }
            meshes.Add(mesh);
        }

        private static Grid MakeGrid(Mesh m, int level)
        {
            int w = m.cell.width, h = m.cell.height;
            int Ink(RectInt r)
            {
                int x0 = Mathf.Min(r.xMin, w), x1 = Mathf.Min(r.xMax, w), y0 = Mathf.Min(r.yMin, h), y1 = Mathf.Min(r.yMax, h), s = w + 1;
                return m.inked[y1 * s + x1] - m.inked[y0 * s + x1] - m.inked[y1 * s + x0] + m.inked[y0 * s + x0];
            }
            return new Grid(w, h, TileSizes[level], r => Ink(r) > 0, m.cell.meshPoints);
        }

        private static void Refit(Mesh m, int level)
        {
            m.level = level;
            m.grid = MakeGrid(m, level);
            m.error = m.poses.Max(p => m.grid.Error(m.grid.Fit(p.points), p.points));
        }

        /// <summary>The most tiles on one frame, with one mesh optionally at another level.</summary>
        private int Count(Mesh changed, int level)
        {
            var total = new Dictionary<(int, int), int>();
            foreach (Mesh m in meshes)
            {
                int tiles = m == changed ? MakeGrid(m, level).tiles.Length : m.grid.tiles.Length;
                foreach (var pose in m.poses) { total.TryGetValue((pose.animation, pose.frame), out int n); total[(pose.animation, pose.frame)] = n + tiles; }
            }
            return total.Count == 0 ? 0 : total.Values.Max();
        }

        /// <summary>A grid over a cell, and the least-squares fit of its corners to deformed mesh vertices.</summary>
        public class Grid
        {
            public readonly int[] xs, ys;               // even pixels, so that enlarged cells stay on whole pixels
            public readonly Tile[] tiles;
            private readonly (int corner, float weight)[][] vertices;
            private double[][] factor;                  // banded Cholesky factor of the normal equations
            private readonly int band;
            private readonly Vector2[] rest;

            public int Width(int column) => xs[column + 1] - xs[column];
            public int Height(int row) => ys[row + 1] - ys[row];
            public int Corner(int column, int row) => row * xs.Length + column;

            public Grid(int width, int height, int tileSize, Func<RectInt, bool> hasInk, Vector2[] meshPoints)
            {
                xs = Lines(width, tileSize);
                ys = Lines(height, tileSize);
                var kept = new List<Tile>();
                for (int r = 0; r + 1 < ys.Length; r++)
                    for (int c = 0; c + 1 < xs.Length; c++)
                    {
                        var rect = new RectInt(xs[c], ys[r], Width(c), Height(r));
                        if (hasInk(rect)) kept.Add(new Tile { column = c, row = r, rect = rect });
                    }
                tiles = kept.ToArray();
                band = 2 * xs.Length;
                vertices = meshPoints.Select(Weights).ToArray();
                rest = new Vector2[xs.Length * ys.Length];
                for (int r = 0; r < ys.Length; r++) for (int c = 0; c < xs.Length; c++) rest[Corner(c, r)] = new Vector2(xs[c], ys[r]);
            }

            private static int[] Lines(int length, int size)
            {
                int count = Mathf.Max(1, Mathf.CeilToInt(length / (float)size)), end = (length + 1) / 2;
                return Enumerable.Range(0, count + 1).Select(i => Mathf.RoundToInt(end * i / (float)count) * 2).Distinct().ToArray();
            }

            /// <summary>Corners and weights of a point, for a quad drawn as two triangles split from top right to bottom left.</summary>
            private (int, float)[] Weights(Vector2 p)
            {
                int c = 0, r = 0;
                while (c + 2 < xs.Length && p.x >= xs[c + 1]) c++;
                while (r + 2 < ys.Length && p.y >= ys[r + 1]) r++;
                float u = (p.x - xs[c]) / Width(c), v = (p.y - ys[r]) / Height(r);
                int tl = Corner(c, r), tr = tl + 1, bl = tl + xs.Length, br = bl + 1;
                return u + v <= 1 ? new[] { (tl, 1 - u - v), (tr, u), (bl, v) } : new[] { (br, u + v - 1), (tr, 1 - v), (bl, 1 - u) };
            }

            /// <summary>Corner positions that put the mesh's vertices closest to where they should be.</summary>
            public Vector2[] Fit(Vector2[] points)
            {
                int n = rest.Length;
                if (factor == null) Factor();
                var x = new double[n]; var y = new double[n];
                for (int i = 0; i < points.Length; i++)
                    foreach (var (corner, weight) in vertices[i]) { x[corner] += weight * points[i].x; y[corner] += weight * points[i].y; }
                Solve(x); Solve(y);
                return x.Select((v, i) => new Vector2((float)v, (float)y[i])).ToArray();
            }

            public float Error(Vector2[] corners, Vector2[] points)
            {
                float worst = 0;
                for (int i = 0; i < points.Length; i++)
                {
                    Vector2 sum = Vector2.zero;
                    foreach (var (corner, weight) in vertices[i]) sum += corners[corner] * weight;
                    worst = Mathf.Max(worst, (sum - points[i]).sqrMagnitude);
                }
                return Mathf.Sqrt(worst);
            }

            private void Factor()
            {
                int n = rest.Length;
                factor = Enumerable.Range(0, n).Select(_ => new double[band + 1]).ToArray();      // [i][i - j]
                void Add((int, float)[] terms, double strength)
                {
                    foreach (var (i, a) in terms) foreach (var (j, b) in terms) if (j <= i) factor[i][i - j] += strength * a * b;
                }
                foreach (var v in vertices) Add(v, 1);
                // Corners without vertices continue the surrounding shape. These terms are zero for any straight, turned,
                // scaled or skewed sprite, so they never disturb one.
                const double smooth = 1e-3;
                for (int r = 0; r < ys.Length; r++)
                    for (int c = 0; c < xs.Length; c++)
                    {
                        if (c + 2 < xs.Length) Add(Bend(Corner(c, r), 1, Width(c), Width(c + 1)), smooth);
                        if (r + 2 < ys.Length) Add(Bend(Corner(c, r), xs.Length, Height(r), Height(r + 1)), smooth);
                        if (c + 1 < xs.Length && r + 1 < ys.Length) Add(new[] { (Corner(c, r), 1f), (Corner(c + 1, r), -1f), (Corner(c, r + 1), -1f), (Corner(c + 1, r + 1), 1f) }, smooth);
                    }
                for (int i = 0; i < n; i++)
                    for (int j = Mathf.Max(0, i - band); j <= i; j++)
                    {
                        double sum = factor[i][i - j];
                        for (int k = Mathf.Max(0, i - band); k < j; k++) sum -= factor[i][i - k] * factor[j][j - k];
                        factor[i][i - j] = i == j ? Math.Sqrt(Math.Max(sum, 1e-12)) : sum / factor[j][0];
                    }
            }

            private static (int, float)[] Bend(int first, int step, float a, float b)
            {
                float mean = (a + b) / 2;
                return new[] { (first, mean / a), (first + step, -mean / a - mean / b), (first + 2 * step, mean / b) };
            }

            private void Solve(double[] v)
            {
                for (int i = 0; i < v.Length; i++)
                {
                    for (int k = Mathf.Max(0, i - band); k < i; k++) v[i] -= factor[i][i - k] * v[k];
                    v[i] /= factor[i][0];
                }
                for (int i = v.Length - 1; i >= 0; i--)
                {
                    v[i] /= factor[i][0];
                    for (int k = Mathf.Max(0, i - band); k < i; k++) v[k] -= factor[i][i - k] * v[i];
                }
            }
        }
    }
}
