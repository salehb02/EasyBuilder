using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Build.Reporting;

namespace EasyBuilder
{
    /// <summary>
    /// What a finished build must not contain, collected from the strip steps (<see cref="StripStep.AddChecks"/>).
    /// </summary>
    public sealed class StripCheckList
    {
        private readonly List<StripCheck> _checks = new();
        private readonly HashSet<string> _keys = new();

        public StripCheckList(BuildTarget target)
        {
            Target = target;
        }

        public BuildTarget Target { get; }

        public IReadOnlyList<StripCheck> Checks => _checks;

        /// <summary>The step adding checks, named in each one.</summary>
        internal string Source { get; set; }

        /// <summary>No class of this Java/Kotlin package (or its subpackages) in the app's code (dex).</summary>
        public void NoJavaPackage(string package) => Add(new JavaPackageCheck(package));

        /// <summary>No file whose path in the build matches the pattern (* within a folder, ** across folders).</summary>
        public void NoBuildFile(string pattern) => Add(new BuildFileCheck(pattern));

        /// <summary>The text isn't in the app's manifest (a permission, activity, meta-data name and so on).</summary>
        public void NoManifestText(string text) => Add(new ManifestTextCheck(text));

        /// <summary>No player assembly (C# or a managed plugin DLL) with this name.</summary>
        public void NoAssembly(string assemblyName) => Add(new AssemblyCheck(assemblyName));

        /// <summary>The asset isn't packed into the build. Checked right after a build only: it needs Unity's build report.</summary>
        public void NoPackedAsset(string assetPath) => Add(new PackedAssetCheck(assetPath));

        public void Add(StripCheck check)
        {
            if (check == null || string.IsNullOrWhiteSpace(check.Subject))
                return;

            check.Source ??= Source;

            if (_keys.Add(check.GetType().Name + "|" + check.Subject))
                _checks.Add(check);
        }
    }

    /// <summary>One thing a finished build must not contain.</summary>
    public abstract class StripCheck
    {
        protected StripCheck(string subject)
        {
            Subject = subject?.Trim();
        }

        /// <summary>What is checked: the package, file pattern, text…</summary>
        public string Subject { get; }

        /// <summary>The step that asked for the check.</summary>
        public string Source { get; internal set; }

        public abstract string Description { get; }

        /// <param name="report">Unity's report of the build, or null when checking a build file afterwards.</param>
        public abstract StripFinding Run(BuildOutput output, BuildReport report);

        protected StripFinding Passed(string message) => new(StripSeverity.Passed, Label(message));
        protected StripFinding Failed(string message) => new(StripSeverity.Error, Label(message));
        protected StripFinding NotChecked(string message) => new(StripSeverity.Warning, Label(message));

        private string Label(string message) => string.IsNullOrEmpty(Source) ? message : $"{message} ({Source})";
    }

    internal sealed class JavaPackageCheck : StripCheck
    {
        public JavaPackageCheck(string package) : base(package?.Trim().TrimEnd('.', '*').Replace('/', '.')) { }

        public override string Description => $"No Java code of {Subject}";

        public override StripFinding Run(BuildOutput output, BuildReport report)
        {
            var dex = output.DexEntries.ToList();

            if (dex.Count == 0)
                return NotChecked($"Java code of {Subject} not checked: the build has no compiled code (dex)");

            // Dex files name classes by their descriptor: Lcom/company/sdk/Class;
            var descriptor = "L" + Subject.Replace('.', '/') + "/";

            if (output.AnyContains(dex, descriptor, out var foundIn))
                return Failed($"Java code of {Subject} is in the build ({foundIn})");

            // Minification can rename the classes; its mapping file still lists them by their original name.
            var mapping = output.MappingFile;

            if (mapping != null && MappingHasPackage(mapping, Subject))
                return Failed($"Java code of {Subject} is in the build, renamed by minification ({System.IO.Path.GetFileName(mapping)})");

            return Passed($"No Java code of {Subject}" + (mapping != null ? " (also checked the minification mapping)" : string.Empty));
        }

        // Class lines start at the beginning of the line: "com.company.sdk.Class -> a.b:".
        private static bool MappingHasPackage(string mappingFile, string package)
        {
            var prefix = package + ".";

            foreach (var line in File.ReadLines(mappingFile))
                if (line.StartsWith(prefix, StringComparison.Ordinal) && line.Contains(" -> "))
                    return true;

            return false;
        }
    }

    internal sealed class BuildFileCheck : StripCheck
    {
        private readonly Regex _pattern;

        public BuildFileCheck(string pattern) : base(pattern?.Replace('\\', '/').TrimStart('/'))
        {
            _pattern = string.IsNullOrEmpty(Subject) ? null : GlobToRegex(Subject);
        }

        public override string Description => $"No file {Subject}";

        public override StripFinding Run(BuildOutput output, BuildReport report)
        {
            var match = output.Entries.FirstOrDefault(entry => _pattern.IsMatch(entry) || _pattern.IsMatch(output.WithoutModule(entry)));

            return match != null
                ? Failed($"{match} is in the build")
                : Passed($"No file {Subject}");
        }

        internal static Regex GlobToRegex(string glob)
        {
            var pattern = Regex.Escape(glob)
                .Replace(@"\*\*/", "(.*/)?")
                .Replace(@"\*\*", ".*")
                .Replace(@"\*", "[^/]*")
                .Replace(@"\?", "[^/]");

            return new Regex("^" + pattern + "$", RegexOptions.IgnoreCase);
        }
    }

    internal sealed class ManifestTextCheck : StripCheck
    {
        public ManifestTextCheck(string text) : base(text) { }

        public override string Description => $"{Subject} not in the manifest";

        public override StripFinding Run(BuildOutput output, BuildReport report)
        {
            var manifests = output.ManifestEntries.ToList();

            if (manifests.Count == 0)
                return NotChecked($"Manifest entry {Subject} not checked: the build has no Android manifest");

            return output.AnyContains(manifests, Subject, out var foundIn)
                ? Failed($"{Subject} is in the manifest ({foundIn})")
                : Passed($"{Subject} not in the manifest");
        }
    }

    internal sealed class AssemblyCheck : StripCheck
    {
        public AssemblyCheck(string assemblyName) : base(TrimDll(assemblyName)) { }

        public override string Description => $"No assembly {Subject}";

        public override StripFinding Run(BuildOutput output, BuildReport report)
        {
            var managed = output.ManagedEntries.ToList();

            if (managed.Count == 0)
                return NotChecked($"Assembly {Subject} not checked: the build has no Mono assemblies or IL2CPP metadata");

            var fileName = Subject + ".dll";

            // Mono builds ship the DLLs; IL2CPP keeps every assembly's file name in its metadata.
            var dll = managed.FirstOrDefault(entry => entry.EndsWith("/" + fileName, StringComparison.OrdinalIgnoreCase));

            if (dll != null)
                return Failed($"Assembly {Subject} is in the build ({dll})");

            var metadata = managed.Where(entry => entry.EndsWith("global-metadata.dat", StringComparison.OrdinalIgnoreCase));

            return output.AnyContains(metadata, fileName, out var foundIn)
                ? Failed($"Assembly {Subject} is in the build ({foundIn})")
                : Passed($"No assembly {Subject}");
        }

        private static string TrimDll(string name)
        {
            name = name?.Trim();
            return name != null && name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? name.Substring(0, name.Length - 4) : name;
        }
    }

    internal sealed class PackedAssetCheck : StripCheck
    {
        public PackedAssetCheck(string assetPath) : base(assetPath?.Replace('\\', '/')) { }

        public override string Description => $"{Subject} not packed into the build";

        public override StripFinding Run(BuildOutput output, BuildReport report)
        {
            if (report == null)
                return new StripFinding(StripSeverity.Info, $"{Subject} not checked in Unity's build data: only checked right after a build");

            var packed = report.packedAssets.Any(assets => assets.contents.Any(info =>
                string.Equals(info.sourceAssetPath, Subject, StringComparison.OrdinalIgnoreCase)));

            return packed ? Failed($"{Subject} is packed into the build") : Passed($"{Subject} not packed into the build");
        }
    }

    /// <summary>A check that always fails, for a step that couldn't say what to check.</summary>
    internal sealed class ErrorCheck : StripCheck
    {
        public ErrorCheck(string message) : base(message) { }

        public override string Description => Subject;

        public override StripFinding Run(BuildOutput output, BuildReport report) => Failed(Subject);
    }

    /// <summary>The checks that show a plugin is out of a build.</summary>
    internal static class PluginChecks
    {
        public static void Add(StripCheckList checks, string pluginPath)
        {
            var name = Path.GetFileName(pluginPath.TrimEnd('/'));
            var extension = Path.GetExtension(name).ToLowerInvariant();

            switch (extension)
            {
                case ".so":
                    checks.NoBuildFile("**/" + name);
                    break;

                case ".dll":
                    if (AssetImporter.GetAtPath(pluginPath) is PluginImporter { isNativePlugin: false })
                        checks.NoAssembly(Path.GetFileNameWithoutExtension(name));
                    else
                        checks.NoBuildFile("**/" + name);
                    break;

                case ".aar":
                case ".jar":
                case ".androidlib":
                    foreach (var package in JavaPackagesOf(pluginPath))
                        checks.NoJavaPackage(package);
                    break;

                case ".framework":
                case ".xcframework":
                case ".bundle":
                    checks.NoBuildFile("**/" + name + "/**");
                    break;

                default:
                    checks.NoBuildFile("**/" + name);
                    break;
            }
        }

        /// <summary>
        /// The Java packages of an Android library's classes, from its classes.jar and libs/*.jar: the first three
        /// levels, e.g. com.company.sdk. Empty when the library has no compiled code.
        /// </summary>
        public static List<string> JavaPackagesOf(string pluginPath)
        {
            var packages = new SortedSet<string>(StringComparer.Ordinal);

            try
            {
                if (Directory.Exists(pluginPath))
                {
                    foreach (var jar in Directory.EnumerateFiles(pluginPath, "*.jar", SearchOption.AllDirectories))
                        using (var stream = File.OpenRead(jar))
                            AddPackagesOfJar(stream, packages);
                }
                else if (pluginPath.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                {
                    using var stream = File.OpenRead(pluginPath);
                    AddPackagesOfJar(stream, packages);
                }
                else if (pluginPath.EndsWith(".aar", StringComparison.OrdinalIgnoreCase))
                {
                    using var stream = File.OpenRead(pluginPath);
                    using var aar = new ZipArchive(stream, ZipArchiveMode.Read);

                    foreach (var entry in aar.Entries.Where(entry => entry.FullName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)))
                    {
                        using var jarStream = entry.Open();
                        using var copy = new MemoryStream();
                        jarStream.CopyTo(copy);
                        copy.Position = 0;
                        AddPackagesOfJar(copy, packages);
                    }
                }
            }
            catch (Exception e) when (e is IOException || e is InvalidDataException || e is UnauthorizedAccessException)
            {
                UnityEngine.Debug.LogWarning($"[EasyBuilder] Couldn't read the Java classes of {pluginPath}: {e.Message}");
            }

            return Reduce(packages);
        }

        private static void AddPackagesOfJar(Stream stream, ISet<string> packages)
        {
            using var jar = new ZipArchive(stream, ZipArchiveMode.Read, true);

            foreach (var entry in jar.Entries)
            {
                var path = entry.FullName;

                if (!path.EndsWith(".class", StringComparison.OrdinalIgnoreCase) || path.StartsWith("META-INF/"))
                    continue;

                var folders = path.Split('/');

                if (folders.Length < 2)
                    continue; // A class without a package.

                // The class's package, at most three levels deep: com/company/sdk.
                packages.Add(string.Join(".", folders.Take(Math.Min(3, folders.Length - 1))));
            }
        }

        // Libraries many SDKs bundle and the app may well use itself: their code being in the build proves nothing.
        private static readonly string[] SharedPackages = { "android", "androidx", "kotlin", "kotlinx", "com.google", "org.jetbrains", "org.intellij", "javax", "java" };

        // Drops shared libraries, and packages inside another listed one: com.a.b covers com.a.b.c.
        private static List<string> Reduce(SortedSet<string> packages) =>
            packages
                .Where(package => !SharedPackages.Any(shared => package == shared || package.StartsWith(shared + ".")))
                .Where(package => !packages.Any(other => other != package && package.StartsWith(other + ".")))
                .ToList();
    }
}
