using Xunit;
using Xunit.Abstractions;

namespace VoxelGame.Tests;

/// <summary>
/// Distribution of terrain rises encountered by a walker.
///
/// This is a terrain property, not a player property, which is why it lives with
/// the generator: <see cref="VoxelConstants.StepHeightMeters"/> has to be chosen
/// against the distribution of risers the world actually produces, and if terrain
/// shaping ever changes, the number that matters is how common blocked rises
/// become. Rare cliffs are intentional terrain; ordinary ground should not turn
/// into a field of invisible walls.
/// </summary>
public class TerrainWalkabilityTests(ITestOutputHelper output)
{
    /// <summary>
    /// Voxels the player's step probe reaches ahead — the capsule radius plus its
    /// skin, rounded up to whole columns.
    /// </summary>
    private const int ProbeVoxels = 2;

    private const int Samples = 384;

    /// <summary>
    /// The rise a walker meets moving one probe's length: the highest column it
    /// would have to clear, minus the one it stands on. Anything above the step
    /// allowance stops them dead.
    /// </summary>
    private static int[] RiseHistogram(TerrainGenerator generator, int size)
    {
        int[] histogram = new int[16];

        for (int z = 0; z < size; z++)
        for (int x = 0; x < size; x++)
        {
            int here = generator.SurfaceY(x, z, 0);

            int highest = here;
            for (int step = 1; step <= ProbeVoxels; step++)
            {
                highest = System.Math.Max(highest, generator.SurfaceY(x + step, z, 0));
            }

            int rise = System.Math.Clamp(highest - here, 0, histogram.Length - 1);
            histogram[rise]++;
        }

        return histogram;
    }

    [Fact]
    public void StepHeightClearsAlmostEveryRise()
    {
        var generator = new TerrainGenerator();
        int[] histogram = RiseHistogram(generator, Samples);

        long total = 0;
        foreach (int count in histogram) total += count;

        int allowance = (int)(VoxelConstants.StepHeightMeters / VoxelConstants.VoxelSize);

        long blocked = 0;
        for (int rise = allowance + 1; rise < histogram.Length; rise++) blocked += histogram[rise];

        long cumulative = 0;
        for (int rise = 0; rise < 8; rise++)
        {
            cumulative += histogram[rise];
            output.WriteLine($"rise <= {rise} voxels ({rise * VoxelConstants.VoxelSize:F2} m): "
                           + $"{100.0 * cumulative / total:F3}%  (this bucket {histogram[rise]})");
        }

        output.WriteLine($"step allowance {allowance} voxels: {100.0 * blocked / total:F3}% of the "
                       + $"world is a wall to a walker");

        // This is a distribution guard, not a demand that the entire world be
        // walkable. Rare steep faces give mountains structure; a material fraction
        // of blocked columns would instead make ordinary cross-country travel fail.
        Assert.True(100.0 * blocked / total < 1.0,
            $"{100.0 * blocked / total:F3}% of columns block a {allowance}-voxel step.");
    }
}
