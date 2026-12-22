# Airlift by Fezcode

A modern app manager for Windows, macOS, and Linux. Discover independent apps, follow their public GitHub releases, and manage your setup from one place.

Built with C# / .NET 10 / Avalonia 12 / SQLite, with GitHub release tracking, downloads, installation, removal, and a shared CLI core. The React prototype remains a design reference.

[GitHub](https://github.com/fezcode/Airlift) · [Releases](https://github.com/fezcode/Airlift/releases) · [Issues](https://github.com/fezcode/Airlift/issues)

## Run the native app

Open `dist/win-x64/desktop/Airlift.exe`, or install `dist/installer/Airlift-Setup-0.3.15.exe`. Both are built locally and include the .NET runtime. Builds use ordinary folders, not bundled executables: keep the DLLs and runtime files beside each EXE. The installer packages the complete desktop and CLI folders.

```powershell
.\build.ps1 -Test -Run             # Build, test, launch (requires .NET 10 SDK)
.\build.ps1 -Publish               # Self-contained desktop and CLI
.\build-installer.ps1 -SkipBuild   # Package published Windows outputs using Forge
```

The native app includes real installed-app discovery, stable/prerelease channels, background release checks while open, semantic version comparison, pins, resumable downloads, checksum/Forge validation, a persistent queue, collections, and setup preferences export/import. Windows installations use Forge's wizard for license/options, wait for completion, and verify the result. Uninstalls preserve personal settings. macOS/Linux package installation currently covers Typewriter's explicitly mapped portable archives; other package types remain unavailable until mapped.

Read the [native build, behavior and validation guide](native/README.md). The sections below describe only the original browser prototype.

## How Airlift learns about releases

Airlift reads one file, [`release.json`](release.json), which lists the recent releases of every catalog app and of Airlift itself. It never queries each app's repository, so GitHub's rate limits and private repositories no longer cause failed checks. The **Release index** GitHub Action rebuilds the file whenever an app's release changes, when the catalog changes, and once a day. Apps whose repository is private are hidden until it goes public.

**Every catalog app repository needs two things** so its releases reach Airlift within minutes:

1. **The `AIRLIFT_DISPATCH_TOKEN` secret.** It is a fine-grained token limited to `fezcode/Airlift` with *Contents: Read and write*. Store it in your own terminal:
   ```powershell
   .\scripts\set-notify-token.ps1                              # every catalog repository
   .\scripts\set-notify-token.ps1 -Repository fezcode/NewApp   # one new repository
   ```
2. **The `.github/workflows/airlift.yml` workflow**, which notifies Airlift on each release:
   ```powershell
   .\scripts\install-notify-workflow.ps1 -DryRun                     # see what would change
   .\scripts\install-notify-workflow.ps1 -Repository fezcode/NewApp  # add it to one repository
   ```
   Run `git pull` in the app's local copy before its next release tag. GitHub runs the workflow from the tagged commit.

**When a new app joins the catalog, run both commands for its repository.** When the token expires, create a new one with the same settings and run `set-notify-token.ps1` again.

## Update Airlift

Open **Settings → Check for Airlift updates**, or use Airlift's card on the **Updates** page. Startup and background checks also track stable releases from `fezcode/Airlift`. Available updates show the new version and Markdown release notes before you proceed.

On Windows x64, Airlift downloads the matching Forge Setup, verifies its published digest (or requests explicit consent when none is published), and checks its embedded app identity, version, and architecture. Airlift closes only after Setup opens successfully; Setup installs the new version and offers to launch it. Installed copies can also select **Install this update silently and reopen Airlift**: a compatible Forge installer waits for Airlift to exit, updates the existing folder, and restarts it after success. A portable copy uses the normal wizard. Other platforms link to the release downloads until a native update installer is available. No published release is reported as unavailable, never as “up to date.”

## Install and update apps

**Get** and **Update** on an app card go straight to the confirmation; the app's name or icon opens its details. **Select** on Discover, My library and Updates chooses several apps at once, and **Update all** on the Updates page takes every available update. Apps that are up to date or pinned cannot be selected.

One review lists the chosen apps with their versions and sizes. **Install silently** skips the setup wizards, accepts each app's license and uses its default options: new apps go in their default folder and updates stay where they are. It is ticked for several apps and unticked for one. Apps without a published checksum are marked and start unticked. Running apps are asked about before anything starts, then apps install one at a time; a failure does not stop the rest, and a summary shows how each one ended. Windows may still ask for permission for apps that install to Program Files.

The CLI equivalents are `airlift-cli install <app> --silent` and `airlift-cli update <app> --silent`.

Use **Settings → Installer cache → Clear old installers**, also available in Downloads, to review and remove cached Forge installers older than the installed versions of your apps, including Airlift. Current and newer installers, unfinished downloads, unknown files and active operations are kept. Cleanup affects only Airlift's download cache.

## Run the browser design reference

```powershell
npm install
npm run dev
```

Open http://127.0.0.1:1420. If the global npm wrapper on this machine fails, use `& 'C:\Program Files\nodejs\npm.cmd' run dev`.

```powershell
npm run catalog:sync  # Reimport sibling projects' Forge manifests and icons
npm run icons:sync    # Refresh browser + native icons only, preserving catalog metadata
npm run build        # TypeScript check + production bundle
npm test             # GitHub release validation tests (Node 22.18+)
```

A sibling project joins the catalog by inviting Airlift in: a `properties.piml` at its root holding `(airlift) true`. Projects without that line are left alone whatever their Forge manifest says, and an invited project with no manifest fails the import rather than quietly dropping out of it. An invited project that has no public GitHub repository yet is named as waiting and skipped, since Airlift follows public releases; it joins the catalog on the next sync after it is published.

The checked-in catalog and icons make the preview portable; Workhammer is needed only when reimporting. To import another directory, run `node scripts/sync-catalog.mjs <directory>`. For icons only, run `node scripts/sync-icons.mjs <directory>`; it reads each existing app's Forge icon and exports its largest PNG frame for the desktop. The browser build writes to `artifacts/web-preview`, keeping its cleanup separate from the native builds and installers in `dist`.

## Explore the browser prototype

- Discover: search, categories, Windows/macOS/Linux package filters, grid/list, app details.
- My library: simulated installs, version pinning, update and uninstall actions.
- Downloads: simulated queue, pause/resume/cancel, completion history.
- Collections: three curated bundles with batch preview installs.
- Sources: **real**, manual GitHub stable release checks and direct download links for the catalog repositories, including osXos; no credentials required.
- Settings: update policy preference, sample installed versions for testing the update flow, preview reset.
- Ctrl+K / Cmd+K focuses search. Dialogs support Escape, focus trapping, and keyboard navigation.

**Browser-only boundaries:** lifecycle actions are simulated and stored in localStorage. Native Airlift performs actual operations. GitHub asset links in the browser are real. Local manifest versions may be newer than published releases. Browser fonts use Google Fonts with system fallbacks; the native app bundles DM Sans and Manrope with their open-source licenses.

Read [the product and technical design](docs/architecture.md) for the desktop plan, release contract, and proposed Forge additions.

## License

Airlift is released under the [MIT License](LICENSE.txt). Bundled dependencies retain their own licenses.


