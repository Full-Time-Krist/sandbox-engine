using System.Collections.Concurrent;
using System.Diagnostics;
using Server.Storage;
using Shared;
using Shared.Blocks;
using Shared.Lighting;
using Shared.Voxels;

namespace Server;

/// <summary>
/// Мир на сервере: загруженные чанки, их загрузка и генерация. Мир бесконечный: чанки готовятся по запросу
/// (<see cref="TryRequest"/>) в фоновых потоках — читаются из сохранения или генерируются, попадают в мир
/// в тике сервера (<see cref="CollectGenerated"/>) и выгружаются, когда рядом нет игроков (<see cref="Unload"/>).
/// Все методы — только из потока сервера.
/// </summary>
/// <remarks>
/// Сохраняется каждый сгенерированный чанк: свежий — сразу в фоновом потоке, изменённый («грязный») — при выгрузке,
/// при автосохранении (<see cref="SaveDirty"/>) и при выходе. Генератор будет меняться по ходу разработки; если бы
/// хранились только изменённые чанки, нетронутые места пересоздавались бы по-новому и у построек появлялись бы обрывы.
/// </remarks>
public sealed class World : IDisposable
{
    /// <summary>
    /// Сколько чанков может генерироваться одновременно. Больше в очередь не ставим: пока игрок летит,
    /// важное меняется каждый тик, а длинная очередь генерировала бы то, что уже позади. Сервер каждый тик
    /// заново выбирает ближайшие недостающие чанки, поэтому порядок всегда актуальный.
    /// </summary>
    public const int MaxGenerating = 64;

    private readonly IWorldGenerator _terrain;
    private readonly NaturalSky _sky;
    private readonly WorldSave? _save;
    private readonly ChunkGenerator _generator;
    private readonly HashSet<ChunkPos> _generating = [];

    /// <summary>Чанки, изменённые после последней записи в сохранение.</summary>
    private readonly HashSet<ChunkPos> _dirty = [];

    /// <summary>
    /// Сущности чанков, прочитанные из сохранения вместе с чанком в фоновом потоке (<see cref="EntityCodec"/>).
    /// Попадают сюда раньше самого чанка, а забирает их сервер, когда чанк уже в мире (<see cref="TryTakeLoadedEntities"/>).
    /// </summary>
    private readonly ConcurrentQueue<(ChunkPos Position, byte[] Data)> _loadedEntities = new();

    private int _loadedCount;
    private int _generatedCount;

    public ChunkMap Chunks { get; } = new();

    /// <summary>
    /// Свет загруженных чанков. Мир сам сообщает ему о каждом изменении (чанк пришёл, ушёл, блок сменился), поэтому
    /// свет всегда соответствует блокам; чей свет изменился — <see cref="LightEngine.TakeChanged"/>.
    /// </summary>
    public LightEngine Light { get; }

    public int Seed { get; }

    /// <summary>Алгоритм для ещё не созданных чанков этого мира; записан в сохранении.</summary>
    internal int GenerationVersion { get; }

    /// <summary>Точка появления — ноги игрока на поверхности (по умолчанию над началом координат).</summary>
    public Vector3d SpawnPosition { get; }

    /// <summary>Режим нового игрока в этом мире.</summary>
    public GameMode DefaultMode { get; }

    /// <summary>
    /// Сколько миллисекунд тика может уйти на приход чанков (<see cref="CollectGenerated"/>): свет считается здесь же,
    /// около 0,5 мс на чанк у поверхности, а готовых за тик бывает до <see cref="MaxGenerating"/> — тик вырос бы до
    /// 80 мс (замер шага 8.2). Что не уложилось, ждёт следующего тика; один чанк за тик приходит всегда.
    /// </summary>
    internal double CollectBudgetMs { get; init; } = 15;

    /// <summary>Сколько чанков сейчас генерируется или ждёт прихода в мир (<see cref="CollectBudgetMs"/>).</summary>
    public int GeneratingCount => _generating.Count;

    /// <summary>Сколько изменённых чанков ждёт записи в сохранение.</summary>
    public int DirtyCount => _dirty.Count;

    /// <summary>Сколько чанков с запуска прочитано из сохранения. Можно читать из любого потока.</summary>
    public int LoadedCount => Volatile.Read(ref _loadedCount);

    /// <summary>Сколько чанков с запуска сгенерировано заново. Можно читать из любого потока.</summary>
    public int GeneratedCount => Volatile.Read(ref _generatedCount);

    /// <param name="seed">Сид нового мира. Если мир уже есть в сохранении, сид и точка появления берутся оттуда.</param>
    /// <param name="spawnColumn">Столбец, над которым появляется игрок. Для проверок вдали от центра мира.</param>
    /// <param name="save">Сохранение; null — мир живёт только в памяти (тесты).</param>
    /// <param name="defaultMode">Режим нового игрока в новом мире; у мира из сохранения он свой.</param>
    /// <param name="generationVersion">Версия генератора только для мира без сохранения в тестах.</param>
    internal World(BlockRegistry registry, BaseBlocks blocks, int seed, int generatorThreads, (int X, int Z) spawnColumn = default, WorldSave? save = null,
        GameMode defaultMode = GameMode.Survival, int? generationVersion = null)
    {
        if (generationVersion != null && save != null)
            throw new ArgumentException("Версию генератора можно задать только миру без сохранения.", nameof(generationVersion));
        _save = save;
        if (save?.Info is { } info)
        {
            Seed = info.Seed;
            GenerationVersion = info.GenerationVersion;
            _terrain = WorldGeneration.Create(blocks, Seed, GenerationVersion);
            SpawnPosition = info.SpawnPosition;
            DefaultMode = info.DefaultMode;
        }
        else
        {
            Seed = seed;
            GenerationVersion = generationVersion ?? WorldGeneration.Current;
            _terrain = WorldGeneration.Create(blocks, Seed, GenerationVersion);
            // Позиция игрока — точка ног: стоит на верхнем блоке столбца. Тело (0,6) в середине столбца
            // не задевает соседние, даже если они выше. Столбец с деревом обходим: появились бы в стволе или листве.
            var (sx, sz) = _terrain.SpawnColumnNear(spawnColumn.X, spawnColumn.Z);
            SpawnPosition = new Vector3d(sx + 0.5, _terrain.SurfaceHeight(sx, sz), sz + 0.5);
            DefaultMode = defaultMode;
            save?.Initialize(new WorldInfo(Seed, SpawnPosition, DefaultMode, GenerationVersion));
        }

        // Над незагруженными чанками солнце светит по естественному рельефу: построек там без чанка не видно.
        _sky = new NaturalSky(_terrain);
        Light = new LightEngine(registry, Chunks, _sky);
        _generator = new ChunkGenerator(Produce, generatorThreads);
    }

    public bool IsGenerating(ChunkPos position) => _generating.Contains(position);

    /// <summary>
    /// Ставит чанк в генерацию, если его нет в мире и он ещё не генерируется.
    /// Возвращает false, если очередь заполнена (<see cref="MaxGenerating"/>): тогда дальше в этом тике просить незачем.
    /// </summary>
    public bool TryRequest(ChunkPos position)
    {
        if (Chunks.Contains(position) || _generating.Contains(position))
            return true;
        if (_generating.Count >= MaxGenerating)
            return false;

        _generating.Add(position);
        _generator.Request(position);
        return true;
    }

    /// <summary>Меняет блок, пересчитывает свет вокруг и помечает чанк для сохранения. False — чанк не загружен.</summary>
    internal bool TrySetBlock(BlockPos pos, BlockId block)
    {
        if (!Chunks.TrySetBlock(pos, block))
            return false;

        Light.BlockChanged(pos);
        _dirty.Add(pos.Chunk);
        return true;
    }

    /// <summary>Переносит готовые чанки в мир и считает их свет (и что они меняют у соседей).</summary>
    internal void CollectGenerated()
    {
        // Запись идёт в своём потоке; если она сломалась, играть дальше значит терять изменения молча.
        _save?.ThrowIfFaulted();

        var start = Stopwatch.GetTimestamp();
        while (_generator.TryTakeCompleted(out var chunk))
        {
            _generating.Remove(chunk.Position);
            Chunks.Set(chunk);
            Light.ChunkAdded(chunk);
            if (Stopwatch.GetElapsedTime(start).TotalMilliseconds >= CollectBudgetMs)
                break;
        }
    }

    /// <summary>
    /// Сущности чанка, который только что попал в мир (<see cref="CollectGenerated"/>), из сохранения.
    /// Вызывать после <see cref="CollectGenerated"/>: сущности чанка, ещё не попавшего в мир, тоже лежат здесь.
    /// </summary>
    internal bool TryTakeLoadedEntities(out ChunkPos position, out byte[] data)
    {
        while (_loadedEntities.TryPeek(out var next))
        {
            // Чанк ещё в генераторе (сущности прочитаны раньше него) — подождёт следующего тика.
            if (!Chunks.Contains(next.Position))
                break;
            _loadedEntities.TryDequeue(out _);
            (position, data) = next;
            return true;
        }
        (position, data) = (default, []);
        return false;
    }

    /// <summary>
    /// Удаляет чанки, для которых <paramref name="isNeeded"/> вернул false, изменённые перед этим сохраняет.
    /// Возвращает позиции удалённых: их сущности сервер сохраняет и убирает сам.
    /// </summary>
    internal List<ChunkPos> Unload(Func<ChunkPos, bool> isNeeded) =>
        Unload(Chunks.All.Where(c => !isNeeded(c.Position)).Select(c => c.Position).ToList());

    /// <summary>
    /// Удаляет загруженные чанки из <paramref name="positions"/> (незагруженные пропускаются), изменённые перед этим
    /// сохраняет. Возвращает позиции удалённых.
    /// </summary>
    internal List<ChunkPos> Unload(IReadOnlyCollection<ChunkPos> positions)
    {
        var unneeded = positions.Select(Chunks.Get).OfType<Chunk>().ToList();
        foreach (var chunk in unneeded)
        {
            if (_dirty.Remove(chunk.Position))
                _save?.SaveChunk(chunk);
            Chunks.Remove(chunk.Position);
        }
        // Свет, пришедший из чанков в соседей, уходит вместе с ними. Когда ушли уже все: стороны между уходящими
        // пересчитывать незачем (в полёте чанки уходят полосой, и у каждого уходят 2–4 соседа).
        foreach (var chunk in unneeded)
            Light.ChunkRemoved(chunk);
        return [.. unneeded.Select(c => c.Position)];
    }

    /// <summary>Ставит в очередь записи все изменённые чанки. Возвращает их число.</summary>
    internal int SaveDirty()
    {
        if (_save == null)
            return 0;

        var count = _dirty.Count;
        foreach (var position in _dirty)
            _save.SaveChunk(Chunks.Get(position)!);
        _dirty.Clear();
        return count;
    }

    /// <summary>
    /// Готовит чанк в фоновом потоке: из сохранения, а если там его нет — генерирует и сразу сохраняет. Сущности чанка
    /// читаются здесь же, чтобы сервер не ждал диск в своём тике.
    /// </summary>
    private Chunk Produce(ChunkPos position)
    {
        // Естественная высота столбца для солнца над незагруженным — здесь, а не в тике сервера.
        _sky.Prepare(position.X, position.Z);

        if (_save != null && _save.TryLoadEntities(position, out var entities))
            _loadedEntities.Enqueue((position, entities));

        if (_save != null && _save.TryLoadChunk(position, out var saved))
        {
            Interlocked.Increment(ref _loadedCount);
            return saved;
        }

        var chunk = _terrain.Generate(position);
        // Пока чанк не отдан серверу, его никто не меняет: сжимать можно прямо здесь, в фоновом потоке.
        _save?.SaveChunk(chunk);
        Interlocked.Increment(ref _generatedCount);
        return chunk;
    }

    /// <summary>Останавливает фоновые потоки. Изменённые чанки после этого ещё можно сохранить (<see cref="SaveDirty"/>).</summary>
    public void Dispose() => _generator.Dispose();
}
