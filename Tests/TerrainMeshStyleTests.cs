using VoxelGame;
using Xunit;

namespace VoxelGame.Tests;

public class TerrainMeshStyleTests
{
    [Theory]
    [InlineData("cube", TerrainMeshStyle.Cubes)]
    [InlineData("CUBES", TerrainMeshStyle.Cubes)]
    [InlineData("flat", TerrainMeshStyle.Heightfield)]
    [InlineData("smooth", TerrainMeshStyle.Heightfield)]
    [InlineData("surface", TerrainMeshStyle.Heightfield)]
    [InlineData("heightfield", TerrainMeshStyle.Heightfield)]
    [InlineData("faceted", TerrainMeshStyle.Faceted)]
    [InlineData("surface-nets", TerrainMeshStyle.Organic)]
    public void ParsesFriendlyNames(string text, TerrainMeshStyle expected)
    {
        Assert.True(TerrainMeshStyles.TryParse(text, out TerrainMeshStyle actual));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void CycleWrapsThroughEveryStyle()
    {
        Assert.Equal(TerrainMeshStyle.Heightfield, TerrainMeshStyle.Cubes.Next());
        Assert.Equal(TerrainMeshStyle.Faceted, TerrainMeshStyle.Heightfield.Next());
        Assert.Equal(TerrainMeshStyle.Organic, TerrainMeshStyle.Faceted.Next());
        Assert.Equal(TerrainMeshStyle.Cubes, TerrainMeshStyle.Organic.Next());
    }

    [Fact]
    public void RejectsUnknownStyle()
    {
        Assert.False(TerrainMeshStyles.TryParse("wireframe", out _));
    }
}
