using System;

namespace VoxelGame;

/// <summary>
/// Voxel storage for one chunk, using the nullable-array-plus-uniform-value
/// layout from PLAN.md section 2.
///
/// Most chunks in a view volume are pure air, stone, or water. Those cost one byte
/// here instead of 32 KB, and — more importantly than the memory — a uniform
/// chunk has no surface, so it skips snapshotting, meshing, upload and collision
/// entirely. The array is materialized lazily on the first write that actually
/// changes something.
/// </summary>
public sealed class Chunk
{
    private byte[]? _voxels;
    private VoxelType _uniform;

    public Chunk(ChunkKey key, VoxelType fill = VoxelType.Air)
    {
        Key = key;
        _uniform = fill;
    }

    public ChunkKey Key { get; }

    /// <summary>True while the chunk is still a single value with no array behind it.</summary>
    public bool IsUniform => _voxels is null;

    /// <summary>The fill value. Only meaningful while <see cref="IsUniform"/>.</summary>
    public VoxelType UniformValue => _uniform;

    /// <summary>Uniform air — no surface, nothing to draw, nothing to collide with.</summary>
    public bool IsEmpty => _voxels is null && _uniform == VoxelType.Air;

    /// <summary>
    /// Uniform opaque terrain — fully enclosed, so the mesher would emit zero faces for it
    /// anyway. Worth short-circuiting before ever building a snapshot.
    /// </summary>
    public bool IsOpaqueUniform => _voxels is null && _uniform.IsOpaque();

    /// <summary>Backing array, or null while uniform. Read-only view for the mesher.</summary>
    public ReadOnlySpan<byte> Raw => _voxels;

    public VoxelType Get(int x, int y, int z) =>
        _voxels is null ? _uniform : (VoxelType)_voxels[Coords.LocalIndex(x, y, z)];

    public VoxelType GetByIndex(int index) =>
        _voxels is null ? _uniform : (VoxelType)_voxels[index];

    public void Set(int x, int y, int z, VoxelType value) =>
        SetByIndex(Coords.LocalIndex(x, y, z), value);

    public void SetByIndex(int index, VoxelType value)
    {
        if (_voxels is null)
        {
            // Writing the value a uniform chunk already holds changes nothing,
            // so it must not be what forces a 32 KB allocation.
            if (value == _uniform) return;
            Materialize();
        }
        _voxels![index] = (byte)value;
    }

    /// <summary>Collapse back to a single value, releasing the array.</summary>
    public void Fill(VoxelType value)
    {
        _voxels = null;
        _uniform = value;
    }

    /// <summary>
    /// Drop the array if every voxel turned out to be identical. Costs a full
    /// scan, so call it once after bulk generation, never per write.
    /// </summary>
    public bool TryCollapse()
    {
        if (_voxels is null) return true;

        byte first = _voxels[0];
        foreach (byte v in _voxels)
        {
            if (v != first) return false;
        }

        Fill((VoxelType)first);
        return true;
    }

    private void Materialize()
    {
        _voxels = new byte[VoxelConstants.ChunkVoxelCount];
        if (_uniform != VoxelType.Air)
        {
            // Air is 0, which a fresh array already is.
            _voxels.AsSpan().Fill((byte)_uniform);
        }
    }
}
