using Microsoft.Data.Sqlite;
using Server.Entities;
using Server.Storage;
using Server.Tests.Storage;
using Shared;
using Shared.Content;
using Shared.Entities;
using Shared.Mobs;
using Shared.Voxels;

namespace Server.Tests.Entities;

public sealed class MobSaveTests : IDisposable
{
    private readonly TempDirectory _directory = new();
    private readonly ContentRegistries _content = GameContent.Load();
    public void Dispose() => _directory.Dispose();
    private GameServer Open() => TestServers.Create(savePath: _directory.SaveFile, defaultMode: GameMode.Creative);
    private static List<EntityId> Mobs(GameServer server) => [.. server.Entities.Query<Mob>()];

    [Fact]
    public void Restart_RestoresKindPositionHealthAndFacing_WithoutDuplicates()
    {
        Vector3d position;
        using (var server = Open())
        {
            var client = TestServers.JoinAndLoad(server);
            position = server.PlayerPosition(client.PlayerId);
            var id = MobEntities.Spawn(server.Entities, _content.Mobs.Get("base:sheep"), position, 0.6f);
            server.Entities.Get<Health>(id).Current = 3;
            server.Entities.Get<Facing>(id).HeadYaw = 0.8f;
        }
        using var next = Open();
        var (clientSide, serverSide) = Shared.Networking.LocalConnection.CreatePair<Shared.Protocol.ClientMessage, Shared.Protocol.ServerMessage>();
        next.Connect(serverSide);
        clientSide.Send(new Shared.Protocol.JoinRequest("Tester"));
        TestServers.TickUntil(next, () => Mobs(next).Count == 1, "овца восстановилась");
        var restored = Assert.Single(Mobs(next));
        Assert.Equal(_content.Mobs.Get("base:sheep").Id, next.Entities.Get<Mob>(restored).Kind);
        Assert.Equal(position, next.Entities.Get<Position>(restored).Value);
        Assert.Equal(3, next.Entities.Get<Health>(restored).Current);
        Assert.Equal(0.6f, next.Entities.Get<Facing>(restored).Yaw);
        Assert.Equal(0.8f, next.Entities.Get<Facing>(restored).HeadYaw);
        next.Entities.Remove<Brain>(restored);
        TestServers.Tick(next, 5);
        Assert.Single(Mobs(next));
    }

    [Fact]
    public void UnloadReload_KeepsSheep_AndDeletedMobDoesNotReturn()
    {
        using var server = Open();
        var client = TestServers.JoinAndLoad(server);
        var home = server.PlayerPosition(client.PlayerId);
        var id = MobEntities.Spawn(server.Entities, _content.Mobs.Get("base:sheep"), home, 0);
        server.Entities.Remove<Brain>(id);
        TestServers.Teleport(server, client, home + new Vector3d(2000, 0, 2000));
        TestServers.TickUntil(server, () => Mobs(server).Count == 0, "чанк с овцой выгрузился");
        TestServers.Teleport(server, client, home);
        TestServers.TickUntil(server, () => Mobs(server).Count == 1, "овца вернулась с чанком");
        id = Assert.Single(Mobs(server));
        server.Entities.Destroy(id);
        TestServers.Teleport(server, client, home + new Vector3d(2000, 0, 2000));
        TestServers.TickUntil(server, () => !server.World.Chunks.Contains(BlockPos.Containing(home).Chunk), "пустой чанк выгрузился");
        TestServers.Teleport(server, client, home);
        TestServers.TickUntil(server, () => server.World.Chunks.Contains(BlockPos.Containing(home).Chunk), "пустой чанк вернулся");
        Assert.Empty(Mobs(server));
    }

    [Fact]
    public void Codec_UsesNamesAcrossRegistryOrder_SkipsMissingKind_ClampsHealth()
    {
        var names = _content.Items.All.Select(i => i.Name).ToArray();
        var ids = new NameIdMap("предметов", names, names);
        var saved = new SavedMob("base:sheep", new Vector3d(-1000000.25, 70, 2.5), 7, 0.3f, 0.5f);
        var data = EntityCodec.Encode([], ids, [saved, saved with { Name = "removed:mob" }]);
        var reordered = new MobRegistry();
        reordered.Register("base:zombie", 20, 2, 0.6, 1.95, "base:hostile_melee");
        reordered.Register("base:sheep", 4, 2, 0.9, 1.3, "base:passive");
        List<string> skipped = [];
        var decoded = EntityCodec.DecodeAll(data, ids, _content.Items, reordered, skipped);
        Assert.Equal(saved with { Health = 4 }, Assert.Single(decoded.Mobs));
        Assert.Equal(["removed:mob"], skipped);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(3, float.NaN)]
    [InlineData(3, float.PositiveInfinity)]
    public void Codec_RejectsInvalidHealthAndAngles(int health, float yaw)
    {
        var names = _content.Items.All.Select(i => i.Name).ToArray();
        var ids = new NameIdMap("предметов", names, names);
        var data = EntityCodec.Encode([], ids, [new SavedMob("base:sheep", default, health, yaw, 0)]);
        Assert.Throws<InvalidDataException>(() => EntityCodec.DecodeAll(data, ids, _content.Items, _content.Mobs));
    }

    [Fact]
    public void Version5World_UpgradesWithoutAddingHealthAgain_AndKeepsPlayerAndItems()
    {
        using (var server = Open())
        {
            var client = TestServers.JoinAndLoad(server);
            server.SetGameMode(client.PlayerId, GameMode.Survival);
            server.Damage(client.PlayerId, 7, "test:damage");
            server.PlayerInventory(client.PlayerId).Add(new Shared.Items.ItemStack(_content.Items.Get("base:stone").Id, 11));
        }
        using (var connection = new SqliteConnection($"Data Source={_directory.SaveFile};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE meta SET value = 5 WHERE key = 'format_version'";
            command.ExecuteNonQuery();
        }
        using var next = Open();
        Assert.Equal(5, next.Save!.UpgradedFrom);
        var player = TestServers.JoinAndLoad(next);
        Assert.Equal(13, next.PlayerHealthOf(player.PlayerId));
        Assert.Equal(11, next.PlayerInventory(player.PlayerId)[0].Count);
        Assert.Empty(Mobs(next));
    }
}
