using System;
using System.Collections.Generic;
using Xunit;

namespace VoxelGame.Tests;

public class TerrainFeatureTests
{
    [Fact]
    public void FeaturePlacementIsDeterministicAndVaried()
    {
        var a = new TerrainFeatures(12345);
        var b = new TerrainFeatures(12345);
        var kinds = new HashSet<TerrainFeatureKind>();

        for (int z = -8; z <= 8; z++)
        for (int x = -8; x <= 8; x++)
        {
            TerrainFeature first = a.FeatureAt(x, z);
            Assert.Equal(first, b.FeatureAt(x, z));
            kinds.Add(first.Kind);
        }

        Assert.Contains(TerrainFeatureKind.None, kinds);
        Assert.Contains(TerrainFeatureKind.Plateau, kinds);
        Assert.Contains(TerrainFeatureKind.Basin, kinds);
        Assert.Contains(TerrainFeatureKind.Ridge, kinds);
        Assert.Contains(TerrainFeatureKind.Terraces, kinds);
    }

    [Fact]
    public void EveryFeatureHasCompactSupportAndAVisibleCore()
    {
        var features = new TerrainFeatures(6789);
        int checkedFeatures = 0;

        for (int z = -4; z <= 4; z++)
        for (int x = -4; x <= 4; x++)
        {
            TerrainFeature feature = features.FeatureAt(x, z);
            if (feature.Kind == TerrainFeatureKind.None) continue;

            float center = features.SampleHeightDelta(feature.CenterX, feature.CenterZ);
            float outside = features.SampleHeightDelta(
                feature.CenterX + VoxelConstants.TerrainFeatureCellMeters * 0.49f,
                feature.CenterZ + VoxelConstants.TerrainFeatureCellMeters * 0.49f);

            Assert.True(MathF.Abs(center) >= VoxelConstants.TerrainFeatureAmplitudeMinVoxels * 0.8f,
                $"{feature.Kind} core was only {center:F1} voxels");
            Assert.Equal(0f, outside, 4);
            checkedFeatures++;
        }

        Assert.True(checkedFeatures > 40, "feature sample was unexpectedly sparse");
    }

    [Fact]
    public void FeatureFieldIsContinuousAcrossPlacementCells()
    {
        var features = new TerrainFeatures(2468);
        float spacing = VoxelConstants.TerrainFeatureCellMeters;

        for (int boundary = -4; boundary <= 4; boundary++)
        for (int z = -300; z <= 300; z += 7)
        {
            float x = boundary * spacing;
            float left = features.SampleHeightDelta(x - 0.001f, z);
            float right = features.SampleHeightDelta(x + 0.001f, z);
            Assert.True(MathF.Abs(left - right) < 0.02f,
                $"feature field jumped {MathF.Abs(left - right):F3} voxels at x={x}, z={z}");
        }
    }

    [Fact]
    public void ShapedFeaturesCreateFlatBandsWithoutHardHeightJumps()
    {
        var features = new TerrainFeatures(13579);
        TerrainFeature feature = default;
        for (int z = -4; z <= 4 && feature.Kind == TerrainFeatureKind.None; z++)
        for (int x = -4; x <= 4; x++)
        {
            TerrainFeature candidate = features.FeatureAt(x, z);
            if (candidate.Kind == TerrainFeatureKind.Terraces) feature = candidate;
        }

        Assert.Equal(TerrainFeatureKind.Terraces, feature.Kind);
        int flatPairs = 0;
        float previous = Shaped(
            feature.CenterX - feature.RadiusX,
            feature.CenterZ);

        for (int i = 1; i <= 256; i++)
        {
            float x = feature.CenterX - feature.RadiusX + 2f * feature.RadiusX * i / 256f;
            float height = Shaped(x, feature.CenterZ);
            float change = MathF.Abs(height - previous);
            if (change < 0.01f) flatPairs++;
            Assert.True(change < VoxelConstants.SoilDepthVoxels,
                $"continuous terrace changed {change:F2} voxels between neighboring probes");
            previous = height;
        }

        Assert.True(flatPairs > 30, $"only {flatPairs} terrace probes landed on a flat band");

        float Shaped(float x, float z)
        {
            return features.TrySample(x, z, out TerrainFeature sampled, out float shape, out float support)
                ? TerrainFeatures.ApplyHeight(sampled, shape, support, 250f, 250f)
                : 250f;
        }
    }
}
