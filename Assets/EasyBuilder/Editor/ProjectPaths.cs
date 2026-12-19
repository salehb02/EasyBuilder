using System;
using System.IO;
using UnityEngine;

namespace EasyBuilder
{
    /// <summary>Paths relative to the project folder (the folder that holds Assets/), so settings work on every machine.</summary>
    internal static class ProjectPaths
    {
        public static string ProjectFolder => Path.GetDirectoryName(Path.GetFullPath(Application.dataPath));

        /// <summary>A path relative to the project folder, or absolute, as a full path.</summary>
        public static string Resolve(string path) =>
            Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(ProjectFolder, path));

        /// <summary>
        /// A path inside the project folder as a relative path, such as Assets/x.asset; any other as a full path. Both
        /// with '/'.
        /// </summary>
        public static string ToRelative(string path)
        {
            var full = Resolve(path).Replace('\\', '/');
            var project = ProjectFolder.Replace('\\', '/').TrimEnd('/') + "/";
            return full.StartsWith(project, StringComparison.OrdinalIgnoreCase) ? full.Substring(project.Length) : full;
        }
    }
}
