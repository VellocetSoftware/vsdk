using NUnit.Framework;
using Vellocet.Sdk.Editor.Maps;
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
                Assert.That(MapRenderingPolicy.TryValidate(pipeline, out var error), Is.True, error);
            }
        }
    }
}
