using System.Numerics;
using Server.Entities;
using Shared;
using Shared.Blocks;
using Shared.Content;
using Shared.Entities;
using Shared.Items;
using Shared.Physics;
using Shared.Protocol;
using Shared.Voxels;

namespace Server.Tests.Entities;

public sealed class CombatTests : IDisposable
{
    private readonly GameServer _server = TestServers.Create();
    private readonly ContentRegistries _content = GameContent.Load();
    private readonly TestServers.TestClient _client;
    private readonly int _y;

    public CombatTests()
    {
        _client = TestServers.JoinAndLoad(_server);
        _y = TestServers.TopBlock(_server.World, 0, 0).Y + 6;
        for (var x = -5; x <= 6; x++)
        for (var z = -4; z <= 4; z++)
        for (var dy = 0; dy <= 5; dy++)
            Assert.True(_server.World.TrySetBlock(new BlockPos(x, _y + dy, z), dy == 0 ? _content.Blocks.Get("base:stone").Id : BlockId.Air));
        TestServers.Teleport(_server, _client, Feet);
        Drain();
    }

    private Vector3d Feet => new(0.5, _y + 1, 0.5);
    private Vector3d Eye => Feet + new Vector3d(0, PlayerPhysics.EyeHeight, 0);
    public void Dispose() => _server.Dispose();

    private EntityId Spawn(string name = "base:zombie", double x = 2, bool brain = false)
    {
        var id = MobEntities.Spawn(_server.Entities, _content.Mobs.Get(name), Feet + new Vector3d(x, 0, 0), 0);
        if (!brain)
            _server.Entities.Remove<Brain>(id);
        return id;
    }

    private List<ServerMessage> Drain()
    {
        List<ServerMessage> result = [];
        while (_client.TryReceive(out var message)) result.Add(message);
        return result;
    }

    private void Attack(EntityId id, Vector3d? eye = null, Vector3? direction = null)
    {
        _client.Send(new AttackEntity(id, eye ?? Eye, direction ?? Vector3.UnitX));
        _server.Tick();
    }

    [Theory]
    [InlineData("base:air", 1)]
    [InlineData("base:wooden_pickaxe", 2)]
    [InlineData("base:stone_axe", 3)]
    [InlineData("base:copper_shovel", 4)]
    [InlineData("base:wooden_sword", 4)]
    [InlineData("base:stone_sword", 5)]
    [InlineData("base:copper_sword", 6)]
    public void Hit_UsesHeldDamage_AndSendsFlashAndKnockback(string item, int damage)
    {
        var mob = Spawn();
        _server.Tick(); // клиент уже знает моба
        Drain();
        if (item != "base:air")
            _server.PlayerInventory(_client.PlayerId).Set(0, new ItemStack(_content.Items.Get(item).Id, 1));
        Attack(mob);
        Assert.Equal(20 - damage, _server.Entities.Get<Health>(mob).Current);
        Assert.Contains(Drain(), m => m is EntityHurt hurt && hurt.Entity == mob);
        Assert.True(_server.Entities.Get<Position>(mob).Value.X > Feet.X + 2);
        Assert.True(_server.Entities.Get<Position>(mob).Value.Y > Feet.Y);
    }

    [Theory]
    [InlineData(3.31, false)]
    [InlineData(3.29, true)]
    public void Reach_IsMeasuredToBody(double x, bool hits)
    {
        var mob = Spawn(x: x);
        Attack(mob);
        Assert.Equal(hits ? 19 : 20, _server.Entities.Get<Health>(mob).Current);
    }

    [Fact]
    public void Miss_Wall_NearestMob_AndFakeEyeRejectHit()
    {
        var mob = Spawn();
        Attack(mob, direction: Vector3.UnitZ);
        Assert.Equal(20, _server.Entities.Get<Health>(mob).Current);
        Attack(mob, eye: Eye + new Vector3d(0, 0, 2));
        Assert.Equal(20, _server.Entities.Get<Health>(mob).Current);
        var nearer = Spawn(x: 1);
        Attack(mob);
        Assert.Equal(20, _server.Entities.Get<Health>(mob).Current);
        _server.Entities.Destroy(nearer);
        Assert.True(_server.World.TrySetBlock(new BlockPos(1, _y + 2, 0), _content.Blocks.Get("base:stone").Id));
        Attack(mob);
        Assert.Equal(20, _server.Entities.Get<Health>(mob).Current);
    }

    [Fact]
    public void Cooldown_IsPerPlayer_SwitchingTargetAndSlotDoesNotResetIt()
    {
        var first = Spawn();
        Attack(first);
        _server.Entities.Destroy(first);
        var second = Spawn();
        _client.Send(new SelectHotbarSlot(1));
        for (var i = 1; i < CombatSystem.CooldownTicks; i++)
        {
            Attack(second);
            Assert.Equal(20, _server.Entities.Get<Health>(second).Current);
        }
        Attack(second);
        Assert.Equal(19, _server.Entities.Get<Health>(second).Current);
    }

    [Fact]
    public void Death_DropsWoolOnce_SendsDiedWithoutRemoved_RejectsStaleId()
    {
        _server.SetGameMode(_client.PlayerId, GameMode.Creative);
        var mob = Spawn("base:sheep");
        _server.Tick();
        _server.Entities.Get<Health>(mob).Current = 1;
        var direction = (Feet + new Vector3d(2, 0.6, 0) - Eye).ToVector3();
        Drain();
        Attack(mob, direction: direction);
        Assert.False(_server.Entities.IsAlive(mob));
        var wool = _content.Items.Get("base:wool").Id;
        var count = TestServers.OnGround(_server, wool);
        Assert.InRange(count, 1, 2);
        var messages = Drain();
        Assert.Contains(messages, m => m is EntityDied died && died.Entity == mob);
        Assert.DoesNotContain(messages, m => m is EntityRemoved removed && removed.Entity == mob);
        TestServers.Tick(_server, CombatSystem.CooldownTicks);
        Attack(mob, direction: direction);
        Assert.Equal(count, TestServers.OnGround(_server, wool));
    }

    [Fact]
    public void FullHealthZombie_DiesFromFourCopperSwordHits()
    {
        _server.SetGameMode(_client.PlayerId, GameMode.Creative);
        var mob = Spawn();
        _server.PlayerInventory(_client.PlayerId).Set(0, new ItemStack(_content.Items.Get("base:copper_sword").Id, 1));
        _server.Tick();
        Drain();

        for (var hit = 1; hit <= 4; hit++)
        {
            // После отбрасывания возвращаем моба в тот же проверяемый луч; перезарядка и здоровье остаются настоящими.
            if (hit > 1)
            {
                TestServers.Tick(_server, CombatSystem.CooldownTicks);
                _server.Entities.Get<Position>(mob).Value = Feet + new Vector3d(2, 0, 0);
                _server.Entities.Get<Walk>(mob).Velocity = Vector3.Zero;
            }
            Attack(mob);
            if (hit < 4)
                Assert.Equal(20 - 6 * hit, _server.Entities.Get<Health>(mob).Current);
        }

        Assert.False(_server.Entities.IsAlive(mob));
        Assert.Single(Drain().OfType<EntityDied>(), died => died.Entity == mob);
    }

    [Fact]
    public void Sheep_FleesAfterActualHit()
    {
        var mob = Spawn("base:sheep", brain: true);
        Attack(mob, direction: (Feet + new Vector3d(2, 0.6, 0) - Eye).ToVector3());
        Assert.Equal(BrainState.Flee, _server.Entities.Get<Brain>(mob).State);
        Assert.True(_server.Entities.Get<Mob>(mob).Sprint);
    }

    [Fact]
    public void UseItem_CannotBreakOrPlaceBehindMob()
    {
        _server.SetGameMode(_client.PlayerId, GameMode.Creative);
        Spawn();
        var wall = new BlockPos(4, _y + 2, 0);
        var stone = _content.Blocks.Get("base:stone").Id;
        Assert.True(_server.World.TrySetBlock(wall, stone));
        _server.PlayerInventory(_client.PlayerId).Set(0, new ItemStack(_content.Items.Get("base:stone").Id, 1));
        _client.Send(new UseItem(ItemAction.Primary, Eye, Vector3.UnitX));
        _client.Send(new UseItem(ItemAction.Secondary, Eye, Vector3.UnitX));
        _server.Tick();
        Assert.Equal(stone, _server.World.Chunks.GetBlock(wall));
        Assert.True(_server.World.Chunks.GetBlock(new BlockPos(3, _y + 2, 0)).IsAir);
    }

    [Fact]
    public void Zombie_AttacksWithCooldown_DeathNamesKiller_RespawnWorks()
    {
        var mob = Spawn(x: 1.2, brain: true);
        EntityId player = default;
        foreach (var id in _server.Entities.Query<Fall>()) player = id;
        _server.Entities.Get<Brain>(mob) = new Brain { State = BrainState.Chase, Target = player };
        _server.Tick();
        Assert.Equal(17, _server.PlayerHealthOf(_client.PlayerId));
        Assert.Contains(Drain(), m => m is PlayerKnockback { Velocity.Y: > 0 });
        TestServers.Tick(_server, 19);
        Assert.Equal(17, _server.PlayerHealthOf(_client.PlayerId));
        _server.Tick();
        Assert.Equal(14, _server.PlayerHealthOf(_client.PlayerId));
        TestServers.Tick(_server, 100);
        Assert.Equal(0, _server.PlayerHealthOf(_client.PlayerId));
        Assert.Contains(Drain(), m => m is DeathNotice { Cause: "base:mob" } death && death.Killer == _content.Mobs.Get("base:zombie").Id);
        _client.Send(new Respawn());
        _server.Tick();
        Assert.Equal(PlayerHealth.Max, _server.PlayerHealthOf(_client.PlayerId));
    }

    [Fact]
    public void Zombie_DoesNotHitThroughWall_OrInCreative()
    {
        var mob = Spawn(x: 1.2, brain: true);
        EntityId player = default;
        foreach (var id in _server.Entities.Query<Fall>()) player = id;
        _server.Entities.Get<Brain>(mob) = new Brain { State = BrainState.Chase, Target = player };
        for (var y = 1; y <= 3; y++)
            Assert.True(_server.World.TrySetBlock(new BlockPos(1, _y + y, 0), _content.Blocks.Get("base:stone").Id));
        _server.Tick();
        Assert.Equal(20, _server.PlayerHealthOf(_client.PlayerId));
        for (var y = 1; y <= 3; y++) _server.World.TrySetBlock(new BlockPos(1, _y + y, 0), BlockId.Air);
        _server.SetGameMode(_client.PlayerId, GameMode.Creative);
        TestServers.Tick(_server, 30);
        Assert.Equal(20, _server.PlayerHealthOf(_client.PlayerId));
    }

    [Fact]
    public void Knockback_UsesSharedPhysics_AndPassesMovementCheckWithEmptyBudget()
    {
        var check = new MovementCheck(GameMode.Survival);
        Assert.Null(check.Check(Feet, Feet + new Vector3d(check.Limits.Horizontal * MovementCheck.BudgetTicks, 0, 0),
            _server.World.Chunks, _content.Blocks));
        var state = new PlayerState(Feet, CombatSystem.Knockback(Feet - new Vector3d(1, 0, 0), Feet));
        // Непрерывный бег перед ударом мог истратить запас; отбрасывание всё равно в пределах скорости режима.
        for (var i = 0; i < 20; i++)
        {
            check.Refill();
            var next = PlayerPhysics.Step(state, default, _server.World.Chunks, _content.Blocks);
            Assert.Null(check.Check(state.Position, next.Position, _server.World.Chunks, _content.Blocks));
            state = next;
        }
        Assert.True(state.Position.X > Feet.X + 0.5);
        Assert.Equal(Feet.Y, state.Position.Y, 5);
    }

    [Fact]
    public void TwoPlayers_CannotBypassMobInvulnerability()
    {
        var second = TestServers.JoinAndLoad(_server);
        TestServers.Teleport(_server, second, Feet);
        var mob = Spawn();
        _client.Send(new AttackEntity(mob, Eye, Vector3.UnitX));
        second.Send(new AttackEntity(mob, Eye, Vector3.UnitX));
        _server.Tick();
        Assert.Equal(19, _server.Entities.Get<Health>(mob).Current);
    }

    [Fact]
    public void InvalidRay_AndStaleEntityDoNotDamageAnything()
    {
        var mob = Spawn();
        Attack(mob, eye: new Vector3d(double.NaN, 0, 0));
        Attack(mob, direction: Vector3.Zero);
        Attack(mob, direction: new Vector3(float.NaN, 0, 0));
        Attack(new EntityId(mob.Index, mob.Generation + 1));
        Assert.Equal(20, _server.Entities.Get<Health>(mob).Current);
    }
}
