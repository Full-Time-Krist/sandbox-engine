using Shared.Blocks;
using Shared.Content;
using Shared.Voxels;

namespace Server.Tests;

public sealed class BiomeTerrainGeneratorTests
{
    private static readonly BaseBlocks Blocks = BaseBlocks.From(GameContent.Load().Blocks);

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(0, 64, 1)]
    [InlineData(128, 0, 2)]
    [InlineData(0, -64, 3)]
    public void BiomeAtFixedCoordinates(int x, int z, int expected)
    {
        var generator = new BiomeTerrainGenerator(Blocks, seed: 43);
        Assert.Equal((BiomeTerrainGenerator.Biome)expected, generator.Climate(x, z).Biome);
    }

    [Fact]
    public void SurfaceHeight_ChangesSmoothlyAcrossChunkBorders()
    {
        var generator = new BiomeTerrainGenerator(Blocks, seed: 43);
        foreach (var (x, z) in new[] { (31, 0), (-1, -32), (63, 287), (-321, 1023) })
        {
            Assert.InRange(Math.Abs(generator.SurfaceHeight(x, z) - generator.SurfaceHeight(x + 1, z)), 0, 8);
            Assert.InRange(Math.Abs(generator.SurfaceHeight(x, z) - generator.SurfaceHeight(x, z + 1)), 0, 8);
        }
    }

    [Theory]
    [InlineData(128, 0, false)]
    [InlineData(-416, -416, true)]
    public void BiomeSurface_UsesExpectedGround(int x, int z, bool stone)
    {
        var generator = new BiomeTerrainGenerator(Blocks, seed: 43);
        var topY = generator.SurfaceHeight(x, z) - 1;
        var chunk = generator.Generate(new ChunkPos(x >> ChunkMath.Bits, topY >> ChunkMath.Bits, z >> ChunkMath.Bits));
        var block = chunk.Get(new LocalPos(x & ChunkMath.Mask, topY & ChunkMath.Mask, z & ChunkMath.Mask));
        Assert.Equal(stone ? Blocks.Stone : Blocks.Sand, block);
    }

    [Fact]
    public void Chunks_AreIndependentOfOrderAndThreads()
    {
        var generator = new BiomeTerrainGenerator(Blocks, seed: 43);
        var positions = new[] { new ChunkPos(0, 0, 0), new ChunkPos(1, 1, 0),
            new ChunkPos(-1, 0, -1), new ChunkPos(8, 2, -7), new ChunkPos(8, -1, -7) };
        var sequential = positions.ToDictionary(p => p, p => generator.Generate(p).Blocks.ToArray());
        var parallel = new Chunk[positions.Length];
        Parallel.For(0, positions.Length, i => parallel[i] = generator.Generate(positions[positions.Length - 1 - i]));
        foreach (var chunk in parallel)
            Assert.True(chunk.Blocks.SequenceEqual(sequential[chunk.Position]));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(-1, -1)]
    [InlineData(8, -7)]
    public void NaturalTops_MatchGeneratedBlocks(int chunkX, int chunkZ)
    {
        var generator = new BiomeTerrainGenerator(Blocks, seed: 43);
        var tops = generator.NaturalTops(chunkX, chunkZ);
        var chunks = Enumerable.Range(-2, 8).Select(y => generator.Generate(new ChunkPos(chunkX, y, chunkZ))).ToArray();
        var map = new ChunkMap();
        foreach (var chunk in chunks)
            map.Set(chunk);
        for (var lx = 0; lx < ChunkMath.Size; lx++)
        for (var lz = 0; lz < ChunkMath.Size; lz++)
        {
            var x = chunkX * ChunkMath.Size + lx;
            var z = chunkZ * ChunkMath.Size + lz;
            var top = tops[lx + lz * ChunkMath.Size];
            Assert.False(map.GetBlock(new BlockPos(x, top - 1, z)).IsAir, $"Под высотой {top} воздух в ({x}, {z})");
            for (var y = top; y < 192; y++)
                Assert.True(map.GetBlock(new BlockPos(x, y, z)).IsAir, $"Над высотой {top} блок в ({x}, {y}, {z})");
        }
    }

    [Fact]
    public void SpawnColumn_HasSolidGroundAndNoTreeInBody()
    {
        var generator = new BiomeTerrainGenerator(Blocks, seed: 43);
        var (x, z) = generator.SpawnColumnNear(0, 0);
        var h = generator.SurfaceHeight(x, z);
        var chunk = generator.Generate(new ChunkPos(x >> ChunkMath.Bits, h >> ChunkMath.Bits, z >> ChunkMath.Bits));
        var local = new LocalPos(x & ChunkMath.Mask, h & ChunkMath.Mask, z & ChunkMath.Mask);
        Assert.True(chunk.Get(local).IsAir);
        var sky = new NaturalSky(generator);
        Assert.True(sky.IsOpen(x, z, h));
    }
}
