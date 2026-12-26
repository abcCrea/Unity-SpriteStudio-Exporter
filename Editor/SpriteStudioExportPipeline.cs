using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SpriteStudioExporter
{
    [Serializable]
    public class SpriteStudioExportSettings
    {
        public GameObject prefab;
        public List<AnimationClip> clips = new List<AnimationClip>();
        /// <summary>When not empty, these are exported instead of the clips above.</summary>
        public List<SsAnimationSource> animations = new List<SsAnimationSource>();
        public bool packPerAnimation;          // every animation in a pack of its own name, instead of all in one named after the character
        public string exportName = "";
        public string outputFolder = "Exports/SpriteStudio";
        public SsSamplingMode samplingMode = SsSamplingMode.Baked;
        public int frameRate = 60;
        public float pixelsPerUnit;            // 0 uses the highest sprite resolution on the prefab
        public float textureScale = 1;         // size of the exported atlas image; the character keeps its size
        public int versionProfile;
        public SsPlayerFormat format;          // which Cocos2d-x player the .ssbp is for
        public int ss5MaxParts = 398;          // the most in the SS5 files known to play in the target game; the player's own limit is 511
        public bool singleAtlas = true;        // one PNG and cell map for all animations

        /// <summary>What to export. A plain clip keeps its name and Unity events, marked by events being null.</summary>
        public IEnumerable<SsAnimationSource> Sources => animations.Count > 0 ? animations
            : clips.Select(c => new SsAnimationSource { name = c == null ? "" : c.name, clips = new List<AnimationClip> { c }, events = null });
        /// <summary>Only the single atlas is redrawn, so separate textures always keep their size.</summary>
        public float EffectiveTextureScale => singleAtlas && textureScale > 0 ? Mathf.Min(1, textureScale) : 1;
        public string EffectiveName => string.IsNullOrWhiteSpace(exportName) ? prefab.name : exportName;
        public string CharacterFolder => Path.Combine(outputFolder, UnityAnimationExtractor.Names.Clean(EffectiveName));
    }

    public class SpriteStudioExportResult
    {
        public SsCharacter character;
        public string projectPath, ssbpPath, ss5Path;
        public SsValidationReport validation, ss5Validation;
    }

    /// <summary>The whole export without any UI, for the window, tests and batch scripts.</summary>
    public static class SpriteStudioExportPipeline
    {
        public const string Ss5Folder = "SS5";

        [Serializable] private class ManifestAnimation { public string playName; public int frames, fps; public bool loop; public int cocosLoopArgument; public string[] events; }
        [Serializable] private class Manifest { public string ssbp; public int ssbpVersion; public float pixelsPerUnit; public string[] textures, packs; public ManifestAnimation[] animations; }

        public static SpriteStudioExportResult GenerateProject(SpriteStudioExportSettings settings, SsLog log)
        {
            if (settings.prefab == null) throw new SsExportException("Choose a character prefab.");
            if (!settings.Sources.Any() || settings.Sources.Any(s => s.clips.Count == 0 || s.clips.Contains(null))) throw new SsExportException("Choose at least one animation.");
            if (settings.frameRate < 1) throw new SsExportException("The frame rate must be at least 1.");
            SsCharacter c = UnityAnimationExtractor.Extract(settings, log);
            SpriteStudioVersionProfile profile = SpriteStudioVersionProfile.All[settings.versionProfile];
            string folder = settings.CharacterFolder;
            Directory.CreateDirectory(folder);
            foreach (string old in new[] { Path.Combine(folder, c.name + ".ssbp"), Path.Combine(folder, Ss5Folder, c.name + ".ssbp") })
                if (File.Exists(old)) File.Delete(old);      // it no longer matches the project
            string[] previousImages = ManifestFiles(folder, c.name, m => m.textures), previousPacks = ManifestFiles(folder, c.name, m => m.packs);
            if (!settings.singleAtlas || !SpriteStudioAtlasBuilder.Build(c, folder, log))
            {
                if (settings.EffectiveTextureScale < 1) throw new SsExportException("The sprites do not fit into one atlas at this Texture Scale. Use a smaller one, or 1.");
                foreach (SsCellMap map in c.cellMaps) SpriteStudioTextureExporter.Write(map, folder, log);
            }
            foreach (SsCellMap map in c.cellMaps) SpriteStudioCellMapWriter.Write(map, folder, profile);
            // Drop only files an earlier export listed as its own and this one no longer uses.
            foreach (string image in previousImages.Except(c.cellMaps.Select(m => m.imageFile)))
            {
                File.Delete(Path.Combine(folder, image));
                File.Delete(Path.Combine(folder, Path.ChangeExtension(image, ".ssce")));
            }
            foreach (string pack in previousPacks.Append(c.name + ".ssae").Except(c.Packs.Select(p => p.name + ".ssae"))) File.Delete(Path.Combine(folder, pack));
            SpriteStudioAnimationWriter.Write(c, folder, profile);
            var result = new SpriteStudioExportResult { character = c, projectPath = SpriteStudioProjectWriter.Write(c, folder, profile) };
            WriteManifest(c, folder, SsbpReader.SupportedVersion);
            SpriteStudioExportValidator.ValidateProject(result, log);
            log.Info("Project written to " + result.projectPath);
            return result;
        }

        /// <summary>Exports for the players chosen in the settings. SS5 goes first, as it does not need the converter.</summary>
        public static SpriteStudioExportResult Export(SpriteStudioExportSettings settings, string converter, SsLog log)
        {
            SpriteStudioExportResult result = GenerateProject(settings, log);
            if (settings.format != SsPlayerFormat.SS6) WriteSs5(result, settings, log);
            if (settings.format != SsPlayerFormat.SS5) Convert(result, settings, converter, log);
            return result;
        }

        public static SpriteStudioExportResult ExportSsbp(SpriteStudioExportSettings settings, string converter, SsLog log) =>
            Convert(GenerateProject(settings, log), settings, converter, log);

        private static void WriteSs5(SpriteStudioExportResult result, SpriteStudioExportSettings settings, SsLog log)
        {
            string folder = settings.CharacterFolder, target = Path.Combine(folder, Ss5Folder);
            string[] previous = ManifestFiles(target, result.character.name, m => m.textures);
            result.ss5Path = Ss5SsbpWriter.Write(result.character, folder, target, Mathf.Clamp(settings.ss5MaxParts, 1, Ss5SsbpWriter.MaxParts), log);
            foreach (string image in previous.Except(result.character.cellMaps.Select(m => m.imageFile))) File.Delete(Path.Combine(target, image));
            WriteManifest(result.character, target, SsbpReader.LegacyVersion);
            result.ss5Validation = SpriteStudioExportValidator.ValidateSs5(result, settings, log);
            log.Info($"SS5 SSBP written to {result.ss5Path} ({new FileInfo(result.ss5Path).Length / 1024f / 1024f:0.00} MB)");
        }

        private static SpriteStudioExportResult Convert(SpriteStudioExportResult result, SpriteStudioExportSettings settings, string converter, SsLog log)
        {
            result.ssbpPath = SpriteStudioConverterRunner.Convert(converter, result.projectPath, log);
            result.validation = SpriteStudioExportValidator.ValidateSsbp(result, settings, log);
            log.Info($"SSBP written to {result.ssbpPath} ({new FileInfo(result.ssbpPath).Length / 1024f / 1024f:0.00} MB)");
            return result;
        }

        private static string[] ManifestFiles(string folder, string name, Func<Manifest, string[]> list)
        {
            string path = Path.Combine(folder, name + ".export.json");
            if (!File.Exists(path)) return Array.Empty<string>();
            string[] files = list(JsonUtility.FromJson<Manifest>(File.ReadAllText(path))) ?? Array.Empty<string>();
            return files.Where(i => i == Path.GetFileName(i)).ToArray();
        }

        private static void WriteManifest(SsCharacter c, string folder, int version)
        {
            var manifest = new Manifest
            {
                ssbp = c.name + ".ssbp", ssbpVersion = version, pixelsPerUnit = c.pixelsPerUnit,
                textures = c.cellMaps.Select(m => m.imageFile).ToArray(),
                packs = c.Packs.Select(p => p.name + ".ssae").ToArray(),
                animations = c.animations.Select(a => new ManifestAnimation
                {
                    playName = c.PackOf(a) + "/" + a.name, frames = a.frameCount, fps = c.fps, loop = a.loop, cocosLoopArgument = a.loop ? 0 : 1,
                    events = a.events.Select(e => e.frame + ":" + e.text).ToArray()
                }).ToArray()
            };
            File.WriteAllText(Path.Combine(folder, c.name + ".export.json"), JsonUtility.ToJson(manifest, true));
        }
    }
}
