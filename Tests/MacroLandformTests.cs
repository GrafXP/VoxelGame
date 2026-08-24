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
        Assert.InRange(range.LongRadius * 2f, 1120f, 1440f);
        Assert.InRange(range.ShortRadius * 2f, 240f, 400f);
        Assert.InRange(range.AmplitudeVoxels, 480f, 680f);
        Assert.InRange(canyon.LongRadius * 2f, 1120f, 1440f);
        Assert.InRange(canyon.ShortRadius * 2f, 200f, 320f);
        Assert.InRange(canyon.AmplitudeVoxels, 360f, 520f);

        BiomeSample mountainBiome = BiomeSample.Default with
        {
            Relief = 1f,
            Weights = BiomeWeights.Pure(BiomeKind.Mountains),
        };
        float highest = float.NegativeInfinity;
        float lowest = float.PositiveInfinity;
        float strongestCrevasse = 0f;
        for (int i = -160; i <= 160; i++)
        {
            float u = i / 200f;
            (float x, float z) = CurvedPoint(range, u);
            Assert.True(first.TrySample(x, z, out MacroLandformSample rangeSample));
            float height = MacroLandforms.ApplyHeight(rangeSample, 260f, mountainBiome);
            highest = MathF.Max(highest, height);
            lowest = MathF.Min(lowest, height);
            strongestCrevasse = MathF.Max(strongestCrevasse, rangeSample.Channel);
        }

        float cloudTopVoxels = (VoxelConstants.CloudAltitudeMeters
            + VoxelConstants.CloudThicknessMaxVoxels * VoxelConstants.CloudVoxelMeters)
            / VoxelConstants.VoxelSize;
        Assert.True(highest > cloudTopVoxels,
            $"range peak reached {highest * VoxelConstants.VoxelSize:F1} m, "
            + $"clouds top out at {cloudTopVoxels * VoxelConstants.VoxelSize:F1} m");
        Assert.True(highest - lowest > 400f,
            $"ridge-to-crevasse relief was only {(highest - lowest) * VoxelConstants.VoxelSize:F1} m");
        Assert.True(strongestCrevasse > 0.8f,
            $"strongest crevasse channel reached only {strongestCrevasse:F2}");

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

        Assert.True(MaxCrossSectionStep(first, range, 260f, mountainBiome) > 1f);
        Assert.True(MaxCrossSectionStep(first, canyon, 340f,
                BiomeSample.Default with { Relief = 0.8f, Weights = BiomeWeights.Pure(BiomeKind.Badlands) })
            > 1f);

        _output.WriteLine($"Mountain range center: {range.CenterX:F1}, {range.CenterZ:F1}");
        _output.WriteLine($"Grand canyon center: {canyon.CenterX:F1}, {canyon.CenterZ:F1}");
        _output.WriteLine($"Mountain height range: {lowest * VoxelConstants.VoxelSize:F1}–"
                        + $"{highest * VoxelConstants.VoxelSize:F1} m");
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
        => CurvedPoint(feature, 0f);

    private static (float X, float Z) CurvedPoint(MacroLandform feature, float u)
    {
        float along = u * feature.LongRadius;
        float across = MathF.Sin(u * MathF.PI * 1.65f + feature.BendPhase)
                     * feature.ShortRadius * 0.28f * (1f - u * u);
        float cos = MathF.Cos(feature.Angle);
        float sin = MathF.Sin(feature.Angle);
        return (
            feature.CenterX + cos * along - sin * across,
            feature.CenterZ + sin * along + cos * across);
    }
}
