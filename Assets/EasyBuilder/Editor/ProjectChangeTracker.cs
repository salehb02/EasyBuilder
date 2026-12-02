using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using Object = UnityEngine.Object;

namespace EasyBuilder
{
    /// <summary>
    /// Records assets and files a profile is about to change: each asset's in-memory state and each file's exact
    /// bytes on disk, so they can be put back byte for byte after the build.
    /// </summary>
    internal sealed class ProjectChangeTracker
    {
        private readonly List<(Object asset, string json)> _assets = new();
        private readonly List<(string path, byte[] bytes)> _files = new();

        public void TrackAsset(Object asset)
        {
            if (asset == null)
                return;

            // The first record holds the original state.
            if (!_assets.Any(entry => entry.asset == asset))
                _assets.Add((asset, EditorJsonUtility.ToJson(asset)));

            TrackFile(AssetDatabase.GetAssetPath(asset));
        }

        public void TrackFile(string path)
        {
            if (string.IsNullOrEmpty(path))
                return;

            path = Normalize(path);

            if (_files.Any(entry => entry.path == path))
                return;

            // A file that doesn't exist yet is recorded as null and is deleted again on restore.
            _files.Add((path, File.Exists(path) ? File.ReadAllBytes(path) : null));
        }

        /// <summary>Puts the tracked assets' in-memory state back, so the open editor sees the original values.</summary>
        public void RestoreInMemory()
        {
            foreach (var (asset, json) in _assets)
            {
                if (asset == null)
                    continue;

                EditorJsonUtility.FromJsonOverwrite(json, asset);
                EditorUtility.SetDirty(asset);
            }
        }

        /// <summary>
        /// Writes the tracked files' original bytes back and reimports the ones that changed. Run it after saving:
        /// Unity can serialize an asset slightly differently from the file it was loaded from.
        /// </summary>
        public void RestoreFiles()
        {
            var changed = false;

            foreach (var (path, bytes) in _files)
            {
                var exists = File.Exists(path);

                if (bytes == null)
                {
                    if (!exists)
                        continue;

                    if (IsAssetPath(path))
                        AssetDatabase.DeleteAsset(path);
                    else
                        File.Delete(path);

                    changed = true;
                    continue;
                }

                if (exists && File.ReadAllBytes(path).SequenceEqual(bytes))
                    continue;

                var directory = Path.GetDirectoryName(path);

                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);

                File.WriteAllBytes(path, bytes);
                changed = true;

                if (IsAssetPath(path))
                    AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            }

            if (changed)
                AssetDatabase.Refresh();
        }

        private static string Normalize(string path)
        {
            var projectRoot = ToForwardSlashes(Directory.GetCurrentDirectory()) + "/";
            path = ToForwardSlashes(path);

            return path.StartsWith(projectRoot, System.StringComparison.OrdinalIgnoreCase) ? path.Substring(projectRoot.Length) : path;

            static string ToForwardSlashes(string value) => value.Replace('\\', '/');
        }

        private static bool IsAssetPath(string path) => path.StartsWith("Assets/") || path.StartsWith("Packages/");
    }
}
