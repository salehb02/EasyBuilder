using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;

namespace EasyBuilder
{
    /// <summary>
    /// Lets a profile's Extra Scripting Defines leave native plugins (.aar, .jar, .so, .dll and so on) out of its
    /// build through their Define Constraints. Unity checks a plugin's constraints against the project's scripting
    /// defines only, not the extra defines a build is given, so a plugin constrained to <c>!GOOGLE_PLAY</c> was still
    /// packed into a build whose profile defines GOOGLE_PLAY.
    ///
    /// Before each profile's build, every plugin with Define Constraints gets an include check that evaluates them
    /// against the project's defines plus the profile's (<see cref="BuildRunner.ActiveScriptingDefines"/>). Outside an
    /// Easy Builder build it doesn't change anything. It can only leave a plugin out: Unity still checks the
    /// constraints against the project's defines itself, so a plugin that needs a define only a profile adds stays out.
    ///
    /// The same check leaves out the plugins the profile's strip profiles list (Exclude Files).
    /// </summary>
    internal static class PluginDefineConstraints
    {
        /// <summary>Adds the include check to every plugin that has Define Constraints or that a strip profile leaves out.</summary>
        internal static void Register()
        {
            foreach (var plugin in PluginImporter.GetAllImporters())
            {
                var constraints = plugin.DefineConstraints;
                var path = plugin.assetPath;

                if ((constraints == null || constraints.Length == 0) && !StripRunner.IsPluginExcluded(path))
                    continue;

                plugin.SetIncludeInBuildDelegate(_ => IsIncluded(path, constraints));
            }
        }

        /// <summary>
        /// Whether the player is being built. The include check applies then only: Unity keeps it for the rest of the
        /// editor session, and the Addressables content build compiles the player scripts without the profile's
        /// defines, so leaving a plugin out there broke that compile (code behind <c>#if !GOOGLE_PLAY</c> without the
        /// plugin it uses) from the second build of a session on.
        /// </summary>
        internal static bool BuildingPlayer { get; set; }

        private static bool IsIncluded(string path, string[] constraints)
        {
            if (BuildRunner.ActiveProfile == null || !BuildingPlayer)
                return true;

            if (StripRunner.IsPluginExcluded(path))
                return false;

            if (constraints == null || constraints.Length == 0)
                return true;

            var defines = new HashSet<string>(BuildRunner.ActiveScriptingDefines);
            PlayerSettings.GetScriptingDefineSymbols(BuildRunner.ActiveNamedTarget, out var projectDefines);
            defines.UnionWith(projectDefines);

            return Satisfies(constraints, defines);
        }

        /// <summary>
        /// Every constraint must hold. One holds when any of its <c>||</c> alternatives does: <c>NAME</c> when the
        /// define is set, <c>!NAME</c> when it isn't.
        /// </summary>
        internal static bool Satisfies(IEnumerable<string> constraints, ISet<string> defines) =>
            constraints
                .Where(constraint => !string.IsNullOrWhiteSpace(constraint))
                .All(constraint => constraint
                    .Split(new[] { "||" }, StringSplitOptions.None)
                    .Select(alternative => alternative.Trim())
                    .Any(alternative => alternative.StartsWith("!")
                        ? !defines.Contains(alternative.Substring(1).Trim())
                        : defines.Contains(alternative)));
    }
}
