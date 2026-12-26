using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.U2D.Animation;

namespace SpriteStudioExporter
{
    /// <summary>
    /// Renders the Unity character and the converted .ssbp with the same camera and measures how the images differ.
    /// The .ssbp side uses only the .ssbp and the exported PNG files.
    /// </summary>
    public static class SpriteStudioVisualComparer
    {
        private const int Size = 512, SheetFrames = 6;
        private const int VisibleDifference = 32;    // of 255, in any channel
        private static readonly Color Background = new Color(.35f, .55f, .45f);

        /// <summary>Writes one sheet per animation (Unity, .ssbp, difference) and logs the share of differing pixels.</summary>
        public static List<string> Compare(SsCharacter c, string ssbpPath, SpriteStudioExportSettings settings, SsLog log)
        {
            MethodInfo deform = typeof(SpriteSkin).GetMethod("DeformForPreviewUpdate", BindingFlags.Instance | BindingFlags.NonPublic);
            if (deform == null) throw new SsExportException("This version of the 2D Animation package cannot deform skins for an editor preview.");
            var ssbp = new SsbpReader(ssbpPath);
            string folder = Path.Combine(Path.GetDirectoryName(ssbpPath), "Comparison");
            Directory.CreateDirectory(folder);
            var files = new List<string>();
            using (var poser = new CharacterPoser(settings.prefab))
            {
                SpriteSkin[] skins = poser.root.GetComponentsInChildren<SpriteSkin>(true);
                foreach (SsAnimation source in c.animations)
                {
                    SsbpReader.Pack pack = ssbp.packs.First(p => p.name == c.PackOf(source));
                    SsbpReader.Animation a = pack.animations.First(x => x.name == source.name);
                    using var stage = new SsbpRenderer(poser.scene, ssbp, pack, Path.GetDirectoryName(ssbpPath), Size, c.pixelsPerUnit,
                        -Vector2.Scale(c.canvasPivot, c.canvasSize), Mathf.Max(c.canvasSize.x, c.canvasSize.y), Background);
                    int count = a.frames.Length, columns = Mathf.Min(SheetFrames, count);
                    int[] shown = Enumerable.Range(0, columns).Select(i => columns == 1 ? 0 : Mathf.RoundToInt(i * (count - 1) / (columns - 1f))).ToArray();
                    var sheet = new Texture2D(columns * Size, 3 * Size, TextureFormat.RGB24, false);
                    float worst = 0; int worstFrame = 0; double sum = 0;
                    poser.ResetPose();
                    for (int f = 0; f < count; f++)
                    {
                        source.Sample(poser, f, c.fps);
                        poser.root.SetActive(true);
                        stage.Hide();
                        foreach (SpriteSkin skin in skins) if (skin.isActiveAndEnabled) deform.Invoke(skin, null);
                        Color32[] unity = stage.ReadPixels();
                        poser.root.SetActive(false);
                        stage.Show(a, f);
                        Color32[] ss = stage.ReadPixels();

                        var difference = new Color32[unity.Length];
                        int different = 0, covered = 0;
                        Color32 empty = unity[0];
                        for (int i = 0; i < unity.Length; i++)
                        {
                            int d = Mathf.Max(Mathf.Abs(unity[i].r - ss[i].r), Mathf.Abs(unity[i].g - ss[i].g), Mathf.Abs(unity[i].b - ss[i].b));
                            if (d > VisibleDifference) different++;
                            if (Differs(unity[i], empty) || Differs(ss[i], empty)) covered++;
                            byte v = (byte)Mathf.Min(255, d * 4);
                            difference[i] = new Color32(v, v, v, 255);
                        }
                        if (covered == 0) throw new SsExportException($"{source.name}: frame {f} rendered empty, so the images cannot be compared.");
                        float share = different / (float)covered;
                        sum += share;
                        if (share > worst) { worst = share; worstFrame = f; }
                        int column = Array.IndexOf(shown, f);
                        if (column < 0) continue;
                        sheet.SetPixels32(column * Size, 2 * Size, Size, Size, unity);
                        sheet.SetPixels32(column * Size, Size, Size, Size, ss);
                        sheet.SetPixels32(column * Size, 0, Size, Size, difference);
                    }
                    string file = Path.Combine(folder, source.name + ".png");
                    File.WriteAllBytes(file, sheet.EncodeToPNG());
                    UnityEngine.Object.DestroyImmediate(sheet);
                    files.Add(file);
                    log.Info($"Images {source.name}: {count} frames compared, visibly different pixels {sum / count:P3} on average, {worst:P3} at worst (frame {worstFrame}). " +
                             $"Sheet of frames {string.Join(", ", shown)}: {file}");
                }
            }
            return files;
        }

        private static bool Differs(Color32 a, Color32 b) => a.r != b.r || a.g != b.g || a.b != b.b;
    }
}
