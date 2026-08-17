using System;
using System.Runtime.CompilerServices;

namespace VoxelGame;

/// <summary>
/// World &lt;-&gt; chunk &lt;-&gt; local coordinate conversion. Pure C#, no Godot types,
/// so it is unit-testable without an engine.
///
/// PLAN.md phase 1 calls negative-coordinate floor division the classic silent
/// bug here, and it is: C# integer division truncates toward zero, so
/// <c>-1 / 32 == 0</c> when the chunk containing voxel -1 is chunk -1. Every
/// conversion in the project goes through <see cref="FloorDiv"/> and
/// <see cref="FloorMod"/> — never inline the arithmetic.
/// </summary>
public static class Coords
{
    private const int ChunkSize = VoxelConstants.ChunkSize;

    /// <summary>Integer division that rounds toward negative infinity.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int FloorDiv(int value, int divisor)
    {
        int quotient = value / divisor;
        // Truncation only differs from flooring when the division is inexact
        // and the operands have opposite signs.
        if (value % divisor != 0 && (value < 0) != (divisor < 0))
        {
            quotient--;
        }
        return quotient;
    }

    /// <summary>
    /// Modulo whose result carries the sign of the divisor, so for a positive
    /// divisor it is always in <c>[0, divisor)</c> — a usable array index.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int FloorMod(int value, int divisor)
    {
        int remainder = value % divisor;
        if (remainder != 0 && (remainder < 0) != (divisor < 0))
        {
            remainder += divisor;
        }
        return remainder;
    }

    /// <summary>Which chunk along one axis a world voxel coordinate belongs to.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int WorldToChunkAxis(int world) => FloorDiv(world, ChunkSize);

    /// <summary>Position of a world voxel coordinate inside its chunk, always in [0, ChunkSize).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int WorldToLocalAxis(int world) => FloorMod(world, ChunkSize);

    /// <summary>World voxel coordinate of a chunk's minimum corner along one axis.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ChunkToWorldAxis(int chunk) => chunk * ChunkSize;

    public static ChunkKey WorldToChunk(int wx, int wy, int wz, byte lod = 0) => new(
        WorldToChunkAxis(wx),
        WorldToChunkAxis(wy),
        WorldToChunkAxis(wz),
        lod);

    public static void WorldToLocal(int wx, int wy, int wz, out int lx, out int ly, out int lz)
    {
        lx = WorldToLocalAxis(wx);
        ly = WorldToLocalAxis(wy);
        lz = WorldToLocalAxis(wz);
    }

    /// <summary>
    /// Flat index of a local voxel. X varies fastest, then Z, then Y, so a
    /// horizontal slice at a fixed Y is contiguous — which is what the
    /// heightmap-driven generator and the Y-axis mesh sweep both walk.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int LocalIndex(int x, int y, int z) => (y * ChunkSize + z) * ChunkSize + x;

    public static void IndexToLocal(int index, out int x, out int y, out int z)
    {
        x = index % ChunkSize;
        z = index / ChunkSize % ChunkSize;
        y = index / VoxelConstants.ChunkSizeSquared;
    }

    /// <summary>True if a local coordinate triple is inside a chunk.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool InChunk(int x, int y, int z) =>
        (uint)x < ChunkSize && (uint)y < ChunkSize && (uint)z < ChunkSize;

    /// <summary>
    /// Continuous world position in meters to the world voxel coordinate
    /// containing it. Floors, so it is correct on the negative side of the origin.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int WorldPosToVoxelAxis(float meters) =>
        (int)MathF.Floor(meters / VoxelConstants.VoxelSize);
}
