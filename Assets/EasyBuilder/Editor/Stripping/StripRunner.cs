using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
#if UNITY_ANDROID
using UnityEditor.Android;
#endif

namespace EasyBuilder
{
    /// <summary>
    /// Applies the strip profiles of the build profile being built, and undoes them afterwards. Driven by
    /// <see cref="BuildRunner"/>: <see cref="Begin"/> after the profile is applied, <see cref="End"/> after it is reverted.
    /// </summary>
    internal static class StripRunner
    {
        private static readonly HashSet<string> ExcludedPlugins = new(StringComparer.OrdinalIgnoreCase);
        private static readonly List<StripStep> Steps = new();
        private static StripBuildContext _context;
        private static ProjectChangeTracker _tracker;

        /// <summary>The steps of the build being made, empty when no strip profile is applied.</summary>
        public static IReadOnlyList<StripStep> ActiveSteps => Steps;

        /// <summary>Whether the build being made leaves this plugin out.</summary>
        public static bool IsPluginExcluded(string assetPath) => ExcludedPlugins.Contains(assetPath);

        /// <summary>The plugins the build being made leaves out.</summary>
        public static IEnumerable<string> ExcludedPluginPaths => ExcludedPlugins;

        public static void Begin(BaseBuildProfileSO profile, BuildTarget target)
        {
            End(); // Something an earlier build left applied.

            var stripProfiles = profile.StripProfiles;

            if (stripProfiles.Count == 0)
                return;

            _tracker = new ProjectChangeTracker();
            _context = new StripBuildContext(profile, target, _tracker, ExcludedPlugins);
            Steps.AddRange(stripProfiles.SelectMany(strip => strip.EnabledSteps));

            Debug.Log($"[EasyBuilder] Applying strip profile(s) {string.Join(", ", stripProfiles.Select(strip => strip.name))} to '{profile.name}'...");

            try
            {
                foreach (var step in Steps)
                    step.Apply(_context);
            }
            finally
            {
                StrippedFiles.Refresh();
            }

            if (ExcludedPlugins.Count > 0)
                Debug.Log($"[EasyBuilder] Leaving out of the build: {string.Join(", ", ExcludedPlugins)}");
        }

        public static void End()
        {
            if (_context == null && StrippedFiles.Count == 0)
                return;

            var movedBack = StrippedFiles.MoveAllBack();

            if (movedBack.Count > 0)
                Debug.Log($"[EasyBuilder] Moved {movedBack.Count} file(s) back into the project: {string.Join(", ", movedBack)}");

            if (_context != null)
            {
                foreach (var step in Enumerable.Reverse(Steps))
                {
                    try
                    {
                        step.Revert(_context);
                    }
                    catch (Exception e)
                    {
                        Debug.LogException(e);
                    }
                }
            }

            if (_tracker is { IsEmpty: false })
            {
                _tracker.RestoreInMemory();
                AssetDatabase.SaveAssets();
                _tracker.RestoreFiles();
            }

            Steps.Clear();
            ExcludedPlugins.Clear();
            _context = null;
            _tracker = null;
        }

        /// <summary>
        /// Puts back what an earlier build stripped from the Gradle project, then lets the active steps edit it. Runs
        /// for every Android build, also outside Easy Builder.
        /// </summary>
        public static void EditAndroidProject(string unityLibraryPath)
        {
            var project = AndroidGradleProject.Open(unityLibraryPath);

            foreach (var step in Steps)
                step.EditAndroidProject(project);

            project.Save();
        }

        /// <summary>
        /// Checks the finished build for what the strip profiles left out. Adds the problems to <paramref name="failures"/>
        /// when a strip profile asks to fail the build for them.
        /// </summary>
        public static List<StripFinding> CheckBuild(BaseBuildProfileSO profile, BuildTarget target, string outputPath, BuildReport report, List<string> failures)
        {
            var stripProfiles = profile.StripProfiles;

            if (stripProfiles.Count == 0)
                return new List<StripFinding>();

            var findings = StripVerifier.Verify(stripProfiles, target, outputPath, report);
            var errors = findings.Where(finding => finding.Severity == StripSeverity.Error).ToList();

            StripVerifier.Log($"'{profile.name}'", outputPath, findings);

            if (errors.Count > 0 && stripProfiles.Any(strip => strip.FailBuildWhenCheckFails))
                failures.AddRange(errors.Select(error => error.Message));

            return findings;
        }
    }

#if UNITY_ANDROID
    /// <summary>Hands the generated Gradle project of every Android build to the strip steps.</summary>
    internal sealed class StripAndroidProjectHook : IPostGenerateGradleAndroidProject
    {
        // After the other Gradle project hooks, so nothing adds back what is taken out.
        public int callbackOrder => 10000;

        public void OnPostGenerateGradleAndroidProject(string path) => StripRunner.EditAndroidProject(path);
    }
#endif
}
