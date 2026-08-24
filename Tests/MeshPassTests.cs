using Xunit;

namespace VoxelGame.Tests;

public class MeshPassTests
{
    [Fact]
    public void OpaquePassContainsTerrainButNotWater()
    {
        Assert.True(MeshPassRules.Contains(VoxelType.Stone, MeshPass.Opaque));
        Assert.True(MeshPassRules.Contains(VoxelType.Cloud, MeshPass.Opaque));
        Assert.False(MeshPassRules.Contains(VoxelType.Water, MeshPass.Opaque));
        Assert.False(MeshPassRules.Contains(VoxelType.Air, MeshPass.Opaque));
    }

    [Fact]
    public void FluidPassContainsOnlyWater()
    {
        Assert.True(MeshPassRules.Contains(VoxelType.Water, MeshPass.Fluid));
        Assert.False(MeshPassRules.Contains(VoxelType.Stone, MeshPass.Fluid));
        Assert.False(MeshPassRules.Contains(VoxelType.Air, MeshPass.Fluid));
    }

    [Fact]
    public void TreePassContainsOnlySolidTreeVoxels()
    {
        Assert.True(MeshPassRules.Contains(VoxelType.Trunk, MeshPass.Trees));
        Assert.True(MeshPassRules.Contains(VoxelType.Leaves, MeshPass.Trees));
        Assert.False(MeshPassRules.Contains(VoxelType.Grass, MeshPass.Trees));
        Assert.False(MeshPassRules.Contains(VoxelType.Water, MeshPass.Trees));
    }

    [Fact]
    public void WaterEmitsOnlyTowardNonOpaqueNonFluidNeighbors()
    {
        Assert.True(MeshPassRules.EmitsBoundary(
            VoxelType.Water, VoxelType.Air, MeshPass.Fluid));
        Assert.False(MeshPassRules.EmitsBoundary(
            VoxelType.Water, VoxelType.Water, MeshPass.Fluid));
        Assert.False(MeshPassRules.EmitsBoundary(
            VoxelType.Water, VoxelType.Sand, MeshPass.Fluid));
    }

    [Fact]
    public void OpaqueTerrainStillEmitsTowardWater()
    {
        Assert.True(MeshPassRules.EmitsBoundary(
            VoxelType.Sand, VoxelType.Water, MeshPass.Opaque));
        Assert.False(MeshPassRules.EmitsBoundary(
            VoxelType.Sand, VoxelType.Stone, MeshPass.Opaque));
    }
}
