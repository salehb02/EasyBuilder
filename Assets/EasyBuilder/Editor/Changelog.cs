using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace EasyBuilder
{
    /// <summary>How much of the changelog notes is written out.</summary>
    public enum ChangelogDetail
    {
        [Tooltip("Features, fixes, breaking changes and untagged notes.")]
        Brief,

        [Tooltip("Adds performance and other changes, and shows scopes.")]
        Normal,

        [Tooltip("Everything, including docs and maintenance, and indented detail lines.")]
        Detailed,
    }

    /// <summary>The language of the changelog file's headings and of the notes Generate writes.</summary>
    public enum ChangelogLanguage
    {
        [InspectorName("English (en)")]
        English,

        [InspectorName("Persian (fa)")]
        Persian,
    }

    /// <summary>
    /// Writes the batch's changelog: the notes grouped by type (feat, fix, …) into a file next to the builds, and
    /// optionally as a new entry in a running history file such as CHANGELOG.md.
    /// </summary>
    internal static class Changelog
    {
        private const string HistoryTitle = "# Changelog";
        private const string EntryPrefix = "## ";

        // "feat: text", "fix(ui): text", "feat!: text"; an optional bullet in front.
        private static readonly Regex TypedLinePattern = new(@"^(?<type>[A-Za-z]+)(\((?<scope>[^)]*)\))?(?<breaking>!)?:\s*(?<text>.+)$");
        private static readonly Regex BulletPattern = new(@"^([-*+]|\d+[.)])\s+");
        private static readonly Regex HeadingPattern = new(@"^#{1,6}\s");

        private sealed class Category
        {
            /// <summary>English; also how a "## Fixes" heading in the notes is recognized.</summary>
            public readonly string Title;
            public readonly string PersianTitle;
            public readonly ChangelogDetail MinDetail;
            public readonly string[] Types;

            public Category(string title, string persianTitle, ChangelogDetail minDetail, params string[] types)
            {
                Title = title;
                PersianTitle = persianTitle;
                MinDetail = minDetail;
                Types = types;
            }

            public string TitleIn(ChangelogLanguage language) => language == ChangelogLanguage.Persian ? PersianTitle : Title;
        }

        // In the order they are written.
        private static readonly Category[] Categories =
        {
            new("Features", "ویژگی‌های جدید", ChangelogDetail.Brief, "feat", "feature", "features", "add", "new"),
            new("Fixes", "رفع اشکال‌ها", ChangelogDetail.Brief, "fix", "fixes", "bugfix", "hotfix", "bug"),
            new("Performance", "بهبود عملکرد", ChangelogDetail.Normal, "perf", "performance"),
            new("Changes", "تغییرات", ChangelogDetail.Normal, "refactor", "change", "changes", "improve", "improvement", "update", "style", "revert"),
            new("Documentation", "مستندات", ChangelogDetail.Detailed, "docs", "doc", "documentation"),
            new("Maintenance", "نگهداری", ChangelogDetail.Detailed, "chore", "build", "ci", "test", "tests", "deps", "maintenance"),
            new("Other", "سایر موارد", ChangelogDetail.Brief),
        };

        private static string BreakingLabel(ChangelogLanguage language) =>
            language == ChangelogLanguage.Persian ? "تغییر ناسازگار:" : "Breaking:";

        public static string TestCasesTitle(ChangelogLanguage language) =>
            language == ChangelogLanguage.Persian ? "موارد تست" : "Test Cases";

        public static string BuildsTitle(ChangelogLanguage language) =>
            language == ChangelogLanguage.Persian ? "بیلدها" : "Builds";

        /// <summary>A markdown table of the builds: profile, file, size on disk and build time.</summary>
        public static string FormatBuilds(IEnumerable<BuildRunner.ProfileResult> builds, ChangelogLanguage language)
        {
            var persian = language == ChangelogLanguage.Persian;
            var text = new StringBuilder();

            text.Append(persian ? "| پروفایل | فایل | حجم | زمان بیلد |" : "| Profile | File | Size | Build Time |").Append('\n');
            text.Append("|---|---|---:|---:|");

            foreach (var build in builds)
            {
                var file = string.IsNullOrEmpty(build.OutputPath) ? "" : $"`{Path.GetFileName(build.OutputPath.TrimEnd('/', '\\'))}`";

                text.Append('\n')
                    .Append("| ").Append(EscapeTableCell(build.ProfileName))
                    .Append(" | ").Append(EscapeTableCell(file))
                    .Append(" | ").Append(BuildRunner.FormatSize(build.TotalSize))
                    .Append(" | ").Append(BuildRunner.FormatDuration(build.Duration))
                    .Append(" |");
            }

            return text.ToString();
        }

        private static string EscapeTableCell(string text) => text.Replace("|", "\\|");

        /// <summary>"en" / "fa", or the enum name ("English", "Persian", "Farsi"), in any case.</summary>
        public static bool TryParseLanguage(string value, out ChangelogLanguage language)
        {
            switch (value?.Trim().ToLowerInvariant())
            {
                case "en":
                case "english":
                    language = ChangelogLanguage.English;
                    return true;
                case "fa":
                case "persian":
                case "farsi":
                    language = ChangelogLanguage.Persian;
                    return true;
                default:
                    language = default;
                    return false;
            }
        }

        private static Category Other => Categories[Categories.Length - 1];

        /// <summary>The type Generate writes for each group, in the order the file lists them: feat, fix, perf, refactor, docs, chore.</summary>
        public static IEnumerable<string> GeneratedTypes => Categories.Where(category => category != Other).Select(category => category.Types[0]);

        private sealed class Item
        {
            public Category Category;
            public string Scope;
            public bool Breaking;
            public string Text;
            public readonly List<string> Details = new();
        }

        /// <summary>Line endings normalized and surrounding blank lines removed.</summary>
        public static string Normalize(string notes) =>
            string.IsNullOrWhiteSpace(notes) ? string.Empty : notes.Replace("\r\n", "\n").Replace('\r', '\n').Trim('\n', ' ', '\t');

        public static bool TryParseDetail(string value, out ChangelogDetail detail) =>
            Enum.TryParse(value?.Trim(), true, out detail) && Enum.IsDefined(typeof(ChangelogDetail), detail);

        /// <summary>
        /// The notes grouped by type, in the order Features, Fixes, Performance, Changes, Documentation,
        /// Maintenance, Other, leaving out the groups below <paramref name="detail"/>. Lines are read as
        /// <c>type(scope): text</c>; a markdown heading such as <c>## Fixes</c> sets the group for the untagged
        /// lines under it, and indented lines add detail to the line above. Empty when nothing is left.
        /// </summary>
        public static string Format(string notes, ChangelogDetail detail, string headingPrefix = "## ",
            ChangelogLanguage language = ChangelogLanguage.English)
        {
            var items = Parse(Normalize(notes));
            var text = new StringBuilder();

            foreach (var category in Categories)
            {
                // Breaking changes are always listed, whatever the detail level.
                var inCategory = items.Where(item => item.Category == category && (item.Breaking || detail >= category.MinDetail)).ToList();

                if (inCategory.Count == 0)
                    continue;

                if (text.Length > 0)
                    text.Append('\n');

                text.Append(headingPrefix).Append(category.TitleIn(language)).Append("\n\n");

                foreach (var item in inCategory)
                {
                    text.Append("- ");

                    if (item.Breaking)
                        text.Append("**").Append(BreakingLabel(language)).Append("** ");

                    if (detail >= ChangelogDetail.Normal && !string.IsNullOrEmpty(item.Scope))
                        text.Append("**").Append(item.Scope).Append(":** ");

                    text.Append(item.Text).Append('\n');

                    if (detail == ChangelogDetail.Detailed)
                        foreach (var line in item.Details)
                            text.Append("  ").Append(line).Append('\n');
                }
            }

            return text.ToString().TrimEnd('\n');
        }

        /// <summary>
        /// The test cases as a markdown checklist (<c>- [ ] text</c>), one per line; indented lines stay under the test
        /// case above as steps. Empty when there are none.
        /// </summary>
        public static string FormatTestCases(string testCases)
        {
            var text = new StringBuilder();

            foreach (var rawLine in Normalize(testCases).Split('\n'))
            {
                if (string.IsNullOrWhiteSpace(rawLine))
                    continue;

                var line = rawLine.Trim();

                if (char.IsWhiteSpace(rawLine[0]) && text.Length > 0)
                {
                    text.Append("  ").Append(BulletPattern.IsMatch(line) ? line : "- " + line).Append('\n');
                    continue;
                }

                line = Regex.Replace(BulletPattern.Replace(line, string.Empty), @"^\[[ xX]\]\s*", string.Empty);

                if (line.Length > 0)
                    text.Append("- [ ] ").Append(line).Append('\n');
            }

            return text.ToString().TrimEnd('\n');
        }

        private static List<Item> Parse(string notes)
        {
            var items = new List<Item>();
            var headingCategory = Other;

            foreach (var rawLine in notes.Split('\n'))
            {
                if (string.IsNullOrWhiteSpace(rawLine))
                    continue;

                var line = rawLine.Trim();

                if (HeadingPattern.IsMatch(line))
                {
                    headingCategory = FindCategory(line.TrimStart('#').Trim()) ?? Other;
                    continue;
                }

                // Indented lines describe the line above.
                if (char.IsWhiteSpace(rawLine[0]) && items.Count > 0)
                {
                    items[items.Count - 1].Details.Add(BulletPattern.IsMatch(line) ? line : "- " + line);
                    continue;
                }

                line = BulletPattern.Replace(line, string.Empty);
                var item = new Item { Category = headingCategory, Text = line };
                var match = TypedLinePattern.Match(line);

                if (match.Success && FindCategory(match.Groups["type"].Value) is { } category)
                {
                    item.Category = category;
                    item.Scope = match.Groups["scope"].Value.Trim();
                    item.Breaking = match.Groups["breaking"].Success;
                    item.Text = match.Groups["text"].Value.Trim();
                }

                if (item.Text.Length > 0)
                    item.Text = char.ToUpperInvariant(item.Text[0]) + item.Text.Substring(1);

                items.Add(item);
            }

            return items;
        }

        /// <summary>
        /// The lines in the order the changelog file lists their groups: features, fixes, performance, changes,
        /// documentation, maintenance, then untagged lines. Lines keep their order within a group, and indented lines
        /// stay under the line above. For notes without headings, such as generated ones.
        /// </summary>
        public static string SortByType(string notes)
        {
            var entries = new List<(int group, string text)>();

            foreach (var rawLine in Normalize(notes).Split('\n'))
            {
                if (string.IsNullOrWhiteSpace(rawLine))
                    continue;

                if (char.IsWhiteSpace(rawLine[0]) && entries.Count > 0)
                {
                    var last = entries[entries.Count - 1];
                    entries[entries.Count - 1] = (last.group, last.text + "\n" + rawLine.TrimEnd());
                    continue;
                }

                var match = TypedLinePattern.Match(BulletPattern.Replace(rawLine.Trim(), string.Empty));
                var category = match.Success ? FindCategory(match.Groups["type"].Value) : null;
                entries.Add((Array.IndexOf(Categories, category ?? Other), rawLine.Trim()));
            }

            // OrderBy is stable, so each group keeps its lines' order.
            return string.Join("\n", entries.OrderBy(entry => entry.group).Select(entry => entry.text));
        }

        /// <summary>
        /// False for a typed line whose group the changelog doesn't list at <paramref name="detail"/>, such as
        /// "docs: …" at Normal. True for breaking changes, reverts (they can undo a listed change) and untyped lines.
        /// </summary>
        public static bool IsListedAt(string line, ChangelogDetail detail)
        {
            var match = TypedLinePattern.Match(BulletPattern.Replace(line.Trim(), string.Empty));

            if (!match.Success || match.Groups["breaking"].Success)
                return true;

            var type = match.Groups["type"].Value;

            if (type.Equals("revert", StringComparison.OrdinalIgnoreCase))
                return true;

            var category = FindCategory(type);
            return category == null || detail >= category.MinDetail;
        }

        /// <summary>True for a line like "fix(ui): text" with a known type, with or without a bullet.</summary>
        public static bool IsTypedLine(string line)
        {
            var match = TypedLinePattern.Match(BulletPattern.Replace(line.Trim(), string.Empty));
            return match.Success && FindCategory(match.Groups["type"].Value) is { } category && category != Other;
        }

        // By type ("fix") or by heading ("Bug Fixes").
        private static Category FindCategory(string name)
        {
            var key = name.Trim().ToLowerInvariant();

            return Categories.FirstOrDefault(category => category.Types.Contains(key) || category.Title.ToLowerInvariant() == key)
                   ?? Categories.FirstOrDefault(category => category.Types.Any(type => type.Length > 3 && key.Contains(type)));
        }

        /// <summary>Resolves a path relative to the project folder (the folder that holds Assets/).</summary>
        public static string ResolvePath(string path) =>
            Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(ProjectFolder, path));

        public static string ProjectFolder => Path.GetDirectoryName(Path.GetFullPath(Application.dataPath));

        /// <summary>A path inside the project folder as a relative path, so it works on every machine.</summary>
        public static string ToProjectRelative(string path)
        {
            var full = Path.GetFullPath(path).Replace('\\', '/');
            var project = ProjectFolder.Replace('\\', '/').TrimEnd('/') + "/";
            return full.StartsWith(project, StringComparison.OrdinalIgnoreCase) ? full.Substring(project.Length) : full;
        }

        public static void Validate(string historyFile, List<string> errors)
        {
            if (string.IsNullOrWhiteSpace(historyFile))
                return;

            try
            {
                if (Directory.Exists(ResolvePath(historyFile)))
                    errors.Add($"The changelog history file '{historyFile}' is a folder. Pick a file such as CHANGELOG.md.");
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException)
            {
                errors.Add($"The changelog history file '{historyFile}' isn't a valid path.");
            }
        }

        /// <summary>
        /// Writes the formatted notes to <c>&lt;product&gt;_Changelog_v&lt;version&gt;_&lt;build&gt;.md</c> in the output
        /// folder and returns its path. The product is Player Settings' product name, or the project folder's name when
        /// that is empty.
        /// </summary>
        public static string WriteReleaseNotes(string outputFolder, string formattedNotes, BuildTarget target)
        {
            var product = PlayerSettings.productName?.Trim();

            if (string.IsNullOrEmpty(product))
                product = Path.GetFileName(ProjectFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

            var fileName = BuildRunner.SanitizeFileName(
                $"{product}_Changelog_v{PlayerSettings.bundleVersion}_{BuildRunner.GetBuildNumber(target)}.md");
            var path = Path.Combine(outputFolder, fileName);
            File.WriteAllText(path, formattedNotes + "\n", new UTF8Encoding(false));
            return path;
        }

        /// <summary>
        /// Adds an entry for the current version and build number at the top of the history file, creating the
        /// file if needed. An existing entry for the same version and build number is replaced, so rebuilding
        /// doesn't add duplicates. The notes are formatted with level-3 headings.
        /// </summary>
        public static string UpdateHistory(string historyFile, string notes, ChangelogDetail detail, BuildTarget target,
            ChangelogLanguage language = ChangelogLanguage.English)
        {
            var path = ResolvePath(historyFile);
            // The entry heading stays in this form in every language: rebuilding finds and replaces its entry by it.
            var heading = $"{EntryPrefix}v{PlayerSettings.bundleVersion} (build {BuildRunner.GetBuildNumber(target)})";
            var entry = $"{heading} - {DateTime.Now:yyyy-MM-dd}\n\n{Format(notes, detail, "### ", language)}\n";

            var lines = File.Exists(path)
                ? File.ReadAllText(path).Replace("\r\n", "\n").Split('\n').ToList()
                : new List<string> { HistoryTitle, "" };

            // Drop the previous entry for this version and build number, up to the next entry.
            var existing = lines.FindIndex(line => line == heading || line.StartsWith(heading + " "));

            if (existing >= 0)
            {
                var end = lines.FindIndex(existing + 1, IsEntryHeading);
                lines.RemoveRange(existing, (end < 0 ? lines.Count : end) - existing);
            }

            // Newest first: insert before the first entry, or append when there is none yet.
            var firstEntry = lines.FindIndex(IsEntryHeading);

            if (firstEntry < 0)
            {
                while (lines.Count > 0 && lines[lines.Count - 1].Length == 0)
                    lines.RemoveAt(lines.Count - 1);

                lines.Add("");
                firstEntry = lines.Count;
            }

            lines.Insert(firstEntry, entry);

            var directory = Path.GetDirectoryName(path);

            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            File.WriteAllText(path, string.Join("\n", lines).TrimEnd('\n') + "\n", new UTF8Encoding(false));
            return path;
        }

        // "## v1.2 …" but not "### Fixes".
        private static bool IsEntryHeading(string line) => line.StartsWith(EntryPrefix) && !line.StartsWith(EntryPrefix.TrimEnd() + "#");
    }
}
