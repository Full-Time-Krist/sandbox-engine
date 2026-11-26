using Shared.Blocks;
using Shared.Content;
using Shared.Voxels;

namespace Server.Tests;

/// <summary>Фиксированные результаты старого генератора: незнакомые чанки старого мира не должны измениться.</summary>
public sealed class LegacyGenerationSnapshotTests
{
    private static readonly BaseBlocks Blocks = BaseBlocks.From(GameContent.Load().Blocks);

    [Theory]
    [InlineData(0, 0, 0, "DF66F930D96DF45B")]
    [InlineData(1, 0, -1, "4A41DB93F74A3C73")]
    [InlineData(-2, 3, 5, "505C116AE95E2CEA")]
    [InlineData(0, -3, 0, "D7FFA898C80A3AB5")]
    public void ChunkBlocks_KeepLegacyResult(int x, int y, int z, string expected)
    {
        var chunk = WorldGeneration.Create(Blocks, seed: 1, WorldGeneration.Legacy).Generate(new ChunkPos(x, y, z));
        ulong hash = 14695981039346656037;
        foreach (var block in chunk.Blocks)
            hash = unchecked((hash ^ block.Value) * 1099511628211);
        Assert.Equal(expected, hash.ToString("X16"));
    }

    [Theory]
    [InlineData(0, 0, "2C0EECD66DE6EDB1")]
    [InlineData(-3, 5, "36E0EA6EC1129C7C")]
    public void NaturalTops_KeepLegacyResult(int chunkX, int chunkZ, string expected)
    {
        var tops = WorldGeneration.Create(Blocks, seed: 1, WorldGeneration.Legacy).NaturalTops(chunkX, chunkZ);
        ulong hash = 14695981039346656037;
        foreach (var top in tops)
            hash = unchecked((hash ^ (uint)top) * 1099511628211);
        Assert.Equal(expected, hash.ToString("X16"));
    }

    [Fact]
    public void UnsupportedGenerationVersion_IsRefused()
    {
        Assert.Throws<InvalidDataException>(() => WorldGeneration.Create(Blocks, seed: 1, version: 3));
    }
}
