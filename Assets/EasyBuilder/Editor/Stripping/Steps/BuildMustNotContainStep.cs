using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace EasyBuilder
{
    /// <summary>
    /// What the finished build must not contain, checked after each build and by the strip profile's Verify Build…
    /// check. Use it to check what other steps can't check on their own, such as the code of a Gradle dependency.
    /// </summary>
    [Serializable]
    public sealed class BuildMustNotContainStep : StripStep
    {
        [Tooltip("Java/Kotlin packages, e.g. ir.metrix: no class of them (or their subpackages) in the app's code.")]
        [SerializeField] private string[] javaPackages = Array.Empty<string>();

        [Tooltip("Paths in the build, * within a folder and ** across folders, e.g. assets/Videos/** or lib/*/libtracker.so.")]
        [SerializeField] private string[] files = Array.Empty<string>();

        [Tooltip("Texts that must not be in the Android manifest: permissions, component or meta-data names, package names in <queries>…")]
        [SerializeField] private string[] manifestTexts = Array.Empty<string>();

        [Tooltip("Player assemblies (C# assembly definitions or managed DLLs), e.g. Vendor.Analytics.")]
        [SerializeField] private string[] assemblies = Array.Empty<string>();

        public override string Title => "Build Must Not Contain";

        public override string Help => "Only checks: it changes nothing. A build that contains any of these fails the strip check.";

        public override void Preview(StripPreview preview)
        {
            var checks = new StripCheckList(preview.Target);
            AddChecks(checks);

            if (checks.Checks.Count == 0)
                preview.Warning("Nothing to check.");

            foreach (var check in checks.Checks)
                preview.Info($"Checks: {check.Description}.");
        }

        public override void AddChecks(StripCheckList checks)
        {
            foreach (var package in Clean(javaPackages))
                checks.NoJavaPackage(package);

            foreach (var file in Clean(files))
                checks.NoBuildFile(file);

            foreach (var text in Clean(manifestTexts))
                checks.NoManifestText(text);

            foreach (var assembly in Clean(assemblies))
                checks.NoAssembly(assembly);
        }

        private static IEnumerable<string> Clean(IEnumerable<string> values) =>
            (values ?? Array.Empty<string>()).Select(value => value?.Trim()).Where(value => !string.IsNullOrEmpty(value));
    }
}
