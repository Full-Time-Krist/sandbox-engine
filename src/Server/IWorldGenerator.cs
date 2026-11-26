using Shared.Blocks;
using Shared.Voxels;

namespace Server;

/// <summary>Генерация блоков, поверхности и естественной высоты неба одной версии мира.</summary>
internal interface IWorldGenerator
{
    int SurfaceHeight(int x, int z);
    (int X, int Z) SpawnColumnNear(int x, int z);
    int[] NaturalTops(int chunkX, int chunkZ);
    Chunk Generate(ChunkPos position);
}

/// <summary>Версия генерации закреплена за миром: новые алгоритмы не меняют неизведанные чанки старого.</summary>
internal static class WorldGeneration
{
    public const int Legacy = 1;
    public const int Biomes = 2;
    public const int Current = Legacy;

    public static IWorldGenerator Create(BaseBlocks blocks, int seed, int version) => version switch
    {
        Legacy => new TerrainGenerator(blocks, seed),
        Biomes => new BiomeTerrainGenerator(blocks, seed),
        _ => throw new InvalidDataException($"Неподдерживаемая версия генерации мира: {version}."),
    };
}
