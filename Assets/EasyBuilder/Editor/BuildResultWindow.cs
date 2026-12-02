using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.UIElements;
using static EasyBuilder.EditorUI;

namespace EasyBuilder
{
    /// <summary>
    /// Shown when a batch started from the Easy Builder window finishes: whether it worked, each profile's size and
    /// build time, and buttons to show the builds and open the changelog.
    /// </summary>
    internal sealed class BuildResultWindow : EditorWindow
    {
        private const float Width = 480;
        private const float SizeColumnWidth = 76;
        private const float TimeColumnWidth = 56;
        private const float ButtonColumnWidth = 52;

        private enum Status
        {
            Succeeded,
            Failed,
            Canceled,
            NotBuilt,
        }

        [Serializable]
        private sealed class Row
        {
            public string Name;
            public Status Status;
            public string OutputPath;
            public long Size;
            public long DurationTicks;
            public string Error;
        }

        // Serialized, so the window outlives the script reload that follows a batch whose profiles changed defines.
        [SerializeField] private List<Row> _rows = new();
        [SerializeField] private string _details;
        [SerializeField] private string _outputFolder;
        [SerializeField] private string _changelogPath;

        public static void Open(BuildRunner.Request request, IReadOnlyList<BuildRunner.ProfileResult> results)
        {
            var rows = results.Select(result => new Row
            {
                Name = result.ProfileName,
                Status = result.Result switch
                {
                    BuildResult.Succeeded => Status.Succeeded,
                    BuildResult.Cancelled => Status.Canceled,
                    _ => Status.Failed,
                },
                OutputPath = result.OutputPath,
                Size = (long)result.TotalSize,
                DurationTicks = result.Duration.Ticks,
                Error = result.Error,
            }).ToList();

            // The batch stops at the first build that fails, so the rest weren't built.
            rows.AddRange(request.Profiles.Where(profile => profile != null).Skip(results.Count)
                .Select(profile => new Row { Name = profile.name, Status = Status.NotBuilt }));

            var target = BuildRunner.ActiveTarget;
            var total = TimeSpan.FromTicks(results.Sum(result => result.Duration.Ticks));

            var window = GetWindow<BuildResultWindow>(true, "Easy Builder", true);
            window._rows = rows;
            window._details = $"v{PlayerSettings.bundleVersion} ({BuildRunner.GetBuildNumber(target)})  ·  {target}  ·  " +
                              $"{BuildRunner.FormatDuration(total)} in total";
            window._outputFolder = request.OutputFolder;
            window._changelogPath = request.WrittenChangelogPath;
            window.minSize = new Vector2(380, 200);

            // Tall enough for every row, centered on the editor.
            var height = Mathf.Clamp(115 + rows.Count * 24 + rows.Count(row => !string.IsNullOrEmpty(row.Error)) * 30 +
                                     (string.IsNullOrEmpty(window._changelogPath) ? 0 : 30), 200, 560);
            var editor = EditorGUIUtility.GetMainWindowPosition();
            window.position = new Rect(editor.center.x - Width / 2, editor.center.y - height / 2, Width, height);

            window.Rebuild();
        }

        public void CreateGUI() => Rebuild();

        private void Rebuild()
        {
            var root = rootVisualElement;
            root.Clear();
            root.style.paddingLeft = root.style.paddingRight = 10;
            root.style.paddingTop = root.style.paddingBottom = 10;

            if (_rows.Count == 0)
                return; // Reopened from a saved layout, with nothing to show.

            root.Add(CreateBanner());
            root.Add(CreateTable());

            if (!string.IsNullOrEmpty(_changelogPath))
                root.Add(CreateChangelogRow());

            root.Add(CreateFooter());
        }

        private VisualElement CreateBanner()
        {
            var built = _rows.Count(row => row.Status == Status.Succeeded);
            var canceled = _rows.Any(row => row.Status == Status.Canceled);
            var failed = _rows.Any(row => row.Status == Status.Failed);

            var (color, title) =
                failed ? (ErrorColor, $"✗  Build failed: {built} of {_rows.Count} built")
                : canceled ? (WarningColor, $"■  Canceled: {built} of {_rows.Count} built")
                : _rows.Count == 1 ? (OkColor, "✓  Build succeeded")
                : (OkColor, $"✓  All {_rows.Count} builds succeeded");

            var banner = new VisualElement();
            banner.style.paddingTop = banner.style.paddingBottom = 6;
            banner.style.paddingLeft = banner.style.paddingRight = 8;
            banner.style.borderLeftWidth = 3;
            banner.style.borderLeftColor = color;
            banner.style.borderTopRightRadius = banner.style.borderBottomRightRadius = 3;
            banner.style.backgroundColor = new Color(color.r, color.g, color.b, 0.12f);
            banner.style.flexShrink = 0;

            var titleLabel = new Label(title);
            titleLabel.style.unityFontStyleAndWeight = FontStyle.Bold;
            titleLabel.style.fontSize = 14;
            titleLabel.style.color = color;
            banner.Add(titleLabel);

            var details = CreateHint(_details);
            details.style.paddingLeft = 0;
            details.style.marginTop = 2;
            details.style.marginBottom = 0;
            banner.Add(details);

            return banner;
        }

        private VisualElement CreateTable()
        {
            var table = new VisualElement();
            table.style.marginTop = 8;
            table.style.flexGrow = 1;
            table.style.flexShrink = 1;

            var header = CreateRow(string.Empty, "Profile", "Size", "Time");
            header.style.opacity = 0.6f;
            header.style.minHeight = 16;
            header.Add(Spacer(ButtonColumnWidth));
            table.Add(header);

            var list = new ScrollView(ScrollViewMode.Vertical);
            list.style.flexGrow = 1;
            list.style.flexShrink = 1;
            table.Add(list);

            foreach (var row in _rows)
            {
                var icon = row.Status switch
                {
                    Status.Succeeded => "✓",
                    Status.Failed => "✗",
                    Status.Canceled => "■",
                    _ => "–",
                };

                var hasBuild = row.Status == Status.Succeeded;
                var line = CreateRow(icon, row.Name,
                    hasBuild ? BuildRunner.FormatSize((ulong)row.Size) : "–",
                    row.Status == Status.NotBuilt ? "–" : BuildRunner.FormatDuration(TimeSpan.FromTicks(row.DurationTicks)));
                line.style.borderTopWidth = 1;
                line.style.borderTopColor = BorderColor;
                line.tooltip = hasBuild ? row.OutputPath
                    : row.Status == Status.NotBuilt ? "Not built: the batch stops at the first build that fails or is canceled."
                    : null;

                if (row.Status == Status.NotBuilt)
                    line.style.opacity = 0.5f;
                else
                    line[0].style.color = row.Status == Status.Succeeded ? OkColor
                        : row.Status == Status.Canceled ? WarningColor
                        : ErrorColor;

                if (hasBuild && !string.IsNullOrEmpty(row.OutputPath))
                {
                    var path = row.OutputPath;
                    line.Add(InColumn(new Button(() => Reveal(path)) { text = "Show", tooltip = "Show this build in the file browser." }));
                }
                else
                {
                    line.Add(Spacer(ButtonColumnWidth));
                }

                list.Add(line);

                if (row.Status != Status.Succeeded && !string.IsNullOrEmpty(row.Error))
                {
                    var error = new Label(row.Error);
                    error.style.whiteSpace = WhiteSpace.Normal;
                    error.style.fontSize = 11;
                    error.style.color = ErrorColor;
                    error.style.paddingLeft = 20;
                    error.style.marginBottom = 4;
                    list.Add(error);
                }
            }

            return table;
        }

        // Icon, name, size and time; the caller adds the last column.
        private static VisualElement CreateRow(string icon, string name, string size, string time)
        {
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.minHeight = 22;

            var iconLabel = new Label(icon);
            iconLabel.style.width = 18;
            iconLabel.style.unityFontStyleAndWeight = FontStyle.Bold;
            iconLabel.style.unityTextAlign = TextAnchor.MiddleCenter;
            row.Add(iconLabel);

            var nameLabel = new Label(name);
            nameLabel.style.flexGrow = 1;
            nameLabel.style.flexShrink = 1;
            nameLabel.style.overflow = Overflow.Hidden;
            nameLabel.style.textOverflow = TextOverflow.Ellipsis;
            nameLabel.style.whiteSpace = WhiteSpace.NoWrap;
            row.Add(nameLabel);

            row.Add(Column(size, SizeColumnWidth));
            row.Add(Column(time, TimeColumnWidth));
            return row;
        }

        private static Label Column(string text, float width)
        {
            var label = new Label(text);
            label.style.width = width;
            label.style.flexShrink = 0;
            label.style.unityTextAlign = TextAnchor.MiddleRight;
            label.style.paddingRight = 6;
            return label;
        }

        // Exactly as wide as the last column, so the buttons line up with each other and the header.
        private static Button InColumn(Button button)
        {
            button.style.width = ButtonColumnWidth - 4;
            button.style.marginLeft = 4;
            button.style.marginRight = 0;
            button.style.flexShrink = 0;
            return button;
        }

        private static VisualElement Spacer(float width)
        {
            var spacer = new VisualElement();
            spacer.style.width = width;
            spacer.style.flexShrink = 0;
            return spacer;
        }

        private VisualElement CreateChangelogRow()
        {
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.flexShrink = 0;
            row.style.marginTop = 6;
            row.style.paddingTop = 6;
            row.style.borderTopWidth = 1;
            row.style.borderTopColor = BorderColor;

            var title = new Label("Changelog");
            title.style.unityFontStyleAndWeight = FontStyle.Bold;
            title.style.marginRight = 6;
            row.Add(title);

            var file = new Label(Path.GetFileName(_changelogPath)) { tooltip = _changelogPath };
            file.style.flexGrow = 1;
            file.style.flexShrink = 1;
            file.style.opacity = 0.8f;
            file.style.overflow = Overflow.Hidden;
            file.style.textOverflow = TextOverflow.Ellipsis;
            file.style.whiteSpace = WhiteSpace.NoWrap;
            row.Add(file);

            var path = _changelogPath;
            var open = new Button(() =>
            {
                if (File.Exists(path))
                    EditorUtility.OpenWithDefaultApp(path);
            })
            {
                text = "Open",
                tooltip = "Open the changelog file.",
            };
            open.SetEnabled(File.Exists(path));
            row.Add(InColumn(open));

            return row;
        }

        private VisualElement CreateFooter()
        {
            var footer = new VisualElement();
            footer.style.flexDirection = FlexDirection.Row;
            footer.style.justifyContent = Justify.FlexEnd;
            footer.style.flexShrink = 0;
            footer.style.marginTop = 10;

            // Selects the last build in the folder; the folder itself when nothing was built.
            var lastBuild = _rows.LastOrDefault(row => row.Status == Status.Succeeded)?.OutputPath;
            var target = string.IsNullOrEmpty(lastBuild) ? _outputFolder : lastBuild;

            var showFolder = new Button(() => Reveal(target))
            {
                text = "Show in Folder",
                tooltip = "Show the output folder in the file browser.",
            };
            showFolder.SetEnabled(!string.IsNullOrEmpty(target) && (File.Exists(target) || Directory.Exists(target)));
            footer.Add(showFolder);

            var close = new Button(Close) { text = "Close" };
            close.style.width = 70;
            close.style.marginRight = 0;
            footer.Add(close);

            return footer;
        }

        private static void Reveal(string path)
        {
            if (!string.IsNullOrEmpty(path) && (File.Exists(path) || Directory.Exists(path)))
                EditorUtility.RevealInFinder(path);
        }
    }
}
