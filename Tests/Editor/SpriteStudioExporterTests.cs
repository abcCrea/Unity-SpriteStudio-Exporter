using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace SpriteStudioExporter.Tests
{
    public class ConversionMathTests
    {
        [Test]
        public void PivotsAndCellPointsUseSpriteStudioSpace()
        {
            Assert.AreEqual(Vector2.zero, SpriteStudioCoordinateConverter.CellPivot(new Vector2(50, 20), new Vector2(100, 40)));
            Assert.AreEqual(new Vector2(-.5f, .5f), SpriteStudioCoordinateConverter.CellPivot(new Vector2(0, 40), new Vector2(100, 40)));
            // One unit up from a bottom-left pivot is 100 pixels above the bottom of a 150 pixel cell.
            Assert.AreEqual(new Vector2(0, 50), SpriteStudioCoordinateConverter.CellPoint(Vector2.up, 100, Vector2.zero, 150));
        }

        [Test]
        public void AnglesContinueAcrossHalfTurn() => Assert.AreEqual(190f, SpriteStudioCoordinateConverter.Unwrap(170, -170), .001f);

        [Test]
        public void HalfTurnAroundYBecomesAMirror()
        {
            Assert.IsTrue(SpriteStudioCoordinateConverter.Flatten(Quaternion.Euler(0, 180, 0), Vector3.one, out float angle, out Vector2 scale));
            Vector2 right = Quaternion.Euler(0, 0, angle) * new Vector3(scale.x, 0), up = Quaternion.Euler(0, 0, angle) * new Vector3(0, scale.y);
            Assert.Less(Vector2.Distance(Vector2.left, right), .001f);
            Assert.Less(Vector2.Distance(Vector2.up, up), .001f);
            Assert.IsFalse(SpriteStudioCoordinateConverter.Flatten(Quaternion.Euler(30, 0, 0), Vector3.one, out _, out _));
        }

        [Test]
        public void WeightsAlwaysTotalOneHundred()
        {
            CollectionAssert.AreEqual(new[] { 34, 33, 33 }, SpriteStudioCoordinateConverter.IntegerWeights(new[] { 1f, 1f, 1f }));
            foreach (float w in new[] { .001f, .333f, .5049f, .996f })
                Assert.AreEqual(100, SpriteStudioCoordinateConverter.IntegerWeights(new[] { w, 1 - w }).Sum());
        }

        [TestCase(1.5f, true, 90)]
        [TestCase(16 / 60f, true, 16)]
        [TestCase(44 / 60f, false, 45)]
        public void FrameCountDropsOnlyALoopsDuplicateEnd(float length, bool loop, int expected) =>
            Assert.AreEqual(expected, AnimationSamplingUtility.FrameCount(length, 60, loop));

        [Test]
        public void ReducedKeysReproduceEveryFrame()
        {
            float[] values = Enumerable.Range(0, 60).Select(i => i < 20 ? i : 20 + 5 * Mathf.Sin(i * .3f)).ToArray();
            List<SsKey> keys = AnimationSamplingUtility.ReduceLinear(values, .01f);
            Assert.Less(keys.Count, 45);
            for (int i = 0; i < values.Length; i++) Assert.AreEqual(values[i], AnimationSamplingUtility.Evaluate(keys, i), .011f);
            Assert.AreEqual(1, AnimationSamplingUtility.ReduceLinear(new[] { 3f, 3f, 3f }, .01f).Count);
        }

        [Test]
        public void DirectKeysFollowTheUnityCurve()
        {
            var curve = new AnimationCurve(new Keyframe(0, 0, 0, 2), new Keyframe(.5f, 1, -1, -1), new Keyframe(1, 0, 3, 0));
            List<SsKey> keys = AnimationSamplingUtility.DirectKeys(curve, 60, 61, 10);
            Assert.AreEqual(3, keys.Count);
            for (int f = 0; f <= 60; f++) Assert.AreEqual(curve.Evaluate(f / 60f) * 10, AnimationSamplingUtility.Evaluate(keys, f), .15f);
        }

        [Test]
        public void PackedRectanglesStayInsideAndApart()
        {
            var random = new System.Random(1);
            Vector2Int[] sizes = Enumerable.Range(0, 60).Select(_ => new Vector2Int(random.Next(5, 200), random.Next(5, 200))).ToArray();
            Assert.IsTrue(SpriteStudioAtlasBuilder.Pack(sizes, 4096, out Vector2Int size, out Vector2Int[] places));
            RectInt[] rects = sizes.Select((s, i) => new RectInt(places[i], s)).ToArray();
            foreach (RectInt r in rects) Assert.IsTrue(r.xMin >= 0 && r.yMin >= 0 && r.xMax <= size.x && r.yMax <= size.y);
            for (int i = 0; i < rects.Length; i++)
                for (int j = i + 1; j < rects.Length; j++) Assert.IsFalse(rects[i].Overlaps(rects[j]));
            Assert.IsFalse(SpriteStudioAtlasBuilder.Pack(new[] { new Vector2Int(65, 10) }, 64, out _, out _));
        }

        [Test]
        public void TileGridsFollowMeshes()
        {
            Vector2[] mesh = Enumerable.Range(0, 21 * 11).Select(i => new Vector2(i % 21 * 10, i / 21 * 10)).ToArray();      // 200 x 100
            Ss5MeshTiler.Grid Grid(int size) => new Ss5MeshTiler.Grid(200, 100, size, r => r.x < 100, mesh);
            // Turning, stretching and skewing is exact, also at corners that no visible tile uses.
            Vector2 Skew(Vector2 p) => new Vector2(3 + p.x * .5f + p.y * .8f, 7 - p.y * 1.3f + p.x * .2f);
            Ss5MeshTiler.Grid grid = Grid(30);
            Vector2[] skewed = mesh.Select(Skew).ToArray(), corners = grid.Fit(skewed);
            Assert.Less(grid.Error(corners, skewed), .01f);
            for (int y = 0; y < grid.ys.Length; y++) for (int x = 0; x < grid.xs.Length; x++) Assert.Less(Vector2.Distance(Skew(new Vector2(grid.xs[x], grid.ys[y])), corners[grid.Corner(x, y)]), .05f);
            Assert.IsTrue(grid.tiles.All(t => t.rect.x < 100 && t.rect.width % 2 == 0 && t.rect.height % 2 == 0));
            // A bend needs small tiles.
            Vector2[] bent = mesh.Select(p => (Vector2)(Quaternion.Euler(0, 0, p.x * .4f) * new Vector3(0, 150 + p.y))).ToArray();
            float Error(int size) { Ss5MeshTiler.Grid g = Grid(size); return g.Error(g.Fit(bent), bent); }
            Assert.Greater(Error(200), 5);
            Assert.Less(Error(20), 1);
        }

        [Test]
        public void NamesAreAsciiAndUnique()
        {
            var names = new UnityAnimationExtractor.Names();
            Assert.AreEqual("Brazo_a", names.Unique("Brazo a"));
            Assert.AreEqual("Brazo_a_2", names.Unique("Brazoéa"));
            Assert.AreEqual("_", UnityAnimationExtractor.Names.Clean("手"));
        }
    }

    /// <summary>
    /// A character with nothing in common with Super Patch, built in memory: rigid only, two resolutions, flips, a tint,
    /// a sprite swap, a mirrored parent, siblings with equal names, and no Animator.
    /// </summary>
    public class SecondCharacterTests
    {
        private readonly List<UnityEngine.Object> made = new List<UnityEngine.Object>();
        private SpriteStudioExportSettings settings;
        private string folder;

        [SetUp]
        public void Build()
        {
            folder = Path.Combine("Temp", "SpriteStudioExporterTests");
            var texture = Keep(new Texture2D(96, 64, TextureFormat.RGBA32, false) { name = "Robot Parts" });
            texture.SetPixels32(Enumerable.Range(0, 96 * 64).Select(i => new Color32((byte)(i % 96 * 2), (byte)(i / 96 * 4), 90, 255)).ToArray());
            texture.Apply();
            Sprite body = Keep(Sprite.Create(texture, new Rect(0, 0, 48, 64), new Vector2(.5f, .1f), 64));
            Sprite open = Keep(Sprite.Create(texture, new Rect(48, 0, 24, 40), new Vector2(.2f, .8f), 32));
            Sprite shut = Keep(Sprite.Create(texture, new Rect(72, 8, 24, 32), new Vector2(.9f, .5f), 32));
            body.name = "Body"; open.name = "Hand"; shut.name = "Hand";

            var root = Keep(new GameObject("Robot 2"));
            SpriteRenderer torso = Part("Torso", root.transform, body, 1);
            torso.flipX = true;
            SpriteRenderer left = Part("Hand", torso.transform, open, 2), right = Part("Hand", torso.transform, shut, 0);
            left.transform.localPosition = new Vector3(-.5f, .5f);
            right.transform.localPosition = new Vector3(.5f, .5f);
            right.transform.localRotation = Quaternion.Euler(0, 180, 20);
            right.color = new Color(1, .5f, .25f, .5f);
            SpriteRenderer hat = Part("Hat", torso.transform, open, 3);
            hat.transform.localPosition = new Vector3(0, 1);

            var clip = Keep(new AnimationClip { name = "Wave", frameRate = 30 });
            void Curve(string path, Type type, string property, params Keyframe[] keys) =>
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(path, type, property), new AnimationCurve(keys));
            Curve("Torso", typeof(Transform), "localEulerAnglesRaw.z", new Keyframe(0, 0), new Keyframe(.5f, 200), new Keyframe(1, 0));
            Curve("Torso", typeof(Transform), "m_LocalScale.x", new Keyframe(0, 1), new Keyframe(1, 1.5f));
            Curve("Torso/Hat", typeof(Transform), "m_LocalPosition.y", new Keyframe(0, 1), new Keyframe(.4f, 1.6f), new Keyframe(1, 1));
            Curve("Torso/Hat", typeof(SpriteRenderer), "m_Color.a", new Keyframe(0, 1), new Keyframe(1, 0));
            AnimationUtility.SetObjectReferenceCurve(clip, EditorCurveBinding.PPtrCurve("Torso/Hat", typeof(SpriteRenderer), "m_Sprite"),
                new[] { new ObjectReferenceKeyframe { time = 0, value = open }, new ObjectReferenceKeyframe { time = .5f, value = shut } });
            AnimationUtility.SetAnimationEvents(clip, new[] { new AnimationEvent { time = .5f, functionName = "OnWave", stringParameter = "high" } });
            settings = new SpriteStudioExportSettings { prefab = root, clips = { clip }, frameRate = 30, outputFolder = folder };
        }

        [TearDown]
        public void Clean()
        {
            for (int i = made.Count - 1; i >= 0; i--) UnityEngine.Object.DestroyImmediate(made[i]);
            made.Clear();
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }

        private T Keep<T>(T o) where T : UnityEngine.Object { made.Add(o); return o; }

        private static SpriteRenderer Part(string name, Transform parent, Sprite sprite, int order)
        {
            var r = new GameObject(name).AddComponent<SpriteRenderer>();
            r.transform.SetParent(parent, false);
            r.sprite = sprite; r.sortingOrder = order;
            return r;
        }

        [Test]
        public void ProjectListsPartsParentFirstWithUniqueNames()
        {
            SpriteStudioExportResult result = SpriteStudioExportPipeline.GenerateProject(settings, new SsLog());
            var pack = new XmlDocument();
            pack.Load(Path.ChangeExtension(result.projectPath, ".ssae"));
            string[] names = pack.SelectNodes("//partList/value/name").Cast<XmlNode>().Select(n => n.InnerText).ToArray();
            CollectionAssert.AllItemsAreUnique(names);
            CollectionAssert.IsSubsetOf(new[] { "root", "Robot_2", "Torso", "Hand", "Hand_2", "Hat" }, names);
            Assert.AreEqual(31, result.character.animations[0].frameCount);
            Assert.AreEqual("OnWave:high", result.character.animations[0].events.Single().text);
            Assert.AreEqual(64, result.character.pixelsPerUnit);
        }

        [TestCase(SsSamplingMode.Baked, true)]
        [TestCase(SsSamplingMode.Baked, false)]
        [TestCase(SsSamplingMode.DirectKeys, true)]
        public void ConvertedSsbpMatchesUnity(SsSamplingMode mode, bool singleAtlas)
        {
            string converter = SpriteStudioConverterRunner.ConverterPath;
            if (!File.Exists(converter)) Assert.Ignore("Ss6Converter is not installed.");
            settings.samplingMode = mode;
            settings.singleAtlas = singleAtlas;
            var log = new SsLog();
            SpriteStudioExportResult result = SpriteStudioExportPipeline.ExportSsbp(settings, converter, log);
            Assert.IsTrue(result.validation.Passed, log.ToString());
        }

        [TestCase(true)]
        [TestCase(false)]
        public void Ss5SsbpMatchesUnityWithoutTheConverter(bool singleAtlas)
        {
            settings.singleAtlas = singleAtlas;
            settings.format = SsPlayerFormat.SS5;
            var log = new SsLog();
            SpriteStudioExportResult result = SpriteStudioExportPipeline.Export(settings, "missing.exe", log);
            Assert.IsNull(result.ssbpPath);
            Assert.IsTrue(result.ss5Validation.Passed, log.ToString());
            var ssbp = new SsbpReader(result.ss5Path);
            Assert.AreEqual(4, ssbp.version);
            CollectionAssert.AreEqual(new[] { (15, "OnWave:high") }, ssbp.packs[0].animations[0].userData.Select(u => (u.frame, u.text)));
            foreach (SsbpReader.Cell cell in ssbp.cells) Assert.IsTrue(File.Exists(Path.Combine(Path.GetDirectoryName(result.ss5Path), cell.image)), cell.image);
        }

        [Test]
        public void TextureScaleShrinksTheAtlasButNotTheCharacter()
        {
            settings.format = SsPlayerFormat.SS5;
            settings.pixelsPerUnit = 20;
            SsCellMap Export(float scale)
            {
                settings.textureScale = scale;
                var log = new SsLog();
                SpriteStudioExportResult result = SpriteStudioExportPipeline.Export(settings, "missing.exe", log);
                Assert.IsTrue(result.ss5Validation.Passed, log.ToString());     // every corner is where Unity has it
                return result.character.cellMaps.Single();
            }
            SsCellMap full = Export(1), half = Export(.5f);
            Assert.Less(half.width * half.height, full.width * full.height);
            Assert.AreEqual((24, 32), (half.cells[0].width, half.cells[0].height));
            Assert.AreEqual(new RectInt(0, 0, 48, 64), half.cells[0].source);
        }

        [TestCase(SsPlayerFormat.SS5)]
        [TestCase(SsPlayerFormat.SS6)]
        public void ClipsAreJoinedAndRenamedInPacksOfTheirOwn(SsPlayerFormat format)
        {
            string converter = SpriteStudioConverterRunner.ConverterPath;
            if (format == SsPlayerFormat.SS6 && !File.Exists(converter)) Assert.Ignore("Ss6Converter is not installed.");
            // The second clip leaves the hat alone, so the hat must return to the prefab's pose.
            var nod = Keep(new AnimationClip { name = "Nod", frameRate = 30 });
            AnimationUtility.SetEditorCurve(nod, EditorCurveBinding.FloatCurve("Torso", typeof(Transform), "localEulerAnglesRaw.z"), AnimationCurve.Linear(0, 0, .5f, 15));
            AnimationClip wave = settings.clips[0];
            SpriteStudioExportPipeline.GenerateProject(settings, new SsLog());
            settings.format = format;
            settings.packPerAnimation = true;
            settings.animations = new List<SsAnimationSource>
            {
                new SsAnimationSource { name = "01_wait", clips = { nod } },
                new SsAnimationSource { name = "05_win", clips = { wave, nod }, events = { new SsEvent { frame = 30, text = "[event:loopStart]" }, new SsEvent { frame = 45, text = "[event:loopEnd]" } } }
            };
            var log = new SsLog();
            SpriteStudioExportResult result = SpriteStudioExportPipeline.Export(settings, converter, log);
            Assert.IsTrue((format == SsPlayerFormat.SS5 ? result.ss5Validation : result.validation).Passed, log.ToString());     // every frame is where Unity has it
            var ssbp = new SsbpReader(result.ss5Path ?? result.ssbpPath);
            CollectionAssert.AreEqual(new[] { "01_wait/01_wait", "05_win/05_win" }, ssbp.packs.SelectMany(p => p.animations.Where(x => x.name != "Setup").Select(x => p.name + "/" + x.name)));
            SsbpReader.Animation win = ssbp.packs[1].animations.Single(x => x.name == "05_win");
            Assert.AreEqual(30 + 16, win.frames.Length);
            // The clip's own Unity event is replaced.
            CollectionAssert.AreEqual(new[] { (30, "[event:loopStart]"), (45, "[event:loopEnd]") }, win.userData.Select(u => (u.frame, u.text)));
            CollectionAssert.AreEquivalent(new[] { "01_wait.ssae", "05_win.ssae" }, Directory.GetFiles(settings.CharacterFolder, "*.ssae").Select(Path.GetFileName));
        }

        [Test]
        public void SwitchingToOneAtlasRemovesTheOldTextures()
        {
            settings.singleAtlas = false;
            SpriteStudioExportPipeline.GenerateProject(settings, new SsLog());
            string own = Path.Combine(settings.CharacterFolder, "notes.png");
            File.WriteAllText(own, "not from the exporter");
            settings.singleAtlas = true;
            SpriteStudioExportPipeline.GenerateProject(settings, new SsLog());
            string[] Files(string pattern) => Directory.GetFiles(settings.CharacterFolder, pattern).Select(Path.GetFileName).ToArray();
            CollectionAssert.AreEquivalent(new[] { "notes.png", "Robot_2_Atlas.png" }, Files("*.png"));
            CollectionAssert.AreEquivalent(new[] { "Robot_2_Atlas.ssce" }, Files("*.ssce"));
        }

        [Test]
        public void MeshTexturesArePaddedWithoutMovingTheArt()
        {
            Directory.CreateDirectory(folder);
            var texture = (Texture2D)made[0];                // 96 x 64
            var map = new SsCellMap { name = "Padded", imageFile = "Padded.png", texture = texture, width = 96, height = 64 };
            map.cells.Add(new SsCell { meshPoints = new Vector2[3] });
            SpriteStudioTextureExporter.Write(map, folder, new SsLog());
            Texture2D padded = Keep(new Texture2D(2, 2));
            padded.LoadImage(File.ReadAllBytes(Path.Combine(folder, "Padded.png")));
            Assert.AreEqual((128, 64), (padded.width, padded.height));
            Assert.AreEqual((128, 64), (map.width, map.height));
            Assert.AreEqual(0, padded.GetPixel(127, 0).a);
            for (int x = 0; x < 96; x += 19) Assert.Less(Mathf.Abs(texture.GetPixel(x, 63).r - padded.GetPixel(x, 63).r), .02f);
        }

        [Test]
        public void MissingConverterIsReportedAndLeavesNoSsbp()
        {
            Assert.Throws<SsExportException>(() => SpriteStudioExportPipeline.ExportSsbp(settings, "missing.exe", new SsLog()));
            Assert.IsEmpty(Directory.GetFiles(folder, "*.ssbp", SearchOption.AllDirectories));
        }
    }
}
