using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEngine;

namespace SpriteStudioExporter
{
    public enum SsPartType { Null, Normal, Joint, Armature, Mesh }
    public enum SsSamplingMode { Baked, DirectKeys }
    public enum SsPlayerFormat { Both, SS5, SS6 }

    /// <summary>One key of a SpriteStudio attribute. Without a curve the key is linear or, when stepped, held.</summary>
    public struct SsKey
    {
        public int frame;
        public float value;
        public bool stepped, bezier;
        public float startTime, startValue, endTime, endValue;   // bezier handles, relative to the two keys
    }

    /// <summary>The state of one part on one frame, in export pixels and degrees.</summary>
    public struct SsFrame
    {
        public float x, y, rotation, scaleX, scaleY;
        public float spriteScaleX, spriteScaleY;   // flip and resolution, already included in scaleX and scaleY
        public bool visible;
        public Color color;
        public int priority;
        public SsCell cell;
    }

    public struct SsBinding { public int boneKey, weight; public Vector2 offset; }

    public class SsPart
    {
        public string name;
        public SsPartType type;
        public int index, parent;
        public string sourcePath;          // transform path inside the prefab
        public int sourceIndex = -1;       // position in CharacterPoser.transforms; paths can repeat
        public bool drawsRenderer;
        public int boneKey = -1, boneLength;
        public Vector2 bonePosition;
        public float boneRotation;
        public List<SsBinding[]> bindings; // one entry per mesh vertex
    }

    public class SsCell
    {
        public string name;
        public SsCellMap map;
        public int x, y, width, height;    // pixels, from the top left of the texture
        public RectInt source;             // the same area in the source texture, before Texture Scale
        public Vector2 pivot;              // 0,0 is the centre; +y is up
        public Vector2[] meshPoints;       // pixels, from the top left of the cell; null for a plain cell
        public ushort[] triangles;
    }

    public class SsCellMap
    {
        public string name, imageFile, sourcePath;
        public Texture2D texture;
        public int index, width, height;
        public readonly List<SsCell> cells = new List<SsCell>();
    }

    [Serializable] public class SsEvent { public int frame; public string text; }

    /// <summary>One exported animation: clips played one after another under one name, with their own events instead of the clips' ones.</summary>
    [Serializable]
    public class SsAnimationSource
    {
        public string name;
        public List<AnimationClip> clips = new List<AnimationClip>();
        public List<SsEvent> events = new List<SsEvent>();
    }

    public class SsAnimation
    {
        public string name;
        public readonly List<(AnimationClip clip, int start)> clips = new List<(AnimationClip, int)>();     // in order, with the first frame of each
        public bool loop;
        public int frameCount;
        public SsFrame[][] frames;         // [part][frame]
        public readonly List<SsEvent> events = new List<SsEvent>();

        /// <summary>Poses the character. Frames of one animation must be sampled in order: every clip starts from the prefab's pose.</summary>
        public void Sample(CharacterPoser poser, int frame, float fps)
        {
            (AnimationClip clip, int start) = clips.Last(c => c.start <= frame);
            if (frame == start) poser.ResetPose();
            poser.Sample(clip, AnimationSamplingUtility.SampleTime(frame - start, fps, clip.length));
        }

        /// <summary>Keys taken from the source curves, by part index and attribute tag. Everything else is baked.</summary>
        public readonly Dictionary<(int part, string tag), List<SsKey>> directKeys = new Dictionary<(int, string), List<SsKey>>();
    }

    public class SsCharacter
    {
        public string name;
        public float pixelsPerUnit;
        public int fps;
        public Vector2Int canvasSize;
        public Vector2 canvasPivot;
        public readonly List<SsPart> parts = new List<SsPart>();
        public readonly List<SsCellMap> cellMaps = new List<SsCellMap>();
        /// <summary>The prefab's own pose. SpriteStudio needs it to know which cell a mesh uses.</summary>
        public SsAnimation setup;
        public readonly List<SsAnimation> animations = new List<SsAnimation>();
        public bool packPerAnimation;
        public string PackOf(SsAnimation a) => packPerAnimation ? a.name : name;
        public IEnumerable<(string name, SsAnimation[] animations)> Packs => animations.GroupBy(PackOf).Select(g => (g.Key, g.ToArray()));
        public IEnumerable<SsPart> Bones => parts.Where(p => p.type == SsPartType.Armature);
    }

    public class SsExportException : Exception { public SsExportException(string message) : base(message) { } }

    /// <summary>Collects messages for the window, the tests and the export report.</summary>
    public class SsLog
    {
        private readonly StringBuilder text = new StringBuilder();
        private readonly HashSet<string> seen = new HashSet<string>();
        public int Warnings { get; private set; }
        public int Errors { get; private set; }
        public void Info(string message) => text.AppendLine(message);
        public void Warn(string message) { if (seen.Add(message)) { Warnings++; text.AppendLine("WARNING: " + message); } }
        public void Error(string message) { if (seen.Add(message)) { Errors++; text.AppendLine("ERROR: " + message); } }
        public override string ToString() => text.ToString();
    }
}
