using System.Reflection;
using System.Text;
using Client;
using Engine.Windowing;
using Server;
using Shared;
using Shared.Content;
using Shared.Modding;
using Shared.Networking;
using Shared.Protocol;

// По умолчанию консоль Windows пишет в CP866: при перенаправлении в файл кириллица превращается в кракозябры.
Console.OutputEncoding = Encoding.UTF8;

var product = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyProductAttribute>()?.Product ?? "Game";

// Мир: Sandbox.exe --world имя. Сохранения лежат в %LOCALAPPDATA%\<название игры>\Saves\<имя мира>\,
// а не рядом с exe: папку сборки удаляет dotnet clean.
var worldName = StringArgument("--world") ?? "world";
if (worldName.Length == 0 || worldName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || worldName.Trim('.').Length == 0)
    throw new ArgumentException($"Недопустимое имя мира: '{worldName}'");
var backgroundDir = StringArgument("--background-playtest");
var backgroundMenu = args.Contains("--background-menu");
if (backgroundMenu && backgroundDir == null)
    throw new ArgumentException("--background-menu требует --background-playtest.");
if (backgroundDir != null)
{
    if (!Path.IsPathFullyQualified(backgroundDir))
        throw new ArgumentException("Для фоновой проверки нужен абсолютный путь каталога.");
    Directory.CreateDirectory(backgroundDir);
}
string SavePathFor(string name) => backgroundDir != null
    ? Path.Combine(backgroundDir, "world.db")
    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), product, "Saves", name, "world.db");

// Сид и точка появления действуют только при создании мира, дальше они хранятся в сохранении.
// Сид: --seed 123, без аргумента — случайный. Точка появления: --spawn 1000000 1000000 — для проверки мира
// вдали от центра.
var seed = IntArgument("--seed", 0);
(int, int)? spawnColumn = IntArgument("--spawn", 0) is { } sx ? (sx, IntArgument("--spawn", 1) ?? 0) : null;

// Режим новых игроков: --mode survival (по умолчанию) или --mode creative. Тоже только при создании мира.
GameMode? defaultMode = null;
if (StringArgument("--mode") is { } modeName)
{
    defaultMode = GameModes.TryParse(modeName, out var mode)
        ? mode
        : throw new ArgumentException($"Неизвестный режим: '{modeName}' (survival или creative)");
}

// Моды: общая папка %LOCALAPPDATA%\<название игры>\Mods\ (Linux: ~/.local/share/<название игры>/Mods/), включены во всех мирах.
// --mods ПАПКА подменяет её: так проверки вживую не трогают моды игрока. В меню папку не создаём.
var modsDirectory = StringArgument("--mods")
    ?? (backgroundDir != null ? Path.Combine(backgroundDir, "mods") : Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), product, "Mods"));

// Одиночная игра: сервер и соединение создаются только при входе в мир, после открытия окна.
var captureAfterSeconds = IntArgument("--capture-after", 0) ?? 12;
if (backgroundDir != null && captureAfterSeconds is < 1 or > 45)
    throw new ArgumentOutOfRangeException("--capture-after", "Допустимо от 1 до 45 секунд.");
var backgroundCombat = args.Contains("--background-combat");
var backgroundStage9 = args.Contains("--background-stage9");
var backgroundFlight = args.Contains("--background-flight");
if (backgroundMenu && (backgroundCombat || backgroundStage9 || backgroundFlight))
    throw new ArgumentException("Сценарий меню нельзя совмещать с игровым сценарием.");
if ((backgroundCombat || backgroundStage9 || backgroundFlight) && (backgroundDir == null || defaultMode != GameMode.Creative)
    || (backgroundCombat ? 1 : 0) + (backgroundStage9 ? 1 : 0) + (backgroundFlight ? 1 : 0) > 1)
    throw new ArgumentException("Фоновый сценарий требует --background-playtest и --mode creative; выбери один сценарий.");
using var app = new ClientApp(new WindowSettings { Title = product, IsVisible = backgroundDir == null },
    CreateSession, backgroundMenu ? null : backgroundDir != null || args.Contains("--world") ? worldName : null,
    backgroundDir == null ? null : Path.Combine(backgroundDir, "frame.bmp"), captureAfterSeconds,
    backgroundCombat, backgroundStage9, backgroundFlight);
app.Run();
return 0;

// Сервер первым читает моды и контент; причину ошибки выводим с модом или файлом.
LocalGameSession CreateSession(string name)
{
    try
    {
        return LocalGameSession.Start(SavePathFor(name), seed, spawnColumn, defaultMode, modsDirectory);
    }
    catch (ContentLoadException exception)
    {
        Console.Error.WriteLine($"[Content] Ошибка в контенте игры: {exception.Message}");
        throw;
    }
    catch (ModLoadException exception)
    {
        Console.Error.WriteLine($"[Mods] {exception.Message}");
        throw;
    }
}

// Строка после аргумента name, или null, если аргумента нет.
string? StringArgument(string name)
{
    var index = Array.IndexOf(args, name);
    return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
}

// Число после аргумента name (offset — номер числа: у --spawn их два), или null, если аргумента нет.
int? IntArgument(string name, int offset)
{
    var index = Array.IndexOf(args, name);
    return index >= 0 && index + 1 + offset < args.Length ? int.Parse(args[index + 1 + offset]) : null;
}
