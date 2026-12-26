using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using UnityEngine;

namespace SpriteStudioExporter
{
    /// <summary>Writes the .ssae files, one per pack: the part tree, bone bindings and every animation.</summary>
    public static class SpriteStudioAnimationWriter
    {
        // Export pixels, degrees and scale factors. Well below what is visible, also at the end of a bone chain.
        private const float PositionTolerance = .005f, AngleTolerance = .001f, ScaleTolerance = .00001f;

        public static void Write(SsCharacter c, string folder, SpriteStudioVersionProfile profile)
        {
            foreach (var (name, animations) in c.Packs) Write(c, name, animations, folder, profile);
        }

        private static void Write(SsCharacter c, string name, SsAnimation[] animations, string folder, SpriteStudioVersionProfile profile)
        {
            SpriteStudioXml.Write(Path.Combine(folder, name + ".ssae"), "SpriteStudioAnimePack", profile.animation, x =>
            {
                x.El("settings", () => x.AnimationSettings(c.fps, animations[0].frameCount, c.canvasSize, c.canvasPivot));
                x.El("name", name);
                x.El("exportPath", "");
                x.El("Model", () =>
                {
                    x.El("partList", () => { foreach (SsPart p in c.parts) Part(x, p); });
                    x.El("boneList", () =>
                    {
                        foreach (SsPart b in c.Bones)
                        {
                            x.WriteStartElement("item");
                            x.WriteAttributeString("key", b.name);
                            x.WriteString(b.boneKey.ToString());
                            x.WriteEndElement();
                        }
                    });
                    x.El("meshList", () => { foreach (SsPart p in c.parts.Where(p => p.type == SsPartType.Mesh)) x.El("value", Bindings(p)); });
                });
                x.El("cellmapNames", () => { foreach (SsCellMap m in c.cellMaps) x.El("value", m.name + ".ssce"); });
                x.El("animeList", () => { foreach (SsAnimation a in animations.Append(c.setup)) x.El("anime", () => Animation(x, c, a)); });
            });
        }

        /// <summary>Per vertex: bone count, then key, weight and bone-local offset for each bone. The loader drops a vertex that has no closing comma.</summary>
        private static string Bindings(SsPart p) => string.Concat(p.bindings.Select(v =>
            v.Length + " " + string.Join(" ", v.Select(b => $"{b.boneKey} {b.weight} {SpriteStudioXml.N(b.offset)}")) + ","));

        private static void Part(XmlWriter x, SsPart p) => x.El("value", () =>
        {
            x.El("name", p.name);
            x.El("arrayIndex", p.index);
            x.El("parentIndex", p.parent);
            x.El("type", p.type.ToString().ToLowerInvariant());
            x.El("boundsType", "none");
            x.El("inheritType", p.parent < 0 ? "self" : "parent");
            if (p.type == SsPartType.Mesh) { x.El("meshWeightType", 0); x.El("meshWeightStrong", 3); }
            // Unity does not pass a renderer's opacity or visibility on to its children.
            x.El("ineheritRates", () => { foreach (string tag in new[] { "ALPH", "IFLH", "IFLV", "FLPH", "FLPV", "HIDE" }) x.El(tag, 0); });
            x.El("alphaBlendType", "mix");
            x.El("show", 1);
            x.El("locked", 0);
            x.El("expandAttribute", 0);
            x.El("expandChildren", 1);
            if (p.type == SsPartType.Armature) x.El("colorLabel", "FF00BFFF");
            x.El("refCellTag", "");
            if (p.type == SsPartType.Armature)
            {
                x.El("boneLength", p.boneLength);
                x.El("bonePosition", SpriteStudioXml.N(p.bonePosition));
                x.El("boneRotation", SpriteStudioXml.N(p.boneRotation));
            }
            x.El("maskInfluence", 1);
        });

        private static void Animation(XmlWriter x, SsCharacter c, SsAnimation a)
        {
            x.El("name", a.name);
            x.El("overrideSettings", 1);
            x.El("settings", () => x.AnimationSettings(c.fps, a.frameCount, c.canvasSize, c.canvasPivot));
            x.El("labels", () => { });
            x.El("isSetup", a == c.setup ? 1 : 0);
            x.El("partAnimes", () => { foreach (SsPart p in c.parts) x.El("partAnime", () => { x.El("partName", p.name); x.El("attributes", () => Attributes(x, c.setup, a, p)); }); });
        }

        private static void Attributes(XmlWriter x, SsAnimation setup, SsAnimation a, SsPart p)
        {
            SsFrame[] f = a.frames[p.index];
            SsFrame rest = setup.frames[p.index][0];
            void Attribute(string tag, Action keys) { x.WriteStartElement("attribute"); x.WriteAttributeString("tag", tag); keys(); x.WriteEndElement(); }

            void Curve(string tag, Func<SsFrame, float> get, float tolerance)
            {
                if (!a.directKeys.TryGetValue((p.index, tag), out List<SsKey> keys))
                {
                    float[] values = f.Select(get).ToArray();
                    // SpriteStudio falls back to the setup pose for attributes an animation does not key.
                    if (a != setup && values.All(v => Mathf.Abs(v - get(rest)) <= tolerance)) return;
                    keys = AnimationSamplingUtility.ReduceLinear(values, tolerance);
                }
                Attribute(tag, () =>
                {
                    foreach (SsKey k in keys)
                    {
                        x.WriteStartElement("key");
                        x.WriteAttributeString("time", k.frame.ToString());
                        if (!k.stepped) x.WriteAttributeString("ipType", k.bezier ? "bezier" : "linear");
                        if (k.bezier)
                        {
                            x.WriteStartElement("curve");
                            x.WriteAttributeString("syncStartEnd", "0");
                            x.WriteString(string.Join(" ", new[] { k.startTime, k.startValue, k.endTime, k.endValue }.Select(SpriteStudioXml.N)));
                            x.WriteEndElement();
                        }
                        x.El("value", SpriteStudioXml.N(k.value));
                        x.WriteEndElement();
                    }
                });
            }

            void Steps<T>(string tag, Func<SsFrame, T> get, Action<T> write) => Attribute(tag, () =>
            {
                foreach (int i in AnimationSamplingUtility.Steps(f.Length, n => get(f[n])))
                {
                    x.WriteStartElement("key");
                    x.WriteAttributeString("time", i.ToString());
                    write(get(f[i]));
                    x.WriteEndElement();
                }
            });

            // A mesh takes its cell from the setup pose. SpriteStudio 7 warns about mesh cell keys anywhere else.
            if (p.drawsRenderer && (p.type != SsPartType.Mesh || a == setup) && f.Any(e => e.cell != null))
            {
                // A frame without a sprite is hidden, so it can keep any cell.
                SsCell first = f.First(e => e.cell != null).cell;
                Steps("CELL", e => e.cell ?? first, cell => x.El("value", () => { x.El("mapId", cell.map.index); x.El("name", cell.name); }));
            }
            Curve("POSX", e => e.x, PositionTolerance);
            Curve("POSY", e => e.y, PositionTolerance);
            Curve("ROTZ", e => e.rotation, AngleTolerance);
            Curve("SCLX", e => e.scaleX, ScaleTolerance);
            Curve("SCLY", e => e.scaleY, ScaleTolerance);
            if (p.drawsRenderer)
            {
                Curve("ALPH", e => e.color.a, .001f);
                Steps("PRIO", e => e.priority, v => x.El("value", v));
                if (f.Append(rest).Any(e => Rgb(e.color) != "FFFFFFFF"))
                    Steps("PCOL", e => Rgb(e.color), v => x.El("value", () =>
                    {
                        x.El("target", "whole");
                        x.El("blendType", "mul");
                        x.El("color", () => { x.El("rgba", v); x.El("rate", 1); });
                    }));
            }
            // Without a HIDE key at frame 0 SpriteStudio hides the part.
            Steps("HIDE", e => e.visible, v => x.El("value", v ? 0 : 1));
            if (p.parent < 0 && a.events.Count > 0)
                Attribute("USER", () =>
                {
                    foreach (SsEvent e in a.events.OrderBy(e => e.frame))
                    {
                        x.WriteStartElement("key");
                        x.WriteAttributeString("time", e.frame.ToString());
                        x.El("value", () => x.El("string", e.text));
                        x.WriteEndElement();
                    }
                });
        }

        private static string Rgb(Color c) => "FF" + ColorUtility.ToHtmlStringRGB(c);
    }
}
