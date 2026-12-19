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
    /// and a build profile's scripting defines leave out. Runs after each Easy Builder build, from a strip profile's
    /// Verify Build…, and on the command line.
    /// </summary>
    public static class StripVerifier
    {
        /// <param name="report">Unity's report of the build, or null for a build file made earlier.</param>
        public static List<StripFinding> Verify(IEnumerable<StripProfileSO> stripProfiles, BuildTarget target, string buildPath, BuildReport report) =>
            Verify(StripProfileSO.CollectChecks(stripProfiles, target), buildPath, report);

        /// <summary>
        /// What a build profile's build must not contain: what its strip profiles leave out, and the assemblies and
        /// plugins whose Define Constraints its scripting defines exclude.
        /// </summary>
        internal static StripCheckList CollectChecks(BaseBuildProfileSO profile, IEnumerable<string> defines, BuildTarget target)
        {
            var checks = StripProfileSO.CollectChecks(profile.StripProfiles, target);
            checks.Source = "Extra Scripting Defines";
            DefineEffects.AddChecks(checks, defines);
            checks.Source = null;
            return checks;
        }

        /// <param name="report">Unity's report of the build, or null for a build file made earlier.</param>
        public static List<StripFinding> Verify(StripCheckList checks, string buildPath, BuildReport report)
        {
            var findings = new List<StripFinding>();

            using var output = BuildOutput.Open(buildPath);

            if (!output.Exists)
            {
                findings.Add(new StripFinding(StripSeverity.Error, $"No build at {buildPath}."));
                return findings;
            }

            if (checks.Checks.Count == 0)
            {
                findings.Add(new StripFinding(StripSeverity.Info, "Nothing is left out of this build, so there is nothing to check."));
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
        /// Profiles are asset paths or GUIDs. Build profiles work too: the build is checked for what their strip profiles
        /// and Extra Scripting Defines leave out. Exits with code 0 when no check failed, and 1 otherwise.
        /// </summary>
        public static void VerifyFromCommandLine()
        {
            var args = CommandLine.Arguments;
            var buildFile = CommandLine.Get(args, "-ebBuildFile");
            var entries = CommandLine.GetList(args, "-ebStripProfiles");
            var success = false;

            try
            {
                if (string.IsNullOrEmpty(buildFile) || entries.Count == 0)
                {
                    Debug.LogError("[EasyBuilder] Pass the build with -ebBuildFile <path> and the strip profiles with -ebStripProfiles \"<a>;<b>\".");
                }
                else
                {
                    var target = EditorUserBuildSettings.activeBuildTarget;
                    var checks = new StripCheckList(target);
                    var names = new List<string>();
                    var missing = false;

                    foreach (var entry in entries)
                    {
                        var asset = CommandLine.LoadAsset<UnityEngine.Object>(entry);
                        var found = asset switch
                        {
                            StripProfileSO strip => StripProfileSO.CollectChecks(new[] { strip }, target),
                            BaseBuildProfileSO build => CollectChecks(build, BuildRunner.GetBuildDefines(build, target), target),
                            _ => null,
                        };

                        if (found == null)
                        {
                            Debug.LogError($"[EasyBuilder] Strip or build profile not found: {entry}");
                            missing = true;
                            continue;
                        }

                        names.Add(asset.name);

                        foreach (var check in found.Checks)
                            checks.Add(check);
                    }

                    var findings = Verify(checks, buildFile, null);
                    Log(string.Join(", ", names.Distinct()), buildFile, findings);
                    success = !missing && findings.All(finding => finding.Severity != StripSeverity.Error);
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }

            CommandLine.Exit(success);
        }
    }
}
