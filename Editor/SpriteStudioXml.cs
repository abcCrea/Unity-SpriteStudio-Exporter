using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml;
using UnityEngine;

namespace SpriteStudioExporter
{
    /// <summary>File versions written for a SpriteStudio release. Schemas follow official sample projects.</summary>
    public class SpriteStudioVersionProfile
    {
        public string label, project, animation, cellMap;

        /// <summary>From SpriteStudio6-SDK Build/TestData/MeshBone, read by Ss6Converter 2.3.1.</summary>
        public static readonly SpriteStudioVersionProfile SpriteStudio6 = new SpriteStudioVersionProfile
        {
            label = "SpriteStudio 6 (ssbp v11)", project = "2.00.01", animation = "2.00.04", cellMap = "2.00.00"
        };

        public static readonly SpriteStudioVersionProfile[] All = { SpriteStudio6 };
    }

    internal static class SpriteStudioXml
    {
        public static string N(float value) => ((double)value).ToString("0.######", CultureInfo.InvariantCulture) is var s && s == "-0" ? "0" : s;
        public static string N(Vector2 v) => N(v.x) + " " + N(v.y);

        public static void Write(string path, string root, string version, Action<XmlWriter> body)
        {
            var options = new XmlWriterSettings { Indent = true, IndentChars = "\t", NewLineChars = "\n", Encoding = new UTF8Encoding(false) };
            using (XmlWriter x = XmlWriter.Create(path, options))
            {
                x.WriteStartDocument(true);
                x.WriteStartElement(root);
                x.WriteAttributeString("version", version);
                body(x);
                x.WriteEndElement();
            }
        }

        public static void El(this XmlWriter x, string name, string value)
        {
            x.WriteStartElement(name);
            x.WriteString(value);
            x.WriteFullEndElement();
        }
        public static void El(this XmlWriter x, string name, int value) => x.El(name, value.ToString(CultureInfo.InvariantCulture));
        public static void El(this XmlWriter x, string name, Action body)
        {
            x.WriteStartElement(name);
            body();
            x.WriteEndElement();
        }

        /// <summary>Shared by the project defaults, the animation pack and every animation.</summary>
        public static void AnimationSettings(this XmlWriter x, int fps, int frameCount, Vector2Int canvas, Vector2 pivot)
        {
            x.El("fps", fps);
            x.El("frameCount", frameCount);
            x.El("sortMode", "prio");
            x.El("canvasSize", canvas.x + " " + canvas.y);
            x.El("pivot", N(pivot));
            x.El("bgColor", "FF323232");
            x.El("gridSize", 32);
            x.El("gridColor", "FF808080");
            x.El("ik_depth", 3);
            x.El("startFrame", 0);
            x.El("endFrame", frameCount - 1);
            x.El("bgSettings", () =>
            {
                for (int i = 0; i < 2; i++)
                    x.El("value", () =>
                    {
                        x.El("imagePath", "");
                        x.El("imageDisp", 1);
                        x.El("imageOffset", "0 0");
                        x.El("imageCanvas", "0 0");
                        x.El("imagePivot", "0 0");
                    });
            });
            x.El("outStartNum", 0);
        }

        public static void TexturePacking(this XmlWriter x) => x.El("texPackSettings", () =>
        {
            x.El("maxSize", "4096 4096");
            x.El("forcePo2", 1);
            x.El("forceSquare", 0);
            x.El("margin", 0);
            x.El("padding", 1);
        });
    }
}
