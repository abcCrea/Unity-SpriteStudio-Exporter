using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SpriteStudioExporter
{
    /// <summary>One textured shape, ready to draw in .ssbp pixels.</summary>
    public class SsbpDrawCall
    {
        public string image;
        public int wrap;                 // clamp, repeat, mirror
        public Vector2[] points, uvs;    // texture coordinates are measured from the top left
        public int[] triangles;
        public Color32[] colors;         // alpha is the blend rate
        public int colorBlend;           // mix, multiply, add, subtract
        public int partBlend;            // mix, multiply, add, subtract
        public float opacity;
    }

    /// <summary>Turns a frame into draw calls from back to front, including the animations placed inside it.</summary>
    public static class SsbpPlayback
    {
        private const int MaxDepth = 8;
        private static readonly int[] Quad = { 0, 1, 2, 2, 1, 3 };

        public static List<SsbpDrawCall> Frame(SsbpReader ssbp, SsbpReader.Pack pack, SsbpReader.Animation animation, int frame)
        {
            var calls = new List<SsbpDrawCall>();
            Add(ssbp, pack, animation, frame, Matrix4x4.identity, 1, 0, calls);
            return calls;
        }

        private static void Add(SsbpReader ssbp, SsbpReader.Pack pack, SsbpReader.Animation a, int frame, Matrix4x4 root, float opacity, int depth, List<SsbpDrawCall> calls)
        {
            SsbpReader.State[] states = a.frames[frame];
            Matrix4x4[] matrices = SsbpReader.Matrices(pack, states);
            foreach (int part in Enumerable.Range(0, states.Length).OrderBy(i => states[i].priority).ThenBy(i => i))
            {
                SsbpReader.State s = states[part];
                if (!s.visible || s.alpha == 0) continue;
                Matrix4x4 matrix = root * matrices[part];
                float alpha = opacity * s.alpha / 255f;
                if (s.cell >= 0)
                {
                    SsbpReader.Cell cell = ssbp.cells[s.cell];
                    // Bound meshes are already in the animation's own space.
                    bool bound = s.mesh != null && a.meshBound[part];
                    Vector2[] points = ssbp.DrawnPoints(a, s, part, bound ? Matrix4x4.identity : matrix);
                    if (bound) points = points.Select(p => (Vector2)root.MultiplyPoint3x4(p)).ToArray();
                    calls.Add(new SsbpDrawCall
                    {
                        image = cell.image, wrap = cell.wrap, points = points, uvs = s.mesh != null ? a.meshUv[part] : CellUvs(cell.uv, s),
                        triangles = s.mesh != null ? a.meshTriangles[part] : Quad,
                        colors = s.mesh != null ? Enumerable.Repeat(s.corners[0], points.Length).ToArray() : s.corners,
                        colorBlend = s.colorBlend, partBlend = pack.parts[part].blend, opacity = alpha
                    });
                }
                if (depth >= MaxDepth || !s.instance.set || !ssbp.TryFind(pack.parts[part].reference, out SsbpReader.Pack innerPack, out SsbpReader.Animation inner)) continue;
                int innerFrame = InstanceFrame(s.instance, frame);
                if (innerFrame >= 0 && inner.frames.Length > 0)
                    Add(ssbp, innerPack, inner, Mathf.Min(innerFrame, inner.frames.Length - 1), matrix, alpha, depth + 1, calls);
            }
        }

        /// <summary>
        /// The frame a placed animation shows, or -1 before it starts. Placements that run on their own clock in a game
        /// are shown from their key instead, so that a frame always looks the same.
        /// </summary>
        public static int InstanceFrame(SsbpReader.Instance i, int frame)
        {
            int time = (int)((frame - i.keyFrame) * i.speed), length = i.end - i.start + 1;
            if (frame < i.keyFrame || time < 0 || length <= 0) return -1;
            bool endless = (i.flags & 1) != 0, reverse = (i.flags & 2) != 0, pingPong = (i.flags & 4) != 0;
            int loop = time / length, loops = pingPong ? i.loops * 2 : i.loops;
            if (!endless && loop >= loops) { time = length - 1; loop = loops - 1; }
            if (pingPong && loop % 2 == 1) reverse = !reverse;
            return reverse ? i.end - time % length : i.start + time % length;
        }

        public static Vector2[] CellUvs(Vector4 uv, SsbpReader.State s)
        {
            var centre = new Vector2((uv.x + uv.z) / 2, (uv.y + uv.w) / 2) + s.uvMove;
            Vector2 half = Vector2.Scale(new Vector2(uv.z - uv.x, uv.w - uv.y) / 2, s.uvScale);
            if (s.flipH) half.x = -half.x;
            if (s.flipV) half.y = -half.y;
            float sin = Mathf.Sin(s.uvRotation * Mathf.Deg2Rad), cos = Mathf.Cos(s.uvRotation * Mathf.Deg2Rad);
            Vector2 At(float x, float y) => centre + new Vector2(x * half.x * cos - y * half.y * sin, x * half.x * sin + y * half.y * cos);
            return new[] { At(-1, -1), At(1, -1), At(-1, 1), At(1, 1) };
        }
    }
}
