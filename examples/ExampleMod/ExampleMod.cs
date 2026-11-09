using Api;
using Shared;
using Shared.Items;

namespace ExampleMod;

/// <summary>
/// Пример мода: светящаяся аметистовая руда (блок и предмет — в <c>content/</c>, текстура — в <c>textures/</c>), волшебная
/// палочка с поведением на C# (ПКМ — свет и время суток в лог), рецепт, задание и собственный моб (в <c>content/</c>), а также обработчики событий. Кроме того, <c>content/overrides/sand.json</c> заменяет ванильный
/// песок (<c>"override": true</c>) — новая текстура; для этого мод зависит от <c>base</c> в <c>mod.json</c>.
/// Игра находит этот класс сама: он единственный реализует <see cref="IMod"/>.
/// </summary>
public sealed class ExampleMod : IMod
{
    public void Load(IModContext context)
    {
        // Определения уже загружены из JSON (свои и ванильные): берём их id по постоянным именам.
        var stone = context.Blocks.Get("base:stone").Id;
        var amethystOre = context.Blocks.Get("example_mod:amethyst_ore").Id;
        var amethystOreItem = context.Items.Get("example_mod:amethyst_ore").Id;
        var wand = context.Items.Get("example_mod:wand").Id;
        var copperIngot = context.Items.Get("base:copper_ingot").Id;
        var crystalSheep = context.Mobs.Get("example_mod:crystal_sheep").Id;

        // Предмет example_mod:wand ссылается на это поведение полем "behavior" в своём JSON.
        context.RegisterItemBehavior("example_mod:wand", new WandBehavior(stone, amethystOre, context.Log));

        // Аметистовая руда в выживании даёт вдвое больше: одну штуку роняет игра, вторая выпадает рядом от мода.
        context.Events.OnBlockBroken(e =>
        {
            if (e.Block != amethystOre || e.Player.Mode != GameMode.Survival)
                return;
            e.World.SpawnItem(new Vector3d(e.Position.X + 0.5, e.Position.Y, e.Position.Z + 0.5), new ItemStack(amethystOreItem, 1));
            context.Log($"{e.Player.Name} добыл аметистовую руду: +1 в награду");
        });

        // Награда за своё задание (content/quests/amethyst.json): три медных слитка. Что не влезло в инвентарь — падает
        // к ногам игрока, а не пропадает.
        context.Events.OnQuestCompleted(e =>
        {
            if (e.Quest.Name != "example_mod:amethyst")
                return;
            var left = e.Player.Inventory.Add(new ItemStack(copperIngot, 3));
            if (left > 0)
                e.World.SpawnItem(e.Player.Position, new ItemStack(copperIngot, left));
            context.Log($"{e.Player.Name} выполнил «{e.Quest.Title}»: награда — 3 медных слитка");
        });

        // Погибшему — строка в лог: причина приходит в событии.
        context.Events.OnPlayerDied(e => context.Log($"{e.Player.Name} погиб ({e.Cause}), вещи лежат на месте"));

        // Свой моб задаётся JSON; подписка показывает, кто убил его и каким предметом.
        context.Events.OnMobKilled(e =>
        {
            if (e.Mob == crystalSheep)
                context.Log($"{e.Killer.Name} добыл аметистовую овцу предметом {context.Items.Get(e.Weapon).Name}");
        });

        // Палочка — каждому вошедшему, у кого её ещё нет.
        context.Events.OnPlayerJoined(e =>
        {
            for (var slot = 0; slot < Inventory.Size; slot++)
            {
                if (e.Player.Inventory[slot].Item == wand)
                    return;
            }
            e.Player.Inventory.Add(new ItemStack(wand, 1));
            context.Log($"{e.Player.Name} получил волшебную палочку");
        });
    }
}
