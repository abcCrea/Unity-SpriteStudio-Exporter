using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

namespace SpriteStudioExporter
{
    /// <summary>
    /// Read-only parser for ssbp version 11 (SpriteStudio 6) and version 4 (SpriteStudio 5), following the data headers
    /// and Player::setFrame of the official SS6PlayerForCocos2d-x and SS5PlayerForCocos2d-x. It is used to check and preview exports.
    /// </summary>
    public class SsbpReader
    {
        public const int SupportedVersion = 11, LegacyVersion = 4;
        private const uint DataId = 0x42505353;   // "SSPB" as written by the converter

        public class Cell { public string name, image; public int wrap; public int width, height; public Vector2 pivot; public Vector4 uv; }
        public class Part
        {
            public string name;
            public int index, parent, type, blend;
            public string reference, effect;         // animation placed here, particle effect placed here
        }
        public struct Instance { public bool set; public int keyFrame, start, end, loops, flags; public float speed; }
        public class State
        {
            public bool visible, flipH, flipV;
            public int cell, priority, alpha;
            public float x, y, rotationX, rotationY, rotation, scaleX, scaleY, localScaleX, localScaleY, sizeX, sizeY;
            public Color32 color = new Color32(255, 255, 255, 255);
            public int colorBlend = 1;
            public Color32[] corners = White;        // alpha is the blend rate
            public Vector2[] cornerOffsets;
            public Vector2 pivot, uvMove, uvScale = Vector2.one;
            public float uvRotation;
            public Instance instance;
            public Vector2[] mesh;
            public State Copy() => (State)MemberwiseClone();
        }
        public class Animation
        {
            public string name;
            public int fps, start, end;
            public State[][] frames;                 // [frame][part]
            public Vector2[][] meshUv;               // [part]
            public int[][] meshTriangles;
            public bool[] meshBound;
            public List<(int frame, int part, string text)> userData = new List<(int, int, string)>();
        }
        public class Pack { public string name; public Part[] parts; public Animation[] animations; }

        public int version;
        public Cell[] cells;
        public Pack[] packs;

        private static readonly Color32[] White = Enumerable.Repeat(new Color32(255, 255, 255, 255), 4).ToArray();
        private readonly string imageFolder;
        private readonly byte[] data;
        private int at;

        public SsbpReader(string path)
        {
            data = File.ReadAllBytes(path);
            if (data.Length < 40) throw new InvalidDataException("The .ssbp file is truncated.");
            uint id = (uint)Int();
            version = Int();
            if (id != DataId) throw new InvalidDataException("This is not an .ssbp file.");
            if (version != SupportedVersion && version != LegacyVersion) throw new InvalidDataException($"The .ssbp format is version {version}; only {LegacyVersion} and {SupportedVersion} can be read.");
            Int();                                   // flags
            int imageFolderAt = Int();
            imageFolder = imageFolderAt == 0 ? "" : Text(imageFolderAt);
            int cellsAt = Int(), packsAt = Int();
            Int();                                   // effects
            int cellCount = Short(), packCount = Short();
            cells = Enumerable.Range(0, cellCount).Select(i => ReadCell(cellsAt + i * 44)).ToArray();
            packs = Enumerable.Range(0, packCount).Select(i => ReadPack(packsAt + i * 16)).ToArray();
        }

        private int Int() { int v = BitConverter.ToInt32(data, at); at += 4; return v; }
        private int Short() { int v = BitConverter.ToInt16(data, at); at += 2; return v; }
        private float Float() { float v = BitConverter.ToSingle(data, at); at += 4; return v; }
        private string Text(int offset) { int end = Array.IndexOf(data, (byte)0, offset); return Encoding.UTF8.GetString(data, offset, end - offset); }
        private int IntAt(int offset) => BitConverter.ToInt32(data, offset);

        private Cell ReadCell(int offset)
        {
            at = offset;
            var c = new Cell { name = Text(Int()) };
            int map = Int();
            c.image = Path.Combine(imageFolder, Text(IntAt(map + 4)));
            c.wrap = BitConverter.ToInt16(data, map + 10);
            Short(); Short(); Short();
            c.width = (ushort)Short(); c.height = (ushort)Short(); Short();
            c.pivot = new Vector2(Float(), Float());
            if (version == LegacyVersion) c.pivot.y = -c.pivot.y;     // measured downwards there
            c.uv = new Vector4(Float(), Float(), Float(), Float());
            return c;
        }

        private Pack ReadPack(int offset)
        {
            at = offset;
            var pack = new Pack { name = Text(Int()) };
            int partsAt = Int(), animationsAt = Int(), partCount = Short(), animationCount = Short();
            pack.parts = new Part[partCount];
            for (int i = 0; i < partCount; i++)
            {
                at = partsAt + i * (version == LegacyVersion ? 28 : 32);
                var part = new Part { name = Text(Int()), index = Short(), parent = Short(), type = Short() };
                Short();                             // collision shape
                part.blend = Short(); Short();
                int reference = Int(), effect = Int();
                part.reference = reference == 0 ? "" : Text(reference);
                part.effect = effect == 0 ? "" : Text(effect);
                pack.parts[i] = part;
            }
            pack.animations = Enumerable.Range(0, animationCount).Select(i => version == LegacyVersion ? ReadLegacyAnimation(animationsAt + i * 40, partCount) : ReadAnimation(animationsAt + i * 52, partCount)).ToArray();
            return pack;
        }

        private Animation ReadAnimation(int offset, int parts)
        {
            at = offset;
            var a = new Animation { name = Text(Int()) };
            int initialAt = Int(), framesAt = Int(), userAt = Int();
            Int();                                   // labels
            int uvAt = Int(), trianglesAt = Int();
            a.start = Short(); a.end = Short();
            int total = Short();
            a.fps = Short();

            a.meshUv = new Vector2[parts][]; a.meshTriangles = new int[parts][]; a.meshBound = new bool[parts];
            for (int p = 0; p < parts; p++)
            {
                at = IntAt(trianglesAt + p * 4);
                int count = Int();
                if (count == 0) continue;
                a.meshTriangles[p] = Enumerable.Range(0, count * 3).Select(_ => Int()).ToArray();
                at = IntAt(uvAt + p * 4);
                a.meshBound[p] = Int() != 0;
                a.meshUv[p] = Enumerable.Range(0, Int()).Select(_ => new Vector2(Float(), Float())).ToArray();
            }

            State[] initial = Enumerable.Range(0, parts).Select(p => ReadInitial(initialAt + p * 144)).ToArray();
            a.frames = new State[total][];
            for (int f = 0; f < total; f++)
            {
                at = IntAt(framesAt + f * 4);
                a.frames[f] = new State[parts];
                for (int p = 0; p < parts; p++) ReadState(a, initial, a.frames[f]);
            }
            ReadUserData(a, userAt);
            return a;
        }

        private void ReadUserData(Animation a, int userAt)
        {
            for (int f = 0; userAt != 0 && f < a.frames.Length; f++)
            {
                at = IntAt(userAt + f * 4);
                if (at == 0) continue;
                for (int n = Short(); n > 0; n--)
                {
                    int flags = Short(), part = Short();
                    string text = null;
                    if ((flags & 1) != 0) at += 4;
                    if ((flags & 2) != 0) at += 16;
                    if ((flags & 4) != 0) at += 8;
                    if ((flags & 8) != 0) { Short(); text = Text(Int()); }
                    a.userData.Add((f, part, text));
                }
            }
        }

        private State ReadInitial(int offset)
        {
            at = offset + 4;
            int flags = Int();
            Int();
            var s = new State { priority = Short(), cell = Short(), alpha = Short() };
            at = offset + 24;
            s.x = Float(); s.y = Float(); at += 12;
            s.rotationX = Float(); s.rotationY = Float(); s.rotation = Float();
            s.scaleX = Float(); s.scaleY = Float(); s.localScaleX = Float(); s.localScaleY = Float(); s.sizeX = Float(); s.sizeY = Float();
            Flags(s, flags);
            return s;
        }

        private static void Flags(State s, int flags) { s.visible = (flags & 1) == 0; s.flipH = (flags & 2) != 0; s.flipV = (flags & 4) != 0; }

        private void ReadState(Animation a, State[] initial, State[] target)
        {
            int part = Short(), flags = Int(), flags2 = Int();
            State s = initial[part].Copy();
            bool Has(int bit) => (flags & (1 << bit)) != 0;
            Flags(s, flags);
            if (Has(3)) s.cell = Short();
            if (Has(4)) s.x = Float();
            if (Has(5)) s.y = Float();
            if (Has(6)) Float();
            if (Has(7)) Float();
            if (Has(8)) Float();
            if (Has(9)) s.rotationX = Float();
            if (Has(10)) s.rotationY = Float();
            if (Has(11)) s.rotation = Float();
            if (Has(12)) s.scaleX = Float();
            if (Has(13)) s.scaleY = Float();
            if (Has(14)) s.localScaleX = Float();
            if (Has(15)) s.localScaleY = Float();
            if (Has(16)) s.alpha = Short();
            if (Has(17)) Short();
            if (Has(20)) s.sizeX = Float();
            if (Has(21)) s.sizeY = Float();
            for (int bit = 22; bit <= 27; bit++) if (Has(bit)) Float();
            if (Has(28)) Short();
            if (Has(29)) s.priority = Short();
            if (Has(30)) at += 24;
            if (Has(31)) at += 16;
            if (Has(19)) ReadCornerOffsets(s, Float);
            if (Has(18)) ReadColor(s);
            if ((flags2 & 1) != 0)
            {
                s.mesh = new Vector2[a.meshUv[part]?.Length ?? 0];
                for (int i = 0; i < s.mesh.Length; i++) { s.mesh[i] = new Vector2(Float(), Float()); Float(); }
            }
            target[part] = s;
        }

        private void ReadCornerOffsets(State s, Func<float> number)
        {
            int flags = Short();
            s.cornerOffsets = new Vector2[4];
            for (int i = 0; i < 4; i++) if ((flags & (1 << i)) != 0) s.cornerOffsets[i] = new Vector2(number(), number());
        }

        private void ReadColor(State s)
        {
            int kind = Short(), flags = kind >> 8;
            s.colorBlend = kind & 255;
            Color32 Corner() { float rate = Float(); Color32 c = Argb(Int()); c.a = (byte)Mathf.RoundToInt(Mathf.Clamp01(rate) * 255); return c; }
            if ((flags & 16) != 0)
            {
                s.corners = Enumerable.Repeat(Corner(), 4).ToArray();
                s.color = s.corners[0];
                return;
            }
            // A corner without a color keeps the texture.
            s.corners = Enumerable.Range(0, 4).Select(i => (flags & (1 << i)) != 0 ? Corner() : new Color32(255, 255, 255, 0)).ToArray();
        }

        // ---- Version 4 ----

        private Animation ReadLegacyAnimation(int offset, int parts)
        {
            at = offset;
            var a = new Animation { name = Text(Int()), meshUv = new Vector2[parts][], meshTriangles = new int[parts][], meshBound = new bool[parts] };
            int initialAt = Int(), framesAt = Int(), userAt = Int();
            Int();                                   // labels
            int total = Short();
            a.fps = Short();
            a.end = total - 1;
            State[] initial = Enumerable.Range(0, parts).Select(p => ReadLegacyInitial(initialAt + p * 124)).ToArray();
            a.frames = new State[total][];
            for (int f = 0; f < total; f++)
            {
                at = IntAt(framesAt + f * 4);
                a.frames[f] = new State[parts];
                for (int p = 0; p < parts; p++) ReadLegacyState(initial, a.frames[f], p);
            }
            ReadUserData(a, userAt);
            return a;
        }

        private State ReadLegacyInitial(int offset)
        {
            at = offset + 8;
            var s = new State { cell = Short(), alpha = Short() };
            s.x = Float(); s.y = Float(); Float();
            s.pivot = new Vector2(Float(), Float());
            s.rotationX = Float(); s.rotationY = Float(); s.rotation = Float();
            s.scaleX = Float(); s.scaleY = Float(); s.localScaleX = 1; s.localScaleY = 1;
            at += 8;                                 // size, which only counts when a frame sets it
            s.uvMove = new Vector2(Float(), Float());
            s.uvRotation = Float();
            s.uvScale = new Vector2(Float(), Float());
            Float();                                 // collision radius
            s.instance = ReadInstance();
            return s;
        }

        private Instance ReadInstance() => new Instance { set = true, keyFrame = Int(), start = Int(), end = Int(), loops = Int(), speed = Float(), flags = Int() };

        private void ReadLegacyState(State[] initial, State[] target, int order)
        {
            int part = Short(), flags = Int();
            State s = initial[part].Copy();
            bool Has(int bit) => (flags & (1 << bit)) != 0;
            Flags(s, flags);
            s.priority = order;                      // parts are stored from back to front
            if (Has(3)) s.cell = Short();
            if (Has(4)) s.x = Float();
            if (Has(5)) s.y = Float();
            if (Has(6)) Float();
            if (Has(7)) s.pivot.x = Float();
            if (Has(8)) s.pivot.y = Float();
            if (Has(9)) s.rotationX = Float();
            if (Has(10)) s.rotationY = Float();
            if (Has(11)) s.rotation = Float();
            if (Has(12)) s.scaleX = Float();
            if (Has(13)) s.scaleY = Float();
            if (Has(14)) s.alpha = Short();
            if (s.cell >= 0) { s.sizeX = cells[s.cell].width; s.sizeY = cells[s.cell].height; }
            if (Has(17)) s.sizeX = Float();
            if (Has(18)) s.sizeY = Float();
            if (Has(19)) s.uvMove.x = Float();
            if (Has(20)) s.uvMove.y = Float();
            if (Has(21)) s.uvRotation = Float();
            if (Has(22)) s.uvScale.x = Float();
            if (Has(23)) s.uvScale.y = Float();
            if (Has(24)) Float();
            if (Has(25)) s.instance = ReadInstance();
            if (Has(26)) at += 16;                   // particle effect timing
            if (Has(16)) ReadCornerOffsets(s, () => Short());
            if (Has(15)) ReadColor(s);
            target[part] = s;
        }

        /// <summary>Finds an animation by its "pack/animation" name.</summary>
        public bool TryFind(string reference, out Pack pack, out Animation animation)
        {
            foreach (Pack p in packs)
                foreach (Animation a in p.animations)
                    if (p.name + "/" + a.name == reference) { pack = p; animation = a; return true; }
            pack = null; animation = null;
            return false;
        }

        private static Color32 Argb(int v) => new Color32((byte)(v >> 16), (byte)(v >> 8), (byte)v, (byte)(v >> 24));

        /// <summary>World matrices of all parts on one frame, before each part's own local scale.</summary>
        public static Matrix4x4[] Matrices(Pack pack, State[] frame)
        {
            var result = new Matrix4x4[pack.parts.Length];
            foreach (Part p in pack.parts)
            {
                State s = frame[p.index];
                result[p.index] = (p.parent < 0 ? Matrix4x4.identity : result[p.parent]) * Matrix4x4.TRS(new Vector3(s.x, s.y),
                    Quaternion.AngleAxis(s.rotationX, Vector3.right) * Quaternion.AngleAxis(s.rotationY, Vector3.up) * Quaternion.AngleAxis(s.rotation, Vector3.forward), new Vector3(s.scaleX, s.scaleY, 1));
            }
            return result;
        }

        /// <summary>The points a player draws for one part: mesh vertices, or the four cell corners.</summary>
        public Vector2[] DrawnPoints(Animation a, State s, int part, Matrix4x4 matrix)
        {
            var local = new Vector2(s.localScaleX, s.localScaleY);
            if (s.mesh != null) return a.meshBound[part] ? s.mesh : s.mesh.Select(p => (Vector2)matrix.MultiplyPoint3x4(p * local)).ToArray();
            if (s.cell < 0) return Array.Empty<Vector2>();
            Vector2[] corners = version == LegacyVersion ? LegacyCorners(s) : SsPoseEvaluator.Corners(new Vector2(s.sizeX, s.sizeY), cells[s.cell].pivot);
            if (s.cornerOffsets != null) corners = corners.Zip(s.cornerOffsets, (c, o) => c + o).ToArray();
            return corners.Select(p => (Vector2)matrix.MultiplyPoint3x4(p * local)).ToArray();
        }

        /// <summary>The version 4 player resizes a cell around its middle, after placing it by its pivot.</summary>
        private Vector2[] LegacyCorners(State s)
        {
            Cell cell = cells[s.cell];
            Vector2 pivot = s.pivot + new Vector2(s.flipH ? -cell.pivot.x : cell.pivot.x, s.flipV ? -cell.pivot.y : cell.pivot.y);
            Vector2 centre = -Vector2.Scale(pivot, new Vector2(cell.width, cell.height));
            return SsPoseEvaluator.Corners(new Vector2(s.sizeX, s.sizeY), Vector2.zero).Select(p => p + centre).ToArray();
        }
    }
}
