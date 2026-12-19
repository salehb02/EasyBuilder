using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using Debug = UnityEngine.Debug;
#if EASYBUILDER_ADDRESSABLES
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Build;
using UnityEditor.AddressableAssets.Settings;
#endif

namespace EasyBuilder
{
    /// <summary>
    /// Builds one player per profile. Used by the Easy Builder window, and by CI through
    /// <see cref="BuildFromCommandLine"/>.
    /// </summary>
    public static class BuildRunner
    {
        /// <summary>The highest version code Google Play accepts.</summary>
        public const int MaxAndroidVersionCode = 2100000000;

        private static readonly BuildTarget[] SupportedTargets = { BuildTarget.Android, BuildTarget.iOS };

        /// <summary>
        /// Unity's custom Android build files (Player Settings > Publishing Settings > Build). Profiles often edit them,
        /// so they are recorded before every profile and put back after its build, whatever the target.
        /// </summary>
        private static readonly string[] AndroidBuildFiles =
        {
            "Assets/Plugins/Android/AndroidManifest.xml",
            "Assets/Plugins/Android/LauncherManifest.xml",
            "Assets/Plugins/Android/mainTemplate.gradle",
            "Assets/Plugins/Android/launcherTemplate.gradle",
            "Assets/Plugins/Android/baseProjectTemplate.gradle",
            "Assets/Plugins/Android/settingsTemplate.gradle",
            "Assets/Plugins/Android/gradleTemplate.properties",
            "Assets/Plugins/Android/proguard-user.txt",
        };

        public sealed class Request
        {
            public IReadOnlyList<BaseBuildProfileSO> Profiles = Array.Empty<BaseBuildProfileSO>();

            /// <summary>Android only. When null, the keystore in Player Settings is used unchanged.</summary>
            public KeystoreProfileSO Keystore;

            public string OutputFolder;
            public bool ForceResolveAndroidDependencies = true;

            /// <summary>
            /// The version to build (required). Its version and build number are written to Player Settings before
            /// building and stay there afterwards.
            /// </summary>
            public VersionProfileSO Version;

            /// <summary>
            /// What changed in this version, one change per line, optionally as <c>type(scope): text</c>. The notes are
            /// grouped by type (features, fixes, …) into &lt;product&gt;_Changelog_v&lt;version&gt;_&lt;build&gt;.md in the output folder,
            /// followed by a table of the builds with their size and build time. The file is written whenever a profile
            /// builds, with only the table when there are no notes.
            /// </summary>
            public string Changelog;

            /// <summary>
            /// Optional running changelog (e.g. CHANGELOG.md), relative to the project folder or absolute. When set
            /// and every profile built, an entry for this version is added at the top.
            /// </summary>
            public string ChangelogHistoryFile;

            /// <summary>Which kinds of changes are written out. Breaking changes always are.</summary>
            public ChangelogDetail ChangelogDetail = ChangelogDetail.Normal;

            /// <summary>The language of the changelog files' headings.</summary>
            public ChangelogLanguage ChangelogLanguage = ChangelogLanguage.English;

            /// <summary>
            /// For the test team, one test case per line. When set, they are listed after the notes in the changelog file
            /// (not in the history file).
            /// </summary>
            public string TestCases;

            /// <summary>Set by <see cref="Run"/>: the release-notes file it wrote, or null.</summary>
            public string WrittenChangelogPath { get; internal set; }

            /// <summary>
            /// Set by <see cref="Run"/>: true when an <see cref="IPostProfileBuild"/> or <see cref="IPostBatchBuild"/> action
            /// threw or couldn't be created.
            /// </summary>
            public bool PostBuildActionFailed { get; internal set; }
        }

        public sealed class ProfileResult
        {
            public BaseBuildProfileSO Profile;
            public string ProfileName;
            public BuildResult Result = BuildResult.Failed;
            public string OutputPath;
            public TimeSpan Duration;
            public ulong TotalSize;
            public string Error;

            /// <summary>
            /// The check of the build for what its strip profiles and scripting defines leave out; empty when they leave
            /// nothing out.
            /// </summary>
            public IReadOnlyList<StripFinding> StripCheck = Array.Empty<StripFinding>();
        }

        public static BuildTarget ActiveTarget => EditorUserBuildSettings.activeBuildTarget;

        /// <summary>
        /// The profile Easy Builder is building, from just before it is applied until after it is reverted and its
        /// files are put back; null at any other time. Build callbacks (IPreprocessBuildWithReport,
        /// IPostGenerateGradleAndroidProject, IProcessSceneWithReport and the like) can use it to act only for
        /// some profiles.
        /// </summary>
        public static BaseBuildProfileSO ActiveProfile { get; private set; }

        /// <summary>
        /// What the profile being built changed, recorded to be put back after its build: the files the profile and its
        /// strip steps track, and every asset file Unity saves meanwhile. Null when no profile is being built.
        /// </summary>
        internal static ProjectChangeTracker ActiveChanges { get; private set; }

        /// <summary>
        /// The extra scripting defines of the profile being built (<see cref="ActiveProfile"/>), empty when none is.
        /// Until <see cref="BaseBuildProfileSO.ConfigureBuildOptions"/> runs, these are the profile's Extra Scripting
        /// Defines; from then on, the defines its build options ended up with.
        /// </summary>
        public static IReadOnlyList<string> ActiveScriptingDefines { get; private set; } = Array.Empty<string>();

        /// <summary>
        /// Whether the profile being built adds <paramref name="define"/> to its scripting defines. These defines
        /// reach the player's scripts only, not editor code, so a build callback asks here instead of using #if.
        /// </summary>
        public static bool IsDefineActive(string define) =>
            !string.IsNullOrEmpty(define) && ActiveScriptingDefines.Contains(define.Trim());

        public static NamedBuildTarget ActiveNamedTarget =>
            NamedBuildTarget.FromBuildTargetGroup(BuildPipeline.GetBuildTargetGroup(ActiveTarget));

        public static bool IsSupported(BuildTarget target) => Array.IndexOf(SupportedTargets, target) >= 0;

        public static bool IsModuleInstalled(BuildTarget target) =>
            BuildPipeline.IsBuildTargetSupported(BuildPipeline.GetBuildTargetGroup(target), target);

        public static string GetBuildNumber(BuildTarget target) => target switch
        {
            BuildTarget.Android => PlayerSettings.Android.bundleVersionCode.ToString(),
            BuildTarget.iOS => PlayerSettings.iOS.buildNumber,
            _ => string.Empty,
        };

        public static string[] GetBuildSettingsScenes() =>
            EditorBuildSettings.scenes.Where(scene => scene.enabled).Select(scene => scene.path).ToArray();

        /// <summary>
        /// Checks everything that can be checked before starting, so a batch doesn't fail halfway through.
        /// </summary>
        public static bool Validate(Request request, List<string> errors, bool checkOutputFolder = true)
        {
            ValidateBatch(request, errors, checkOutputFolder);

            var profiles = request.Profiles?.Where(profile => profile != null).ToList() ?? new List<BaseBuildProfileSO>();

            foreach (var duplicate in profiles.GroupBy(profile => profile).Where(group => group.Count() > 1))
                errors.Add($"'{duplicate.Key.name}' is in the profile list more than once, so its builds would overwrite each other.");

            foreach (var profile in profiles.Distinct())
                errors.AddRange(ValidateProfile(profile, ActiveTarget).Select(error => $"{profile.name}: {error}"));

            return errors.Count == 0;
        }

        /// <summary>
        /// What <see cref="Validate"/> checks apart from each profile's own problems (<see cref="ValidateProfile"/>) and
        /// duplicate profiles, which the window shows next to each profile instead.
        /// </summary>
        internal static void ValidateBatch(Request request, List<string> errors, bool checkOutputFolder)
        {
            var target = ActiveTarget;

            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
                errors.Add("The editor is compiling or importing. Wait for it to finish.");

            if (EditorApplication.isPlayingOrWillChangePlaymode)
                errors.Add("Exit Play mode before building.");

            if (!IsSupported(target))
                errors.Add($"The active build target is {target}. Easy Builder builds Android and iOS; switch the platform in Build Settings.");
            else if (!IsModuleInstalled(target))
                errors.Add($"{target} Build Support is not installed. Add it through Unity Hub.");

            if (request.Version == null)
            {
                errors.Add("No version to build. In the window, click New Version to create one; on the command line, pass -ebVersionProfile.");
            }
            else
            {
                var versionErrors = new List<string>();
                request.Version.Validate(versionErrors);
                errors.AddRange(versionErrors.Select(error => $"Version '{request.Version.name}': {error}"));
            }

            if (request.Profiles == null || !request.Profiles.Any(profile => profile != null))
                errors.Add("No profiles to build. Add a profile, or switch on one that is turned off.");

            if (target == BuildTarget.Android)
            {
                if (request.Keystore != null)
                {
                    var keystoreErrors = new List<string>();
                    request.Keystore.Validate(keystoreErrors);
                    errors.AddRange(keystoreErrors.Select(error => $"Keystore '{request.Keystore.name}': {error}"));
                }
                else if (PlayerSettings.Android.useCustomKeystore &&
                         (string.IsNullOrEmpty(PlayerSettings.Android.keystorePass) || string.IsNullOrEmpty(PlayerSettings.Android.keyaliasPass)))
                {
                    errors.Add("Player Settings uses a custom keystore, but its passwords haven't been entered in this editor session. " +
                               "Enter them in Player Settings > Publishing Settings, or select a keystore profile.");
                }
            }

            EasyBuilder.Changelog.Validate(request.ChangelogHistoryFile, errors);

            if (checkOutputFolder)
            {
                if (string.IsNullOrWhiteSpace(request.OutputFolder))
                    errors.Add("No output folder was given.");
                else if (IsInsideAssetsFolder(request.OutputFolder))
                    errors.Add("The output folder is inside Assets/, so Unity would import the build output. Pick a folder outside Assets.");
            }
        }

        /// <summary>The problems with one profile for the given target.</summary>
        public static List<string> ValidateProfile(BaseBuildProfileSO profile, BuildTarget target)
        {
            var errors = new List<string>();
            profile.Validate(target, errors);

            if ((profile.GetSceneOverride() ?? GetBuildSettingsScenes()).Length == 0)
                errors.Add("There are no scenes to build. Enable scenes in Build Settings or fill in the profile's scene list.");

            return errors;
        }

        /// <summary>
        /// The scripting defines a profile's build gets for the target: its Extra Scripting Defines, and any that a custom
        /// profile's <see cref="BaseBuildProfileSO.ConfigureBuildOptions"/> adds.
        /// </summary>
        internal static string[] GetBuildDefines(BaseBuildProfileSO profile, BuildTarget target)
        {
            var options = new BuildPlayerOptions { target = target, targetGroup = BuildPipeline.GetBuildTargetGroup(target) };
            profile.ConfigureBuildOptions(ref options);
            return options.extraScriptingDefines ?? Array.Empty<string>();
        }

        /// <summary>
        /// Builds every profile in order and stops at the first one that fails or is canceled.
        /// Project settings, and the files each profile changed, are restored afterwards. Call <see cref="Validate"/> first.
        /// </summary>
        public static List<ProfileResult> Run(Request request)
        {
            var target = ActiveTarget;
            var profiles = request.Profiles.Where(profile => profile != null).ToList();
            var results = new List<ProfileResult>();

            Directory.CreateDirectory(request.OutputFolder);

            var actions = PostBuildActions.Load();

            // Stays in Player Settings after the batch: it is the version that was built.
            request.Version?.Apply();

            var holder = BatchAssetHolder.Create(profiles.Cast<UnityEngine.Object>().Append(request.Keystore));

#if EASYBUILDER_ADDRESSABLES
            var addressables = AddressableAssetSettingsDefaultObject.Settings;
            var playerBuildOption = addressables != null ? addressables.BuildAddressablesWithPlayerBuild : default;

            // Content is built explicitly for each profile below; don't let BuildPlayer build it a second time. Saved
            // before the first profile, so putting back what a profile changed in these settings keeps it.
            if (addressables != null)
            {
                addressables.BuildAddressablesWithPlayerBuild = AddressableAssetSettings.PlayerBuildOption.DoNotBuildWithPlayer;
                EditorUtility.SetDirty(addressables);
            }
#endif

            try
            {
                // Unsaved edits and the batch's own changes go to disk first: after each build, the files a profile
                // changed are put back as they are now.
                AssetDatabase.SaveAssets();

                foreach (var profile in profiles)
                {
                    var result = BuildProfile(profile, target, request);
                    results.Add(result);

                    // After the profile is reverted, and not counted in its build time. An action that throws fails it.
                    actions.RunAfterProfile(result);

                    if (result.Result != BuildResult.Succeeded)
                        break;
                }
            }
            finally
            {
#if EASYBUILDER_ADDRESSABLES
                if (addressables != null)
                {
                    addressables.BuildAddressablesWithPlayerBuild = playerBuildOption;
                    EditorUtility.SetDirty(addressables);
                }
#endif
                AssetDatabase.SaveAssets();
                UnityEngine.Object.DestroyImmediate(holder);
            }

            var allSucceeded = results.Count == profiles.Count && results.All(result => result.Result == BuildResult.Succeeded);

            WriteChangelog(request, target, results, allSucceeded);

            var summary = Summarize(results, profiles.Count, request.OutputFolder, request.WrittenChangelogPath);

            if (allSucceeded)
                Debug.Log(summary);
            else
                Debug.LogError(summary);

            actions.RunAfterBatch(request, results);
            request.PostBuildActionFailed = actions.Failed;

            return results;
        }

        // Runs after the batch snapshot is restored, so version, build number and product name are the project's.
        private static void WriteChangelog(Request request, BuildTarget target, List<ProfileResult> results, bool allSucceeded)
        {
            request.WrittenChangelogPath = null;
            var notes = EasyBuilder.Changelog.Normalize(request.Changelog);
            var testCases = EasyBuilder.Changelog.FormatTestCases(request.TestCases);

            // Written whenever something built: with no notes or test cases, it still lists the builds.
            if (!results.Any(result => result.Result == BuildResult.Succeeded))
                return;

            var language = request.ChangelogLanguage;
            var formatted = EasyBuilder.Changelog.Format(notes, request.ChangelogDetail, "## ", language);
            var hasListedNotes = formatted.Length > 0;

            if (notes.Length > 0 && !hasListedNotes)
                Debug.LogWarning($"[EasyBuilder] At the {request.ChangelogDetail} detail level, none of the notes are listed in the changelog.");

            // First the changelog, then the test cases for the test team, then what was built.
            var sections = new List<string>();

            if (hasListedNotes)
                sections.Add(formatted);

            if (testCases.Length > 0)
                sections.Add($"## {EasyBuilder.Changelog.TestCasesTitle(language)}\n\n{testCases}");

            sections.Add($"## {EasyBuilder.Changelog.BuildsTitle(language)}\n\n" +
                         EasyBuilder.Changelog.FormatBuilds(results.Where(result => result.Result == BuildResult.Succeeded), language));

            try
            {
                request.WrittenChangelogPath = EasyBuilder.Changelog.WriteReleaseNotes(request.OutputFolder, string.Join("\n\n", sections), target);
                Debug.Log($"[EasyBuilder] Wrote the changelog to {request.WrittenChangelogPath}");
            }
            catch (Exception e)
            {
                Debug.LogError($"[EasyBuilder] Couldn't write the changelog file: {e.Message}");
            }

            // The history is for players: notes only, no test cases.
            if (string.IsNullOrWhiteSpace(request.ChangelogHistoryFile) || !hasListedNotes)
                return;

            if (!allSucceeded)
            {
                Debug.LogWarning("[EasyBuilder] Not every profile built, so the changelog history file was left unchanged.");
                return;
            }

            try
            {
                var historyPath = EasyBuilder.Changelog.UpdateHistory(request.ChangelogHistoryFile, notes, request.ChangelogDetail, target, language);
                Debug.Log($"[EasyBuilder] Added this version to the changelog history in {historyPath}");
            }
            catch (Exception e)
            {
                Debug.LogError($"[EasyBuilder] Couldn't update the changelog history file: {e.Message}");
            }
        }

        private static ProfileResult BuildProfile(BaseBuildProfileSO profile, BuildTarget target, Request request)
        {
            var result = new ProfileResult { Profile = profile, ProfileName = profile.name };
            var stopwatch = Stopwatch.StartNew();
            var changes = new ProjectChangeTracker();
            BuildSettingsSnapshot settings = null;

            try
            {
                // Recorded before the keystore and the profile change anything, and put back after the build.
                settings = BuildSettingsSnapshot.Capture(ActiveNamedTarget);

                foreach (var path in AndroidBuildFiles)
                    changes.TrackFile(path);

                changes.RecordSaves();

                ActiveProfile = profile;
                ActiveChanges = changes;
                ActiveScriptingDefines = profile.GetExtraScriptingDefines();

                if (target == BuildTarget.Android && request.Keystore != null)
                    request.Keystore.Apply();

                profile.ApplyProfile();

                // Before the Addressables content is built, so what the strip profiles leave out isn't in it either.
                StripRunner.Begin(profile, target, changes);

                if (target == BuildTarget.Android && request.ForceResolveAndroidDependencies &&
                    !AndroidDependencyResolver.ForceResolve(out var resolveError))
                {
                    result.Error = resolveError;
                    return result;
                }

                if (!BuildAddressables(out var addressablesError))
                {
                    result.Error = addressablesError;
                    return result;
                }

                var options = CreateBuildOptions(target, profile, request.OutputFolder);
                profile.ConfigureBuildOptions(ref options);
                result.OutputPath = options.locationPathName;
                ActiveScriptingDefines = options.extraScriptingDefines ?? Array.Empty<string>();

                // After the defines are final, so plugins whose Define Constraints exclude them are left out.
                PluginDefineConstraints.Register();

                Debug.Log($"[EasyBuilder] Building '{profile.name}' to {options.locationPathName}");

                BuildReport report;
                PluginDefineConstraints.BuildingPlayer = true;

                try
                {
                    report = BuildPipeline.BuildPlayer(options);
                }
                finally
                {
                    PluginDefineConstraints.BuildingPlayer = false;
                }

                result.Result = report.summary.result;

                if (result.Result == BuildResult.Succeeded && IsSplitApkFolder(target, result.OutputPath))
                    RenameSplitApks(result.OutputPath);

                // summary.totalSize is the size of the build's content before packaging, not of the APK, AAB or
                // project that was written, so measure the output on disk instead.
                result.TotalSize = GetSizeOnDisk(result.OutputPath) ?? report.summary.totalSize;

                if (result.Result == BuildResult.Cancelled)
                    result.Error = "Canceled.";
                else if (result.Result != BuildResult.Succeeded)
                    result.Error = GetFirstErrors(report);

                if (result.Result == BuildResult.Succeeded)
                {
                    // While the strip profiles are still applied, so the steps see what they left out.
                    var stripFailures = new List<string>();
                    result.StripCheck = StripRunner.CheckBuild(profile, target, result.OutputPath, report, stripFailures);

                    if (stripFailures.Count > 0)
                    {
                        result.Result = BuildResult.Failed;
                        result.Error = "Strip check failed: " + string.Join(" | ", stripFailures.Take(3)) +
                                       (stripFailures.Count > 3 ? $" (and {stripFailures.Count - 3} more, see the Console)" : string.Empty);
                    }
                }
            }
            catch (Exception e)
            {
                result.Result = BuildResult.Failed;
                result.Error = e.Message;
                Debug.LogException(e);
            }
            finally
            {
                try
                {
                    profile.RevertProfile();
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }

                try
                {
                    // Moves stripped files back and undoes the steps, before the files are put back.
                    StripRunner.End();
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }

                PutBackChanges(profile, settings, changes);
                ActiveProfile = null;
                ActiveChanges = null;
                ActiveScriptingDefines = Array.Empty<string>();
                result.Duration = stopwatch.Elapsed;
            }

            return result;
        }

        /// <summary>
        /// Runs after the profile's own revert and the strip steps', however the build ended, so the next profile and the
        /// project start from the same state as before. Puts back the Player Settings the keystore and the profile
        /// changed, then, byte for byte, the files the profile and its strip steps tracked, every asset file Unity saved
        /// while the profile was applied and built, and Unity's custom Android build files.
        /// </summary>
        private static void PutBackChanges(BaseBuildProfileSO profile, BuildSettingsSnapshot settings, ProjectChangeTracker changes)
        {
            try
            {
                settings?.Restore();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }

            try
            {
                var restored = changes.Restore();

                if (restored.Count > 0)
                    Debug.Log($"[EasyBuilder] Put back {restored.Count} file(s) that '{profile.name}' changed: {string.Join(", ", restored)}");
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }

            Debug.Log($"[EasyBuilder] Reverted profile '{profile.name}'.");
        }

        private static BuildPlayerOptions CreateBuildOptions(BuildTarget target, BaseBuildProfileSO profile, string outputFolder)
        {
            var options = new BuildPlayerOptions
            {
                target = target,
                targetGroup = BuildPipeline.GetBuildTargetGroup(target),
                scenes = GetBuildSettingsScenes(),
                locationPathName = GetOutputPath(target, profile, outputFolder),
            };

            // Mirror the options of the Build Settings window.
            var development = EditorUserBuildSettings.development;

            if (development)
                options.options |= BuildOptions.Development;
            if (development && EditorUserBuildSettings.allowDebugging)
                options.options |= BuildOptions.AllowDebugging;
            if (EditorUserBuildSettings.symlinkSources)
                options.options |= BuildOptions.SymlinkSources;
            if (development && EditorUserBuildSettings.connectProfiler)
                options.options |= BuildOptions.ConnectWithProfiler;
            if (development && EditorUserBuildSettings.buildWithDeepProfilingSupport)
                options.options |= BuildOptions.EnableDeepProfilingSupport;
            if (EditorUserBuildSettings.buildScriptsOnly)
                options.options |= BuildOptions.BuildScriptsOnly;

            return options;
        }

        private static string GetOutputPath(BuildTarget target, BaseBuildProfileSO profile, string outputFolder)
        {
            var namedTarget = NamedBuildTarget.FromBuildTargetGroup(BuildPipeline.GetBuildTargetGroup(target));
            var fileName = SanitizeFileName(
                $"{PlayerSettings.GetApplicationIdentifier(namedTarget)}_v{PlayerSettings.bundleVersion}_{GetBuildNumber(target)}_{profile.name}");
            var path = Path.Combine(outputFolder, fileName);

            if (target != BuildTarget.Android)
                return path; // iOS writes an Xcode project folder.

            if (EditorUserBuildSettings.exportAsGoogleAndroidProject)
                return path; // A Gradle project folder.

            if (PlayerSettings.Android.buildApkPerCpuArchitecture && !EditorUserBuildSettings.buildAppBundle)
            {
                // One APK per CPU architecture, written into this folder.
                Directory.CreateDirectory(path);
                return path;
            }

            return path + (EditorUserBuildSettings.buildAppBundle ? ".aab" : ".apk");
        }

        private static bool BuildAddressables(out string error)
        {
            error = null;

#if EASYBUILDER_ADDRESSABLES
            if (AddressableAssetSettingsDefaultObject.Settings == null)
                return true; // The package is installed but Addressables aren't set up in this project.

            Debug.Log("[EasyBuilder] Building Addressables content...");
            AddressableAssetSettings.BuildPlayerContent(out AddressablesPlayerBuildResult result);

            if (!string.IsNullOrEmpty(result.Error))
            {
                error = "Addressables content build failed: " + result.Error;
                return false;
            }
#endif

            return true;
        }

        public static string Summarize(IReadOnlyList<ProfileResult> results, int profileCount, string outputFolder,
            string changelogPath = null)
        {
            var succeeded = results.Count(result => result.Result == BuildResult.Succeeded);
            var text = new StringBuilder();
            text.AppendLine($"Easy Builder: {succeeded} of {profileCount} profile build(s) succeeded. Output folder: {outputFolder}");

            foreach (var result in results)
            {
                var name = result.ProfileName;

                if (result.Result == BuildResult.Succeeded)
                    text.AppendLine($"  ✓ {name} ({FormatDuration(result.Duration)}, {FormatSize(result.TotalSize)}): {result.OutputPath}" +
                                    (result.StripCheck.Count > 0 ? $" (strip check: {StripVerifier.Summarize(result.StripCheck.ToList())})" : string.Empty));
                else
                    text.AppendLine($"  ✗ {name}: {result.Result}{(string.IsNullOrEmpty(result.Error) ? "" : ". " + result.Error)}");
            }

            var skipped = profileCount - results.Count;

            if (skipped > 0)
                text.AppendLine($"  {skipped} remaining profile(s) were not built.");

            if (!string.IsNullOrEmpty(changelogPath))
                text.AppendLine($"Changelog: {changelogPath}");

            return text.ToString();
        }

        /// <summary>"0:45", "12:03", or "1:02:03" from an hour.</summary>
        internal static string FormatDuration(TimeSpan duration) =>
            duration.TotalHours >= 1 ? $"{(int)duration.TotalHours}:{duration:mm\\:ss}" : duration.ToString(@"m\:ss");

        /// <summary>"45.3 MB".</summary>
        internal static string FormatSize(ulong bytes) => EditorUtility.FormatBytes((long)bytes);

        /// <summary>
        /// Entry point for CI, for example:
        /// <code>
        /// Unity -batchmode -quit -projectPath . -buildTarget Android
        ///       -executeMethod EasyBuilder.BuildRunner.BuildFromCommandLine
        ///       -ebVersionProfile "Assets/Versions/Version 1.2.0.asset"
        ///       -ebProfiles "Assets/Profiles/Store.asset;Assets/Profiles/Demo.asset" -ebOutput Builds
        /// </code>
        /// Arguments:
        /// <list type="bullet">
        /// <item><c>-ebOutput &lt;folder&gt;</c> (required) where builds are written.</item>
        /// <item><c>-ebVersionProfile &lt;asset path or GUID&gt;</c> the version to build: its version, build number and
        /// changelog notes. Defaults to the window's selection, which CI machines usually don't have.</item>
        /// <item><c>-ebProfiles "&lt;a&gt;;&lt;b&gt;"</c> profile asset paths or GUIDs. Defaults to the window's selection.</item>
        /// <item><c>-ebKeystore &lt;asset path or GUID&gt;</c> keystore profile. Defaults to the window's selection.</item>
        /// <item><c>-ebSkipDependencyResolve</c> skips the EDM4U Android dependency resolve.</item>
        /// <item><c>-ebChangelogFile &lt;path&gt;</c> the changes in this version, written to a changelog file next to the
        /// builds. Defaults to the version profile's notes.</item>
        /// <item><c>-ebChangelogHistory &lt;path&gt;</c> a running changelog (e.g. CHANGELOG.md) to add this version to.
        /// Defaults to the window's setting.</item>
        /// <item><c>-ebChangelogDetail Brief|Normal|Detailed</c> which changes are written. Defaults to the window's setting.</item>
        /// <item><c>-ebChangelogLanguage en|fa</c> the language of the changelog files' headings. Defaults to the window's setting.</item>
        /// <item><c>-ebIncludeTestCases</c> lists the version profile's test cases after the notes in the changelog file.
        /// Defaults to the window's Include Test Cases setting.</item>
        /// </list>
        /// Keystore passwords are read from the environment variables named in the keystore profile.
        /// Exits with code 0 when every profile built and every post-build action ran without an error, and 1 otherwise.
        /// </summary>
        public static void BuildFromCommandLine()
        {
            var success = false;

            try
            {
                success = BuildFromArguments(CommandLine.Arguments);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }

            CommandLine.Exit(success);
        }

        private static bool BuildFromArguments(string[] args)
        {
            var errors = new List<string>();
            var settings = EasyBuilderSettings.instance;

            // The window's selection and options, then the arguments on top.
            var request = settings.CreateRequest();
            request.OutputFolder = CommandLine.Get(args, "-ebOutput");
            request.ForceResolveAndroidDependencies = !CommandLine.Has(args, "-ebSkipDependencyResolve");

            // Removed arguments fail the build, instead of it silently building another version or other notes.
            if (CommandLine.Has(args, "-ebVersion") || CommandLine.Has(args, "-ebBuildNumber"))
                errors.Add("-ebVersion and -ebBuildNumber are no longer supported: pass the version asset with -ebVersionProfile.");

            if (CommandLine.Has(args, "-ebChangelog"))
                errors.Add("-ebChangelog is no longer supported: write the notes to a file and pass it with -ebChangelogFile.");

            var versionProfileArgument = CommandLine.Get(args, "-ebVersionProfile");

            if (versionProfileArgument != null)
            {
                request.Version = CommandLine.LoadAsset<VersionProfileSO>(versionProfileArgument);
                request.Changelog = request.Version != null ? request.Version.Notes : null;
                request.TestCases = request.Version != null && settings.IncludeTestCases ? request.Version.TestCases : null;

                if (request.Version == null)
                    errors.Add($"Version profile not found: {versionProfileArgument}");
            }

            // The window's Include Test Cases is saved per user, so CI doesn't have it; this turns it on for one build.
            if (CommandLine.Has(args, "-ebIncludeTestCases"))
            {
                if (request.Version == null)
                    errors.Add("-ebIncludeTestCases needs a version profile to read the test cases from. Pass -ebVersionProfile.");
                else if (string.IsNullOrWhiteSpace(request.Version.TestCases))
                    Debug.LogWarning($"[EasyBuilder] -ebIncludeTestCases: {request.Version.DisplayName} has no test cases, so none are written.");
                else
                    request.TestCases = request.Version.TestCases;
            }

            var changelogFile = CommandLine.Get(args, "-ebChangelogFile");

            if (changelogFile != null)
            {
                var changelogPath = ProjectPaths.Resolve(changelogFile);

                if (File.Exists(changelogPath))
                    request.Changelog = File.ReadAllText(changelogPath);
                else
                    errors.Add($"Changelog file not found: {changelogFile}");
            }

            var historyArgument = CommandLine.Get(args, "-ebChangelogHistory");

            if (historyArgument != null)
                request.ChangelogHistoryFile = historyArgument;

            var detailArgument = CommandLine.Get(args, "-ebChangelogDetail");

            if (detailArgument != null)
            {
                if (EasyBuilder.Changelog.TryParseDetail(detailArgument, out var detail))
                    request.ChangelogDetail = detail;
                else
                    errors.Add($"-ebChangelogDetail must be Brief, Normal or Detailed, got '{detailArgument}'.");
            }

            var languageArgument = CommandLine.Get(args, "-ebChangelogLanguage");

            if (languageArgument != null)
            {
                if (EasyBuilder.Changelog.TryParseLanguage(languageArgument, out var language))
                    request.ChangelogLanguage = language;
                else
                    errors.Add($"-ebChangelogLanguage must be en or fa, got '{languageArgument}'.");
            }

            if (CommandLine.Has(args, "-ebProfiles"))
            {
                var profiles = new List<BaseBuildProfileSO>();

                foreach (var entry in CommandLine.GetList(args, "-ebProfiles"))
                {
                    var profile = CommandLine.LoadAsset<BaseBuildProfileSO>(entry);

                    if (profile != null)
                        profiles.Add(profile);
                    else
                        errors.Add($"Build profile not found: {entry}");
                }

                request.Profiles = profiles;
            }

            var keystoreArgument = CommandLine.Get(args, "-ebKeystore");

            if (keystoreArgument != null)
            {
                request.Keystore = CommandLine.LoadAsset<KeystoreProfileSO>(keystoreArgument);

                if (request.Keystore == null)
                    errors.Add($"Keystore profile not found: {keystoreArgument}");
            }

            if (!string.IsNullOrEmpty(request.OutputFolder))
                request.OutputFolder = Path.GetFullPath(request.OutputFolder);

            // Validate also fails when argument errors were already collected, so all problems are reported together.
            if (!Validate(request, errors))
            {
                foreach (var error in errors)
                    Debug.LogError("[EasyBuilder] " + error);

                return false;
            }

            var results = Run(request);
            return results.Count == request.Profiles.Count && results.All(result => result.Result == BuildResult.Succeeded) &&
                   !request.PostBuildActionFailed;
        }

        private static string GetFirstErrors(BuildReport report)
        {
            const int maxLength = 300;

            var messages = report.steps
                .SelectMany(step => step.messages)
                .Where(message => message.type == LogType.Error || message.type == LogType.Exception)
                .Select(message => message.content?.Trim().Split('\n')[0].Trim())
                .Where(content => !string.IsNullOrEmpty(content))
                .Select(content => content.Length > maxLength ? content.Substring(0, maxLength) + "…" : content)
                .Distinct()
                .Take(3)
                .ToList();

            return messages.Count > 0 ? string.Join(" | ", messages) : "See the Console for details.";
        }

        private static bool IsInsideAssetsFolder(string folder)
        {
            var full = Path.GetFullPath(folder).Replace('\\', '/').TrimEnd('/');
            var assets = Path.GetFullPath(Application.dataPath).Replace('\\', '/').TrimEnd('/');
            return full.Equals(assets, StringComparison.OrdinalIgnoreCase) ||
                   full.StartsWith(assets + "/", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsSplitApkFolder(BuildTarget target, string path)
        {
            return target == BuildTarget.Android && !EditorUserBuildSettings.exportAsGoogleAndroidProject &&
                   !EditorUserBuildSettings.buildAppBundle && PlayerSettings.Android.buildApkPerCpuArchitecture &&
                   Directory.Exists(path);
        }

        /// <summary>
        /// Unity names split APKs after the product ("My Game.arm64-v8a.apk"), the same for every profile and
        /// version. Renames them after their build folder instead, keeping the CPU architecture:
        /// "com.company.game_v1.2_7_Production.arm64-v8a.apk".
        /// </summary>
        private static void RenameSplitApks(string folder)
        {
            var buildName = Path.GetFileName(folder.TrimEnd('/', '\\'));

            foreach (var apk in Directory.GetFiles(folder, "*.apk"))
            {
                var withoutExtension = Path.GetFileNameWithoutExtension(apk);
                var dot = withoutExtension.LastIndexOf('.');

                if (dot < 0)
                    continue; // Not a "<product>.<architecture>.apk" file.

                var architecture = withoutExtension.Substring(dot + 1);
                var renamed = Path.Combine(folder, $"{buildName}.{architecture}.apk");

                if (string.Equals(apk, renamed, StringComparison.OrdinalIgnoreCase))
                    continue;

                try
                {
                    if (File.Exists(renamed))
                        File.Delete(renamed); // Left by an earlier build of the same version.

                    File.Move(apk, renamed);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    Debug.LogWarning($"[EasyBuilder] Couldn't rename {apk} to {renamed}: {e.Message}");
                }
            }
        }

        /// <summary>The size of a build file, or of every file in a build folder; null if it doesn't exist.</summary>
        private static ulong? GetSizeOnDisk(string path)
        {
            if (string.IsNullOrEmpty(path))
                return null;

            try
            {
                if (File.Exists(path))
                    return (ulong)new FileInfo(path).Length;

                if (Directory.Exists(path))
                    return (ulong)new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories).Sum(file => file.Length);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Debug.LogWarning($"[EasyBuilder] Couldn't measure the size of {path}: {e.Message}");
            }

            return null;
        }

        internal static string SanitizeFileName(string name)
        {
            foreach (var invalid in Path.GetInvalidFileNameChars())
                name = name.Replace(invalid, '_');

            return name;
        }
    }
}
