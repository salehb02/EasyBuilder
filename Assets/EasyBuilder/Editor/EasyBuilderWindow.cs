using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.Compilation;
using UnityEditor.SceneManagement;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using static EasyBuilder.EditorUI;

namespace EasyBuilder
{
    public class EasyBuilderWindow : EditorWindow
    {
        private const int MaxDialogLength = 1500;
        private const long ValidationIntervalMs = 2000;

        private SerializedObject _settings;

        private Label _targetLabel;
        private VisualElement _versionPopupHolder;
        private PopupField<VersionProfileSO> _versionPopup;
        private string _versionKeys;
        private Button _selectVersionButton;
        private HelpBox _noVersionInfo;
        private VersionProfileFields _versionFields;
        private VisualElement _versionSettings;
        private ChangelogAIField _changelogAIField;
        private CollapsibleSection _signingSection;
        private CollapsibleSection _outputSection;
        private Label _noKeystoreInfo;
        private Label _keystoreSummary;
        private Button _editKeystoreButton;
        private KeystorePasswordFields _passwords;
        private VisualElement _resolveDependenciesField;
        private ProfileList _profileList;
        private StatusPanel _statusPanel;
        private Button _buildButton;
        private Button _openOutputButton;
        private bool _buildQueued;

        private static string _packageVersion;

        [Serializable]
        private sealed class PackageManifest
        {
#pragma warning disable CS0649 // Set by JsonUtility.
            public string version;
#pragma warning restore CS0649
        }

        [MenuItem("Tools/DevDude/Easy Builder")]
        public static void OpenBuilder()
        {
            var window = GetWindow<EasyBuilderWindow>();
            window.titleContent = CreateTitle();
            window.minSize = new Vector2(380, 420);
        }

        private static GUIContent CreateTitle()
        {
            _packageVersion ??= ReadPackageVersion();
            return new GUIContent(string.IsNullOrEmpty(_packageVersion) ? "Easy Builder" : $"Easy Builder (v{_packageVersion})");
        }

        // The version is written in package.json only.
        private static string ReadPackageVersion()
        {
            // Installed with the Package Manager.
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(EasyBuilderWindow).Assembly);

            if (package != null)
                return package.version;

            // Imported into Assets: package.json is next to the Editor folder.
            try
            {
                var asmdef = CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName("EasyBuilder.Editor");
                var manifest = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(asmdef)), "package.json");
                return File.Exists(manifest) ? JsonUtility.FromJson<PackageManifest>(File.ReadAllText(manifest))?.version ?? string.Empty : string.Empty;
            }
            catch (Exception e) when (e is IOException || e is ArgumentException || e is UnauthorizedAccessException)
            {
                return string.Empty;
            }
        }

        /// <summary>Opens the window, or focuses it if it's already open.</summary>
        internal static void Open() => OpenBuilder();

        // Version and build number can be changed in Player Settings while the window is open.
        private void OnFocus() => RefreshFromProject();

        private void OnEnable() => Undo.undoRedoPerformed += OnUndoRedo;

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= OnUndoRedo;
        }

        private void OnUndoRedo()
        {
            _settings?.Update();
            EasyBuilderSettings.instance.SaveSettings();
            RefreshFromProject();
        }

        internal static void RefreshOpenWindows()
        {
            foreach (var window in Resources.FindObjectsOfTypeAll<EasyBuilderWindow>())
                window.RefreshFromProject();
        }

        public void CreateGUI()
        {
            titleContent = CreateTitle();
            minSize = new Vector2(380, 420);

            var settings = EasyBuilderSettings.instance;
            settings.ImportLegacySelection();

            // ScriptableSingleton instances are created read-only; this window edits it through bindings.
            settings.hideFlags &= ~HideFlags.NotEditable;
            _settings = new SerializedObject(settings);

            var root = rootVisualElement;
            root.style.flexDirection = FlexDirection.Column;

            // The view data key keeps the scroll position across recompiles.
            var content = new ScrollView(ScrollViewMode.Vertical) { viewDataKey = "EasyBuilderWindowScroll" };
            content.style.flexGrow = 1;
            content.style.flexShrink = 1;
            content.contentContainer.style.paddingLeft = 6;
            content.contentContainer.style.paddingRight = 6;
            content.contentContainer.style.paddingBottom = 6;
            root.Add(content);

            content.Add(CreateHeader());
            content.Add(CreateVersionSection());
            content.Add(CreateProfilesSection());
            content.Add(CreateSigningSection());
            content.Add(CreateOutputSection());

            root.Add(CreateFooter());

            // Bound part by part: the version fields are bound to the selected version asset instead.
            _versionSettings.Bind(_settings);
            _signingSection.Bind(_settings);
            _outputSection.Bind(_settings);
            root.TrackSerializedObjectValue(_settings, _ =>
            {
                EasyBuilderSettings.instance.SaveSettings();
                RefreshFromProject();
            });

            // Catch changes the window isn't told about, such as a keystore file appearing or scenes being enabled.
            root.schedule.Execute(() =>
            {
                _profileList.Refresh();
                RefreshValidation();
            }).Every(ValidationIntervalMs);

            RefreshFromProject();
        }

        private VisualElement CreateHeader()
        {
            var header = new VisualElement();
            header.style.flexDirection = FlexDirection.Row;
            header.style.alignItems = Align.Center;
            header.style.marginTop = 6;
            header.style.paddingLeft = 3;

            _targetLabel = new Label();
            _targetLabel.style.flexGrow = 1;
            _targetLabel.style.flexShrink = 1;
            _targetLabel.style.fontSize = 13;
            _targetLabel.style.whiteSpace = WhiteSpace.Normal;
            header.Add(_targetLabel);

            header.Add(new Button(BuildPlayerWindow.ShowBuildPlayerWindow)
            {
                text = "Switch Platform…",
                tooltip = "Open the Build Settings window to change the active platform.",
            });

            return header;
        }

        private VisualElement CreateVersionSection()
        {
            var section = CreateSection("Version", "The release to build: one asset per version, with its build number and notes.");

            // Pick a version, or make the next one.
            var pickRow = new VisualElement();
            pickRow.style.flexDirection = FlexDirection.Row;
            _versionPopupHolder = new VisualElement();
            _versionPopupHolder.style.flexGrow = 1;
            _versionPopupHolder.style.flexShrink = 1;
            pickRow.Add(_versionPopupHolder);

            _selectVersionButton = new Button(() => SelectAsset(EasyBuilderSettings.instance.VersionProfile))
            {
                text = "Select",
                tooltip = "Show the version asset in the Project window.",
            };
            pickRow.Add(_selectVersionButton);

            Button newVersionButton = null;
            newVersionButton = new Button(() => ShowNewVersionMenu(newVersionButton))
            {
                text = "New Version ▾",
                tooltip = "Create the next version: patch, minor or major, with the next build number and empty notes.",
            };
            newVersionButton.style.unityFontStyleAndWeight = FontStyle.Bold;
            pickRow.Add(newVersionButton);
            section.Add(pickRow);

            _noVersionInfo = new HelpBox(string.Empty, HelpBoxMessageType.Info);
            section.Add(_noVersionInfo);

            // The selected version's fields, edited in place.
            _versionFields = new VersionProfileFields();
            _versionFields.style.marginTop = 4;
            _versionFields.Changed += () =>
            {
                RefreshVersion();
                RefreshValidation();
            };
            section.Add(_versionFields);

            // Window settings, the same for every version. Bound to the window's settings, not the version.
            _versionSettings = new VisualElement();

            var options = new Foldout { text = "Options", value = false, viewDataKey = "EasyBuilderChangelogOptions" };
            _versionSettings.Add(options);

            _changelogAIField = new ChangelogAIField();
            _changelogAIField.Changed += () => _versionFields.RefreshAI();
            options.Add(_changelogAIField);

            options.Add(new PropertyField(_settings.FindProperty(EasyBuilderSettings.ChangelogDetailProperty), "Detail Level")
            {
                tooltip = "Which changes the notes list, both when generating and when writing the changelog file. " +
                          "Brief: features, fixes and untagged notes. Normal: also performance and other changes, with scopes. " +
                          "Detailed: everything, including docs, maintenance and indented detail lines. Breaking changes are always listed.",
            });

            options.Add(new PropertyField(_settings.FindProperty(EasyBuilderSettings.ChangelogLanguageProperty), "Language")
            {
                tooltip = "English or Persian (fa). Generate writes the notes and test cases in this language (types such as feat: and " +
                          "fix: stay in English), and the changelog file's headings use it.",
            });

            var testCasesToggle = new Toggle("Include Test Cases")
            {
                bindingPath = EasyBuilderSettings.IncludeTestCasesProperty,
                tooltip = "For the test team. Generate also writes test cases from the commits, refactors and other internal " +
                          "changes included, into the version's Test Cases. The changelog file lists them after the notes.",
            };
            // Next frame, once the binding has written the new value to the settings.
            testCasesToggle.RegisterValueChangedCallback(_ => _versionFields.schedule.Execute(_versionFields.RefreshAI));
            options.Add(testCasesToggle);

            var timeoutField = new IntegerField("AI Timeout (s)")
            {
                isDelayed = true,
                bindingPath = EasyBuilderSettings.ChangelogAITimeoutProperty,
                tooltip = $"Stop waiting for the AI after this many seconds ({ChangelogGenerator.MinTimeoutSeconds} to {ChangelogGenerator.MaxTimeoutSeconds}).",
            };
            timeoutField.RegisterValueChangedCallback(evt =>
            {
                var clamped = Mathf.Clamp(evt.newValue, ChangelogGenerator.MinTimeoutSeconds, ChangelogGenerator.MaxTimeoutSeconds);

                if (clamped != evt.newValue)
                    SetSetting(EasyBuilderSettings.ChangelogAITimeoutProperty, property => property.intValue = clamped);
            });
            options.Add(timeoutField);

            var historyField = new TextField("History File")
            {
                isDelayed = true,
                bindingPath = EasyBuilderSettings.ChangelogHistoryFileProperty,
                tooltip = "Optional, e.g. CHANGELOG.md (relative to the project folder). When every profile builds, " +
                          "this version's notes are added at the top. Rebuilding the same version and build number replaces its entry.",
            };
            historyField.RegisterValueChangedCallback(_ => RefreshValidation());
            options.Add(WithSideButtons(historyField, ("Browse…", "Choose or create the changelog history file.", BrowseChangelogHistoryFile)));

            section.Add(_versionSettings);
            return section;
        }

        // Shows the version list and the selected version's fields, and keeps Player Settings in step with it.
        private void RefreshVersion()
        {
            var settings = EasyBuilderSettings.instance;
            var all = VersionProfileSO.FindAll();
            var selected = settings.VersionProfile;

            // Nothing selected (a new machine: the selection is per user) or the asset was deleted: take the newest.
            if (selected == null && all.Count > 0)
            {
                selected = all[0];
                settings.SetVersionProfile(selected);
                _settings.Update();
            }

            // Rebuild the popup only when the list or a name changed, so an open popup isn't closed every time.
            var key = string.Join("|", all.Select(profile => AssetDatabase.GetAssetPath(profile) + ":" + profile.DisplayName));

            if (_versionPopup == null || key != _versionKeys)
            {
                _versionKeys = key;
                _versionPopupHolder.Clear();
                _versionPopup = null;

                if (all.Count > 0)
                {
                    _versionPopup = new PopupField<VersionProfileSO>("Release", all, all.Contains(selected) ? selected : all[0],
                        profile => profile.DisplayName, profile => profile.DisplayName)
                    {
                        tooltip = "The version to build. Newest first.",
                    };
                    _versionPopup.RegisterValueChangedCallback(evt =>
                    {
                        EasyBuilderSettings.instance.SetVersionProfile(evt.newValue);
                        _settings.Update();
                        RefreshVersion();
                        RefreshValidation();
                    });
                    _versionPopupHolder.Add(_versionPopup);
                }
            }
            else if (selected != null && all.Contains(selected))
            {
                _versionPopup.SetValueWithoutNotify(selected);
            }

            SetVisible(_versionPopupHolder, all.Count > 0);
            SetVisible(_selectVersionButton, selected != null);
            SetVisible(_noVersionInfo, selected == null);
            SetVisible(_versionFields, selected != null);
            _noVersionInfo.text = "No versions yet. Click New Version to start from Player Settings " +
                                  $"({PlayerSettings.bundleVersion}, build {PlayerSettings.Android.bundleVersionCode}).";

            _versionFields.SetProfile(selected);
            _changelogAIField.Refresh();
            _versionFields.RefreshAI();

            // The selected version is the source of truth; Apply does nothing when they already match.
            if (selected != null)
                selected.Apply();
        }

        private void ShowNewVersionMenu(Button button)
        {
            var current = EasyBuilderSettings.instance.VersionProfile;
            var baseVersion = current != null ? current.Version : PlayerSettings.bundleVersion;
            var menu = new GenericMenu();

            if (current == null)
            {
                menu.AddItem(new GUIContent($"From Player Settings  ({PlayerSettings.bundleVersion}, build {PlayerSettings.Android.bundleVersionCode})"),
                    false, () => CreateVersion(null));
                menu.AddSeparator(string.Empty);
            }

            foreach (var bump in new[] { VersionProfileSO.Bump.Patch, VersionProfileSO.Bump.Minor, VersionProfileSO.Bump.Major })
                menu.AddItem(new GUIContent($"{bump}  →  {VersionProfileSO.BumpVersion(baseVersion, bump)}"), false, () => CreateVersion(bump));

            menu.DropDown(button.worldBound);
        }

        private void CreateVersion(VersionProfileSO.Bump? bump)
        {
            var settings = EasyBuilderSettings.instance;

            // Notes written in the window before version profiles existed go into the first one.
            var notes = VersionProfileSO.FindAll().Count == 0 ? settings.TakeLegacyChangelog() : null;

            var profile = VersionProfileSO.CreateNext(settings.VersionProfile, bump, notes);
            settings.SetVersionProfile(profile);
            _settings.Update();

            EditorGUIUtility.PingObject(profile);
            Debug.Log($"[EasyBuilder] Created version {profile.DisplayName} at {AssetDatabase.GetAssetPath(profile)}.");
            RefreshFromProject();
        }

        private VisualElement CreateProfilesSection()
        {
            var section = CreateSection("Profiles", "Built top to bottom. Untick to skip one. Drag profile assets here to add them.");

            _profileList = new ProfileList();
            _profileList.Changed += () =>
            {
                _settings.Update();
                RefreshValidation();
            };
            section.Add(_profileList);

            Button addButton = null;
            addButton = new Button(() => ShowAddProfileMenu(addButton))
            {
                text = "Add Profile ▾",
                tooltip = "Add a profile asset from your project, or create a new one.",
            };
            var buttons = CreateButtonRow();
            buttons.Add(addButton);
            section.Add(buttons);

            return section;
        }

        // Every profile asset not in the list yet, then New Profile…: no empty slot to fill in afterwards.
        private void ShowAddProfileMenu(Button button)
        {
            var settings = EasyBuilderSettings.instance;
            var available = AssetDatabase.FindAssets("t:" + nameof(BaseBuildProfileSO))
                .Select(guid => AssetDatabase.LoadAssetAtPath<BaseBuildProfileSO>(AssetDatabase.GUIDToAssetPath(guid)))
                .Where(profile => profile != null && !settings.ContainsProfile(profile))
                .OrderBy(profile => profile.name)
                .ToList();

            var menu = new GenericMenu();

            foreach (var profile in available)
            {
                menu.AddItem(new GUIContent(profile.name.Replace('/', '∕')), false, () =>
                {
                    settings.AddProfile(profile);
                    _settings.Update();
                    _profileList.Refresh();
                    RefreshValidation();
                });
            }

            if (available.Count == 0)
                menu.AddDisabledItem(new GUIContent("Every profile asset is already in the list"));

            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent("New Profile…"), false, () =>
            {
                var profile = CreateAsset<BaseBuildProfileSO>("New Build Profile", settings.ProfileList.FirstOrDefault(entry => entry != null));

                if (profile == null)
                    return;

                settings.AddProfile(profile);
                _settings.Update();
                _profileList.Refresh();
                RefreshValidation();
            });
            menu.DropDown(button.worldBound);
        }

        private VisualElement CreateSigningSection()
        {
            _signingSection = new CollapsibleSection("Signing (Android)", "EasyBuilder.Window.SigningOpen");
            var body = _signingSection.Content;

            var keystoreRow = new VisualElement();
            keystoreRow.style.flexDirection = FlexDirection.Row;
            var keystoreField = new PropertyField(_settings.FindProperty(EasyBuilderSettings.KeystoreProperty), "Keystore Profile");
            keystoreField.style.flexGrow = 1;
            keystoreField.style.flexShrink = 1;
            keystoreRow.Add(keystoreField);

            _editKeystoreButton = new Button(() => SelectAsset(EasyBuilderSettings.instance.Keystore))
            {
                text = "Edit",
                tooltip = "Select the keystore profile to edit its file and alias in the Inspector.",
            };
            keystoreRow.Add(_editKeystoreButton);
            keystoreRow.Add(new Button(() =>
            {
                var settings = EasyBuilderSettings.instance;
                var keystore = CreateAsset<KeystoreProfileSO>("New Keystore Profile", settings.Keystore);

                if (keystore == null)
                    return;

                settings.SetKeystore(keystore);
                RefreshFromProject();
            })
            {
                text = "New…",
                tooltip = "Create a keystore profile asset and select it.",
            });
            body.Add(keystoreRow);

            _noKeystoreInfo = CreateHint("None selected: the keystore set in Player Settings is used as it is.");
            body.Add(_noKeystoreInfo);

            _keystoreSummary = CreateHint(string.Empty);
            body.Add(_keystoreSummary);

            _passwords = new KeystorePasswordFields();
            _passwords.Changed += RefreshValidation;
            body.Add(_passwords);

            return _signingSection;
        }

        private VisualElement CreateOutputSection()
        {
            _outputSection = new CollapsibleSection("Output", "EasyBuilder.Window.OutputOpen");
            var body = _outputSection.Content;

            var outputField = new TextField("Output Folder")
            {
                isDelayed = true,
                bindingPath = EasyBuilderSettings.OutputFolderProperty,
                tooltip = "Where builds are written. Leave empty to be asked when you build.",
            };
            outputField.textEdition.placeholder = "Ask when building";
            outputField.textEdition.hidePlaceholderOnFocus = true;
            outputField.RegisterValueChangedCallback(_ => RefreshValidation());

            var row = WithSideButtons(outputField, ("Browse…", "Choose the folder builds are written to.", BrowseOutputFolder));
            _openOutputButton = new Button(() =>
            {
                var folder = EasyBuilderSettings.instance.LastOutputFolder;

                if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
                    EditorUtility.RevealInFinder(folder);
            })
            {
                text = "Open",
            };
            row.Add(_openOutputButton);
            body.Add(row);

            body.Add(new PropertyField(_settings.FindProperty(EasyBuilderSettings.OpenOutputFolderProperty), "Open Folder When Done")
            {
                tooltip = "Show the build folder in the file browser when the batch finishes and at least one build succeeded.",
            });

            _resolveDependenciesField = new PropertyField(_settings.FindProperty(EasyBuilderSettings.ResolveDependenciesProperty),
                "Resolve Android Dependencies")
            {
                tooltip = "Force-resolve Android dependencies with the External Dependency Manager (EDM4U) before each Android build.",
            };
            body.Add(_resolveDependenciesField);

            return _outputSection;
        }

        private void BrowseChangelogHistoryFile()
        {
            var current = EasyBuilderSettings.instance.CreateRequest().ChangelogHistoryFile;
            var folder = string.IsNullOrWhiteSpace(current) ? ProjectPaths.ProjectFolder : Path.GetDirectoryName(ProjectPaths.Resolve(current));
            var path = EditorUtility.SaveFilePanel("Choose changelog history file", folder, "CHANGELOG", "md");

            if (!string.IsNullOrEmpty(path))
                SetSetting(EasyBuilderSettings.ChangelogHistoryFileProperty, property => property.stringValue = ProjectPaths.ToRelative(path));
        }

        private VisualElement CreateFooter()
        {
            var footer = new VisualElement();
            footer.style.paddingLeft = 6;
            footer.style.paddingRight = 6;
            footer.style.paddingTop = 6;
            footer.style.paddingBottom = 6;
            footer.style.borderTopWidth = 1;
            footer.style.borderTopColor = BorderColor;
            footer.style.flexShrink = 0;

            _statusPanel = new StatusPanel("Ready to build", "to fix before building");
            _statusPanel.style.marginBottom = 6;
            footer.Add(_statusPanel);

            _buildButton = new Button(QueueBuild);
            _buildButton.style.fontSize = 15;
            _buildButton.style.unityFontStyleAndWeight = FontStyle.Bold;
            _buildButton.style.height = 32;
            footer.Add(_buildButton);

            return footer;
        }

        private void RefreshFromProject()
        {
            if (_versionFields == null)
                return; // The GUI hasn't been built yet.

            // The selection may have been changed from a profile or keystore inspector.
            _settings.Update();

            var target = BuildRunner.ActiveTarget;
            var supported = BuildRunner.IsSupported(target);
            var keystore = EasyBuilderSettings.instance.Keystore;

            _targetLabel.text = supported ? $"Building for <b>{target}</b>" : $"<b>{target}</b> isn't supported. Switch to Android or iOS.";
            _targetLabel.style.color = supported ? new StyleColor(StyleKeyword.Null) : new StyleColor(WarningColor);

            SetVisible(_signingSection, target == BuildTarget.Android);
            SetVisible(_noKeystoreInfo, keystore == null);
            SetVisible(_keystoreSummary, keystore != null);
            _editKeystoreButton.SetEnabled(keystore != null);
            SetVisible(_resolveDependenciesField, AndroidDependencyResolver.IsAvailable);

            _passwords.SetKeystore(keystore);
            _profileList.Refresh();
            RefreshVersion();
            RefreshValidation();
        }

        // Shows what would stop a build right now, and only enables the button when nothing would.
        private void RefreshValidation()
        {
            if (_buildButton == null)
                return;

            var settings = EasyBuilderSettings.instance;
            var keystore = settings.Keystore;

            // The keystore asset may have been edited in the Inspector.
            var keystoreProblems = new List<string>();

            if (keystore != null)
            {
                var path = string.IsNullOrEmpty(keystore.Path) ? "no file set" : keystore.Path;
                var alias = string.IsNullOrEmpty(keystore.AliasName) ? "no alias set" : keystore.AliasName;
                _keystoreSummary.text = $"File: {path}  ·  Alias: {alias}";
                keystore.Validate(keystoreProblems);
            }

            // What a collapsed section is set to, and whether it needs a look.
            _signingSection.Summary = keystore == null ? "Player Settings keystore"
                : keystoreProblems.Count > 0 ? $"⚠ {keystore.name}: {keystoreProblems[0]}"
                : $"{keystore.name} ({keystore.AliasName})";
            _outputSection.Summary = string.IsNullOrEmpty(settings.LastOutputFolder) ? "Ask when building" : settings.LastOutputFolder;

            var request = settings.CreateRequest();
            request.OutputFolder = settings.LastOutputFolder;

            var errors = new List<string>();
            BuildRunner.ValidateBatch(request, errors, checkOutputFolder: !string.IsNullOrEmpty(request.OutputFolder));

            // Each profile's problems are listed under it in the list; here they are only counted, so none shows twice.
            var target = BuildRunner.ActiveTarget;
            var profilesWithProblems = request.Profiles.Where(profile => profile != null).GroupBy(profile => profile)
                .Count(group => group.Count() > 1 || BuildRunner.ValidateProfile(group.Key, target).Count > 0);

            if (profilesWithProblems > 0)
                errors.Add(profilesWithProblems == 1
                    ? "A profile in the list has problems, listed under it."
                    : $"{profilesWithProblems} profiles in the list have problems, listed under them.");

            _statusPanel.SetProblems(errors);

            var outputExists = !string.IsNullOrEmpty(request.OutputFolder) && Directory.Exists(request.OutputFolder);
            _openOutputButton.SetEnabled(outputExists);
            _openOutputButton.tooltip = outputExists ? "Show the folder in the file browser."
                : string.IsNullOrEmpty(request.OutputFolder) ? "No output folder set yet."
                : "The folder doesn't exist yet. The first build creates it.";

            // Says exactly what a click builds: "Build v1.2.0 (46) · 2 Profiles · Android".
            var count = request.Profiles.Count;
            var version = request.Version != null ? $"v{request.Version.Version} ({request.Version.BuildNumber}) · " : string.Empty;
            _buildButton.text = count == 0
                ? "Build"
                : $"Build {version}{count} Profile{(count == 1 ? "" : "s")} · {BuildRunner.ActiveTarget}";
            _buildButton.SetEnabled(errors.Count == 0 && !_buildQueued);
            _buildButton.tooltip = errors.Count == 0
                ? "Build every ticked profile, in order. Project settings are restored afterwards."
                : "Fix the problems listed above first.";
        }

        private void BrowseOutputFolder()
        {
            var current = EasyBuilderSettings.instance.LastOutputFolder;
            var folder = EditorUtility.OpenFolderPanel("Choose build folder", current ?? string.Empty, string.Empty);

            if (!string.IsNullOrEmpty(folder))
                SetSetting(EasyBuilderSettings.OutputFolderProperty, property => property.stringValue = folder);
        }

        // Saves a new asset where the user picks, suggesting the folder of an existing one, and selects it. Null when canceled.
        private static T CreateAsset<T>(string defaultName, UnityEngine.Object existing) where T : ScriptableObject
        {
            var existingPath = existing != null ? AssetDatabase.GetAssetPath(existing) : null;
            var folder = string.IsNullOrEmpty(existingPath) ? "Assets" : Path.GetDirectoryName(existingPath)?.Replace('\\', '/');

            var path = EditorUtility.SaveFilePanelInProject($"Create {defaultName}", defaultName, "asset",
                "Choose where to save the new asset.", folder);

            if (string.IsNullOrEmpty(path))
                return null;

            var asset = CreateInstance<T>();
            AssetDatabase.CreateAsset(asset, path);
            AssetDatabase.SaveAssets();
            SelectAsset(asset);
            return asset;
        }

        private void SetSetting(string propertyName, System.Action<SerializedProperty> change)
        {
            _settings.Update();
            change(_settings.FindProperty(propertyName));
            _settings.ApplyModifiedProperties();
        }

        // Start the build after the current UI event, outside the button's click handler.
        private void QueueBuild()
        {
            if (_buildQueued)
                return;

            _buildQueued = true;
            _buildButton.SetEnabled(false);
            EditorApplication.delayCall += () =>
            {
                try
                {
                    BuildFromWindow();
                }
                finally
                {
                    _buildQueued = false;
                    RefreshFromProject();
                }
            };
        }

        private void BuildFromWindow()
        {
            var settings = EasyBuilderSettings.instance;
            var request = settings.CreateRequest();
            var errors = new List<string>();

            if (!BuildRunner.Validate(request, errors, checkOutputFolder: false))
            {
                ShowErrors(errors);
                return;
            }

            // Builds read scenes from disk, so unsaved changes would be left out.
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            {
                Debug.Log("[EasyBuilder] Build canceled.");
                return;
            }

            var outputFolder = settings.LastOutputFolder;

            if (string.IsNullOrEmpty(outputFolder))
            {
                outputFolder = EditorUtility.OpenFolderPanel("Choose build folder", string.Empty, string.Empty);

                if (string.IsNullOrEmpty(outputFolder))
                {
                    Debug.Log("[EasyBuilder] No build folder chosen. Build canceled.");
                    return;
                }

                SetSetting(EasyBuilderSettings.OutputFolderProperty, property => property.stringValue = outputFolder);
            }

            request.OutputFolder = outputFolder;

            if (!BuildRunner.Validate(request, errors, checkOutputFolder: true))
            {
                ShowErrors(errors);
                return;
            }

            var results = BuildRunner.Run(request);

            // Selects the last build in the file browser. When nothing was built, there is nothing new to show.
            var lastBuild = results.LastOrDefault(result => result.Result == BuildResult.Succeeded)?.OutputPath;

            if (settings.OpenOutputFolderWhenDone && !string.IsNullOrEmpty(lastBuild))
                EditorUtility.RevealInFinder(lastBuild);

            BuildResultWindow.Open(request, results);
        }

        private static void ShowErrors(List<string> errors)
        {
            var message = "Fix these before building:\n\n• " + string.Join("\n• ", errors);
            Debug.LogError("[EasyBuilder] " + message);
            EditorUtility.DisplayDialog("Easy Builder: can't build yet", Truncate(message), "OK");
        }

        private static string Truncate(string text) =>
            text.Length <= MaxDialogLength ? text : text.Substring(0, MaxDialogLength) + "…\n\n(See the Console for the full message.)";
    }

    internal sealed class EasyBuilderBuildTargetListener : IActiveBuildTargetChanged
    {
        public int callbackOrder => 0;

        public void OnActiveBuildTargetChanged(BuildTarget previousTarget, BuildTarget newTarget) =>
            EasyBuilderWindow.RefreshOpenWindows();
    }
}
