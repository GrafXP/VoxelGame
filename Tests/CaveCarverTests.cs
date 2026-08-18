using System;
using Xunit;
using Xunit.Abstractions;

namespace VoxelGame.Tests;

public class CaveCarverTests(ITestOutputHelper output)
{
    [Fact]
    public void DirectGlobalSamplesMatchTheChunkLatticeExactly()
    {
        var carver = new CaveCarver(4242);
        var keys = new[]
        {
            new ChunkKey(0, 7, 0),
            new ChunkKey(-2, 3, 5),
        };

        foreach (ChunkKey key in keys)
        {
            TrilinearField overhang = carver.SampleOverhangs(key);
            CaveField caves = carver.SampleCaves(key);
            int baseX = Coords.ChunkToWorldAxis(key.X);
            int baseY = Coords.ChunkToWorldAxis(key.Y);
            int baseZ = Coords.ChunkToWorldAxis(key.Z);

            for (int lz = 0; lz < VoxelConstants.ChunkSize; lz += 7)
            for (int ly = 0; ly < VoxelConstants.ChunkSize; ly += 5)
            for (int lx = 0; lx < VoxelConstants.ChunkSize; lx += 6)
            {
                int wx = baseX + lx;
                int wy = baseY + ly;
                int wz = baseZ + lz;
                Assert.Equal(overhang.Sample(lx, ly, lz),
                    carver.SampleOverhangAt(wx, wy, wz));
                Assert.Equal(caves.IsTunnel(lx, ly, lz, VoxelConstants.CaveMouthRadius),
                    carver.IsTunnelAt(wx, wy, wz, VoxelConstants.CaveMouthRadius));
            }
        }
    }

    [Fact]
    public void TrilinearReconstructionStaysInsideItsControlRange()
    {
        int points = TrilinearField.PointCount;
        float[] values = new float[points * points * points];
        for (int i = 0; i < values.Length; i++) values[i] = (i % 37) / 18f - 1f;
        var field = new TrilinearField(values);

        for (int z = 0; z < VoxelConstants.ChunkSize; z++)
        for (int y = 0; y < VoxelConstants.ChunkSize; y++)
        for (int x = 0; x < VoxelConstants.ChunkSize; x++)
        {
            Assert.InRange(field.Sample(x, y, z), field.Min, field.Max);
        }
    }

    [Fact]
    public void AdjacentChunkLatticesShareBitExactBoundaryControls()
    {
        var carver = new CaveCarver(4242);
        TrilinearField left = carver.SampleCaves(new ChunkKey(-2, 3, 5)).First;
        TrilinearField right = carver.SampleCaves(new ChunkKey(-1, 3, 5)).First;
        int last = TrilinearField.PointCount - 1;

        for (int y = 0; y <= last; y++)
        for (int z = 0; z <= last; z++)
        {
            Assert.Equal(left.ControlPoint(last, y, z), right.ControlPoint(0, y, z));
        }
    }

    [Fact]
    public void RejectedChunksContainNoCarvedVoxel()
    {
        var carver = new CaveCarver();
        int rejected = 0;

        for (int cy = 0; cy < 12; cy++)
        for (int cz = -2; cz <= 2; cz++)
        for (int cx = -2; cx <= 2; cx++)
        {
            CaveField field = carver.SampleCaves(new ChunkKey(cx, cy, cz));
            if (field.MayContainTunnel) continue;
            rejected++;

            for (int z = 0; z < VoxelConstants.ChunkSize; z++)
            for (int y = 0; y < VoxelConstants.ChunkSize; y++)
            for (int x = 0; x < VoxelConstants.ChunkSize; x++)
            {
                Assert.False(field.IsTunnel(x, y, z));
            }
        }

        Assert.True(rejected > 0, "the interval bound rejected no chunk, so the test was vacuous");
    }

    [Fact]
    public void LatticeBoundRejectsMostUndergroundChunks()
    {
        var carver = new CaveCarver();
        int total = 0;
        int possible = 0;
        int occupied = 0;
        long carved = 0;

        for (int cy = 1; cy <= 8; cy++)
        for (int cz = -2; cz <= 2; cz++)
        for (int cx = -2; cx <= 2; cx++)
        {
            CaveField field = carver.SampleCaves(new ChunkKey(cx, cy, cz));
            total++;
            if (!field.MayContainTunnel) continue;
            possible++;

            int inChunk = 0;
            for (int z = 0; z < VoxelConstants.ChunkSize; z++)
            for (int y = 0; y < VoxelConstants.ChunkSize; y++)
            for (int x = 0; x < VoxelConstants.ChunkSize; x++)
            {
                if (field.IsTunnel(x, y, z)) inChunk++;
            }

            if (inChunk > 0) occupied++;
            carved += inChunk;
        }

        output.WriteLine($"cave lattice: {possible}/{total} possible, {occupied} actually occupied, "
                       + $"{carved} carved voxels");

        Assert.True(possible < total / 4,
            $"interval bound kept {possible}/{total} chunks instead of rejecting a large majority");
        Assert.True(occupied > 0, "the configured field produced no tunnel voxels");
    }

    [Fact]
    public void TunnelNetworkContainsPlayerSizedPassages()
    {
        var carver = new CaveCarver();
        int passableChunks = 0;
        int playerVoxels = (int)MathF.Ceiling(
            VoxelConstants.PlayerHeightMeters / VoxelConstants.VoxelSize);

        for (int cy = 1; cy <= 8; cy++)
        for (int cz = -2; cz <= 2; cz++)
        for (int cx = -2; cx <= 2; cx++)
        {
            CaveField field = carver.SampleCaves(new ChunkKey(cx, cy, cz));
            if (!field.MayContainTunnel) continue;

            bool passable = false;
            for (int y = 0; y <= VoxelConstants.ChunkSize - playerVoxels && !passable; y += 2)
            for (int z = 1; z < VoxelConstants.ChunkSize - 1 && !passable; z += 2)
            for (int x = 1; x < VoxelConstants.ChunkSize - 1 && !passable; x += 2)
            {
                passable = ClearPrism(field, x, y, z, playerVoxels);
            }

            if (passable) passableChunks++;
        }

        output.WriteLine($"player-sized tunnel sections in {passableChunks}/200 sampled chunks");
        Assert.True(passableChunks >= 10,
            $"only {passableChunks} chunks contained a 0.75 m × 2 m passage");
    }

    private static bool ClearPrism(CaveField field, int centerX, int bottomY, int centerZ, int height)
    {
        for (int y = bottomY; y < bottomY + height; y++)
        for (int z = centerZ - 1; z <= centerZ + 1; z++)
        for (int x = centerX - 1; x <= centerX + 1; x++)
        {
            if (!field.IsTunnel(x, y, z)) return false;
        }
        return true;
    }
}
