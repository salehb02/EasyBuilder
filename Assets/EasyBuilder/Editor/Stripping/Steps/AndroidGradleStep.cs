using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace EasyBuilder
{
    /// <summary>
    /// Android: takes Gradle dependencies out of the generated Gradle project, including the ones the Android Resolver
    /// (EDM4U) writes into mainTemplate.gradle on every build.
    /// </summary>
    [Serializable]
    public sealed class AndroidGradleStep : StripStep
    {
        private static readonly Regex ModulePattern = new(@"^[\w.\-]+(:[\w.\-]+)?$");

        [Tooltip("Dependency lines containing any of these texts are commented out, in unityLibrary's and the launcher's build.gradle. " +
                 "E.g. 'ir.metrix' removes implementation 'ir.metrix.analytics:metrix-unity:2.7.1'.")]
        [SerializeField] private string[] dependencies = Array.Empty<string>();

        [Tooltip("group or group:module. Kept out even when another library brings them in, e.g. com.example.ads or com.example:tracker.")]
        [SerializeField] private string[] excludeModules = Array.Empty<string>();

        public override string Title => "Android Gradle Dependencies";

        public override string Help =>
            "Edits the Gradle project Unity generates, after the Android Resolver: mainTemplate.gradle stays as it is. To check " +
            "their code is gone, add their Java packages to a Build Must Not Contain step.";

        private List<string> Dependencies => Clean(dependencies);
        private List<string> ExcludeModules => Clean(excludeModules);

        public override void Validate(BuildTarget target, List<string> errors)
        {
            foreach (var module in ExcludeModules.Where(module => !ModulePattern.IsMatch(module)))
                errors.Add($"'{module}' isn't group or group:module.");
        }

        public override void Preview(StripPreview preview)
        {
            if (Dependencies.Count == 0 && ExcludeModules.Count == 0)
            {
                preview.Warning("Nothing to take out.");
                return;
            }

            if (preview.Target != BuildTarget.Android)
            {
                preview.Info($"Android only; the active target is {preview.Target}.");
                return;
            }

            var unityLibrary = AndroidGradleProject.FindLastUnityLibrary();

            if (unityLibrary == null)
            {
                preview.Info("No Gradle project of an earlier Android build to check the dependencies against. Build once to preview.");
                return;
            }

            var project = AndroidGradleProject.OpenReadOnly(unityLibrary);
            var removed = new List<string>();

            foreach (var file in new[] { project.UnityLibraryBuildGradle, project.LauncherBuildGradle })
                removed.AddRange(file.CommentOutDependencies(Dependencies));

            foreach (var line in removed.Distinct())
                preview.Passed($"Would take out: {line}");

            foreach (var text in Dependencies.Where(text => !removed.Any(line => line.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0)))
                preview.Warning($"'{text}' matches no dependency in the last build's Gradle project.");

            foreach (var module in ExcludeModules)
                preview.Passed($"Would keep {module} out, also when another library brings it in.");
        }

        public override void EditAndroidProject(AndroidGradleProject project)
        {
            var gradleFiles = new[] { project.UnityLibraryBuildGradle, project.LauncherBuildGradle }.Where(file => file.Exists).ToList();

            if (gradleFiles.Count == 0)
                throw new BuildFailedException("[EasyBuilder] Android Gradle Dependencies: the Gradle project has no build.gradle to edit.");

            var removed = new List<string>();

            foreach (var file in gradleFiles)
            {
                removed.AddRange(file.CommentOutDependencies(Dependencies));

                var left = file.DependencyLines
                    .Where(line => Dependencies.Any(text => line.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0))
                    .ToList();

                if (left.Count > 0)
                    throw new BuildFailedException($"[EasyBuilder] Android Gradle Dependencies: couldn't take out of {file.Path}: {string.Join(" | ", left.Select(line => line.Trim()))}");

                if (ExcludeModules.Count > 0)
                    file.Append(ExcludeBlock());
            }

            if (removed.Count > 0)
                Debug.Log($"[EasyBuilder] Android Gradle Dependencies: took out {string.Join(", ", removed.Distinct())}");
        }

        private string ExcludeBlock()
        {
            var block = new StringBuilder();
            block.AppendLine("// Added by an Easy Builder strip profile: kept out of the build, also when another library brings them in.");
            block.AppendLine("configurations.all {");

            foreach (var module in ExcludeModules)
            {
                var parts = module.Split(':');
                block.AppendLine(parts.Length == 2
                    ? $"    exclude group: '{parts[0]}', module: '{parts[1]}'"
                    : $"    exclude group: '{parts[0]}'");
            }

            block.Append('}');
            return block.ToString();
        }

        private static List<string> Clean(IEnumerable<string> values) =>
            (values ?? Array.Empty<string>()).Select(value => value?.Trim()).Where(value => !string.IsNullOrEmpty(value)).Distinct().ToList();
    }
}
