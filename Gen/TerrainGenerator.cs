using System;

namespace VoxelGame;

/// <summary>One continuous primary-height sample and its resolved top material.</summary>
public readonly record struct TerrainSurfaceSample(float Height, VoxelType Material, byte Tint);

/// <summary>
/// Turns a seed and a world position into voxels. A 2D heightmap is the primary
/// driver, per PLAN.md phase 3. Phase 5.2 adds 3D caves and overhangs on a coarse
/// interpolated lattice while keeping the heightmap's whole-chunk early-outs.
///
/// Engine-free and immutable, so a single instance serves every worker thread in
/// phase 4 and the whole thing unit-tests without Godot.
/// </summary>
public sealed class TerrainGenerator
{
    private const int Size = VoxelConstants.ChunkSize;

    private readonly Noise _height;
    private readonly Noise _warpX;
    private readonly Noise _warpZ;
    private readonly BiomeTable _biomes;
    private readonly PlantGenerator _plants;
    private readonly TerrainFeatures _features;
    private readonly MacroLandforms _macroLandforms;
    private readonly CaveCarver _carver;

    public TerrainGenerator(int seed = VoxelConstants.WorldSeed)
    {
        Seed = seed;

        // Three decorrelated fields from one seed. If the warp shared the height
        // field's seed the displacement would correlate with what it displaces,
        // which cancels out into no warp at all in exactly the places it matters.
        _height = new Noise(seed);
        _warpX = new Noise(seed ^ 0x51ED2701);
        _warpZ = new Noise(seed ^ 0x2F1B3A55);
        _biomes = new BiomeTable(seed);
        _plants = new PlantGenerator(seed ^ unchecked((int)0xD1B54A35u));
        _features = new TerrainFeatures(seed ^ unchecked((int)0x9E3779B9u));
        _macroLandforms = new MacroLandforms(seed ^ unchecked((int)0x94D049BBu));
        _carver = new CaveCarver(seed);
    }

    public int Seed { get; }

    /// <summary>
    /// Surface height above <paramref name="wx"/>, <paramref name="wz"/>, where
    /// all three coordinates are in the voxel grid of <paramref name="lod"/>.
    ///
    /// [LOD-ready] The level is honored two ways, both of which matter later
    /// (PLAN.md 6.6). The sample position is converted to *meters* first, so a
    /// point in the world gets the same noise input at every level and coarse
    /// terrain lines up with fine terrain instead of drifting. And the octave
    /// count comes from the level's Nyquist limit, so coarse levels are sampled
    /// directly at their own spacing rather than generated fine and downsampled.
    /// </summary>
    public float GetHeight(int wx, int wz, int lod)
    {
        float cell = VoxelConstants.VoxelSize * (1 << lod);
        return HeightInBaseVoxels(wx * cell, wz * cell, cell, out _) / (1 << lod);
    }

    /// <summary>
    /// Hard vertical density bound at a surface column. Macro mountain envelopes
    /// fade from the ordinary three-metre undercut band to a 24-metre band.
    /// </summary>
    public int OverhangBandAt(int wx, int wz, int lod = 0)
    {
        if (lod != 0) return 0;
        _macroLandforms.TrySample(
            wx * VoxelConstants.VoxelSize,
            wz * VoxelConstants.VoxelSize,
            out MacroLandformSample macro);
        MountainOverhangProfile(macro, out int band, out _);
        return band;
    }

    public BiomeSample BiomeAt(int wx, int wz, int lod)
    {
        float cell = VoxelConstants.VoxelSize * (1 << lod);
        return _biomes.Sample(wx * cell, wz * cell);
    }

    public byte BiomeTintAt(int wx, int wz, int lod) => BiomeAt(wx, wz, lod).TintIndex;

    public TerrainSurfaceSample SurfaceAt(int wx, int wz, int lod)
    {
        float cell = VoxelConstants.VoxelSize * (1 << lod);
        float height = HeightInBaseVoxels(wx * cell, wz * cell, cell, out BiomeSample biome)
            / (1 << lod);
        int surface = (int)MathF.Floor(height);
        int seaLevel = VoxelConstants.SeaLevelVoxels >> lod;
        int beach = VoxelConstants.BeachHeightVoxels >> lod;
        VoxelType material = Material(surface, surface, surface, seaLevel, beach, biome, lod);
        return new TerrainSurfaceSample(height, material, biome.TintIndex);
    }

    /// <summary>
    /// Material on the primary heightfield surface. Alternative heightfield
    /// meshers use this without regenerating a voxel column merely to recover
    /// its biome-aware top color.
    /// </summary>
    public VoxelType SurfaceMaterialAt(int wx, int wz, int lod)
        => SurfaceAt(wx, wz, lod).Material;

    public SmallPlantPlacement[] BuildCavePlants(Chunk chunk, HeightCache column) =>
        _plants.BuildCavePlants(chunk, column);

    /// <summary>World Y of the primary heightmap surface, in the voxel grid of <paramref name="lod"/>.</summary>
    public int SurfaceY(int wx, int wz, int lod) => (int)MathF.Floor(GetHeight(wx, wz, lod));

    /// <summary>
    /// Samples the 32×32 heightmap shared by every chunk in one column. This is
    /// the whole reason chunk generation is cheap: 1,024 noise samples serve all
    /// 32 chunks of the column, and the min/max that falls out of them decides
    /// most of those chunks without touching a voxel.
    /// </summary>
    public HeightCache BuildColumn(int chunkX, int chunkZ, byte lod = 0)
    {
        int[] surface = new int[VoxelConstants.ChunkSizeSquared];
        var biomes = new BiomeSample[VoxelConstants.ChunkSizeSquared];
        int[]? overhangBands = lod == 0 ? new int[VoxelConstants.ChunkSizeSquared] : null;
        float[]? mountainWeights = lod == 0 ? new float[VoxelConstants.ChunkSizeSquared] : null;
        bool hasMountainOverhang = false;
        int baseX = Coords.ChunkToWorldAxis(chunkX);
        int baseZ = Coords.ChunkToWorldAxis(chunkZ);
        float cell = VoxelConstants.VoxelSize * (1 << lod);
        int lodScale = 1 << lod;

        for (int lz = 0; lz < Size; lz++)
        for (int lx = 0; lx < Size; lx++)
        {
            int index = lz * Size + lx;
            surface[index] = (int)MathF.Floor(HeightInBaseVoxels(
                (baseX + lx) * cell,
                (baseZ + lz) * cell,
                cell,
                out BiomeSample biome,
                out MacroLandformSample macro) / lodScale);
            biomes[index] = biome;

            if (overhangBands is not null && mountainWeights is not null)
            {
                MountainOverhangProfile(macro, out int band, out float weight);
                overhangBands[index] = band;
                mountainWeights[index] = weight;
                hasMountainOverhang |= weight > 0f;
            }
        }

        int? minBorderSurfaceCeiling = null;
        if (lod == 0)
        {
            int borderMin = int.MaxValue;
            for (int lz = -1; lz <= Size; lz++)
            for (int lx = -1; lx <= Size; lx++)
            {
                if ((uint)lx < Size && (uint)lz < Size) continue;

                int height = (int)MathF.Floor(HeightInBaseVoxels(
                    (baseX + lx) * cell,
                    (baseZ + lz) * cell,
                    cell,
                    out _,
                    out MacroLandformSample macro));
                MountainOverhangProfile(macro, out int band, out _);
                borderMin = Math.Min(borderMin, height + band);
            }
            minBorderSurfaceCeiling = borderMin;
        }

        PlantLayout plants = PlantLayout.Empty;
        if (lod == 0)
        {
            PlantSite SiteAt(int wx, int wz)
            {
                int lx = wx - baseX;
                int lz = wz - baseZ;
                if ((uint)lx < Size && (uint)lz < Size)
                {
                    int index = lz * Size + lx;
                    return new PlantSite(surface[index], biomes[index]);
                }

                float height = HeightInBaseVoxels(
                    wx * VoxelConstants.VoxelSize,
                    wz * VoxelConstants.VoxelSize,
                    VoxelConstants.VoxelSize,
                    out BiomeSample biome);
                return new PlantSite((int)MathF.Floor(height), biome);
            }

            int? GroundAt(int wx, int wz, int primarySurface) =>
                PlantGroundAt(wx, wz, primarySurface);

            plants = _plants.BuildColumn(chunkX, chunkZ, SiteAt, GroundAt);
        }

        return new HeightCache(
            chunkX,
            chunkZ,
            lod,
            surface,
            biomes,
            plants,
            overhangBands,
            hasMountainOverhang ? mountainWeights : null,
            minBorderSurfaceCeiling);
    }

    /// <summary>Generates one chunk, sampling its column heightmap first. Convenience for tests and one-offs.</summary>
    public Chunk Generate(ChunkKey key) => Generate(key, BuildColumn(key.X, key.Z, key.Lod));

    /// <summary>
    /// Generates one chunk against an already-sampled column. Uniform chunks
    /// return without allocating their array at all — that is the phase 3 payoff,
    /// and it is why the caller passes the column in rather than the chunk
    /// fetching it.
    /// </summary>
    public Chunk Generate(ChunkKey key, HeightCache column)
    {
        // Distant LODs deliberately remain a heightfield. Cave mouths disappearing
        // when they leave LOD0 is an accepted phase-5.2 trade (PLAN.md 6.5).
        if (key.Lod != 0)
        {
            return GenerateHeightfield(key, column);
        }

        int band = VoxelConstants.OverhangBandVoxels;
        int seaLevel = VoxelConstants.SeaLevelVoxels >> key.Lod;
        ChunkFill heightFill = column.Classify(key.Y, band, cavePossible: false);
        if (heightFill == ChunkFill.Air) return Finish(new Chunk(key, VoxelType.Air), column);
        if (heightFill == ChunkFill.Water) return new Chunk(key, VoxelType.Water);

        int bottom = Coords.ChunkToWorldAxis(key.Y);
        int top = bottom + Size - 1;
        // The deep network stops at the protected ceiling. Surface chunks still
        // sample the field because a rare recessed overhang region may act as an
        // intentional mouth through that ceiling.
        bool caveCanReachChunk = top >= VoxelConstants.CaveFloorVoxels;

        CaveField? sampledCaves = caveCanReachChunk ? _carver.SampleCaves(key) : null;
        int lowestMouth = column.MinSurfaceFloorY(band)
            - VoxelConstants.CaveCeilingVoxels
            - VoxelConstants.CaveMouthDepthVoxels;
        bool mouthCanReachChunk = top >= lowestMouth;
        bool cavePossible = sampledCaves?.MayContainTunnel == true
            || mouthCanReachChunk
            && sampledCaves?.MayContain(VoxelConstants.CaveMouthRadius) == true;
        CaveField? caves = cavePossible ? sampledCaves : null;

        CaveField? cavesAbove = null;
        bool anySurfaceProfileCanReach = column.MinSurfaceFloorY(band)
            <= top + VoxelConstants.SoilDepthVoxels;
        if (anySurfaceProfileCanReach && column.MaxSurfaceCeilingY(band) > top)
        {
            CaveField sampledAbove = _carver.SampleCaves(key.Offset(0, 1, 0));
            if (sampledAbove.MayContain(VoxelConstants.CaveMouthRadius))
                cavesAbove = sampledAbove;
        }

        if (column.Classify(key.Y, band, cavePossible) == ChunkFill.Stone)
        {
            return new Chunk(key, VoxelType.Stone);
        }

        TrilinearField overhangs = _carver.SampleOverhangs(key);
        TrilinearField? overhangsAbove = column.MaxSurfaceCeilingY(band) > top
            ? _carver.SampleOverhangs(key.Offset(0, 1, 0))
            : null;
        bool mountainBandCanReachChunk = column.HasMountainOverhang
            && top + VoxelConstants.SoilDepthVoxels >= column.MinSurfaceFloorY(band)
            && bottom <= column.MaxSurfaceCeilingY(band);
        TrilinearField? mountainOverhangs = mountainBandCanReachChunk
            ? _carver.SampleMountainOverhangs(key)
            : null;
        TrilinearField? mountainOverhangsAbove = mountainBandCanReachChunk
            && column.MaxSurfaceCeilingY(band) > top
            ? _carver.SampleMountainOverhangs(key.Offset(0, 1, 0))
            : null;

        var chunk = new Chunk(key, VoxelType.Air);
        int beach = VoxelConstants.BeachHeightVoxels >> key.Lod;

        for (int lz = 0; lz < Size; lz++)
        for (int lx = 0; lx < Size; lx++)
        {
            int surface = column.SurfaceY(lx, lz);
            int columnBand = column.OverhangBand(lx, lz);
            float mountainWeight = column.MountainOverhangWeight(lx, lz);
            BiomeSample biome = column.BiomeAt(lx, lz);
            // Only inspect above the chunk when a surface-connected soil profile
            // can actually reach back into it. Far underground every solid here
            // is stone, and a cave crossing the upper boundary starts a stone cave
            // floor either way, so sampling another chunk would change no answer.
            bool surfaceProfileCanReach = surface - columnBand
                <= top + VoxelConstants.SoilDepthVoxels;
            int start = surfaceProfileCanReach
                ? Math.Min(top + VoxelConstants.SoilDepthVoxels, surface + columnBand)
                : top;
            bool inSolidRun = false;
            int runTop = int.MinValue;

            for (int y = start; y >= bottom; y--)
            {
                bool solid = SolidAt(
                    lx,
                    lz,
                    y,
                    bottom,
                    surface,
                    columnBand,
                    mountainWeight,
                    caves,
                    cavesAbove,
                    overhangs,
                    overhangsAbove,
                    mountainOverhangs,
                    mountainOverhangsAbove);

                if (!solid)
                {
                    inSolidRun = false;
                    continue;
                }

                if (!inSolidRun)
                {
                    runTop = y;
                    inSolidRun = true;
                }

                if (y > top) continue;

                // Only a run connected to the bounded surface band receives a
                // surface profile. A new run under cave air is a cave floor and
                // stays stone, even though it too has a topmost solid voxel.
                VoxelType material = runTop >= surface - columnBand
                    ? Material(y, runTop, surface, seaLevel, beach, biome, key.Lod)
                    : VoxelType.Stone;
                chunk.Set(lx, y - bottom, lz, material);
            }

            // Water is defined against the authoritative heightmap, not against
            // carved air. That keeps every cave below the primary surface dry
            // without a flood fill or fluid simulation.
            int waterBottom = Math.Max(bottom, surface + 1);
            int waterTop = Math.Min(top, seaLevel);
            for (int y = waterBottom; y <= waterTop; y++)
            {
                chunk.Set(lx, y - bottom, lz, VoxelType.Water);
            }
        }

        // A chunk the classifier called Mixed can still come out uniform when the
        // surface only grazes it — every column solid to the top, or none of them
        // solid at all. Collapsing gets the 32 KB back and lets it skip meshing.
        return Finish(chunk, column);
    }

    private Chunk Finish(Chunk chunk, HeightCache column)
    {
        _plants.ApplyTrees(chunk, column.Plants);
        chunk.TryCollapse();
        return chunk;
    }

    private Chunk GenerateHeightfield(ChunkKey key, HeightCache column)
    {
        switch (column.Classify(key.Y))
        {
            case ChunkFill.Air: return new Chunk(key, VoxelType.Air);
            case ChunkFill.Stone: return new Chunk(key, VoxelType.Stone);
            case ChunkFill.Water: return new Chunk(key, VoxelType.Water);
        }

        var chunk = new Chunk(key, VoxelType.Air);
        int bottom = Coords.ChunkToWorldAxis(key.Y);
        int seaLevel = VoxelConstants.SeaLevelVoxels >> key.Lod;
        int beach = VoxelConstants.BeachHeightVoxels >> key.Lod;

        for (int lz = 0; lz < Size; lz++)
        for (int lx = 0; lx < Size; lx++)
        {
            int surface = column.SurfaceY(lx, lz);
            BiomeSample biome = column.BiomeAt(lx, lz);
            int topLocal = Math.Min(Size - 1, surface - bottom);

            for (int ly = 0; ly <= topLocal; ly++)
            {
                chunk.Set(lx, ly, lz,
                    Material(bottom + ly, surface, surface, seaLevel, beach, biome, key.Lod));
            }

            int waterBottom = Math.Max(0, surface + 1 - bottom);
            int waterTop = Math.Min(Size - 1, seaLevel - bottom);
            for (int ly = waterBottom; ly <= waterTop; ly++)
            {
                chunk.Set(lx, ly, lz, VoxelType.Water);
            }
        }

        chunk.TryCollapse();
        return chunk;
    }

    private static bool SolidAt(
        int lx,
        int lz,
        int worldY,
        int chunkBottom,
        int surface,
        int band,
        float mountainWeight,
        CaveField? caves,
        CaveField? cavesAbove,
        TrilinearField overhangs,
        TrilinearField? overhangsAbove,
        TrilinearField? mountainOverhangs,
        TrilinearField? mountainOverhangsAbove)
    {
        bool solid;

        if (worldY < surface - band)
        {
            solid = true;
        }
        else if (worldY > surface + band)
        {
            solid = false;
        }
        else
        {
            int localY = worldY - chunkBottom;
            TrilinearField field = localY < Size
                ? overhangs
                : overhangsAbove ?? throw new InvalidOperationException("Missing overhang field above chunk.");
            int sampleY = localY < Size ? localY : localY - Size;
            float ordinaryDensity = Math.Clamp(
                field.Sample(lx, sampleY, lz) * VoxelConstants.OverhangStrength,
                -1f,
                1f);
            float density = ordinaryDensity;
            if (mountainWeight > 0f)
            {
                TrilinearField mountainField = localY < Size
                    ? mountainOverhangs
                        ?? throw new InvalidOperationException("Missing mountain overhang field.")
                    : mountainOverhangsAbove
                        ?? throw new InvalidOperationException("Missing mountain overhang field above chunk.");
                float mountainDensity = Math.Clamp(
                    mountainField.Sample(lx, sampleY, lz)
                        * VoxelConstants.MountainOverhangStrength,
                    -1f,
                    1f);
                density += (mountainDensity - density) * mountainWeight;
            }
            solid = worldY <= surface + band * density;
        }

        if (!solid || caves is null && cavesAbove is null) return solid;
        if (worldY < VoxelConstants.CaveFloorVoxels) return true;
        int ly = worldY - chunkBottom;
        CaveField? caveField = ly < Size ? caves : cavesAbove;
        if (caveField is null) return solid;
        int caveSampleY = ly < Size ? ly : ly - Size;
        if ((uint)caveSampleY >= Size) return solid;

        int ceiling = surface - band - VoxelConstants.CaveCeilingVoxels;
        float radius = worldY > ceiling - VoxelConstants.CaveMouthDepthVoxels
            ? VoxelConstants.CaveMouthRadius
            : VoxelConstants.CaveThreshold;
        return !caveField.IsTunnel(lx, caveSampleY, lz, radius);
    }

    /// <summary>
    /// Resolves the final generated top voxel for vegetation. The primary
    /// heightmap can differ from this by the full overhang band, which is why
    /// using it directly left plants visibly floating or buried.
    /// </summary>
    private int? PlantGroundAt(int wx, int wz, int surface)
    {
        _macroLandforms.TrySample(
            wx * VoxelConstants.VoxelSize,
            wz * VoxelConstants.VoxelSize,
            out MacroLandformSample macro);
        MountainOverhangProfile(macro, out int band, out float mountainWeight);
        int top = Math.Min(VoxelConstants.WorldHeightVoxels - 1, surface + band);
        int bottom = Math.Max(0, surface - band);

        for (int y = top; y >= bottom; y--)
        {
            float ordinaryDensity = Math.Clamp(
                _carver.SampleOverhangAt(wx, y, wz) * VoxelConstants.OverhangStrength,
                -1f,
                1f);
            float density = ordinaryDensity;
            if (mountainWeight > 0f)
            {
                float mountainDensity = Math.Clamp(
                    _carver.SampleMountainOverhangAt(wx, y, wz)
                        * VoxelConstants.MountainOverhangStrength,
                    -1f,
                    1f);
                density += (mountainDensity - density) * mountainWeight;
            }
            if (y > surface + band * density) continue;

            if (y >= VoxelConstants.CaveFloorVoxels)
            {
                int ceiling = surface - band - VoxelConstants.CaveCeilingVoxels;
                float radius = y > ceiling - VoxelConstants.CaveMouthDepthVoxels
                    ? VoxelConstants.CaveMouthRadius
                    : VoxelConstants.CaveThreshold;
                if (_carver.IsTunnelAt(wx, y, wz, radius)) continue;
            }

            return y;
        }

        // A surface cave mouth can remove the whole bounded surface band. It is
        // not a valid place to grow a tree or a floating tuft above the opening.
        return null;
    }

    /// <summary>
    /// Material by depth below the surface (PLAN.md phase 3): grass, then dirt,
    /// then stone, with sand near the water line.
    ///
    /// <paramref name="soilDepth"/> is deliberately measured in the level's own
    /// voxels rather than meters, so it agrees exactly with the margin
    /// <see cref="HeightCache.Classify"/> uses. A coarse level therefore gets a
    /// thicker soil band in world terms, which is invisible — only the topmost
    /// voxel of a column is ever drawn.
    /// </summary>
    private static VoxelType Material(
        int y,
        int runTop,
        int surfaceY,
        int seaLevel,
        int beach,
        BiomeSample biome,
        int lod)
    {
        int depth = runTop - y;
        int soilDepth = Math.Clamp(
            (int)MathF.Round(biome.SoilDepthVoxels), 1, VoxelConstants.SoilDepthVoxels);

        if (depth >= soilDepth) return VoxelType.Stone;

        bool beachSurface = surfaceY <= seaLevel + beach && biome.SwampWeight < 0.34f;
        if (beachSurface) return VoxelType.Sand;
        if (depth == 0 && runTop >= biome.SnowLineVoxels / (1 << lod)) return VoxelType.Snow;

        VoxelType surface = SurfaceMaterial(biome);
        if (depth == 0) return surface;
        return surface switch
        {
            VoxelType.Sand or VoxelType.RedSand or VoxelType.Mud => surface,
            VoxelType.Gravel or VoxelType.Stone => VoxelType.Stone,
            _ => VoxelType.Dirt,
        };
    }

    /// <summary>
    /// Blended categorical surface cover. Each biome contributes a distribution
    /// rather than one hard material; the 48 m selector turns those weights into
    /// broad connected patches and naturally interleaves materials in ecotones.
    /// </summary>
    public static VoxelType SurfaceMaterial(BiomeSample biome)
    {
        float grass = biome.PlainsWeight
                    + biome.ForestWeight * 0.72f
                    + biome.TundraWeight * 0.50f
                    + biome.MountainWeight * 0.25f
                    + biome.SavannaWeight * 0.22f
                    + biome.JungleWeight * 0.38f
                    + biome.TaigaWeight * 0.32f
                    + biome.MeadowWeight
                    + biome.SteppeWeight * 0.18f
                    + biome.WoodlandWeight * 0.72f;
        float moss = biome.ForestWeight * 0.28f
                   + biome.JungleWeight * 0.62f
                   + biome.SwampWeight * 0.28f
                   + biome.WoodlandWeight * 0.18f;
        float dryGrass = biome.SavannaWeight * 0.78f + biome.SteppeWeight * 0.72f;
        float podzol = biome.TaigaWeight * 0.58f + biome.WoodlandWeight * 0.10f;
        float mud = biome.SwampWeight * 0.72f;
        float sand = biome.DesertWeight * 0.82f;
        float redSand = biome.BadlandsWeight * 0.68f;
        float gravel = biome.DesertWeight * 0.18f
                     + biome.TundraWeight * 0.35f
                     + biome.MountainWeight * 0.35f
                     + biome.TaigaWeight * 0.10f
                     + biome.BadlandsWeight * 0.22f
                     + biome.AlpineWeight * 0.20f
                     + biome.SteppeWeight * 0.10f;
        float stone = biome.MountainWeight * 0.40f
                    + biome.BadlandsWeight * 0.10f
                    + biome.AlpineWeight * 0.38f;
        float snow = biome.TundraWeight * 0.15f + biome.AlpineWeight * 0.42f;

        float selector = biome.SurfacePatch;
        float cumulative = grass;
        if (selector < cumulative) return VoxelType.Grass;
        cumulative += moss;
        if (selector < cumulative) return VoxelType.Moss;
        cumulative += dryGrass;
        if (selector < cumulative) return VoxelType.DryGrass;
        cumulative += podzol;
        if (selector < cumulative) return VoxelType.Podzol;
        cumulative += mud;
        if (selector < cumulative) return VoxelType.Mud;
        cumulative += sand;
        if (selector < cumulative) return VoxelType.Sand;
        cumulative += redSand;
        if (selector < cumulative) return VoxelType.RedSand;
        cumulative += gravel;
        if (selector < cumulative) return VoxelType.Gravel;
        cumulative += stone;
        if (selector < cumulative) return VoxelType.Stone;
        return snow > 0f ? VoxelType.Snow : VoxelType.Grass;
    }

    /// <summary>
    /// The height field itself, taking meters and returning LOD0 voxels.
    /// <paramref name="cell"/> is the sampling grid spacing in meters, which is
    /// what the Nyquist octave clamp keys off.
    /// </summary>
    private float HeightInBaseVoxels(float mx, float mz, float cell, out BiomeSample biome) =>
        HeightInBaseVoxels(mx, mz, cell, out biome, out _);

    private float HeightInBaseVoxels(
        float mx,
        float mz,
        float cell,
        out BiomeSample biome,
        out MacroLandformSample macro)
    {
        biome = _biomes.Sample(mx, mz);
        float voxels = BaseTerrainHeight(mx, mz, cell, biome, out float dx, out float dz);

        // Reuse part of the broad domain warp so compact feature outlines do not
        // reveal their placement grid as perfect ellipses. Plateaus, basins and
        // terraces anchor to the broad height at their own center, which lets
        // their cores become genuinely flat instead of inheriting the base hill.
        float featureX = mx + dx * 0.45f;
        float featureZ = mz + dz * 0.45f;
        if (_features.TrySample(featureX, featureZ, out TerrainFeature feature, out float shape, out float support))
        {
            float anchor = feature.Kind == TerrainFeatureKind.Ridge
                ? voxels
                : BaseTerrainHeight(
                    feature.CenterX,
                    feature.CenterZ,
                    cell,
                    _biomes.Sample(feature.CenterX, feature.CenterZ),
                    out _,
                    out _);
            voxels = TerrainFeatures.ApplyHeight(feature, shape, support, voxels, anchor);
        }

        // Ranges and canyon systems are a separate, horizon-scale layer. Apply
        // them last so the 96 m local landmarks add detail without flattening
        // the much broader silhouette.
        if (_macroLandforms.TrySample(mx, mz, out macro))
            voxels = MacroLandforms.ApplyHeight(macro, voxels, biome);
        else
            macro = default;

        // Leave a voxel of floor and a voxel of sky, so no column is ever bottomless
        // or pokes through the top of the world.
        return Math.Clamp(voxels, 1f, VoxelConstants.WorldHeightVoxels - 2f);
    }

    private static void MountainOverhangProfile(
        MacroLandformSample macro,
        out int band,
        out float weight)
    {
        if (macro.Kind != MacroLandformKind.MountainRange)
        {
            band = VoxelConstants.OverhangBandVoxels;
            weight = 0f;
            return;
        }

        float t = Math.Clamp((macro.Envelope - 0.06f) / 0.64f, 0f, 1f);
        weight = t * t * (3f - 2f * t);
        band = (int)MathF.Round(
            VoxelConstants.OverhangBandVoxels
            + (VoxelConstants.MountainOverhangBandVoxels
                - VoxelConstants.OverhangBandVoxels) * weight);
    }

    private float BaseTerrainHeight(
        float mx,
        float mz,
        float cell,
        BiomeSample biome,
        out float dx,
        out float dz)
    {
        int octaves = Noise.OctavesForCell(
            VoxelConstants.TerrainOctaves,
            VoxelConstants.TerrainWavelengthMeters,
            VoxelConstants.TerrainLacunarity,
            cell);

        int warpOctaves = Noise.OctavesForCell(
            VoxelConstants.DomainWarpOctaves,
            VoxelConstants.DomainWarpWavelengthMeters,
            VoxelConstants.TerrainLacunarity,
            cell);

        // Domain warping: push the sample position around with a second noise
        // field before reading the height. Plain fBm produces symmetric blobs;
        // displacing its input stretches and folds them into ridges and valleys
        // that look eroded rather than lumpy.
        float wu = mx / VoxelConstants.DomainWarpWavelengthMeters;
        float wv = mz / VoxelConstants.DomainWarpWavelengthMeters;

        dx = _warpX.Fbm2D(wu, wv, warpOctaves,
            VoxelConstants.TerrainLacunarity, VoxelConstants.TerrainGain)
            * VoxelConstants.DomainWarpMeters * biome.DomainWarpScale;
        dz = _warpZ.Fbm2D(wu, wv, warpOctaves,
            VoxelConstants.TerrainLacunarity, VoxelConstants.TerrainGain)
            * VoxelConstants.DomainWarpMeters * biome.DomainWarpScale;

        float h = _height.Fbm2D(
            (mx + dx) / VoxelConstants.TerrainWavelengthMeters,
            (mz + dz) / VoxelConstants.TerrainWavelengthMeters,
            octaves,
            VoxelConstants.TerrainLacunarity,
            biome.TerrainGain);

        return VoxelConstants.TerrainBaseVoxels + biome.HeightOffsetVoxels
            + h * VoxelConstants.TerrainAmplitudeVoxels * biome.AmplitudeScale;
    }
}
