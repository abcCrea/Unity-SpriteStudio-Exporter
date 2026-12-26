using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;

namespace SpriteStudioExporter
{
    /// <summary>Runs the official Ss6Converter command line tool.</summary>
    public static class SpriteStudioConverterRunner
    {
        private const string PathKey = "SpriteStudioExporter.ConverterPath";
        public const string ToolsFolder = "Tools/SpriteStudio";
        private const int TimeoutMs = 120000;

        /// <summary>The configured converter, or one found under Tools/SpriteStudio.</summary>
        public static string ConverterPath
        {
            get
            {
                string path = EditorPrefs.GetString(PathKey, "");
                if (File.Exists(path) || !Directory.Exists(ToolsFolder)) return path;
                return Directory.GetFiles(ToolsFolder, "Ss6Converter*", SearchOption.AllDirectories)
                    .Where(f => Path.GetFileNameWithoutExtension(f) == "Ss6Converter" && Path.GetExtension(f) != ".zip")
                    .Select(Path.GetFullPath).OrderByDescending(f => f).FirstOrDefault() ?? path;
            }
            set => EditorPrefs.SetString(PathKey, value);
        }

        /// <summary>
        /// Converts into an empty temporary folder, so an older file can never be mistaken for a new result.
        /// Returns the path of the .ssbp placed next to the project.
        /// </summary>
        public static string Convert(string converter, string project, SsLog log)
        {
            if (!File.Exists(converter)) throw new SsExportException("Ss6Converter was not found. Set its path, or extract it below " + ToolsFolder + ".");
            string temp = Path.Combine(Path.GetTempPath(), "SpriteStudioExporter_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try
            {
                var output = new StringBuilder();
                var start = new ProcessStartInfo(converter, $"-v -f ssbp -o \"{temp}\" \"{Path.GetFullPath(project)}\"")
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = temp
                };
                using (var process = new Process { StartInfo = start })
                {
                    void Collect(string line, string prefix) { if (!string.IsNullOrWhiteSpace(line)) lock (output) output.AppendLine("  " + prefix + line.Trim()); }
                    process.OutputDataReceived += (_, e) => Collect(e.Data, "");
                    process.ErrorDataReceived += (_, e) => Collect(e.Data, "stderr: ");
                    process.Start();
                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();
                    if (!process.WaitForExit(TimeoutMs)) { process.Kill(); throw new SsExportException($"Ss6Converter did not finish within {TimeoutMs / 1000} s.\n{output}"); }
                    process.WaitForExit();
                    log.Info($"Ss6Converter exit code {process.ExitCode}\n{output.ToString().TrimEnd()}");
                    if (process.ExitCode != 0) throw new SsExportException($"Ss6Converter failed with exit code {process.ExitCode}.\n{output}");
                }
                string result = Path.Combine(temp, Path.GetFileNameWithoutExtension(project) + ".ssbp");
                if (!File.Exists(result) || new FileInfo(result).Length == 0) throw new SsExportException($"Ss6Converter reported success but wrote no .ssbp.\n{output}");
                string target = Path.ChangeExtension(project, ".ssbp");
                File.Copy(result, target, true);
                return target;
            }
            finally { Directory.Delete(temp, true); }
        }
    }
}
