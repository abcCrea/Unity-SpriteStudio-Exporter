using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

namespace SpriteStudioExporter
{
    /// <summary>
    /// Writes .ssbp version 4, the only version SS5PlayerForCocos2d-x reads. No official converter does this from an SS6
    /// project, so the layout and conventions follow the source of the official Ss5Converter and of the player.
    /// </summary>
    public class Ss5SsbpWriter
    {
        /// <summary>The player asserts that an animation has fewer than PART_VISIBLE_MAX (512) parts.</summary>
        public const int MaxParts = 511;
        public const string TileMark = "_tile";          // cell names of tiles are mesh cell + mark + number

        [Flags]
        private enum Flag
        {
            Invisible = 1, Cell = 1 << 3, X = 1 << 4, Y = 1 << 5, Rotation = 1 << 11, ScaleX = 1 << 12, ScaleY = 1 << 13, Opacity = 1 << 14,
            Color = 1 << 15, Corners = 1 << 16, UScale = 1 << 22, VScale = 1 << 23
        }

        private const int NormalPart = 1, MultiplyColor = 1, WholeQuad = 16, TextData = 8;

        private readonly SsCharacter c;
        private readonly Ss5MeshTiler tiler;
        private readonly Dictionary<SsCell, int> cells = new Dictionary<SsCell, int>();      // for a mesh, its first tile
        private readonly Dictionary<string, Block> strings = new Dictionary<string, Block>();
        private readonly List<Block> blocks = new List<Block>();

        private Ss5SsbpWriter(SsCharacter c, Ss5MeshTiler tiler) { this.c = c; this.tiler = tiler; }

        /// <summary>Writes NAME.ssbp and its images into a folder. The images are read from the folder of the SS6 project.</summary>
        public static string Write(SsCharacter c, string imageFolder, string folder, int maxParts, SsLog log)
        {
            Directory.CreateDirectory(folder);
            Dictionary<SsCell, bool[]> ink = WriteImages(c, imageFolder, folder, log);
            var tiler = new Ss5MeshTiler(c, maxParts - c.parts.Count, cell => ink[cell], log);
            string path = Path.Combine(folder, c.name + ".ssbp");
            File.WriteAllBytes(path, new Ss5SsbpWriter(c, tiler).Build());
            log.Info($"SS5: {c.parts.Count} parts and up to {tiler.Slots} mesh tiles, {c.parts.Count + tiler.Slots} of {maxParts} allowed parts.");
            if (c.parts.Count + tiler.Slots > maxParts) throw new SsExportException($"{c.name} needs {c.parts.Count} parts, more than SS5 Max Parts allows.");
            float worst = tiler.meshes.Select(m => m.error).DefaultIfEmpty(0).Max();
            if (worst > 1) log.Warn($"SS5: bent meshes differ from Unity by up to {worst:0.0} px, because more tiles would exceed SS5 Max Parts.");
            return path;
        }

        // ---- Images ----

        /// <summary>A tile shows its whole rectangle, so pixels outside a mesh's triangles are cleared.</summary>
        private static Dictionary<SsCell, bool[]> WriteImages(SsCharacter c, string imageFolder, string folder, SsLog log)
        {
            var ink = new Dictionary<SsCell, bool[]>();
            foreach (SsCellMap map in c.cellMaps)
            {
                string source = Path.Combine(imageFolder, map.imageFile), target = Path.Combine(folder, map.imageFile);
                SsCell[] meshes = map.cells.Where(x => x.meshPoints != null).ToArray();
                if (meshes.Length == 0) { File.Copy(source, target, true); continue; }
                var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                texture.LoadImage(File.ReadAllBytes(source));
                Color32[] pixels = texture.GetPixels32();
                int width = texture.width, height = texture.height;
                foreach (SsCell cell in meshes)
                {
                    const int margin = 1;                // tiles have even sizes and can reach one pixel further
                    bool[] inside = Cover(cell);
                    var area = new RectInt(cell.x - margin, cell.y - margin, cell.width + margin * 2, cell.height + margin * 2);
                    bool shared = map.cells.Any(o => o != cell && new RectInt(o.x, o.y, o.width, o.height).Overlaps(area));
                    if (shared) log.Warn($"SS5: {cell.name} shares its image area with another sprite, whose pixels may show at its edges. Turn on Single Atlas to avoid this.");
                    for (int y = -margin; y < cell.height + margin; y++)
                        for (int x = -margin; x < cell.width + margin; x++)
                        {
                            int px = cell.x + x, py = height - 1 - cell.y - y;
                            if (px < 0 || py < 0 || px >= width || py >= height) continue;
                            bool within = x >= 0 && y >= 0 && x < cell.width && y < cell.height, covered = within && inside[y * cell.width + x];
                            if (!covered && !shared) pixels[py * width + px].a = 0;
                            if (within) inside[y * cell.width + x] = covered && pixels[py * width + px].a > 0;
                        }
                    ink[cell] = inside;
                }
                texture.SetPixels32(pixels);
                File.WriteAllBytes(target, texture.EncodeToPNG());
                UnityEngine.Object.DestroyImmediate(texture);
            }
            return ink;
        }

        /// <summary>Pixels of a cell that its triangles touch, with one pixel to spare for smooth edges.</summary>
        private static bool[] Cover(SsCell cell)
        {
            var inside = new bool[cell.width * cell.height];
            for (int t = 0; t < cell.triangles.Length; t += 3)
            {
                Vector2 a = cell.meshPoints[cell.triangles[t]], b = cell.meshPoints[cell.triangles[t + 1]], d = cell.meshPoints[cell.triangles[t + 2]];
                float side = (b.x - a.x) * (d.y - a.y) - (b.y - a.y) * (d.x - a.x);
                if (side == 0) continue;
                if (side < 0) (b, d) = (d, b);
                float Distance(Vector2 p, Vector2 q, Vector2 at) { Vector2 e = (q - p).normalized; return e.x * (at.y - p.y) - e.y * (at.x - p.x); }
                Vector2 min = Vector2.Min(a, Vector2.Min(b, d)) - Vector2.one * 2, max = Vector2.Max(a, Vector2.Max(b, d)) + Vector2.one;
                for (int y = Mathf.Max(0, (int)min.y); y <= Mathf.Min(cell.height - 1, max.y); y++)
                    for (int x = Mathf.Max(0, (int)min.x); x <= Mathf.Min(cell.width - 1, max.x); x++)
                    {
                        var p = new Vector2(x + .5f, y + .5f);
                        if (Distance(a, b, p) >= -1 && Distance(b, d, p) >= -1 && Distance(d, a, p) >= -1) inside[y * cell.width + x] = true;
                    }
            }
            return inside;
        }

        // ---- File layout ----

        /// <summary>A piece of the file. Offsets to other pieces are filled in once every piece has its place.</summary>
        private class Block
        {
            public readonly List<byte> bytes = new List<byte>();
            public readonly List<(int at, Block target)> offsets = new List<(int, Block)>();
            public int place;
            public void Short(int v) { bytes.Add((byte)v); bytes.Add((byte)(v >> 8)); }
            public void Int(int v) { Short(v); Short(v >> 16); }
            public void Float(float v) => bytes.AddRange(BitConverter.GetBytes(v));
            public void Offset(Block target) { if (target != null) offsets.Add((bytes.Count, target)); Int(0); }
        }

        private Block New() { var b = new Block(); blocks.Add(b); return b; }

        private Block Text(string text)
        {
            if (strings.TryGetValue(text, out Block b)) return b;
            strings[text] = b = New();
            b.bytes.AddRange(Encoding.ASCII.GetBytes(text));
            b.bytes.Add(0);
            return b;
        }

        private byte[] Build()
        {
            Block project = New(), cellData = New(), packs = New();
            int cellCount = WriteCells(cellData);
            project.Int(0x42505353); project.Int(SsbpReader.LegacyVersion); project.Int(0);
            project.Int(0);                              // no image folder: the player uses the .ssbp's own
            project.Offset(cellData); project.Offset(packs); project.Offset(New());       // no effects
            project.Short(cellCount); project.Short(c.Packs.Count()); project.Short(0);

            Block parts = New();                         // every pack has the same parts
            foreach (var pack in c.Packs)
            {
                Block animations = New();
                packs.Offset(Text(pack.name)); packs.Offset(parts); packs.Offset(animations);
                packs.Short(PartCount); packs.Short(pack.animations.Length);
                foreach (SsAnimation a in pack.animations) WriteAnimation(animations, c.animations.IndexOf(a));
            }
            for (int i = 0; i < PartCount; i++)
            {
                SsPart part = i < c.parts.Count ? c.parts[i] : null;
                parts.Offset(Text(part?.name ?? "MeshTile_" + (i - c.parts.Count + 1)));
                parts.Short(i); parts.Short(part?.parent ?? 0);
                parts.Short(part == null || part.type == SsPartType.Normal ? NormalPart : 0);
                parts.Short(0); parts.Short(0); parts.Short(0);                          // no collision, normal blending
                // The player reads these without checking for a missing offset, so they must point at an empty text.
                for (int k = 0; k < 3; k++) parts.Offset(Text(""));
            }

            int length = 0;
            foreach (Block b in blocks) { b.place = length; length = (length + b.bytes.Count + 3) & ~3; }
            var file = new byte[length];
            foreach (Block b in blocks)
            {
                b.bytes.CopyTo(file, b.place);
                foreach (var (at, target) in b.offsets) BitConverter.GetBytes(target.place).CopyTo(file, b.place + at);
            }
            return file;
        }

        private int PartCount => c.parts.Count + tiler.Slots;

        private int WriteCells(Block data)
        {
            int count = 0;
            foreach (SsCellMap map in c.cellMaps)
            {
                Block mapData = New();
                mapData.Offset(Text(map.name)); mapData.Offset(Text(map.imageFile));
                mapData.Short(c.cellMaps.IndexOf(map)); mapData.Short(0); mapData.Short(1); mapData.Short(0);     // clamp, linear
                int inMap = 0;
                void Add(string name, int x, int y, int width, int height, Vector2 pivot)
                {
                    if (x < short.MinValue || y < short.MinValue || width > ushort.MaxValue || height > ushort.MaxValue) throw new SsExportException($"{name} is too large for the SS5 format.");
                    data.Offset(Text(name)); data.Offset(mapData);
                    foreach (int v in new[] { inMap++, x, y, width, height, 0 }) data.Short(v);
                    foreach (float v in new[] { pivot.x, -pivot.y, x / (float)map.width, y / (float)map.height, (x + width) / (float)map.width, (y + height) / (float)map.height }) data.Float(v);
                    count++;
                }
                foreach (SsCell cell in map.cells)
                {
                    cells[cell] = count;
                    if (cell.meshPoints == null) { Add(cell.name, cell.x, cell.y, cell.width, cell.height, cell.pivot); continue; }
                    // Parts sharing a sprite can have different grids. Their tiles follow each other.
                    foreach (Ss5MeshTiler.Mesh mesh in tiler.meshes.Where(m => m.cell == cell))
                        foreach (Ss5MeshTiler.Tile tile in mesh.grid.tiles)
                        {
                            // The part is drawn at 1/8 scale. A cell enlarged by 8 around the tile, with its texture
                            // coordinates scaled back, keeps the size Cocos2d-x uses to skip sprites that are off screen.
                            const int k = Ss5MeshTiler.Precision;
                            Add(cell.name + TileMark + (count - cells[cell] + 1), cell.x + tile.rect.x - tile.rect.width * (k - 1) / 2, cell.y + tile.rect.y - tile.rect.height * (k - 1) / 2,
                                tile.rect.width * k, tile.rect.height * k, Vector2.zero);
                        }
                }
            }
            if (count > short.MaxValue) throw new SsExportException("The character needs too many cells for the SS5 format.");
            return count;
        }

        private int FirstCell(Ss5MeshTiler.Mesh mesh) => cells[mesh.cell] + tiler.meshes.TakeWhile(m => m != mesh).Where(m => m.cell == mesh.cell).Sum(m => m.grid.tiles.Length);

        private void WriteAnimation(Block data, int index)
        {
            SsAnimation a = c.animations[index];
            Block initial = New(), frames = New(), events = null;
            for (int i = 0; i < PartCount; i++) WriteInitial(initial, i, i < c.parts.Count ? a.frames[i][0] : (SsFrame?)null);
            for (int f = 0; f < a.frameCount; f++)
            {
                Block frame = New();
                frames.Offset(frame);
                WriteFrame(frame, index, a, f);
            }
            if (a.events.Count > 0)
            {
                events = New();
                for (int f = 0; f < a.frameCount; f++)
                {
                    SsEvent[] now = a.events.Where(e => e.frame == f).ToArray();
                    if (now.Length == 0) { events.Int(0); continue; }
                    Block block = New();
                    events.Offset(block);
                    block.Short(now.Length);
                    foreach (SsEvent e in now)
                    {
                        string text = Encoding.ASCII.GetString(Encoding.ASCII.GetBytes(e.text));
                        block.Short(TextData); block.Short(0); block.Short(text.Length); block.Offset(Text(text));
                    }
                }
            }
            data.Offset(Text(a.name)); data.Offset(initial); data.Offset(frames); data.Offset(events); data.Int(0);     // no labels
            foreach (int v in new[] { a.frameCount, c.fps, 0, c.canvasSize.x, c.canvasSize.y, 0 }) data.Short(v);
            data.Float(c.canvasPivot.x); data.Float(c.canvasPivot.y);
        }

        private int CellOf(SsFrame f) => f.cell == null || f.cell.meshPoints != null ? -1 : cells[f.cell];

        private void WriteInitial(Block b, int index, SsFrame? part)
        {
            const float tileScale = 1f / Ss5MeshTiler.Precision;
            SsFrame f = part ?? new SsFrame { scaleX = tileScale, scaleY = tileScale };
            int cell = part == null ? -1 : CellOf(f);
            b.Short(index); b.Short(0); b.Int(0); b.Short(cell); b.Short(255);
            float width = cell < 0 ? 0 : f.cell.width, height = cell < 0 ? 0 : f.cell.height;
            foreach (float v in new[] { f.x, f.y, 0, 0, 0, 0, 0, f.rotation, f.scaleX, f.scaleY, width, height, 0, 0, 0, 1, 1, 0 }) b.Float(v);
            for (int i = 0; i < 4; i++) b.Int(0);        // placed animation
            b.Float(1); b.Int(0);
            b.Int(0); b.Int(0); b.Float(1); b.Int(0);    // effect
        }

        private void WriteFrame(Block b, int index, SsAnimation a, int f)
        {
            // The player draws parts in the order they are stored.
            int slot = c.parts.Count;
            foreach (SsPart part in c.parts.OrderBy(p => p.drawsRenderer ? a.frames[p.index][f].priority : -1).ThenBy(p => p.index))
            {
                WritePart(b, part, a.frames[part.index][0], a.frames[part.index][f]);
                Ss5MeshTiler.Mesh mesh = tiler.meshes.FirstOrDefault(m => m.part == part);
                if (mesh != null && mesh.corners.TryGetValue((index, f), out Vector2Int[] corners)) slot = WriteTiles(b, slot, mesh, corners, a.frames[part.index][f].color);
            }
            for (; slot < PartCount; slot++) { b.Short(slot); b.Int((int)Flag.Invisible); }
        }

        private void WritePart(Block b, SsPart part, SsFrame first, SsFrame s)
        {
            bool draws = part.type == SsPartType.Normal && part.drawsRenderer && s.visible && s.cell != null;
            Flag flags = draws ? 0 : Flag.Invisible;
            int opacity = Opacity(s.color);
            if (draws && CellOf(s) != CellOf(first)) flags |= Flag.Cell;
            if (s.x != first.x) flags |= Flag.X;
            if (s.y != first.y) flags |= Flag.Y;
            if (s.rotation != first.rotation) flags |= Flag.Rotation;
            if (s.scaleX != first.scaleX) flags |= Flag.ScaleX;
            if (s.scaleY != first.scaleY) flags |= Flag.ScaleY;
            if (draws && opacity != 255) flags |= Flag.Opacity;
            if (draws && IsTinted(s.color)) flags |= Flag.Color;
            b.Short(part.index); b.Int((int)flags);
            if ((flags & Flag.Cell) != 0) b.Short(CellOf(s));
            if ((flags & Flag.X) != 0) b.Float(s.x);
            if ((flags & Flag.Y) != 0) b.Float(s.y);
            if ((flags & Flag.Rotation) != 0) b.Float(s.rotation);
            if ((flags & Flag.ScaleX) != 0) b.Float(s.scaleX);
            if ((flags & Flag.ScaleY) != 0) b.Float(s.scaleY);
            if ((flags & Flag.Opacity) != 0) b.Short(opacity);
            if ((flags & Flag.Color) != 0) WriteColor(b, s.color);
        }

        private int WriteTiles(Block b, int slot, Ss5MeshTiler.Mesh mesh, Vector2Int[] corners, Color color)
        {
            const int k = Ss5MeshTiler.Precision;
            int cell = FirstCell(mesh), opacity = Opacity(color);
            Flag flags = Flag.Cell | Flag.X | Flag.Y | Flag.Corners | Flag.UScale | Flag.VScale;
            if (opacity != 255) flags |= Flag.Opacity;
            if (IsTinted(color)) flags |= Flag.Color;
            foreach (Ss5MeshTiler.Tile tile in mesh.grid.tiles)
            {
                int at = mesh.grid.Corner(tile.column, tile.row), below = at + mesh.grid.xs.Length;
                Vector2Int[] to = { corners[at], corners[at + 1], corners[below], corners[below + 1] };         // 1/8 pixels, neighbours share them
                var centre = new Vector2Int(Mathf.RoundToInt(to.Sum(p => p.x) / 4f), Mathf.RoundToInt(to.Sum(p => p.y) / 4f));
                int halfWidth = tile.rect.width * k / 2, halfHeight = tile.rect.height * k / 2;
                Vector2Int[] from = { new Vector2Int(-halfWidth, halfHeight), new Vector2Int(halfWidth, halfHeight), new Vector2Int(-halfWidth, -halfHeight), new Vector2Int(halfWidth, -halfHeight) };
                b.Short(slot++); b.Int((int)flags); b.Short(cell++);
                b.Float(centre.x / (float)k); b.Float(centre.y / (float)k);
                if (opacity != 255) b.Short(opacity);
                b.Float(1f / k); b.Float(1f / k);
                b.Short(15);
                for (int i = 0; i < 4; i++)
                {
                    Vector2Int move = to[i] - centre - from[i];
                    if (Mathf.Max(Mathf.Abs(move.x), Mathf.Abs(move.y)) > short.MaxValue) throw new SsExportException($"{mesh.part.name} stretches too far for the SS5 format.");
                    b.Short(move.x); b.Short(move.y);
                }
                if ((flags & Flag.Color) != 0) WriteColor(b, color);
            }
            return slot;
        }

        private static int Opacity(Color c) => Mathf.RoundToInt(Mathf.Clamp01(c.a) * 255);
        private static bool IsTinted(Color32 c) => c.r != 255 || c.g != 255 || c.b != 255;

        private static void WriteColor(Block b, Color32 c)
        {
            b.Short(MultiplyColor | WholeQuad << 8);
            b.Float(1);
            b.Int(255 << 24 | c.r << 16 | c.g << 8 | c.b);
        }
    }
}
