using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Vellocet.Sdk.Editor.Tests
{
    public sealed class MapRenderingTests
    {
        [Test]
        public void EveryQualityLevelUsesSharedRendering()
        {
            for (var i = 0; i < QualitySettings.names.Length; i++)
            {
                var pipeline = (QualitySettings.GetRenderPipelineAssetAt(i) ?? GraphicsSettings.defaultRenderPipeline)
                    as UniversalRenderPipelineAsset;
                Assert.That(pipeline, Is.Not.Null, QualitySettings.names[i]);
                Assert.That(pipeline.IsGPUResidentDrawerSupportedBySRP(out var reason, out _), Is.True, reason);
                Assert.That(pipeline.gpuResidentDrawerMode, Is.EqualTo(GPUResidentDrawerMode.InstancedDrawing));
                Assert.That(pipeline.gpuResidentDrawerEnableOcclusionCullingInCameras, Is.False, pipeline.name);
                Assert.That(pipeline.useSRPBatcher, Is.True, pipeline.name);
                foreach (var data in pipeline.rendererDataList)
                {
                    var renderer = data as UniversalRendererData;
                    Assert.That(renderer, Is.Not.Null, pipeline.name);
                    Assert.That(renderer.renderingMode, Is.EqualTo(RenderingMode.ForwardPlus), renderer.name);
                    Assert.That(renderer.depthPrimingMode, Is.EqualTo(DepthPrimingMode.Auto), renderer.name);
                }
            }
        }
    }
}
