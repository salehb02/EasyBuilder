using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Player;
using UnityEngine;

namespace EasyBuilder
{
    /// <summary>
    /// Compiles the player scripts with a profile's scripting defines, without building. The editor never compiles
    /// code behind a profile-only define (<c>#if STORE_GOOGLE</c>), so a mistake there otherwise shows up only when
    /// that profile is built. This takes seconds instead.
    ///
    /// From the profile's inspector (Check Player Scripts), the profile's context menu, or the command line:
    /// <c>-executeMethod EasyBuilder.PlayerScriptsCheck.CheckFromCommandLine -ebProfiles "&lt;a&gt;;&lt;b&gt;"</c>.
    /// </summary>
    public static class PlayerScriptsCheck
    {
        private const string OutputFolder = "Temp/EasyBuilderPlayerScriptsCheck";

        /// <summary>
        /// Compiles the player scripts for <paramref name="target"/> with the defines the profile's build would get.
        /// Returns whether every player assembly compiled; the compiler's errors are added to <paramref name="errors"/>.
        /// </summary>
        public static bool Check(BaseBuildProfileSO profile, BuildTarget target, List<string> errors)
        {
            // The same defines the build gets, including any a custom profile adds in ConfigureBuildOptions.
            var defines = BuildRunner.GetBuildDefines(profile, target);

            var settings = new ScriptCompilationSettings
            {
                target = target,
                group = BuildPipeline.GetBuildTargetGroup(target),
                options = ScriptCompilationOptions.None,
                extraScriptingDefines = defines,
            };

            var compileErrors = new List<string>();

            void Collect(string message, string stackTrace, LogType type)
            {
                if (type == LogType.Error || type == LogType.Exception)
                    compileErrors.Add(message);
            }

            ScriptCompilationResult result;
            Application.logMessageReceived += Collect;

            try
            {
                if (Directory.Exists(OutputFolder))
                    Directory.Delete(OutputFolder, true);

                result = PlayerBuildInterface.CompilePlayerScripts(settings, OutputFolder);
            }
            finally
            {
                Application.logMessageReceived -= Collect;
            }

            var label = $"'{profile.name}' ({target}, defines: {(defines.Length == 0 ? "none" : string.Join(", ", defines))})";
            var compiled = result.assemblies?.Count ?? 0;
            var success = compiled > 0 && compileErrors.Count == 0;

            if (success)
            {
                Debug.Log($"[EasyBuilder] Player scripts of {label} compiled: {compiled} assemblies.");
            }
            else
            {
                if (compileErrors.Count == 0)
                    compileErrors.Add("No player assembly was compiled.");

                errors?.AddRange(compileErrors);
                Debug.LogError($"[EasyBuilder] Player scripts of {label} failed to compile:\n{string.Join("\n", compileErrors)}");
            }

            return success;
        }

        /// <summary>Checks each profile for the active build target and returns whether all of them compiled.</summary>
        public static bool Check(IEnumerable<BaseBuildProfileSO> profiles)
        {
            var allPassed = true;

            foreach (var profile in profiles.Where(profile => profile != null))
                allPassed &= Check(profile, EditorUserBuildSettings.activeBuildTarget, null);

            return allPassed;
        }

        [MenuItem("CONTEXT/BaseBuildProfileSO/Check Player Scripts")]
        private static void CheckFromContextMenu(MenuCommand command)
        {
            if (command.context is BaseBuildProfileSO profile)
                Check(new[] { profile });
        }

        /// <summary>
        /// Command line: <c>-ebProfiles "&lt;a&gt;;&lt;b&gt;"</c> with profile asset paths or GUIDs. Exits with code 0 when
        /// every profile's player scripts compiled, and 1 otherwise.
        /// </summary>
        public static void CheckFromCommandLine()
        {
            var entries = CommandLine.GetList(CommandLine.Arguments, "-ebProfiles");
            var allPassed = entries.Count > 0;

            if (entries.Count == 0)
                Debug.LogError("[EasyBuilder] Pass the profiles to check with -ebProfiles \"<a>;<b>\".");

            foreach (var entry in entries)
            {
                var profile = CommandLine.LoadAsset<BaseBuildProfileSO>(entry);

                if (profile == null)
                {
                    Debug.LogError($"[EasyBuilder] Build profile not found: {entry}");
                    allPassed = false;
                    continue;
                }

                allPassed &= Check(profile, EditorUserBuildSettings.activeBuildTarget, null);
            }

            CommandLine.Exit(allPassed);
        }
    }
}
