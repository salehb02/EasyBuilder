using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace EasyBuilder
{
    /// <summary>
    /// The Gradle project Unity generated for an Android build, as strip steps edit it. Each edited file keeps its
    /// original text in a marker comment at its end; the next build puts the original back before anything else, so a
    /// Gradle project that Unity reuses between builds never stays stripped for a build that doesn't strip.
    /// </summary>
    public sealed class AndroidGradleProject
    {
        private AndroidGradleProject(string unityLibraryPath, bool readOnly)
        {
            UnityLibraryPath = unityLibraryPath;
            var root = Path.GetDirectoryName(Path.GetFullPath(unityLibraryPath).TrimEnd('/', '\\')) ?? unityLibraryPath;

            UnityLibraryBuildGradle = new GradleFile(Path.Combine(unityLibraryPath, "build.gradle"), readOnly);
            LauncherBuildGradle = new GradleFile(Path.Combine(root, "launcher", "build.gradle"), readOnly);
            UnityLibraryManifest = new ManifestFile(Path.Combine(unityLibraryPath, "src", "main", "AndroidManifest.xml"), readOnly);
            LauncherManifest = new ManifestFile(Path.Combine(root, "launcher", "src", "main", "AndroidManifest.xml"), readOnly);
        }

        /// <summary>The unityLibrary module folder (what IPostGenerateGradleAndroidProject receives).</summary>
        public string UnityLibraryPath { get; }

        /// <summary>unityLibrary/build.gradle, from mainTemplate.gradle.</summary>
        public GradleFile UnityLibraryBuildGradle { get; }

        /// <summary>launcher/build.gradle, from launcherTemplate.gradle.</summary>
        public GradleFile LauncherBuildGradle { get; }

        /// <summary>unityLibrary/src/main/AndroidManifest.xml, from Plugins/Android/AndroidManifest.xml.</summary>
        public ManifestFile UnityLibraryManifest { get; }

        /// <summary>
        /// launcher/src/main/AndroidManifest.xml, the app's own manifest. It wins over every library's manifest when
        /// Gradle merges them, so tools:node="remove" entries here remove entries of any library.
        /// </summary>
        public ManifestFile LauncherManifest { get; }

        internal IEnumerable<ProjectTextFile> Files => new ProjectTextFile[] { UnityLibraryBuildGradle, LauncherBuildGradle, UnityLibraryManifest, LauncherManifest };

        /// <summary>Opens the project and puts back what an earlier build stripped. Edits are written by <see cref="Save"/>.</summary>
        internal static AndroidGradleProject Open(string unityLibraryPath) => new(unityLibraryPath, false);

        /// <summary>Opens a copy in memory, as it would be before stripping: edits are never written.</summary>
        internal static AndroidGradleProject OpenReadOnly(string unityLibraryPath) => new(unityLibraryPath, true);

        /// <summary>Writes the edited files (and the ones put back from an earlier strip).</summary>
        internal void Save()
        {
            foreach (var file in Files)
                file.Save();
        }

        /// <summary>
        /// The unityLibrary folder of the last Android build's Gradle project in this project's Library, or null. A
        /// preview edits a copy of it in memory.
        /// </summary>
        public static string FindLastUnityLibrary()
        {
            var candidates = new[] { "Library/Bee/Android/Prj/IL2CPP/Gradle/unityLibrary", "Library/Bee/Android/Prj/Mono2x/Gradle/unityLibrary" };

            return candidates
                .Where(path => File.Exists(Path.Combine(path, "build.gradle")))
                .OrderByDescending(path => File.GetLastWriteTimeUtc(Path.Combine(path, "build.gradle")))
                .FirstOrDefault();
        }

        /// <summary>The last build's merged app manifest (written by Gradle), or null.</summary>
        public static string FindLastMergedManifest(string unityLibraryPath)
        {
            if (string.IsNullOrEmpty(unityLibraryPath))
                return null;

            var intermediates = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(unityLibraryPath).TrimEnd('/', '\\')) ?? "", "launcher", "build", "intermediates");

            if (!Directory.Exists(intermediates))
                return null;

            return Directory.EnumerateFiles(intermediates, "AndroidManifest.xml", SearchOption.AllDirectories)
                .Where(path => path.Replace('\\', '/').Contains("/merged_manifest"))
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
        }
    }

    /// <summary>A text file of the generated Gradle project.</summary>
    public abstract class ProjectTextFile
    {
        private readonly bool _readOnly;
        private readonly string _original;
        private readonly bool _wasStripped;

        protected ProjectTextFile(string path, bool readOnly)
        {
            Path = path;
            _readOnly = readOnly;
            Exists = File.Exists(path);

            if (!Exists)
                return;

            var text = File.ReadAllText(path);
            _original = TryReadOriginal(text, out var original) ? original : text;
            _wasStripped = _original != text;
            Text = _original;
        }

        public string Path { get; }

        public bool Exists { get; }

        /// <summary>The file's text as it is now, starting from Unity's original.</summary>
        public string Text { get; set; }

        public bool Changed => Exists && Text != _original;

        protected abstract string MarkerStart { get; }
        protected abstract string MarkerEnd { get; }

        internal void Save()
        {
            if (_readOnly || !Exists)
                return;

            if (Changed)
            {
                var newline = Text.Contains("\r\n") ? "\r\n" : "\n";
                var marker = MarkerStart + Convert.ToBase64String(Encoding.UTF8.GetBytes(_original)) + MarkerEnd;
                File.WriteAllText(Path, Text.TrimEnd('\r', '\n') + newline + marker + newline);
            }
            else if (_wasStripped)
            {
                File.WriteAllText(Path, _original);
            }
        }

        private bool TryReadOriginal(string text, out string original)
        {
            original = null;
            var start = text.LastIndexOf(MarkerStart, StringComparison.Ordinal);

            if (start < 0)
                return false;

            start += MarkerStart.Length;
            var end = text.IndexOf(MarkerEnd, start, StringComparison.Ordinal);

            if (end < 0)
                return false;

            try
            {
                original = Encoding.UTF8.GetString(Convert.FromBase64String(text.Substring(start, end - start)));
                return true;
            }
            catch (FormatException)
            {
                return false;
            }
        }
    }

    /// <summary>A build.gradle of the generated project.</summary>
    public sealed class GradleFile : ProjectTextFile
    {
        /// <summary>A line that declares a dependency: implementation 'a:b:1', api(...), compileOnly ..., and so on.</summary>
        private static readonly Regex DependencyLine = new(
            @"^\s*(implementation|api|compileOnly|runtimeOnly|compile|annotationProcessor|kapt|ksp|\w+Implementation|\w+Api)\b\s*[\(""']",
            RegexOptions.Compiled);

        internal const string StrippedPrefix = "// [EasyBuilder strip] ";

        internal GradleFile(string path, bool readOnly) : base(path, readOnly) { }

        protected override string MarkerStart => "// [EasyBuilder strip: original ";
        protected override string MarkerEnd => "]";

        /// <summary>The dependency lines that aren't commented out.</summary>
        public IEnumerable<string> DependencyLines =>
            Exists ? Text.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => DependencyLine.IsMatch(line)) : Enumerable.Empty<string>();

        /// <summary>Comments out the dependency lines that contain any of the texts. Returns the lines it commented out.</summary>
        public List<string> CommentOutDependencies(IReadOnlyCollection<string> containing)
        {
            var removed = new List<string>();

            if (!Exists || containing.Count == 0)
                return removed;

            var lines = Text.Split('\n');

            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];

                if (!DependencyLine.IsMatch(line) || !containing.Any(text => line.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0))
                    continue;

                var indent = line.Length - line.TrimStart().Length;
                lines[i] = line.Substring(0, indent) + StrippedPrefix + line.Substring(indent);
                removed.Add(line.Trim());
            }

            Text = string.Join("\n", lines);
            return removed;
        }

        /// <summary>Adds Gradle code at the end of the file.</summary>
        public void Append(string code)
        {
            if (!Exists || string.IsNullOrWhiteSpace(code))
                return;

            var newline = Text.Contains("\r\n") ? "\r\n" : "\n";
            Text = Text.TrimEnd('\r', '\n') + newline + newline + code.Replace("\r\n", "\n").Replace("\n", newline) + newline;
        }
    }

    /// <summary>An AndroidManifest.xml of the generated project.</summary>
    public sealed class ManifestFile : ProjectTextFile
    {
        internal const string AndroidNamespace = "http://schemas.android.com/apk/res/android";
        internal const string ToolsNamespace = "http://schemas.android.com/tools";

        /// <summary>Elements that go in &lt;manifest&gt;; every other kind goes in &lt;application&gt;.</summary>
        internal static readonly HashSet<string> ManifestLevelElements = new() { "uses-permission", "uses-permission-sdk-23", "uses-feature" };

        internal ManifestFile(string path, bool readOnly) : base(path, readOnly) { }

        protected override string MarkerStart => "<!-- [EasyBuilder strip: original ";
        protected override string MarkerEnd => "] -->";

        /// <summary>
        /// Adds &lt;element android:name="name" tools:node="remove"/&gt;, so Gradle leaves every entry of that kind and
        /// name out of the merged manifest, whichever manifest it comes from.
        /// </summary>
        public void AddRemoveEntry(string element, string name)
        {
            if (!Exists)
                return;

            var document = new XmlDocument { PreserveWhitespace = false };
            document.LoadXml(Text);
            var manifest = document.DocumentElement ?? throw new XmlException($"{Path} has no root element.");

            if (!manifest.HasAttribute("xmlns:tools"))
            {
                var declaration = document.CreateAttribute("xmlns", "tools", "http://www.w3.org/2000/xmlns/");
                declaration.Value = ToolsNamespace;
                manifest.Attributes.Append(declaration);
            }

            XmlElement parent = manifest;

            if (!ManifestLevelElements.Contains(element))
            {
                parent = manifest["application"];

                if (parent == null)
                {
                    parent = document.CreateElement("application");
                    manifest.AppendChild(parent);
                }
            }

            var entry = document.CreateElement(element);
            var nameAttribute = document.CreateAttribute("android", "name", AndroidNamespace);
            nameAttribute.Value = name;
            entry.Attributes.Append(nameAttribute);
            var nodeAttribute = document.CreateAttribute("tools", "node", ToolsNamespace);
            nodeAttribute.Value = "remove";
            entry.Attributes.Append(nodeAttribute);
            parent.AppendChild(entry);

            Text = Write(document);
        }

        private static string Write(XmlDocument document)
        {
            var settings = new XmlWriterSettings { Indent = true, IndentChars = "  ", Encoding = new UTF8Encoding(false), NewLineChars = "\n" };

            using var stream = new MemoryStream();

            using (var writer = XmlWriter.Create(stream, settings))
                document.Save(writer);

            return new UTF8Encoding(false).GetString(stream.ToArray());
        }
    }
}
