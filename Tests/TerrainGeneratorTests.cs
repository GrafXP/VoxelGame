using System;
using Xunit;

namespace VoxelGame.Tests;

/// <summary>
/// Phase 3's "done when" is a seamless landscape across a grid of chunks, with
/// everything well below ground reporting uniform without ever allocating. Both
/// halves of that are checked here — seamlessness structurally rather than by
/// eye, because a one-voxel crack at a chunk border is invisible in a screenshot
/// and obvious the moment you walk into it.
/// </summary>
public class TerrainGeneratorTests
{
    private const int Size = VoxelConstants.ChunkSize;

    private static readonly TerrainGenerator Gen = new(VoxelConstants.WorldSeed);

    // ---- Determinism ----

    [Fact]
    public void TheSameSeedProducesTheSameVoxels()
    {
        var a = new TerrainGenerator(4242);
        var b = new TerrainGenerator(4242);

        HeightCache columnA = a.BuildColumn(2, -3);
        HeightCache columnB = b.BuildColumn(2, -3);

        for (int lz = 0; lz < Size; lz++)
        for (int lx = 0; lx < Size; lx++)
        {
            Assert.Equal(columnA.SurfaceY(lx, lz), columnB.SurfaceY(lx, lz));
        }

        int chunkY = Coords.WorldToChunkAxis(columnA.MinSurfaceY);
        Chunk chunkA = a.Generate(new ChunkKey(2, chunkY, -3), columnA);
        Chunk chunkB = b.Generate(new ChunkKey(2, chunkY, -3), columnB);

        Assert.False(chunkA.IsUniform, "picked a uniform chunk — the comparison would be vacuous");
        Assert.True(chunkA.Raw.SequenceEqual(chunkB.Raw));
    }

    [Fact]
    public void DifferentSeedsProduceDifferentTerrain()
    {
        HeightCache a = new TerrainGenerator(1).BuildColumn(0, 0);
        HeightCache b = new TerrainGenerator(2).BuildColumn(0, 0);

        int differences = 0;
        for (int lz = 0; lz < Size; lz++)
        for (int lx = 0; lx < Size; lx++)
        {
            if (a.SurfaceY(lx, lz) != b.SurfaceY(lx, lz)) differences++;
        }

        Assert.True(differences > VoxelConstants.ChunkSizeSquared / 2,
            $"only {differences} of {VoxelConstants.ChunkSizeSquared} columns differed between seeds");
    }

    // ---- Seamlessness ----

    [Fact]
    public void AColumnHeightmapIsAWindowOnOneGlobalField()
    {
        // This is what makes chunk borders seamless: nothing about generation
        // depends on which chunk a voxel is asked about, only on where it is.
        // Negative chunk indices included, because that is where floor division
        // bugs hide.
        foreach (int cx in new[] { -3, -1, 0, 2 })
        foreach (int cz in new[] { -2, 0, 1 })
        {
            HeightCache column = Gen.BuildColumn(cx, cz);
            int baseX = Coords.ChunkToWorldAxis(cx);
            int baseZ = Coords.ChunkToWorldAxis(cz);

            for (int lz = 0; lz < Size; lz += 7)
            for (int lx = 0; lx < Size; lx += 7)
            {
                Assert.Equal(Gen.SurfaceY(baseX + lx, baseZ + lz, 0), column.SurfaceY(lx, lz));
            }
        }
    }

    [Fact]
    public void AdjacentColumnsAgreeAcrossAChunkBorder()
    {
        // The last row of one chunk and the first row of the next are one voxel
        // apart in the world, so their heights must differ by roughly as little
        // as any other neighboring pair — not jump.
        HeightCache left = Gen.BuildColumn(0, 0);
        HeightCache right = Gen.BuildColumn(1, 0);

        for (int lz = 0; lz < Size; lz++)
        {
            int inside = left.SurfaceY(Size - 2, lz);
            int atBorder = left.SurfaceY(Size - 1, lz);
            int acrossBorder = right.SurfaceY(0, lz);

            int step = Math.Abs(acrossBorder - atBorder);
            int reference = Math.Abs(atBorder - inside);

            Assert.True(step <= reference + 2,
                $"height jumps {step} voxels across the border at z={lz} but only {reference} inside");
        }
    }

    [Fact]
    public void TheSurfaceNeverStepsFarEnoughToExposeAUniformStoneChunk()
    {
        // Skipping uniform stone chunks entirely (PLAN.md section 4) is only sound
        // while no such chunk can end up with a face on show. For a pure
        // heightfield that needs the surface to drop by less than the soil margin
        // in a single voxel step — otherwise a neighbor could be air right where
        // a stone chunk's boundary is, and the ground would have a hole in it.
        //
        // The parameters give roughly 3x headroom. This test is the tripwire for
        // anyone raising TerrainAmplitudeVoxels or TerrainOctaves later.
        int worst = 0;

        for (int wz = -128; wz < 128; wz++)
        {
            int previous = Gen.SurfaceY(-128, wz, 0);
            for (int wx = -127; wx < 128; wx++)
            {
                int here = Gen.SurfaceY(wx, wz, 0);
                worst = Math.Max(worst, Math.Abs(here - previous));
                previous = here;
            }
        }

        Assert.True(worst < VoxelConstants.SoilDepthVoxels,
            $"steepest one-voxel step is {worst}, margin is {VoxelConstants.SoilDepthVoxels}");
    }

    [Fact]
    public void EveryColumnOfAGeneratedStackMatchesItsHeightmap()
    {
        // End to end: whatever the heightmap says the surface is, that is where
        // the topmost solid voxel of the generated stack actually lands. A crack
        // at a chunk border would show up here as a column whose top is missing.
        HeightCache column = Gen.BuildColumn(0, 0);
        Chunk[] stack = GenerateStack(column, 0, 0);

        for (int lz = 0; lz < Size; lz += 5)
        for (int lx = 0; lx < Size; lx += 5)
        {
            int expected = column.SurfaceY(lx, lz);

            Assert.True(SolidAt(stack, lx, expected, lz), $"surface voxel missing at ({lx}, {lz})");
            Assert.False(SolidAt(stack, lx, expected + 1, lz), $"solid voxel above the surface at ({lx}, {lz})");
            Assert.True(SolidAt(stack, lx, 0, lz), $"bedrock missing at ({lx}, {lz})");
        }
    }

    // ---- The underground skip ----

    [Fact]
    public void ChunksWellBelowGroundAreUniformStoneAndAllocateNothing()
    {
        HeightCache column = Gen.BuildColumn(0, 0);
        int deepest = Coords.WorldToChunkAxis(column.MinSurfaceY) - 1;

        Assert.True(deepest >= 0, "the test column is too shallow to have a chunk below it");

        for (int cy = 0; cy <= deepest; cy++)
        {
            Chunk chunk = Gen.Generate(new ChunkKey(0, cy, 0), column);

            Assert.True(chunk.IsUniform, $"chunk y={cy} materialized an array");
            Assert.True(chunk.Raw.IsEmpty);
            Assert.True(chunk.IsSolidUniform);
            Assert.Equal(VoxelType.Stone, chunk.UniformValue);
        }
    }

    [Fact]
    public void ChunksAboveTheTerrainAreUniformAirAndAllocateNothing()
    {
        HeightCache column = Gen.BuildColumn(0, 0);
        int firstEmpty = Coords.WorldToChunkAxis(column.MaxSurfaceY) + 1;

        for (int cy = firstEmpty; cy < VoxelConstants.WorldHeightChunks; cy++)
        {
            Chunk chunk = Gen.Generate(new ChunkKey(0, cy, 0), column);

            Assert.True(chunk.IsUniform, $"chunk y={cy} materialized an array");
            Assert.True(chunk.IsEmpty);
            Assert.True(chunk.Raw.IsEmpty);
        }
    }

    [Fact]
    public void MostOfAColumnIsUniform()
    {
        // The whole point of the height cache. If this ever stops being lopsided,
        // the 128 m world has quietly become expensive.
        HeightCache column = Gen.BuildColumn(0, 0);
        int uniform = 0;

        for (int cy = 0; cy < VoxelConstants.WorldHeightChunks; cy++)
        {
            if (Gen.Generate(new ChunkKey(0, cy, 0), column).IsUniform) uniform++;
        }

        Assert.True(uniform >= VoxelConstants.WorldHeightChunks - 4,
            $"only {uniform} of {VoxelConstants.WorldHeightChunks} chunks were uniform");
    }

    // ---- Materials ----

    [Fact]
    public void MaterialsLayerGrassThenDirtThenStone()
    {
        // Read through the whole stack rather than one chunk: the soil band
        // straddles a chunk boundary in about one column in eight, and those are
        // exactly the columns where a layering bug would hide.
        HeightCache column = Gen.BuildColumn(0, 0);
        Chunk[] stack = GenerateStack(column, 0, 0);

        int checkedColumns = 0;

        for (int lz = 0; lz < Size; lz++)
        for (int lx = 0; lx < Size; lx++)
        {
            int surface = column.SurfaceY(lx, lz);

            // Skip the beach, which has its own rule.
            if (surface <= VoxelConstants.SeaLevelVoxels + VoxelConstants.BeachHeightVoxels) continue;

            Assert.Equal(VoxelType.Air, VoxelAt(stack, lx, surface + 1, lz));
            Assert.Equal(VoxelType.Grass, VoxelAt(stack, lx, surface, lz));
            for (int d = 1; d < VoxelConstants.SoilDepthVoxels; d++)
            {
                Assert.Equal(VoxelType.Dirt, VoxelAt(stack, lx, surface - d, lz));
            }
            Assert.Equal(VoxelType.Stone, VoxelAt(stack, lx, surface - VoxelConstants.SoilDepthVoxels, lz));

            checkedColumns++;
        }

        Assert.True(checkedColumns > 0, "found no inland column to check");
    }

    [Fact]
    public void SurfacesAtOrBelowTheWaterLineAreSand()
    {
        // Beaches are the only reason the water line exists yet — nothing renders
        // water until PLAN.md section 9.
        int[] heights = new int[VoxelConstants.ChunkSizeSquared];
        Array.Fill(heights, VoxelConstants.SeaLevelVoxels);
        var column = new HeightCache(0, 0, 0, heights);
        Chunk[] stack = GenerateStack(column, 0, 0);

        int sea = VoxelConstants.SeaLevelVoxels;

        Assert.Equal(VoxelType.Air, VoxelAt(stack, 5, sea + 1, 5));
        Assert.Equal(VoxelType.Sand, VoxelAt(stack, 5, sea, 5));
        Assert.Equal(VoxelType.Sand, VoxelAt(stack, 5, sea - 1, 5));
        // The soil margin still bottoms out in stone; sand is a surface material,
        // not a whole extra layer.
        Assert.Equal(VoxelType.Stone, VoxelAt(stack, 5, sea - VoxelConstants.SoilDepthVoxels, 5));
    }

    [Fact]
    public void HeightsStayInsideTheWorld()
    {
        for (int wz = -600; wz <= 600; wz += 37)
        for (int wx = -600; wx <= 600; wx += 37)
        {
            Assert.InRange(Gen.SurfaceY(wx, wz, 0), 1, VoxelConstants.WorldHeightVoxels - 2);
        }
    }

    // ---- [LOD-ready] ----

    [Fact]
    public void CoarseLevelsSampleTheSameFieldAtTheSameWorldPosition()
    {
        // Coarse terrain must sit on top of fine terrain, not beside it. Levels
        // differ only by the octaves the Nyquist clamp drops, so at LOD1 — where
        // nothing is dropped yet — the two agree to the voxel.
        for (int v = -40; v <= 40; v += 3)
        {
            float fine = Gen.GetHeight(2 * v, 2 * v, 0);
            float coarse = 2f * Gen.GetHeight(v, v, 1);
            Assert.Equal(fine, coarse, 3);
        }
    }

    [Fact]
    public void TheConfiguredTerrainActuallyLosesOctavesAtCoarseLevels()
    {
        // Wires the constants to the clamp: with a 128 m base and 7 octaves the
        // finest wavelength is 2 m, so levels 0-2 keep everything and LOD3 — whose
        // voxels are 2 m and whose Nyquist limit is therefore 4 m — is the first to
        // drop one. If a constants change makes this stop biting, coarse rings are
        // being sampled below Nyquist and will shimmer (PLAN.md 6.6).
        int Octaves(int lod) => Noise.OctavesForCell(
            VoxelConstants.TerrainOctaves,
            VoxelConstants.TerrainWavelengthMeters,
            VoxelConstants.TerrainLacunarity,
            VoxelConstants.VoxelSize * (1 << lod));

        Assert.Equal(VoxelConstants.TerrainOctaves, Octaves(0));
        Assert.True(Octaves(3) < Octaves(0), "no level in the LOD range drops an octave");
        Assert.True(Octaves(4) < Octaves(3));
    }

    [Fact]
    public void DroppedOctavesChangeDetailNotAltitude()
    {
        // LOD3 loses the 2 m octave, which carries about 1.6 voxels of amplitude —
        // and 1.6 LOD0 voxels is a fifth of one LOD3 voxel. If this drifts, distant
        // rings will float above or sink below the ground they border.
        for (int v = -20; v <= 20; v += 3)
        {
            float fine = Gen.GetHeight(8 * v, 8 * v, 0);
            float coarse = 8f * Gen.GetHeight(v, v, 3);
            Assert.True(MathF.Abs(fine - coarse) < 4f,
                $"LOD3 height {coarse} strayed from LOD0 height {fine}");
        }
    }

    [Fact]
    public void CoarseLevelsGenerateWithTheirOwnVoxelUnits()
    {
        // A LOD2 chunk covers 32 m, so its heights and its sea level are both a
        // quarter of the LOD0 numbers. Getting only one of the two scaled would
        // put every distant chunk under water.
        HeightCache fine = Gen.BuildColumn(0, 0, 0);
        HeightCache coarse = Gen.BuildColumn(0, 0, 2);

        Assert.InRange(coarse.MinSurfaceY, fine.MinSurfaceY / 4 - 2, fine.MinSurfaceY / 4 + 2);

        Chunk chunk = Gen.Generate(new ChunkKey(0, Coords.WorldToChunkAxis(coarse.MinSurfaceY), 0, 2), coarse);
        Assert.False(chunk.IsEmpty);
    }

    // ---- Helpers ----

    /// <summary>Every chunk of one column, bottom to top — the full 128 m of world.</summary>
    private static Chunk[] GenerateStack(HeightCache column, int cx, int cz)
    {
        var stack = new Chunk[VoxelConstants.WorldHeightChunks];
        for (int cy = 0; cy < stack.Length; cy++)
        {
            stack[cy] = Gen.Generate(new ChunkKey(cx, cy, cz), column);
        }
        return stack;
    }

    /// <summary>Reads a stack by world Y, so a lookup can cross a chunk boundary freely.</summary>
    private static VoxelType VoxelAt(Chunk[] stack, int lx, int worldY, int lz)
    {
        int cy = Coords.WorldToChunkAxis(worldY);
        if (cy < 0 || cy >= stack.Length) return VoxelType.Air;
        return stack[cy].Get(lx, Coords.WorldToLocalAxis(worldY), lz);
    }

    private static bool SolidAt(Chunk[] stack, int lx, int worldY, int lz) =>
        VoxelAt(stack, lx, worldY, lz).IsSolid();
}
