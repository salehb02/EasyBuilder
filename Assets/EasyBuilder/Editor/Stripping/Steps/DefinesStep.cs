using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;

namespace EasyBuilder
{
    /// <summary>
    /// Scripting defines for the player's scripts. Code behind <c>#if</c>, assembly definitions and plugins whose
    /// Define Constraints exclude them are left out of the build.
    /// </summary>
    [Serializable]
    public sealed class DefinesStep : StripStep
    {
        private static readonly Regex DefineSymbolPattern = new(@"^[A-Za-z_][A-Za-z0-9_]*$");

        [Tooltip("Added to the build's scripting defines, like a build profile's Extra Scripting Defines, e.g. GOOGLE_PLAY.")]
        [SerializeField] private string[] defines = Array.Empty<string>();

        public override string Title => "Scripting Defines";

        public override string Help =>
            "Leaves out code behind #if, assembly definitions and plugins whose Define Constraints exclude these defines " +
            "(e.g. !GOOGLE_PLAY). The editor never compiles that code: use Check Player Scripts.";

        public override IEnumerable<string> GetScriptingDefines() =>
            (defines ?? Array.Empty<string>()).Select(define => define?.Trim()).Where(define => !string.IsNullOrEmpty(define));

        public override void Validate(BuildTarget target, List<string> errors)
        {
            foreach (var define in GetScriptingDefines())
                if (!DefineSymbolPattern.IsMatch(define))
                    errors.Add($"'{define}' is not a valid scripting define symbol.");
        }

        public override void Preview(StripPreview preview)
        {
            var own = GetScriptingDefines().ToList();

            if (own.Count == 0)
            {
                preview.Warning("No defines.");
                return;
            }

            preview.Info("Adds " + string.Join(", ", own) + ".");

            var assemblies = DefineEffects.AssembliesLeftOut(preview.Defines);
            var plugins = DefineEffects.PluginsLeftOut(preview.Defines, preview.Target);

            foreach (var assembly in assemblies)
                preview.Passed($"Assembly {assembly} is left out (its Define Constraints exclude these defines).");

            foreach (var plugin in plugins)
                preview.Passed($"Plugin {plugin} is left out (its Define Constraints exclude these defines).");

            if (assemblies.Count == 0 && plugins.Count == 0)
                preview.Info("No assembly definition or plugin has a Define Constraint these defines exclude; only #if code changes.");
        }

        public override void AddChecks(StripCheckList checks)
        {
            var defines = BuildRunner.ActiveProfile != null ? BuildRunner.ActiveScriptingDefines.ToList() : GetScriptingDefines().ToList();

            foreach (var assembly in DefineEffects.AssembliesLeftOut(defines))
                checks.NoAssembly(assembly);

            foreach (var plugin in DefineEffects.PluginsLeftOut(defines, checks.Target))
                PluginChecks.Add(checks, plugin);
        }
    }

    /// <summary>What a build's extra scripting defines leave out through Define Constraints.</summary>
    internal static class DefineEffects
    {
        [Serializable]
        private sealed class AssemblyDefinition
        {
            public string[] defineConstraints;
        }

        /// <summary>The player assemblies whose Define Constraints hold now but not with the extra defines.</summary>
        public static List<string> AssembliesLeftOut(IEnumerable<string> extraDefines)
        {
            var (without, with) = DefineSets(extraDefines);
            var leftOut = new List<string>();

            foreach (var assembly in CompilationPipeline.GetAssemblies(AssembliesType.PlayerWithoutTestAssemblies))
            {
                var path = CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName(assembly.name);

                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                    continue;

                string[] constraints;

                try
                {
                    constraints = JsonUtility.FromJson<AssemblyDefinition>(File.ReadAllText(path))?.defineConstraints;
                }
                catch (ArgumentException)
                {
                    continue; // Not valid JSON: Unity reports it.
                }

                if (constraints == null || constraints.Length == 0)
                    continue;

                if (PluginDefineConstraints.Satisfies(constraints, without) && !PluginDefineConstraints.Satisfies(constraints, with))
                    leftOut.Add(assembly.name);
            }

            return leftOut;
        }

        /// <summary>The plugins for the target whose Define Constraints hold now but not with the extra defines.</summary>
        public static List<string> PluginsLeftOut(IEnumerable<string> extraDefines, BuildTarget target)
        {
            var (without, with) = DefineSets(extraDefines);

            // Not PluginImporter.GetImporters: during a build it already leaves out the plugins a profile excludes.
            return PluginImporter.GetAllImporters()
                .Where(plugin => IsForTarget(plugin, target))
                .Where(plugin => plugin.DefineConstraints is { Length: > 0 } constraints &&
                                 PluginDefineConstraints.Satisfies(constraints, without) &&
                                 !PluginDefineConstraints.Satisfies(constraints, with))
                .Select(plugin => plugin.assetPath)
                .ToList();
        }

        /// <summary>Whether the plugin's import settings include it in builds for the target.</summary>
        internal static bool IsForTarget(PluginImporter plugin, BuildTarget target) =>
            plugin.GetCompatibleWithAnyPlatform() ? !plugin.GetExcludeFromAnyPlatform(target) : plugin.GetCompatibleWithPlatform(target);

        // The editor's defines for the active target (the project's and Unity's platform defines), without and with the extra ones.
        private static (HashSet<string> without, HashSet<string> with) DefineSets(IEnumerable<string> extraDefines)
        {
            var without = new HashSet<string>(EditorUserBuildSettings.activeScriptCompilationDefines);
            var with = new HashSet<string>(without);
            with.UnionWith(extraDefines ?? Enumerable.Empty<string>());
            return (without, with);
        }
    }
}
