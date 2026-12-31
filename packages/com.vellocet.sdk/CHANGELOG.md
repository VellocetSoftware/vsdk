# Changelog

## 4.3.2

- Publish the shared map-logo pipeline and game-owned navigation radius already used by Grimwar.
- Preserve disposable batch-scene isolation and SDK launcher packaging for both games.
- Consume framework 0.1.7-dev.39 and Vertex 4.0.2 from their canonical repositories.

## Unreleased

- Both game SDKs target VMod API 18. Choose [Standard Panels or VUI](https://developer.vellocetsoftware.com/vmod/panels/) per panel. Use `ModPanelSpec.Sections` for host layouts or `ModPanelSpec.VUI` for packaged XML with optional CSS and named bindings. Both SDKs validate and package declared VUI files in standalone and map VMods.

- Use the CoreCLR desktop and server backend for map exports.
- Pre-bake generated ProBuilder and Vertex collider meshes and drop retired realtime GI state from bake snapshots.

- Add Vertex Reflection Probe Zones with metre-correct bounds, editable capture settings, native baked cubemaps, and scene-capture round trips.

- Supply the probe adjustment entity icon and keep lighting lifecycle tests independent of the authoring shadow default.

- Preserve the game-owned damage type ID and inspector attribute on TriggerHurtMarker already adopted by Grimwar.

- Add Vertex probe adjustment volumes, authored light shadow and indirect controls, ambient HDR scaling, and per-map lightmap compression overrides.

- World text uses native Best Fit. Auto-sized labels require Advanced Text Generator in UI Toolkit project settings.

- Cache absent VSig map sources across hierarchy edits, invalidate on project/import/Undo changes, and cover missing-source recovery.

- Removes map definition aliases and the pre-JSON `vertex-owner.json` format; maps are found by ID only.
- Requires current Vertex formats: older compiled maps, VSig programs and entity catalogs must be rebuilt.

## 4.1.0

- Brings the ANEURISM IV and Grimwar SDK copies back to one source; both games vendor this package unchanged.
- Adds `VertexBaseMapSave` and `BaseMapCompile`: one Vertex base-map save and compile flow for every game. A map folder holds its
  Vertex sources, `MapDefinition` and a single `Compiled` folder; the source scene and imported mesh are temporary.
- Keeps lightmaps and probe data with the compiled scene instead of shared `Generated/Bakes` generations, and copies
  imported materials with compiled geometry so compiled maps never depend on the `.vertexmesh` importer.
- Compiles Stereoform audio only when `com.vellocet.stereoform` is installed (`VELLOCET_STEREOFORM`); other games keep
  their own audio runtime through `SdkGameDefinition.AudioRuntimeCapability`.
- Lets publishers choose their distribution folder through `SdkPublisher.DistributionRoot`.

## 2.0.0

- Separates shared contracts and compiler tooling from Grimwar and ANEURISM IV authoring packages.
- Resolves game modes, reusable content roots, trigger layers and navigation masks through the active game profile.
- Adds package game identity and a per-game policy for external code.
- Preserves Grimwar marker serialization while moving its team filters and game-specific markers into its package.
- Adds legacy aliases to map definitions for existing server configuration and console commands.

## 1.9.0

- Targets Grimwar ModApi 14 and add-on schema 9.
- Exposes the normalized public server name through `IModContext.ServerName`.
- Applies Humanoid NavMesh agent, surface, traversal-link and advanced bake settings during map setup and every navigation bake.

## 1.8.0

- Targets Grimwar ModApi 13 and add-on schema 9.
- Adds manifest authoring support for operator-granted HTTPS audio streams.
- Adds Standard Panels with readouts, audio controls, actions, and bounded text input.

## 1.7.0

- Targets Grimwar ModApi 12 and add-on schema 9.
- Adds authoring support for manifest-declared, operator-granted JSON HTTPS resources and consented external links.
- Generates server-only VMods.

## 1.6.0

- Targets Grimwar ModApi 11 and add-on schema 9.
- Adds bounded, timed player-scale effects that compose across VMods and survive respawns.
- Adds Workbench for project setup, maps, entities, spatial data, VSig and add-on packages.
- Validates audio, map, VMod and mixed packages before replacing output; generates build IDs and UTC timestamps.
- Adds guided audio-pack creation, bulk cue import, direct add-on requirements, and the in-game content browser for references and provenance.
- Uses audio catalog schema 3, including bounded cue gain and dedicated two-dimensional ambience routing.
- Includes common entity lifecycle and operational contracts, contextual VSig targets, participant snapshots, and scripted game-mode bots.
- Adds indexed VSig timer ticks, explicit restart controls, deadline-anchored repeating schedules, and authoring diagnostics for unsafe elapsed-time equality.
- Links help actions to the Vellocet developer wiki.
- Updates SDK colors, Monda typography and entity icons.
- Uses Vellocet-owned assembly and namespace identities for reusable SDK and spatial contracts.
