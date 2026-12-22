# Airlift working and release flows

## Scope and defaults

This repository is Airlift by Fezcode, a cross-platform app manager built on
C# / .NET 10 / Avalonia 12 / SQLite, with a shared `Airlift.Core` library, an
`Airlift.Desktop` GUI, and an `airlift-cli` companion. The React/Vite tree
(`src/`, `index.html`, `package.json`) is the original browser design reference
and is **not** part of a release; its `package.json` version is unrelated to the
app version and must not be bumped during RELEASE.

Preserve existing changes when working in a dirty checkout. Build scripts live at
the repository root; Forge is the sibling `../Forge` project. clockt is a
reference implementation of these flows, not Airlift's release target.

## Commit messages

Use a normal commit title and body only. Do not add `Co-Authored-By` trailers or
AI/assistant attribution (including Claude or Codex) to commits or release notes.
For multiline messages or messages containing quotes, write a temporary UTF-8
message file and use `git commit -F <file>`. Check the exit code and verify the
resulting commit before tagging; PowerShell 5.1 can split inline quoted messages.

## Version sources of truth

`native/Directory.Build.props` `<Version>` is the single source of truth. It
stamps every assembly Airlift ships, and `Airlift.Core.AppVersion` reads that
stamp at runtime, so the CLI help banner, both `--version`/`-v` outputs, the
GitHub `Airlift/x.y.z` User-Agent and the desktop About card all follow it.
Never hardcode a version in C#; use `AppVersion.Current`, `AppVersion.Display`
(`Airlift x.y.z`) or `AppVersion.UserAgent` (`Airlift/x.y.z`).

Three build inputs cannot read an assembly, so `version.ps1` synchronizes them:
the `forge.toml` `[app] version`, and the installer filename / title in
`README.md` and `native/README.md`.

```powershell
.\version.ps1                  # report every location + consistency
.\version.ps1 -Bump patch      # 0.2.2 -> 0.2.3 everywhere, then verify
.\version.ps1 -Set 0.3.0       # set an exact version, then verify
.\version.ps1 -Bump minor -DryRun
```

The script exits non-zero on any mismatch or missing location, so it is safe to
gate a release on. Edit versions through it rather than by hand, and read its
report rather than trusting the edit. Do not rewrite version numbers inside
`src/data/catalog.json`; those belong to the catalogued third-party apps, not to
Airlift.

## RELEASE workflow

Only an explicit request to **RELEASE** triggers the complete publishing flow.
Ordinary fixes, builds, and installer requests do not imply a version bump,
commit, push, tag, or GitHub release. When RELEASE is requested, perform these
steps in order and stop/report any failure before proceeding:

1. Run `./version.ps1 -Bump patch` by default, or `-Set x.y.z` for a requested
   version. Clarify conflicting/ambiguous version instructions. The script keeps
   `native/Directory.Build.props`, `forge.toml` and both READMEs synchronized;
   the assemblies and every version string in the app follow the props value
   through `Airlift.Core.AppVersion`. Run `./version.ps1` to verify.
2. Run `./build.ps1 -Test -Publish` to build, test, and publish the self-contained
   desktop and CLI executables into `dist/win-x64`. Do not skip tests
   for a release. Replacing this output closes any running Airlift window using
   it; report that effect and respect authorization already given.
3. Run `./build-installer.ps1 -SkipBuild` immediately afterward. Forge requires
   the sibling `../Forge/build/forge.exe`, produced by `gobake build` in Forge.
   Verify `dist/installer/Airlift-Setup-<version>.exe` exists, matches the
   new version, and surface that exact path for testing. During RELEASE, launch
   this new Setup executable for the user to install/test; an existing installed
   copy stays old until Setup is run. Keep the wizard's "Open Airlift" finish
   option enabled rather than restarting the old installed executable. Honor any
   requested test gate.
4. Review and commit the intended changes without attribution, using a message
   file. Verify the commit landed and record its hash before the next steps.
5. Push the commit to Airlift's configured remote/release branch (normally
   `origin main`). Inspect `git remote -v` and the branch first. This working copy
   publishes to `https://github.com/fezcode/Airlift` — if `.git` or a remote is missing, confirm
   the destination before publishing. Never borrow clockt's remote,
   or force-push.
6. Create the matching `vX.Y.Z` tag on the verified commit, push it, and create a
   GitHub release with `gh release create vX.Y.Z`, attaching only the matching
   `dist/installer/Airlift-Setup-X.Y.Z.exe` installer asset. Use title
   `Airlift vX.Y.Z`; notes start with `## Airlift vX.Y.Z`, followed by
   `### ✨ <feature>` sections and bullets. Supply notes through `--notes-file`
   to avoid PowerShell multiline argument splitting. Verify the published asset.

## Build and installer maintenance

- All distributable builds live under `dist/<runtime>/desktop` and
  `dist/<runtime>/cli`; Windows installers live in `dist/installer` as
  `Airlift-Setup-<version>.exe`, matching the other Fezcode apps. Keep Forge,
  build scripts and both READMEs consistent with this layout.
- `artifacts` is for test fixtures, screenshots and the browser design preview.
  Vite must write to `artifacts/web-preview`, never `dist`: its output cleanup
  must not remove desktop builds or installers. Never clean the whole `dist`
  directory or delete previous installers as part of a build.
- Keep `forge.toml` on the Mica wizard theme, using Airlift's icon and identity.
- Keep the six wizard steps in order: welcome, license, folder, shortcuts,
  install, finish. Use `LICENSE.txt` for the MIT agreement, offer optional
  Desktop and Start Menu shortcuts, and keep Open Airlift selected on Finish.
  Include `LICENSE.txt` beside both published executables.
- Preserve the stable Forge ID `com.fezcode.airlift`; Forge detects installations
  through its automatically generated Windows uninstall record. Also maintain
  clockt-style HKCU `Software\fezcode\Airlift` InstallDir and Version values,
  using `${app.version}` for the version, and publish `airlift.ico` for shortcuts.
- Packaging must verify the embedded manifest and theme, not only the source
  TOML or EXE timestamp. Run `scripts/test-forge.ps1` after installer changes;
  it derives a disposable install/upgrade/uninstall fixture from Airlift's manifest
  and checks registry, shortcuts, custom paths, CLI files and settings retention.
  Run Windows installation checks and launch Setup in the normal user context,
  outside any development sandbox that hides the user's registry or AppData.
  A successful diagnostic is not a substitute for checking the visible wizard.
- Publish self-contained folders with `PublishSingleFile=false`. DLLs, native
  libraries, `.deps.json` and `.runtimeconfig.json` must remain alongside their
  executable; never distribute only the apphost EXE. Forge uses `[[dirs]]` to
  install the desktop folder at `${INSTALLDIR}` and the CLI folder at
  `${INSTALLDIR}/cli`. Keep shortcuts and the finish-page launch on the desktop
  executable. Validate both folders before creating Setup.
- Ship both the desktop app and `airlift-cli.exe`; the installer's file list must
  stay in step with the publish outputs `build.ps1` produces.
- Preserve user data under `%LOCALAPPDATA%/Fezcode/Airlift` unless the user
  chooses the installer's option to remove settings/data.
- Fail on inconsistent versions, failed tests/publishing, missing payload, or
  non-GUI Setup executables. Never report an old installer as a new success.
- Check the GUI Forge process exit code with `Start-Process -Wait -PassThru`.
  Quote arguments containing spaces and keep background build processes hidden.
- Scope build cleanup and process shutdown to this repository's `dist`
  output; preserve other installations, release installers, and unrelated files.
- There is no build CI. (The only GitHub Action is the release index; see
  "Release index and app notifications".) Airlift is built and released from this machine, so
  `./build.ps1 -Test -Publish` is the only gate before a release and its tests
  must pass. That gate covers the host runtime alone: `win-x64` builds are the
  only ones exercised, so a change touching `linux-x64` or `osx-arm64` has to be
  built for those runtimes deliberately with `-Runtime`.

These flows are adapted from clockt's `AGENTS.md`.

## Airlift self-updates and layout

- Silent installation is an explicit choice in the review, for Windows installs
  and updates: unticked for a single app, ticked when reviewing several (including
  Update all), and `--silent` in the CLI. Never install silently without that
  review or flag, never turn an update of a missing app into a fresh install, and
  never downgrade. Airlift's own silent self-update stays unticked.
- Recheck installed state immediately before launch. Updates pass the detected
  installation directory to Forge, whose silent default may differ from the user's
  custom folder; new apps use their installer's default folder.
- In a batch, ask about running apps before any work starts, run one app at a time,
  continue after a failure and end with a summary. An app without a published
  checksum starts unticked; ticking it is the consent for that app alone.
  Keep the normal setup wizard available and preserve checksum verification.
- Silent Airlift self-updates require Forge's `silent-update-handoff-v1` bundle
  capability: `--wait-pid`, `--update-only`, and `--launch-after-install` allow a
  clean shutdown before replacing files and restart only after successful setup.
  Rebuild sibling Forge after runtime changes; do not package an older runtime.
- Inventory reconciliation must use the package operation lock so an old
  registry snapshot cannot overwrite a completed update. Refresh when returning
  to Airlift and after operations; version labels and update counts use that state.
- Installer cleanup is an explicit user action in Settings and Downloads. Delete
  only verified Forge installers in Airlift's download cache whose embedded
  identity matches the app and whose version is older than its installed version.
  Include Airlift itself; keep current/newer versions, unknown files, partial
  downloads, active operations and linked paths. Recheck eligibility under the
  package operation lock after the user reviews the cleanup preview. Never sweep
  general Windows temp folders, user settings, or `dist/installer` with this action.
- Sidebar navigation must scroll within its grid row at short window heights.
  Keep Settings/profile in a separate footer and verify navigation remains reachable.
- Airlift tracks its own stable releases from `fezcode/Airlift`, separately from
  the managed app catalog. Compare against `AppVersion.Current`, not an installed
  registry entry, when showing an available update.
- Windows x64 self-updates use `Airlift-Setup-<version>.exe`. Verify the digest
  (or collect explicit consent when absent) and Forge identity/version/architecture
  before launching. Reject downgrades against an existing installation. Close
  Airlift only after Setup starts; keep the app open on cancellation or failure.
  Other platforms offer release downloads until their installer mapping exists.
- Colour belongs to a palette role, never a literal. `Airlift.Desktop/Theme.cs` holds one
  `Palette` per theme; XAML reads `{DynamicResource Airlift.<Role>}` and C# reads
  `Themes.Brush(p => p.<Role>)`. Adding a theme means adding a `Palette` and listing it in
  `Themes.All`: every role is `required`, so an incomplete palette will not compile, and the
  settings page builds its tiles from that list. Publish the palette before any control is
  styled. Colour built in code is resolved once, so anything outside `Render` must be rebuilt
  when the palette changes. Danger and the close button stay the same in every theme, and each
  catalogued app keeps its own colour.
- Measure app cards using their actual available panel width. Do not derive card
  widths from window dimensions; scrollbars, borders and padding can force an
  unintended wrap. Keep resize/filter coverage in the native layout tests.

## Release index and app notifications

Airlift learns every app's releases, its own included, from **one file**:
`release.json` at the root of this repository, read from
`https://raw.githubusercontent.com/fezcode/Airlift/main/release.json`. The desktop
app and CLI never call the GitHub API per repository. Don't edit `release.json` by
hand. The `Release index` workflow (`.github/workflows/release-index.yml`) owns it:
it runs `scripts/release-index.mjs`, which rebuilds every entry from GitHub and commits
only when something changed.

- **Triggers.** A catalog app's release is published, unpublished, edited or deleted
  (the app notifies Airlift), Airlift's own release events, a push that changes the
  catalog or the builder, the manual "Run workflow" button, and a daily safety-net run.
- **Private or missing repositories** are written as `"available": false`. Airlift
  hides them from Discover, Collections and Sources and never reports them as errors.
  An installed copy stays in My library as "not publicly available". Once a repository
  goes public, the next run lists it automatically.
- **Every catalog app repository needs both of these.** Without them its releases reach
  Airlift only through the daily run:
  1. **The `AIRLIFT_DISPATCH_TOKEN` secret.** Store it with `scripts/set-notify-token.ps1`.
     It is the fine-grained token `airlift-notify`: only `fezcode/Airlift`,
     *Contents: Read and write*. Run the script in a real terminal, because it reads the
     token without echo, checks it against `fezcode/Airlift` and stores it in each
     repository.
  2. **The `.github/workflows/airlift.yml` workflow.** Add it with
     `scripts/install-notify-workflow.ps1`, which commits `scripts/airlift-notify.yml`
     through the GitHub API and skips repositories that are already current. GitHub runs
     a release workflow from the tagged commit, so `git pull` in the app's local copy
     before tagging its next release.
- **When an app joins the catalog** (`catalog:sync`), run both scripts for it:
  `.\scripts\set-notify-token.ps1 -Repository fezcode/<repo>`, then
  `.\scripts\install-notify-workflow.ps1 -Repository fezcode/<repo>`. Never paste the
  token into chat, a file or a command line.
- **When the token expires,** create a new one with the same settings and run
  `.\scripts\set-notify-token.ps1` for all repositories. Until then the daily run keeps
  the index at most a day behind.
- **Run the builder locally** with `node scripts/release-index.mjs`. Leave
  `GITHUB_TOKEN` unset: a personal `gh` token can read private repositories and would
  list apps the workflow cannot. Its tests run with `npm test`.
- **For desktop testing,** `AIRLIFT_RELEASE_INDEX` may point at a local `release.json`,
  which is read instead of the published one.

## Catalog icon maintenance

- App icons come from the `[app] icon` path in each catalogued sibling project's
  `forge.toml`. Use the actual source assets, not release screenshots or cached
  executable icons. Preserve each app's identity.
- Run `npm run icons:sync` (or `node scripts/sync-icons.mjs <workspace>`) to refresh
  every existing app's browser icon under `public/icons` and native PNG under
  `native/Airlift.Desktop/Assets/Icons`. The native export takes the largest
  PNG frame in an ICO. Missing/invalid assets fail the refresh instead of
  silently leaving stale desktop icons.
- An icon refresh must preserve catalog versions, descriptions, repositories,
  and other app metadata. `npm run catalog:sync` is a separate, broader import
  of sibling Forge manifests; it also refreshes both sets of icons.
- `catalog:sync` imports the sibling projects that invite Airlift in: a
  `properties.piml` holding `(airlift) true`. That marker, not the presence of a
  `forge.toml`, decides the shelf, and an invited project without a manifest
  fails the import. An invited project with no public GitHub repository yet is
  reported as waiting and left out until it is published. A new app also needs an `editorial` entry in
  `scripts/sync-catalog.mjs` — one of the six Discover categories, a tagline, a
  description and a colour of its own — and its Windows release asset must
  resolve through `PackageResolver`, which expects `<Name>-Setup-<version>.exe`.
- Rebuild and visually check the native catalog after an icon refresh. A
  maintenance build does not trigger RELEASE, a version bump, or publishing.
