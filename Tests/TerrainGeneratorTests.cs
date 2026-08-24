using System;
using System.Collections.Generic;
using Xunit.Abstractions;
using Xunit;

namespace VoxelGame.Tests;

/// <summary>
/// Phase 3's "done when" is a seamless landscape across a grid of chunks, with
/// everything well below ground reporting uniform without ever allocating. Both
/// halves of that are checked here — seamlessness structurally rather than by
/// eye, because a one-voxel crack at a chunk border is invisible in a screenshot
/// and obvious the moment you walk into it.
/// </summary>
public class TerrainGeneratorTests(ITestOutputHelper output)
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

    [Fact]
    public void SurfaceSampleMatchesTheGeneratorsExistingQueries()
    {
        TerrainSurfaceSample sample = Gen.SurfaceAt(-37, 81, 0);

        Assert.Equal(Gen.GetHeight(-37, 81, 0), sample.Height);
        Assert.Equal(Gen.SurfaceMaterialAt(-37, 81, 0), sample.Material);
        Assert.Equal(Gen.BiomeTintAt(-37, 81, 0), sample.Tint);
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
    public void MacroTerrainContainsDeliberatelyUnwalkableHeightfieldCliffs()
    {
        // Macro crevasses intentionally violate the old walkability constraint.
        // HeightCache's padded border bound now keeps uniform stone beside a drop
        // eligible for meshing, so a step larger than the soil profile is visual
        // terrain rather than a missing cliff wall.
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

        Assert.True(worst > VoxelConstants.SoilDepthVoxels * 4,
            $"steepest one-voxel step was only {worst} voxels");
    }

    [Fact]
    public void EveryGeneratedSurfaceStaysInsideTheBoundedOverhangBand()
    {
        // End to end: the generated top must remain inside the overhang term's
        // advertised hard bound. A value outside it makes HeightCache unsound.
        HeightCache column = Gen.BuildColumn(0, 0);
        Chunk[] stack = GenerateStack(column, 0, 0);

        for (int lz = 0; lz < Size; lz += 5)
        for (int lx = 0; lx < Size; lx += 5)
        {
            int heightmap = column.SurfaceY(lx, lz);
            int band = column.OverhangBand(lx, lz);
            int actual = TopSolidY(stack, lx, lz);

            Assert.InRange(
                actual,
                heightmap - band,
                heightmap + band);
            Assert.False(SolidAt(stack, lx, actual + 1, lz), $"solid voxel above top at ({lx}, {lz})");
            Assert.True(SolidAt(stack, lx, 0, lz), $"bedrock missing at ({lx}, {lz})");
        }
    }

    [Fact]
    public void OverhangFieldProducesColumnsThatAreNotHeightfields()
    {
        int undercutColumns = 0;
        int mouthColumns = 0;
        int sampledColumns = 0;
        (int X, int Z)? nearestMouth = null;
        int nearestMouthDistanceSquared = int.MaxValue;
        (int X, int Z)? nearestPassableMouth = null;
        int nearestPassableDistanceSquared = int.MaxValue;
        int playerVoxels = (int)MathF.Ceiling(
            VoxelConstants.PlayerHeightMeters / VoxelConstants.VoxelSize);

        for (int cz = -5; cz <= 5; cz++)
        for (int cx = -5; cx <= 5; cx++)
        {
            HeightCache column = Gen.BuildColumn(cx, cz);
            int minY = Math.Max(
                0,
                column.MinSurfaceFloorY(VoxelConstants.OverhangBandVoxels)
                - VoxelConstants.CaveCeilingVoxels);
            int maxY = Math.Min(
                VoxelConstants.WorldHeightVoxels - 1,
                column.MaxSurfaceCeilingY(VoxelConstants.OverhangBandVoxels));
            int minCy = Coords.WorldToChunkAxis(minY);
            int maxCy = Coords.WorldToChunkAxis(maxY);
            var chunks = new Dictionary<int, Chunk>();
            for (int cy = minCy; cy <= maxCy; cy++)
            {
                chunks[cy] = Gen.Generate(new ChunkKey(cx, cy, cz), column);
            }

            for (int lz = 0; lz < Size; lz++)
            for (int lx = 0; lx < Size; lx++)
            {
                int surface = column.SurfaceY(lx, lz);
                int band = column.OverhangBand(lx, lz);
                bool foundTop = false;
                bool foundAirBelowTop = false;
                bool mouth = false;
                int mouthY = -1;

                for (int y = Math.Min(VoxelConstants.WorldHeightVoxels - 1, surface + band);
                     y >= Math.Max(0, surface - band);
                     y--)
                {
                    int cy = Coords.WorldToChunkAxis(y);
                    bool solid = chunks[cy].Get(lx, Coords.WorldToLocalAxis(y), lz).IsOpaque();
                    if (solid && foundAirBelowTop)
                    {
                        undercutColumns++;
                        break;
                    }
                    if (solid) foundTop = true;
                    else if (foundTop) foundAirBelowTop = true;
                }

                for (int y = Math.Max(
                         0,
                         surface - band - VoxelConstants.CaveCeilingVoxels + 1);
                     y <= surface - band;
                     y++)
                {
                    int cy = Coords.WorldToChunkAxis(y);
                    if (!chunks[cy].Get(lx, Coords.WorldToLocalAxis(y), lz).IsOpaque())
                    {
                        mouth = true;
                        mouthY = y;
                        break;
                    }
                }
                if (mouth)
                {
                    mouthColumns++;
                    int worldX = Coords.ChunkToWorldAxis(cx) + lx;
                    int worldZ = Coords.ChunkToWorldAxis(cz) + lz;
                    int distanceSquared = worldX * worldX + worldZ * worldZ;
                    if (distanceSquared < nearestMouthDistanceSquared)
                    {
                        nearestMouth = (worldX, worldZ);
                        nearestMouthDistanceSquared = distanceSquared;
                    }

                    if (lx >= 1 && lx < Size - 1 && lz >= 1 && lz < Size - 1)
                    {
                        bool passable = chunks[Coords.WorldToChunkAxis(mouthY - 1)]
                            .Get(lx, Coords.WorldToLocalAxis(mouthY - 1), lz).IsOpaque();
                        for (int dy = 0; dy < playerVoxels && passable; dy++)
                        for (int dz = -1; dz <= 1 && passable; dz++)
                        for (int dx = -1; dx <= 1 && passable; dx++)
                        {
                            int y = mouthY + dy;
                            passable = chunks[Coords.WorldToChunkAxis(y)]
                                .Get(lx + dx, Coords.WorldToLocalAxis(y), lz + dz)
                                == VoxelType.Air;
                        }

                        for (int y = mouthY;
                             y <= surface + band + 1 && passable;
                             y++)
                        {
                            passable = y > maxY
                                || chunks[Coords.WorldToChunkAxis(y)]
                                    .Get(lx, Coords.WorldToLocalAxis(y), lz)
                                    == VoxelType.Air;
                        }

                        if (passable && distanceSquared < nearestPassableDistanceSquared)
                        {
                            nearestPassableMouth = (worldX, worldZ);
                            nearestPassableDistanceSquared = distanceSquared;
                        }
                    }
                }

                sampledColumns++;
            }
        }

        output.WriteLine($"overhang undercuts: {undercutColumns}/{sampledColumns} columns");
        output.WriteLine($"cave-mouth ceiling breaches: {mouthColumns}/{sampledColumns} columns");
        output.WriteLine($"nearest cave mouth column: {nearestMouth}");
        output.WriteLine($"nearest grounded player-sized mouth: {nearestPassableMouth}");
        Assert.True(undercutColumns > 0, "the 3D surface term still produced a pure heightfield");
        // Mouths need to be common enough to discover inside one loaded region,
        // but still occupy less than two percent of the surface. The old
        // overhang-intersection gate produced only 135 breach columns here and a
        // flood fill could pass through a connection a player would never find.
        Assert.InRange(mouthColumns, sampledColumns / 200, sampledColumns / 50);
        Assert.NotNull(nearestPassableMouth);
    }

    [Fact]
    public void CaveFloorRemainsEightVoxelsThick()
    {
        HeightCache column = Gen.BuildColumn(0, 0);
        Chunk bottom = Gen.Generate(new ChunkKey(0, 0, 0), column);

        for (int z = 0; z < Size; z++)
        for (int y = 0; y < VoxelConstants.CaveFloorVoxels; y++)
        for (int x = 0; x < Size; x++)
        {
            Assert.True(bottom.Get(x, y, z).IsOpaque(), $"floor carved at ({x}, {y}, {z})");
        }
    }

    [Fact]
    public void AGeneratedMouthConnectsTheDeepNetworkToOpenSky()
    {
        // A deterministic mouth near spawn. Build a 3x3-column volume around it,
        // then flood from the protected ceiling breach. Reaching both sides and
        // finding player-sized clearance in the same component proves this is a
        // usable entrance rather than an enclosed or one-voxel pinhole.
        const int MouthX = -133;
        const int MouthZ = 139;
        const int MinChunkX = -6;
        const int MinChunkZ = 3;
        const int ChunkSpan = 3;
        int width = ChunkSpan * Size;
        int depth = ChunkSpan * Size;
        int minX = Coords.ChunkToWorldAxis(MinChunkX);
        int minZ = Coords.ChunkToWorldAxis(MinChunkZ);

        var chunks = new Dictionary<ChunkKey, Chunk>();
        var heights = new int[width * depth];
        var bands = new int[width * depth];
        for (int cz = MinChunkZ; cz < MinChunkZ + ChunkSpan; cz++)
        for (int cx = MinChunkX; cx < MinChunkX + ChunkSpan; cx++)
        {
            HeightCache column = Gen.BuildColumn(cx, cz);
            for (int cy = 0; cy < VoxelConstants.WorldHeightChunks; cy++)
            {
                ChunkKey key = new(cx, cy, cz);
                chunks[key] = Gen.Generate(key, column);
            }

            for (int lz = 0; lz < Size; lz++)
            for (int lx = 0; lx < Size; lx++)
            {
                int x = Coords.ChunkToWorldAxis(cx) + lx - minX;
                int z = Coords.ChunkToWorldAxis(cz) + lz - minZ;
                heights[z * width + x] = column.SurfaceY(lx, lz);
                bands[z * width + x] = column.OverhangBand(lx, lz);
            }
        }

        bool IsAir(int wx, int y, int wz)
        {
            if (y < 0) return false;
            if (y >= VoxelConstants.WorldHeightVoxels) return true;
            ChunkKey key = Coords.WorldToChunk(wx, y, wz);
            return chunks[key].Get(
                Coords.WorldToLocalAxis(wx),
                Coords.WorldToLocalAxis(y),
                Coords.WorldToLocalAxis(wz)) == VoxelType.Air;
        }

        VoxelType Voxel(int wx, int y, int wz)
        {
            if (y < 0) return VoxelType.Stone;
            if (y >= VoxelConstants.WorldHeightVoxels) return VoxelType.Air;
            ChunkKey key = Coords.WorldToChunk(wx, y, wz);
            return chunks[key].Get(
                Coords.WorldToLocalAxis(wx),
                Coords.WorldToLocalAxis(y),
                Coords.WorldToLocalAxis(wz));
        }

        int mouthHeight = heights[(MouthZ - minZ) * width + MouthX - minX];
        int mouthBand = bands[(MouthZ - minZ) * width + MouthX - minX];
        int startY = -1;
        for (int y = mouthHeight
                 - mouthBand
                 - VoxelConstants.CaveCeilingVoxels + 1;
             y <= mouthHeight - mouthBand;
             y++)
        {
            if (IsAir(MouthX, y, MouthZ))
            {
                startY = y;
                break;
            }
        }
        Assert.True(startY >= 0, "the configured mouth no longer breaches the protected ceiling");

        output.WriteLine($"vertical slice through cave mouth at z={MouthZ} "
                       + "(G grass, d dirt, # stone):");
        for (int y = mouthHeight + mouthBand;
             y >= mouthHeight - mouthBand
                - VoxelConstants.CaveCeilingVoxels - 24;
             y--)
        {
            var row = new System.Text.StringBuilder(48);
            for (int x = MouthX - 24; x < MouthX + 24; x++)
            {
                row.Append(Voxel(x, y, MouthZ) switch
                {
                    VoxelType.Air => ' ',
                    VoxelType.Grass => 'G',
                    VoxelType.Dirt => 'd',
                    VoxelType.Sand => 's',
                    VoxelType.Water => '~',
                    _ => '#',
                });
            }
            output.WriteLine(row.ToString());
        }

        int volume = width * depth * VoxelConstants.WorldHeightVoxels;
        var visited = new bool[volume];
        var queue = new Queue<int>();

        int Encode(int x, int y, int z) => (y * depth + z) * width + x;
        void Enqueue(int x, int y, int z)
        {
            if ((uint)x >= width || (uint)z >= depth || (uint)y >= VoxelConstants.WorldHeightVoxels) return;
            int index = Encode(x, y, z);
            if (visited[index] || !IsAir(minX + x, y, minZ + z)) return;
            visited[index] = true;
            queue.Enqueue(index);
        }

        Enqueue(MouthX - minX, startY, MouthZ - minZ);
        bool reachedSky = false;
        bool reachedDeepCave = false;

        while (queue.Count > 0)
        {
            int index = queue.Dequeue();
            int x = index % width;
            int z = index / width % depth;
            int y = index / (width * depth);
            int height = heights[z * width + x];
            int band = bands[z * width + x];

            if (y > height + band) reachedSky = true;
            if (y <= height - band - VoxelConstants.CaveCeilingVoxels)
            {
                reachedDeepCave = true;
            }

            Enqueue(x - 1, y, z);
            Enqueue(x + 1, y, z);
            Enqueue(x, y - 1, z);
            Enqueue(x, y + 1, z);
            Enqueue(x, y, z - 1);
            Enqueue(x, y, z + 1);
        }

        Assert.True(reachedSky, "mouth component never reached open sky");
        Assert.True(reachedDeepCave, "mouth component never reached the deep tunnel network");

        // Flood configuration space too: each point represents the feet of a
        // 3x3x8-voxel player volume. A voxel flood alone can squeeze through a
        // pinhole, reach the sky, then find an unrelated clear patch outdoors.
        int playerVoxels = (int)MathF.Ceiling(
            VoxelConstants.PlayerHeightMeters / VoxelConstants.VoxelSize);
        int lowestFloor = int.MaxValue;
        int highestCeiling = int.MinValue;
        for (int i = 0; i < heights.Length; i++)
        {
            lowestFloor = Math.Min(lowestFloor, heights[i] - bands[i]);
            highestCeiling = Math.Max(highestCeiling, heights[i] + bands[i]);
        }

        int minFootY = Math.Max(
            1,
            lowestFloor - VoxelConstants.CaveCeilingVoxels - Size);
        int maxFootY = Math.Min(
            VoxelConstants.WorldHeightVoxels - playerVoxels,
            highestCeiling + 1);
        int footLevels = maxFootY - minFootY + 1;
        var fitVisited = new bool[width * depth * footLevels];
        var fitState = new byte[fitVisited.Length];
        var fitQueue = new Queue<int>();

        int EncodeFit(int x, int y, int z) => ((y - minFootY) * depth + z) * width + x;
        bool Fits(int x, int y, int z)
        {
            if (x < 1 || x >= width - 1 || z < 1 || z >= depth - 1) return false;
            if (y < minFootY || y > maxFootY) return false;

            int fitIndex = EncodeFit(x, y, z);
            if (fitState[fitIndex] != 0) return fitState[fitIndex] == 2;

            for (int dy = 0; dy < playerVoxels; dy++)
            for (int dz = -1; dz <= 1; dz++)
            for (int dx = -1; dx <= 1; dx++)
            {
                int voxelIndex = Encode(x + dx, y + dy, z + dz);
                if (visited[voxelIndex]) continue;
                fitState[fitIndex] = 1;
                return false;
            }
            fitState[fitIndex] = 2;
            return true;
        }

        void EnqueueFit(int x, int y, int z)
        {
            if (!Fits(x, y, z)) return;
            int index = EncodeFit(x, y, z);
            if (fitVisited[index]) return;
            fitVisited[index] = true;
            fitQueue.Enqueue(index);
        }

        // This plane is above the highest possible generated surface, so it is
        // one connected open-sky seed rather than a hand-picked mouth voxel.
        for (int z = 1; z < depth - 1; z++)
        for (int x = 1; x < width - 1; x++)
        {
            EnqueueFit(x, maxFootY, z);
        }

        bool playerSized = false;
        while (fitQueue.Count > 0 && !playerSized)
        {
            int index = fitQueue.Dequeue();
            int x = index % width;
            int z = index / width % depth;
            int y = index / (width * depth) + minFootY;
            int height = heights[z * width + x];
            int band = bands[z * width + x];

            if (y <= height - band - VoxelConstants.CaveCeilingVoxels
                && Voxel(minX + x, y - 1, minZ + z).IsOpaque())
            {
                playerSized = true;
                break;
            }

            EnqueueFit(x - 1, y, z);
            EnqueueFit(x + 1, y, z);
            EnqueueFit(x, y - 1, z);
            EnqueueFit(x, y + 1, z);
            EnqueueFit(x, y, z - 1);
            EnqueueFit(x, y, z + 1);
        }

        Assert.True(playerSized, "no grounded 0.75 m x 2 m path reaches the deep cave from open sky");
    }

    // ---- The underground skip ----

    [Fact]
    public void MostChunksWellBelowGroundRemainUniformStoneAndAllocateNothing()
    {
        int uniformStone = 0;
        int carved = 0;

        for (int cz = -2; cz <= 2; cz++)
        for (int cx = -2; cx <= 2; cx++)
        {
            HeightCache column = Gen.BuildColumn(cx, cz);
            int stoneLimit = column.MinSurfaceFloorY(VoxelConstants.OverhangBandVoxels)
                - VoxelConstants.SoilDepthVoxels;
            int deepest = Coords.FloorDiv(stoneLimit - (Size - 1), Size);

            for (int cy = 0; cy <= deepest; cy++)
            {
                Chunk chunk = Gen.Generate(new ChunkKey(cx, cy, cz), column);
                if (chunk.IsOpaqueUniform)
                {
                    Assert.True(chunk.Raw.IsEmpty);
                    Assert.Equal(VoxelType.Stone, chunk.UniformValue);
                    uniformStone++;
                }
                else
                {
                    carved++;
                }
            }
        }

        output.WriteLine($"deep terrain census: {uniformStone} uniform stone, {carved} cave chunks");
        Assert.True(uniformStone >= 3 * carved,
            $"only {uniformStone} deep chunks stayed uniform stone; {carved} carried caves");
    }

    [Fact]
    public void ChunksAboveTheTerrainAreUniformAirAndAllocateNothing()
    {
        HeightCache generated = Gen.BuildColumn(0, 0);
        int[] heights = new int[VoxelConstants.ChunkSizeSquared];
        var biomes = new BiomeSample[VoxelConstants.ChunkSizeSquared];
        for (int lz = 0; lz < Size; lz++)
        for (int lx = 0; lx < Size; lx++)
        {
            int index = lz * Size + lx;
            heights[index] = generated.SurfaceY(lx, lz);
            biomes[index] = generated.BiomeAt(lx, lz);
        }
        var column = new HeightCache(0, 0, 0, heights, biomes, PlantLayout.Empty);
        int firstEmpty = Coords.WorldToChunkAxis(
            column.MaxSurfaceY + VoxelConstants.OverhangBandVoxels) + 1;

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
        // the 256 m world has quietly become expensive.
        HeightCache column = Gen.BuildColumn(0, 0);
        int uniform = 0;

        for (int cy = 0; cy < VoxelConstants.WorldHeightChunks; cy++)
        {
            if (Gen.Generate(new ChunkKey(0, cy, 0), column).IsUniform) uniform++;
        }

        Assert.True(uniform > VoxelConstants.WorldHeightChunks / 2,
            $"only {uniform} of {VoxelConstants.WorldHeightChunks} chunks were uniform");
    }

    // ---- Materials ----

    [Fact]
    public void SurfaceRunsLayerGrassThenDirtThenStoneAndCaveRunsStayStone()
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
            int heightmap = column.SurfaceY(lx, lz);
            if (heightmap <= VoxelConstants.SeaLevelVoxels + VoxelConstants.BeachHeightVoxels) continue;

            bool inRun = false;
            int runTop = int.MinValue;
            for (int y = VoxelConstants.WorldHeightVoxels - 1; y >= 0; y--)
            {
                VoxelType actual = VoxelAt(stack, lx, y, lz);
                // This regression owns the terrain material run. Phase 5.4's
                // collidable structure voxels may sit above or touch that run,
                // but they do not change what the underlying surface is.
                if (actual is VoxelType.Trunk or VoxelType.Leaves) continue;
                if (!actual.IsOpaque())
                {
                    inRun = false;
                    continue;
                }

                if (!inRun)
                {
                    runTop = y;
                    inRun = true;
                }

                int depth = runTop - y;
                int band = column.OverhangBand(lx, lz);
                BiomeSample biome = column.BiomeAt(lx, lz);
                int soilDepth = Math.Clamp(
                    (int)MathF.Round(biome.SoilDepthVoxels), 1, VoxelConstants.SoilDepthVoxels);
                VoxelType surface = runTop >= biome.SnowLineVoxels
                    ? VoxelType.Snow
                    : TerrainGenerator.SurfaceMaterial(biome);
                VoxelType expected;
                if (runTop < heightmap - band || depth >= soilDepth)
                {
                    expected = VoxelType.Stone;
                }
                else if (depth == 0)
                {
                    expected = surface;
                }
                else
                {
                    expected = surface switch
                    {
                        VoxelType.Sand or VoxelType.RedSand or VoxelType.Mud => surface,
                        VoxelType.Gravel or VoxelType.Stone => VoxelType.Stone,
                        _ => VoxelType.Dirt,
                    };
                }
                Assert.True(expected == actual,
                    $"({lx}, {y}, {lz}) heightmap {heightmap}, band {band}, "
                    + $"run top {runTop}, depth {depth}: expected {expected}, got {actual}");
            }

            checkedColumns++;
        }

        Assert.True(checkedColumns > 0, "found no inland column to check");
    }

    [Fact]
    public void SurfacesAtOrBelowTheWaterLineAreSand()
    {
        // A surface exactly at the water line has no water voxel above it; lower
        // terrain is filled through that line by the tests below.
        int[] heights = new int[VoxelConstants.ChunkSizeSquared];
        Array.Fill(heights, VoxelConstants.SeaLevelVoxels);
        var column = new HeightCache(0, 0, 0, heights);
        Chunk[] stack = GenerateStack(column, 0, 0);

        int sea = VoxelConstants.SeaLevelVoxels;

        int top = TopSolidY(stack, 5, 5);
        Assert.InRange(top, sea - VoxelConstants.OverhangBandVoxels, sea + VoxelConstants.OverhangBandVoxels);
        Assert.Equal(VoxelType.Air, VoxelAt(stack, 5, top + 1, 5));
        Assert.Equal(VoxelType.Sand, VoxelAt(stack, 5, top, 5));

        int depth = 1;
        while (depth < VoxelConstants.SoilDepthVoxels
               && VoxelAt(stack, 5, top - depth, 5).IsOpaque())
        {
            Assert.Equal(VoxelType.Sand, VoxelAt(stack, 5, top - depth, 5));
            depth++;
        }
    }

    [Fact]
    public void WaterFillsOnlyAboveTheHeightmapAndNeverFloodsCavesBelowIt()
    {
        int surface = VoxelConstants.SeaLevelVoxels - 20;
        int[] heights = new int[VoxelConstants.ChunkSizeSquared];
        Array.Fill(heights, surface);
        var column = new HeightCache(0, 0, 0, heights);
        Chunk[] stack = GenerateStack(column, 0, 0);

        for (int lz = 0; lz < Size; lz += 5)
        for (int lx = 0; lx < Size; lx += 5)
        {
            for (int y = surface + 1; y <= VoxelConstants.SeaLevelVoxels; y++)
            {
                Assert.Equal(VoxelType.Water, VoxelAt(stack, lx, y, lz));
            }

            for (int y = 0; y <= surface; y++)
            {
                Assert.NotEqual(VoxelType.Water, VoxelAt(stack, lx, y, lz));
            }

            Assert.Equal(VoxelType.Air,
                VoxelAt(stack, lx, VoxelConstants.SeaLevelVoxels + 1, lz));
        }
    }

    [Fact]
    public void FullySubmergedOpenChunksCollapseToUniformWater()
    {
        int[] heights = new int[VoxelConstants.ChunkSizeSquared];
        Array.Fill(heights, 40);
        var column = new HeightCache(0, 0, 0, heights);

        Chunk water = Gen.Generate(new ChunkKey(0, 4, 0), column);

        Assert.True(water.IsUniform);
        Assert.Equal(VoxelType.Water, water.UniformValue);
        Assert.True(water.Raw.IsEmpty);
        Assert.False(water.IsOpaqueUniform);
    }

    [Fact]
    public void SeedContainsBothOpenWaterAndReachableShorelines()
    {
        const int step = 8;
        int sampled = 0;
        int submerged = 0;
        int shoreline = 0;
        (int X, int Z, int DistanceSquared) nearest = (0, 0, int.MaxValue);
        (int X, int Z, int DistanceSquared) nearestShore = (0, 0, int.MaxValue);

        for (int z = -512; z <= 512; z += step)
        for (int x = -512; x <= 512; x += step)
        {
            int height = Gen.SurfaceY(x, z, 0);
            sampled++;
            if (height < VoxelConstants.SeaLevelVoxels - VoxelConstants.BeachHeightVoxels)
            {
                submerged++;
                int distanceSquared = x * x + z * z;
                if (distanceSquared < nearest.DistanceSquared) nearest = (x, z, distanceSquared);
            }

            if (Math.Abs(height - VoxelConstants.SeaLevelVoxels)
                <= VoxelConstants.BeachHeightVoxels)
            {
                shoreline++;
                int distanceSquared = x * x + z * z;
                if (distanceSquared < nearestShore.DistanceSquared)
                {
                    nearestShore = (x, z, distanceSquared);
                }
            }
        }

        float waterFraction = submerged / (float)sampled;
        output.WriteLine($"water coverage {waterFraction:P1}, shoreline probes {shoreline}, "
                       + $"nearest open water ({nearest.X}, {nearest.Z}), "
                       + $"nearest shore ({nearestShore.X}, {nearestShore.Z})");
        output.WriteLine($"shore neighbors W/E/N/S: "
                       + $"{Gen.SurfaceY(nearestShore.X - 32, nearestShore.Z, 0)}/"
                       + $"{Gen.SurfaceY(nearestShore.X + 32, nearestShore.Z, 0)}/"
                       + $"{Gen.SurfaceY(nearestShore.X, nearestShore.Z - 32, 0)}/"
                       + $"{Gen.SurfaceY(nearestShore.X, nearestShore.Z + 32, 0)}");

        Assert.InRange(waterFraction, 0.02f, 0.70f);
        Assert.True(shoreline > sampled / 200, $"only {shoreline} shoreline probes in {sampled}");
        Assert.True(nearest.DistanceSquared < int.MaxValue, "no open water coordinate was found");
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

    [Fact]
    public void MacroMountainsRiseAboveCloudsWithDeepLocalizedDensityBands()
    {
        const int macroSeed = VoxelConstants.WorldSeed ^ unchecked((int)0x94D049BBu);
        var macro = new MacroLandforms(macroSeed);
        MacroLandform nearest = default;
        float nearestDistance = float.PositiveInfinity;

        for (int z = -4; z <= 4; z++)
        for (int x = -4; x <= 4; x++)
        {
            MacroLandform feature = macro.FeatureAt(x, z);
            if (feature.Kind != MacroLandformKind.MountainRange) continue;
            float distance = feature.CenterX * feature.CenterX + feature.CenterZ * feature.CenterZ;
            if (distance >= nearestDistance) continue;
            nearest = feature;
            nearestDistance = distance;
        }

        Assert.Equal(MacroLandformKind.MountainRange, nearest.Kind);

        float highest = float.NegativeInfinity;
        float lowest = float.PositiveInfinity;
        int peakX = 0;
        int peakZ = 0;
        for (int i = -160; i <= 160; i++)
        {
            float u = i / 200f;
            float along = u * nearest.LongRadius;
            float across = MathF.Sin(u * MathF.PI * 1.65f + nearest.BendPhase)
                         * nearest.ShortRadius * 0.28f * (1f - u * u);
            float cos = MathF.Cos(nearest.Angle);
            float sin = MathF.Sin(nearest.Angle);
            int wx = (int)MathF.Round(
                (nearest.CenterX + cos * along - sin * across) / VoxelConstants.VoxelSize);
            int wz = (int)MathF.Round(
                (nearest.CenterZ + sin * along + cos * across) / VoxelConstants.VoxelSize);
            float height = Gen.GetHeight(wx, wz, 0);
            lowest = MathF.Min(lowest, height);
            if (height <= highest) continue;
            highest = height;
            peakX = wx;
            peakZ = wz;
        }

        float peakMeters = highest * VoxelConstants.VoxelSize;
        float cloudTop = VoxelConstants.CloudAltitudeMeters
                       + VoxelConstants.CloudThicknessMaxVoxels
                       * VoxelConstants.CloudVoxelMeters;
        float reliefMeters = (highest - lowest) * VoxelConstants.VoxelSize;
        int peakBand = Gen.OverhangBandAt(peakX, peakZ);

        output.WriteLine($"nearest macro peak ({peakX}, {peakZ} voxels): {peakMeters:F1} m, "
                       + $"chain relief {reliefMeters:F1} m, density band "
                       + $"{peakBand * VoxelConstants.VoxelSize:F1} m");

        Assert.True(peakMeters > cloudTop,
            $"actual terrain peak {peakMeters:F1} m did not clear {cloudTop:F1} m clouds");
        Assert.True(reliefMeters > 100f,
            $"actual chain relief was only {reliefMeters:F1} m");
        Assert.True(peakBand >= VoxelConstants.MountainOverhangBandVoxels * 3 / 4,
            $"mountain density band reached only {peakBand} voxels");

        int outsideX = (int)MathF.Round(
            (nearest.CenterX - MathF.Sin(nearest.Angle) * nearest.ShortRadius * 1.2f)
            / VoxelConstants.VoxelSize);
        int outsideZ = (int)MathF.Round(
            (nearest.CenterZ + MathF.Cos(nearest.Angle) * nearest.ShortRadius * 1.2f)
            / VoxelConstants.VoxelSize);
        Assert.Equal(VoxelConstants.OverhangBandVoxels, Gen.OverhangBandAt(outsideX, outsideZ));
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

    /// <summary>Every chunk of one column, bottom to top — the full 256 m of world.</summary>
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

    private static bool SolidAt(Chunk[] stack, int lx, int worldY, int lz)
    {
        VoxelType type = VoxelAt(stack, lx, worldY, lz);
        return type.IsOpaque() && type is not VoxelType.Trunk and not VoxelType.Leaves;
    }

    private static int TopSolidY(Chunk[] stack, int lx, int lz)
    {
        for (int y = VoxelConstants.WorldHeightVoxels - 1; y >= 0; y--)
        {
            if (SolidAt(stack, lx, y, lz)) return y;
        }
        return -1;
    }
}
