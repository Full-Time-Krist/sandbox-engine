using Server.Entities;
using Shared;
using Shared.Blocks;
using Shared.Content;
using Shared.Entities;
using Shared.Lighting;
using Shared.Mobs;
using Shared.Voxels;

namespace Server.Tests.Entities;

public sealed class MobSpawningTests : IDisposable
{
    private readonly ContentRegistries _content = GameContent.Load();
    private readonly GameServer _server = TestServers.Create();
    private readonly MobSpawningSystem _spawning;
    private readonly Vector3d _feet;
    private readonly Vector3d _player;
    private readonly BlockPos _floor;
    private readonly ClientSession _session;
    private const long Night = 39 * 60 * GameTime.TicksPerSecond;

    public MobSpawningTests()
    {
        var client = TestServers.JoinAndLoad(_server);
        _session = (ClientSession)_server.ModPlayer(client.PlayerId);
        _spawning = new MobSpawningSystem(_content.Mobs, new Random(1));
        var y = TestServers.TopBlock(_server.World, 30, 0).Y + 4;
        _floor = new BlockPos(30, y, 0);
        _feet = new Vector3d(30.5, y + 1, 0.5);
        _player = _feet - new Vector3d(30, 0, 0);
        TestServers.Teleport(_server, client, _player);
        Floor("base:grass");
    }

    public void Dispose() => _server.Dispose();
    private void Floor(string name) => Assert.True(_server.World.TrySetBlock(_floor, _content.Blocks.Get(name).Id));
    private bool Can(string name, long time = DayCycle.NewWorldTime, IReadOnlyList<Vector3d>? players = null) =>
        MobSpawningSystem.CanSpawn(_content.Mobs.Get(name), _feet, time, _server.World, _content.Blocks, players ?? [_player]);

    [Fact]
    public void Zombie_NightAndDarkCaveAllowed_DaylightAndTorchForbidden()
    {
        Assert.False(Can("base:zombie"));
        Assert.True(Can("base:zombie", Night));
        // Факел не в теле: рядом, иначе отказ был бы из-за геометрии, а не света.
        var torch = new BlockPos(_floor.X + 1, _floor.Y + 1, _floor.Z);
        Assert.True(_server.World.TrySetBlock(torch, _content.Blocks.Get("base:torch").Id));
        Assert.False(Can("base:zombie", Night));
        Assert.True(_server.World.TrySetBlock(torch, BlockId.Air));
        var stone = _content.Blocks.Get("base:stone").Id;
        // Закрытая комната: днём внутри темно, но тело помещается.
        for (var x = 27; x <= 33; x++)
        for (var z = -3; z <= 3; z++)
        for (var y = _floor.Y; y <= _floor.Y + 4; y++)
            if (x is 27 or 33 || z is -3 or 3 || y == _floor.Y || y == _floor.Y + 4)
                Assert.True(_server.World.TrySetBlock(new BlockPos(x, y, z), stone));
        Assert.True(Can("base:zombie"));
    }

    [Fact]
    public void Sheep_RequiresGrassAndDaylight_AndBodyRoomAndFullSupport()
    {
        Assert.True(Can("base:sheep"));
        Assert.False(Can("base:sheep", Night));
        Floor("base:stone");
        Assert.False(Can("base:sheep"));
        Assert.True(Can("base:zombie", Night));
        Floor("base:stone_slab");
        Assert.False(Can("base:zombie", Night));
        Floor("base:grass");
        Assert.True(_server.World.TrySetBlock(BlockPos.Containing(_feet + new Vector3d(0, 1, 0)), _content.Blocks.Get("base:stone").Id));
        Assert.False(Can("base:sheep"));
    }

    [Fact]
    public void Distance_IsFromEveryPlayer_AndUnloadedOrNoPlayerIsRejected()
    {
        Assert.False(Can("base:sheep", players: []));
        Assert.False(Can("base:sheep", players: [_feet - new Vector3d(23, 0, 0)]));
        Assert.True(Can("base:sheep", players: [_feet - new Vector3d(24, 0, 0)]));
        Assert.True(Can("base:sheep", players: [_feet - new Vector3d(64, 0, 0)]));
        Assert.False(Can("base:sheep", players: [_feet - new Vector3d(65, 0, 0)]));
        Assert.False(Can("base:sheep", players: [_player, _feet]));
        var unloaded = _feet + new Vector3d(1000, 0, 0);
        Assert.False(MobSpawningSystem.CanSpawn(_content.Mobs.Get("base:sheep"), unloaded, DayCycle.NewWorldTime,
            _server.World, _content.Blocks, [unloaded - new Vector3d(30, 0, 0)]));
    }

    [Theory]
    [InlineData("base:sheep", 10)]
    [InlineData("base:zombie", 15)]
    public void GroupLimit_CountsExistingMobs_AndSpawnDoesNotOverlap(string name, int limit)
    {
        var definition = _content.Mobs.Get(name);
        var time = name == "base:sheep" ? DayCycle.NewWorldTime : Night;
        List<EntityId> ids = [];
        for (var i = 0; i < limit; i++)
            ids.Add(MobEntities.Spawn(_server.Entities, definition, _player + new Vector3d(i, 0, 3), 0));
        Assert.False(_spawning.TrySpawn(definition, _feet, time, _server.Entities, _server.World, _content.Blocks, [_player]));
        _server.Entities.Destroy(ids[0]);
        Assert.True(_spawning.TrySpawn(definition, _feet, time, _server.Entities, _server.World, _content.Blocks, [_player]));
        _server.Entities.Destroy(ids[1]);
        Assert.False(_spawning.TrySpawn(definition, _feet, time, _server.Entities, _server.World, _content.Blocks, [_player]));
    }

    [Fact]
    public void FarHostileDisappears_SheepPersists_SecondPlayerKeepsHostile()
    {
        var entities = new EntityWorld();
        var zombie = MobEntities.Spawn(entities, _content.Mobs.Get("base:zombie"), _feet, 0);
        var sheep = MobEntities.Spawn(entities, _content.Mobs.Get("base:sheep"), _feet, 0);
        var far = _feet + new Vector3d(129, 0, 0);
        _spawning.Despawn(entities, [far, _feet]);
        Assert.True(entities.IsAlive(zombie));
        _spawning.Despawn(entities, [far]);
        Assert.False(entities.IsAlive(zombie));
        Assert.True(entities.IsAlive(sheep));
    }

    [Fact]
    public void RandomDespawn_HasGracePeriod_AndNearPlayerResetsIt()
    {
        var entities = new EntityWorld();
        var zombie = MobEntities.Spawn(entities, _content.Mobs.Get("base:zombie"), _feet, 0);
        var far = _feet + new Vector3d(40, 0, 0);
        for (var i = 0; i < 29; i++) _spawning.Despawn(entities, [far]);
        Assert.True(entities.IsAlive(zombie));
        _spawning.Despawn(entities, [_feet]);
        Assert.Equal(0, entities.Get<FarFromPlayer>(zombie).Ticks);
        for (var i = 0; i < 29; i++) _spawning.Despawn(entities, [far]);
        Assert.True(entities.IsAlive(zombie));
        for (var i = 0; i < 1000 && entities.IsAlive(zombie); i++) _spawning.Despawn(entities, [far]);
        Assert.False(entities.IsAlive(zombie));
    }

    [Fact]
    public void ScheduledAttempts_SpawnInLoadedWorld_ForCreativePlayer_WithinLimit()
    {
        _server.SetGameMode(_session.PlayerId, GameMode.Creative);
        for (var i = 0; i < 100; i++)
            _spawning.Run(i * MobSpawningSystem.IntervalTicks, Night, _server.Entities, _server.World, _content.Blocks, [_session]);
        List<EntityId> zombies = [];
        foreach (var id in _server.Entities.Query<Mob>())
            if (_server.Entities.Get<Mob>(id).Kind == _content.Mobs.Get("base:zombie").Id)
                zombies.Add(id);
        Assert.InRange(zombies.Count, 1, MobSpawningSystem.HostileLimit);
        foreach (var id in zombies)
        {
            var p = _server.Entities.Get<Position>(id).Value;
            Assert.InRange(Vector3d.Distance(p, _player), MobSpawningSystem.MinDistance, MobSpawningSystem.MaxDistance);
            Assert.True(MobEntities.Fits(_content.Mobs.Get("base:zombie"), p, _server.World.Chunks, _content.Blocks));
        }
    }
}
