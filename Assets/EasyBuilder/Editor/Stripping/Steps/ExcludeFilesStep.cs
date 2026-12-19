using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;
#if EASYBUILDER_ADDRESSABLES
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
#endif

namespace EasyBuilder
{
    /// <summary>
    /// Leaves files and folders out of the build, whatever they are: plugins (.aar, .jar, .so, .dll, .framework…) are
    /// excluded through their import settings; any other asset is moved out of the project for the build and back
    /// afterwards. Scripts can't be: use a define or an assembly definition with a Define Constraint.
    /// </summary>
    [Serializable]
    public sealed class ExcludeFilesStep : StripStep
    {
        private static readonly string[] ScriptExtensions = { ".cs", ".asmdef", ".asmref", ".rsp" };

        [Tooltip("Files or folders to leave out. A folder leaves out everything in it.")]
        [SerializeField] private Object[] files = Array.Empty<Object>();

#if EASYBUILDER_ADDRESSABLES
        [NonSerialized] private List<(string guid, AddressableAssetGroup group, string address, List<string> labels)> _removedEntries;
#endif

        public override string Title => "Exclude Files";

        public override string Help =>
            "Plugins are left out through their import settings and stay in place. Any other file is moved out of the project " +
            "for the build and back afterwards, so things that use it lose it in the build. Scripts stay: use a define.";

        internal enum Kind
        {
            Plugin,
            Moved,
            Script,
        }

        /// <summary>Every file the step leaves out, with how; a folder gives its contents.</summary>
        internal IEnumerable<(string path, Kind kind)> Resolve()
        {
            var seen = new HashSet<string>();

            foreach (var file in files ?? Array.Empty<Object>())
            {
                var path = file != null ? AssetDatabase.GetAssetPath(file) : null;

                if (string.IsNullOrEmpty(path))
                    continue;

                foreach (var item in Resolve(path))
                    if (seen.Add(item.path))
                        yield return item;
            }
        }

        private static IEnumerable<(string path, Kind kind)> Resolve(string path)
        {
            if (AssetImporter.GetAtPath(path) is PluginImporter)
            {
                yield return (path, Kind.Plugin); // Also a plugin folder, such as an .androidlib or a .framework.
                yield break;
            }

            if (!AssetDatabase.IsValidFolder(path))
            {
                yield return (path, KindOfFile(path));
                yield break;
            }

            var pluginFolders = new List<string>();

            foreach (var item in AssetDatabase.FindAssets(string.Empty, new[] { path })
                         .Select(AssetDatabase.GUIDToAssetPath)
                         .Distinct()
                         .OrderBy(item => item, StringComparer.Ordinal))
            {
                if (pluginFolders.Any(folder => item.StartsWith(folder + "/")))
                    continue; // Part of a plugin folder listed already.

                var isFolder = AssetDatabase.IsValidFolder(item);

                if (AssetImporter.GetAtPath(item) is PluginImporter)
                {
                    if (isFolder)
                        pluginFolders.Add(item);

                    yield return (item, Kind.Plugin);
                }
                else if (!isFolder)
                {
                    yield return (item, KindOfFile(item));
                }
            }
        }

        private static Kind KindOfFile(string path) =>
            ScriptExtensions.Contains(Path.GetExtension(path).ToLowerInvariant()) ? Kind.Script : Kind.Moved;

        public override void Validate(BuildTarget target, List<string> errors)
        {
            var entries = files ?? Array.Empty<Object>();

            for (var i = 0; i < entries.Length; i++)
            {
                if (entries[i] == null)
                {
                    errors.Add($"Entry {i + 1} is empty, or its asset was deleted.");
                    continue;
                }

                var path = AssetDatabase.GetAssetPath(entries[i]);

                if (string.IsNullOrEmpty(path) || !path.StartsWith("Assets/"))
                    errors.Add($"'{entries[i].name}' isn't a file or folder under Assets/.");
                else if (!AssetDatabase.IsValidFolder(path) && KindOfFile(path) == Kind.Script)
                    errors.Add($"{path} is a script: scripts can't be left out file by file. Put it behind a define (#if) or in an assembly definition with a Define Constraint.");
            }
        }

        public override void Preview(StripPreview preview)
        {
            var items = Resolve().ToList();

            if (items.Count == 0)
            {
                preview.Warning("No files.");
                return;
            }

            foreach (var (path, kind) in items.Where(item => item.kind == Kind.Plugin))
            {
                var packages = PluginChecks.JavaPackagesOf(path);
                preview.Passed($"{path}: plugin, left out of the build (the file stays)." +
                               (packages.Count > 0 ? $" Its code ({string.Join(", ", packages)}) is checked after the build." : string.Empty));
            }

            foreach (var (path, _) in items.Where(item => item.kind == Kind.Moved))
            {
                var where = WhereInBuild(path, preview);
                preview.Add(where.severity, $"{path}: {where.text}");
            }

            var scripts = items.Where(item => item.kind == Kind.Script).Select(item => item.path).ToList();

            if (scripts.Count > 0)
                preview.Warning($"{scripts.Count} script(s) stay, they can't be left out file by file (use a define): " + string.Join(", ", scripts.Take(5)) +
                                (scripts.Count > 5 ? ", …" : string.Empty));
        }

        private static (StripSeverity severity, string text) WhereInBuild(string path, StripPreview preview)
        {
            if (path.StartsWith("Assets/StreamingAssets/"))
                return (StripSeverity.Passed, "in StreamingAssets, copied into every build; moved out for the build.");

            if (path.Contains("/Resources/"))
                return (StripSeverity.Passed, "in a Resources folder, in every build; moved out for the build.");

#if EASYBUILDER_ADDRESSABLES
            var entry = AddressableAssetSettingsDefaultObject.Settings?.FindAssetEntry(AssetDatabase.AssetPathToGUID(path));

            if (entry != null)
                return (StripSeverity.Passed, $"Addressable in group '{entry.parentGroup.Name}'; taken out of the group and moved out for the build.");
#endif

            var scenes = preview.BuildScenesUsing(path);

            if (scenes.Count > 0)
                return (StripSeverity.Warning, $"used by {string.Join(", ", scenes.Take(3))}{(scenes.Count > 3 ? ", …" : "")}; " +
                                               "moved out for the build, so those references are missing in it.");

            return (StripSeverity.Info, "nothing in the build's scenes uses it, so it isn't in the build anyway (moved out all the same).");
        }

        public override void Apply(StripBuildContext context)
        {
            var items = Resolve().ToList();

            foreach (var (path, _) in items.Where(item => item.kind == Kind.Plugin))
                context.ExcludePlugin(path);

            var moved = items.Where(item => item.kind == Kind.Moved).Select(item => item.path).ToList();

#if EASYBUILDER_ADDRESSABLES
            RemoveAddressableEntries(moved);
#endif

            foreach (var path in moved)
                context.MoveOutOfProject(path);

            var scripts = items.Count(item => item.kind == Kind.Script);

            if (scripts > 0)
                Debug.LogWarning($"[EasyBuilder] Exclude Files: {scripts} script(s) stay in the build. Put them behind a define instead.");
        }

        public override void Revert(StripBuildContext context)
        {
#if EASYBUILDER_ADDRESSABLES
            RestoreAddressableEntries();
#endif
        }

        public override void AddChecks(StripCheckList checks)
        {
            foreach (var (path, kind) in Resolve())
            {
                switch (kind)
                {
                    case Kind.Plugin:
                        PluginChecks.Add(checks, path);
                        break;

                    case Kind.Moved:
                        checks.NoPackedAsset(path);

                        if (path.StartsWith("Assets/StreamingAssets/"))
                        {
                            var relative = path.Substring("Assets/StreamingAssets/".Length);
                            checks.NoBuildFile(checks.Target == BuildTarget.iOS ? "**/Data/Raw/" + relative : "assets/" + relative);
                        }

                        break;
                }
            }
        }

#if EASYBUILDER_ADDRESSABLES
        // A moved-out asset would be a missing entry in the Addressables content build. The group's file is put back after
        // the build with every saved asset; adding the entries back through Addressables keeps its own data in step.
        private void RemoveAddressableEntries(IEnumerable<string> paths)
        {
            _removedEntries = new List<(string, AddressableAssetGroup, string, List<string>)>();
            var settings = AddressableAssetSettingsDefaultObject.Settings;

            if (settings == null)
                return;

            foreach (var path in paths)
            {
                var guid = AssetDatabase.AssetPathToGUID(path);
                var entry = settings.FindAssetEntry(guid);

                if (entry == null)
                    continue;

                _removedEntries.Add((guid, entry.parentGroup, entry.address, entry.labels.ToList()));
                settings.RemoveAssetEntry(guid, false);
            }
        }

        private void RestoreAddressableEntries()
        {
            var settings = AddressableAssetSettingsDefaultObject.Settings;

            if (settings == null || _removedEntries == null)
                return;

            foreach (var (guid, group, address, labels) in _removedEntries)
            {
                if (group == null)
                    continue;

                var entry = settings.CreateOrMoveEntry(guid, group, false, false);

                if (entry == null)
                    continue;

                entry.address = address;

                foreach (var label in labels)
                    entry.SetLabel(label, true, false, false);
            }

            _removedEntries = null;
        }
#endif
    }
}
