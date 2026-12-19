using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using static EasyBuilder.EditorUI;

namespace EasyBuilder
{
    /// <summary>
    /// Inspector for strip profiles: the steps (add, turn off, reorder, remove), a preview of what they would do, and
    /// checks of the player scripts and of a finished build.
    /// </summary>
    [CustomEditor(typeof(StripProfileSO))]
    internal class StripProfileSOEditor : Editor
    {
        private const string LastBuildPathKey = "EasyBuilder.StripProfile.LastVerifiedBuild";

        private StripProfileSO Strip => (StripProfileSO)target;

        private Label _summary;
        private StatusPanel _status;
        private Label _usedBy;
        private VisualElement _steps;
        private Label _resultsTitle;
        private VisualElement _results;

        private void OnEnable() => Undo.undoRedoPerformed += OnUndoRedo;

        private void OnDisable() => Undo.undoRedoPerformed -= OnUndoRedo;

        public override VisualElement CreateInspectorGUI()
        {
            var root = new VisualElement();

            root.Add(CreateOverview());
            root.Add(CreateStepsSection());
            root.Add(CreateChecksSection());

            root.TrackSerializedObjectValue(serializedObject, _ => Refresh());
            root.Bind(serializedObject);

            RebuildSteps();
            Refresh();
            return root;
        }

        private VisualElement CreateOverview()
        {
            var section = CreateSection("Strip Profile",
                "Leaves things out of the builds of the build profiles it is assigned to (their Strip Profiles, in the Build section).");

            _summary = CreateHint(string.Empty);
            _summary.style.marginBottom = 6;
            section.Add(_summary);

            _status = new StatusPanel("Ready to build", "to fix before building");
            section.Add(_status);

            _usedBy = CreateHint(string.Empty);
            _usedBy.style.marginTop = 4;
            section.Add(_usedBy);

            return section;
        }

        private VisualElement CreateStepsSection()
        {
            var section = CreateSection("Steps", "Run in order. Turn one off to skip it without losing its settings.");

            _steps = new VisualElement();
            section.Add(_steps);

            var add = new Button(ShowAddMenu) { text = "Add Step…", tooltip = "Add a step. Your own StripStep subclasses are listed too." };
            add.style.marginTop = 4;
            section.Add(add);

            var fail = new PropertyField(serializedObject.FindProperty("failBuildWhenCheckFails"), "Fail Build When Check Fails");
            fail.style.marginTop = 8;
            section.Add(fail);

            return section;
        }

        private VisualElement CreateChecksSection()
        {
            var section = CreateSection("Check",
                "Preview what the steps would do now, compile the player scripts with the defines, or check a finished build. " +
                "Easy Builder also checks each build of a profile that uses this strip profile.");

            section.Add(CreateButtonRow(
                ("Preview", "What the steps would do if you built now (for the active build target). Changes nothing.", RunPreview),
                ("Check Player Scripts", "Compile the player scripts with these defines, without building. The editor never compiles code behind them.", RunScriptsCheck),
                ("Verify Build…", "Check an APK, AAB or build folder for what the steps leave out.", ShowVerifyMenu)));

            _resultsTitle = new Label();
            _resultsTitle.style.unityFontStyleAndWeight = FontStyle.Bold;
            _resultsTitle.style.marginTop = 6;
            _resultsTitle.style.whiteSpace = WhiteSpace.Normal;
            section.Add(_resultsTitle);

            _results = new ScrollView(ScrollViewMode.Vertical);
            _results.style.maxHeight = 320;
            section.Add(_results);

            SetVisible(_resultsTitle, false);
            return section;
        }

        private void RebuildSteps()
        {
            if (_steps == null)
                return;

            serializedObject.Update();
            _steps.Clear();

            var steps = serializedObject.FindProperty("steps");

            for (var i = 0; i < steps.arraySize; i++)
                _steps.Add(CreateStepCard(steps, i));

            if (steps.arraySize == 0)
                _steps.Add(CreateHint("No steps yet. Add one to start."));

            _steps.Bind(serializedObject);
        }

        private VisualElement CreateStepCard(SerializedProperty steps, int index)
        {
            var element = steps.GetArrayElementAtIndex(index);
            var step = element.managedReferenceValue as StripStep;

            var card = new VisualElement();
            card.style.marginBottom = 6;
            card.style.paddingTop = card.style.paddingBottom = 4;
            card.style.paddingLeft = card.style.paddingRight = 6;
            SetBorder(card, 1, BorderColor, 4);

            var header = new VisualElement();
            header.style.flexDirection = FlexDirection.Row;
            header.style.alignItems = Align.Center;
            card.Add(header);

            if (step != null)
            {
                var toggle = new Toggle { tooltip = "Turn the step on or off." };
                toggle.BindProperty(element.FindPropertyRelative("enabled"));
                toggle.style.marginRight = 4;
                header.Add(toggle);
            }

            var title = new Label(step != null ? $"{index + 1}. {step.Title}" : $"{index + 1}. Missing step class");
            title.style.unityFontStyleAndWeight = FontStyle.Bold;
            title.style.flexGrow = 1;

            if (step == null)
                title.style.color = ErrorColor;

            header.Add(title);
            header.Add(CreateSmallButton("▲", "Move up", () => MoveStep(index, index - 1), index > 0));
            header.Add(CreateSmallButton("▼", "Move down", () => MoveStep(index, index + 1), index < steps.arraySize - 1));
            header.Add(CreateSmallButton("✕", "Remove the step", () => RemoveStep(index), true));

            if (step == null)
            {
                card.Add(CreateHint("Its class was renamed or deleted. Remove the step, or bring the class back."));
                return card;
            }

            if (!string.IsNullOrEmpty(step.Help))
            {
                var help = CreateHint(step.Help);
                help.style.marginBottom = 2;
                card.Add(help);
            }

            var fields = new VisualElement();
            var child = element.Copy();
            var end = element.GetEndProperty();

            if (child.NextVisible(true))
            {
                do
                {
                    if (SerializedProperty.EqualContents(child, end))
                        break;

                    fields.Add(new PropertyField(child.Copy()));
                }
                while (child.NextVisible(false));
            }

            card.Add(fields);
            card.SetEnabled(true);
            fields.SetEnabled(step.Enabled);
            card.TrackPropertyValue(element.FindPropertyRelative("enabled"), property => fields.SetEnabled(property.boolValue));

            return card;
        }

        private static Button CreateSmallButton(string text, string tooltip, Action onClick, bool enabled)
        {
            var button = new Button(onClick) { text = text, tooltip = tooltip };
            button.style.width = 22;
            button.SetEnabled(enabled);
            return button;
        }

        private void ShowAddMenu()
        {
            var menu = new GenericMenu();

            var types = TypeCache.GetTypesDerivedFrom<StripStep>()
                .Where(type => !type.IsAbstract && !type.IsGenericType && type.GetConstructor(Type.EmptyTypes) != null)
                .Select(type => (type, step: (StripStep)Activator.CreateInstance(type)))
                .OrderBy(item => item.type.Assembly == typeof(StripStep).Assembly ? 0 : 1)
                .ThenBy(item => item.step.Title, StringComparer.Ordinal);

            foreach (var (type, step) in types)
            {
                var label = type.Assembly == typeof(StripStep).Assembly ? step.Title : $"Custom/{step.Title}";
                menu.AddItem(new GUIContent(label), false, () => AddStep(type));
            }

            menu.ShowAsContext();
        }

        private void AddStep(Type type)
        {
            serializedObject.Update();
            var steps = serializedObject.FindProperty("steps");
            steps.arraySize++;
            steps.GetArrayElementAtIndex(steps.arraySize - 1).managedReferenceValue = Activator.CreateInstance(type);
            serializedObject.ApplyModifiedProperties();
            RebuildSteps();
        }

        private void RemoveStep(int index)
        {
            serializedObject.Update();
            var steps = serializedObject.FindProperty("steps");
            var size = steps.arraySize;
            steps.DeleteArrayElementAtIndex(index);

            if (steps.arraySize == size)
                steps.DeleteArrayElementAtIndex(index);

            serializedObject.ApplyModifiedProperties();
            RebuildSteps();
        }

        private void MoveStep(int from, int to)
        {
            serializedObject.Update();
            serializedObject.FindProperty("steps").MoveArrayElement(from, to);
            serializedObject.ApplyModifiedProperties();
            RebuildSteps();
        }

        private void OnUndoRedo()
        {
            RebuildSteps();
            Refresh();
        }

        private void Refresh()
        {
            if (_summary == null || target == null)
                return;

            var buildTarget = BuildRunner.ActiveTarget;
            _summary.text = Strip.Describe();

            var problems = new List<string>();
            Strip.Validate(buildTarget, problems);
            _status.SetProblems(problems);

            var users = AssetDatabase.FindAssets("t:BaseBuildProfileSO")
                .Select(guid => AssetDatabase.LoadAssetAtPath<BaseBuildProfileSO>(AssetDatabase.GUIDToAssetPath(guid)))
                .Where(profile => profile != null && profile.StripProfiles.Contains(Strip))
                .Select(profile => profile.name)
                .ToList();

            _usedBy.text = users.Count == 0
                ? "Not assigned to any build profile yet."
                : "Used by: " + string.Join(", ", users);
        }

        private void RunPreview()
        {
            var buildTarget = BuildRunner.ActiveTarget;
            var preview = StripProfileSO.Preview(new[] { Strip }, buildTarget);
            ShowResults($"Preview for {buildTarget}", preview.Findings);
        }

        private void RunScriptsCheck()
        {
            var buildTarget = BuildRunner.ActiveTarget;
            var errors = new List<string>();
            var passed = PlayerScriptsCheck.Check(Strip, buildTarget, errors);

            ShowResults($"Player scripts for {buildTarget}", passed
                ? new[] { new StripFinding(StripSeverity.Passed, "The player scripts compile with these defines.") }
                : errors.Select(error => new StripFinding(StripSeverity.Error, error)).ToList());
        }

        private void ShowVerifyMenu()
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("Build File (APK or AAB)…"), false, () => Verify(false));
            menu.AddItem(new GUIContent("Build Folder (split APKs, exported or Xcode project)…"), false, () => Verify(true));
            menu.ShowAsContext();
        }

        private void Verify(bool folder)
        {
            var last = EditorPrefs.GetString(LastBuildPathKey, string.Empty);
            var directory = string.IsNullOrEmpty(last) ? string.Empty : Path.GetDirectoryName(last);

            var path = folder
                ? EditorUtility.OpenFolderPanel("Verify Build Folder", directory, string.Empty)
                : EditorUtility.OpenFilePanelWithFilters("Verify Build File", directory, new[] { "Android builds", "apk,aab", "All files", "*" });

            if (string.IsNullOrEmpty(path))
                return;

            EditorPrefs.SetString(LastBuildPathKey, path);

            var findings = StripVerifier.Verify(new[] { Strip }, BuildRunner.ActiveTarget, path, null);
            StripVerifier.Log($"strip profile '{Strip.name}'", path, findings);
            ShowResults($"{Path.GetFileName(path)}: {StripVerifier.Summarize(findings)}", findings.OrderByDescending(finding => finding.Severity).ToList());
        }

        private void ShowResults(string title, IReadOnlyList<StripFinding> findings)
        {
            _resultsTitle.text = title;
            SetVisible(_resultsTitle, true);
            _results.Clear();

            if (findings.Count == 0)
                _results.Add(CreateHint("Nothing to report."));

            foreach (var finding in findings)
            {
                var line = new Label(finding.ToString());
                line.style.whiteSpace = WhiteSpace.Normal;
                line.style.marginTop = 1;
                line.style.fontSize = 11;

                switch (finding.Severity)
                {
                    case StripSeverity.Passed:
                        line.style.color = OkColor;
                        break;
                    case StripSeverity.Warning:
                        line.style.color = WarningColor;
                        break;
                    case StripSeverity.Error:
                        line.style.color = ErrorColor;
                        break;
                }

                _results.Add(line);
            }
        }
    }
}
