# **EASY BUILDER**

## **Overview**
EASY BUILDER is a lightweight automation tool that streamlines the Unity build workflow.
Instead of manually changing settings for every build, you pick the version and profiles in one window. The tool applies each profile, builds it, and puts your project settings back afterwards.

This removes repetitive manual work, reduces mistakes, and makes managing multiple environments or configurations significantly easier.

Supported targets: **Android** (APK, split APKs, AAB, exported Gradle project) and **iOS** (Xcode project).
Supports Unity 2022.3 and Unity 6.

---

## **Installation**
Install Easy Builder in one of these two ways. Don't use both in the same project.

### **Option 1: `.unitypackage` from Releases**
1. Download the latest `.unitypackage` from the [Releases page](https://github.com/salehb02/EasyBuilder/releases).
2. In Unity, choose **Assets → Import Package → Custom Package…** and select the downloaded file.
3. Keep everything selected and click **Import**.

The files are copied into `Assets/EasyBuilder`, where you can edit them. To update, import a newer release over them.

### **Option 2: Git URL (Package Manager)**
Requires [Git](https://git-scm.com/downloads) installed and on your `PATH`.

1. In Unity, open **Window → Package Manager**.
2. Click **+** → **Add package from git URL…**
3. Paste this URL and click **Add**:
   ```
   https://github.com/salehb02/EasyBuilder.git?path=/Assets/EasyBuilder
   ```

Or add it to `Packages/manifest.json` yourself:
```json
{
  "dependencies": {
    "com.salehb02.easybuilder": "https://github.com/salehb02/EasyBuilder.git?path=/Assets/EasyBuilder"
  }
}
```

To pin a specific version, add a release tag to the end of the URL, for example `…?path=/Assets/EasyBuilder#v2.5`. Without a tag you get the latest commit on the default branch; to update, click **Update** in the Package Manager, or remove and re-add the package.

Files installed through the Package Manager are read-only, including the sample profile and keystore. Create your own profiles with **Create → Easy Builder → New Base Profile** and keystores with **Create → Easy Builder → New Keystore Profile**, or use **Add Profile ▾ → New Profile…**, **New…** next to the keystore field and **New Version** in the window. New versions are saved in `Assets/Versions` (or next to your existing ones).

### **Optional setup**
- **Addressables** and **External Dependency Manager (EDM4U)** are detected automatically; see [Addressables and EDM4U](#addressables-and-edm4u).
- To generate changelogs with AI, install Unity's **AI Assistant** package or the **Claude Code**, **Codex** or **Gemini** command-line tool; see [Auto Generate](#auto-generate).
- If your own editor scripts that use Easy Builder (custom profiles, strip steps, post-build actions, build callbacks) live in an assembly definition, add a reference to `EasyBuilder.Editor`.

---

## **How to Open**
**Tools → DevDude → Easy Builder**

---

## **Features**
- One build per profile, in one click
- Settings are checked before anything is built, so a batch doesn't fail halfway through
- **Automatic revert:** what a profile changes is put back after every build, including failed and canceled ones; see [What gets put back after a build](#what-gets-put-back-after-a-build)
- One **version asset per release**, holding its version, build number and changelog notes; **New Version** creates the next patch, minor or major in one click
- Per-profile scene list and scripting defines; plugins and assemblies the defines exclude are left out of the build, and the build is checked for them
- Profile-based keystore selection, with passwords kept out of the asset
- Addressables content build and EDM4U Android dependency resolution, detected automatically
- A results window at the end with each build's size and build time, and buttons to show the builds and open the changelog; or open the folder automatically
- Changelog grouped by feat / fix / …, with detail levels, generation from git commits with an AI of your choice (Unity AI Assistant, Claude Code, Codex, Gemini), and an optional running `CHANGELOG.md`
- **Post-build actions:** your own code after each build or after the whole batch, such as uploading the builds or messaging your team
- **Strip profiles:** leave files, Android Gradle dependencies and manifest entries out of a profile's builds, and check each finished build for them
- Command-line entry points for CI

---

## **Profiles**
Profiles are `ScriptableObject` assets. Create one with **Create → Easy Builder → New Base Profile**.

### **Base profile settings**
- **Package Name**: application identifier (leave empty to keep the project's)
- **AAB Build** / **Split Architectures** (Android)
- **Override Title**: product name for this profile
- **Override Icon** (Android): adaptive, round and legacy icons. Every density is replaced; a texture left empty keeps the project's icon of that kind
- **Scenes**: scenes for this profile (leave empty to use the scenes enabled in Build Settings)
- **Extra Scripting Defines**: define symbols added for this profile's build only, see [Scripting defines](#scripting-defines)
- **Strip Profiles**: files, Android Gradle dependencies and manifest entries to leave out of this profile's builds, see [Strip profiles](#strip-profiles)

### **What gets put back after a build**
After every build, however it ended, Easy Builder puts back what the profile changed:
- **Player settings** that the profile and the keystore profile change: package name, product name, icons, AAB/split
  settings and the keystore.
- **Assets saved during the build.** Every asset file under `Assets/` that Unity saves while the profile is applied
  and built is written back byte for byte and reimported, so the editor shows the original values too: your own
  settings assets, the Addressables settings with their active profile, an SDK's settings asset (such as its game
  keys). Changes marked dirty but not saved yet are saved first, so they are caught too. Scenes are left out, since
  Unity would ask to reload the open one. So are files created or rewritten during the build: they belong to tools
  that work while building (EDM4U's local Maven repo and template backups, Firebase's generated activity,
  Addressables' `link.xml`), and putting back their in-between state would undo the tools' work.
- **Unity's custom Android build files** in `Assets/Plugins/Android`: `mainTemplate.gradle`, `launcherTemplate.gradle`,
  `baseProjectTemplate.gradle`, `settingsTemplate.gradle`, `gradleTemplate.properties`, `AndroidManifest.xml`,
  `LauncherManifest.xml` and `proguard-user.txt`. One that didn't exist before the build is deleted again. This also
  undoes what the Android dependency resolve wrote into them for the build; Easy Builder resolves again before the
  next one.
- **What its strip profiles changed:** files moved out of the project come back, and the steps are undone.
- **Assets and files tracked** with `TrackAsset` and `TrackFile` by a [custom profile](#custom-profiles) or a
  [strip step](#your-own-steps).

The Console lists each file that was put back, so you can see what a profile changed. Anything else a custom profile
changes, it tracks or undoes itself; see [Custom profiles](#custom-profiles).

### **Scripting defines**
A profile's **Extra Scripting Defines** are added to the project's defines for its build only. They leave out:
- **Code behind `#if`** in the player's scripts.
- **Assemblies and native plugins** whose **Define Constraints** exclude them. Unity checks a native plugin's Define
  Constraints (in its import settings) against the project's scripting defines, not a build's extra defines, so Easy
  Builder checks them against the profile's defines too: an Android library constrained to `!GOOGLE_PLAY` isn't
  packed into the builds of profiles that define `GOOGLE_PLAY`. This only leaves plugins out; one that needs a define
  only a profile adds stays excluded, as Unity also checks the project's defines. It applies while the player is
  built, not during the Addressables content build, which compiles the player scripts without the profile's defines.

After each build, Easy Builder checks the build for the assemblies and plugins its defines left out, the same way as
for [strip profiles](#checking-that-it-works). A failed check fails the build, except when the profile has strip
profiles and all of them have **Fail Build When Check Fails** off.

A project scripting define can't be removed for one build: changing Player Settings defines recompiles the editor.

#### **Check Player Scripts**
The editor never compiles code behind a define only a profile adds (`#if STORE_GOOGLE`), so a mistake there shows up
only when that profile is built. **Check Player Scripts**, in the profile's **Build** section or its context menu,
compiles the player scripts for the active build target with the profile's defines, without building, and lists any
errors in the Console. It takes seconds. On CI, run it before building; see [Command Line / CI](#command-line--ci).

#### **Defines in build callbacks**
Defines reach the player's scripts only: editor code, including Unity's build callbacks, is compiled without them, so
`#if` can't tell which profile is building. For the usual cases (an SDK's Gradle dependencies, manifest entries,
plugins or files), use a [strip profile](#strip-profiles), which also checks the build afterwards. For anything else,
ask `BuildRunner` while Easy Builder builds a profile:

- `BuildRunner.ActiveProfile`: the profile being built, from just before it is applied until after it is reverted;
  `null` at any other time.
- `BuildRunner.IsDefineActive("GOOGLE_PLAY")`: whether that profile adds the define.
- `BuildRunner.ActiveScriptingDefines`: all of its extra defines.

```csharp
using EasyBuilder;
using UnityEditor.Android;

// Edits the Gradle project of the profiles that define GOOGLE_PLAY.
public class GooglePlayGradleCleanup : IPostGenerateGradleAndroidProject
{
    public int callbackOrder => 100;

    public void OnPostGenerateGradleAndroidProject(string unityLibraryPath)
    {
        if (!BuildRunner.IsDefineActive("GOOGLE_PLAY"))
            return;

        // edit unityLibraryPath/build.gradle, the manifest...
    }
}
```

### **Custom profiles**
Inherit from `BaseBuildProfileSO` (namespace `EasyBuilder`) to change your own settings for a profile's builds. To
leave something out of a build and check the build for it, write a [strip step](#your-own-steps) instead.

```csharp
using EasyBuilder;
using UnityEditor;
using UnityEngine;

[CreateAssetMenu(menuName = "Easy Builder/My Profile")]
public class MyProfileSO : BaseBuildProfileSO
{
    [SerializeField] private MyGameSettings settings;

    public override void ApplyProfile()
    {
        base.ApplyProfile(); // call first: it applies the package name, title, icons and so on

        // Saved assets and the Gradle templates are put back after the build on their own.
        // Register anything else before you change it; Easy Builder puts it back after the build.
        TrackFile("Assets/StreamingAssets/config.json");

        // apply your changes, for example:
        settings.environment = "Production";
        EditorUtility.SetDirty(settings);
    }

    public override void RevertProfile()
    {
        // undo any changes you didn't track
        base.RevertProfile();
    }

    // Optional: change the build options, e.g. options.options |= BuildOptions.CompressWithLz4;
    public override void ConfigureBuildOptions(ref BuildPlayerOptions options) => base.ConfigureBuildOptions(ref options);
}
```

Most changes are put back on their own (see [What gets put back after a build](#what-gets-put-back-after-a-build)).
For anything else, call `TrackAsset` or `TrackFile` in `ApplyProfile` before making the change. `TrackAsset` records
an asset's in-memory state and its file, for a change you don't mark dirty; `TrackFile` records any file by path (files
you write yourself, files in an `.androidlib` folder, files outside `Assets`). After `RevertProfile`, Easy Builder
restores the assets, saves, and then writes the original bytes back, so the tracked files end up exactly as they were (a
file that didn't exist is deleted again). They are only recorded while Easy Builder builds the profile. An asset the
profile creates is kept unless you track its path first; anything else you undo yourself in `RevertProfile`.

Override `Validate(BuildTarget, List<string>)` to report problems before the batch starts.

---

## **Strip profiles**
A strip profile leaves things out of a build: an SDK a store doesn't allow, a test file, a debug tool. Create one with
**Create → Easy Builder → New Strip Profile**, add its steps, and assign it to build profiles (**Strip Profiles**, in
their **Build** section). A build profile can have several, e.g. "No Iranian SDKs" and "No ads". Everything a strip
profile changes is put back after the build, also when the build fails. To leave code out, use the build profile's
[Extra Scripting Defines](#scripting-defines).

| Step | What it leaves out |
|---|---|
| **Exclude Files** | Any files or folders. Plugins (`.aar`, `.jar`, `.so`, `.dll`, `.framework`, `.androidlib`…) are left out through their import settings and stay in place. Any other asset is moved out of the project for the build and moved back afterwards. |
| **Android Gradle Dependencies** | Dependency lines containing the given texts (e.g. `ir.metrix`), in the Gradle project Unity generates, so also the ones EDM4U writes into `mainTemplate.gradle` on every build. **Exclude Modules** keeps `group` or `group:module` out even when another library brings it in. |
| **Android Manifest Entries** | Permissions, activities, services, receivers, providers, meta-data and features, from any manifest: they are removed with `tools:node="remove"` when Gradle merges the manifests. |
| **Build Must Not Contain** | Nothing: it only lists what the finished build must not contain (Java packages, files, manifest texts, assemblies), for what the other steps can't check on their own. |

**Exclude Files in detail.** An asset is in a build when it is in `StreamingAssets` or a `Resources` folder, when a
build scene uses it, or when it is an Addressable. Moved out, it is in none of them; things that use it see a missing
reference in that build. An Addressable is taken out of its group for the content build too. The files wait in
`Library/EasyBuilder/StrippedFiles` with their `.meta` files and come back with the same GUID; if the editor stops
during a build, the next start moves them back. Scripts can't be left out file by file (moving one would recompile the
editor in the middle of the build): put them behind a define or in an assembly definition with a Define Constraint.

**The Gradle project.** Unity can reuse the Gradle project of the previous build, so each file a step edits keeps its
original text in a comment at its end, and every Android build first puts back what an earlier build stripped, also a
build made outside Easy Builder.

### **Checking that it works**
The strip profile's inspector has two checks:

- **Preview**: what the steps would do if you built now, without changing anything. Gradle dependencies and manifest
  entries are compared with the last Android build's Gradle project; files are listed with how they reach the build.
- **Verify Build…**: checks an APK, AAB or build folder (split APKs, an exported Gradle project or an Xcode project).

After each build, Easy Builder checks the build file the same way, for what the profile's strip profiles and
[scripting defines](#scripting-defines) left out: no code of a left-out Android library (its Java packages are read
from the plugin), no left-out native library, assembly or manifest entry, no moved-out asset in Unity's build report or
in StreamingAssets. When a minified build renamed classes, the mapping file Unity writes next to it
(`<build>_mapping.txt`) is read too. The results are in the Console and in the build summary; with **Fail Build When
Check Fails** (on by default) a failed check fails the build and stops the batch. "Not checked" means the build has
nothing to check against, such as Java code in an exported Gradle project. To check a build file on CI, see
[Command Line / CI](#command-line--ci).

### **Your own steps**
Subclass `StripStep` in any editor assembly; it appears in the strip profile's **Add Step** menu, under Custom. Mark it
`[Serializable]` and keep a parameterless constructor; its `[SerializeField]` fields are drawn in the inspector. To
change settings for a build without leaving anything out, write a [custom profile](#custom-profiles) instead.

```csharp
using System;
using EasyBuilder;
using UnityEngine;

[Serializable]
public class RemovePermissionStep : StripStep
{
    [SerializeField] private string permission = "com.google.android.gms.permission.AD_ID";

    public override string Help => "Removes one permission from the Android manifest.";

    public override void EditAndroidProject(AndroidGradleProject project) =>
        project.LauncherManifest.AddRemoveEntry("uses-permission", permission);

    public override void AddChecks(StripCheckList checks) => checks.NoManifestText(permission);
}
```

A step can also change the project for the build and undo it (`Apply`, `Revert`, with the context's `TrackAsset`,
`ExcludePlugin` and `MoveOutOfProject`), and say what it would do (`Preview`).

### **Limits**
- The Addressables content is built without the build's extra defines. Keep serialized fields out of `#if`.
- Java code is checked by package name. A library that shares a package with one the app keeps can't be told apart;
  packages many libraries bundle (`androidx`, `kotlin`, `com.google`…) aren't checked.

---

## **Post-build actions**
To do something automatically after building, such as uploading, copying or installing the builds, or sending them
and the changelog to your team, implement `IPostProfileBuild` (after each profile's build) or `IPostBatchBuild`
(once after the whole batch) in an editor script. Easy Builder finds the class on its own, both in the window and on
CI, so there's nothing to register:

```csharp
using System.Collections.Generic;
using EasyBuilder;
using UnityEditor.Build.Reporting;
using UnityEngine;

public class MyPostBuildActions : IPostProfileBuild, IPostBatchBuild
{
    public int callbackOrder => 0; // when there are several actions, lower runs first

    // After each profile's build.
    public void OnPostProfileBuild(BuildRunner.ProfileResult result)
    {
        if (result.Result != BuildResult.Succeeded)
            return;

        Debug.Log($"{result.ProfileName}: {result.OutputPath}");
        // upload or install result.OutputPath...
    }

    // Once, after the whole batch.
    public void OnPostBatchBuild(BuildRunner.Request request, IReadOnlyList<BuildRunner.ProfileResult> results)
    {
        // send the builds and request.WrittenChangelogPath to your team...
    }
}
```

- **After each profile** runs once Easy Builder is done with that profile: the build is on disk and the profile's
  changes are reverted. It also runs for a build that failed or was canceled, so check `result.Result`. The result
  has the profile (`Profile`, `ProfileName`), the build's `OutputPath` (a file, or a folder for split APKs and
  exported projects), `TotalSize`, `Duration` and the `Error`. The action's own time isn't counted in the build time,
  and what the action itself changes in the project is kept.
- **After the batch** runs once the project settings are restored and the changelog is written. `results` has the
  profiles that were built, in order (fewer than requested when the batch stopped early), and `request` has the
  `OutputFolder`, the `Version` and the changelog file (`WrittenChangelogPath`, or null).
- Easy Builder creates one instance of the class per batch, so a class that implements both can collect each profile's
  result and act on all of them at the end. It needs a constructor without parameters, and can't be a
  `ScriptableObject` or `MonoBehaviour`.
- If an action throws after a profile's build, that profile counts as failed with the action's error, and the batch
  stops. If an action throws after the batch, the error is logged. Either way, on CI Unity exits with code 1.
- Actions run in the editor, which waits for them to finish.

---

## **Multi-Profile Build**
The window builds every selected profile in order:
1. Apply the profile
2. Build it
3. Revert the profile's changes, and put back the files it changed (see [What gets put back after a build](#what-gets-put-back-after-a-build))
4. Run your [post-build actions](#post-build-actions)

The batch stops at the first failed or canceled build. All builds go into the folder you pick, named
`<package>_v<version>_<build number>_<profile name>` (`.apk` or `.aab` for single-file Android builds; split APKs, exported Gradle projects and Xcode projects are folders).

Split APKs are named after their folder plus the CPU architecture, for example `com.company.game_v1.2_7_Production/com.company.game_v1.2_7_Production.arm64-v8a.apk`, so APKs from different profiles and versions never share a name. (Unity itself names them after the product name.)

When the batch finishes, a results window lists every profile with its size and build time, and the error for one that failed. **Show** next to a build selects it in the file browser, and **Open** next to the changelog opens the changelog file. Turn on **Open Folder When Done** in the Output section to also show the build folder right away (when at least one build succeeded).

The size is the size of the APK, AAB or project folder that was written to disk. The build time covers the whole profile: applying it, resolving Android dependencies, building Addressables and building the player.

The profile selection is saved per user in `UserSettings/EasyBuilderSettings.asset`, which Unity's default `.gitignore` excludes.

---

## **Versions**
Each release is a **Version Profile** asset with three things: the **version** (e.g. `1.2.0`), the **build number**, and the **changelog notes** for that release. Keeping one asset per version means the notes of every release stay in your project and in version control. Every build uses one: on CI, pass it with `-ebVersionProfile`.

In the **Version** section of the window:
- **Release** picks the version to build, newest first. Its fields show right below it, so you edit the version, build number and notes in place. The asset's Inspector shows the same fields.
- **New Version ▾** creates the next version from the selected one: **Patch** (`1.2.0 → 1.2.1`), **Minor** (`→ 1.3.0`) or **Major** (`→ 2.0.0`), with the next build number (higher than any version so far, since stores reject a lower one) and empty notes. It is saved next to your other versions as `Version 1.2.1.asset` (`Assets/Versions` for the first one) and selected.
- With no versions yet, **New Version → From Player Settings** creates the first one from your current version and build number.
- **Select** shows the asset in the Project window. **+1** raises the build number, for another upload of the same version.

The selected version is written to Player Settings (version, Android version code and iOS build number) when you select or edit it, and again before building. One build number is used for both Android and iOS.

Which version is selected is saved per user, like the profile selection. On a machine with no selection, the newest version is selected.

---

## **Changelog**
Write what changed in the version's notes, one change per line. Start a line with its type to group it:

```
feat: New level select
fix(ui): Button overlap on small screens
perf: Faster loading
refactor!: New save format
  Old saves are migrated on first launch
Tweaked the tutorial text
```

After the batch, Easy Builder writes your notes, grouped and sorted, to `<product name>_Changelog_v<version>_<build number>.md` in the output folder (the product name from Player Settings, e.g. `My Game_Changelog_v1.2.0_46.md`):

| Group | Types | Shown from |
|---|---|---|
| Features | `feat` | Brief |
| Fixes | `fix` | Brief |
| Performance | `perf` | Normal |
| Changes | `refactor`, `change`, `improve`, `update`, `style`, `revert` | Normal |
| Documentation | `docs` | Detailed |
| Maintenance | `chore`, `build`, `ci`, `test`, `deps` | Detailed |
| Other | lines without a type | Brief |

- **Detail Level** (under **Options**) picks which groups are written. *Normal* also shows scopes (`ui:`), and *Detailed* also includes the indented detail lines. Breaking changes (`type!:`) are always listed.
- A markdown heading such as `## Fixes` puts the untagged lines under it into that group, so you can paste an existing changelog.
- The file ends with a **Builds** table: each profile that built, its file, size on disk and build time.
  ```markdown
  ## Builds

  | Profile | File | Size | Build Time |
  |---|---|---:|---:|
  | Production | `com.company.game_v1.2.0_46_Production.aab` | 45.3 MB | 3:12 |
  | Demo | `com.company.game_v1.2.0_46_Demo.aab` | 44.0 MB | 2:50 |
  ```
- The file is written whenever at least one profile builds. With no notes, it only has the Builds table.
- The notes are saved in the version asset. The detail level, language, Include Test Cases, history file, AI choice and timeout are the same for every version, and are saved per user in `UserSettings/EasyBuilderSettings.asset`, like the profile selection.

### **Auto Generate**
Pick an AI in the **AI** list under **Options** in the Version section, then click **Generate** next to the version's commit range. The list always shows every supported AI; one that isn't installed is marked *(not installed)*, with a note on how to install it, and can't be used until it is.

| AI | Installed when |
|---|---|
| Unity AI Assistant | The `com.unity.ai.assistant` package (2.19 or newer) is installed. Needs you to be signed in to Unity. |
| Claude Code | `claude` is installed (on the `PATH`, or in `~/.local/bin`). |
| Codex CLI | `codex` is installed. |
| Gemini CLI | `gemini` is installed. |

Command-line tools use your own login or API key, so sign in to them once in a terminal first. They run in the temp folder with their tools turned off, so they can't read or change your project.

To keep requests small and quick, Claude Code gets Easy Builder's short instructions in place of its own coding-assistant prompt and runs at low effort (a few seconds instead of about fifteen, for the same notes), and commit trailers such as `Co-authored-by` are left out. At the **Brief** and **Normal** levels (without test cases or instructions), commits of a type that level doesn't list, such as `docs:` and `chore:`, are left out unless they're breaking, and each commit's description is cut to its first three lines.

**Generate** reads the git commits in the version's **Commits** range (`From → To`, saved with the version) and asks the selected AI to write the notes at the selected detail level. The generated lines are sorted by type, in the order of the groups above (features, then fixes, performance, …), whatever order the commits were in. The notes describe what changed since the previous release, so a fix to a feature added in the same range is folded into that feature, and changes reverted within the range are left out. They name features and screens rather than classes or files, and only mark a change as breaking (`!`) when players or testers must know about it, such as saves being reset. You can replace your notes or add the generated ones below them; your own lines stay as they are. Review the notes before building.

Both fields take a commit hash, tag or branch, typed in or chosen with **▾** from the recent tags and commits. Both ends are included: From `a1b2c3d` and To `e4f5a6b` reads those two commits and everything between them.

- **From** empty: starts after the newest tag before To, leaving out the tagged commit since it belongs to the previous release (or takes the last 200 commits when there is no tag).
- **To** empty: ends at the current commit (HEAD).

For the notes of one release, leave From empty and set To to its tag (e.g. `v2.1`). Setting From to `v2.0` would also include the commit tagged `v2.0`.

**Instructions** (optional, saved with the version) tells the AI what you want from those commits, e.g. *Only the shop and inventory changes*, *Leave out the editor tools* or *Write it for testers*. The notes keep the usual one-change-per-line format, and the AI still only lists changes found in the commits.

**Include Test Cases** (under **Options**) is for the test team. When it's on, **Generate** also writes test cases into the version's **Test Cases** field: short checks a tester can do in the game, covering every change in the commits, including refactors and other internal changes that don't show in the notes but can break features. The changelog file then lists them after the notes as a checklist:

```markdown
## Test Cases

- [ ] Buy an item in the shop: coins go down and the item is in the inventory
- [ ] Open and close the settings menu several times: no stutter or missing buttons
```

You can edit them like the notes. They're only written to the changelog file next to the builds, never to the history file.

**Language** (under **Options**) switches between English and Persian (fa). In Persian, **Generate** writes the notes and test cases in Persian (keeping the `feat:` / `fix:` types in English, since Easy Builder sorts by them), and the changelog file's headings are Persian (`ویژگی‌های جدید`, `رفع اشکال‌ها`, `موارد تست`, `بیلدها`, …). The file is plain Markdown with no HTML; viewers such as GitHub, VS Code and Rider show each Persian line right to left on their own. In the history file, only this version's entry is in Persian; its `## v1.2.0 (build 46)` heading stays the same so rebuilding still replaces it.

While it runs, the button turns into **Cancel** and counts the seconds. **AI Timeout (s)** under **Options** (120 by default) stops waiting after that many seconds and stops the tool.

Generate is only available in the Editor (the window or the version's Inspector). On CI, the version's saved notes are used, or pass notes with `-ebChangelogFile`.

### **History file**
Set **History File** under **Options** (for example `CHANGELOG.md`, relative to the project folder) to also keep a running changelog. When every profile builds, an entry is added at the top:

```markdown
# Changelog

## v1.2.0 (build 42) - 2026-11-24

### Features

- New level select

### Fixes

- **ui:** Button overlap on small screens
```

Rebuilding the same version and build number replaces its entry instead of adding a second one. Nothing is added when a build fails or the notes are empty. On CI, set it with `-ebChangelogHistory` (see below).

---

## **Keystore**
Create a keystore profile with **Create → Easy Builder → New Keystore Profile** and select it in the window.
The asset stores only the keystore path and alias. Passwords are read from, in order:
1. The environment variables named in the profile (`EASYBUILDER_KEYSTORE_PASS` and `EASYBUILDER_KEYALIAS_PASS` by default), for CI
2. The passwords entered in the keystore profile's Inspector or in the window's **Signing** section (the same fields), which are saved in this machine's EditorPrefs

If no keystore profile is selected, the keystore set in Player Settings is used unchanged.

---

## **Command Line / CI**
Easy Builder has three entry points. Each exits Unity with code 0 when it succeeded, and 1 otherwise.

| Entry point | What it does |
|---|---|
| `EasyBuilder.BuildRunner.BuildFromCommandLine` | Builds the profiles. |
| `EasyBuilder.PlayerScriptsCheck.CheckFromCommandLine` | Compiles each profile's player scripts with its defines, without building. See [Check Player Scripts](#check-player-scripts). |
| `EasyBuilder.StripVerifier.VerifyFromCommandLine` | Checks a finished build for what strip profiles and defines leave out. See [Checking that it works](#checking-that-it-works). |

### **Build**
```
Unity -batchmode -quit -projectPath . -buildTarget Android ^
      -executeMethod EasyBuilder.BuildRunner.BuildFromCommandLine ^
      -ebVersionProfile "Assets/Versions/Version 1.2.0.asset" ^
      -ebProfiles "Assets/Profiles/Store.asset;Assets/Profiles/Demo.asset" ^
      -ebKeystore Assets/Profiles/Release.asset ^
      -ebOutput Builds
```
| Argument | |
|---|---|
| `-ebOutput <folder>` | Required. Where builds are written. |
| `-ebVersionProfile <path or GUID>` | The version to build: its version, build number and notes. Defaults to the window's selection, which CI machines usually don't have, so pass it there. |
| `-ebProfiles "<a>;<b>"` | Profile asset paths or GUIDs. Defaults to the window's selection. |
| `-ebKeystore <path or GUID>` | Keystore profile. Defaults to the window's selection. |
| `-ebSkipDependencyResolve` | Skips the EDM4U Android dependency resolve. |
| `-ebChangelogFile <path>` | Reads the changelog notes from a file instead of the version profile (relative to the project folder or absolute), for example one your pipeline generates from `git log`. |
| `-ebChangelogHistory <path>` | Running changelog to add this version to (relative to the project folder or absolute). Defaults to the window's setting. |
| `-ebChangelogDetail <level>` | `Brief`, `Normal` or `Detailed`. Defaults to the window's setting. |
| `-ebChangelogLanguage <en\|fa>` | Language of the changelog files' headings: `en` or `fa` (Persian). Defaults to the window's setting. |
| `-ebIncludeTestCases` | Lists the version profile's **Test Cases** after the notes in the changelog file, for the test team. Defaults to the window's **Include Test Cases**, which CI machines usually don't have, so pass it there. |

For example, to use the commit messages since the last tag as the notes (bash):
```bash
git log $(git describe --tags --abbrev=0)..HEAD --no-merges --pretty=format:"%s" > notes.md
Unity ... -executeMethod EasyBuilder.BuildRunner.BuildFromCommandLine -ebVersionProfile "Assets/Versions/Version 1.2.0.asset" -ebOutput Builds -ebChangelogFile notes.md -ebChangelogHistory CHANGELOG.md
```

The build fails when a profile fails or a [post-build action](#post-build-actions) throws.

### **Check player scripts**
Run it before building, to find errors in code behind a profile's defines in seconds:
```
Unity -batchmode -projectPath . -buildTarget Android ^
      -executeMethod EasyBuilder.PlayerScriptsCheck.CheckFromCommandLine ^
      -ebProfiles "Assets/Profiles/Store.asset;Assets/Profiles/Demo.asset"
```

### **Verify a build**
```
Unity -batchmode -projectPath . -buildTarget Android ^
      -executeMethod EasyBuilder.StripVerifier.VerifyFromCommandLine ^
      -ebStripProfiles "Assets/Profiles/GooglePlayStrip.asset" -ebBuildFile Builds/game.aab
```

`-ebStripProfiles` also takes build profiles: the build is checked for what their strip profiles and Extra Scripting
Defines leave out.

---

## **Addressables and EDM4U**
- **Addressables** (1.19.11 or newer) are detected automatically, so no define symbol is needed. Content is built before each profile, and *Build Addressables on Player Build* is switched off during the batch so it isn't built twice.
- **External Dependency Manager (EDM4U)** is detected automatically. Android dependencies are force-resolved before each Android build; turn off **Resolve Android Dependencies** in the window's Output section if you don't need it.

---

## **Upgrading**

### **From v2.4**
- On the command line, builds always use a version asset: `-ebVersion` and `-ebBuildNumber` are gone, so pass
  `-ebVersionProfile`. `-ebChangelog` is gone too: write the notes to a file and pass `-ebChangelogFile`. A build given
  a removed argument fails with a message saying what to use.
- `BuildRunner.IncrementBuildNumber` is gone: use the version's **+1**. `KeystoreProfileSO.ClearKeystore` is gone: set
  `PlayerSettings.Android.useCustomKeystore = false` yourself. The `IBuildProfile` interface is gone.
- The **New Sample Profile** menu item and the *Sample Build Profile SO* asset are gone. Profiles made with that menu
  item still load.
- Easy Builder puts back the Player Settings and what `TrackAsset` and `TrackFile` recorded once `RevertProfile` has
  run, instead of `base.RevertProfile()` doing it. They are only recorded while Easy Builder builds the profile, so
  calling `ApplyProfile` from your own code no longer records anything to put back.

### **From v2.1 and earlier**
- Notes written in the window before v2.2 move into the first version you create.

### **From v1.x**
- The classes are now in the `EasyBuilder` namespace; add `using EasyBuilder;` to your custom profiles.
- `RevertProfile` is now virtual. Override it to undo your own changes.
- Your profile selection is imported from `Assets/Plugins/buildProfile.txt` the first time you open the window. You can delete that file afterwards.
- Easy Builder no longer turns off the custom keystore when no keystore profile is selected.
- Keystore profiles that still hold passwords in the asset keep working, and the inspector offers to move the passwords out.
- The `ADDRESSABLE_ACTIVE` and `GOOGLE_PLAY_ACTIVE` define symbols are no longer needed.

---
