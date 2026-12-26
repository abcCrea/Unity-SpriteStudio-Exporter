using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SpriteStudioExporter
{
    public static class AnimationSamplingUtility
    {
        /// <summary>A looping clip's end pose equals its first frame, so it is left out. Other clips keep their final pose.</summary>
        public static int FrameCount(float length, float fps, bool loop)
        {
            int intervals = Mathf.RoundToInt(length * fps);
            return loop ? Mathf.Max(1, intervals) : intervals + 1;
        }

        public static bool OnGrid(float time, float fps) => Mathf.Abs(time * fps - Mathf.Round(time * fps)) < .01f;

        /// <summary>Time to sample for a frame. The nudge lands just after a stepped key that sits on the frame.</summary>
        public static float SampleTime(int frame, float fps, float length) => Mathf.Min(frame / fps + 1e-5f, length);

        /// <summary>Removes baked keys that linear interpolation reproduces within the tolerance.</summary>
        public static List<SsKey> ReduceLinear(float[] values, float tolerance)
        {
            var keys = new List<SsKey> { new SsKey { frame = 0, value = values[0] } };
            if (values.All(v => Mathf.Abs(v - values[0]) <= tolerance)) return keys;
            int anchor = 0;
            for (int end = 2; end < values.Length; end++)
            {
                bool fits = true;
                for (int i = anchor + 1; i < end && fits; i++)
                    fits = Mathf.Abs(Mathf.Lerp(values[anchor], values[end], (i - anchor) / (float)(end - anchor)) - values[i]) <= tolerance;
                if (fits) continue;
                anchor = end - 1;
                keys.Add(new SsKey { frame = anchor, value = values[anchor] });
            }
            keys.Add(new SsKey { frame = values.Length - 1, value = values[values.Length - 1] });
            return keys;
        }

        /// <summary>Frame indices where a stepped value changes, always including frame 0.</summary>
        public static IEnumerable<int> Steps<T>(int count, Func<int, T> value)
        {
            for (int i = 0; i < count; i++)
                if (i == 0 || !EqualityComparer<T>.Default.Equals(value(i), value(i - 1))) yield return i;
        }

        /// <summary>
        /// Converts a Unity curve to keys at whole frames. Each cubic segment is cut at the frames inside it, which keeps
        /// its shape exactly even when the source key falls between frames. Returns null when it cannot be represented.
        /// </summary>
        public static List<SsKey> DirectKeys(AnimationCurve curve, float fps, int frameCount, float factor)
        {
            Keyframe[] source = curve.keys;
            if (source.Length == 0 || source.Any(k => k.weightedMode != WeightedMode.None)) return null;
            var keys = new SortedDictionary<int, SsKey>();
            float At(int frame) => curve.Evaluate(frame / fps) * factor;
            int last = frameCount - 1;
            keys[0] = new SsKey { frame = 0, value = At(0) };
            keys[last] = new SsKey { frame = last, value = At(last) };
            for (int i = 0; i + 1 < source.Length; i++)
            {
                Keyframe a = source[i], b = source[i + 1];
                int from = Mathf.CeilToInt(a.time * fps - .01f), to = Mathf.Min(Mathf.FloorToInt(b.time * fps + .01f), last);
                if (from < 0 || from > last || to < from) continue;
                if (!keys.ContainsKey(to)) keys[to] = new SsKey { frame = to, value = At(to) };
                var key = new SsKey { frame = from, value = At(from) };
                float span = b.time - a.time;
                if (float.IsInfinity(a.outTangent) || float.IsInfinity(b.inTangent)) { key.value = a.value * factor; key.stepped = true; }
                else if (to > from)
                {
                    float Slope(int frame)
                    {
                        float t = Mathf.Clamp01((frame / fps - a.time) / span), t2 = t * t;
                        return ((6 * t2 - 6 * t) * (a.value - b.value) / span + (3 * t2 - 4 * t + 1) * a.outTangent + (3 * t2 - 2 * t) * b.inTangent) * factor;
                    }
                    float third = (to - from) / 3f;
                    key.bezier = true;
                    key.startTime = third; key.startValue = Slope(from) * third / fps;
                    key.endTime = -third; key.endValue = -Slope(to) * third / fps;
                }
                keys[from] = key;
            }
            return keys.Values.ToList();
        }

        /// <summary>Evaluates keys the way the official SDK does, including its eight-step bezier search.</summary>
        public static float Evaluate(IReadOnlyList<SsKey> keys, int frame)
        {
            int i = 0;
            while (i + 1 < keys.Count && keys[i + 1].frame <= frame) i++;
            SsKey a = keys[i];
            if (i + 1 == keys.Count || a.frame >= frame || a.stepped) return a.value;
            SsKey b = keys[i + 1];
            float now = (frame - a.frame) / (float)(b.frame - a.frame);
            if (!a.bezier) return Mathf.Lerp(a.value, b.value, now);
            if (a.value == b.value && a.startValue == 0 && a.endValue == 0) return a.value;
            float position = Mathf.Lerp(a.frame, b.frame, now), t = .5f, range = .5f;
            for (int step = 0; step < 8; step++)
            {
                range /= 2;
                t += Bezier(a.frame, a.startTime + a.frame, a.endTime + b.frame, b.frame, t) > position ? -range : range;
            }
            return Bezier(a.value, a.startValue + a.value, a.endValue + b.value, b.value, t);
        }

        private static float Bezier(float p0, float p1, float p2, float p3, float t)
        {
            float u = 1 - t;
            return u * u * u * p0 + 3 * u * u * t * p1 + 3 * u * t * t * p2 + t * t * t * p3;
        }
    }
}
