// Copyright (c) 2026 Vellocet Corporation. All rights reserved.
// SPDX-License-Identifier: LicenseRef-Vellocet-Proprietary

using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Vellocet.Sdk.Editor.Maps
{
    public static class MapRenderingPolicy
    {
        public const GPUResidentDrawerMode DrawerMode = GPUResidentDrawerMode.Disabled;

        public static bool TryValidate(UniversalRenderPipelineAsset pipeline, out string error)
        {
            if (pipeline.gpuResidentDrawerMode != DrawerMode || pipeline.gpuResidentDrawerEnableOcclusionCullingInCameras)
            {
                error = $"{pipeline.name} requires GPU Resident Drawer set to {DrawerMode} and camera GPU occlusion off.";
                return false;
            }

            if (!pipeline.useSRPBatcher)
            {
                error = $"{pipeline.name} requires SRP Batcher.";
                return false;
            }

            foreach (var data in pipeline.rendererDataList)
            {
                if (data is UniversalRendererData renderer && renderer.renderingMode == RenderingMode.ForwardPlus &&
                    renderer.depthPrimingMode == DepthPrimingMode.Auto) continue;
                error = $"{pipeline.name} requires Forward+ and automatic depth priming on all renderers.";
                return false;
            }

            error = null;
            return true;
        }
    }
}
