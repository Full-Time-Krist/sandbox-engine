using System.Diagnostics;
using Server.Entities;
using Shared;
using Shared.Blocks;
using Shared.Content;
using Shared.Lighting;
using Shared.Voxels;

namespace Server.Tests;

public sealed class CaveTerrainGeneratorTests
{
    private static readonly BlockRegistry Registry = GameContent.Load().Blocks;
    private static readonly BaseBlocks Blocks = BaseBlocks.From(Registry);

    [Fact]
    public void Entrance_ConnectsSurfaceToUndergroundAndSkyMatchesBlocks()
    {
        var generator = new BiomeTerrainGenerator(Blocks, seed: 43);
        var entrance = Assert.IsType<BiomeTerrainGenerator.Entrance>(generator.EntranceInCell(-1, 0));
        Assert.Equal((-44, 36, -11, 1), (entrance.X, entrance.Z, entrance.Floor, entrance.Direction));
        var map = new ChunkMap();
        for (var z = 1; z <= 2; z++)
        for (var y = -1; y <= 0; y++)
            map.Set(generator.Generate(new ChunkPos(entrance.X >> ChunkMath.Bits, y, z)));
        int? previousFloor = null;
        for (var along = 8; along <= 30; along++)
        {
            var z = entrance.Z + entrance.Direction * along;
            var floor = generator.SurfaceHeight(entrance.X, z) - (32 - along) / 2;
            Assert.True(map.GetBlock(new BlockPos(entrance.X, floor, z)).IsAir, $"Проход закрыт на {along}");
            Assert.True(map.GetBlock(new BlockPos(entrance.X, floor + 1, z)).IsAir);
            Assert.False(map.GetBlock(new BlockPos(entrance.X, floor - 1, z)).IsAir, $"Нет пола на {along}");
            if (previousFloor is { } old)
                Assert.InRange(Math.Abs(floor - old), 0, 1);
            previousFloor = floor;
        }
        var mouthZ = entrance.Z + entrance.Direction * 30;
        var surface = generator.SurfaceHeight(entrance.X, mouthZ);
        var top = generator.NaturalTops(entrance.X >> ChunkMath.Bits, mouthZ >> ChunkMath.Bits)
            [(entrance.X & ChunkMath.Mask) + (mouthZ & ChunkMath.Mask) * ChunkMath.Size];
        Assert.Equal(surface - 1, top);
        Assert.True(map.GetBlock(new BlockPos(entrance.X, top, mouthZ)).IsAir);
        Assert.False(map.GetBlock(new BlockPos(entrance.X, top - 1, mouthZ)).IsAir);
        var sky = new NaturalSky(generator);
        Assert.True(sky.IsOpen(entrance.X, mouthZ, top));
        Assert.False(sky.IsOpen(entrance.X, mouthZ, top - 1));
        Assert.False(sky.IsOpen(entrance.X, entrance.Z + entrance.Direction * 20,
            generator.SurfaceHeight(entrance.X, entrance.Z + entrance.Direction * 20) - 3));
    }

    [Fact]
    public void SpawnColumn_AvoidsEntrance()
    {
        var generator = new BiomeTerrainGenerator(Blocks, seed: 43);
        var (x, z) = generator.SpawnColumnNear(-44, 36);
        Assert.True((x + 44) * (x + 44) + (z - 36) * (z - 36) > 64);
        var height = generator.SurfaceHeight(x, z);
        var map = Generate(generator, (height - 1) >> ChunkMath.Bits, (height + 1) >> ChunkMath.Bits,
            x >> ChunkMath.Bits, z >> ChunkMath.Bits);
        Assert.False(map.GetBlock(new BlockPos(x, height - 1, z)).IsAir);
        Assert.True(map.GetBlock(new BlockPos(x, height, z)).IsAir);
        Assert.True(map.GetBlock(new BlockPos(x, height + 1, z)).IsAir);
    }

    [Fact]
    public void NaturalTops_MatchEveryColumnAroundEntrance()
    {
        var generator = new BiomeTerrainGenerator(Blocks, seed: 43);
        var entrance = generator.EntranceInCell(-1, 0)!.Value;
        var map = new ChunkMap();
        for (var chunkX = -2; chunkX <= -1; chunkX++)
        for (var chunkZ = 1; chunkZ <= 2; chunkZ++)
        for (var chunkY = -1; chunkY <= 0; chunkY++)
            map.Set(generator.Generate(new ChunkPos(chunkX, chunkY, chunkZ)));

        for (var x = entrance.X - 4; x <= entrance.X + 4; x++)
        for (var z = entrance.Z - 4; z <= entrance.Z + 36; z++)
        {
            var tops = generator.NaturalTops(x >> ChunkMath.Bits, z >> ChunkMath.Bits);
            var naturalTop = tops[(x & ChunkMath.Mask) + (z & ChunkMath.Mask) * ChunkMath.Size];
            var actualTop = Enumerable.Range(-32, 64)
                .Where(y => !map.GetBlock(new BlockPos(x, y, z)).IsAir)
                .Max() + 1;
            Assert.Equal(actualTop, naturalTop);
        }
    }

    [Fact]
    public void Caves_CrossAllChunkFacesWithoutGenerationOrder()
    {
        var generator = new BiomeTerrainGenerator(Blocks, seed: 43);
        var map = new ChunkMap();
        var positions = (from x in new[] { 0, 1 }
                         from y in new[] { -2, -1 }
                         from z in new[] { 0, 1 }
                         select new ChunkPos(x, y, z)).ToArray();
        foreach (var p in positions.Reverse())
            map.Set(generator.Generate(p));
        var xFace = false;
        var yFace = false;
        var zFace = false;
        for (var y = -64; y <= -9; y++)
        for (var axis = 0; axis < 32; axis++)
        {
            xFace |= map.GetBlock(new BlockPos(31, y, axis)).IsAir && map.GetBlock(new BlockPos(32, y, axis)).IsAir;
            zFace |= map.GetBlock(new BlockPos(axis, y, 31)).IsAir && map.GetBlock(new BlockPos(axis, y, 32)).IsAir;
        }
        for (var x = 0; x < 32; x++)
        for (var z = 0; z < 32; z++)
            yFace |= map.GetBlock(new BlockPos(x, -33, z)).IsAir && map.GetBlock(new BlockPos(x, -32, z)).IsAir;
        Assert.True(xFace, "Нет прохода через грань X в фиксированной области");
        Assert.True(yFace, "Нет прохода через грань Y в фиксированной области");
        Assert.True(zFace, "Нет прохода через грань Z в фиксированной области");
        foreach (var p in positions)
            Assert.True(map.Get(p)!.Blocks.SequenceEqual(generator.Generate(p).Blocks));
    }

    [Fact]
    public void Entrance_ReceivesSkyOnlyThroughOpenColumn()
    {
        var generator = new BiomeTerrainGenerator(Blocks, seed: 43);
        var entrance = generator.EntranceInCell(-1, 0)!.Value;
        var map = Generate(generator, -2, 1, entrance.X >> ChunkMath.Bits, entrance.Z >> ChunkMath.Bits);
        var light = new LightEngine(Registry, map, new NaturalSky(generator));
        foreach (var y in Enumerable.Range(-2, 4).Reverse())
            light.ChunkAdded(map.Get(new ChunkPos(entrance.X >> ChunkMath.Bits, y, entrance.Z >> ChunkMath.Bits))!);
        var top = generator.NaturalTops(entrance.X >> ChunkMath.Bits, entrance.Z >> ChunkMath.Bits)
            [(entrance.X & ChunkMath.Mask) + (entrance.Z & ChunkMath.Mask) * ChunkMath.Size];
        Assert.Equal(15, light.GetSky(new BlockPos(entrance.X, top, entrance.Z)));
        Assert.Equal(0, light.GetSky(new BlockPos(entrance.X, top - 1, entrance.Z)));
    }

    [Fact]
    public void UndergroundPassage_IsDarkUntilTorchIsPlaced()
    {
        var generator = new BiomeTerrainGenerator(Blocks, seed: 43);
        var map = Generate(generator, -2, -1, 0, 0);
        var light = new LightEngine(Registry, map, new NaturalSky(generator));
        light.ChunkAdded(map.Get(new ChunkPos(0, -1, 0))!);
        light.ChunkAdded(map.Get(new ChunkPos(0, -2, 0))!);
        BlockPos? passage = null;
        for (var x = 4; x < 28 && passage == null; x++)
        for (var z = 4; z < 28 && passage == null; z++)
        for (var y = -55; y < -10; y++)
        {
            var pos = new BlockPos(x, y, z);
            if (map.GetBlock(pos).IsAir && !map.GetBlock(new BlockPos(x, y - 1, z)).IsAir
                && map.GetBlock(new BlockPos(x, y + 1, z)).IsAir)
            {
                passage = pos;
                break;
            }
        }
        Assert.True(passage != null, "В фиксированной области нет прохода с полом");
        Assert.Equal(0, light.GetSky(passage.Value));
        Assert.Equal(0, light.GetBlock(passage.Value));
        map.Get(passage.Value.Chunk)!.Set(passage.Value.Local, Registry.Get("base:torch").Id);
        light.BlockChanged(passage.Value);
        Assert.True(light.GetBlock(passage.Value) > 0);
    }

    [Fact]
    public void Zombie_UsesCaveLightAndTorchInVersionTwoWorld()
    {
        var content = GameContent.Load();
        using var world = new World(content.Blocks, Blocks, seed: 43, generatorThreads: 2,
            generationVersion: WorldGeneration.Biomes);
        foreach (var y in new[] { -2, -1, 0 })
            Assert.True(world.TryRequest(new ChunkPos(0, y, 0)));
        var wait = Stopwatch.StartNew();
        while (world.GeneratingCount > 0 && wait.Elapsed < TimeSpan.FromSeconds(20))
        {
            world.CollectGenerated();
            Thread.Sleep(1);
        }
        Assert.Equal(0, world.GeneratingCount);
        Assert.Equal(WorldGeneration.Biomes, world.GenerationVersion);
        BlockPos? cave = null;
        BlockPos torch = default;
        for (var x = 4; x < 27 && cave == null; x++)
        for (var z = 4; z < 27 && cave == null; z++)
        for (var y = -55; y < -10; y++)
        {
            var pos = new BlockPos(x, y, z);
            var beside = new BlockPos(x + 1, y, z);
            if (world.Chunks.GetBlock(pos).IsAir && world.Chunks.GetBlock(new BlockPos(x, y + 1, z)).IsAir
                && world.Chunks.GetBlock(beside).IsAir
                && content.Blocks.CanSupport(world.Chunks.GetBlock(new BlockPos(x, y - 1, z)))
                && content.Blocks.CanSupport(world.Chunks.GetBlock(new BlockPos(x + 1, y - 1, z)))
                && world.Light.GetSky(pos) == 0)
            {
                cave = pos;
                torch = beside;
                break;
            }
        }
        Assert.True(cave != null, "В фиксированной области нет тёмной площадки для моба и факела");
        var feet = new Vector3d(cave.Value.X + 0.5, cave.Value.Y, cave.Value.Z + 0.5);
        var player = feet + new Vector3d(30, 0, 0);
        var zombie = content.Mobs.Get("base:zombie");
        Assert.True(MobSpawningSystem.CanSpawn(zombie, feet, DayCycle.NewWorldTime, world, content.Blocks, [player]));
        Assert.True(world.TrySetBlock(torch, content.Blocks.Get("base:torch").Id));
        Assert.True(world.Light.GetBlock(cave.Value) > 7);
        Assert.False(MobSpawningSystem.CanSpawn(zombie, feet, DayCycle.NewWorldTime, world, content.Blocks, [player]));
    }

    private static ChunkMap Generate(BiomeTerrainGenerator generator, int minY, int maxY, int chunkX, int chunkZ)
    {
        var map = new ChunkMap();
        for (var y = minY; y <= maxY; y++)
            map.Set(generator.Generate(new ChunkPos(chunkX, y, chunkZ)));
        return map;
    }
}
