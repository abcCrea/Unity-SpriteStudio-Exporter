using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SpriteStudioExporter
{
    /// <summary>
    /// Unity and SpriteStudio agree on +y up and counter-clockwise rotation for parts. They differ in units
    /// (Unity units against pixels) and in cell space, which SpriteStudio measures from the top left.
    /// </summary>
    public static class SpriteStudioCoordinateConverter
    {
        /// <summary>Unity pivot (0..1 from the bottom left) to a cell pivot (-0.5..0.5 from the centre).</summary>
        public static Vector2 CellPivot(Vector2 pivotPixels, Vector2 size) =>
            new Vector2(pivotPixels.x / size.x - .5f, pivotPixels.y / size.y - .5f);

        /// <summary>Sprite-local vertex (units around the pivot) to cell pixels from the top left.</summary>
        public static Vector2 CellPoint(Vector2 vertex, float spritePpu, Vector2 pivotPixels, float cellHeight) =>
            new Vector2(vertex.x * spritePpu + pivotPixels.x, cellHeight - (vertex.y * spritePpu + pivotPixels.y));

        /// <summary>Moves an angle by whole turns so it is the closest equivalent to the previous one.</summary>
        public static float Unwrap(float previous, float angle) => previous + Mathf.DeltaAngle(previous, angle);

        /// <summary>
        /// Splits a local rotation and scale into a Z angle and a 2D scale. A half turn around X or Y is a mirror and
        /// converts exactly; any other tilt has no 2D equivalent and returns false.
        /// </summary>
        public static bool Flatten(Quaternion rotation, Vector3 scale, out float angle, out Vector2 scale2)
        {
            const float tolerance = 1e-4f;
            scale2 = scale;
            if (Mathf.Abs(rotation.x) < tolerance && Mathf.Abs(rotation.y) < tolerance)
            {
                angle = 2f * Mathf.Atan2(rotation.z, rotation.w) * Mathf.Rad2Deg;
                return true;
            }
            Vector3 right = rotation * Vector3.right, up = rotation * Vector3.up;
            angle = Mathf.Atan2(right.y, right.x) * Mathf.Rad2Deg;
            if (right.x * up.y - right.y * up.x < 0) scale2.y = -scale2.y;
            return Mathf.Abs(right.z) < 1e-3f && Mathf.Abs(up.z) < 1e-3f;
        }

        /// <summary>SpriteStudio stores whole percentages. Largest-remainder rounding keeps each total at exactly 100.</summary>
        public static int[] IntegerWeights(IReadOnlyList<float> weights)
        {
            float sum = weights.Sum();
            float[] exact = weights.Select(w => w / sum * 100f).ToArray();
            int[] result = exact.Select(w => Mathf.FloorToInt(w)).ToArray();
            int missing = 100 - result.Sum();
            foreach (int i in Enumerable.Range(0, exact.Length).OrderByDescending(i => exact[i] - result[i]).Take(missing)) result[i]++;
            return result;
        }
    }
}
