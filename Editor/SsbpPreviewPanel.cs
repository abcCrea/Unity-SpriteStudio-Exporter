using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SpriteStudioExporter
{
    /// <summary>Plays an .ssbp from its own data and PNG files. The Unity prefab and clips are not involved.</summary>
    [Serializable]
    public class SsbpPreviewPanel : IDisposable
    {
        private const int Size = 768, MeasuredFrames = 300;
        private const float LargestView = 1600;             // in .ssbp pixels; screen-wide effects are far larger
        private static readonly Color Background = new Color(.35f, .55f, .45f);

        [SerializeField] private string path = "";
        [SerializeField] private string imagesFolder = "";
        [SerializeField] private int selected;
        [SerializeField] private float speed = 1;
        [SerializeField] private float zoom = 1;
        [SerializeField] private bool loop = true;
        [NonSerialized] private SsbpReader ssbp;
        [NonSerialized] private List<(SsbpReader.Pack pack, SsbpReader.Animation animation)> choices;
        [NonSerialized] private SsbpReader.Pack shownPack;
        [NonSerialized] private SsbpRenderer renderer;
        [NonSerialized] private SsbpImages images;
        [NonSerialized] private Scene scene;
        [NonSerialized] private Texture image;
        [NonSerialized] private bool playing, dirty, tried;
        [NonSerialized] private float position;             // in frames
        [NonSerialized] private double lastTime;
        [NonSerialized] private string error, warning;

        private SsbpReader.Animation Animation => choices[selected].animation;
        public int Frame => Mathf.Clamp((int)position, 0, Animation.frames.Length - 1);
        public string[] Names => choices.Select(c => c.pack.name + "/" + c.animation.name).ToArray();
        public Texture Image => image;
        public string Error => error;
        public string Warning => warning;

        /// <summary>An extra place to look for PNG files that are not next to the .ssbp.</summary>
        public string ImagesFolder { get => imagesFolder; set { imagesFolder = value; if (path != "") Load(path); } }

        public void Load(string file)
        {
            Dispose();
            path = file; error = null; warning = null; tried = true;
            if (string.IsNullOrEmpty(file)) return;
            try
            {
                if (!File.Exists(file)) throw new SsExportException("The file does not exist: " + file);
                ssbp = new SsbpReader(file);
                images = new SsbpImages(ssbp, Path.GetDirectoryName(file), imagesFolder);
                warning = Warnings();
                // The setup pose is there for the meshes, not for playing.
                choices = ssbp.packs.SelectMany(p => p.animations.Where(a => a.name != "Setup" && a.frames.Length > 0).Select(a => (p, a))).ToList();
                if (choices.Count == 0) throw new SsExportException("The file has no animations.");
                Select(Mathf.Clamp(selected, 0, choices.Count - 1));
            }
            catch (Exception e)
            {
                Dispose();
                error = e.Message;
            }
        }

        public void Close() { Dispose(); path = ""; error = null; warning = null; }

        private string Warnings()
        {
            var lines = new List<string>();
            string[] missing = images.Missing;
            if (missing.Length > 0) lines.Add("Missing images are drawn as gray boxes. Put them next to the .ssbp, or choose their folder as Images Folder: " + string.Join(", ", missing));
            SsbpReader.Part[] parts = ssbp.packs.SelectMany(p => p.parts).ToArray();
            int effects = parts.Count(p => p.effect != "");
            if (effects > 0) lines.Add($"{effects} particle effect part(s) are not drawn.");
            string[] placed = parts.Where(p => p.reference != "").Select(p => p.reference).Distinct().ToArray();
            string[] lost = ssbp.version == SsbpReader.LegacyVersion ? placed.Where(r => !ssbp.TryFind(r, out _, out _)).ToArray() : placed;
            if (lost.Length > 0) lines.Add("Placed animations that are not drawn: " + string.Join(", ", lost));
            return lines.Count == 0 ? null : string.Join("\n", lines);
        }

        public void Select(int index)
        {
            selected = index;
            position = 0; dirty = true;
            if (shownPack == choices[index].pack && renderer != null && renderer.Alive) return;
            DisposeRenderer();
            shownPack = choices[index].pack;
            // Frame all animations of the character together, so it keeps its size when switching.
            var min = new Vector2(float.MaxValue, float.MaxValue); var max = -min;
            var middles = new List<Vector2>();
            SsbpReader.Animation[] all = choices.Where(c => c.pack == shownPack).Select(c => c.animation).ToArray();
            int step = 1 + all.Sum(a => a.frames.Length) / MeasuredFrames;
            foreach (SsbpReader.Animation a in all)
                for (int f = 0; f < a.frames.Length; f += step)
                    foreach (SsbpDrawCall c in SsbpPlayback.Frame(ssbp, shownPack, a, f).Where(c => c.points.Length > 0))
                    {
                        middles.Add(c.points.Aggregate((p, q) => p + q) / c.points.Length);
                        foreach (Vector2 v in c.points) { min = Vector2.Min(min, v); max = Vector2.Max(max, v); }
                    }
            if (min.x > max.x) { min = -Vector2.one * 100; max = Vector2.one * 100; }      // for example only particle effects
            Vector2 centre = (min + max) / 2;
            float extent = Mathf.Max(max.x - min.x, max.y - min.y) * 1.08f + 1;
            if (extent > LargestView)
            {
                // Skills cover the screen with shapes thousands of pixels wide. Showing all of them would shrink the character to a dot.
                extent = LargestView;
                centre = new Vector2(Median(middles.Select(m => m.x)), Median(middles.Select(m => m.y)));
            }
            scene = EditorSceneManager.NewPreviewScene();
            renderer = new SsbpRenderer(scene, ssbp, shownPack, Path.GetDirectoryName(path), Size, 100, centre, extent, Background, true, images);
        }

        private static float Median(IEnumerable<float> values)
        {
            float[] sorted = values.OrderBy(v => v).ToArray();
            return sorted[sorted.Length / 2];
        }

        public void Seek(int frame) { playing = false; position = Mathf.Clamp(frame, 0, Animation.frames.Length - 1); dirty = true; }

        public void Play()
        {
            if (!loop && position >= Animation.frames.Length - 1) position = 0;
            playing = true;
            lastTime = EditorApplication.timeSinceStartup;
        }

        /// <summary>Advances and draws outside OnGUI. Returns true when the window should repaint.</summary>
        public bool Tick()
        {
            if (renderer == null)
            {
                if (tried || string.IsNullOrEmpty(path)) return false;
                Load(path);                                  // after a script reload
                return true;
            }
            if (!renderer.Alive || dirty == false && image == null)
            {
                // Opening a scene or leaving Play mode can destroy what the preview draws with.
                float at = position;
                DisposeRenderer();
                Select(selected);
                position = at;
            }
            if (playing)
            {
                double now = EditorApplication.timeSinceStartup;
                Advance((float)(now - lastTime));
                lastTime = now;
            }
            if (!dirty) return false;
            dirty = false;
            try
            {
                renderer.Zoom = zoom;
                renderer.Show(Animation, Frame);
                image = renderer.Render();
            }
            catch (Exception e)
            {
                // Say so instead of leaving an empty picture.
                Dispose();
                tried = true;
                error = $"The preview could not draw this file: {e.Message}";
                Debug.LogException(e);
            }
            return true;
        }

        public void Advance(float seconds)
        {
            int before = Frame, count = Animation.frames.Length;
            position += seconds * Animation.fps * speed;
            if (position >= count)
            {
                if (loop) position %= count;
                else { position = count - 1; playing = false; dirty = true; }
            }
            dirty |= Frame != before;
        }

        public void Draw()
        {
            EditorGUILayout.Space();
            GUILayout.Label("SSBP Preview", EditorStyles.boldLabel);
            string file = SpriteStudioExporterWindow.PathField("SSBP File", path, () => EditorUtility.OpenFilePanel("SSBP File", string.IsNullOrEmpty(path) ? "Exports" : Path.GetDirectoryName(path), "ssbp"));
            if (file != path) Load(file);
            string pictures = SpriteStudioExporterWindow.PathField("Images Folder", imagesFolder, () => EditorUtility.OpenFolderPanel("Folder with the PNG files", string.IsNullOrEmpty(imagesFolder) ? "" : imagesFolder, ""));
            if (pictures != imagesFolder) ImagesFolder = pictures;
            if (error != null) EditorGUILayout.HelpBox(error, MessageType.Error);
            if (warning != null) EditorGUILayout.HelpBox(warning, MessageType.Warning);
            if (renderer == null)
            {
                if (error == null) EditorGUILayout.HelpBox("Export or choose an .ssbp to play it.", MessageType.Info);
                return;
            }
            int choice = EditorGUILayout.Popup("Animation", selected, choices.Select(c => c.pack.name + " - " + c.animation.name).ToArray());
            if (choice != selected)
            {
                Select(choice);
                Play();                                      // many effects start with an empty frame
            }

            Rect area = GUILayoutUtility.GetRect(100, 340, GUILayout.ExpandWidth(true));
            EditorGUI.DrawRect(area, Background);
            if (image != null) GUI.DrawTexture(area, image, ScaleMode.ScaleToFit, false);

            int last = Animation.frames.Length - 1;
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Previous Frame")) Seek(Frame == 0 ? last : Frame - 1);
                if (GUILayout.Button(playing ? "Pause" : "Play")) { if (playing) playing = false; else Play(); }
                if (GUILayout.Button("Next Frame")) Seek(Frame == last ? 0 : Frame + 1);
            }
            EditorGUI.BeginChangeCheck();
            int frame = EditorGUILayout.IntSlider($"Frame (0 to {last})", Frame, 0, last);
            if (EditorGUI.EndChangeCheck()) Seek(frame);
            EditorGUI.BeginChangeCheck();
            zoom = EditorGUILayout.Slider("Zoom", zoom, .05f, 8);
            dirty |= EditorGUI.EndChangeCheck();
            speed = EditorGUILayout.Slider("Speed", speed, .1f, 2);
            loop = EditorGUILayout.Toggle(new GUIContent("Loop", "Only for this preview. In the game, the play call decides."), loop);
            string events = string.Join(", ", Animation.userData.Select(u => $"{u.text} (frame {u.frame})"));
            EditorGUILayout.LabelField("Details", $"SSBP version {ssbp.version}, {Animation.fps} FPS" + (events == "" ? "" : ", events: " + events));
        }

        private void DisposeRenderer()
        {
            SsbpRenderer old = renderer;
            renderer = null; image = null; shownPack = null;
            old?.Dispose();
            if (scene.IsValid()) EditorSceneManager.ClosePreviewScene(scene);
        }

        public void Dispose()
        {
            DisposeRenderer();
            ssbp = null; images = null; choices = null; playing = false; tried = false;
        }
    }
}
