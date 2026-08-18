using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using Xunit.Abstractions;

namespace VoxelGame.Tests;

public class PlantTests(ITestOutputHelper output)
{
    [Fact]
    public void PlacementBordersBudgetsAndChunkGenerationStayDeterministic()
    {
        BiomeSample forest = BiomeSample.Default with
        {
            Moisture = 0.85f,
            Weights = BiomeWeights.Pure(BiomeKind.Forest),
            TreeDensity = 0.82f,
            PlantDensity = 0.28f,
        };
        PlantSite FlatForest(int x, int z) => new(240, forest);
        var placerA = new PlantGenerator(7411);
        var placerB = new PlantGenerator(7411);

        PlantLayout first = placerA.BuildColumn(0, 0, FlatForest);
        PlantLayout second = placerB.BuildColumn(0, 0, FlatForest);
        Assert.True(first.Trees.SequenceEqual(second.Trees));
        Assert.True(first.SmallPlants.SequenceEqual(second.SmallPlants));

        var caveChunk = new Chunk(new ChunkKey(0, 2, 0), VoxelType.Stone);
        for (int ly = 8; ly < VoxelConstants.ChunkSize; ly++)
        for (int lz = 0; lz < VoxelConstants.ChunkSize; lz++)
        for (int lx = 0; lx < VoxelConstants.ChunkSize; lx++)
        {
            caveChunk.Set(lx, ly, lz, VoxelType.Air);
        }
        int[] highSurface = new int[VoxelConstants.ChunkSizeSquared];
        Array.Fill(highSurface, 200);
        var caveColumn = new HeightCache(0, 0, 0, highSurface);
        SmallPlantPlacement[] caveA = placerA.BuildCavePlants(caveChunk, caveColumn);
        SmallPlantPlacement[] caveB = placerB.BuildCavePlants(caveChunk, caveColumn);
        Assert.NotEmpty(caveA);
        Assert.True(caveA.SequenceEqual(caveB));
        Assert.All(caveA, plant => Assert.Equal(SmallPlantKind.Mushroom, plant.Kind));

        TreePlacement? shared = null;
        for (int cx = -2; cx <= 2 && shared is null; cx++)
        {
            PlantLayout left = placerA.BuildColumn(cx, 0, FlatForest);
            PlantLayout right = placerA.BuildColumn(cx + 1, 0, FlatForest);
            int boundary = Coords.ChunkToWorldAxis(cx + 1);
            int minZ = 0;
            int maxZ = VoxelConstants.ChunkSize - 1;

            foreach (TreePlacement tree in left.Trees)
            {
                if (!right.Trees.Contains(tree)) continue;
                bool reachesLeft = false;
                bool reachesRight = false;
                foreach (var voxel in PlantGenerator.Voxels(tree))
                {
                    if (voxel.Z < minZ || voxel.Z > maxZ) continue;
                    if (voxel.X < boundary) reachesLeft = true;
                    if (voxel.X >= boundary) reachesRight = true;
                }
                if (reachesLeft && reachesRight)
                {
                    shared = tree;
                    break;
                }
            }
        }

        Assert.True(shared.HasValue,
            "the padded scan did not reproduce a border-crossing tree from both columns");

        var samples = new[]
        {
            shared!.Value,
            shared.Value with { Kind = TreeKind.Broadleaf },
            shared.Value with { Kind = TreeKind.Conifer },
            shared.Value with { Kind = TreeKind.Acacia },
            shared.Value with { Kind = TreeKind.Jungle },
        };
        foreach (TreePlacement tree in samples)
        {
            int lattice = VoxelConstants.FoliageLatticeVoxels;
            int coarseBlocks = PlantGenerator.Voxels(tree)
                .Where(voxel => voxel.Type == VoxelType.Leaves)
                .Select(voxel => (
                    Coords.FloorDiv(voxel.X, lattice),
                    Coords.FloorDiv(voxel.Y, lattice),
                    Coords.FloorDiv(voxel.Z, lattice)))
                .Distinct()
                .Count();
            int expectedBlocks = tree.Kind switch
            {
                TreeKind.Broadleaf => 19,
                TreeKind.Conifer => 20,
                TreeKind.Acacia => 18,
                TreeKind.Jungle => 19,
                _ => 0,
            };
            Assert.Equal(expectedBlocks, coarseBlocks);
            Assert.True(PlantGenerator.QuadBudget(tree) <= VoxelConstants.TreeQuadBudget,
                $"{tree.Kind} budget {PlantGenerator.QuadBudget(tree)} exceeds "
              + VoxelConstants.TreeQuadBudget);
        }

        const int targetX = 0;
        const int targetZ = 0;
        var isolated = new TerrainGenerator(VoxelConstants.WorldSeed);
        HeightCache isolatedColumn = isolated.BuildColumn(targetX, targetZ);
        var groundChunks = new Dictionary<int, Chunk>();
        int groundedPlacements = 0;
        int largestHeightmapCorrection = 0;

        void AssertGrounded(int wx, int wz, int groundY)
        {
            int cy = Coords.WorldToChunkAxis(groundY);
            if (!groundChunks.TryGetValue(cy, out Chunk? chunk))
            {
                chunk = isolated.Generate(new ChunkKey(targetX, cy, targetZ), isolatedColumn);
                groundChunks[cy] = chunk;
            }
            VoxelType below = chunk.Get(
                Coords.WorldToLocalAxis(wx),
                Coords.WorldToLocalAxis(groundY),
                Coords.WorldToLocalAxis(wz));
            Assert.True(below.IsOpaque()
                     && below is not VoxelType.Trunk and not VoxelType.Leaves,
                $"plant at ({wx}, {groundY + 1}, {wz}) has {below} beneath it");

            int lx = Coords.WorldToLocalAxis(wx);
            int lz = Coords.WorldToLocalAxis(wz);
            largestHeightmapCorrection = Math.Max(
                largestHeightmapCorrection,
                Math.Abs(groundY - isolatedColumn.SurfaceY(lx, lz)));
            groundedPlacements++;
        }

        int columnMinX = Coords.ChunkToWorldAxis(targetX);
        int columnMinZ = Coords.ChunkToWorldAxis(targetZ);
        int columnMaxX = columnMinX + VoxelConstants.ChunkSize - 1;
        int columnMaxZ = columnMinZ + VoxelConstants.ChunkSize - 1;
        foreach (TreePlacement tree in isolatedColumn.Plants.Trees)
        {
            if (tree.X >= columnMinX && tree.X <= columnMaxX
                && tree.Z >= columnMinZ && tree.Z <= columnMaxZ)
            {
                AssertGrounded(tree.X, tree.Z, tree.GroundY);
            }
        }
        foreach (SmallPlantPlacement plant in isolatedColumn.Plants.SmallPlants)
        {
            AssertGrounded(plant.X, plant.Z, plant.GroundY);
        }
        Assert.True(groundedPlacements > 0, "the grounding check found no plants");

        (TreePlacement Tree, int Y)? intersection = FindTreeIntersection(isolatedColumn);
        Assert.True(intersection.HasValue, "the known forest spawn column contains no tree");
        int targetY = Coords.WorldToChunkAxis(intersection!.Value.Y);
        var key = new ChunkKey(targetX, targetY, targetZ);
        Chunk alone = isolated.Generate(key, isolatedColumn);

        var inGrid = new TerrainGenerator(VoxelConstants.WorldSeed);
        HeightCache gridTargetColumn = inGrid.BuildColumn(targetX, targetZ);
        for (int cz = -1; cz <= 1; cz++)
        for (int cx = -1; cx <= 1; cx++)
        {
            if (cx == targetX && cz == targetZ) continue;
            HeightCache neighbor = inGrid.BuildColumn(cx, cz);
            _ = inGrid.Generate(new ChunkKey(cx, targetY, cz), neighbor);
        }
        Chunk surrounded = inGrid.Generate(key, gridTargetColumn);

        int treeVoxels = 0;
        for (int i = 0; i < VoxelConstants.ChunkVoxelCount; i++)
        {
            VoxelType expected = alone.GetByIndex(i);
            Assert.Equal(expected, surrounded.GetByIndex(i));
            if (expected is VoxelType.Trunk or VoxelType.Leaves) treeVoxels++;
        }
        Assert.True(treeVoxels > 0, "the isolation comparison contained no tree voxels");

        output.WriteLine($"border tree {shared.Value.Kind} at ({shared.Value.X}, {shared.Value.Z}); "
                       + $"budgets broadleaf {PlantGenerator.QuadBudget(samples[1])}, "
                       + $"conifer {PlantGenerator.QuadBudget(samples[2])}; "
                       + $"isolated chunk {key} contains {treeVoxels} tree voxels; "
                       + $"{groundedPlacements} plants grounded after corrections up to "
                       + $"{largestHeightmapCorrection} voxels");
    }

    private static (TreePlacement Tree, int Y)? FindTreeIntersection(HeightCache column)
    {
        int minX = Coords.ChunkToWorldAxis(column.ChunkX);
        int minZ = Coords.ChunkToWorldAxis(column.ChunkZ);
        int maxX = minX + VoxelConstants.ChunkSize - 1;
        int maxZ = minZ + VoxelConstants.ChunkSize - 1;

        foreach (TreePlacement tree in column.Plants.Trees)
        foreach (var voxel in PlantGenerator.Voxels(tree))
        {
            if (voxel.X >= minX && voxel.X <= maxX
                && voxel.Z >= minZ && voxel.Z <= maxZ)
            {
                return (tree, voxel.Y);
            }
        }
        return null;
    }
}
