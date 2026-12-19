using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace EasyBuilder
{
    /// <summary>
    /// Android: removes entries from the app's merged manifest, whichever manifest they come from (yours or a library's):
    /// permissions, activities, services, receivers, providers, meta-data, features.
    /// </summary>
    [Serializable]
    public sealed class AndroidManifestStep : StripStep
    {
        public enum Element
        {
            Permission,
            MetaData,
            Activity,
            Service,
            Receiver,
            Provider,
            Feature,
        }

        [Serializable]
        public sealed class Entry
        {
            public Element element = Element.Permission;

            [Tooltip("The entry's android:name, e.g. com.google.android.gms.permission.AD_ID.")]
            public string name;
        }

        [SerializeField] private Entry[] entries = Array.Empty<Entry>();

        public override string Title => "Android Manifest Entries";

        public override string Help =>
            "Adds tools:node=\"remove\" entries to the app's manifest in the generated Gradle project, so Gradle leaves them out of the " +
            "merged manifest. The finished build's manifest is checked for them.";

        private IEnumerable<Entry> Valid => (entries ?? Array.Empty<Entry>()).Where(entry => entry != null && !string.IsNullOrWhiteSpace(entry.name));

        internal static string ElementName(Element element) => element switch
        {
            Element.Permission => "uses-permission",
            Element.MetaData => "meta-data",
            Element.Activity => "activity",
            Element.Service => "service",
            Element.Receiver => "receiver",
            Element.Provider => "provider",
            Element.Feature => "uses-feature",
            _ => throw new ArgumentOutOfRangeException(nameof(element), element, null),
        };

        public override void Validate(BuildTarget target, List<string> errors)
        {
            var list = entries ?? Array.Empty<Entry>();

            for (var i = 0; i < list.Length; i++)
                if (list[i] == null || string.IsNullOrWhiteSpace(list[i].name))
                    errors.Add($"Entry {i + 1} has no name.");
        }

        public override void Preview(StripPreview preview)
        {
            var valid = Valid.ToList();

            if (valid.Count == 0)
            {
                preview.Warning("No entries.");
                return;
            }

            if (preview.Target != BuildTarget.Android)
            {
                preview.Info($"Android only; the active target is {preview.Target}.");
                return;
            }

            var merged = AndroidGradleProject.FindLastMergedManifest(AndroidGradleProject.FindLastUnityLibrary());
            var text = merged != null ? System.IO.File.ReadAllText(merged) : null;

            foreach (var entry in valid)
            {
                var label = $"<{ElementName(entry.element)}> {entry.name.Trim()}";

                if (text == null)
                    preview.Passed($"Would remove {label}.");
                else if (text.Contains($"\"{entry.name.Trim()}\""))
                    preview.Passed($"Would remove {label}, which the last build's manifest has.");
                else
                    preview.Info($"{label} isn't in the last build's manifest.");
            }

            if (text == null)
                preview.Info("No merged manifest of an earlier Android build to compare with.");
        }

        public override void EditAndroidProject(AndroidGradleProject project)
        {
            if (!project.LauncherManifest.Exists)
                throw new BuildFailedException($"[EasyBuilder] Android Manifest Entries: {project.LauncherManifest.Path} not found.");

            foreach (var entry in Valid)
                project.LauncherManifest.AddRemoveEntry(ElementName(entry.element), entry.name.Trim());
        }

        public override void AddChecks(StripCheckList checks)
        {
            if (checks.Target != BuildTarget.Android)
                return;

            foreach (var entry in Valid)
                checks.NoManifestText(entry.name.Trim());
        }
    }
}
