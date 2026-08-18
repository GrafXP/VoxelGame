using System;
using System.Collections.Generic;

namespace VoxelGame;

public enum TreeKind : byte
{
    Broadleaf,
    Conifer,
    Acacia,
    Jungle,
}

public enum SmallPlantKind : byte
{
    Grass,
    Flower,
    Reed,
    Mushroom,
    DryGrass,
    Fern,
    Succulent,
}

public readonly record struct PlantSite(int SurfaceY, BiomeSample Biome);

public readonly record struct TreePlacement(
    int CellX,
    int CellZ,
    int X,
    int Z,
    int GroundY,
    int TrunkHeight,
    TreeKind Kind,
    byte TintIndex);

public readonly record struct SmallPlantPlacement(
    int X,
    int Z,
    int GroundY,
    SmallPlantKind Kind,
    byte TintIndex);

public sealed class PlantLayout(TreePlacement[] trees, SmallPlantPlacement[] smallPlants)
{
    public static readonly PlantLayout Empty = new([], []);

    public TreePlacement[] Trees { get; } = trees;
    public SmallPlantPlacement[] SmallPlants { get; } = smallPlants;
}

/// <summary>
/// Stateless plant placement and voxel shapes. Every candidate is derived from
/// its global placement cell; a column scans a padded cell range and writes only
/// intersections with its own chunks, so generation order cannot affect a tree.
/// </summary>
public sealed class PlantGenerator
{
    private readonly int _seed;

    public PlantGenerator(int seed) => _seed = seed;

    public PlantLayout BuildColumn(
        int chunkX,
        int chunkZ,
        Func<int, int, PlantSite> siteAt,
        Func<int, int, int, int?>? groundAt = null)
    {
        int minX = Coords.ChunkToWorldAxis(chunkX);
        int minZ = Coords.ChunkToWorldAxis(chunkZ);
        int maxX = minX + VoxelConstants.ChunkSize - 1;
        int maxZ = minZ + VoxelConstants.ChunkSize - 1;
        int spacing = Math.Max(1,
            (int)MathF.Round(VoxelConstants.PlantSpacingMeters / VoxelConstants.VoxelSize));
        int pad = VoxelConstants.MaxPlantRadiusVoxels;
        int minCellX = Coords.FloorDiv(minX - pad, spacing);
        int maxCellX = Coords.FloorDiv(maxX + pad, spacing);
        int minCellZ = Coords.FloorDiv(minZ - pad, spacing);
        int maxCellZ = Coords.FloorDiv(maxZ + pad, spacing);
        var trees = new List<TreePlacement>();

        for (int cellZ = minCellZ; cellZ <= maxCellZ; cellZ++)
        for (int cellX = minCellX; cellX <= maxCellX; cellX++)
        {
            TreePlacement? candidate = TreeAtCell(cellX, cellZ, spacing, siteAt, groundAt);
            if (candidate is not TreePlacement tree) continue;
            if (tree.X + pad < minX || tree.X - pad > maxX
                || tree.Z + pad < minZ || tree.Z - pad > maxZ)
            {
                continue;
            }
            trees.Add(tree);
        }

        int smallSpacing = VoxelConstants.SmallPlantSpacingVoxels;
        int minSmallX = Coords.FloorDiv(minX, smallSpacing);
        int maxSmallX = Coords.FloorDiv(maxX, smallSpacing);
        int minSmallZ = Coords.FloorDiv(minZ, smallSpacing);
        int maxSmallZ = Coords.FloorDiv(maxZ, smallSpacing);
        var small = new List<SmallPlantPlacement>();

        for (int cellZ = minSmallZ; cellZ <= maxSmallZ; cellZ++)
        for (int cellX = minSmallX; cellX <= maxSmallX; cellX++)
        {
            SmallPlantPlacement? candidate = SmallPlantAtCell(
                cellX, cellZ, smallSpacing, siteAt, groundAt);
            if (candidate is SmallPlantPlacement plant
                && plant.X >= minX && plant.X <= maxX
                && plant.Z >= minZ && plant.Z <= maxZ)
            {
                small.Add(plant);
            }
        }

        return trees.Count == 0 && small.Count == 0
            ? PlantLayout.Empty
            : new PlantLayout(trees.ToArray(), small.ToArray());
    }

    public void ApplyTrees(Chunk chunk, PlantLayout layout)
    {
        if (chunk.Key.Lod != 0 || layout.Trees.Length == 0) return;

        int minX = Coords.ChunkToWorldAxis(chunk.Key.X);
        int minY = Coords.ChunkToWorldAxis(chunk.Key.Y);
        int minZ = Coords.ChunkToWorldAxis(chunk.Key.Z);
        int maxX = minX + VoxelConstants.ChunkSize - 1;
        int maxY = minY + VoxelConstants.ChunkSize - 1;
        int maxZ = minZ + VoxelConstants.ChunkSize - 1;

        foreach (TreePlacement tree in layout.Trees)
        {
            if (tree.X + VoxelConstants.MaxPlantRadiusVoxels < minX
                || tree.X - VoxelConstants.MaxPlantRadiusVoxels > maxX
                || tree.Z + VoxelConstants.MaxPlantRadiusVoxels < minZ
                || tree.Z - VoxelConstants.MaxPlantRadiusVoxels > maxZ
                || tree.GroundY + 1 > maxY
                || tree.GroundY + 48 < minY)
            {
                continue;
            }

            foreach ((int x, int y, int z, VoxelType type) in Voxels(tree))
            {
                if (x < minX || x > maxX || y < minY || y > maxY || z < minZ || z > maxZ)
                {
                    continue;
                }

                int lx = x - minX;
                int ly = y - minY;
                int lz = z - minZ;
                VoxelType existing = chunk.Get(lx, ly, lz);
                if (type == VoxelType.Leaves)
                {
                    if (existing == VoxelType.Air) chunk.Set(lx, ly, lz, type);
                }
                else if (existing is VoxelType.Air or VoxelType.Leaves)
                {
                    chunk.Set(lx, ly, lz, type);
                }
            }
        }
    }

    /// <summary>
    /// Finds sparse decorations on generated cave floors. Ownership is entirely
    /// inside <paramref name="chunk"/> and every roll hashes the global voxel
    /// coordinate, so the result is independent of generation and mesh order.
    /// </summary>
    public SmallPlantPlacement[] BuildCavePlants(Chunk chunk, HeightCache column)
    {
        if (chunk.Key.Lod != 0 || chunk.IsUniform) return [];

        int spacing = VoxelConstants.SmallPlantSpacingVoxels;
        int baseX = Coords.ChunkToWorldAxis(chunk.Key.X);
        int baseY = Coords.ChunkToWorldAxis(chunk.Key.Y);
        int baseZ = Coords.ChunkToWorldAxis(chunk.Key.Z);
        var plants = new List<SmallPlantPlacement>();

        for (int cellZ = 0; cellZ < VoxelConstants.ChunkSize / spacing; cellZ++)
        for (int cellX = 0; cellX < VoxelConstants.ChunkSize / spacing; cellX++)
        {
            int wx = baseX + cellX * spacing
                + (int)(Unit(Hash(cellX + Coords.FloorDiv(baseX, spacing),
                                 cellZ + Coords.FloorDiv(baseZ, spacing), 0x8DA6B343u)) * spacing);
            int wz = baseZ + cellZ * spacing
                + (int)(Unit(Hash(cellX + Coords.FloorDiv(baseX, spacing),
                                 cellZ + Coords.FloorDiv(baseZ, spacing), 0xD8163841u)) * spacing);
            int lx = wx - baseX;
            int lz = wz - baseZ;
            int surface = column.SurfaceY(lx, lz);
            byte tint = column.BiomeAt(lx, lz).TintIndex;

            for (int ly = 1; ly < VoxelConstants.ChunkSize; ly++)
            {
                int rootY = baseY + ly;
                if (rootY >= surface - VoxelConstants.CaveCeilingVoxels) continue;
                if (chunk.Get(lx, ly, lz) != VoxelType.Air
                    || !chunk.Get(lx, ly - 1, lz).IsOpaque())
                {
                    continue;
                }
                if (Unit(Hash3(wx, rootY, wz, 0xA24BAED5u)) >= 0.12f) continue;
                plants.Add(new SmallPlantPlacement(
                    wx, wz, rootY - 1, SmallPlantKind.Mushroom, tint));
            }
        }

        return plants.ToArray();
    }

    /// <summary>Conservative merge-aware ceiling used by the per-tree budget regression.</summary>
    public static int QuadBudget(TreePlacement tree)
    {
        // AO can split each of a coarse block's six sides into four quads. The
        // trunk's long flat sides/caps need at most twelve more. This is a true
        // worst-case ceiling; ordinary trees merge far below it.
        int blocks = tree.Kind switch
        {
            TreeKind.Broadleaf => 19,
            TreeKind.Conifer => 20,
            TreeKind.Acacia => 18,
            TreeKind.Jungle => 19,
            _ => 20,
        };
        return blocks * 24 + 12;
    }

    public static IEnumerable<(int X, int Y, int Z, VoxelType Type)> Voxels(TreePlacement tree)
    {
        int lattice = VoxelConstants.FoliageLatticeVoxels;
        int trunkMinX = tree.X;
        int trunkMinZ = tree.Z;
        for (int y = tree.GroundY + 1; y <= tree.GroundY + tree.TrunkHeight; y++)
        for (int z = trunkMinZ; z < trunkMinZ + 2; z++)
        for (int x = trunkMinX; x < trunkMinX + 2; x++)
        {
            yield return (x, y, z, VoxelType.Trunk);
        }

        int centerX = Coords.FloorDiv(tree.X, lattice) * lattice;
        int centerZ = Coords.FloorDiv(tree.Z, lattice) * lattice;
        int centerY = Coords.FloorDiv(tree.GroundY + tree.TrunkHeight, lattice) * lattice;

        IEnumerable<(int X, int Y, int Z)> blocks = tree.Kind switch
        {
            TreeKind.Broadleaf => BroadleafBlocks(),
            TreeKind.Conifer => ConiferBlocks(),
            TreeKind.Acacia => AcaciaBlocks(),
            TreeKind.Jungle => JungleBlocks(),
            _ => BroadleafBlocks(),
        };
        foreach ((int bx, int by, int bz) in blocks)
        foreach (var voxel in Block(centerX + bx * lattice, centerY + by * lattice,
                                    centerZ + bz * lattice, lattice))
        {
            yield return voxel;
        }
    }

    private TreePlacement? TreeAtCell(
        int cellX,
        int cellZ,
        int spacing,
        Func<int, int, PlantSite> siteAt,
        Func<int, int, int, int?>? groundAt)
    {
        int margin = 2;
        int x = cellX * spacing + margin
            + (int)(Unit(Hash(cellX, cellZ, 0xA511E9B3u)) * (spacing - margin * 2));
        int z = cellZ * spacing + margin
            + (int)(Unit(Hash(cellX, cellZ, 0x63D83595u)) * (spacing - margin * 2));
        PlantSite site = siteAt(x, z);
        if (site.SurfaceY <= VoxelConstants.SeaLevelVoxels + VoxelConstants.BeachHeightVoxels)
        {
            return null;
        }

        BiomeSample biome = site.Biome;
        if (Unit(Hash(cellX, cellZ, 0xC2B2AE35u)) >= biome.TreeDensity) return null;

        int? resolvedGround = groundAt is null
            ? site.SurfaceY
            : groundAt(x, z, site.SurfaceY);
        if (resolvedGround is not int ground
            || ground <= VoxelConstants.SeaLevelVoxels + VoxelConstants.BeachHeightVoxels)
        {
            return null;
        }

        TreeKind kind = SelectTreeKind(biome, Unit(Hash(cellX, cellZ, 0xB5297A4Du)));
        float heightRoll = Unit(Hash(cellX, cellZ, 0x27D4EB2Fu));
        int trunkHeight = kind switch
        {
            TreeKind.Conifer => 24 + (int)(heightRoll * 8f),
            TreeKind.Acacia => 16 + (int)(heightRoll * 5f),
            TreeKind.Jungle => 28 + (int)(heightRoll * 9f),
            _ => 20 + (int)(heightRoll * 5f),
        };
        if (ground + trunkHeight + 8 >= VoxelConstants.WorldHeightVoxels) return null;

        return new TreePlacement(
            cellX, cellZ, x, z, ground, trunkHeight, kind, biome.TintIndex);
    }

    private SmallPlantPlacement? SmallPlantAtCell(
        int cellX,
        int cellZ,
        int spacing,
        Func<int, int, PlantSite> siteAt,
        Func<int, int, int, int?>? groundAt)
    {
        int x = cellX * spacing + (int)(Unit(Hash(cellX, cellZ, 0x165667B1u)) * spacing);
        int z = cellZ * spacing + (int)(Unit(Hash(cellX, cellZ, 0xD3A2646Cu)) * spacing);
        PlantSite site = siteAt(x, z);
        BiomeSample biome = site.Biome;
        float roll = Unit(Hash(cellX, cellZ, 0xFD7046C5u));

        if (site.SurfaceY >= VoxelConstants.SeaLevelVoxels - 3
            && site.SurfaceY <= VoxelConstants.SeaLevelVoxels + 1
            && biome.Moisture > 0.55f
            && roll < 0.34f)
        {
            int? resolvedGround = groundAt is null
                ? site.SurfaceY
                : groundAt(x, z, site.SurfaceY);
            if (resolvedGround is not int ground
                || ground < VoxelConstants.SeaLevelVoxels - 3
                || ground > VoxelConstants.SeaLevelVoxels + 1)
            {
                return null;
            }
            return new SmallPlantPlacement(
                x, z, ground, SmallPlantKind.Reed, biome.TintIndex);
        }

        if (site.SurfaceY <= VoxelConstants.SeaLevelVoxels + VoxelConstants.BeachHeightVoxels)
        {
            return null;
        }

        if (roll >= biome.PlantDensity) return null;

        int? plantGround = groundAt is null
            ? site.SurfaceY
            : groundAt(x, z, site.SurfaceY);
        if (plantGround is not int groundY
            || groundY <= VoxelConstants.SeaLevelVoxels + VoxelConstants.BeachHeightVoxels)
        {
            return null;
        }

        float species = Unit(Hash(cellX, cellZ, 0xB55A4F09u));
        float dry = biome.SavannaWeight + biome.SteppeWeight;
        float lush = biome.JungleWeight + biome.ForestWeight
                   + biome.TaigaWeight + biome.WoodlandWeight;
        SmallPlantKind kind;
        if (biome.DesertWeight + biome.BadlandsWeight > 0.48f)
        {
            kind = SmallPlantKind.Succulent;
        }
        else if (dry > lush && dry > 0.34f)
        {
            kind = SmallPlantKind.DryGrass;
        }
        else if (lush > 0.42f && species < 0.52f)
        {
            kind = SmallPlantKind.Fern;
        }
        else if (biome.MeadowWeight > 0.30f && species < 0.46f || species < 0.10f)
        {
            kind = SmallPlantKind.Flower;
        }
        else
        {
            kind = SmallPlantKind.Grass;
        }
        return new SmallPlantPlacement(x, z, groundY, kind, biome.TintIndex);
    }

    private static TreeKind SelectTreeKind(BiomeSample biome, float roll)
    {
        float acacia = biome.SavannaWeight * 1.15f + biome.SteppeWeight * 0.15f;
        float jungle = biome.JungleWeight * 1.25f;
        float conifer = biome.TaigaWeight * 1.15f
                      + biome.TundraWeight * 0.65f
                      + biome.AlpineWeight * 0.45f
                      + biome.MountainWeight * 0.30f;
        float broadleaf = biome.ForestWeight
                        + biome.WoodlandWeight * 0.90f
                        + biome.SwampWeight * 0.80f
                        + biome.PlainsWeight * 0.25f
                        + biome.MeadowWeight * 0.15f;
        float total = acacia + jungle + conifer + broadleaf;
        if (total <= 0.0001f) return TreeKind.Broadleaf;

        float choice = roll * total;
        if (choice < acacia) return TreeKind.Acacia;
        choice -= acacia;
        if (choice < jungle) return TreeKind.Jungle;
        choice -= jungle;
        return choice < conifer ? TreeKind.Conifer : TreeKind.Broadleaf;
    }

    private static IEnumerable<(int X, int Y, int Z, VoxelType Type)> Block(
        int minX, int minY, int minZ, int size)
    {
        for (int y = minY; y < minY + size; y++)
        for (int z = minZ; z < minZ + size; z++)
        for (int x = minX; x < minX + size; x++)
        {
            yield return (x, y, z, VoxelType.Leaves);
        }
    }

    private static IEnumerable<(int X, int Y, int Z)> BroadleafBlocks()
    {
        for (int z = -2; z <= 2; z++)
        for (int x = -2; x <= 2; x++)
        {
            if (Math.Abs(x) + Math.Abs(z) <= 2) yield return (x, -1, z);
        }
        for (int z = -1; z <= 1; z++)
        for (int x = -1; x <= 1; x++)
        {
            if (Math.Abs(x) + Math.Abs(z) <= 1) yield return (x, 0, z);
        }
        yield return (0, 1, 0);
    }

    private static IEnumerable<(int X, int Y, int Z)> ConiferBlocks()
    {
        for (int layer = -2; layer <= 1; layer++)
        {
            int radius = layer <= -1 ? 1 : 0;
            for (int z = -radius; z <= radius; z++)
            for (int x = -radius; x <= radius; x++) yield return (x, layer, z);
        }
    }

    private static IEnumerable<(int X, int Y, int Z)> AcaciaBlocks()
    {
        for (int z = -2; z <= 2; z++)
        for (int x = -2; x <= 2; x++)
        {
            if (Math.Abs(x) + Math.Abs(z) <= 2) yield return (x, 0, z);
        }
        for (int z = -1; z <= 1; z++)
        for (int x = -1; x <= 1; x++)
        {
            if (Math.Abs(x) + Math.Abs(z) <= 1) yield return (x, 1, z);
        }
    }

    private static IEnumerable<(int X, int Y, int Z)> JungleBlocks()
    {
        for (int layer = -1; layer <= 0; layer++)
        for (int z = -1; z <= 1; z++)
        for (int x = -1; x <= 1; x++) yield return (x, layer, z);
        yield return (0, 1, 0);
    }

    private uint Hash(int x, int z, uint salt)
    {
        unchecked
        {
            uint h = (uint)_seed ^ salt;
            h ^= (uint)x * 0x9E3779B9u;
            h = (h << 17) | (h >> 15);
            h ^= (uint)z * 0x85EBCA6Bu;
            h ^= h >> 16;
            h *= 0x7FEB352Du;
            h ^= h >> 15;
            h *= 0x846CA68Bu;
            return h ^ (h >> 16);
        }
    }

    private uint Hash3(int x, int y, int z, uint salt)
    {
        unchecked
        {
            uint h = Hash(x, z, salt);
            h ^= (uint)y * 0x27D4EB2Fu;
            h ^= h >> 16;
            h *= 0x7FEB352Du;
            return h ^ (h >> 15);
        }
    }

    private static float Unit(uint value) => (value >> 8) * (1f / 16_777_216f);
}
