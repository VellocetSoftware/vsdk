# Vellocet SDK

Unity integration for Vertex maps and add-on content. Game-specific source formats
and their standalone authoring tools belong to the game SDK.

Install exactly one matching game authoring package alongside this package:
`com.vellocet.sdk.grimwar` or `com.vellocet.sdk.aneurism-iv`. The game package owns
its modes, collision rules, layer mappings and game-specific entity fields.
Existing Grimwar marker assembly names, script GUIDs and serialized fields are preserved.
ANEURISM IV packages require their game identity and permit maps and VSig only;
external managed or native code is rejected before mounting.

Open **Tools → Vellocet → SDK → Workbench**.
See the [developer wiki](https://developer.vellocetsoftware.com/wiki/Vellocet_SDK)
for setup, authoring and publishing.

Release map packages require Windows Client, macOS Client and Linux Dedicated Server.
Keep authored source and built add-ons outside the installed SDK.
Vellocet Central exposes standalone resources; Vertex attaches resources to maps.

`com.vellocet.vertex` supplies the shared contracts and VSig runtime. Integration
documentation and compiler checks live in the Vertex repository's `docs/` folder.

`Runtime/Content` owns content identities, manifests and shared asset addresses;
`Runtime/Maps` owns map data and game modes. `Editor/UI` contains shared window,
GUI and style code. Other editor/runtime folders group their matching features.

Map compilation automatically bakes static visibility after removing editor-only
content. Moving brushes are excluded during renderer normalization. A failed bake
stops publication. No visibility choice is stored in Vertex or the map runtime.

Map bake synchronization stores lightmap textures, reflection textures and probe
payloads once, under `Generated/Bakes/<baking-scene-guid>/` beside the authoring
scene. Moving those assets preserves their Unity GUIDs and importer settings.
Source and compiled scenes keep separate lighting, probe-set and navigation
metadata while referencing the shared payloads. A skipped-lighting
compile reuses them. Rebaking keeps earlier payloads intact for scenes that still
reference them; remove old generations only after checking dependencies. Keep the shared bake folder when pruning old compiled-scene folders.

VSig includes its twelve standard logic modules: use `use counter as captures`
or `use latch as gate` directly, without importing a library.
This works for existing Unity-authored maps as well as Vertex maps.
The SDK keeps its game-specific `SpawnDoors.vsiglib`. Portable language tests live in Vertex; SDK host and
Unity adapter checks live in `Tests/Editor/VSigSdkIntegrationTests.cs`.

## Unity editor workflows

Both games use the shared [Unity editor workflows](Documentation~/UnityEditorWorkflows.md), including normal Map Definition asset creation and Unity scene compilation. Shared commands live under **Tools > Vellocet**.

`Runtime/Addons/AddonManifestDocumentValidator` owns strict manifest document
validation. `Runtime/Maps/MapCompilationReceiptValidator` owns base/add-on runtime
receipt validation and shared identity comparisons used by authoring and game
shipping checks. Games retain mounting policy, address conventions and
shipping requirements; authoring keeps its existing exact identity comparisons.

`Editor/Maps/BaseMapArtifactValidator` is the common read-only authoring and shipping
validator. Games provide address, layout, navigation and spatial-bake requirements
through `BaseMapValidationOptions`; `BaseMapAuthoring.ValidateForBuild` also checks
that authoring scenes cannot ship. Preparation never reseals stale receipts.

`BaseMapCompile` owns compilation, activation, entity-integrity checks, publication
and rollback of output, the definition and Addressables. The ANEURISM Entity Test
map uses this transaction with its existing published paths. Games register their
roots, defaults and preparation/publication callbacks in `BaseMapSettings`.
