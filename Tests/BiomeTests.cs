using System;
using System.Collections.Generic;
using Xunit;
using Xunit.Abstractions;

namespace VoxelGame.Tests;

public class BiomeTests(ITestOutputHelper output)
{
    [Fact]
    public void SamplingIsDeterministicAndWeightsAlwaysNormalize()
    {
        var a = new BiomeTable(12345);
        var b = new BiomeTable(12345);

        for (int z = -4000; z <= 4000; z += 173)
        for (int x = -4000; x <= 4000; x += 191)
        {
            BiomeSample first = a.Sample(x, z);
            BiomeSample second = b.Sample(x, z);
            Assert.Equal(first, second);

            float sum = first.PlainsWeight + first.ForestWeight + first.DesertWeight
                      + first.TundraWeight + first.MountainWeight;
            Assert.InRange(sum, 0.9999f, 1.0001f);
            foreach (BiomeKind kind in Enum.GetValues<BiomeKind>())
            {
                Assert.InRange(first.Weight(kind), 0f, 1f);
            }
        }
    }

    [Fact]
    public void ClimateMapContainsEveryPlannedBiome()
    {
        var table = new BiomeTable(VoxelConstants.WorldSeed);
        var seen = new HashSet<BiomeKind>();
        var nearest = new Dictionary<BiomeKind, (int X, int Z, int DistanceSquared)>();

        for (int z = -12000; z <= 12000; z += 250)
        for (int x = -12000; x <= 12000; x += 250)
        {
            BiomeKind kind = table.Sample(x, z).Dominant;
            seen.Add(kind);
            int distanceSquared = x * x + z * z;
            if (!nearest.TryGetValue(kind, out var old) || distanceSquared < old.DistanceSquared)
            {
                nearest[kind] = (x, z, distanceSquared);
            }
        }

        foreach (BiomeKind kind in Enum.GetValues<BiomeKind>())
        {
            Assert.Contains(kind, seen);
            output.WriteLine($"nearest {kind}: ({nearest[kind].X}, {nearest[kind].Z}) m");
        }
    }

    [Fact]
    public void BlendedTerrainParametersCannotJumpAtAColumnBoundary()
    {
        var table = new BiomeTable(VoxelConstants.WorldSeed);
        float maxAmplitudeChange = 0f;
        float maxGainChange = 0f;
        float maxSoilChange = 0f;

        for (int z = -6000; z <= 6000; z += 97)
        for (int x = -6000; x <= 6000; x += 101)
        {
            BiomeSample here = table.Sample(x, z);
            BiomeSample next = table.Sample(x + VoxelConstants.VoxelSize, z);
            maxAmplitudeChange = MathF.Max(maxAmplitudeChange,
                MathF.Abs(here.AmplitudeScale - next.AmplitudeScale));
            maxGainChange = MathF.Max(maxGainChange,
                MathF.Abs(here.TerrainGain - next.TerrainGain));
            maxSoilChange = MathF.Max(maxSoilChange,
                MathF.Abs(here.SoilDepthVoxels - next.SoilDepthVoxels));
        }

        output.WriteLine($"max adjacent biome parameter change: amplitude {maxAmplitudeChange:F6}, "
                       + $"gain {maxGainChange:F6}, soil {maxSoilChange:F6}");
        Assert.True(maxAmplitudeChange < 0.002f);
        Assert.True(maxGainChange < 0.0005f);
        Assert.True(maxSoilChange < 0.01f);
    }

    [Fact]
    public void TintPaletteHasExactlySixteenStableBands()
    {
        Assert.Equal(16, VoxelConstants.BiomeTintSteps);
        Assert.Equal(4, (int)MathF.Sqrt(VoxelConstants.BiomeTintSteps));

        var indices = new HashSet<byte>();
        for (int moisture = 0; moisture < 4; moisture++)
        for (int temperature = 0; temperature < 4; temperature++)
        {
            byte index = BiomeTable.QuantizedTint(
                (temperature + 0.5f) / 4f,
                (moisture + 0.5f) / 4f);
            indices.Add(index);
            Assert.Equal(BiomeTable.Tint(index), BiomeTable.Tint(index));
        }

        Assert.Equal(VoxelConstants.BiomeTintSteps, indices.Count);
    }

    [Fact]
    public void QuantizationChangesFarLessOftenThanVoxelColumns()
    {
        var table = new BiomeTable(VoxelConstants.WorldSeed);
        int changes = 0;
        const int probes = 32000;
        byte previous = table.Sample(-4000f, 137f).TintIndex;

        for (int i = 1; i <= probes; i++)
        {
            byte current = table.Sample(-4000f + i * VoxelConstants.VoxelSize, 137f).TintIndex;
            if (current != previous) changes++;
            previous = current;
        }

        output.WriteLine($"tint boundaries: {changes} across {probes} adjacent voxel columns");
        Assert.InRange(changes, 1, probes / 100);
    }
}
