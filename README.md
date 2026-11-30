# Vellocet Central

Vellocet Central opens Vertex and manages installed game SDKs. Choose **Open Vertex**
to start the map editor, or **Manage SDK** beside a game to configure its engine
and installed game location. Completing setup prepares the writable compiler
cache and registers the game in Vertex. The launcher offers
map authoring and the standalone resource types supplied by the game SDK. Modders
do not create an engine project or copy package paths.

Create or open `.vertex` maps in Vertex. **Play in Game** compiles the current map,
installs its add-on and launches the installed game. **Export add-on** creates a
package for distribution. Grimwar's public SDK contains no private gameplay source
and offers no game playback in Unity. Its developers instead connect the private
game checkout through Unity's **Tools → Vellocet → SDK → Open Vertex Map Editor…**, then use
**Save to Unity** and play in that editor.

These choices come from the game's profile and SDK connection. Studios can expose
an editor project publicly when their game permits it. The library lists SDK manifests
from each direct child of `Apps/`. For older distributions and development checkouts it also discovers a
`.vertexsdk` beside or above the launcher, including a repository's `Vertex/`
folder. `--sdk` accepts a manifest, the `Vertex/` folder, or the repository root;
select a manifest explicitly when several exist. Developer connections use a local
editor selected with `--vertex`.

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

Vellocet Central pins `Vellocet.UI.Avalonia` 0.11.0 from `vendor/nuget`, matching
Vertex and Stereoform. `App.axaml` selects the Neutral accent preset for black-and-white controls. Black surfaces,
control states, system typography and form spacing belong to `vellocet-ui`;
SDK setup logic and field labels stay here. The setup window uses the shared
`comfortable` density. Update the immutable package and checksum together.

## Startup updates

Vertex and Stereoform use the same `Vellocet.Central.Updates` package. Call
`StartupUpdatePrompt.CheckAsync` after the editor window opens. The package
asks the registered Central launcher to check the catalog and presents the
same **Open Vellocet Central** and **Later** choices in each editor. Central
offers updates for its active installations. Older Vertex revisions used by
pinned SDK projects can still open.

Each Central installation registers the software in its Steam-supplied catalog.
The editor can fall back to another registered installation when one is removed
or has an older catalog. Vertex's catalog carries a stable `releaseOrder` based
on the source revision's Git history and a source timestamp for older receipts.
Build Vertex release inputs from a full Git checkout. Stereoform releases use
`releasedAt` in UTC Unix seconds.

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
python3 -m unittest discover -s scripts -p 'test_*.py'
dotnet run --project src/Vellocet.Central -c Release -- --sdk /path/to/Game.vertexsdk
# Check distribution files without opening a window:
dotnet run --project src/Vellocet.Central -c Release -- --check --sdk /path/to/Game.vertexsdk
```

`--vertex /path/to/Vertex` (or `/path/to/Vertex.app` on macOS) selects a local editor build. `--map /path/to/Map.vertex`
opens a map after setup; `--setup` reopens setup even when already configured.
Unity users install and activate the version named by their profile through Unity
Hub, including the build module for their target platform. Setup detects standard
Hub locations and lets users choose a different installation.

## Distribution

Build the matching Vertex inputs first, then compose the toolkit:

```sh
# In the Vertex checkout, on macOS:
python3 tools/build-sdk.py
# In this checkout:
python3 scripts/build-sdk.py --vertex ../vertex/artifacts/sdk
```

TeamCity's **Tools → Vertex → Build and Validate** supplies the editors and matching
Unity package and worker libraries. **Tools → VSDK → Build SDK Toolkit** consumes that same-chain editor
artifact and publishes `vsdk-tools.zip`. Grimwar consumes the toolkit and Unity
package from the same chain, exports its approved content and atomically publishes:

```text
Apps/Grimwar SDK/Grimwar.vertexsdk
Apps/Grimwar SDK/library-icon.png
Apps/Grimwar SDK/Compiler.inputs.json
Apps/Grimwar SDK/Compiler/
Apps/Grimwar SDK/Compiler/VertexTools/<runtime-id>/
Apps/Grimwar SDK/Authoring/
Apps/Vertex/win-x64/Vertex.exe
Apps/Vertex/osx-<architecture>/Vertex.app/
Launcher/win-x64/VSDK.exe
Launcher/osx-<architecture>/VSDK.app/
toolchain.json
LICENSE.txt
```

### Independently installed software and extensions

The Steam launcher installs separately from the apps and game extensions.
Central presents **Apps** for Vertex, **Extensions** for authoring packs, and
**Account** for Vellocet sign-in and key redemption. It verifies each package
against the digest in the launcher catalog before installing it. Each game extension
uses the Vertex revision it was built with. Installed tools can open offline.

TeamCity's **Vellocet Central and SDK Downloads** and **Grimwar Playtest Central
and SDK Downloads** jobs produce three release inputs:

- `central-launcher.zip` contains the Steam depot files. Its `Launcher/` paths
  are the same as the existing tool launcher paths.
- `central-private/` contains archives to upload as private objects under
  `central/private/` in Spaces. Central checks game ownership through the Steam
  client and downloads authorized packages directly. An existing `.vcp` package
  can be selected from **Install from file** in the package menu.
- `private-downloads.json` supplies the release policies for Nexus. Combine the
  `packages` arrays from both builds and set the compact JSON as
  `NEXUS_CENTRAL_RELEASE_POLICY_JSON`. Configure a publisher key with General API
  access to the relevant AppIDs, and enable downloads with
  `NEXUS_CENTRAL_DOWNLOADS_ENABLED`. Set
  `NEXUS_CENTRAL_PLAYTEST_DOWNLOADS_ENABLED` for the active Playtest window.

Merge the catalogs from the approved game release jobs before uploading
the launcher depot. Use the same Vertex revision for every included extension.
The protected downloads keep their original archive names and checksums.

```sh
python3 scripts/package-release.py \
  --catalog aiv/central-library.json \
  --catalog grimwar/central-library.json \
  --private-download-base https://central.vellocetsoftware.com/central/download \
  --output steam-depot/central-library.json
```

Pass `--key-package <id>` to the release packager to permit account keys for a
private package. Once that policy is published, Nexus administrators issue keys
under **Nexus users → Package keys**. In Central, choose **Account → Manage account** and redeem the key. Use the same browser for the package download.

An approved public Vertex build can use the CDN. Set
`env.CENTRAL_PUBLIC_VERTEX_BASE` to the HTTPS path for the public archives in
the packaging job and upload its `central-public/` output there. A blank setting
uses the same private download flow as the game extensions.

### Bundled Steam SDK

The Grimwar SDK Steam depot includes Central, Vertex and the Grimwar SDK together. Steam installs and updates all three. Each game SDK owns its profile, authoring assets and compiler under its own directory in `Apps/`.
Central displays the optional `library-icon.png` next to each SDK manifest. The exporter takes it from the game repository’s `Vertex/library-icon.png`.
When upgrading a flat installation, maps pinned to its previous manifest can be
reconnected in Vertex by locating `Apps/Grimwar SDK/Grimwar.vertexsdk` for the missing connection.

The runtimes are `win-x64`, `osx-arm64`, and `osx-x64`. Both desktop tools ship as
one bundled Windows executable or a signed macOS application with an icon.
Build the toolkit on macOS, which supplies `codesign`.
The toolkit keeps the executable paths used by existing Steam app configurations.
Configure Steam's launch paths as `Launcher/win-x64/VSDK.exe`,
`Launcher/osx-arm64/VSDK.app`, and `Launcher/osx-x64/VSDK.app`.
Update the macOS launch entries together with the toolkit release; earlier
toolkits use loose `VSDK` executables.
The launcher opens the complete macOS app bundle; setup and resource commands use
its `Contents/MacOS/Vertex` executable without opening a window.
`toolchain.json` records the Vertex, Vellocet Central and game source revisions.
Release the complete SDK together; never update just one executable or package inside it.
Toolkit `Libraries/` are build inputs for the game's resource worker and are not
copied into the public game SDK.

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
