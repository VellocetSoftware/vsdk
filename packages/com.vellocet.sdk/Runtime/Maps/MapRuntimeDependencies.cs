// Copyright (c) 2026 Vellocet Corporation. All rights reserved.
// SPDX-License-Identifier: LicenseRef-Vellocet-Proprietary

using UnityEngine;
using Vertex.Contracts;
using UnityEngine.AddressableAssets;
using Vellocet.Framework.Runtime.Spatial;

namespace Vellocet.Sdk.Maps
{
    [Unity.Scripting.LifecycleManagement.AutoStaticsCleanup]
    [DisallowMultipleComponent]
    public sealed partial class MapRuntimeDependencies : MonoBehaviour
    {
        [SerializeField] private AssetReferenceT<SpatialOctreeAsset> spatialGraphReference;

        [SerializeField, HideInInspector] private bool hasPlayableBounds;
        [SerializeField, HideInInspector] private Bounds playableBounds;

        [SerializeField, HideInInspector] private MapOcclusion occlusion;
        public MapOcclusion Occlusion { get => occlusion; internal set => occlusion = value; }

#if !UNITY_SERVER
        // During an additive map handoff the arriving map can enable before the old one unloads.
        private static readonly System.Collections.Generic.List<MapRuntimeDependencies> Loaded = new();
        public static event System.Action GpuOcclusionChanged;
        public static bool UseGpuOcclusion => Loaded.Count == 0 ||
            Loaded[^1].Occlusion is MapOcclusion.Gpu or MapOcclusion.GpuAndBaked;

        private void OnEnable()
        {
            var previous = UseGpuOcclusion;
            Loaded.Add(this);
            if (UseGpuOcclusion != previous) GpuOcclusionChanged?.Invoke();
        }

        private void OnDisable()
        {
            var previous = UseGpuOcclusion;
            Loaded.Remove(this);
            if (UseGpuOcclusion != previous) GpuOcclusionChanged?.Invoke();
        }
#endif

        public bool TryGetPlayableBounds(out Bounds bounds)
        {
            bounds = playableBounds;
            return hasPlayableBounds && ValidPlayableBounds(bounds);
        }

        public static bool ValidPlayableBounds(Bounds bounds) => Finite(bounds.center) && Finite(bounds.size) && Finite(bounds.min) && Finite(bounds.max) &&
            bounds.size.x > 0 && bounds.size.y > 0 && bounds.size.z > 0;
        private static bool Finite(Vector3 value) => float.IsFinite(value.x) && float.IsFinite(value.y) && float.IsFinite(value.z);

#if UNITY_EDITOR
        public void SetPlayableBounds(Bounds? bounds)
        {
            if (bounds.HasValue && !ValidPlayableBounds(bounds.Value))
                throw new System.ArgumentException("Playable bounds must be finite and have a positive size.");
            hasPlayableBounds = bounds.HasValue;
            playableBounds = bounds ?? default;
        }
#endif

        public bool TryGetSpatialGraphReference(out AssetReference reference)
        {
            reference = spatialGraphReference;
            return spatialGraphReference != null && spatialGraphReference.RuntimeKeyIsValid();
        }
    }
}