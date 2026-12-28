// Copyright (c) 2026 Vellocet Corporation. All rights reserved.
// SPDX-License-Identifier: LicenseRef-Vellocet-Proprietary

#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Vellocet.Framework.Runtime.Content.Surfaces;
using Object = UnityEngine.Object;

namespace Vellocet.Sdk.Editor.Maps
{
    internal static class MapGeneratedGeometryUtility
    {
        internal static bool Validate(Scene scene, out string message)
        {
            if (!scene.IsValid() || !scene.isLoaded)
            {
                message = "The map scene is not loaded.";
                return false;
            }

            foreach (var transform in MapSceneTraversalUtility.GetComponents<Transform>(scene))
                if (PrefabUtility.IsPrefabAssetMissing(transform.gameObject))
                {
                    message = $"Missing map prefab on '{transform.name}'. Reimport its source asset before compiling.";
                    return false;
                }

            foreach (var filter in MapSceneTraversalUtility.GetComponents<MeshFilter>(scene))
                if (!filter.sharedMesh && filter.GetComponent<MeshRenderer>() &&
                    (GameObjectUtility.AnyStaticEditorFlagsSet(filter.gameObject, StaticEditorFlags.ContributeGI) ||
                     filter.GetComponent<Vertex.Unity.VertexObjectIdentity>()))
                {
                    message = $"Missing world mesh on '{filter.name}'. Reimport its source asset before compiling.";
                    return false;
                }

            message = "Map prefab and world mesh references are valid.";
            return true;
        }

        internal static bool Persist(Scene scene, string compiledScenePath, out string message)
        {
            if (!Validate(scene, out message)) return false;
            var filters = MapSceneTraversalUtility.GetComponents<MeshFilter>(scene);
            var colliders = MapSceneTraversalUtility.GetComponents<MeshCollider>(scene);
            var skins = MapSceneTraversalUtility.GetComponents<SkinnedMeshRenderer>(scene);
            var meshes = filters.Select(f => f.sharedMesh).Concat(colliders.Select(c => c.sharedMesh))
                .Concat(skins.Select(s => s.sharedMesh)).Where(IsVertexAsset).Distinct().ToArray();
            var renderers = MapSceneTraversalUtility.GetComponents<Renderer>(scene);
            var materials = renderers.SelectMany(r => r.sharedMaterials).Where(IsVertexAsset).Distinct().ToArray();
            if (meshes.Length == 0 && materials.Length == 0)
            {
                message = "No source Vertex meshes need copying.";
                return true;
            }

            var folder = MapEditorPathUtility.GetSceneDataFolderAssetPath(compiledScenePath);
            if (!folder.StartsWith("Assets/", StringComparison.Ordinal))
                throw new InvalidDataException("Compiled geometry needs a saved scene under Assets.");
            var path = folder + "/VertexGeometry.asset";
            if (File.Exists(path))
                throw new InvalidDataException("Compiled geometry already exists at " + path + ". Compile into a fresh output folder.");
            if (!MapEditorPathUtility.EnsureAssetFolder(folder))
                throw new InvalidDataException("Could not create compiled geometry folder: " + folder);

            // The scene must own these meshes. Retaining importer subassets lets a failed
            // source reimport erase the world from an otherwise valid baked scene.
            var copies = new Dictionary<Mesh, Mesh>();
            var materialCopies = new Dictionary<Material, Material>();
            Object main = null;
            try
            {
                foreach (var mesh in meshes)
                {
                    var copy = Object.Instantiate(mesh);
                    copy.name = mesh.name;
                    copy.hideFlags = HideFlags.None;
                    if (!main) { AssetDatabase.CreateAsset(copy, path); main = copy; }
                    else AssetDatabase.AddObjectToAsset(copy, main);
                    copies.Add(mesh, copy);
                }
                // Imported terrain blend materials are importer subassets too; the source mesh is a build input only.
                foreach (var material in materials)
                {
                    var copy = new Material(material) { name = material.name, hideFlags = HideFlags.None };
                    if (!main) { AssetDatabase.CreateAsset(copy, path); main = copy; }
                    else AssetDatabase.AddObjectToAsset(copy, main);
                    materialCopies.Add(material, copy);
                }
                foreach (var collider in colliders)
                {
                    if (!collider.sharedMesh || !copies.TryGetValue(collider.sharedMesh, out var mesh) ||
                        mesh.HasPreBakeCollisionMesh(collider.convex))
                        continue;

                    mesh.SetPreBakeCollisionMesh(collider.convex, true);
                    EditorUtility.SetDirty(mesh);
                }
                AssetDatabase.SaveAssetIfDirty(main);
            }
            catch
            {
                if (main) AssetDatabase.DeleteAsset(path);
                throw;
            }

            var references = 0;
            foreach (var filter in filters)
                if (filter.sharedMesh && copies.TryGetValue(filter.sharedMesh, out var mesh))
                { filter.sharedMesh = mesh; references++; }
            foreach (var collider in colliders)
                if (collider.sharedMesh && copies.TryGetValue(collider.sharedMesh, out var mesh))
                { collider.sharedMesh = mesh; references++; }
            foreach (var skin in skins)
                if (skin.sharedMesh && copies.TryGetValue(skin.sharedMesh, out var mesh))
                { skin.sharedMesh = mesh; references++; }
            foreach (var renderer in renderers)
            {
                var shared = renderer.sharedMaterials;
                var changed = false;
                for (var i = 0; i < shared.Length; i++)
                    if (shared[i] && materialCopies.TryGetValue(shared[i], out var material)) { shared[i] = material; changed = true; references++; }
                if (changed) renderer.sharedMaterials = shared;
            }
            EditorSceneManager.MarkSceneDirty(scene);
            message = $"Stored {copies.Count} Vertex mesh(es) and {materialCopies.Count} material(s) with the compiled scene and replaced {references} render/collision reference(s).";
            return true;
        }

        internal static bool FinalizeMeshes(Scene scene, string compiledScenePath, out string message)
        {
            if (!Validate(scene, out message)) return false;
            var path = MapEditorPathUtility.GetSceneDataFolderAssetPath(compiledScenePath) + "/VertexGeometry.asset";
            var filters = MapSceneTraversalUtility.GetComponents<MeshFilter>(scene);
            var colliders = MapSceneTraversalUtility.GetComponents<MeshCollider>(scene);
            var keepReadable = new HashSet<Mesh>(colliders.Select(collider => collider.sharedMesh)
                .Concat(MapSceneTraversalUtility.GetComponents<SkinnedMeshRenderer>(scene)
                    .Select(renderer => renderer.sharedMesh)));
            foreach (var filter in filters)
            {
                if (!filter.GetComponent<MeshRenderer>() || !filter.gameObject.isStatic ||
                    MapRendererOptimizationUtility.HasRuntimeMotionRisk(filter.transform))
                    keepReadable.Add(filter.sharedMesh);
            }
            // Only a mesh collider can supply a triangle index. Box-only renderers need no table.
            var baked = 0;
            foreach (var collider in colliders)
            {
                if (!collider.sharedMesh) continue;
                var renderer = collider.GetComponentInParent<Renderer>(true);
                if (!renderer || !renderer.TryGetComponent<MeshFilter>(out var filter)) continue;
                var render = filter.sharedMesh;
                if (!render || !render.isReadable || keepReadable.Contains(render) ||
                    AssetDatabase.GetAssetPath(render) != path || renderer.sharedMaterials.Length <= 1)
                    continue;

                if (MapRendererOptimizationUtility.HasRuntimeMotionRisk(collider.transform) ||
                    !SurfaceProvider.TryBakeMaterialSlots(collider, filter))
                    keepReadable.Add(render);
                else
                    baked++;
            }
            if (baked > 0) EditorSceneManager.MarkSceneDirty(scene);

            var count = 0;
            foreach (var mesh in filters.Select(filter => filter.sharedMesh).Where(mesh => mesh && mesh.isReadable &&
                         !keepReadable.Contains(mesh) && AssetDatabase.GetAssetPath(mesh) == path).Distinct())
            {
                using var serialized = new SerializedObject(mesh);
                serialized.FindProperty("m_IsReadable").boolValue = false;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                count++;
            }
            if (count > 0) AssetDatabase.SaveAssetIfDirty(new GUID(AssetDatabase.AssetPathToGUID(path)));
            message = $"Released CPU readability for {count} generated render mesh(es); baked {baked} collision-to-material table(s).";
            return true;
        }

        private static bool IsVertexAsset(Object asset) => asset &&
            AssetDatabase.GetAssetPath(asset).EndsWith(".vertexmesh", StringComparison.OrdinalIgnoreCase);
    }
}
#endif
