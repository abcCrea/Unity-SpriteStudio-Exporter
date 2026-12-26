using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.U2D;
using UnityEngine.U2D.Animation;

namespace SpriteStudioExporter
{
    public class SsAnimationReport
    {
        public string name, worstPart;
        public int frames, worstFrame, visibilityMismatches, orderMismatches, colorMismatches, comparedPoints;
        public float maxError, loopSeam;
        public double errorSum;
        public float MeanError => comparedPoints == 0 ? 0 : (float)(errorSum / comparedPoints);
        public bool Passed => OnlyInexact && maxError <= SpriteStudioExportValidator.MaxPixelError;
        public bool OnlyInexact => comparedPoints > 0 && visibilityMismatches == 0 && orderMismatches == 0 && colorMismatches == 0;

        public void Add(float error, string part, int frame)
        {
            errorSum += error;
            comparedPoints++;
            if (!(error <= maxError)) { maxError = error; worstPart = part; worstFrame = frame; }
        }
    }

    public class SsValidationReport
    {
        public readonly List<SsAnimationReport> animations = new List<SsAnimationReport>();
        public bool Passed => animations.Count > 0 && animations.All(a => a.Passed);
    }

    /// <summary>
    /// Structural checks on the project files, and a comparison of the converted .ssbp against a fresh sampling of the
    /// Unity character. This proves what the .ssbp contains, not how a particular game draws it.
    /// </summary>
    public static class SpriteStudioExportValidator
    {
        public const float MaxPixelError = 1f;

        public static void ValidateProject(SpriteStudioExportResult result, SsLog log)
        {
            string folder = Path.GetDirectoryName(result.projectPath);
            XmlDocument Load(string file) { var d = new XmlDocument(); d.Load(Path.Combine(folder, file)); return d; }
            void Check(bool ok, string message) { if (!ok) throw new SsExportException("Project check failed: " + message); }

            XmlDocument project = Load(Path.GetFileName(result.projectPath));
            var cells = new List<HashSet<string>>();
            foreach (XmlNode n in project.SelectNodes("//cellmapNames/value"))
            {
                XmlDocument map = Load(n.InnerText);
                string image = map.SelectSingleNode("//imagePath").InnerText;
                Check(File.Exists(Path.Combine(folder, image)), $"{image} is missing");
                var texture = new Texture2D(2, 2);
                texture.LoadImage(File.ReadAllBytes(Path.Combine(folder, image)));
                Check($"{texture.width} {texture.height}" == map.SelectSingleNode("//pixelSize").InnerText, $"{image} does not have the size stated in {n.InnerText}");
                Object.DestroyImmediate(texture);
                cells.Add(new HashSet<string>(map.SelectNodes("//cell/name").Cast<XmlNode>().Select(c => c.InnerText)));
            }
            foreach (XmlNode n in project.SelectNodes("//animepackNames/value"))
            {
                XmlDocument pack = Load(n.InnerText);
                string[] names = pack.SelectNodes("//partList/value/name").Cast<XmlNode>().Select(p => p.InnerText).ToArray();
                Check(names.Distinct().Count() == names.Length, "part names are not unique");
                int index = 0;
                foreach (XmlNode p in pack.SelectNodes("//partList/value"))
                    Check(int.Parse(p["arrayIndex"].InnerText) == index && int.Parse(p["parentIndex"].InnerText) < index++, $"{p["name"].InnerText} comes before its parent");
                foreach (XmlNode v in pack.SelectNodes("//attribute[@tag='CELL']/key/value"))
                    Check(cells[int.Parse(v["mapId"].InnerText)].Contains(v["name"].InnerText), $"cell {v["name"].InnerText} does not exist");
                var meshNames = new HashSet<string>(pack.SelectNodes("//partList/value[type='mesh']/name").Cast<XmlNode>().Select(m => m.InnerText));
                foreach (XmlNode k in pack.SelectNodes("//anime/partAnimes/partAnime[attributes/attribute/@tag='CELL']"))
                    Check(!meshNames.Contains(k["partName"].InnerText) || k.ParentNode.ParentNode["isSetup"].InnerText == "1", $"mesh {k["partName"].InnerText} has cell keys outside Setup");
                Check(pack.SelectNodes("//meshList/value").Count == pack.SelectNodes("//partList/value[type='mesh']").Count, "every mesh needs one binding list");
            }
            log.Info("Project structure is valid: all files, cells, parents and bindings resolve.");
        }

        public static SsValidationReport ValidateSsbp(SpriteStudioExportResult result, SpriteStudioExportSettings settings, SsLog log)
        {
            SsCharacter c = result.character;
            var ssbp = new SsbpReader(result.ssbpPath);
            if (ssbp.version != SsbpReader.SupportedVersion) throw new SsExportException($"The converter wrote .ssbp version {ssbp.version}; expected {SsbpReader.SupportedVersion}.");
            var report = new SsValidationReport();
            using (var poser = new CharacterPoser(settings.prefab))
            {
                Dictionary<SpriteRenderer, SsPart> parts = c.parts.Where(p => p.drawsRenderer).ToDictionary(p => poser.transforms[p.sourceIndex].GetComponent<SpriteRenderer>());
                foreach (SsAnimation source in c.animations)
                {
                    SsbpReader.Pack pack = ssbp.packs.FirstOrDefault(p => p.name == c.PackOf(source));
                    if (pack == null || pack.parts.Length != c.parts.Count) throw new SsExportException("The .ssbp does not contain the exported part list.");
                    SsbpReader.Animation a = pack.animations.FirstOrDefault(x => x.name == source.name);
                    if (a == null) throw new SsExportException($"The .ssbp does not contain {source.name}.");
                    if (a.frames.Length != source.frameCount || a.fps != c.fps)
                        throw new SsExportException($"{source.name} has {a.frames.Length} frames at {a.fps} FPS; expected {source.frameCount} at {c.fps}.");
                    if (a.userData.Count != source.events.Count) throw new SsExportException($"{source.name} has {a.userData.Count} events; expected {source.events.Count}.");
                    CheckTextureCoordinates(ssbp, a, source, c);
                    SsAnimationReport r = Compare(ssbp, pack, a, source, c, poser, parts);
                    report.animations.Add(r);
                    string line = $"{r.name}: {r.frames} frames, {r.comparedPoints} points, max error {r.maxError:0.000} px ({r.worstPart}, frame {r.worstFrame}), mean {r.MeanError:0.0000} px, " +
                                  $"visibility mismatches {r.visibilityMismatches}, order mismatches {r.orderMismatches}, color mismatches {r.colorMismatches}" + (source.loop ? $", loop seam {r.loopSeam:0.000} px" : "");
                    if (r.Passed) log.Info("PASS " + line); else log.Error("FAIL " + line);
                }
            }
            return report;
        }

        /// <summary>
        /// The same comparison for the SS5 file. A mesh is a set of tiles there, so each mesh vertex is looked up in the
        /// tile that shows its texture position, and moved the way the player moves that tile.
        /// </summary>
        public static SsValidationReport ValidateSs5(SpriteStudioExportResult result, SpriteStudioExportSettings settings, SsLog log)
        {
            SsCharacter c = result.character;
            var ssbp = new SsbpReader(result.ss5Path);
            if (ssbp.version != SsbpReader.LegacyVersion || !ssbp.packs.Select(p => p.name).SequenceEqual(c.Packs.Select(p => p.name)) || ssbp.packs.Any(p => p.parts.Length > Ss5SsbpWriter.MaxParts)) throw new SsExportException("The SS5 .ssbp has the wrong version, name or part count.");
            var report = new SsValidationReport();
            using (var poser = new CharacterPoser(settings.prefab))
            {
                Dictionary<SpriteRenderer, SsPart> parts = c.parts.Where(p => p.drawsRenderer).ToDictionary(p => poser.transforms[p.sourceIndex].GetComponent<SpriteRenderer>());
                foreach (SsAnimation source in c.animations)
                {
                    SsbpReader.Pack pack = ssbp.packs.Single(p => p.name == c.PackOf(source));
                    SsbpReader.Animation a = pack.animations.Single(x => x.name == source.name);
                    if (a.frames.Length != source.frameCount || a.fps != c.fps || !a.userData.Select(u => (u.frame, u.text)).SequenceEqual(source.events.OrderBy(e => e.frame).Select(e => (e.frame, e.text))))
                        throw new SsExportException($"{source.name} has the wrong length, speed or events in the SS5 .ssbp.");
                    SsAnimationReport r = CompareSs5(ssbp, pack, a, source, c, poser, parts);
                    report.animations.Add(r);
                    string line = $"SS5 {r.name}: {r.frames} frames, {r.comparedPoints} points, max error {r.maxError:0.000} px ({r.worstPart}, frame {r.worstFrame}), mean {r.MeanError:0.0000} px, " +
                                  $"visibility mismatches {r.visibilityMismatches}, order mismatches {r.orderMismatches}, color mismatches {r.colorMismatches}";
                    // A mesh that needs more tiles than fit is reported with a warning by the writer.
                    if (r.Passed) log.Info("PASS " + line); else if (r.OnlyInexact) log.Warn(line); else log.Error("FAIL " + line);
                }
            }
            return report;
        }

        private static SsAnimationReport CompareSs5(SsbpReader ssbp, SsbpReader.Pack pack, SsbpReader.Animation a, SsAnimation source, SsCharacter c, CharacterPoser poser, Dictionary<SpriteRenderer, SsPart> parts)
        {
            var report = new SsAnimationReport { name = a.name, frames = a.frames.Length, worstPart = "none" };
            string MeshOf(SsbpReader.State s) => ssbp.cells[s.cell].name.Split(new[] { Ss5SsbpWriter.TileMark }, System.StringSplitOptions.None)[0];
            poser.ResetPose();
            for (int f = 0; f < a.frames.Length; f++)
            {
                source.Sample(poser, f, c.fps);
                SsbpReader.State[] frame = a.frames[f];
                Matrix4x4[] matrices = SsbpReader.Matrices(pack, frame);
                int[] drawn = Enumerable.Range(0, frame.Length).Where(i => frame[i].visible).OrderBy(i => frame[i].priority).ToArray();
                ILookup<string, int> tiles = drawn.Where(i => i >= c.parts.Count).ToLookup(i => MeshOf(frame[i]));
                foreach (var pair in parts)
                {
                    SsPart part = pair.Value;
                    SsCell cell = source.frames[part.index][f].cell;
                    bool mesh = part.type == SsPartType.Mesh, visible = CharacterPoser.IsVisible(pair.Key);
                    if (visible != (mesh ? cell != null && tiles.Contains(cell.name) && source.frames[part.index][f].visible : frame[part.index].visible)) { report.visibilityMismatches++; continue; }
                    if (!visible) continue;
                    int[] shown = mesh ? tiles[cell.name].ToArray() : new[] { part.index };
                    bool SameColor(int i) => Mathf.Abs(frame[i].alpha - pair.Key.color.a * 255) <= 1.5f && SameRgb(frame[i].color, pair.Key.color);
                    if (mesh ? !shown.Any(SameColor) : !SameColor(part.index)) report.colorMismatches++;
                    Vector2[] expected = UnityPoints(pair.Key, c.pixelsPerUnit);
                    if (!mesh)
                    {
                        Vector2[] actual = ssbp.DrawnPoints(a, frame[part.index], part.index, matrices[part.index]);
                        for (int i = 0; i < 4; i++) report.Add(Vector2.Distance(expected[i], actual[i]), part.name, f);
                        continue;
                    }
                    var quads = shown.Select(i => (points: ssbp.DrawnPoints(a, frame[i], i, matrices[i]), uvs: SsbpPlayback.CellUvs(ssbp.cells[frame[i].cell].uv, frame[i]))).ToArray();
                    int found = 0;
                    for (int i = 0; i < expected.Length; i++)
                    {
                        var uv = new Vector2((cell.x + cell.meshPoints[i].x) / cell.map.width, (cell.y + cell.meshPoints[i].y) / cell.map.height);
                        // Two parts can show the same sprite, so take the tile that fits best. Empty tiles are left out.
                        float error = quads.Where(q => Within(q.uvs, uv)).Select(q => Vector2.Distance(OnQuad(q.points, q.uvs, uv), expected[i])).DefaultIfEmpty(-1).Min();
                        if (error < 0) continue;
                        found++;
                        report.Add(error, part.name, f);
                    }
                    if (found == 0) report.visibilityMismatches++;
                }
                var ssOrder = new List<string>();
                foreach (int i in drawn)
                {
                    string name = i < c.parts.Count ? "part " + i : "mesh " + MeshOf(frame[i]);
                    if (ssOrder.Count == 0 || ssOrder[ssOrder.Count - 1] != name) ssOrder.Add(name);
                }
                var unityOrder = new List<string>();
                foreach (SpriteRenderer r in poser.DrawOrder().Where(CharacterPoser.IsVisible))
                {
                    string name = parts[r].type == SsPartType.Mesh ? "mesh " + source.frames[parts[r].index][f].cell.name : "part " + parts[r].index;
                    if (unityOrder.Count == 0 || unityOrder[unityOrder.Count - 1] != name) unityOrder.Add(name);
                }
                if (!unityOrder.SequenceEqual(ssOrder)) report.orderMismatches++;
            }
            if (source.loop) report.loopSeam = LoopSeam(source.clips[0].clip, c, poser);
            return report;
        }

        private static bool Within(Vector2[] uvs, Vector2 uv) => uv.x >= uvs[0].x - 1e-6f && uv.x <= uvs[3].x + 1e-6f && uv.y >= uvs[0].y - 1e-6f && uv.y <= uvs[3].y + 1e-6f;

        /// <summary>Cocos2d-x draws a quad as two triangles that share the edge from top right to bottom left.</summary>
        private static Vector2 OnQuad(Vector2[] p, Vector2[] uvs, Vector2 uv)
        {
            float u = (uv.x - uvs[0].x) / (uvs[3].x - uvs[0].x), v = (uv.y - uvs[0].y) / (uvs[3].y - uvs[0].y);
            return u + v <= 1 ? p[0] + (p[1] - p[0]) * u + (p[2] - p[0]) * v : p[3] + (p[2] - p[3]) * (1 - u) + (p[1] - p[3]) * (1 - v);
        }

        /// <summary>Both kinds of texture coordinates must be 0..1 and point at the right pixels of the exported image.</summary>
        private static void CheckTextureCoordinates(SsbpReader ssbp, SsbpReader.Animation a, SsAnimation source, SsCharacter c)
        {
            foreach (SsPart part in c.parts.Where(p => p.drawsRenderer))
                for (int f = 0; f < source.frameCount; f++)
                {
                    SsCell cell = source.frames[part.index][f].cell;
                    if (cell == null || !source.frames[part.index][f].visible) continue;
                    Vector2 Uv(Vector2 p) => new Vector2((cell.x + p.x) / cell.map.width, (cell.y + p.y) / cell.map.height);
                    Vector2[] expected, actual;
                    if (part.type == SsPartType.Mesh)
                    {
                        expected = cell.meshPoints.Select(Uv).ToArray();
                        actual = a.meshUv[part.index];
                        if (!a.meshTriangles[part.index].SequenceEqual(cell.triangles.Select(t => (int)t))) throw new SsExportException($"{a.name}: {part.name} has different triangles in the .ssbp.");
                    }
                    else
                    {
                        Vector4 uv = ssbp.cells[a.frames[f][part.index].cell].uv;
                        expected = new[] { Uv(Vector2.zero), Uv(new Vector2(cell.width, cell.height)) };
                        actual = new[] { new Vector2(uv.x, uv.y), new Vector2(uv.z, uv.w) };
                    }
                    if (expected.Length != actual.Length || expected.Where((e, i) => Vector2.Distance(e, actual[i]) > 1e-4f).Any())
                        throw new SsExportException($"{a.name}: {part.name} has wrong texture coordinates in the .ssbp (frame {f}).");
                    if (part.type == SsPartType.Mesh) break;     // stored once per animation
                }
        }

        private static SsAnimationReport Compare(SsbpReader ssbp, SsbpReader.Pack pack, SsbpReader.Animation a, SsAnimation source, SsCharacter c, CharacterPoser poser, Dictionary<SpriteRenderer, SsPart> parts)
        {
            var report = new SsAnimationReport { name = a.name, frames = a.frames.Length, worstPart = "none" };
            poser.ResetPose();
            for (int f = 0; f < a.frames.Length; f++)
            {
                source.Sample(poser, f, c.fps);
                SsbpReader.State[] frame = a.frames[f];
                Matrix4x4[] matrices = SsbpReader.Matrices(pack, frame);
                foreach (var pair in parts)
                {
                    SsbpReader.State s = frame[pair.Value.index];
                    bool visible = CharacterPoser.IsVisible(pair.Key);
                    if (s.visible != visible) { report.visibilityMismatches++; continue; }
                    if (!visible) continue;
                    if (Mathf.Abs(s.alpha - pair.Key.color.a * 255) > 1.5f || !SameRgb(s.color, pair.Key.color)) report.colorMismatches++;
                    Vector2[] expected = UnityPoints(pair.Key, c.pixelsPerUnit), actual = ssbp.DrawnPoints(a, s, pair.Value.index, matrices[pair.Value.index]);
                    if (expected.Length != actual.Length) throw new SsExportException($"{a.name}: {pair.Value.name} has {actual.Length} points; expected {expected.Length}.");
                    for (int i = 0; i < expected.Length; i++) report.Add(Vector2.Distance(expected[i], actual[i]), pair.Value.name, f);
                }
                int[] unityOrder = poser.DrawOrder().Where(CharacterPoser.IsVisible).Select(r => parts[r].index).ToArray();
                int[] ssOrder = parts.Values.Where(p => frame[p.index].visible).OrderBy(p => frame[p.index].priority).ThenBy(p => p.index).Select(p => p.index).ToArray();
                if (!unityOrder.SequenceEqual(ssOrder)) report.orderMismatches++;
            }
            if (source.loop) report.loopSeam = LoopSeam(source.clips[0].clip, c, poser);
            return report;
        }

        /// <summary>Distance between the clip's end pose, which is left out of the export, and its first frame.</summary>
        private static float LoopSeam(AnimationClip clip, SsCharacter c, CharacterPoser poser)
        {
            Dictionary<SpriteRenderer, Vector2[]> At(float time)
            {
                poser.Sample(clip, time);
                return poser.renderers.Where(CharacterPoser.IsVisible).ToDictionary(r => r, r => UnityPoints(r, c.pixelsPerUnit));
            }
            Dictionary<SpriteRenderer, Vector2[]> first = At(0), last = At(clip.length - 1e-5f);
            return first.Keys.Where(last.ContainsKey).SelectMany(r => first[r].Zip(last[r], Vector2.Distance)).DefaultIfEmpty(0).Max();
        }

        private static bool SameRgb(Color32 a, Color32 b) => Mathf.Abs(a.r - b.r) <= 1 && Mathf.Abs(a.g - b.g) <= 1 && Mathf.Abs(a.b - b.b) <= 1;

        /// <summary>Where Unity draws a renderer, in export pixels, with full-precision weights for skinned sprites.</summary>
        public static Vector2[] UnityPoints(SpriteRenderer r, float ppu)
        {
            Sprite sprite = r.sprite;
            if (r.TryGetComponent(out SpriteSkin skin) && skin.enabled && sprite.GetBindPoses().Length is var count && count > 0 && skin.boneTransforms.Length == count)
            {
                Matrix4x4[] bones = sprite.GetBindPoses().ToArray().Select((b, i) => skin.boneTransforms[i].localToWorldMatrix * b).ToArray();
                Vector3[] positions = sprite.GetVertexAttribute<Vector3>(VertexAttribute.Position).ToArray();
                BoneWeight[] weights = sprite.GetVertexAttribute<BoneWeight>(VertexAttribute.BlendWeight).ToArray();
                return positions.Select((p, i) =>
                {
                    BoneWeight w = weights[i];
                    Vector3 v = bones[w.boneIndex0].MultiplyPoint3x4(p) * w.weight0 + bones[w.boneIndex1].MultiplyPoint3x4(p) * w.weight1 +
                                bones[w.boneIndex2].MultiplyPoint3x4(p) * w.weight2 + bones[w.boneIndex3].MultiplyPoint3x4(p) * w.weight3;
                    return (Vector2)v * ppu;
                }).ToArray();
            }
            float left = -sprite.pivot.x / sprite.pixelsPerUnit, bottom = -sprite.pivot.y / sprite.pixelsPerUnit;
            float right = left + sprite.rect.width / sprite.pixelsPerUnit, top = bottom + sprite.rect.height / sprite.pixelsPerUnit;
            var flip = new Vector2(r.flipX ? -1 : 1, r.flipY ? -1 : 1);
            return new[] { new Vector2(left, top), new Vector2(right, top), new Vector2(left, bottom), new Vector2(right, bottom) }
                .Select(p => (Vector2)r.transform.TransformPoint(p * flip) * ppu).ToArray();
        }
    }
}
