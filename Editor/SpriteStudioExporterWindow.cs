using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SpriteStudioExporter
{
    public class SpriteStudioExporterWindow : EditorWindow
    {
        [Serializable] private class ClipChoice { public AnimationClip clip; public bool export = true; }

        [SerializeField] private SpriteStudioExportPreset preset;
        [SerializeField, UnityEngine.Serialization.FormerlySerializedAs("settings")] private SpriteStudioExportSettings own = new SpriteStudioExportSettings();
        private SpriteStudioExportSettings settings => preset != null ? preset.settings : own;
        [SerializeField] private List<ClipChoice> clips = new List<ClipChoice>();
        [SerializeField] private bool compareImages;
        [SerializeField] private string report = "";
        [SerializeField] private SsbpPreviewPanel preview = new SsbpPreviewPanel();
        private Vector2 page, reportScroll;

        [MenuItem("Tools/Animation/SpriteStudio Exporter")]
        public static void Open() => GetWindow<SpriteStudioExporterWindow>("SpriteStudio Exporter").minSize = new Vector2(420, 560);

        private void Update() { if (preview.Tick()) Repaint(); }
        private void OnDisable() => preview.Dispose();

        private void OnGUI()
        {
            page = EditorGUILayout.BeginScrollView(page);
            preset = (SpriteStudioExportPreset)EditorGUILayout.ObjectField(new GUIContent("Preset", "Optional. Settings kept as an asset. It can also rename and join animations. Changes below are stored in it."), preset, typeof(SpriteStudioExportPreset), false);
            EditorGUI.BeginChangeCheck();
            CharacterFields();
            if (preset != null) PresetAnimations(); else ClipFields();
            OutputFields();
            if (EditorGUI.EndChangeCheck() && preset != null) EditorUtility.SetDirty(preset);
            Buttons();
            preview.Draw();
            Report();
            EditorGUILayout.EndScrollView();
        }

        private void CharacterFields()
        {
            GUILayout.Label("Character", EditorStyles.boldLabel);
            EditorGUI.BeginChangeCheck();
            settings.prefab = (GameObject)EditorGUILayout.ObjectField("Prefab", settings.prefab, typeof(GameObject), false);
            if (EditorGUI.EndChangeCheck())
            {
                settings.exportName = settings.prefab == null ? "" : settings.prefab.name;
                settings.pixelsPerUnit = settings.prefab == null ? 0 : UnityAnimationExtractor.DetectPixelsPerUnit(settings.prefab);
                clips = new List<ClipChoice>();
                FindClips();
            }
            settings.exportName = EditorGUILayout.TextField(new GUIContent("Export Name", "File name and the first part of the play name in Cocos2d-x."), settings.exportName);
        }

        private void FindClips()
        {
            if (settings.prefab == null) return;
            foreach (AnimationClip clip in UnityAnimationExtractor.FindClips(settings.prefab))
                if (clips.All(c => c.clip != clip)) clips.Add(new ClipChoice { clip = clip });
        }

        private void PresetAnimations()
        {
            EditorGUILayout.Space();
            var asset = new SerializedObject(preset);
            SerializedProperty list = asset.FindProperty("settings");
            EditorGUILayout.PropertyField(list.FindPropertyRelative("animations"), new GUIContent("Animations", "Name, clips played one after another, and events by exported frame."), true);
            EditorGUILayout.PropertyField(list.FindPropertyRelative("packPerAnimation"), new GUIContent("Pack Per Animation", "Every animation gets a pack of its own name, so it is played as NAME/NAME."));
            asset.ApplyModifiedProperties();
        }

        private void ClipFields()
        {
            EditorGUILayout.Space();
            GUILayout.Label("Animations", EditorStyles.boldLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Select All")) clips.ForEach(c => c.export = true);
                if (GUILayout.Button("Select None")) clips.ForEach(c => c.export = false);
                using (new EditorGUI.DisabledScope(settings.prefab == null)) if (GUILayout.Button("Detect Again")) FindClips();
            }
            clips.RemoveAll(c => c.clip == null);
            foreach (ClipChoice c in clips)
                c.export = EditorGUILayout.ToggleLeft($"{c.clip.name}  ({c.clip.length:0.###} s, {c.clip.frameRate:0.#} FPS, {(c.clip.isLooping ? "loops" : "plays once")})", c.export);
            if (clips.Count == 0) EditorGUILayout.HelpBox(settings.prefab == null ? "Choose a prefab to list its animations." : "The prefab's Animator has no clips. Add them below.", MessageType.Info);
            var added = (AnimationClip)EditorGUILayout.ObjectField("Add Clip", null, typeof(AnimationClip), false);
            if (added != null && clips.All(c => c.clip != added)) clips.Add(new ClipChoice { clip = added });
        }

        private void OutputFields()
        {
            EditorGUILayout.Space();
            GUILayout.Label("Export", EditorStyles.boldLabel);
            settings.format = (SsPlayerFormat)EditorGUILayout.IntPopup("Cocos2d-x Player", (int)settings.format,
                new[] { "Both", "SS5 player (.ssbp version 4)", "SS6 player (.ssbp version 11)" }, new[] { (int)SsPlayerFormat.Both, (int)SsPlayerFormat.SS5, (int)SsPlayerFormat.SS6 });
            if (settings.format != SsPlayerFormat.SS6)
                settings.ss5MaxParts = Mathf.Clamp(EditorGUILayout.IntField(new GUIContent("SS5 Max Parts",
                    "The SS5 player has no meshes, so bent sprites are split into tiles that count as parts. More parts follow the bend more closely but cost more to draw. The player allows up to 511."), settings.ss5MaxParts), 1, Ss5SsbpWriter.MaxParts);
            settings.versionProfile = EditorGUILayout.Popup("SpriteStudio Version", settings.versionProfile, SpriteStudioVersionProfile.All.Select(p => p.label).ToArray());
            settings.samplingMode = (SsSamplingMode)EditorGUILayout.EnumPopup(new GUIContent("Sampling Mode",
                "Baked samples every frame and is the safest. Direct Keys keeps your keys where SpriteStudio can reproduce them, which is easier to edit."), settings.samplingMode);
            settings.frameRate = Mathf.Clamp(EditorGUILayout.IntField("Sampling FPS", settings.frameRate), 1, 240);
            if (Selected.Any(c => !Mathf.Approximately(c.frameRate, settings.frameRate)))
                EditorGUILayout.HelpBox("Some selected animations were authored at another frame rate. Pose changes that fall between frames will move.", MessageType.Warning);
            settings.pixelsPerUnit = Mathf.Max(0, EditorGUILayout.FloatField(new GUIContent("Pixels Per Unit", "0 uses the highest sprite resolution on the prefab."), settings.pixelsPerUnit));
            settings.singleAtlas = EditorGUILayout.Toggle(new GUIContent("Single Atlas", "Packs every sprite the selected animations need into one PNG and one cell map."), settings.singleAtlas);
            if (settings.singleAtlas)
                settings.textureScale = EditorGUILayout.Slider(new GUIContent("Texture Scale", "Shrinks the atlas image without changing the size of the character. Use it when Pixels Per Unit is far below the resolution of the art."), settings.textureScale, .05f, 1);
            settings.outputFolder = PathField("Output Folder", settings.outputFolder, () => EditorUtility.OpenFolderPanel("Output Folder", settings.outputFolder, ""));
            string converter = SpriteStudioConverterRunner.ConverterPath;
            string changed = PathField("Ss6Converter", converter, () => EditorUtility.OpenFilePanel("Ss6Converter", SpriteStudioConverterRunner.ToolsFolder, Application.platform == RuntimePlatform.WindowsEditor ? "exe" : ""));
            if (changed != converter) SpriteStudioConverterRunner.ConverterPath = changed;
            compareImages = EditorGUILayout.Toggle(new GUIContent("Compare Images", "After Export SSBP, renders every frame of both versions and saves comparison sheets."), compareImages);
        }

        internal static string PathField(string label, string value, Func<string> browse)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                value = EditorGUILayout.TextField(label, value);
                if (!GUILayout.Button("Browse", GUILayout.Width(60))) return value;
                string chosen = browse();
                GUI.FocusControl(null);
                if (string.IsNullOrEmpty(chosen)) return value;
                string project = Directory.GetCurrentDirectory().Replace('\\', '/') + "/";
                return chosen.StartsWith(project) ? chosen.Substring(project.Length) : chosen;
            }
        }

        private IEnumerable<AnimationClip> Selected => preset != null ? settings.Sources.SelectMany(s => s.clips).Where(c => c != null) : clips.Where(c => c.export && c.clip != null).Select(c => c.clip);

        private string Problem => settings.prefab == null ? "Choose a character prefab."
            : !Selected.Any() ? "Select at least one animation."
            : string.IsNullOrWhiteSpace(settings.outputFolder) ? "Choose an output folder." : null;

        private void Buttons()
        {
            EditorGUILayout.Space();
            string problem = Problem;
            bool converter = settings.format == SsPlayerFormat.SS5 || File.Exists(SpriteStudioConverterRunner.ConverterPath);
            if (problem != null) EditorGUILayout.HelpBox(problem, MessageType.Info);
            else if (!converter) EditorGUILayout.HelpBox("The SS6 player's SSBP needs the official Ss6Converter. Set its path above, or export only for the SS5 player.", MessageType.Warning);
            using (new EditorGUI.DisabledScope(problem != null))
            {
                if (GUILayout.Button("Generate SpriteStudio Project", GUILayout.Height(28))) Run(log => { preview.Close(); SpriteStudioExportPipeline.GenerateProject(settings, log); }, "Project generated. It has not been converted to SSBP.");
                using (new EditorGUI.DisabledScope(!converter))
                    if (GUILayout.Button("Export SSBP", GUILayout.Height(28)))
                        Run(log =>
                        {
                            SpriteStudioExportResult result = SpriteStudioExportPipeline.Export(settings, SpriteStudioConverterRunner.ConverterPath, log);
                            preview.Load(result.ss5Path ?? result.ssbpPath);
                            if (compareImages)
                                foreach (string path in new[] { result.ss5Path, result.ssbpPath }.Where(p => p != null)) SpriteStudioVisualComparer.Compare(result.character, path, settings, log);
                        }, "SSBP exported and checked against Unity.");
            }
            string folder = settings.prefab != null && Directory.Exists(settings.CharacterFolder) ? settings.CharacterFolder : settings.outputFolder;
            using (new EditorGUI.DisabledScope(!Directory.Exists(folder)))
                if (GUILayout.Button("Open Output Folder")) EditorUtility.OpenWithDefaultApp(Path.GetFullPath(folder));
        }

        private void Run(Action<SsLog> action, string success)
        {
            if (preset == null) settings.clips = Selected.ToList();
            var log = new SsLog();
            try
            {
                EditorUtility.DisplayProgressBar("SpriteStudio Exporter", settings.EffectiveName, .5f);
                action(log);
            }
            catch (SsExportException e) { log.Error(e.Message); }
            catch (Exception e) { log.Error(e.Message); Debug.LogException(e); }
            finally { EditorUtility.ClearProgressBar(); }
            string result = log.Errors > 0 ? $"FAILED with {log.Errors} error(s)." : success;
            report = $"{result} {log.Warnings} warning(s).\n\n{log}";
            GUIUtility.ExitGUI();
        }

        private void Report()
        {
            EditorGUILayout.Space();
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("Diagnostics", EditorStyles.boldLabel);
                if (GUILayout.Button("Copy", GUILayout.Width(60))) EditorGUIUtility.systemCopyBuffer = report;
            }
            reportScroll = EditorGUILayout.BeginScrollView(reportScroll, GUILayout.MinHeight(180));
            EditorGUILayout.TextArea(report, new GUIStyle(EditorStyles.textArea) { wordWrap = true }, GUILayout.ExpandHeight(true));
            EditorGUILayout.EndScrollView();
        }
    }
}
