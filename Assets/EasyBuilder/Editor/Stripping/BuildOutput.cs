using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace EasyBuilder
{
    /// <summary>
    /// Reads a finished build to check what it contains: an APK, an AAB, a folder of split APKs, or a folder (an exported
    /// Gradle project or an Xcode project). Entry paths use '/', relative to the APK/AAB root or the folder.
    /// </summary>
    public sealed class BuildOutput : IDisposable
    {
        private readonly List<(string label, ZipArchive archive, FileStream stream)> _archives = new();
        private readonly string _folder;
        private readonly Dictionary<string, byte[]> _read = new();

        private BuildOutput(string path)
        {
            Path = path;

            if (File.Exists(path))
            {
                AddArchive(path);
            }
            else if (Directory.Exists(path))
            {
                var apks = Directory.GetFiles(path, "*.apk");

                if (apks.Length > 0)
                {
                    foreach (var apk in apks)
                        AddArchive(apk);
                }
                else
                {
                    _folder = path;
                }
            }
        }

        public string Path { get; }

        public bool Exists => _archives.Count > 0 || _folder != null;

        /// <summary>
        /// The R8/ProGuard mapping file Unity writes next to a minified build (&lt;build&gt;_mapping.txt), or null. It lists
        /// every class that is in the build by its original name, also the ones minification renamed.
        /// </summary>
        public string MappingFile
        {
            get
            {
                var trimmed = Path.TrimEnd('/', '\\');
                var candidates = new[]
                {
                    System.IO.Path.Combine(System.IO.Path.GetDirectoryName(trimmed) ?? string.Empty, System.IO.Path.GetFileNameWithoutExtension(trimmed) + "_mapping.txt"),
                    trimmed + "_mapping.txt",
                };

                return candidates.FirstOrDefault(File.Exists);
            }
        }

        /// <summary>An Android App Bundle: entries are under the module's folder, e.g. base/assets/.</summary>
        public bool IsAppBundle => _archives.Any(entry => entry.label.EndsWith(".aab", StringComparison.OrdinalIgnoreCase));

        /// <summary>Has compiled Java code (classes*.dex), so Java packages can be checked.</summary>
        public bool HasDex => DexEntries.Any();

        public static BuildOutput Open(string path) => new(path);

        /// <summary>Every file in the build.</summary>
        public IEnumerable<string> Entries
        {
            get
            {
                foreach (var (_, archive, _) in _archives)
                    foreach (var entry in archive.Entries)
                        if (!entry.FullName.EndsWith("/"))
                            yield return entry.FullName.Replace('\\', '/');

                if (_folder == null)
                    yield break;

                foreach (var file in Directory.EnumerateFiles(_folder, "*", SearchOption.AllDirectories))
                    yield return file.Substring(_folder.Length).Replace('\\', '/').TrimStart('/');
            }
        }

        /// <summary>The path without the App Bundle module folder: base/assets/x becomes assets/x.</summary>
        public string WithoutModule(string entry)
        {
            if (!IsAppBundle)
                return entry;

            var slash = entry.IndexOf('/');
            return slash > 0 ? entry.Substring(slash + 1) : entry;
        }

        public IEnumerable<string> DexEntries => Entries.Where(entry => entry.EndsWith(".dex", StringComparison.OrdinalIgnoreCase));

        /// <summary>The app's manifest files: binary in an APK, protobuf in an AAB, text in an exported project.</summary>
        public IEnumerable<string> ManifestEntries => Entries.Where(entry => entry.EndsWith("AndroidManifest.xml", StringComparison.OrdinalIgnoreCase) &&
                                                                              !entry.Contains("/build/") && !entry.Contains("/res/"));

        /// <summary>IL2CPP's metadata or the Mono assemblies: where the names of the player's assemblies are.</summary>
        public IEnumerable<string> ManagedEntries => Entries.Where(entry =>
            entry.EndsWith("global-metadata.dat", StringComparison.OrdinalIgnoreCase) ||
            (entry.Contains("/Managed/") && entry.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)));

        public byte[] Read(string entry)
        {
            if (_read.TryGetValue(entry, out var cached))
                return cached;

            var bytes = ReadUncached(entry);
            _read[entry] = bytes;
            return bytes;
        }

        private byte[] ReadUncached(string entry)
        {
            foreach (var (_, archive, _) in _archives)
            {
                var zipEntry = archive.GetEntry(entry);

                if (zipEntry == null)
                    continue;

                using var stream = zipEntry.Open();
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                return copy.ToArray();
            }

            if (_folder != null)
            {
                var file = System.IO.Path.Combine(_folder, entry);

                if (File.Exists(file))
                    return File.ReadAllBytes(file);
            }

            return Array.Empty<byte>();
        }

        /// <summary>Whether any of the entries holds the text, in UTF-8 or UTF-16 (binary manifests use either).</summary>
        public bool AnyContains(IEnumerable<string> entries, string text, out string foundIn)
        {
            var utf8 = Encoding.UTF8.GetBytes(text);
            var utf16 = Encoding.Unicode.GetBytes(text);

            foreach (var entry in entries)
            {
                var bytes = Read(entry);

                if (IndexOf(bytes, utf8) >= 0 || IndexOf(bytes, utf16) >= 0)
                {
                    foundIn = entry;
                    return true;
                }
            }

            foundIn = null;
            return false;
        }

        public void Dispose()
        {
            foreach (var (_, archive, stream) in _archives)
            {
                archive.Dispose();
                stream.Dispose();
            }

            _archives.Clear();
            _read.Clear();
        }

        private void AddArchive(string file)
        {
            var stream = File.OpenRead(file);

            try
            {
                _archives.Add((System.IO.Path.GetFileName(file), new ZipArchive(stream, ZipArchiveMode.Read), stream));
            }
            catch (InvalidDataException)
            {
                stream.Dispose(); // Not a zip file: nothing to read.
            }
        }

        internal static int IndexOf(byte[] data, byte[] pattern)
        {
            if (pattern.Length == 0 || data.Length < pattern.Length)
                return -1;

            var first = pattern[0];
            var last = data.Length - pattern.Length;

            for (var i = 0; i <= last; i++)
            {
                if (data[i] != first)
                    continue;

                var j = 1;

                while (j < pattern.Length && data[i + j] == pattern[j])
                    j++;

                if (j == pattern.Length)
                    return i;
            }

            return -1;
        }
    }
}
