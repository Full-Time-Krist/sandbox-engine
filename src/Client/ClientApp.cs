using System.Numerics;
using Client.Rendering;
using Client.Ui;
using Engine;
using Engine.Graphics;
using Engine.Windowing;
using Server;
using Shared;
using Shared.Blocks;
using Shared.Content;
using Shared.Items;
using Shared.Lighting;
using Shared.Mobs;
using Shared.Modding;
using Shared.Networking;
using Shared.Protocol;
using Shared.Physics;
using Shared.Quests;
using Shared.Voxels;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.OpenGL;

namespace Client;

internal sealed class ClientApp(
    WindowSettings settings,
    Func<string, LocalGameSession> startSession,
    string? initialWorld,
    string? backgroundCapture = null,
    int captureAfterSeconds = 12,
    bool backgroundCombat = false,
    bool backgroundStage9 = false,
    bool backgroundFlight = false)
    : Application(settings, GameTime.TicksPerSecond)
{
    private LocalGameSession? _session;
    private bool _gameResourcesDisposed = true;
    private MainMenuScreen _menu = null!;
    private IConnection<ClientMessage, ServerMessage> connection => _session!.Connection;
    private ServerHost? integratedServer => _session?.Host;
    private IReadOnlyList<ModInfo> mods => _session!.Mods;
    /// <summary>Камера в глазах игрока. Направление взгляда при входе задаёт сервер (<see cref="JoinAccepted.StartLook"/>).</summary>
    private readonly Camera _camera = new();
    private readonly ClientWorld _world = new();
    private PlayerController _controller = null!;

    private BlockRegistry _registry = null!;
    private ItemRegistry _items = null!;
    private MobRegistry _mobs = null!;

    /// <summary>
    /// Копия инвентаря для отображения. Авторитетная живёт на сервере: клиент меняет только выбор слота
    /// и сообщает его, а содержимое слотов присылает сервер. Что делает предмет при нажатии, тоже решает сервер.
    /// </summary>
    private Inventory _inventory = null!;

    /// <summary>
    /// Сервер прислал инвентарь (<see cref="InventoryContents"/>). До этого слот не выбирается: выбор ушёл бы серверу
    /// после входа, а пришедший следом инвентарь вернул бы клиенту прежний слот — в руке на сервере было бы другое.
    /// </summary>
    private bool _inventoryReceived;

    /// <summary>Накопленная прокрутка колеса: тачпад шлёт доли деления, слот меняется на каждое целое.</summary>
    private float _scroll;

    private ShaderProgram _chunkShader = null!;
    private ShaderProgram _skyShader = null!;
    private SkyRenderer _sky = null!;

    /// <summary>Часы мира: время суток от сервера, между сверками — свои тики.</summary>
    private readonly WorldClock _worldClock = new();
    private ShaderProgram _lineShader = null!;
    private ColorMesh _selectionBox = null!;

    private ShaderProgram _crackShader = null!;
    private CrackRenderer _cracks = null!;
    private ShaderProgram _itemShader = null!;
    private ItemEntityRenderer _itemRenderer = null!;
    private ShaderProgram _mobShader = null!;
    private MobRenderer _mobRenderer = null!;

    /// <summary>Текстуры мобов — свой массив: развёртки 64×64, без mip-карт (<see cref="MobVisuals"/>).</summary>
    private TextureArray _mobTextures = null!;

    /// <summary>Здоровье от сервера (<see cref="HealthChanged"/>); null — ещё не пришло.</summary>
    private (int Current, int Max)? _health;

    /// <summary>Причина смерти, пока открыт экран смерти; null — игрок жив.</summary>
    private string? _deathCause;

    /// <summary>Сущности, которые показал сервер (предметы на земле).</summary>
    private readonly ClientEntities _entities = new();

    /// <summary>
    /// Блок, который игрок ломает удержанием ЛКМ (в выживании): что, каким предметом и с какого момента. Время ломания
    /// клиент считает той же формулой, что сервер (<see cref="Mining"/>), — для трещин; сломает блок всё равно сервер.
    /// </summary>
    private (BlockPos Pos, BlockId Block, ItemId Held, int Slot, double Start, double Seconds)? _breaking;
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private long _flightStartTick = -1;
    private Vector3d _flightStartPosition;

    /// <summary>
    /// Повтор действий предмета при удержании: ЛКМ в творческом (в выживании темп ломания задаёт твёрдость блока)
    /// и ПКМ. 0,2 с — как установка в Minecraft: быстро строить, но не залить полмира за секунду.
    /// </summary>
    private const double ItemRepeatSeconds = 0.2;
    private readonly ButtonRepeat _primaryRepeat = new(ItemRepeatSeconds);
    private readonly ButtonRepeat _secondaryRepeat = new(ItemRepeatSeconds);
    private Hud _hud = null!;
    private InventoryScreen _inventoryScreen = null!;
    private bool _inventoryOpen;
    private JournalScreen _journal = null!;
    private bool _journalOpen;

    private QuestRegistry _questRegistry = null!;

    /// <summary>Копия заданий игрока для журнала и подсказок. Авторитетная — на сервере, он присылает изменения.</summary>
    private QuestBook _quests = new();
    private TextureArray _blockTextures = null!;
    private ChunkRenderer _chunkRenderer = null!;

    private Vector3d _lastSentPosition = new(double.NaN, double.NaN, double.NaN);
    private LookAngles _lastSentLook;

    /// <summary>Режим игрока. Его меняет только сервер (<see cref="GameModeChanged"/>); клиент по G лишь просит.</summary>
    private GameMode _mode;

    /// <summary>Номер последнего телепорта от сервера: идёт в каждом PlayerMove (см. <see cref="PlayerTeleport"/>).</summary>
    private int _teleportId;
    private long _tick;
    private bool _joined;

    /// <summary>Сколько чанков нарисовано в последнем кадре (после отсечения невидимых).</summary>
    private int _drawnChunks;

    /// <summary>Построение мешей за последние 10 секунд: пишется в лог вместе с числом чанков.</summary>
    private MeshStatsWindow _meshStats;

    /// <summary>Самый долгий кадр и число кадров дольше 20 мс за последние 10 секунд. Цель этапа 2 — ни одного такого.</summary>
    private (double MaxMs, int Slow) _frameTimes;
    private long _framesRendered;
    private Vector2D<int> _framebufferSize;

    /// <summary>Блок под прицелом в текущем кадре. Нет его, если ближе блока — моб (<see cref="_mobTarget"/>).</summary>
    private BlockHit? _target;

    /// <summary>
    /// Моб под прицелом в текущем кадре — ближе блока и в досягаемости <see cref="GameRules.EntityReach"/>: вокруг него
    /// рамка, а ЛКМ не ломает блок за ним (удар по мобу — шаг 9.4).
    /// </summary>
    private ClientEntity? _mobTarget;
    private Shared.Entities.EntityId _mobTargetId;
    private readonly ButtonRepeat _attackRepeat = new(0.5);
    private IReadOnlyDictionary<string, string> _mobDisplayNames = null!;
    private int _combatStep;
    private int _spawnDirection;
    private double _combatStepAt;
    private double _nextCombatAttack;
    private Shared.Entities.EntityId _combatMob;
    private bool _combatMobDied;
    private int _combatAttacks;
    private int _stage9Step;
    private Shared.Entities.EntityId _stage9Sheep;
    private bool _stage9SheepDied;
    private bool _stage9TorchPlaced;
    private double _stage9StepAt;
    private double _nextSheepAttack;
    private int _sheepAttacks;

    protected override void OnLoad()
    {
        _menu = new MainMenuScreen(Gl, Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts", "ui.ttf"), Window.FramebufferSize);
        UpdateAspectRatio(Window.FramebufferSize);
        StatusText = "Главное меню";
        if (initialWorld != null)
            StartGame(initialWorld);
    }

    private void StartGame(string worldName)
    {
        _session = startSession(worldName);
        _gameResourcesDisposed = false;
        try
        {
            LoadGameResources();
        }
        catch
        {
            try { DisposeGameResources(); }
            finally
            {
                _session.Dispose();
                _session = null;
            }
            throw;
        }
    }

    private void LoadGameResources()
    {
        // Цвет неба меняется по времени суток: выставляется каждый кадр (Atmosphere).
        Gl.ClearColor(Atmosphere.DayColor.X, Atmosphere.DayColor.Y, Atmosphere.DayColor.Z, 1f);

        // Клиент грузит тот же контент, что и сервер, и сверяет реестры с его таблицами при подключении (см. JoinAccepted).
        var content = GameContent.Load(mods);
        _registry = content.Blocks;
        _items = content.Items;
        _mobs = content.Mobs;
        _mobDisplayNames = content.MobDisplayNames;
        _questRegistry = content.Quests;
        _inventory = new Inventory(_items);
        UpdateStatusText();

        var visuals = new BlockVisuals(_registry, BlockVisuals.AppearancesFrom(content.BlockTextures));
        var itemVisuals = new ItemVisuals(visuals, _items, content.ItemIcons);
        var textureFiles = new TextureFiles(mods);
        _blockTextures = LoadTextures(visuals.TextureNames, itemVisuals.TextureNames, textureFiles);
        var crackLayer = visuals.TextureNames.Count + itemVisuals.TextureNames.Count;
        var sunLayer = crackLayer + CrackRenderer.Stages;
        var names = new ItemNames(content.ItemDisplayNames);
        _chunkRenderer = new ChunkRenderer(Gl, new ChunkMesher(visuals), MeshBuildQueue.DefaultWorkerCount);

        var shaders = Path.Combine(AppContext.BaseDirectory, "Assets", "Shaders");
        _chunkShader = ShaderProgram.FromFiles(Gl, Path.Combine(shaders, "chunk"));
        _chunkShader.SetUniform("u_Textures", 0); // сэмплер читает текстурный блок 0
        _lineShader = ShaderProgram.FromFiles(Gl, Path.Combine(shaders, "basic"));
        _selectionBox = LineGeometry.CreateBoxOutline(Gl, new Vector3(0.05f));
        _crackShader = ShaderProgram.FromFiles(Gl, Path.Combine(shaders, "crack"));
        _crackShader.SetUniform("u_Textures", 0);
        _cracks = new CrackRenderer(Gl, _crackShader, crackLayer);
        _itemShader = ShaderProgram.FromFiles(Gl, Path.Combine(shaders, "item"));
        _itemShader.SetUniform("u_Textures", 0);
        _itemRenderer = new ItemEntityRenderer(Gl, _itemShader, itemVisuals, _items);
        var mobVisuals = new MobVisuals(_mobs, content.MobLooks, textureFiles, Console.WriteLine);
        _mobTextures = new TextureArray(Gl, [.. mobVisuals.TextureNames.Select(name => name == MobVisuals.MissingTexture
            ? Image.CreateMissing(MobModel.TextureSize, MobModel.TextureSize)
            : LoadImage(name, textureFiles.PathFor(name, TextureKind.Mob), MobModel.TextureSize))], mipmaps: false);
        _mobShader = ShaderProgram.FromFiles(Gl, Path.Combine(shaders, "mob"));
        _mobShader.SetUniform("u_Textures", 1); // массив текстур мобов — на текстурном блоке 1, блоки остаются на 0
        _mobRenderer = new MobRenderer(Gl, _mobShader, _mobs, mobVisuals);
        _skyShader = ShaderProgram.FromFiles(Gl, Path.Combine(shaders, "sky"));
        _skyShader.SetUniform("u_Textures", 0);
        _sky = new SkyRenderer(Gl, _skyShader, sunLayer, sunLayer + 1);
        _hud = new Hud(Gl, Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts", "ui.ttf"), Window.FramebufferSize,
            _blockTextures, itemVisuals, _items, names, content.Quests);
        _journal = new JournalScreen(Gl, Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts", "ui.ttf"), Window.FramebufferSize,
            _blockTextures, itemVisuals, _items, content.Quests);
        _inventoryScreen = new InventoryScreen(Gl, Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts", "ui.ttf"),
            Window.FramebufferSize, _blockTextures, itemVisuals, _items, _registry, content.Recipes, names);

        // Позицию задаст сервер в JoinAccepted. До неё чанков нет, и тело стоит на месте.
        _controller = new PlayerController(_camera, _world.Chunks, _registry);
        UpdateAspectRatio(Window.FramebufferSize);

        connection.Send(new JoinRequest("Player"));
    }

    /// <summary>
    /// Массив текстур: сначала текстуры блоков (по слоям <see cref="BlockVisuals"/>), за ними картинки предметов
    /// (<see cref="ItemVisuals"/>), за ними — стадии трещин (<see cref="CrackRenderer"/>), последними — солнце и луна (<see cref="SkyRenderer"/>).
    /// </summary>
    private TextureArray LoadTextures(IReadOnlyList<string> blockNames, IReadOnlyList<string> itemNames, TextureFiles files)
    {
        const int MissingSize = 16;
        var images = new List<Image>(blockNames.Count + itemNames.Count + CrackRenderer.Stages);

        foreach (var name in blockNames)
            images.Add(name == BlockVisuals.MissingTexture ? Image.CreateMissing(MissingSize, MissingSize) : Load(name, files.PathFor(name, TextureKind.Block)));
        foreach (var name in itemNames)
            images.Add(Load(name, files.PathFor(name, TextureKind.Item)));
        var effects = Path.Combine(AppContext.BaseDirectory, "Assets", "Textures", "Effects");
        for (var stage = 0; stage < CrackRenderer.Stages; stage++)
            images.Add(Load($"destroy_{stage}", Path.Combine(effects, $"destroy_{stage}.png")));
        var sky = Path.Combine(AppContext.BaseDirectory, "Assets", "Textures", "Sky");
        images.Add(Load("sun", Path.Combine(sky, "sun.png")));
        images.Add(Load("moon", Path.Combine(sky, "moon.png")));

        Console.WriteLine($"[Client] Текстуры: {blockNames.Count} слоёв блоков, {itemNames.Count} картинок предметов, {CrackRenderer.Stages} стадий трещин, солнце и луна");
        return new TextureArray(Gl, images);

        Image Load(string name, string path) => LoadImage(name, path, MissingSize);
    }

    /// <summary>
    /// Картинка для слоя массива текстур. Нет файла или не тот размер (все слои массива одного размера) — не повод падать:
    /// будет шахматка, а в логе видно, что не так. Картинку чужого размера могла положить и опечатка, и мод.
    /// </summary>
    private static Image LoadImage(string name, string path, int size)
    {
        if (!File.Exists(path))
        {
            Console.WriteLine($"[Client] Нет текстуры {name}: {path}");
            return Image.CreateMissing(size, size);
        }
        var image = Image.Load(path);
        if (image.Width == size && image.Height == size)
            return image;
        Console.WriteLine($"[Client] Текстура {name} — {image.Width}×{image.Height}, нужна {size}×{size}: {path}");
        return Image.CreateMissing(size, size);
    }

    protected override void OnTick()
    {
        if (_session == null)
            return;
        // Сервер тикает в своём потоке; ответы на действия клиента приходят через очередь, обычно к следующему тику.
        if (integratedServer?.Fault is { } fault)
            throw new InvalidOperationException("Встроенный сервер упал", fault);

        // Положения сущностей до сообщений этого тика становятся «прошлыми»: между ними и новыми идёт интерполяция.
        _entities.BeginTick();
        // Часы — до сообщений: сверка, пришедшая в этом тике, уже учитывает его (сервер прибавляет тик в конце своего).
        _worldClock.Tick();
        ProcessServerMessages();
        // После сообщений: путь мобов за этот тик качает их лапы.
        _entities.EndTick();

        if (backgroundFlight && RunBackgroundFlight() is { } flightInput)
            _controller.TickAutomated(flightInput);
        else
            _controller.Tick(Input, controlsEnabled: Input.IsCursorCaptured);

        if (++_tick % GameTime.TicksPerSecond == 0)
            UpdateStatusText();
        if (_tick % (GameTime.TicksPerSecond * 10) == 0)
        {
            // Память — чтобы при долгом полёте было видно, что она не растёт без предела.
            Console.WriteLine($"[Client] Чанков {_world.Chunks.Count}, мешей {_chunkRenderer.MeshCount} (в очереди {_chunkRenderer.Pending}), сущностей {_entities.Count}, " +
                              $"память {GC.GetTotalMemory(false) / 1024 / 1024} МБ, позиция {_controller.Position:F0}; {_meshStats}; " +
                              $"самый долгий кадр {_frameTimes.MaxMs:F1} мс, кадров дольше 20 мс: {_frameTimes.Slow}");
            _meshStats = default;
            _frameTimes = default;
        }

        // Шлём позицию и взгляд, только если они изменились. NaN в начальной позиции гарантирует первую отправку.
        // До JoinAccepted позиция ещё не настоящая (начало координат): сервер начал бы грузить чанки вокруг неё.
        var look = _controller.LookAngles;
        if (_joined && (_controller.Position != _lastSentPosition || look != _lastSentLook))
        {
            connection.Send(new PlayerMove(_controller.Position, look, _teleportId));
            _lastSentPosition = _controller.Position;
            _lastSentLook = look;
        }
        // Центр области загрузки — там же, где у сервера: чанк, в котором стоит игрок.
        _world.Center = BlockPos.Containing(_controller.Position).Chunk;
    }

    private void ProcessServerMessages()
    {
        while (connection.TryReceive(out var message))
        {
            switch (message)
            {
                case JoinAccepted accepted:
                    VerifyNames("блоков", accepted.BlockNames, _registry.All.Select(b => b.Name));
                    VerifyNames("предметов", accepted.ItemNames, _items.All.Select(i => i.Name));
                    VerifyNames("мобов", accepted.MobNames.IsDefault ? [] : accepted.MobNames, _mobs.All.Select(m => m.Name));
                    _controller.Teleport(accepted.StartPosition);
                    _controller.LookAngles = accepted.StartLook;
                    _mode = accepted.Mode;
                    _world.LoadArea = accepted.LoadArea;
                    _worldClock.Sync(accepted.WorldTime);
                    _world.Center = BlockPos.Containing(accepted.StartPosition).Chunk;
                    _joined = true;
                    UpdateStatusText();
                    Console.WriteLine($"[Client] Подключён к серверу, id игрока {accepted.PlayerId}, режим {_mode.ToName()}");
                    break;

                case GameModeChanged changedMode:
                    _mode = changedMode.Mode;
                    // Летать можно только в творческом. Скорость полёта погасит телепорт, который сервер шлёт следом.
                    if (_mode != GameMode.Creative)
                        _controller.IsFlying = false;
                    UpdateStatusText();
                    Console.WriteLine($"[Client] Режим {_mode.ToName()}");
                    break;

                case PlayerTeleport teleport:
                    // Сервер отклонил движение (или перенёс игрока): встаём, где он сказал, и считаем дальше от этой точки.
                    _controller.Teleport(teleport.Position);
                    _teleportId = teleport.TeleportId;
                    Console.WriteLine($"[Client] Сервер перенёс игрока в {teleport.Position}");
                    break;

                case TimeSync sync:
                    _worldClock.Sync(sync.WorldTime);
                    break;

                case ChunkData data:
                    _world.AddChunk(data.ToChunk());
                    break;

                case ChunkUnload unload:
                    _world.RemoveChunk(unload.Position);
                    break;

                case BlockChanged changed:
                    _world.SetBlock(changed.Position, changed.Block);
                    if (backgroundStage9 && changed.Block == _registry.Get("base:torch").Id)
                        _stage9TorchPlaced = true;
                    break;

                case ChunkLightChanged light:
                    _world.SetLight(light.Position, light.Light.AsMemory());
                    break;

                case InventoryContents contents:
                    if (contents.Slots.Length != Inventory.SlotCount)
                        throw new InvalidDataException($"Инвентарь от сервера: {contents.Slots.Length} слотов вместо {Inventory.SlotCount}");
                    for (var slot = 0; slot < Inventory.SlotCount; slot++)
                        _inventory.Set(slot, contents.Slots[slot]);
                    _inventory.TrySelect(contents.SelectedSlot);
                    _inventoryReceived = true;
                    UpdateStatusText();
                    break;

                case InventoryChanged changed:
                    foreach (var (slot, stack) in changed.Slots)
                        _inventory.Set(slot, stack);
                    UpdateStatusText();
                    break;

                case HealthChanged health:
                    _health = (health.Health, health.MaxHealth);
                    UpdateStatusText();
                    break;

                case PlayerKnockback knockback:
                    _controller.Knockback(knockback.Velocity);
                    break;

                case DeathNotice death:
                    // Вещи уже выпали на сервере (и с курсора тоже): экраны закрываются без возврата курсора.
                    _deathCause = death.Cause == "base:mob" && _mobs.Contains(death.Killer)
                        ? "Убийца: " + _mobDisplayNames.GetValueOrDefault(_mobs.Get(death.Killer).Name, _mobs.Get(death.Killer).Name)
                        : DeathCauses.Text(death.Cause);
                    _inventoryOpen = false;
                    _inventoryScreen.Close();
                    _journalOpen = false;
                    Input.ReleaseCursor();
                    Console.WriteLine($"[Client] Игрок погиб: {death.Cause}");
                    break;

                case QuestBookContents book:
                    _quests = new QuestBook();
                    foreach (var name in book.Completed)
                        _quests.Complete(name);
                    foreach (var (name, count) in book.Progress)
                        _quests.SetProgress(name, count);
                    break;

                case QuestChanged quest:
                    if (!quest.Completed)
                        _quests.SetProgress(quest.Quest, quest.Progress);
                    else if (_quests.Complete(quest.Quest) && _questRegistry.TryGet(quest.Quest, out var completed))
                        _hud.ShowQuestCompleted(completed);
                    break;

                default:
                    if (message is EntityDied died)
                    {
                        if ((backgroundCombat || backgroundStage9) && died.Entity == _combatMob)
                            _combatMobDied = true;
                        if (backgroundStage9 && died.Entity == _stage9Sheep)
                            _stage9SheepDied = true;
                    }
                    if (!_entities.Apply(message, _clock.Elapsed.TotalSeconds))
                        Console.WriteLine($"[Client] Неизвестное сообщение {message.GetType().Name}");
                    break;
            }
        }
    }

    /// <summary>
    /// Числовые id блоков и предметов у клиента и сервера должны означать одно и то же. Если таблицы разошлись
    /// (разные версии или моды), продолжать нельзя: мир отрисовался бы не теми блоками, а в слотах были бы не те предметы.
    /// </summary>
    private static void VerifyNames(string what, IReadOnlyList<string> serverNames, IEnumerable<string> clientNames)
    {
        var client = clientNames.ToArray();
        if (!client.SequenceEqual(serverNames))
        {
            throw new InvalidOperationException(
                $"Таблица {what} сервера не совпадает с клиентской.\nСервер: {string.Join(", ", serverNames)}\nКлиент: {string.Join(", ", client)}");
        }
    }

    protected override void OnRender(double deltaTime, float alpha)
    {
        if (_session == null)
        {
            RenderMenu();
            return;
        }
        // deltaTime — промежуток от прошлого кадра: долгий кадр виден по нему в следующем.
        // Первый промежуток не считаем: в него входит запуск (окно, текстуры, шейдеры), а не игра.
        var frameMs = deltaTime * 1000;
        if (_framesRendered++ > 0)
            _frameTimes = (Math.Max(_frameTimes.MaxMs, frameMs), _frameTimes.Slow + (frameMs > 20 ? 1 : 0));

        var actionsAllowed = HandleFrameInput();
        _controller.UpdateEye(alpha);
        if (backgroundStage9)
            RunBackgroundStage9();
        else if (backgroundCombat)
            RunBackgroundCombat();
        var eye = _controller.EyePosition;
        _target = VoxelRaycast.Cast(_world.Chunks, _registry, eye, _camera.Forward, GameRules.BlockReach);
        // Моб ближе блока закрывает его собой: выделен моб, блок за ним не выделяется и не ломается.
        _mobTarget = null;
        _entities.RemoveDead(_clock.Elapsed.TotalSeconds);
        if (_entities.RaycastMob(_mobs, eye, _camera.Forward, GameRules.EntityReach, alpha) is { } mobHit
            && (_target is not { } blockHit || mobHit.Distance < blockHit.Distance))
        {
            _mobTarget = mobHit.Value;
            _mobTargetId = mobHit.Entity;
            _target = null;
        }
        if (actionsAllowed)
        {
            HandleItemActions();
        }
        else
        {
            // Открыли инвентарь или отпустили курсор — ломание и повтор действий прерываются.
            StopBreaking();
            _primaryRepeat.Reset();
            _secondaryRepeat.Reset();
            _attackRepeat.Reset();
        }

        var stats = _chunkRenderer.Update(_world, eye);
        _meshStats.Add(stats);

        // Время суток: цвет неба (фон и туман), яркость неба, солнце и луна. До входа — утро нового мира.
        var worldTime = _worldClock.IsKnown ? _worldClock.At(alpha) : DayCycle.NewWorldTime;
        var atmosphere = Atmosphere.At(worldTime, ViewDistanceBlocks);
        Gl.ClearColor(atmosphere.SkyColor.X, atmosphere.SkyColor.Y, atmosphere.SkyColor.Z, 1f);
        Gl.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
        _blockTextures.Bind(0);
        _sky.Draw(_camera.ViewProjection, worldTime);

        _chunkShader.Use();
        // Камера в начале координат: матрица содержит только поворот и проекцию, а смещения от камеры
        // считаются в double для каждого объекта. Так мир не дрожит и в миллионе блоков от центра.
        var viewProjection = _camera.ViewProjection;
        _chunkShader.SetUniform("u_ViewProjection", viewProjection);
        atmosphere.Apply(_chunkShader);
        _drawnChunks = _chunkRenderer.Draw(_chunkShader, eye, Frustum.FromMatrix(viewProjection));
        _itemRenderer.Draw(viewProjection, eye, _entities, alpha, _clock.Elapsed.TotalSeconds, _world, atmosphere);
        _mobRenderer.Draw(viewProjection, eye, _entities, alpha, _clock.Elapsed.TotalSeconds, _world, atmosphere, _mobTextures);

        DrawSelection(eye);
        DrawMobSelection(eye, alpha);
        DrawCracks(eye, viewProjection);
        // Задания идут только в выживании: в творческом подсказывать их незачем.
        // На экране смерти обычный интерфейс (перекрестие, хотбар, задания) не нужен.
        _hud.Draw(_framebufferSize, _inventory, deltaTime, _inventoryOpen || _journalOpen || _deathCause != null, _mode == GameMode.Survival ? _quests : null,
            _mode == GameMode.Survival ? _health : null);
        if (_inventoryOpen)
            _inventoryScreen.Draw(_framebufferSize, _inventory, _mode == GameMode.Creative, MouseFramebufferPosition,
                station => Crafting.IsStationNear(_world.Chunks, eye, station));
        if (_journalOpen)
            _journal.Draw(_framebufferSize, _quests, _inventory, _mode == GameMode.Survival);
        _hud.DrawToasts(_framebufferSize, deltaTime);
        if (_deathCause != null)
            _hud.DrawDeath(_framebufferSize, _deathCause, MouseFramebufferPosition);

        if (backgroundStage9 && backgroundCapture != null && _stage9Step == 4
            && _clock.Elapsed.TotalSeconds >= _stage9StepAt + 0.25
            && _entities.All.Any(pair => pair.Value.Kind == EntityKind.Item
                && pair.Value.Item.Item == _items.Get("base:wool").Id))
        {
            FrameCapture.SaveBmp(Gl, _framebufferSize.X, _framebufferSize.Y,
                Path.Combine(Path.GetDirectoryName(backgroundCapture)!, "day.bmp"));
            Console.WriteLine("[Playtest] День: овца погибла, шерсть видна на земле");
            _stage9Step = 5;
        }
        if (backgroundStage9 && backgroundCapture != null && _stage9Step == 7 && _stage9TorchPlaced
            && _clock.Elapsed.TotalSeconds >= _stage9StepAt + 0.3)
        {
            FrameCapture.SaveBmp(Gl, _framebufferSize.X, _framebufferSize.Y,
                Path.Combine(Path.GetDirectoryName(backgroundCapture)!, "night.bmp"));
            Console.WriteLine($"[Playtest] Ночь: факел установлен; {DayCycle.Describe(_worldClock.Now)}");
            _stage9Step = 8;
        }

        if (backgroundCapture != null && (!(backgroundCombat || backgroundStage9 || backgroundFlight)
            || backgroundFlight && _flightStartTick >= 0 && _tick - _flightStartTick >= 35 * GameTime.TicksPerSecond
            || _combatMobDied && _clock.Elapsed.TotalSeconds >= _combatStepAt + 0.25)
            && _clock.Elapsed.TotalSeconds >= captureAfterSeconds
            && _joined && _inventoryReceived && _world.LoadArea is { } area
            && _world.Chunks.Count >= area.SortedOffsets().Length)
        {
            if (backgroundFlight)
            {
                if (_controller.Position.Z > _flightStartPosition.Z - 350)
                    throw new InvalidOperationException("Фоновый полёт не прошёл запланированную дистанцию.");
                Console.WriteLine($"[Playtest] Полёт завершён: {_controller.Position:F0}");
            }
            FrameCapture.SaveBmp(Gl, _framebufferSize.X, _framebufferSize.Y, backgroundCapture);
            Console.WriteLine($"[Playtest] Кадр сохранён: {backgroundCapture}; чанков {_world.Chunks.Count}");
            Window.Close();
        }
        if (backgroundCapture != null && _clock.Elapsed.TotalSeconds > (backgroundStage9 ? 110 : backgroundFlight ? 80 : backgroundCombat ? 70 : 45))
            throw new TimeoutException("Фоновый сценарий не завершился вовремя.");
    }

    private void RenderMenu()
    {
        if (_framebufferSize.X <= 0 || _framebufferSize.Y <= 0)
            return;
        Gl.ClearColor(0.08f, 0.12f, 0.16f, 1f);
        Gl.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
        var mouse = MouseFramebufferPosition;
        _menu.Draw(_framebufferSize, mouse);
        if (Input.WasKeyPressed(Key.Escape)
            || Input.WasMousePressed(MouseButton.Left) && _menu.ExitBounds(_framebufferSize).Contains(mouse))
        {
            Window.Close();
            return;
        }
        if (Input.WasKeyPressed(Key.Enter)
            || Input.WasMousePressed(MouseButton.Left) && _menu.PlayBounds(_framebufferSize).Contains(mouse))
        {
            try
            {
                StartGame("world");
            }
            catch (Exception exception)
            {
                _menu.Error = exception.Message;
                Console.Error.WriteLine($"[Menu] Не удалось открыть мир: {exception}");
            }
        }
        if (_session == null && backgroundCapture != null && _clock.Elapsed.TotalSeconds >= captureAfterSeconds)
        {
            FrameCapture.SaveBmp(Gl, _framebufferSize.X, _framebufferSize.Y, backgroundCapture);
            Console.WriteLine($"[Playtest] Главное меню: кадр сохранён: {backgroundCapture}");
            Window.Close();
        }
    }

    /// <summary>Подъём и полёт с тем же вводом и физикой, что при игре; окно остаётся скрытым.</summary>
    private PlayerInput? RunBackgroundFlight()
    {
        if (_flightStartTick < 0)
        {
            if (_clock.Elapsed.TotalSeconds < captureAfterSeconds || !_joined || _world.LoadArea is not { } area
                || _world.Chunks.Count < area.SortedOffsets().Length)
                return null;
            _flightStartTick = _tick;
            _flightStartPosition = _controller.Position;
            _controller.IsFlying = true;
            Console.WriteLine($"[Playtest] Полёт начат: {_controller.Position:F0}");
        }

        var elapsed = _tick - _flightStartTick;
        return elapsed < 10 * GameTime.TicksPerSecond
            ? new PlayerInput(default, Jump: true, Sprint: true)
            : new PlayerInput(new Vector2(0, -1), Sprint: true, Facing: new Vector2(0, -1));
    }

    /// <summary>Проверка боя через обычные сообщения клиента; не использует ввод или фокус рабочего стола.</summary>
    private void RunBackgroundCombat()
    {
        var now = _clock.Elapsed.TotalSeconds;
        if (now < captureAfterSeconds || !_joined || !_inventoryReceived || _world.LoadArea is not { } area
            || _world.Chunks.Count < area.SortedOffsets().Length)
            return;

        var egg = _items.Get("base:zombie_spawn_egg").Id;
        var sword = _items.Get("base:copper_sword").Id;
        switch (_combatStep)
        {
            case 0:
                connection.Send(new CreativeGiveItem(egg));
                _combatStep = 1;
                break;
            case 1 when _inventory.Selected.Item == egg:
                TryPlaceBackgroundZombie(now);
                break;
            case 2:
                var zombie = _entities.All.FirstOrDefault(pair => pair.Value.Kind == EntityKind.Mob
                    && pair.Value.Mob == _mobs.Get("base:zombie").Id && pair.Value.DiedAt == null
                    && Vector3d.Distance(pair.Value.Current, _controller.Position) <= 4);
                if (zombie.Value != null)
                {
                    _combatMob = zombie.Key;
                    if (!backgroundStage9)
                        connection.Send(new CreativeGiveItem(sword));
                    _combatStep = 3;
                    Console.WriteLine($"[Playtest] Зомби появился: {_combatMob}");
                }
                else if (now - _combatStepAt > 1.5)
                    _combatStep = 1;
                break;
            case 3 when _inventory[1].Item == sword:
                SelectSlot(1);
                connection.Send(new SetGameMode(GameMode.Survival));
                _combatStep = 4;
                _combatStepAt = now;
                break;
            case 4 when _mode == GameMode.Survival && _entities.TryGet(_combatMob, out var mob):
                var aim = (mob.Current + new Vector3d(0, 0.9, 0) - _controller.EyePosition).ToVector3();
                _controller.LookAngles = new LookAngles(MathF.Atan2(aim.X, -aim.Z),
                    MathF.Atan2(aim.Y, new Vector2(aim.X, aim.Z).Length()));
                if (now >= _nextCombatAttack && _entities.RaycastMob(_mobs, _controller.EyePosition,
                        _camera.Forward, GameRules.EntityReach, 1) is { Entity: var target } && target == _combatMob)
                {
                    connection.Send(new AttackEntity(_combatMob, _controller.EyePosition, _camera.Forward));
                    _nextCombatAttack = now + 0.6;
                    Console.WriteLine($"[Playtest] Удар по зомби #{++_combatAttacks}");
                }
                break;
        }
        if (_combatMobDied && _combatStep != 5)
        {
            _combatStep = 5;
            _combatStepAt = now;
            Console.WriteLine($"[Playtest] Зомби погиб после {_combatAttacks} попыток удара");
        }
    }

    /// <summary>День, добыча, ночь и факел в одном временном мире перед боем с зомби.</summary>
    private void RunBackgroundStage9()
    {
        var now = _clock.Elapsed.TotalSeconds;
        if (now < captureAfterSeconds || !_joined || !_inventoryReceived || _world.LoadArea is not { } area
            || _world.Chunks.Count < area.SortedOffsets().Length)
            return;

        var sheepEgg = _items.Get("base:sheep_spawn_egg").Id;
        var sword = _items.Get("base:copper_sword").Id;
        var torch = _items.Get("base:torch").Id;
        var zombieEgg = _items.Get("base:zombie_spawn_egg").Id;
        switch (_stage9Step)
        {
            case 0:
                if (!DayCycle.IsDay(_worldClock.Now))
                    throw new InvalidOperationException("Итоговый сценарий должен начаться днём.");
                connection.Send(new CreativeGiveItem(sheepEgg));
                connection.Send(new CreativeGiveItem(sword));
                connection.Send(new CreativeGiveItem(torch));
                _stage9Step = 1;
                break;
            case 1 when _inventory[0].Item == sheepEgg && _inventory[1].Item == sword && _inventory[2].Item == torch:
                SelectSlot(0);
                if (TryUseOnNearbyGround(now, "овцу"))
                    _stage9Step = 2;
                break;
            case 2:
                var sheep = _entities.All.FirstOrDefault(pair => pair.Value.Kind == EntityKind.Mob
                    && pair.Value.Mob == _mobs.Get("base:sheep").Id && pair.Value.DiedAt == null
                    && Vector3d.Distance(pair.Value.Current, _controller.Position) <= 4);
                if (sheep.Value != null)
                {
                    _stage9Sheep = sheep.Key;
                    SelectSlot(1);
                    connection.Send(new SetGameMode(GameMode.Survival));
                    _stage9Step = 3;
                    Console.WriteLine($"[Playtest] День: овца появилась, {_stage9Sheep}");
                }
                else if (now - _combatStepAt > 1.5)
                    _stage9Step = 1;
                break;
            case 3:
                if (_stage9SheepDied)
                {
                    _stage9Step = 4;
                    _stage9StepAt = now;
                    Console.WriteLine($"[Playtest] Овца погибла после {_sheepAttacks} попыток удара");
                    break;
                }
                if (_mode != GameMode.Survival || !_entities.TryGet(_stage9Sheep, out var mob))
                    break;
                var aim = (mob.Current + new Vector3d(0, 0.6, 0) - _controller.EyePosition).ToVector3();
                _controller.LookAngles = new LookAngles(MathF.Atan2(aim.X, -aim.Z),
                    MathF.Atan2(aim.Y, new Vector2(aim.X, aim.Z).Length()));
                if (now >= _nextSheepAttack && _entities.RaycastMob(_mobs, _controller.EyePosition,
                        _camera.Forward, GameRules.EntityReach, 1) is { Entity: var target } && target == _stage9Sheep)
                {
                    connection.Send(new AttackEntity(_stage9Sheep, _controller.EyePosition, _camera.Forward));
                    _nextSheepAttack = now + 0.6;
                    Console.WriteLine($"[Playtest] Удар по овце #{++_sheepAttacks}");
                }
                break;
            case 5:
                for (var hour = 0; hour < 18; hour++)
                    connection.Send(new AdvanceTime());
                connection.Send(new SetGameMode(GameMode.Creative));
                _stage9Step = 6;
                break;
            case 6 when _mode == GameMode.Creative && !DayCycle.IsDay(_worldClock.Now):
                SelectSlot(2);
                if (TryUseOnNearbyGround(now, "факел"))
                {
                    _stage9Step = 7;
                    _stage9StepAt = now;
                }
                break;
            case 7 when !_stage9TorchPlaced && now - _stage9StepAt > 1.5:
                _stage9Step = 6;
                break;
            case 8:
                connection.Send(new CreativeGiveItem(zombieEgg));
                _stage9Step = 9;
                break;
            case 9 when _inventory[3].Item == zombieEgg:
                SelectSlot(3);
                _combatStep = 1;
                _combatAttacks = 0;
                _nextCombatAttack = 0;
                _stage9Step = 10;
                break;
            case 10:
                RunBackgroundCombat();
                break;
        }
    }

    private void TryPlaceBackgroundZombie(double now)
    {
        if (TryUseOnNearbyGround(now, "зомби"))
            _combatStep = 2;
    }

    private bool TryUseOnNearbyGround(double now, string what)
    {
        for (var offset = 0; offset < 16; offset++)
        {
            var direction = (_spawnDirection + offset) % 16;
            _controller.LookAngles = new LookAngles(direction * MathF.Tau / 16, -0.7f);
            if (VoxelRaycast.Cast(_world.Chunks, _registry, _controller.EyePosition, _camera.Forward,
                    GameRules.BlockReach) is not { Normal.Y: 1, Distance: >= 1.3f and <= 3.2f })
                continue;
            connection.Send(new UseItem(ItemAction.Secondary, _controller.EyePosition, _camera.Forward));
            _spawnDirection = direction + 1;
            _combatStepAt = now;
            Console.WriteLine($"[Playtest] Попытка поставить {what}: направление {direction}");
            return true;
        }
        throw new InvalidOperationException($"Рядом с игроком не найдена площадка для {what}.");
    }

    /// <summary>
    /// Рамка вокруг моба под прицелом — по коробу тела, как его видит сервер (по осям мира, не повёрнута с мобом): по нему
    /// и попадает луч. Положение — то же, что у нарисованной модели.
    /// </summary>
    private void DrawMobSelection(Vector3d eye, float alpha)
    {
        if (_mobTarget is not { } entity)
            return;
        const float Grow = 0.004f;
        var mob = _mobs.Get(entity.Mob);
        var body = Shared.Physics.BoxPhysics.BodyAt(entity.At(alpha), mob.Width, mob.Height);
        var size = (body.Max - body.Min).ToVector3();
        _lineShader.Use();
        _lineShader.SetUniform("u_ViewProjection", _camera.ViewProjection);
        _lineShader.SetUniform("u_Model", Matrix4x4.CreateScale(size + new Vector3(Grow))
                                          * Matrix4x4.CreateTranslation((body.Min - eye).ToVector3() - new Vector3(Grow / 2)));
        _selectionBox.Draw();
    }

    private void DrawSelection(Vector3d eye)
    {
        if (_target is not { } target)
            return;

        // Рамка чуть больше короба, иначе её линии совпадут с рёбрами граней и будут мерцать (z-fighting).
        // У блока не-куба — вокруг каждого короба формы: у факела — вокруг столбика, у полублока — вокруг половины.
        const float Grow = 0.004f;
        var block = target.Block;
        var offset = (new Vector3d(block.X, block.Y, block.Z) - eye).ToVector3();

        _lineShader.Use();
        _lineShader.SetUniform("u_ViewProjection", _camera.ViewProjection);
        foreach (var box in _registry.ShapeOf(_world.Chunks.GetBlock(block)).Boxes)
        {
            _lineShader.SetUniform("u_Model", Matrix4x4.CreateScale(box.Size + new Vector3(Grow))
                                              * Matrix4x4.CreateTranslation(offset + box.Min - new Vector3(Grow / 2)));
            _selectionBox.Draw();
        }
    }

    protected override void OnResize(Vector2D<int> framebufferSize) => UpdateAspectRatio(framebufferSize);

    private Vector2 MouseFramebufferPosition
    {
        get
        {
            var windowSize = Window.Size;
            return new Vector2(
                Input.MousePosition.X * _framebufferSize.X / Math.Max(1, windowSize.X),
                Input.MousePosition.Y * _framebufferSize.Y / Math.Max(1, windowSize.Y));
        }
    }

    private void UpdateAspectRatio(Vector2D<int> size)
    {
        // При сворачивании окна размер становится 0×0, деление дало бы NaN в матрице проекции.
        _framebufferSize = size;
        if (size.X > 0 && size.Y > 0)
            _camera.AspectRatio = (float)size.X / size.Y;
    }

    private static readonly Key[] HotbarKeys =
        [Key.Number1, Key.Number2, Key.Number3, Key.Number4, Key.Number5, Key.Number6, Key.Number7, Key.Number8, Key.Number9];

    /// <summary>Захват курсора, взгляд мышью и выбор слота. Возвращает, можно ли в этом кадре применять предмет.</summary>
    private bool HandleFrameInput()
    {
        if (_deathCause != null)
        {
            // Экран смерти: кнопка «Возродиться» (или Enter). Возродит сервер — он пришлёт телепорт и здоровье.
            var button = HudLayout.RespawnButton(_framebufferSize.X, _framebufferSize.Y, Engine.Ui.UiScale.For(_framebufferSize.X, _framebufferSize.Y));
            if ((Input.WasMousePressed(MouseButton.Left) && button.Contains(MouseFramebufferPosition)) || Input.WasKeyPressed(Key.Enter))
            {
                _deathCause = null;
                connection.Send(new Respawn());
                Input.CaptureCursor();
            }
            return false;
        }

        if (_inventoryOpen)
        {
            if (Input.WasKeyPressed(Key.Escape) || Input.WasKeyPressed(Key.E))
            {
                _inventoryOpen = false;
                _inventoryScreen.Close();
                connection.Send(new ReturnInventoryCursor());
                Input.CaptureCursor();
                return false;
            }

            _inventoryScreen.HandlePointer(MouseFramebufferPosition, _framebufferSize,
                Input.WasMousePressed(MouseButton.Left), Input.WasMousePressed(MouseButton.Right),
                Input.IsMouseDown(MouseButton.Left), Input.IsMouseDown(MouseButton.Right),
                Input.IsKeyDown(Key.ShiftLeft) || Input.IsKeyDown(Key.ShiftRight), _inventory,
                _mode == GameMode.Creative, connection.Send);
            _inventoryScreen.Scroll(MouseFramebufferPosition, _framebufferSize, _mode == GameMode.Creative, Input.ScrollDelta);
            return false;
        }

        if (_journalOpen)
        {
            if (Input.WasKeyPressed(Key.Escape) || Input.WasKeyPressed(Key.J))
            {
                _journalOpen = false;
                Input.CaptureCursor();
            }
            else
            {
                _journal.Scroll(Input.ScrollDelta);
            }
            return false;
        }

        if (!Input.IsCursorCaptured)
        {
            // Клик, захвативший курсор, не должен заодно сломать блок: действия — только со следующего кадра.
            if (Input.WasMousePressed(MouseButton.Left))
                Input.CaptureCursor();
            return false;
        }

        if (Input.WasKeyPressed(Key.Escape))
        {
            Input.ReleaseCursor();
            return false;
        }

        if (Input.WasKeyPressed(Key.E) && _inventoryReceived)
        {
            _inventoryOpen = true;
            Input.ReleaseCursor();
            return false;
        }

        if (Input.WasKeyPressed(Key.J) && _joined)
        {
            _journalOpen = true;
            Input.ReleaseCursor();
            return false;
        }

        _controller.Look(Input.MouseDelta);

        // Полёт — только в творческом режиме.
        if (Input.WasKeyPressed(Key.F) && _mode == GameMode.Creative)
        {
            _controller.IsFlying = !_controller.IsFlying;
            UpdateStatusText();
        }

        // Смену режима решает сервер: клиент переключится, когда придёт GameModeChanged.
        // Временно, до команд и прав доступа (сейчас сервер разрешает её всем).
        if (Input.WasKeyPressed(Key.G) && _joined)
            connection.Send(new SetGameMode(_mode == GameMode.Creative ? GameMode.Survival : GameMode.Creative));
        // T — время на «час» (1/24 суток) вперёд: для проверок, временно, как G. Переводит сервер, клиент узнает из TimeSync.
        if (Input.WasKeyPressed(Key.T) && _joined)
            connection.Send(new AdvanceTime());

        if (_inventoryReceived)
        {
            HandleSlotSelection();
            // Q — выбросить штуку из руки, Ctrl+Q — всю стопку. Что выбросить, решает сервер по своему инвентарю.
            if (Input.WasKeyPressed(Key.Q) && !_inventory.Selected.IsEmpty)
                connection.Send(new DropItem(WholeStack: Input.IsKeyDown(Key.ControlLeft) || Input.IsKeyDown(Key.ControlRight)));
        }

        return true;
    }

    /// <summary>Клавиши 1–9 и колесо мыши. Слот выбирает сам клиент и сообщает серверу.</summary>
    private void HandleSlotSelection()
    {
        for (var slot = 0; slot < HotbarKeys.Length; slot++)
        {
            if (Input.WasKeyPressed(HotbarKeys[slot]))
                SelectSlot(slot);
        }

        // Колесо от себя — слот левее, на себя — правее; за краем хотбара выбор переходит на другой край.
        _scroll += Input.ScrollDelta;
        var steps = (int)_scroll;
        _scroll -= steps;
        if (steps != 0)
            SelectSlot(((_inventory.SelectedSlot - steps) % Inventory.HotbarSize + Inventory.HotbarSize) % Inventory.HotbarSize);
    }

    private void SelectSlot(int slot)
    {
        if (slot == _inventory.SelectedSlot || !_inventory.TrySelect(slot))
            return;
        connection.Send(new SelectHotbarSlot(slot));
        UpdateStatusText();
    }

    /// <summary>
    /// Кнопки мыши означают действия предмета, а не «сломать/поставить»: смысл задаёт предмет в руке на сервере.
    /// Вызывается после обновления камеры и луча выделения, поэтому сервер повторит луч из того же положения,
    /// по которому нарисована рамка, и изменится именно выделенный блок.
    /// </summary>
    private void HandleItemActions()
    {
        // В творческом блок ломается сразу, поэтому удержание ЛКМ повторяет действие с паузой; в выживании ЛКМ ломает
        // удержанием, и темп задаёт твёрдость блока.
        var now = _clock.Elapsed.TotalSeconds;
        var attack = _attackRepeat.Update(Input.WasMousePressed(MouseButton.Left), Input.IsMouseDown(MouseButton.Left), now);
        if (_mobTarget != null)
        {
            _primaryRepeat.Reset();
            StopBreaking();
            if (attack)
                connection.Send(new AttackEntity(_mobTargetId, _controller.EyePosition, _camera.Forward));
        }
        else if (_mode == GameMode.Creative)
        {
            if (_primaryRepeat.Update(Input.WasMousePressed(MouseButton.Left), Input.IsMouseDown(MouseButton.Left), now))
                connection.Send(new UseItem(ItemAction.Primary, _controller.EyePosition, _camera.Forward));
        }
        else
        {
            _primaryRepeat.Reset();
            UpdateBreaking();
        }

        if (_secondaryRepeat.Update(Input.WasMousePressed(MouseButton.Right), Input.IsMouseDown(MouseButton.Right), now))
            connection.Send(new UseItem(ItemAction.Secondary, _controller.EyePosition, _camera.Forward));
    }

    /// <summary>
    /// Удержание ЛКМ в выживании. Пока цель, предмет в руке и сам блок те же — ломание идёт (его ведёт сервер по тикам).
    /// Сменилось что-то из этого (в том числе блок сломан и прицел перешёл на следующий) — серверу уходит новое основное
    /// действие, как при нажатии. Отпустили кнопку или прицел ушёл в пустоту — ломание останавливается.
    /// </summary>
    private void UpdateBreaking()
    {
        if (!Input.IsMouseDown(MouseButton.Left) || _target is not { } target)
        {
            StopBreaking();
            return;
        }

        var block = _world.Chunks.GetBlock(target.Block);
        var held = _inventory.Selected.Item;
        if (_breaking is { } current && current.Pos == target.Block && current.Block == block && current.Held == held
            && current.Slot == _inventory.SelectedSlot)
            return;

        connection.Send(new UseItem(ItemAction.Primary, _controller.EyePosition, _camera.Forward));
        var seconds = Mining.BreakSeconds(_registry.Get(block).Mining, _items.Get(held).Tool);
        _breaking = (target.Block, block, held, _inventory.SelectedSlot, _clock.Elapsed.TotalSeconds, seconds);
    }

    private void StopBreaking()
    {
        if (_breaking == null)
            return;
        _breaking = null;
        connection.Send(new StopBreaking());
    }

    /// <summary>
    /// Трещины на блоке, который ломают. Только у предметов, ломающих удержанием (рука, инструменты, предметы-блоки):
    /// у предмета со своим поведением (волшебная палочка мода) ЛКМ значит другое, и трещины ввели бы в заблуждение.
    /// </summary>
    private void DrawCracks(Vector3d eye, Matrix4x4 viewProjection)
    {
        if (_breaking is not { Seconds: > 0 } breaking)
            return;
        var behavior = _items.Get(breaking.Held).Behavior;
        if (behavior != ItemRegistry.HandBehavior && behavior != ItemRegistry.PlaceBlockBehavior)
            return;

        var progress = (_clock.Elapsed.TotalSeconds - breaking.Start) / breaking.Seconds;
        var offset = (new Vector3d(breaking.Pos.X, breaking.Pos.Y, breaking.Pos.Z) - eye).ToVector3();
        _cracks.Draw(viewProjection, offset, _registry.ShapeOf(breaking.Block).Bounds, CrackRenderer.StageFor(progress));
    }

    /// <summary>
    /// Дальность прорисовки в блоках — для тумана: меши есть у чанков, у которых пришли все соседи по граням, то есть
    /// на кольцо ближе края области загрузки. До входа — дальность по умолчанию.
    /// </summary>
    private float ViewDistanceBlocks =>
        ((_world.LoadArea?.Horizontal ?? GameServer.DefaultViewDistance + 1) - 1) * ChunkMath.Size;

    private void UpdateStatusText()
    {
        // Предмет в руке — до хотбара на экране (шаг 3.6) он виден только здесь.
        var held = _inventory.Selected;
        var item = held.IsEmpty ? "пусто" : $"{_items.Get(held.Item).Name} ×{held.Count}";
        // Позиция ног, полёт и режим — для проверок скриптом: по заголовку видно, стоит игрок, падает или упёрся.
        var player = _controller is null ? "" : $"{_controller.Position}{(_controller.IsFlying ? " полёт" : "")} | ";
        var mode = _mode == GameMode.Creative ? "творческий" : "выживание";
        var health = _health is { } h ? $" | здоровье {h.Current}/{h.Max}" : "";
        var time = _worldClock.IsKnown ? $" | {DayCycle.Describe(_worldClock.Now)}" : "";
        StatusText = $"{player}{mode}{health}{time} | слот {_inventory.SelectedSlot + 1}: {item} | " +
                     $"чанков {_world.Chunks.Count}, мешей {_chunkRenderer?.MeshCount ?? 0}, нарисовано {_drawnChunks}";
    }

    protected override void OnUnload()
    {
        try
        {
            DisposeGameResources();
        }
        finally
        {
            try { _session?.Dispose(); }
            finally { _menu?.Dispose(); }
        }
    }

    private void DisposeGameResources()
    {
        if (_gameResourcesDisposed)
            return;
        _gameResourcesDisposed = true;
        _chunkRenderer?.Dispose();
        _blockTextures?.Dispose();
        _inventoryScreen?.Dispose();
        _cracks?.Dispose();
        _crackShader?.Dispose();
        _itemRenderer?.Dispose();
        _itemShader?.Dispose();
        _mobRenderer?.Dispose();
        _mobShader?.Dispose();
        _mobTextures?.Dispose();
        _sky?.Dispose();
        _skyShader?.Dispose();
        _hud?.Dispose();
        _journal?.Dispose();
        _selectionBox?.Dispose();
        _lineShader?.Dispose();
        _chunkShader?.Dispose();
    }
}
