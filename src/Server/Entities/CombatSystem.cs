using System.Numerics;
using Api;
using Shared;
using Shared.Blocks;
using Shared.Entities;
using Shared.Items;
using Shared.Mobs;
using Shared.Physics;
using Shared.Protocol;
using Shared.Voxels;

namespace Server.Entities;

/// <summary>Ближний бой. Время, выбор цели, здоровье и добычу решает сервер.</summary>
internal sealed class CombatSystem(EntityWorld entities, MobRegistry mobs, ItemRegistry items, Random random)
{
    public const int CooldownTicks = GameTime.TicksPerSecond / 2;
    public const int InvulnerableTicks = GameTime.TicksPerSecond / 2;

    /// <summary>Ближайший живой моб перед первым блоком. Лучи клиента и сервера используют один расчёт короба.</summary>
    public EntityId? Raycast(ChunkMap chunks, BlockRegistry blocks, Vector3d eye, Vector3 direction, float reach)
    {
        var distance = VoxelRaycast.Cast(chunks, blocks, eye, direction, reach)?.Distance ?? double.PositiveInfinity;
        EntityId? best = null;
        foreach (var entity in entities.Query<Mob, Position>())
        {
            var definition = mobs.Get(entities.Get<Mob>(entity).Kind);
            var body = MobEntities.WalkerOf(definition).BodyAt(entities.Get<Position>(entity).Value);
            if (VoxelRaycast.Distance(body, eye, direction) is { } hit && hit <= reach && hit < distance)
                (best, distance) = (entity, hit);
        }
        return best;
    }

    public bool Attack(ClientSession player, AttackEntity attack, long tick, ChunkMap chunks, BlockRegistry blocks,
        IEnumerable<ClientSession> sessions, IWorld world, Action<MobDamaged> damaged, Action<MobKilled> killed)
    {
        player.Breaking = null;
        if (tick < player.AttackReadyAt || !attack.EyePosition.IsFinite || !float.IsFinite(attack.LookDirection.LengthSquared())
            || attack.LookDirection == Vector3.Zero)
            return false;
        var eye = player.PlayerPosition + new Vector3d(0, PlayerPhysics.EyeHeight, 0);
        // Прицел рисуется между тиками. Небольшой запас допускает интерполяцию, но досягаемость и препятствия
        // проверяем также от настоящего глаза: поддельный origin не даёт бить дальше или из-за стены.
        if (Vector3d.Distance(eye, attack.EyePosition) > 0.75
            || Raycast(chunks, blocks, attack.EyePosition, attack.LookDirection, GameRules.EntityReach) != attack.Entity
            || Raycast(chunks, blocks, eye, attack.LookDirection, GameRules.EntityReach) != attack.Entity)
            return false;
        player.AttackReadyAt = tick + CooldownTicks;
        var hurt = entities.Has<Hurt>(attack.Entity) ? entities.Get<Hurt>(attack.Entity) : default;
        if (tick < hurt.Until)
            return false;
        hurt.Until = tick + InvulnerableTicks;
        entities.Set(attack.Entity, hurt);
        var definition = mobs.Get(entities.Get<Mob>(attack.Entity).Kind);
        var position = entities.Get<Position>(attack.Entity).Value;
        ref var health = ref entities.Get<Health>(attack.Entity);
        var weapon = player.Inventory.Selected.Item;
        var before = health.Current;
        health.Current = Math.Max(0, before - items.Get(weapon).Damage);
        var remaining = health.Current;
        if (health.Current == 0)
        {
            // Убираем из известных до EntitySync: EntityRemoved не должен оборвать анимацию смерти.
            foreach (var session in sessions)
                if (session.KnownEntities.Remove(attack.Entity))
                    session.Connection.Send(new EntityDied(attack.Entity));
            entities.Destroy(attack.Entity);
            foreach (var drop in definition.Drops)
            {
                var count = random.NextInt64(drop.Min, (long)drop.Max + 1);
                var maxStack = items.Get(drop.Item).MaxStackSize;
                while (count > 0)
                {
                    var stack = (int)Math.Min(count, maxStack);
                    ItemEntities.SpawnDrop(entities, BlockPos.Containing(position), new ItemStack(drop.Item, stack), random);
                    count -= stack;
                }
            }
        }
        else
        {
            foreach (var session in sessions)
                if (session.KnownEntities.Contains(attack.Entity))
                    session.Connection.Send(new EntityHurt(attack.Entity));
            ref var walk = ref entities.Get<Walk>(attack.Entity);
            walk.Velocity = Knockback(player.PlayerPosition, position);
            walk.OnGround = false;
            if (definition.Behavior == MobAi.PassiveName && entities.Has<Brain>(attack.Entity))
                MobAi.Panic(entities, attack.Entity, player.PlayerPosition, random);
        }
        damaged(new MobDamaged(world, player, definition.Id, position, weapon, before - remaining, remaining));
        if (remaining == 0)
            killed(new MobKilled(world, player, definition.Id, position, weapon));
        return true;
    }

    /// <summary>Скорость заменяется, а не складывается: даже несколько врагов не разгоняют игрока сверх проверки движения.</summary>
    public static Vector3 Knockback(Vector3d from, Vector3d to)
    {
        var horizontal = new Vector2((float)(to.X - from.X), (float)(to.Z - from.Z));
        horizontal = horizontal.LengthSquared() > 1e-6f ? Vector2.Normalize(horizontal) : Vector2.UnitX;
        return new Vector3(horizontal.X * 5, 5, horizontal.Y * 5);
    }

    public void MobAttacks(long tick, ChunkMap chunks, BlockRegistry blocks, IEnumerable<ClientSession> sessions,
        Action<ClientSession, int, string, MobId> damage)
    {
        foreach (var entity in entities.Query<Mob, Brain>())
        {
            var definition = mobs.Get(entities.Get<Mob>(entity).Kind);
            if (definition.Attack is not { } attack || entities.Get<Brain>(entity).State != BrainState.Chase)
                continue;
            var hurt = entities.Has<Hurt>(entity) ? entities.Get<Hurt>(entity) : default;
            if (tick < hurt.AttackReadyAt)
                continue;
            var target = entities.Get<Brain>(entity).Target;
            foreach (var player in sessions)
            {
                if (!player.IsJoined || player.Entity != target || player.IsDead || player.Mode != GameMode.Survival)
                    continue;
                var protection = entities.Has<Hurt>(target) ? entities.Get<Hurt>(target) : default;
                if (tick < protection.Until)
                    break;
                var here = entities.Get<Position>(entity).Value;
                var eye = here + new Vector3d(0, definition.Height * 0.85, 0);
                var direction = (player.PlayerPosition + new Vector3d(0, PlayerPhysics.EyeHeight, 0) - eye).ToVector3();
                if (VoxelRaycast.Distance(PlayerPhysics.BodyAt(player.PlayerPosition), eye, direction) is not { } distance
                    || distance > attack.Reach
                    || VoxelRaycast.Cast(chunks, blocks, eye, direction, (float)distance) != null)
                    break;
                hurt.AttackReadyAt = tick + attack.CooldownTicks;
                entities.Set(entity, hurt);
                protection.Until = tick + InvulnerableTicks;
                entities.Set(target, protection);
                damage(player, attack.Damage, "base:mob", definition.Id);
                if (!player.IsDead)
                    player.Connection.Send(new PlayerKnockback(Knockback(here, player.PlayerPosition)));
                break;
            }
        }
    }
}
