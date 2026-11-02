using System.Collections.Immutable;
using System.Numerics;
using Shared.Items;

namespace Shared.Protocol;

/// <summary>Сообщение от клиента серверу.</summary>
public abstract record ClientMessage;

/// <summary>Удар по мобу: сервер заново проверяет луч, препятствия и перезарядку.</summary>
public sealed record AttackEntity(Entities.EntityId Entity, Vector3d EyePosition, Vector3 LookDirection) : ClientMessage;

/// <summary>Первое сообщение после подключения.</summary>
public sealed record JoinRequest(string PlayerName) : ClientMessage;

/// <summary>
/// Позиция игрока (точка ног) и направление взгляда после тика клиента. Движение считает клиент, а сервер
/// проверяет его тем же кодом физики; неправдоподобное отклоняет и возвращает игрока назад (<see cref="PlayerTeleport"/>).
/// Взгляд сервер не проверяет: он нужен только для сохранения.
/// </summary>
/// <param name="TeleportId">
/// Номер последнего телепорта, который клиент применил. Сообщения со старым номером отправлены до телепорта
/// и посчитаны от старой позиции: сервер их игнорирует.
/// </param>
public sealed record PlayerMove(Vector3d Position, LookAngles Look, int TeleportId) : ClientMessage;

/// <summary>
/// Игрок просит сменить режим (клавиша G). Ответ — <see cref="GameModeChanged"/>. Пока команд и прав доступа нет,
/// сервер разрешает смену всем: игра только одиночная.
/// </summary>
public sealed record SetGameMode(GameMode Mode) : ClientMessage;

/// <summary>
/// Игрок переводит время на «час» вперёд — 1/24 суток (клавиша T, для проверок, временно, как G: до команд).
/// Ответ всем — <see cref="TimeSync"/>.
/// </summary>
public sealed record AdvanceTime : ClientMessage;

/// <summary>Игрок выбрал слот хотбара (клавиши 1–9 или колесо мыши).</summary>
public sealed record SelectHotbarSlot(int Slot) : ClientMessage;

/// <summary>
/// Клик по слоту на экране инвентаря. Клиент шлёт только намерение: сервер применяет его к своей копии тем же кодом
/// (<see cref="Inventory.Click"/>) и присылает изменённые слоты (<see cref="InventoryChanged"/>).
/// </summary>
public sealed record InventoryClick(int Slot, InventoryClickKind Kind) : ClientMessage;

/// <summary>
/// Результат перетаскивания стопки по нескольким слотам. Сервер проверяет все номера и сам применяет
/// распределение к авторитетному инвентарю.
/// </summary>
public sealed record InventoryDragDistribute(ImmutableArray<int> TargetSlots, bool OnePerSlot) : ClientMessage;

/// <summary>Закрытие экрана: сервер возвращает предмет с курсора в инвентарь.</summary>
public sealed record ReturnInventoryCursor : ClientMessage;

/// <summary>
/// Игрок выбрал рецепт в списке на экране инвентаря. Сервер сам проверяет ингредиенты, станок рядом и место
/// под результат (<see cref="Crafting"/>) и присылает изменённые слоты; невыполнимую просьбу молча пропускает.
/// </summary>
/// <param name="Recipe">Имя рецепта (<see cref="Recipe.Name"/>).</param>
/// <param name="All">Shift+клик: делать, пока хватает ингредиентов и места; иначе — один раз.</param>
public sealed record CraftRecipe(string Recipe, bool All) : ClientMessage;

/// <summary>Запрос предмета из палитры творческого режима. Сервер проверяет режим игрока.</summary>
public sealed record CreativeGiveItem(ItemId Item) : ClientMessage;

/// <summary>
/// Игрок применил предмет в руке. Клиент не сообщает, какой блок менять: сервер сам повторяет луч
/// от <paramref name="EyePosition"/> по <paramref name="LookDirection"/> и решает, что делает предмет.
/// Так новые предметы (инструменты, еда, оружие) не потребуют новых сообщений.
/// </summary>
public sealed record UseItem(ItemAction Action, Vector3d EyePosition, Vector3 LookDirection) : ClientMessage;

/// <summary>
/// Игрок отпустил ЛКМ или отвёл взгляд от блока: незаконченное ломание отменяется. Начинает ломание сам <see cref="UseItem"/>
/// с основным действием (предмет в руке на сервере решает, ломать ли).
/// </summary>
public sealed record StopBreaking : ClientMessage;

/// <summary>Выбросить предмет из руки (Q — одну штуку, Ctrl+Q — всю стопку). Сервер создаёт предмет на земле перед игроком.</summary>
public sealed record DropItem(bool WholeStack) : ClientMessage;

/// <summary>Погибший игрок нажал «Возродиться»: сервер переносит его в точку появления с полным здоровьем.</summary>
public sealed record Respawn : ClientMessage;
