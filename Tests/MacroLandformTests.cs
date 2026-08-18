using System;
using System.Collections.Generic;
using Xunit;
using Xunit.Abstractions;

namespace VoxelGame.Tests;

public class MacroLandformTests
{
    private readonly ITestOutputHelper _output;

    public MacroLandformTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void MacroLandformsAreDeterministicMassiveAndContinuous()
    {
        const int seed = VoxelConstants.WorldSeed ^ unchecked((int)0x94D049BBu);
        var first = new MacroLandforms(seed);
        var second = new MacroLandforms(seed);
        var kinds = new HashSet<MacroLandformKind>();
        MacroLandform range = default;
        MacroLandform canyon = default;

        for (int z = -8; z <= 8; z++)
        for (int x = -8; x <= 8; x++)
        {
            MacroLandform feature = first.FeatureAt(x, z);
            Assert.Equal(feature, second.FeatureAt(x, z));
            kinds.Add(feature.Kind);
            if (range.Kind == MacroLandformKind.None && feature.Kind == MacroLandformKind.MountainRange)
                range = feature;
            if (canyon.Kind == MacroLandformKind.None && feature.Kind == MacroLandformKind.GrandCanyon)
                canyon = feature;
        }

        Assert.Contains(MacroLandformKind.None, kinds);
        Assert.Contains(MacroLandformKind.MountainRange, kinds);
        Assert.Contains(MacroLandformKind.GrandCanyon, kinds);
        Assert.InRange(range.LongRadius * 2f, 480f, 680f);
        Assert.InRange(range.ShortRadius * 2f, 140f, 220f);
        Assert.InRange(range.AmplitudeVoxels, 140f, 200f);
        Assert.InRange(canyon.LongRadius * 2f, 480f, 680f);
        Assert.InRange(canyon.ShortRadius * 2f, 120f, 180f);
        Assert.InRange(canyon.AmplitudeVoxels, 90f, 150f);

        (float rangeX, float rangeZ) = CurvedCenter(range);
        Assert.True(first.TrySample(rangeX, rangeZ, out MacroLandformSample rangeCore));
        float raised = MacroLandforms.ApplyHeight(
            rangeCore,
            260f,
            BiomeSample.Default with
            {
                Relief = 1f,
                Weights = BiomeWeights.Pure(BiomeKind.Mountains),
            });
        Assert.True(raised > 330f, $"range core reached only {raised:F1} voxels");

        (float canyonX, float canyonZ) = CurvedCenter(canyon);
        Assert.True(first.TrySample(canyonX, canyonZ, out MacroLandformSample canyonCore));
        float carved = MacroLandforms.ApplyHeight(
            canyonCore,
            340f,
            BiomeSample.Default with
            {
                Relief = 0.8f,
                Weights = BiomeWeights.Pure(BiomeKind.Badlands),
            });
        Assert.True(carved < VoxelConstants.SeaLevelVoxels,
            $"canyon river bed remained at {carved:F1} voxels");

        Assert.True(MaxCrossSectionStep(first, range, 260f,
                BiomeSample.Default with { Relief = 1f, Weights = BiomeWeights.Pure(BiomeKind.Mountains) })
            < VoxelConstants.SoilDepthVoxels);
        Assert.True(MaxCrossSectionStep(first, canyon, 340f,
                BiomeSample.Default with { Relief = 0.8f, Weights = BiomeWeights.Pure(BiomeKind.Badlands) })
            < VoxelConstants.SoilDepthVoxels);

        _output.WriteLine($"Mountain range center: {range.CenterX:F1}, {range.CenterZ:F1}");
        _output.WriteLine($"Grand canyon center: {canyon.CenterX:F1}, {canyon.CenterZ:F1}");
    }

    private static float MaxCrossSectionStep(
        MacroLandforms field,
        MacroLandform feature,
        float baseHeight,
        BiomeSample biome)
    {
        (float centerX, float centerZ) = CurvedCenter(feature);
        float sin = MathF.Sin(feature.Angle);
        float cos = MathF.Cos(feature.Angle);
        float extent = feature.ShortRadius * 1.05f;
        float previous = HeightAt(-extent);
        float largest = 0f;

        for (float across = -extent + VoxelConstants.VoxelSize;
             across <= extent;
             across += VoxelConstants.VoxelSize)
        {
            float height = HeightAt(across);
            largest = MathF.Max(largest, MathF.Abs(height - previous));
            previous = height;
        }

        return largest;

        float HeightAt(float across)
        {
            float x = centerX - sin * across;
            float z = centerZ + cos * across;
            return field.TrySample(x, z, out MacroLandformSample sample)
                ? MacroLandforms.ApplyHeight(sample, baseHeight, biome)
                : baseHeight;
        }
    }

    private static (float X, float Z) CurvedCenter(MacroLandform feature)
    {
        float across = MathF.Sin(feature.BendPhase) * feature.ShortRadius * 0.28f;
        return (
            feature.CenterX - MathF.Sin(feature.Angle) * across,
            feature.CenterZ + MathF.Cos(feature.Angle) * across);
    }
}
