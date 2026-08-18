using System;

namespace VoxelGame;

/// <summary>
/// A 34³ copy of one chunk plus a one-voxel border taken from all 26 neighbors
/// (PLAN.md section 2). Once built, meshing reads only this buffer: no locks, no
/// neighbor lookups, nothing that can change underfoot. That is what makes the
/// mesher safe to run on a worker thread in phase 4.
///
/// The border has to be the full 26-neighborhood, not just the 6 faces, because
/// ambient occlusion samples diagonally: a corner of a face on the chunk boundary
/// reads voxels offset along two axes at once, which lands in an edge or corner
/// neighbor. One voxel of padding is also exactly enough — every AO sample sits
/// at most one step outside the chunk, which is why the buffer is 34 and not 36.
///
/// Engine-free by design, so it is unit-testable and provably safe off-thread.
/// </summary>
public sealed class PaddedSnapshot
{
    /// <summary>32 voxels of chunk plus one of border on each side.</summary>
    public const int Size = VoxelConstants.ChunkSize + 2;

    public const int VoxelCount = Size * Size * Size;

    private readonly byte[] _data = new byte[VoxelCount];
    private readonly byte[] _tints = new byte[Size * Size];

    private PaddedSnapshot(ChunkKey key) => Key = key;

    /// <summary>The chunk at the center of the snapshot.</summary>
    public ChunkKey Key { get; }

    /// <summary>
    /// Reads a voxel in the center chunk's local coordinates, where every axis
    /// accepts <c>-1 .. ChunkSize</c>. Outside that range is a programming error
    /// and will throw.
    /// </summary>
    public VoxelType Get(int x, int y, int z) => (VoxelType)_data[PaddedIndex(x + 1, y + 1, z + 1)];

    /// <summary>Opaque-occluder test in center-local coordinates. The mesher's AO hot path.</summary>
    public bool IsOpaque(int x, int y, int z) =>
        ((VoxelType)_data[PaddedIndex(x + 1, y + 1, z + 1)]).IsOpaque();

    public bool IsFluid(int x, int y, int z) =>
        ((VoxelType)_data[PaddedIndex(x + 1, y + 1, z + 1)]).IsFluid();

    public byte Tint(int x, int z) => _tints[(z + 1) * Size + x + 1];

    /// <summary>
    /// Copies the center chunk and whatever neighbors <paramref name="neighbors"/>
    /// returns. A missing neighbor reads as air, which is correct for an isolated
    /// chunk and for the edge of the loaded world.
    /// </summary>
    public static PaddedSnapshot Build(
        Chunk center,
        Func<ChunkKey, Chunk?>? neighbors = null,
        Func<int, int, byte>? tintAt = null)
    {
        var snapshot = new PaddedSnapshot(center.Key);

        // The 27 cells of the neighborhood, center included, handled uniformly:
        // each one owns a box of the padded buffer, which is the whole 32³ for
        // the center, a 32×32 slab for a face, a 32-run for an edge, one voxel
        // for a corner.
        for (int oy = -1; oy <= 1; oy++)
        for (int oz = -1; oz <= 1; oz++)
        for (int ox = -1; ox <= 1; ox++)
        {
            bool isCenter = ox == 0 && oy == 0 && oz == 0;
            Chunk? source = isCenter
                ? center
                : neighbors?.Invoke(center.Key.Offset(ox, oy, oz));

            if (source is not null)
            {
                snapshot.CopyRegion(source, ox, oy, oz);
            }
        }

        if (tintAt is not null)
        {
            int baseX = Coords.ChunkToWorldAxis(center.Key.X);
            int baseZ = Coords.ChunkToWorldAxis(center.Key.Z);
            for (int z = -1; z <= VoxelConstants.ChunkSize; z++)
            for (int x = -1; x <= VoxelConstants.ChunkSize; x++)
            {
                snapshot._tints[(z + 1) * Size + x + 1] = tintAt(baseX + x, baseZ + z);
            }
        }

        return snapshot;
    }

    private void CopyRegion(Chunk source, int ox, int oy, int oz)
    {
        (int dstX, int srcX, int countX) = AxisRange(ox);
        (int dstY, int srcY, int countY) = AxisRange(oy);
        (int dstZ, int srcZ, int countZ) = AxisRange(oz);

        if (source.IsUniform)
        {
            // A fresh buffer is already all-air, so uniform air is free.
            if (source.UniformValue == VoxelType.Air) return;

            byte value = (byte)source.UniformValue;
            for (int y = 0; y < countY; y++)
            for (int z = 0; z < countZ; z++)
            {
                _data.AsSpan(PaddedIndex(dstX, dstY + y, dstZ + z), countX).Fill(value);
            }
            return;
        }

        // X is contiguous in both layouts, so each row is a single block copy.
        ReadOnlySpan<byte> voxels = source.Raw;
        for (int y = 0; y < countY; y++)
        for (int z = 0; z < countZ; z++)
        {
            int from = Coords.LocalIndex(srcX, srcY + y, srcZ + z);
            int to = PaddedIndex(dstX, dstY + y, dstZ + z);
            voxels.Slice(from, countX).CopyTo(_data.AsSpan(to, countX));
        }
    }

    /// <summary>
    /// For one axis, where a neighbor at offset <paramref name="offset"/> lands in
    /// the padded buffer, where it is read from in the source chunk, and how many
    /// voxels are involved.
    /// </summary>
    private static (int Dst, int Src, int Count) AxisRange(int offset) => offset switch
    {
        // The neighbor below contributes only its topmost voxel, into padded slot 0.
        -1 => (0, VoxelConstants.ChunkSize - 1, 1),
        0 => (1, 0, VoxelConstants.ChunkSize),
        _ => (VoxelConstants.ChunkSize + 1, 0, 1),
    };

    private static int PaddedIndex(int px, int py, int pz) => (py * Size + pz) * Size + px;
}
