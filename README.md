# Vellocet Central

Vellocet Central installs and opens Vertex, Stereoform, Synthmesc and game SDKs.
Use **Open project…** to open a map or audio project. The **…** menu on each
installed app or SDK lets you reveal it in Finder or Explorer, copy its install
path, or choose **Uninstall…**. Uninstall removes the versions Central installed
for that package. Save projects outside installation folders before uninstalling.
**Updates** shows available releases and retry actions. While Central installs
or updates a package, progress stays above **Account**. Select the package there
to view it in **Updates**, where you can choose **×** to cancel.

In **Account**, choose **Sign in**. Use your Vellocet email code in the browser
if prompted, then compare the code shown in Central before approving the desktop.
The request expires in ten minutes. Central remembers the desktop for up to 30 days
using macOS Keychain or Windows Credential Manager. **Sign out** disconnects this
desktop. **Manage account** opens the website, where you can sign out all desktops.
The browser has its own session and may ask you to sign in again.

Choose **Activate license…** in Stereoform’s or Synthmesc’s **…** menu or under **Account → Licenses**.
Confirm the account shown in the dialog, enter your key and choose **Activate license**.
If a download prompted activation, Central resumes it.
Vertex is free to install and update without Steam or a Vellocet account.
Stereoform and Synthmesc each require a separate Vellocet license.
The Grimwar and ANEURISM IV
SDKs each require Steam ownership of the corresponding game. The Grimwar
Playtest SDK checks playtest ownership separately. Installed apps can open offline.

## Installation folders

Open Central to migrate installed apps automatically. Close any running apps
and audio workstations first. On macOS, find your apps in
`~/Applications/Vellocet`. Central keeps their files in
`~/Library/Application Support/Vellocet/Central/Apps`. On Windows, apps live in
`%LOCALAPPDATA%\Programs\Vellocet`. Each app keeps the same path across updates.
Keep projects and presets outside these folders.

Close your audio workstation before installing or updating Synthmesc.
Choose **Show VST3** to find the plug-in and rescan after installation.

- macOS uses `~/Library/Audio/Plug-Ins/VST3/Synthmesc.vst3`.
- On Windows, choose **Install for all users** for FL Studio and hosts that
  scan the system folder. For an existing installation, choose Synthmesc’s
  **… → Install system VST3…**. Approve the Windows copy to
  `%CommonProgramFiles%\VST3\Synthmesc.vst3`. Approve replacement of the
  shared files on each update. Uninstalling your user copy leaves the shared
  folder in place. Remove it separately if no other account needs it.
- For hosts that support a user installation, Windows also offers
  `%LOCALAPPDATA%\Programs\Common\VST3\Synthmesc.vst3`. Central removes its
  user link after verifying the system copy.

If you installed another copy manually, check which version your workstation
loads. Central leaves manual copies alone. To replace a manual copy in the
user folder, move it aside and choose **Check for updates**. If the system
copy was installed manually or a copy was interrupted, move that folder out
of the scan path before choosing **Install system VST3…** again.

Central keeps a link at each app’s former active path so existing shortcuts
continue to work. Use **Show in Finder** or **Show in Explorer** for new
shortcuts. The Extensions folder links to the selected SDKs. Central retains
versioned SDK files in Packages because existing maps refer to them directly.

In **Extensions**, choose **Manage SDK** beside a game to configure its engine
and installed game location. Completing setup prepares the writable compiler
cache and registers the game in Vertex. The launcher offers
map authoring and the standalone resource types supplied by the game SDK. Modders
do not create an engine project or copy package paths.

Create or open `.vxmap` maps in Vertex. **Play in Game** compiles the current map,
installs its add-on and launches the installed game. **Export add-on** creates a
package for distribution. Grimwar's public SDK contains no private gameplay source
and offers no game playback in Unity. Its developers instead connect the private
game checkout through Unity's **Tools → Vellocet → SDK → Open Vertex Map Editor…**, then use
**Save to Unity** and play in that editor.

These choices come from the game's profile and SDK connection. Studios can expose
an editor project publicly when their game permits it. Central lists installed game extensions. For a developer checkout, use `--sdk` to select a manifest or its containing directory and `--vertex` to select a local editor.

## Required Unity Editor

Grimwar and ANEURISM IV require **Unity 6000.6.8f1 exactly** for game development,
map compilation and Unity SDK content exports. Install that Editor through Unity
Hub with build support for the target platforms.

The [SDK version pin](packages/com.vellocet.sdk/Runtime/Constants.cs), all three
Unity package manifests and both games use this version. SDK compilation and
build commands check the exact Editor version; SDK export also validates that
package metadata agrees with the version pin and the running Editor.

Vellocet Central setup displays the engine version from the exported game
profile. After an Editor requirement changes, refresh the game's Vertex
developer connection and rebuild its SDK distribution so setup and the isolated
compiler receive the new profile and `ProjectVersion.txt`.

## Shared desktop UI

For desktop UI changes, use `development-plugin-for-avalonia` alongside `ui-ux-pro-max`
and follow the Avalonia version pinned in the project.

Vellocet Central pins `Vellocet.UI.Avalonia` 0.17.4 from `vendor/nuget`, matching
Vertex and Stereoform. `App.axaml` selects the Neutral accent preset for black-and-white controls. Black surfaces,
control states, system typography and form spacing belong to `vellocet-ui`;
SDK setup logic and field labels stay here. The setup window uses the shared
`comfortable` density. Update the immutable package and checksum together.

## Startup updates

Vertex and Stereoform use the same `Vellocet.Central.Updates` package. Call
`StartupUpdatePrompt.CheckAsync` after the editor window opens. The package
asks the registered Central launcher to check the catalog and presents the
same **Open Vellocet Central** and **Later** choices in each editor. Central
offers updates for its active installations. The last Central launcher opened on the machine handles startup checks. It checks the online release catalog for the running managed installation.

Pack `src/Vellocet.Central.Updates` and use the same immutable NuGet archive
and checksum in both editors' `vendor/nuget` feeds. Update the pinned
references and lock files together when publishing a new package version.

## Standalone resources

Choose a resource type, then **Create** or **Open** its manifest. **Open folder**
exposes the manifest and source files; **Edit source** opens the default editor.
Save changes, then **Validate**, **Build**, or **Play in game**. These operations
use the game SDK's resource tool and do not require engine setup. Vellocet
Central has no knowledge of VMods, programming languages, or game runtime behavior.

Map-bound resources are attached in Vertex and included in the map build. They
use the same source format and SDK validator as their standalone equivalents.

## Build and test

```sh
dotnet build Vellocet.Central.slnx -c Release
dotnet run --project tests/InstallationChecks -c Release
python3 -m unittest discover -s scripts -p 'test_*.py'
dotnet run --project src/Vellocet.Central -c Release -- --sdk /path/to/Game.vxsdk
# Check distribution files without opening a window:
dotnet run --project src/Vellocet.Central -c Release -- --check --sdk /path/to/Game.vxsdk
```

`--vertex /path/to/Vertex` (or `/path/to/Vertex.app` on macOS) selects a local editor build. `--map /path/to/Map.vxmap`
opens a map after setup; `--setup` reopens setup even when already configured.
Unity users install and activate the version named by their profile through Unity
Hub, including the build module for their target platform. Setup detects standard
Hub locations and lets users choose a different installation.

## Distribution

[Download Vellocet Central](https://vellocetsoftware.com/en/central/) for Windows x64 or Apple silicon. Run the Windows installer, or unzip the Mac app and move it to Applications before opening it. Windows may warn about an unknown publisher. The Mac app has an ad hoc signature and is not notarized. Steam ownership checks for game SDKs require launching Central through Steam.

Standalone Central checks for updates on startup. It accepts newer releases from the signed feed, downloads in the background and verifies the cached archive before handing it to Velopack on normal exit. Reopen Central to use the update. Failed checks leave Central usable offline. The updater only replaces Central. The library, sign-in and projects remain separate.

On the Mac builder, run `python3 scripts/build-standalone.py 1.0.BUILD` with the numeric TeamCity build ID in place of BUILD. The standalone build excludes Steamworks. The Steam build excludes the self-updater.

Steam delivers Vellocet Central for Windows x64 and Apple silicon. In TeamCity, **Vellocet Central → Update SDK launchers** stages both Steam tools. **Promote staged SDK launchers** assigns the tested build IDs to their Steam branches. The Grimwar tool serves both the retail game and the Playtest. The launch paths are `Launcher/win-x64/Vellocet Central.exe` and `Launcher/osx-arm64/Vellocet Central.app`.

Vertex, Stereoform and Synthmesc each have a **Publish** action under **Tool apps**. Game client releases register their matching extension by Steam build ID. For existing client builds, use **Publish SDK for existing game build** in Vellocet Central. See the [TeamCity release guide](https://github.com/VellocetSoftware/build-infra#operator-entry-points).

Central retries interrupted transfers and verifies every archive before installing it.
If an app download keeps stopping, choose **… → Download in browser…**. Sign in
if prompted, save the `.vcp` file, then choose **… → Install from file…** in Central.
Installed software and extensions open offline.

Vertex verifies the compiler inventory before preparing a writable cache outside
the installed SDK. Updates select a new compiler revision while keeping maps,
preferences, installed game locations and developer connections. Each map retains
its chosen SDK connection even when another installation of the same game is added.

The [Vellocet SDK wiki](https://developer.vellocetsoftware.com/wiki/Vellocet_SDK)
is the public documentation. The [license](LICENSE.txt) permits commercial and
noncommercial use with Vellocet credit. Modification is prohibited. Redistribution is
limited to unmodified runtime components in compiled form inside finished projects,
as set out in the license.
The Unity editor package includes the [Monda font license](packages/com.vellocet.sdk/Editor/Fonts/OFL.txt).

`src/Vellocet.Central` contains the launcher and setup UI. The toolkit packaging
code lives in `scripts`.
Generated builds live in ignored `artifacts/`. TeamCity configuration lives in the
sibling `build-infra` repository.
