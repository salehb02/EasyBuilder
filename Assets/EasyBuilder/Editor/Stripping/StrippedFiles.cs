using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace EasyBuilder
{
    /// <summary>
    /// Moves assets out of the project for one build and back afterwards. They wait in Library/EasyBuilder/StrippedFiles
    /// with their .meta files, so they come back with the same GUID and references to them work again. A journal next
    /// to them lists what is out; if the editor stops during a build, the next start moves them back.
    /// </summary>
    internal static class StrippedFiles
    {
        private const string StoreFolder = "Library/EasyBuilder/StrippedFiles";
        private static readonly string JournalPath = StoreFolder + "/journal.json";

        [Serializable]
        private sealed class Journal
        {
            public List<Entry> entries = new();
        }

        [Serializable]
        private sealed class Entry
        {
            public string original;
            public string stored;
        }

        private static bool _needsRefresh;

        /// <summary>How many assets are out of the project right now.</summary>
        public static int Count => Load().entries.Count;

        /// <summary>Moves an asset (a file, not a folder) and its .meta out of the project. Call <see cref="Refresh"/> after a batch of moves.</summary>
        public static void MoveOut(string assetPath)
        {
            assetPath = Normalize(assetPath);

            if (!assetPath.StartsWith("Assets/"))
                throw new ArgumentException($"Only files under Assets/ can be moved out of the build: {assetPath}");

            if (!File.Exists(assetPath))
                throw new FileNotFoundException($"Can't move {assetPath} out of the build: it doesn't exist.", assetPath);

            var journal = Load();

            if (journal.entries.Any(entry => entry.original == assetPath))
                return;

            // A folder of its own, so it never meets a file an earlier build left in the store.
            var stored = $"{StoreFolder}/{Guid.NewGuid():N}/{assetPath}";
            Directory.CreateDirectory(Path.GetDirectoryName(stored)!);
            File.Move(assetPath, stored);

            if (File.Exists(assetPath + ".meta"))
                File.Move(assetPath + ".meta", stored + ".meta");

            // Saved after each move, so a crash leaves no file unlisted.
            journal.entries.Add(new Entry { original = assetPath, stored = stored });
            Save(journal);
            _needsRefresh = true;
        }

        /// <summary>Lets Unity see the moves, once for all of them.</summary>
        public static void Refresh()
        {
            if (!_needsRefresh)
                return;

            _needsRefresh = false;
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
        }

        /// <summary>
        /// Moves every asset back. One whose place is taken again is left in the store and reported. Returns the
        /// assets moved back.
        /// </summary>
        public static List<string> MoveAllBack()
        {
            var journal = Load();
            var movedBack = new List<string>();

            if (journal.entries.Count == 0)
                return movedBack;

            var kept = new List<Entry>();

            foreach (var entry in journal.entries)
            {
                try
                {
                    if (File.Exists(entry.original))
                    {
                        Debug.LogError($"[EasyBuilder] Can't move {entry.original} back after the build: a file is there again. " +
                                       $"The stripped one is in {entry.stored}.");
                        kept.Add(entry);
                        continue;
                    }

                    if (!File.Exists(entry.stored))
                    {
                        Debug.LogError($"[EasyBuilder] {entry.original} was moved out of the build, but {entry.stored} is gone.");
                        continue;
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(entry.original)!);
                    File.Move(entry.stored, entry.original);

                    if (File.Exists(entry.stored + ".meta"))
                        File.Move(entry.stored + ".meta", entry.original + ".meta");

                    DeleteEmptyFolders(Path.GetDirectoryName(entry.stored));
                    movedBack.Add(entry.original);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    Debug.LogError($"[EasyBuilder] Couldn't move {entry.original} back after the build: {e.Message}. It is in {entry.stored}.");
                    kept.Add(entry);
                }
            }

            journal.entries = kept;
            Save(journal);

            if (movedBack.Count > 0)
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

            _needsRefresh = false;
            return movedBack;
        }

        // A build that never finished (the editor crashed or was closed) left files out of the project.
        [InitializeOnLoadMethod]
        private static void MoveBackAfterRestart()
        {
            if (!File.Exists(JournalPath))
                return;

            EditorApplication.delayCall += () =>
            {
                if (BuildRunner.ActiveProfile != null || BuildPipeline.isBuildingPlayer || Count == 0)
                    return;

                var movedBack = MoveAllBack();

                if (movedBack.Count > 0)
                    Debug.LogWarning($"[EasyBuilder] A build that didn't finish had moved {movedBack.Count} file(s) out of the project. " +
                                     $"They are back: {string.Join(", ", movedBack)}");
            };
        }

        private static Journal Load()
        {
            if (!File.Exists(JournalPath))
                return new Journal();

            try
            {
                return JsonUtility.FromJson<Journal>(File.ReadAllText(JournalPath)) ?? new Journal();
            }
            catch (Exception e)
            {
                Debug.LogError($"[EasyBuilder] Couldn't read {JournalPath}: {e.Message}");
                return new Journal();
            }
        }

        private static void Save(Journal journal)
        {
            if (journal.entries.Count == 0)
            {
                if (File.Exists(JournalPath))
                    File.Delete(JournalPath);

                return;
            }

            Directory.CreateDirectory(StoreFolder);
            File.WriteAllText(JournalPath, JsonUtility.ToJson(journal, true));
        }

        private static string Normalize(string path) => path.Replace('\\', '/');

        // Up to the store folder, which stays.
        private static void DeleteEmptyFolders(string folder)
        {
            var store = Path.GetFullPath(StoreFolder);

            while (!string.IsNullOrEmpty(folder))
            {
                var full = Path.GetFullPath(folder);

                if (!full.StartsWith(store, StringComparison.OrdinalIgnoreCase) || full.Length <= store.Length ||
                    !Directory.Exists(full) || Directory.EnumerateFileSystemEntries(full).Any())
                    return;

                Directory.Delete(full);
                folder = Path.GetDirectoryName(full);
            }
        }
    }
}
