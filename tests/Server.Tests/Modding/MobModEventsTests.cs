using System.Numerics;
using Api;
using Server.Entities;
using Shared;
using Shared.Blocks;
using Shared.Content;
using Shared.Entities;
using Shared.Items;
using Shared.Physics;
using Shared.Protocol;
using Shared.Voxels;

namespace Server.Tests.Modding;

/// <summary>Мод получает события принятых ударов и смерти моба в порядке завершения боя.</summary>
public sealed class MobModEventsTests : IDisposable
{
    private readonly List<MobDamaged> _damaged = [];
    private readonly List<MobKilled> _killed = [];
    private readonly List<string> _order = [];

    private sealed class Recorder(MobModEventsTests owner) : IMod
    {
        public void Load(IModContext context)
        {
            context.Events.OnMobDamaged(e => { owner._damaged.Add(e); owner._order.Add("damage"); });
            context.Events.OnMobKilled(e => { owner._killed.Add(e); owner._order.Add("kill"); });
        }
    }

    private readonly GameServer _server;

    public MobModEventsTests() => _server = TestServers.Create(mods: [("recorder", new Recorder(this))]);

    public void Dispose() => _server.Dispose();

    [Fact]
    public void SpawnAndFight_RaiseDamageThenKill_WithAttackerWeaponAndRemainingHealth()
    {
        var client = TestServers.JoinAndLoad(_server);
        var content = GameContent.Load();
        var y = TestServers.TopBlock(_server.World, 0, 0).Y + 6;
        for (var x = -2; x <= 5; x++)
        for (var z = -2; z <= 2; z++)
        for (var dy = 0; dy <= 4; dy++)
            Assert.True(_server.World.TrySetBlock(new BlockPos(x, y + dy, z),
                dy == 0 ? content.Blocks.Get("base:stone").Id : BlockId.Air));
        var feet = new Vector3d(0.5, y + 1, 0.5);
        TestServers.Teleport(_server, client, feet);
        var mobFeet = feet + new Vector3d(2, 0, 0);
        var sheep = content.Mobs.Get("base:sheep");
        Assert.True(_server.ModWorld.TrySpawnMob(sheep.Id, mobFeet));
        var mob = Assert.Single((List<EntityId>)[.. _server.Entities.Query<Mob, Position>()]);
        _server.Entities.Remove<Brain>(mob);
        var sword = content.Items.Get("base:copper_sword").Id;
        _server.PlayerInventory(client.PlayerId).Set(0, new ItemStack(sword, 1));
        var eye = feet + new Vector3d(0, PlayerPhysics.EyeHeight, 0);
        var direction = (mobFeet + new Vector3d(0, 0.6, 0) - eye).ToVector3();

        client.Send(new AttackEntity(mob, eye, Vector3.UnitZ));
        _server.Tick();
        Assert.Empty(_damaged);
        Assert.Empty(_killed);

        client.Send(new AttackEntity(mob, eye, direction));
        _server.Tick();
        var first = Assert.Single(_damaged);
        Assert.Equal(6, first.Amount);
        Assert.Equal(2, first.Health);
        Assert.Equal(sheep.Id, first.Mob);
        Assert.Equal(sword, first.Weapon);
        Assert.Equal("Tester", first.Attacker.Name);
        Assert.Empty(_killed);

        TestServers.Tick(_server, CombatSystem.CooldownTicks);
        _server.Entities.Get<Position>(mob).Value = mobFeet;
        _server.Entities.Get<Walk>(mob).Velocity = Vector3.Zero;
        client.Send(new AttackEntity(mob, eye, direction));
        _server.Tick();

        Assert.Equal(["damage", "damage", "kill"], _order);
        Assert.Equal(2, _damaged[1].Amount);
        Assert.Equal(0, _damaged[1].Health);
        var killed = Assert.Single(_killed);
        Assert.Equal(sheep.Id, killed.Mob);
        Assert.Equal(sword, killed.Weapon);
        Assert.Equal("Tester", killed.Killer.Name);
        Assert.Equal(mobFeet, killed.Position);
    }
}
