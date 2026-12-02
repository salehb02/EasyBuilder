using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
#if EASYBUILDER_AI_ASSISTANT
using Unity.AI.Assistant.Agents;
using Unity.AI.Assistant.Editor.Api;
#endif

namespace EasyBuilder
{
    /// <summary>An AI that can write the changelog notes.</summary>
    internal abstract class ChangelogAI
    {
        /// <summary>Saved in the settings to remember the choice.</summary>
        public abstract string Id { get; }

        public abstract string DisplayName { get; }

        public abstract bool IsAvailable();

        /// <summary>How to install it, shown when it isn't installed.</summary>
        public abstract string InstallHint { get; }

        /// <summary>Sends one prompt and returns the answer. Must stop when <paramref name="cancellationToken"/> is canceled.</summary>
        public abstract Task<string> AskAsync(string systemPrompt, string prompt, CancellationToken cancellationToken);
    }

    /// <summary>What Generate wrote: the changelog notes, and the test cases when they were asked for (else empty).</summary>
    internal readonly struct ChangelogResult
    {
        public readonly string Notes;
        public readonly string TestCases;

        public ChangelogResult(string notes, string testCases)
        {
            Notes = notes;
            TestCases = testCases;
        }
    }

    /// <summary>
    /// Writes changelog notes from a range of git commits (by default since the last tag), with Unity's AI Assistant or an AI
    /// command-line tool installed on this machine (Claude Code, Codex, Gemini).
    /// </summary>
    internal static class ChangelogGenerator
    {
        public const int DefaultTimeoutSeconds = 120;
        public const int MinTimeoutSeconds = 10;
        public const int MaxTimeoutSeconds = 1800;

        private const int MaxCommits = 200;
        private const int MaxCommitText = 15000;
        private const int GitTimeoutMs = 15000;

        /// <summary>Every AI Easy Builder knows how to use, installed or not, in the order they are listed.</summary>
        public static readonly IReadOnlyList<ChangelogAI> All = new ChangelogAI[]
        {
            new UnityAssistantAI(),
            // No tools and no MCP servers: the commits are in the prompt, so it only needs to write. The system prompt replaces
            // Claude Code's own, which is about 2,500 tokens of coding-agent instructions this doesn't need. Low effort: at its
            // default effort the model spends most of the time thinking (about 15 s instead of 5 s, for the same notes).
            new CommandLineAI("claude-code", "Claude Code", "claude",
                "-p --output-format text --tools \"\" --no-session-persistence --strict-mcp-config --effort low",
                "Install Claude Code (https://claude.com/claude-code) and run 'claude' once in a terminal to sign in.",
                systemPromptFileOption: "--system-prompt-file"),
            new CommandLineAI("codex", "Codex CLI", "codex", "exec --skip-git-repo-check --sandbox read-only --color never -",
                "Install it with 'npm install -g @openai/codex' and run 'codex' once in a terminal to sign in."),
            new CommandLineAI("gemini", "Gemini CLI", "gemini", "",
                "Install it with 'npm install -g @google/gemini-cli' and run 'gemini' once in a terminal to sign in."),
        };

        /// <summary>
        /// The AI with this id, installed or not, so a choice isn't lost while its tool is missing. Without a saved
        /// choice: the first installed AI, or the first one listed.
        /// </summary>
        public static ChangelogAI Resolve(string id) =>
            All.FirstOrDefault(ai => ai.Id == id) ?? All.FirstOrDefault(ai => ai.IsAvailable()) ?? All[0];

        /// <exception cref="TimeoutException">The AI didn't answer within <paramref name="timeoutSeconds"/>.</exception>
        /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
        /// <param name="from">The first commit, tag or branch included. Empty: the commits after the newest tag before <paramref name="to"/>.</param>
        /// <param name="to">The last commit, tag or branch included. Empty: HEAD.</param>
        /// <param name="instructions">Optional extra instructions from the user, e.g. which changes to focus on.</param>
        /// <param name="includeTestCases">Also write test cases for the test team, after the notes.</param>
        /// <param name="language">The language of the descriptions and test cases.</param>
        public static async Task<ChangelogResult> GenerateAsync(ChangelogAI ai, ChangelogDetail detail, int timeoutSeconds,
            string from = null, string to = null, string instructions = null, bool includeTestCases = false,
            ChangelogLanguage language = ChangelogLanguage.English, CancellationToken cancellationToken = default)
        {
            instructions = instructions?.Trim();
            var hasInstructions = !string.IsNullOrEmpty(instructions);

            // Fewer tokens for plain Brief and Normal notes: they never list docs or chore, and need no detail lines. Test
            // cases cover every change, and the user's instructions may ask for anything, so those get every commit in full.
            var trimFor = includeTestCases || hasInstructions || detail == ChangelogDetail.Detailed ? (ChangelogDetail?)null : detail;
            var commits = GetCommits(from, to, out var range, trimFor);

            if (string.IsNullOrWhiteSpace(commits))
                throw new InvalidOperationException($"There are no commits {range} to write a changelog from.");

            var prompt = $"Detail level: {detail}.\n{DetailInstructions(detail)}\n\n" +
                         (hasInstructions
                             ? "Extra instructions from the user, such as which changes to include or how to word them (follow them, but keep " +
                               "the line format above and never invent changes):\n" +
                               $"{instructions}\n\n"
                             : string.Empty) +
                         (includeTestCases ? TestCasesInstructions + "\n\n" : string.Empty) +
                         (language == ChangelogLanguage.Persian ? PersianInstructions + "\n\n" : string.Empty) +
                         $"Commits {range}, oldest first:\n\n{commits}";
            timeoutSeconds = Mathf.Clamp(timeoutSeconds, MinTimeoutSeconds, MaxTimeoutSeconds);

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, cancellationToken);

            var ask = ai.AskAsync(SystemPrompt, prompt, linked.Token);

            // Also stop waiting if the AI ignores the token.
            var finished = await Task.WhenAny(ask, Task.Delay(Timeout.Infinite, linked.Token));

            if (finished != ask)
                _ = ask.ContinueWith(task => task.Exception, TaskContinuationOptions.OnlyOnFaulted); // Don't leave it unobserved.

            string answer;

            try
            {
                answer = await (finished == ask ? ask : Task.FromCanceled<string>(linked.Token));
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"{ai.DisplayName} didn't answer within {timeoutSeconds} seconds. " +
                                           "Try again, or raise the AI timeout.");
            }

            if (string.IsNullOrWhiteSpace(answer))
                throw new InvalidOperationException($"{ai.DisplayName} returned an empty answer.");

            var testCases = string.Empty;

            if (includeTestCases)
            {
                var marker = TestCasesMarkerPattern.Match(answer);

                if (marker.Success)
                {
                    testCases = CleanTestCases(answer.Substring(marker.Index + marker.Length));
                    answer = answer.Substring(0, marker.Index);
                }
            }

            var notes = Clean(answer);

            // With test cases, a refactor that isn't listed at this detail level can still need testing.
            if (notes.Trim('.', ' ').Equals("NONE", StringComparison.OrdinalIgnoreCase) || (includeTestCases && string.IsNullOrWhiteSpace(notes)))
            {
                if (testCases.Length == 0)
                    throw new InvalidOperationException($"No changes worth listing at the {detail} detail level in the commits {range}" +
                                                        (hasInstructions ? " that match the instructions." : ".") +
                                                        (detail < ChangelogDetail.Detailed ? " Try the Detailed level." : "") +
                                                        (hasInstructions ? " Or change the instructions." : ""));

                notes = string.Empty;
            }

            // Grouped like the changelog file, whatever order the AI wrote them in.
            return new ChangelogResult(Changelog.SortByType(notes), testCases);
        }

        private const string TestCasesMarker = "TEST CASES:";

        // The marker on its own line, maybe as a heading or in bold.
        private static readonly Regex TestCasesMarkerPattern =
            new(@"^[ \t#*_]*TEST CASES:?[ \t*_]*$", RegexOptions.Multiline | RegexOptions.IgnoreCase);

        private const string TestCasesInstructions =
            "The test team also needs test cases. After the notes, write a line with exactly `" + TestCasesMarker + "`, then one " +
            "test case per line, starting with `- `.\n" +
            "Cover every change in the commits that could break something, whatever the detail level: features, fixes, and " +
            "especially refactors, performance work and other internal changes, since those can break features players use. For " +
            "an internal change, say which features it touches and should be checked.\n" +
            "Write each test case as a short, concrete check a tester can do in the game, e.g. " +
            "`- Buy an item in the shop: coins go down and the item is in the inventory`. Never invent changes.\n" +
            "If the notes are NONE, still write NONE first, then the test cases.";

        // Only the words change: the types, scopes and markers are read by Easy Builder, so they stay in English.
        private const string PersianInstructions =
            "Language: write every description (and every test case) in Persian (Farsi), in plain language a player or " +
            "tester understands. Keep the `type(scope):` prefix in English, e.g. `fix(ui): رفع کرش هنگام باز کردن فروشگاه`, and keep " +
            "the `" + TestCasesMarker + "` line and the word NONE in English.";

        // One "- text" test case per line, so they're easy to tell apart; indented lines under a test case (steps) are kept.
        private static string CleanTestCases(string text)
        {
            var lines = new List<string>();

            foreach (var rawLine in Changelog.Normalize(text).Split('\n'))
            {
                if (string.IsNullOrWhiteSpace(rawLine) || rawLine.TrimStart().StartsWith("```"))
                    continue;

                var line = rawLine.Trim();

                if (char.IsWhiteSpace(rawLine[0]) && lines.Count > 0)
                {
                    lines.Add("  " + line);
                    continue;
                }

                // "- [ ] text", "1. text", "* text" → "text".
                line = Regex.Replace(line, @"^([-*+]|\d+[.)])\s+(\[[ xX]\]\s+)?", string.Empty);

                if (line.Length > 0 && !line.Equals("NONE", StringComparison.OrdinalIgnoreCase))
                    lines.Add("- " + line);
            }

            return string.Join("\n", lines);
        }

        // Shows the rules that are easiest to get wrong: code names become what players see, a fix to a feature that is new in
        // the same commits isn't listed, and version bumps and docs are left out at the Normal level.
        private const string Example =
            "Example at the Normal detail level. These commits, oldest first:\n" +
            "- feat: add daily deals to ShopController\n" +
            "- fix NullReferenceException in DailyDealsPanel when the list is empty\n" +
            "- Fix coins not saved after purchase\n" +
            "- refactor: split SaveManager into SaveWriter and SaveReader\n" +
            "- bump version to 1.4.0\n" +
            "- docs: update README\n" +
            "become these notes (the crash was in the daily deals added in the same commits, so players never saw it):\n" +
            "feat(shop): Daily deals in the shop\n" +
            "fix(shop): Coins not saved after a purchase\n" +
            "refactor(saves): Reworked how the game saves";

        // The types are the changelog file's groups, in its order, so the two can't drift apart. Generate sorts the lines
        // into that order itself, so the AI isn't asked to.
        private static readonly string SystemPrompt =
            "You write release notes for a game build from git commit messages.\n" +
            "Answer with the notes only (followed by test cases when asked for them), one change per line, in the form `type(scope): description` or `type: description`.\n" +
            $"Use only these types: {string.Join(", ", Changelog.GeneratedTypes)}.\n" +
            "Add `!` after the type only for a change players or testers must know about or act on, such as saves being reset, " +
            "older versions no longer connecting, or settings being lost. Never for code changes players don't notice: breaking " +
            "changes are listed at every detail level.\n" +
            "Write short descriptions a player or tester understands, e.g. `fix: Crash when opening the shop`. Name features and " +
            "screens, not code: no class, method or file names, commit hashes, issue numbers or author names.\n" +
            "A scope is optional: a short lowercase game area such as shop, ui, audio or settings. Use the same scope for the same " +
            "area every time, and leave it out when unsure.\n" +
            "List what changed since the previous release. A fix to something added in these same commits isn't a fix players " +
            "will see: fold it into that feature's line or leave it out. Leave out changes that were reverted within these commits.\n" +
            "Merge commits that describe the same change, skip merge commits and version bumps, and never invent changes.\n" +
            "To add detail to a change, put it on the next line, indented by two spaces.\n" +
            "If no commit is worth listing at the requested detail level (and matches the user's instructions), answer with exactly NONE.\n" +
            "No headings, no introduction, no closing remarks, no code fences.\n\n" +
            Example;

        private static string DetailInstructions(ChangelogDetail detail) => detail switch
        {
            ChangelogDetail.Brief => "Only list changes players notice (feat and fix). At most 8 lines, no indented detail lines.",
            ChangelogDetail.Detailed => "List every meaningful change, including docs and chore. Add an indented detail line where it helps.",
            _ => "List features, fixes, performance work and notable refactors, one line each, no indented detail lines. Leave out docs and chore.",
        };

        // Models sometimes add remarks or code fences anyway. Keep the "type: text" lines and the indented
        // detail lines under them; if there are none, return the answer as it is (e.g. "NONE").
        private static string Clean(string answer)
        {
            var kept = new List<string>();
            var keepingDetails = false;

            foreach (var line in answer.Replace("\r\n", "\n").Split('\n'))
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                if (char.IsWhiteSpace(line[0]) && keepingDetails)
                {
                    kept.Add(line.TrimEnd());
                    continue;
                }

                keepingDetails = Changelog.IsTypedLine(line);

                if (keepingDetails)
                    kept.Add(line.Trim());
            }

            return Changelog.Normalize(kept.Count > 0 ? string.Join("\n", kept) : answer);
        }

        private const string GitMissing = "Git isn't installed or isn't on the PATH.";
        private const string NotARepository = "The project isn't in a git repository, so there are no commits to read.";
        // Long enough that a git that hangs doesn't freeze the editor on every refresh; installing git shows up within it.
        private const double GitCheckSeconds = 30;

        private static string _gitProblem;
        private static double _gitCheckedAt = double.NegativeInfinity;

        /// <summary>
        /// Why commits can't be read (git missing, or the project isn't a repository), or null when they can. Cached for
        /// <see cref="GitCheckSeconds"/>, since the window asks on every refresh and starting git each time would be slow.
        /// </summary>
        public static string GetGitProblem()
        {
            var now = UnityEditor.EditorApplication.timeSinceStartup;

            if (now - _gitCheckedAt < GitCheckSeconds)
                return _gitProblem;

            try
            {
                _gitProblem = RunGit("rev-parse --is-inside-work-tree", out _) == 0 ? null : NotARepository;
            }
            catch (InvalidOperationException e)
            {
                _gitProblem = e.Message; // Missing, or it didn't answer in time.
            }

            _gitCheckedAt = now;
            return _gitProblem;
        }

        // No whitespace or quotes (they'd break the git arguments), and no leading '-' (it'd be read as an option).
        private static readonly Regex RevisionPattern = new(@"^[^\s""'\\-][^\s""'\\]*$");

        /// <summary>
        /// Commit messages from <paramref name="from"/> to <paramref name="to"/>, both included. Empty
        /// <paramref name="to"/> means HEAD. Empty <paramref name="from"/> means the commits after the newest tag before
        /// <paramref name="to"/> (the tagged commit belongs to the previous release, so it's left out; a tag on
        /// <paramref name="to"/> itself doesn't count, so a just-tagged release gets its own notes), or the latest
        /// <see cref="MaxCommits"/> when there's no tag. Trailers such as Co-authored-by are left out.
        /// </summary>
        /// <param name="trimFor">
        /// Null: every commit in full. A detail level: leaves out the commits whose type the changelog doesn't list at it
        /// (docs and chore at Normal; also perf and refactor at Brief), and shortens bodies to their first lines.
        /// </param>
        public static string GetCommits(string from, string to, out string range, ChangelogDetail? trimFor = null)
        {
            if (RunGit("rev-parse --is-inside-work-tree", out _) != 0)
                throw new InvalidOperationException(NotARepository);

            from = from?.Trim();
            to = to?.Trim();

            var end = string.IsNullOrEmpty(to) ? "HEAD" : VerifyRevision(to, "To");
            var fromIncluded = !string.IsNullOrEmpty(from);
            var start = fromIncluded
                ? VerifyRevision(from, "From")
                : RunGit($"describe --tags --abbrev=0 \"{end}^\"", out var tagOutput) == 0 ? tagOutput.Trim() : null;

            range = start == null ? $"up to {end} (the last {MaxCommits}, no tag found)"
                : fromIncluded ? $"from {start} to {end}, both included"
                : $"after {start} up to {end}";

            // "^start^@" leaves out start's parents but keeps start itself, and works for the first commit too.
            var revision = start == null ? $"\"{end}\""
                : fromIncluded ? $"\"{end}\" \"^{start}^@\""
                : $"\"{start}..{end}\"";

            // %x1e separates commits, since bodies can contain blank lines. Oldest first, so the AI reads them in the order they
            // happened and can tell a fix to a feature added in this range; --reverse applies after -n, so these are the newest.
            if (RunGit($"log {revision} --no-merges -n {MaxCommits} --reverse --pretty=format:%s%n%b%x1e", out var log) != 0)
                throw new InvalidOperationException("git log failed: " + log.Trim());

            var commits = log.Split('\x1e').Select(commit => commit.Trim()).Where(commit => commit.Length > 0).ToList();

            // Strictly older: both checks pass when they are the same commit.
            if (commits.Count == 0 && start != null && RunGit($"merge-base --is-ancestor \"{end}\" \"{start}\"", out _) == 0 &&
                RunGit($"merge-base --is-ancestor \"{start}\" \"{end}\"", out _) != 0)
                throw new InvalidOperationException($"'{start}' comes after '{end}'. Swap From and To.");

            var formatted = commits.Select(commit => FormatCommit(commit, trimFor)).Where(commit => commit != null).ToList();

            if (formatted.Count == 0 && commits.Count > 0)
                throw new InvalidOperationException($"No changes worth listing at the {trimFor} detail level in the commits {range}: " +
                                                    "they're all docs, maintenance or similar. Try the Detailed level.");

            var text = string.Join("\n", formatted);

            if (text.Length <= MaxCommitText)
                return text;

            // Too long: leave out the oldest commits, from the first whole commit that fits. Body lines are indented, so
            // "\n- " only starts a commit.
            var firstKept = text.IndexOf("\n- ", text.Length - MaxCommitText, StringComparison.Ordinal);
            return "(older commits left out)\n" +
                   (firstKept >= 0 ? text.Substring(firstKept + 1) : text.Substring(text.Length - MaxCommitText));
        }

        private const int TrimmedBodyLines = 3;

        // Lines that say who wrote or reviewed a commit, or which tool did: nothing about the change itself.
        private static readonly Regex TrailerPattern = new(
            @"^\s*((co-authored|signed-off|reviewed|acked|tested|reported|helped)-by|change-id|cc)\s*:|" +
            @"^\W*generated (with|by) \W*(claude|codex|gemini|copilot|cursor|chatgpt)",
            RegexOptions.IgnoreCase);

        // "BREAKING CHANGE:" (Conventional Commits) or "Breaking:" in the body marks a breaking change too.
        private static readonly Regex BreakingBodyPattern = new(@"^\s*breaking([ -]changes?)?\s*:", RegexOptions.IgnoreCase | RegexOptions.Multiline);

        // "- subject" with the body indented under it, without blank lines and trailers. With a detail level, null for a
        // commit the changelog doesn't list at it, unless its body says it's breaking, and the body is cut to its first lines.
        private static string FormatCommit(string commit, ChangelogDetail? trimFor)
        {
            var lines = commit.Split('\n');
            var subject = lines[0].Trim();

            if (trimFor is { } detail && !Changelog.IsListedAt(subject, detail) && !BreakingBodyPattern.IsMatch(commit))
                return null;

            var body = lines.Skip(1).Select(line => line.TrimEnd()).Where(line => line.Trim().Length > 0 && !TrailerPattern.IsMatch(line));

            if (trimFor != null)
                body = body.Take(TrimmedBodyLines);

            return string.Join("\n  ", new[] { "- " + subject }.Concat(body));
        }

        private static string VerifyRevision(string revision, string field)
        {
            if (!RevisionPattern.IsMatch(revision))
                throw new InvalidOperationException($"{field}: '{revision}' isn't a valid commit, tag or branch name.");

            if (RunGit($"rev-parse --verify --quiet \"{revision}^{{commit}}\"", out _) != 0)
                throw new InvalidOperationException($"{field}: there's no commit, tag or branch '{revision}' in this repository.");

            return revision;
        }

        /// <summary>The newest tags and commits, to pick a range from. Empty lists when git can't be read.</summary>
        public static (List<string> tags, List<(string hash, string subject)> commits) GetRecentRevisions(int count = 25)
        {
            var tags = new List<string>();
            var commits = new List<(string, string)>();

            try
            {
                if (RunGit($"for-each-ref --sort=-creatordate --count={count} --format=%(refname:short) refs/tags", out var tagOutput) == 0)
                    tags.AddRange(tagOutput.Split('\n').Select(tag => tag.Trim()).Where(tag => tag.Length > 0));

                if (RunGit($"log -n {count} --pretty=format:%h%x09%s", out var logOutput) == 0)
                    foreach (var line in logOutput.Split('\n'))
                    {
                        var tab = line.IndexOf('\t');

                        if (tab > 0)
                            commits.Add((line.Substring(0, tab).Trim(), line.Substring(tab + 1).Trim()));
                    }
            }
            catch (InvalidOperationException)
            {
                // Not a repository, or git is missing; the caller shows an empty menu.
            }

            return (tags, commits);
        }

        private static int RunGit(string arguments, out string output)
        {
            var startInfo = new ProcessStartInfo("git", arguments)
            {
                WorkingDirectory = Changelog.ProjectFolder,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };

            try
            {
                using var process = Process.Start(startInfo);
                var error = process.StandardError.ReadToEndAsync();
                var standardOutput = process.StandardOutput.ReadToEndAsync();

                if (!process.WaitForExit(GitTimeoutMs))
                {
                    CommandLineAI.KillTree(process);
                    throw new InvalidOperationException($"git {arguments} didn't finish within {GitTimeoutMs / 1000} seconds.");
                }

                output = process.ExitCode == 0 ? standardOutput.Result : error.Result;
                return process.ExitCode;
            }
            catch (Win32Exception)
            {
                throw new InvalidOperationException(GitMissing);
            }
        }
    }

    /// <summary>Unity's AI Assistant package (com.unity.ai.assistant), through its headless API.</summary>
    internal sealed class UnityAssistantAI : ChangelogAI
    {
        public override string Id => "unity-assistant";
        public override string DisplayName => "Unity AI Assistant";

        public override string InstallHint =>
            "Install the Assistant package (com.unity.ai.assistant 2.19 or newer) with the Package Manager and sign in to Unity.";

        public override bool IsAvailable() =>
#if EASYBUILDER_AI_ASSISTANT
            true;
#else
            false;
#endif

        public override async Task<string> AskAsync(string systemPrompt, string prompt, CancellationToken cancellationToken)
        {
#if EASYBUILDER_AI_ASSISTANT
            var agent = new LlmAgent()
                .WithId("easybuilder_changelog")
                .WithName("Easy Builder Changelog")
                .WithDescription("Writes release notes for a game build from git commit messages.")
                .WithSystemPrompt(systemPrompt);

            return await agent.RunHeadless(prompt, cancellationToken: cancellationToken);
#else
            await Task.CompletedTask;
            throw new NotSupportedException("Unity's AI Assistant package (com.unity.ai.assistant) isn't installed.");
#endif
        }
    }

    /// <summary>
    /// An AI command-line tool, run once in print mode with the prompt on standard input. It runs in the temp
    /// folder, not the project, so it can't read or change project files.
    /// </summary>
    internal sealed class CommandLineAI : ChangelogAI
    {
        private readonly string _command;
        private readonly string _arguments;
        private readonly string _systemPromptFileOption;

        /// <param name="systemPromptFileOption">
        /// The option that makes the tool read its system prompt from a file, instead of its own. Without it, the system
        /// prompt is sent in front of the prompt.
        /// </param>
        public CommandLineAI(string id, string displayName, string command, string arguments, string installHint,
            string systemPromptFileOption = null)
        {
            Id = id;
            DisplayName = displayName;
            _command = command;
            _arguments = arguments;
            InstallHint = installHint;
            _systemPromptFileOption = systemPromptFileOption;
        }

        public override string Id { get; }
        public override string DisplayName { get; }
        public override string InstallHint { get; }

        public override bool IsAvailable() => FindExecutable(_command) != null;

        public override async Task<string> AskAsync(string systemPrompt, string prompt, CancellationToken cancellationToken)
        {
            if (_systemPromptFileOption == null)
                return await RunAsync(_arguments, systemPrompt + "\n\n" + prompt, cancellationToken);

            // In a file, since a command line can't reliably carry its line breaks and quotes; deleted once the tool is done.
            var file = Path.Combine(Path.GetTempPath(), $"EasyBuilder-SystemPrompt-{Guid.NewGuid():N}.txt");
            File.WriteAllText(file, systemPrompt, new UTF8Encoding(false));

            try
            {
                return await RunAsync($"{_arguments} {_systemPromptFileOption} \"{file}\"", prompt, cancellationToken);
            }
            finally
            {
                try
                {
                    File.Delete(file);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    // Left in the temp folder.
                }
            }
        }

        // Runs the tool with the input on standard input, and returns what it wrote.
        private async Task<string> RunAsync(string arguments, string input, CancellationToken cancellationToken)
        {
            var executable = FindExecutable(_command)
                             ?? throw new InvalidOperationException($"{DisplayName} ('{_command}') wasn't found on this machine.");

            // npm installs Windows tools as .cmd scripts, which only cmd.exe can run.
            var isScript = executable.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
                           executable.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);

            var startInfo = isScript
                ? new ProcessStartInfo("cmd.exe", $"/d /s /c \"\"{executable}\" {arguments}\"")
                : new ProcessStartInfo(executable, arguments);

            startInfo.WorkingDirectory = Path.GetTempPath();
            startInfo.UseShellExecute = false;
            startInfo.CreateNoWindow = true;
            startInfo.RedirectStandardInput = true;
            startInfo.RedirectStandardOutput = true;
            startInfo.RedirectStandardError = true;
            startInfo.StandardOutputEncoding = Encoding.UTF8;
            startInfo.StandardErrorEncoding = Encoding.UTF8;
            // The tools often live next to node, which a Unity started from the Dock or Hub may not have on its PATH.
            startInfo.EnvironmentVariables["PATH"] = string.Join(Path.PathSeparator.ToString(), SearchFolders());

            using var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            var exited = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            process.Exited += (_, _) => exited.TrySetResult(true);

            try
            {
                process.Start();
            }
            catch (Win32Exception e)
            {
                throw new InvalidOperationException($"Couldn't start {DisplayName}: {e.Message}");
            }

            using (cancellationToken.Register(() => KillTree(process)))
            {
                var output = process.StandardOutput.ReadToEndAsync();
                var error = process.StandardError.ReadToEndAsync();

                try
                {
                    var bytes = new UTF8Encoding(false).GetBytes(input);
                    await process.StandardInput.BaseStream.WriteAsync(bytes, 0, bytes.Length, cancellationToken);
                    process.StandardInput.Close();
                }
                catch (IOException)
                {
                    // It exited before reading everything; its error output says why.
                }

                if (process.HasExited)
                    exited.TrySetResult(true);

                await exited.Task;
                cancellationToken.ThrowIfCancellationRequested();

                var answer = await output;

                if (process.ExitCode != 0)
                {
                    var message = (await error).Trim();
                    message = message.Length > 500 ? message.Substring(0, 500) + "…" : message;
                    throw new InvalidOperationException($"{DisplayName} failed (exit code {process.ExitCode}). " +
                                                        (message.Length > 0 ? message : "Is it signed in? Run it once in a terminal to check."));
                }

                return answer;
            }
        }

        /// <summary>Stops the process and, on Windows, the processes it started (e.g. node behind a .cmd script).</summary>
        internal static void KillTree(Process process)
        {
            try
            {
                if (process.HasExited)
                    return;

                if (Application.platform == RuntimePlatform.WindowsEditor)
                {
                    using var taskKill = Process.Start(new ProcessStartInfo("taskkill", $"/T /F /PID {process.Id}")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                    });
                    taskKill?.WaitForExit(5000);
                }

                if (!process.HasExited)
                    process.Kill();
            }
            catch (Exception e) when (e is InvalidOperationException || e is Win32Exception)
            {
                // It already exited.
            }
        }

        private static string FindExecutable(string command)
        {
            var extensions = Application.platform == RuntimePlatform.WindowsEditor
                ? new[] { ".exe", ".cmd", ".bat" }
                : new[] { "" };

            foreach (var folder in SearchFolders())
            foreach (var extension in extensions)
            {
                try
                {
                    var path = Path.Combine(folder, command + extension);

                    if (File.Exists(path))
                        return path;
                }
                catch (ArgumentException)
                {
                    // A malformed PATH entry.
                }
            }

            return null;
        }

        // PATH, plus the usual install folders, which Unity's PATH often lacks (especially on macOS).
        private static IEnumerable<string> SearchFolders()
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;

            var extra = new List<string>
            {
                Path.Combine(home, ".local", "bin"),
                Path.Combine(home, ".claude", "local"),
                Path.Combine(home, ".npm-global", "bin"),
                Path.Combine(home, ".bun", "bin"),
                Path.Combine(home, ".volta", "bin"),
            };

            if (Application.platform == RuntimePlatform.WindowsEditor)
            {
                extra.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm"));
            }
            else
            {
                extra.Add("/opt/homebrew/bin");
                extra.Add("/usr/local/bin");
            }

            return path.Split(Path.PathSeparator)
                .Concat(extra)
                .Where(folder => !string.IsNullOrWhiteSpace(folder))
                .Distinct(StringComparer.OrdinalIgnoreCase);
        }
    }
}
