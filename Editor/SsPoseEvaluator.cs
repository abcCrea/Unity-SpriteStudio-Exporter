using System.Collections.Generic;
using UnityEngine;

namespace SpriteStudioExporter
{
    /// <summary>Evaluates part matrices the way SpriteStudio does: parent * translate * rotate * scale.</summary>
    public static class SsPoseEvaluator
    {
        public static Matrix4x4 Local(float x, float y, float rotation, float scaleX, float scaleY) =>
            Matrix4x4.TRS(new Vector3(x, y), Quaternion.Euler(0, 0, rotation), new Vector3(scaleX, scaleY, 1));

        public static Matrix4x4[] Matrices(SsCharacter character, SsAnimation animation, int frame)
        {
            var result = new Matrix4x4[character.parts.Count];
            foreach (SsPart p in character.parts)
            {
                SsFrame f = animation.frames[p.index][frame];
                Matrix4x4 parent = p.parent < 0 ? Matrix4x4.identity : result[p.parent];
                result[p.index] = parent * Local(f.x, f.y, f.rotation, f.scaleX, f.scaleY);
            }
            return result;
        }

        /// <summary>Corner points of a plain cell around its pivot: left top, right top, left bottom, right bottom.</summary>
        public static Vector2[] Corners(Vector2 size, Vector2 pivot)
        {
            float left = -(pivot.x + .5f) * size.x, bottom = -(pivot.y + .5f) * size.y;
            return new[] { new Vector2(left, bottom + size.y), new Vector2(left + size.x, bottom + size.y), new Vector2(left, bottom), new Vector2(left + size.x, bottom) };
        }

        /// <summary>Where the bones put every vertex of a mesh part.</summary>
        public static Vector2[] MeshPoints(SsCharacter character, SsPart part, Matrix4x4[] matrices)
        {
            var bones = new Dictionary<int, Matrix4x4>();
            foreach (SsPart b in character.Bones) bones[b.boneKey] = matrices[b.index];
            var points = new Vector2[part.bindings.Count];
            for (int i = 0; i < points.Length; i++)
                foreach (SsBinding b in part.bindings[i]) points[i] += (Vector2)bones[b.boneKey].MultiplyPoint3x4(b.offset) * (b.weight / 100f);
            return points;
        }

        public static IEnumerable<Vector2> VisiblePoints(SsCharacter character, SsAnimation animation, int frame)
        {
            Matrix4x4[] matrices = Matrices(character, animation, frame);
            foreach (SsPart p in character.parts)
            {
                SsFrame f = animation.frames[p.index][frame];
                if (!p.drawsRenderer || !f.visible || f.cell == null) continue;
                if (p.type == SsPartType.Mesh)
                    foreach (Vector2 point in MeshPoints(character, p, matrices)) yield return point;
                else
                    foreach (Vector2 corner in Corners(new Vector2(f.cell.width, f.cell.height), f.cell.pivot))
                        yield return matrices[p.index].MultiplyPoint3x4(corner);
            }
        }
    }
}
