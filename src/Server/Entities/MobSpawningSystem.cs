using Api;
using Shared;
using Shared.Blocks;
using Shared.Entities;
using Shared.Mobs;
using Shared.Voxels;

namespace Server.Entities;

/// <summary>Естественное появление и исчезновение. Проверяются только уже загруженные блоки, генерацию система не запускает.</summary>
internal sealed class MobSpawningSystem(MobRegistry mobs, Random random)
{
    public const int IntervalTicks = GameTime.TicksPerSecond;
    public const int AttemptsPerPlayer = 4;
    public const int MinDistance = 24, MaxDistance = 64, DespawnDistance = 128;
    public const int HostileLimit = 15, PassiveLimit = 10;
    public const int FarGraceTicks = 30 * GameTime.TicksPerSecond;

    private readonly MobDefinition[] _natural = [.. mobs.All.Where(m => m.Spawn != null)];
    private readonly List<Vector3d> _players = [];

    public void Run(long tick, long time, EntityWorld entities, World world, BlockRegistry blocks, IEnumerable<ClientSession> sessions)
    {
        if (tick % IntervalTicks != 0)
            return;
        _players.Clear();
        foreach (var session in sessions)
            if (session.IsJoined && !session.IsDead)
                _players.Add(session.PlayerPosition);
        if (_players.Count == 0)
            return;
        Despawn(entities, _players);
        if (_natural.Length == 0)
            return;
        foreach (var player in _players)
        for (var attempt = 0; attempt < AttemptsPerPlayer; attempt++)
        {
            var definition = _natural[random.Next(_natural.Length)];
            if (CountGroup(entities, player, definition.Spawn!.Group) >= Limit(definition.Spawn.Group))
                continue;
            // Равномерно по площади кольца. В столбце учитываются и поверхность, и пещеры.
            var angle = random.NextDouble() * Math.Tau;
            var radius = Math.Sqrt(MinDistance * MinDistance + random.NextDouble() * (MaxDistance * MaxDistance - MinDistance * MinDistance));
            var x = (int)Math.Floor(player.X + Math.Cos(angle) * radius);
            var z = (int)Math.Floor(player.Z + Math.Sin(angle) * radius);
            Vector3d? candidate = null;
            var found = 0;
            var centerY = (int)Math.Floor(player.Y);
            for (var y = centerY - MaxDistance; y <= centerY + MaxDistance; y++)
            {
                var feet = new Vector3d(x + 0.5, y, z + 0.5);
                if (CanSpawn(definition, feet, time, world, blocks, _players) && random.Next(++found) == 0)
                    candidate = feet;
            }
            if (candidate is { } position)
                TrySpawn(definition, position, time, entities, world, blocks, _players);
        }
    }

    internal bool TrySpawn(MobDefinition definition, Vector3d feet, long time, EntityWorld entities, World world,
        BlockRegistry blocks, IReadOnlyList<Vector3d> players)
    {
        if (!CanSpawn(definition, feet, time, world, blocks, players))
            return false;
        foreach (var player in players)
            if (Vector3d.Distance(player, feet) <= MaxDistance && CountGroup(entities, player, definition.Spawn!.Group) >= Limit(definition.Spawn.Group))
                return false;
        var body = MobEntities.WalkerOf(definition).BodyAt(feet);
        foreach (var entity in entities.Query<Mob, Position>())
        {
            var other = mobs.Get(entities.Get<Mob>(entity).Kind);
            if (body.Intersects(MobEntities.WalkerOf(other).BodyAt(entities.Get<Position>(entity).Value)))
                return false;
        }
        MobEntities.Spawn(entities, definition, feet, random.NextSingle() * MathF.Tau);
        return true;
    }

    internal static bool CanSpawn(MobDefinition definition, Vector3d feet, long time, World world, BlockRegistry blocks,
        IReadOnlyList<Vector3d> players)
    {
        if (definition.Spawn is not { } rule || !feet.IsFinite || players.Count == 0)
            return false;
        var nearest = double.PositiveInfinity;
        foreach (var player in players)
            nearest = Math.Min(nearest, Vector3d.Distance(player, feet));
        if (nearest < MinDistance || nearest > MaxDistance)
            return false;
        var cell = BlockPos.Containing(feet);
        var floor = new BlockPos(cell.X, cell.Y - 1, cell.Z);
        if (!world.Chunks.Contains(floor.Chunk) || !world.Chunks.Contains(cell.Chunk))
            return false;
        var ground = world.Chunks.GetBlock(floor);
        if (!blocks.CanSupport(ground) || rule.Ground is { } required && ground != required)
            return false;
        var light = new LightLevel(world.Light.GetSky(cell), world.Light.GetBlock(cell)).Effective(new WorldTime(time));
        return light >= rule.MinLight && light <= rule.MaxLight && MobEntities.Fits(definition, feet, world.Chunks, blocks);
    }

    internal void Despawn(EntityWorld entities, IReadOnlyList<Vector3d> players)
    {
        if (players.Count == 0)
            return;
        foreach (var entity in entities.Query<Mob, Position>())
        {
            var definition = mobs.Get(entities.Get<Mob>(entity).Kind);
            // Животные остаются в сохранении при уходе игрока. Враги без spawn (например, из яйца мода)
            // тоже распознаются по поведению.
            if (definition.Spawn?.Group != "hostile" && definition.Behavior != MobAi.HostileMeleeName)
                continue;
            var nearest = double.PositiveInfinity;
            foreach (var player in players)
                nearest = Math.Min(nearest, Vector3d.Distance(player, entities.Get<Position>(entity).Value));
            if (nearest > DespawnDistance)
            {
                entities.Destroy(entity);
                continue;
            }
            var far = entities.Has<FarFromPlayer>(entity) ? entities.Get<FarFromPlayer>(entity) : default;
            far.Ticks = nearest > 32 ? far.Ticks + IntervalTicks : 0;
            entities.Set(entity, far);
            if (far.Ticks >= FarGraceTicks && random.Next(30) == 0)
                entities.Destroy(entity);
        }
    }

    private int CountGroup(EntityWorld entities, Vector3d player, string group)
    {
        var count = 0;
        foreach (var entity in entities.Query<Mob, Position>())
        {
            var definition = mobs.Get(entities.Get<Mob>(entity).Kind);
            var category = definition.Spawn?.Group ?? (definition.Behavior == MobAi.HostileMeleeName ? "hostile" : "passive");
            if (category == group && Vector3d.Distance(player, entities.Get<Position>(entity).Value) <= MaxDistance)
                count++;
        }
        return count;
    }

    private static int Limit(string group) => group == "hostile" ? HostileLimit : PassiveLimit;
}

/// <summary>Время вдали от игроков: близость сбрасывает отсчёт случайного исчезновения врага.</summary>
internal struct FarFromPlayer
{
    public int Ticks;
}
