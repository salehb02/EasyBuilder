using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace EasyBuilder
{
    /// <summary>
    /// What one profile's build changes, so it can be put back byte for byte afterwards: the assets and files the profile
    /// and its strip steps track (each asset's in-memory state and each file's exact bytes on disk), and, while
    /// <see cref="RecordSaves"/> is on, each asset file just before Unity saves it. <see cref="BuildRunner"/> makes one
    /// for each profile it builds.
    /// </summary>
    internal sealed class ProjectChangeTracker
    {
        private readonly List<(Object asset, string json)> _assets = new();
        private readonly List<(string path, byte[] bytes)> _files = new();
        private DateTime _recordingSinceUtc;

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

            path = ProjectPaths.ToRelative(path);

            if (_files.Any(entry => entry.path == path))
                return;

            // A file that doesn't exist yet is recorded as null and is deleted again on restore.
            _files.Add((path, File.Exists(path) ? File.ReadAllBytes(path) : null));
        }

        /// <summary>
        /// Until <see cref="Restore"/>, records each asset file under Assets/ just before Unity saves it,
        /// while the file still holds the original. Scenes are left out: Unity asks to reload an open scene whose file
        /// changes. So are files created or rewritten after recording started: see <see cref="TrackSavedAsset"/>.
        /// Only one tracker records at a time.
        /// </summary>
        public void RecordSaves()
        {
            _recordingSinceUtc = DateTime.UtcNow;
            SavedAssetRecorder.Tracker = this;
        }

        private void StopRecordingSaves()
        {
            if (SavedAssetRecorder.Tracker == this)
                SavedAssetRecorder.Tracker = null;
        }

        internal void TrackSavedAsset(string path)
        {
            if (string.IsNullOrEmpty(path) || !path.StartsWith("Assets/") || path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
                return;

            try
            {
                // Only a file still as it was when recording started holds an original to go back to. One created or
                // rewritten since then belongs to a tool working during the build, such as EDM4U's local Maven repo
                // and Gradle template backups, Firebase's generated activity or Addressables' link.xml: it holds a
                // passing state, and putting that back would undo the tool's work (EDM4U's local AARs turned back
                // into plugins, packed twice). Such files are kept as the build left them.
                if (File.Exists(path) && !ChangedSinceRecordingStarted(path))
                    TrackFile(path);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Debug.LogWarning($"[EasyBuilder] Couldn't record {path} before it was saved, so it won't be put back after the build: {e.Message}");
            }
        }

        // Creation time catches a copied file, whose write time is the source's (File.Copy keeps it).
        private bool ChangedSinceRecordingStarted(string path)
        {
            var file = new FileInfo(path);
            return file.CreationTimeUtc >= _recordingSinceUtc || file.LastWriteTimeUtc >= _recordingSinceUtc;
        }

        /// <summary>
        /// Puts everything back and returns the files that had to change: first the tracked assets in memory, then saves
        /// (recording, just before, the files of changes still only in memory) and stops recording, then writes the
        /// original bytes of every recorded file back. Saving can write a file that differs from the original in bytes,
        /// so the files come last.
        /// </summary>
        public List<string> Restore()
        {
            try
            {
                RestoreInMemory();
                AssetDatabase.SaveAssets();
            }
            catch (Exception e)
            {
                Debug.LogException(e); // The files are still put back.
            }
            finally
            {
                StopRecordingSaves();
            }

            return RestoreFiles();
        }

        /// <summary>Puts the tracked assets' in-memory state back, so the open editor sees the original values.</summary>
        private void RestoreInMemory()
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
        /// Writes the tracked files' original bytes back and reimports the ones that changed, and returns their paths.
        /// Run it after saving: Unity can serialize an asset slightly differently from the file it was loaded from.
        /// Reimporting an asset also puts its original values back in memory.
        /// </summary>
        private List<string> RestoreFiles()
        {
            var restored = new List<string>();

            foreach (var (path, bytes) in _files)
            {
                try
                {
                    if (RestoreFile(path, bytes))
                        restored.Add(path);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    // Keep going: one locked file shouldn't leave the others changed.
                    Debug.LogError($"[EasyBuilder] Couldn't put {path} back as it was before the build: {e.Message}");
                }
            }

            if (restored.Count > 0)
                AssetDatabase.Refresh();

            return restored;
        }

        // True when the file on disk had to be changed.
        private static bool RestoreFile(string path, byte[] bytes)
        {
            var exists = File.Exists(path);

            if (bytes == null)
            {
                if (!exists)
                    return false;

                // A file written without a refresh was never imported, so there's no asset to delete.
                if (IsAssetPath(path) && AssetDatabase.DeleteAsset(path))
                    return true;

                File.Delete(path);

                if (IsAssetPath(path) && File.Exists(path + ".meta"))
                    File.Delete(path + ".meta");

                return true;
            }

            if (exists && File.ReadAllBytes(path).SequenceEqual(bytes))
                return false;

            var directory = Path.GetDirectoryName(path);

            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            File.WriteAllBytes(path, bytes);

            if (IsAssetPath(path))
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);

            return true;
        }

        private static bool IsAssetPath(string path) => path.StartsWith("Assets/") || path.StartsWith("Packages/");
    }

    /// <summary>Hands each asset Unity is about to save to the tracker that is recording saves, if there is one.</summary>
    internal sealed class SavedAssetRecorder : AssetModificationProcessor
    {
        internal static ProjectChangeTracker Tracker;

        private static string[] OnWillSaveAssets(string[] paths)
        {
            var tracker = Tracker;

            if (tracker != null)
                foreach (var path in paths)
                    tracker.TrackSavedAsset(path);

            return paths;
        }
    }
}
