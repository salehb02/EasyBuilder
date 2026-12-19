using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace EasyBuilder
{
    /// <summary>
    /// Checks a finished build (APK, AAB, split APK folder, exported Gradle or Xcode project) for what strip profiles
    /// leave out. Runs after each Easy Builder build of a profile with strip profiles, from a strip profile's Verify
    /// Build File, and on the command line.
    /// </summary>
    public static class StripVerifier
    {
        /// <param name="report">Unity's report of the build, or null for a build file made earlier.</param>
        public static List<StripFinding> Verify(IEnumerable<StripProfileSO> stripProfiles, BuildTarget target, string buildPath, BuildReport report)
        {
            var findings = new List<StripFinding>();
            var checks = StripProfileSO.CollectChecks(stripProfiles, target);

            using var output = BuildOutput.Open(buildPath);

            if (!output.Exists)
            {
                findings.Add(new StripFinding(StripSeverity.Error, $"No build at {buildPath}."));
                return findings;
            }

            if (checks.Checks.Count == 0)
            {
                findings.Add(new StripFinding(StripSeverity.Info, "The strip profiles ask for no checks."));
                return findings;
            }

            foreach (var check in checks.Checks)
            {
                try
                {
                    findings.Add(check.Run(output, report));
                }
                catch (Exception e)
                {
                    findings.Add(new StripFinding(StripSeverity.Error, $"{check.Description}: the check failed ({e.Message})"));
                }
            }

            return findings;
        }

        /// <summary>"12 passed, 1 failed, 2 not checked".</summary>
        public static string Summarize(IReadOnlyCollection<StripFinding> findings)
        {
            var passed = findings.Count(finding => finding.Severity == StripSeverity.Passed);
            var failed = findings.Count(finding => finding.Severity == StripSeverity.Error);
            var notChecked = findings.Count(finding => finding.Severity == StripSeverity.Warning);
            var text = $"{passed} passed, {failed} failed";
            return notChecked > 0 ? $"{text}, {notChecked} not checked" : text;
        }

        internal static void Log(string label, string buildPath, IReadOnlyCollection<StripFinding> findings)
        {
            var text = new StringBuilder($"[EasyBuilder] Strip check of {label} ({buildPath}): {Summarize(findings)}\n");

            // Failures first.
            foreach (var finding in findings.OrderByDescending(finding => finding.Severity))
                text.AppendLine("  " + finding);

            if (findings.Any(finding => finding.Severity == StripSeverity.Error))
                Debug.LogError(text.ToString());
            else if (findings.Any(finding => finding.Severity == StripSeverity.Warning))
                Debug.LogWarning(text.ToString());
            else
                Debug.Log(text.ToString());
        }

        /// <summary>
        /// Command line, after a build:
        /// <c>-executeMethod EasyBuilder.StripVerifier.VerifyFromCommandLine -ebStripProfiles "&lt;a&gt;;&lt;b&gt;" -ebBuildFile &lt;path&gt;</c>.
        /// Profiles are asset paths or GUIDs; build profiles work too (their strip profiles are used). Exits with code 0
        /// when no check failed, and 1 otherwise.
        /// </summary>
        public static void VerifyFromCommandLine()
        {
            var args = Environment.GetCommandLineArgs();
            var buildFile = GetArgument(args, "-ebBuildFile");
            var profiles = (GetArgument(args, "-ebStripProfiles") ?? string.Empty)
                .Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(entry => entry.Trim())
                .ToList();

            var success = false;

            try
            {
                if (string.IsNullOrEmpty(buildFile) || profiles.Count == 0)
                {
                    Debug.LogError("[EasyBuilder] Pass the build with -ebBuildFile <path> and the strip profiles with -ebStripProfiles \"<a>;<b>\".");
                }
                else
                {
                    var stripProfiles = new List<StripProfileSO>();
                    var missing = false;

                    foreach (var entry in profiles)
                    {
                        var path = AssetDatabase.GUIDToAssetPath(entry);
                        var asset = AssetDatabase.LoadMainAssetAtPath(string.IsNullOrEmpty(path) ? entry : path);

                        switch (asset)
                        {
                            case StripProfileSO strip:
                                stripProfiles.Add(strip);
                                break;
                            case BaseBuildProfileSO build:
                                stripProfiles.AddRange(build.StripProfiles);
                                break;
                            default:
                                Debug.LogError($"[EasyBuilder] Strip or build profile not found: {entry}");
                                missing = true;
                                break;
                        }
                    }

                    var findings = Verify(stripProfiles, EditorUserBuildSettings.activeBuildTarget, buildFile, null);
                    Log(string.Join(", ", stripProfiles.Select(strip => strip.name).Distinct()), buildFile, findings);
                    success = !missing && findings.All(finding => finding.Severity != StripSeverity.Error);
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }

            if (Application.isBatchMode)
                EditorApplication.Exit(success ? 0 : 1);
        }

        private static string GetArgument(string[] args, string name)
        {
            var index = Array.IndexOf(args, name);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
        }
    }
}
