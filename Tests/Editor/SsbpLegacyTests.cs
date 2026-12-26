using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SpriteStudioExporter.Tests
{
    /// <summary>Writes a small version 4 file following SS5PlayerData.h and checks how it is read and drawn.</summary>
    public class SsbpLegacyTests
    {
        private const string Folder = "Temp/SsbpLegacyTests";
        private string path;

        /// <summary>Collects blocks and fills in the offsets between them.</summary>
        private class Blob
        {
            public readonly List<byte> bytes = new List<byte>();
            public int At => bytes.Count;
            public Blob S(params int[] v) { foreach (int x in v) bytes.AddRange(BitConverter.GetBytes((short)x)); return this; }
            public Blob I(params int[] v) { foreach (int x in v) bytes.AddRange(BitConverter.GetBytes(x)); return this; }
            public Blob F(params float[] v) { foreach (float x in v) bytes.AddRange(BitConverter.GetBytes(x)); return this; }
            public int Text(string s) { int at = At; bytes.AddRange(Encoding.UTF8.GetBytes(s + "\0")); while (At % 4 != 0) bytes.Add(0); return at; }
            public void Set(int at, int v) { byte[] b = BitConverter.GetBytes(v); for (int i = 0; i < 4; i++) bytes[at + i] = b[i]; }
        }

        [SetUp]
        public void Write()
        {
            var b = new Blob();
            b.I(0x42505353, 4, 0, 0, 0, 0, 0).S(1, 2, 0, 0);
            int empty = b.Text(""), image = b.Text("red.png"), cellName = b.Text("cell"), main = b.Text("main"), sub = b.Text("sub"), move = b.Text("move"),
                reference = b.Text("sub/move"), hit = b.Text("hit");
            b.Set(12, empty);
            int map = b.At; b.I(cellName, image).S(0, 0, 0, 0);
            b.Set(16, b.At);
            b.I(cellName, map).S(0, 0, 0, 20, 10, 0).F(.5f, .5f, 0, 0, 1, 1);        // pivot at the right end of the lower edge

            int Parts(params (int parent, int type, int blend, int reference)[] parts)
            {
                int at = b.At;
                for (int i = 0; i < parts.Length; i++) b.I(cellName).S(i, parts[i].parent, parts[i].type, 0, parts[i].blend, 0).I(parts[i].reference, empty, empty);
                return at;
            }
            int Initial(int count)
            {
                int at = b.At;
                for (int i = 0; i < count; i++) b.S(i, 0).I(0).S(-1, 255).F(0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 0, 0, 0, 0, 0, 1, 1, 0).I(0, 0, 0, 0).F(1).I(0, 0, 0).F(1).I(0);
                return at;
            }
            int Animation(int initial, int user, params int[] frames)
            {
                int table = b.At; b.I(frames);
                int at = b.At; b.I(move, initial, table, user, 0).S(frames.Length, 30, 0, 100, 100, 0).F(0, 0);
                return at;
            }

            // Two frames of one sprite, moved to the right on the second.
            int subParts = Parts((-1, 0, 0, empty), (0, 1, 0, empty)), subInitial = Initial(2);
            int sub0 = b.At; b.S(0).I(0).S(1).I(1 << 3).S(0);
            int sub1 = b.At; b.S(0).I(0).S(1).I(1 << 3 | 1 << 4).S(0).F(7);
            int subAnimation = Animation(subInitial, 0, sub0, sub1);

            // Stored order is draw order: the placed animation first, then a flipped, resized, additive sprite with a color.
            int mainParts = Parts((-1, 0, 0, empty), (0, 1, 2, empty), (0, 3, 0, reference)), mainInitial = Initial(3);
            int main0 = b.At;
            b.S(0).I(1 << 4).F(100);
            b.S(2).I(1 << 5 | 1 << 14 | 1 << 25).F(50).S(128).I(0, 0, 1, 1).F(1).I(0);
            b.S(1).I(1 << 1 | 1 << 3 | 1 << 15 | 1 << 16 | 1 << 17).S(0).F(40).S(1).S(3, -2).S(16 << 8 | 0).F(.5f).I(unchecked((int)0xFF0000FF));
            int event0 = b.At; b.S(1, 8, 0, 3).I(hit);
            int users = b.At; b.I(event0);
            int mainAnimation = Animation(mainInitial, users, main0);

            b.Set(20, b.At);
            b.I(main, mainParts, mainAnimation).S(3, 1).I(sub, subParts, subAnimation).S(2, 1);
            Directory.CreateDirectory(Folder);
            path = Path.Combine(Folder, "legacy.ssbp");
            File.WriteAllBytes(path, b.bytes.ToArray());
            var red = new Texture2D(20, 10);
            red.SetPixels32(Enumerable.Repeat(new Color32(200, 0, 0, 255), 200).ToArray());
            File.WriteAllBytes(Path.Combine(Folder, "red.png"), red.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(red);
        }

        [TearDown] public void Clean() { if (Directory.Exists(Folder)) Directory.Delete(Folder, true); }

        [Test]
        public void ReadsOrderPlacementColorAndEvents()
        {
            var ssbp = new SsbpReader(path);
            Assert.AreEqual(4, ssbp.version);
            Assert.AreEqual((0, 0, "hit"), ssbp.packs[0].animations[0].userData.Single());
            List<SsbpDrawCall> calls = SsbpPlayback.Frame(ssbp, ssbp.packs[0], ssbp.packs[0].animations[0], 0);
            Assert.AreEqual(2, calls.Count);
            // Placed animation: root x 100, own y 50; the pivot is the lower right corner.
            Assert.AreEqual(new Vector2(80, 60), calls[0].points[0]);
            Assert.AreEqual(new Vector2(100, 50), calls[0].points[3]);
            Assert.AreEqual(128 / 255f, calls[0].opacity, .001f);
            // Flipped: the pivot is on the left, the width grows around the middle, and one corner is moved.
            Assert.AreEqual(new Vector2(90 + 3, 10 - 2), calls[1].points[0]);
            Assert.AreEqual(new Vector2(130, 0), calls[1].points[3]);
            Assert.AreEqual(new Vector2(1, 0), calls[1].uvs[0]);
            Assert.AreEqual(2, calls[1].partBlend);
            Assert.AreEqual(0, calls[1].colorBlend);
            Assert.AreEqual(new Color32(0, 0, 255, 128), calls[1].colors[0]);
        }

        [TestCase(0, 0, 10, 0)]
        [TestCase(12, 0, 10, 2)]
        [TestCase(12, 2, 10, 7)]       // reverse
        [TestCase(12, 4, 10, 7)]       // second half of a ping-pong
        [TestCase(35, 0, 2, 9)]        // stops on the last frame
        [TestCase(35, 1, 2, 5)]        // endless
        public void PlacedAnimationsLoop(int frame, int flags, int loops, int expected) =>
            Assert.AreEqual(expected, SsbpPlayback.InstanceFrame(new SsbpReader.Instance { set = true, start = 0, end = 9, loops = loops, speed = 1, flags = flags }, frame));

        private static int VisiblePixels(SsbpPreviewPanel panel)
        {
            var image = (RenderTexture)panel.Image;
            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = image;
            var copy = new Texture2D(image.width, image.height, TextureFormat.RGB24, false);
            copy.ReadPixels(new Rect(0, 0, image.width, image.height), 0, 0);
            RenderTexture.active = previous;
            Color32[] pixels = copy.GetPixels32();
            UnityEngine.Object.DestroyImmediate(copy);
            return pixels.Count(p => Mathf.Abs(p.r - pixels[0].r) + Mathf.Abs(p.g - pixels[0].g) + Mathf.Abs(p.b - pixels[0].b) > 12);
        }

        [Test]
        public void PreviewDrawsAgainAfterUnityDestroysItsTextures([Values] bool switchAnimation)
        {
            var panel = new SsbpPreviewPanel();
            try
            {
                panel.Load(path);
                panel.Tick();
                Assert.Greater(VisiblePixels(panel), 0);
                UnityEngine.Object.DestroyImmediate(panel.Image);      // as when a scene is opened
                if (switchAnimation) panel.Select(1);
                Assert.IsTrue(panel.Tick());
                Assert.IsNull(panel.Error);
                Assert.Greater(VisiblePixels(panel), 0);
                Assert.IsFalse(panel.Tick(), "It should not redraw forever.");
            }
            finally { panel.Dispose(); }
        }

        [Test]
        public void ImagesAreFoundByNameAndSize()
        {
            string other = Path.Combine(Folder, "images");
            Directory.CreateDirectory(other);
            var wrong = new Texture2D(40, 10);
            File.WriteAllBytes(Path.Combine(other, "red.png"), wrong.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(wrong);
            var empty = new Texture2D(20, 10);                 // the right size, but nothing where the cell is
            empty.SetPixels32(new Color32[200]);
            File.WriteAllBytes(Path.Combine(other, "red (1).png"), empty.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(empty);
            File.Move(Path.Combine(Folder, "red.png"), Path.Combine(other, "red (2).png"));
            var ssbp = new SsbpReader(path);
            CollectionAssert.AreEqual(new[] { "red.png" }, new SsbpImages(ssbp, Folder).Missing);
            Assert.AreEqual("red (2).png", Path.GetFileName(new SsbpImages(ssbp, Folder, other).Find("red.png")));
        }

        [Test]
        public void ColorsBlendLikeTheGame()
        {
            var ssbp = new SsbpReader(path);
            Scene scene = EditorSceneManager.NewPreviewScene();
            var renderer = new SsbpRenderer(scene, ssbp, ssbp.packs[0], Folder, 100, 100, new Vector2(100, 30), 100, new Color32(40, 80, 120, 255), true);
            try
            {
                renderer.Show(ssbp.packs[0].animations[0], 0);
                Color32[] pixels = renderer.ReadPixels();
                void Same(int x, int y, int r, int g, int b)
                {
                    Color32 c = pixels[(y - 30 + 50) * 100 + x - 100 + 50];
                    Assert.IsTrue(Mathf.Abs(c.r - r) <= 2 && Mathf.Abs(c.g - g) <= 2 && Mathf.Abs(c.b - b) <= 2, $"({x},{y}) is {c}; expected {r},{g},{b}");
                }
                Same(60, 70, 40, 80, 120);                 // background
                Same(90, 55, 120, 40, 60);                 // red at half opacity
                Same(110, 5, 140, 80, 248);                // half red, half blue, added
            }
            finally { renderer.Dispose(); EditorSceneManager.ClosePreviewScene(scene); }
        }
    }
}
