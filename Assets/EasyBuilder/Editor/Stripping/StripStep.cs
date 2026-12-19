using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace EasyBuilder
{
    /// <summary>
    /// One thing a <see cref="StripProfileSO"/> leaves out of a build. Subclass it, in any editor assembly, to add
    /// your own kind: it shows up in the strip profile's Add Step menu. Mark the subclass [Serializable] and keep a
    /// parameterless constructor; its [SerializeField] fields are drawn in the inspector.
    ///
    /// During an Easy Builder build: <see cref="Apply"/> runs after the build profile is applied, <see cref="EditAndroidProject"/>
    /// when Unity has written the Gradle project, <see cref="AddChecks"/> after a successful build, and
    /// <see cref="Revert"/> at the end however the build went.
    /// </summary>
    [Serializable]
    public abstract class StripStep
    {
        [SerializeField, HideInInspector] private bool enabled = true;

        /// <summary>A step that is turned off does nothing, in builds and in checks.</summary>
        public bool Enabled
        {
            get => enabled;
            set => enabled = value;
        }

        /// <summary>The step's name in the inspector and the Add Step menu.</summary>
        public virtual string Title
        {
            get
            {
                var name = ObjectNames.NicifyVariableName(GetType().Name);
                return name.EndsWith(" Step") ? name.Substring(0, name.Length - 5) : name;
            }
        }

        /// <summary>One or two sentences shown under the step's title.</summary>
        public virtual string Help => null;

        /// <summary>Scripting defines this step adds to the build (the player's scripts only).</summary>
        public virtual IEnumerable<string> GetScriptingDefines() => Array.Empty<string>();

        /// <summary>Adds a message for each problem that would make the build fail or come out wrong.</summary>
        public virtual void Validate(BuildTarget target, List<string> errors) { }

        /// <summary>
        /// Says what the step would do if the project were built now, without changing anything. May be slow (it can
        /// read the project and the last build's files): it runs when the user asks for a preview.
        /// </summary>
        public virtual void Preview(StripPreview preview) { }

        /// <summary>Changes the project for the build. Undo what you change in <see cref="Revert"/>, or use the context's helpers.</summary>
        public virtual void Apply(StripBuildContext context) { }

        /// <summary>Undoes <see cref="Apply"/>. Runs after every build that applied the step, also a failed one.</summary>
        public virtual void Revert(StripBuildContext context) { }

        /// <summary>
        /// Android only: edits the Gradle project Unity generated for the build. Throw a BuildFailedException when
        /// something that should go can't be taken out.
        /// </summary>
        public virtual void EditAndroidProject(AndroidGradleProject project) { }

        /// <summary>
        /// Adds what the finished build must not contain. Easy Builder checks the build file after the build, and the
        /// strip profile's Verify Build File does the same for any build.
        /// </summary>
        public virtual void AddChecks(StripCheckList checks) { }
    }

    public enum StripSeverity
    {
        Info,
        Passed,
        Warning,
        Error,
    }

    /// <summary>One line of a preview or a check.</summary>
    public readonly struct StripFinding
    {
        public readonly StripSeverity Severity;
        public readonly string Message;

        public StripFinding(StripSeverity severity, string message)
        {
            Severity = severity;
            Message = message;
        }

        public override string ToString() => Severity switch
        {
            StripSeverity.Passed => "✓ " + Message,
            StripSeverity.Warning => "⚠ " + Message,
            StripSeverity.Error => "✗ " + Message,
            _ => "• " + Message,
        };
    }

    /// <summary>What a step reports when previewed.</summary>
    public sealed class StripPreview
    {
        private readonly List<StripFinding> _findings = new();

        public StripPreview(BuildTarget target, IReadOnlyCollection<string> defines)
        {
            Target = target;
            Defines = defines;
        }

        /// <summary>The build target the preview is for (the active one).</summary>
        public BuildTarget Target { get; }

        /// <summary>The scripting defines the build would get from the strip profiles being previewed.</summary>
        public IReadOnlyCollection<string> Defines { get; }

        public IReadOnlyList<StripFinding> Findings => _findings;

        /// <summary>The step being previewed, put in front of each message.</summary>
        internal string Prefix { get; set; }

        private Dictionary<string, List<string>> _scenesUsing;

        /// <summary>The Build Settings scenes that use the asset, directly or through other assets.</summary>
        public IReadOnlyList<string> BuildScenesUsing(string assetPath)
        {
            if (_scenesUsing == null)
            {
                _scenesUsing = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

                foreach (var scene in BuildRunner.GetBuildSettingsScenes())
                {
                    foreach (var dependency in AssetDatabase.GetDependencies(scene, true))
                    {
                        if (!_scenesUsing.TryGetValue(dependency, out var scenes))
                            _scenesUsing[dependency] = scenes = new List<string>();

                        scenes.Add(System.IO.Path.GetFileNameWithoutExtension(scene));
                    }
                }
            }

            return _scenesUsing.TryGetValue(assetPath, out var found) ? found : (IReadOnlyList<string>)Array.Empty<string>();
        }

        public void Info(string message) => Add(StripSeverity.Info, message);
        public void Passed(string message) => Add(StripSeverity.Passed, message);
        public void Warning(string message) => Add(StripSeverity.Warning, message);
        public void Error(string message) => Add(StripSeverity.Error, message);

        public void Add(StripSeverity severity, string message) =>
            _findings.Add(new StripFinding(severity, string.IsNullOrEmpty(Prefix) ? message : $"{Prefix}: {message}"));
    }

    /// <summary>What a step can use while it is applied to a build.</summary>
    public sealed class StripBuildContext
    {
        private readonly ProjectChangeTracker _tracker;
        private readonly HashSet<string> _excludedPlugins;

        internal StripBuildContext(BaseBuildProfileSO profile, BuildTarget target, ProjectChangeTracker tracker, HashSet<string> excludedPlugins)
        {
            Profile = profile;
            Target = target;
            _tracker = tracker;
            _excludedPlugins = excludedPlugins;
        }

        /// <summary>The build profile being built.</summary>
        public BaseBuildProfileSO Profile { get; }

        public BuildTarget Target { get; }

        /// <summary>Records an asset before you change it; it is put back after the build, in memory and on disk.</summary>
        public void TrackAsset(UnityEngine.Object asset) => _tracker.TrackAsset(asset);

        /// <summary>Records a file's bytes before you change it; they are written back after the build.</summary>
        public void TrackFile(string path) => _tracker.TrackFile(path);

        /// <summary>
        /// Leaves a plugin (any file or folder with plugin import settings) out of this build. The plugin isn't
        /// touched: Unity is told not to include it.
        /// </summary>
        public void ExcludePlugin(string assetPath) => _excludedPlugins.Add(assetPath);

        /// <summary>
        /// Moves an asset and its .meta file out of the project for this build; they are moved back afterwards, with the
        /// same GUID, so references to it work again. Also after a crash: the next editor start moves them back.
        /// </summary>
        public void MoveOutOfProject(string assetPath) => StrippedFiles.MoveOut(assetPath);
    }
}
