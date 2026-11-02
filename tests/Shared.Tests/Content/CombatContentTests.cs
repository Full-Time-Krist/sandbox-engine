using Shared.Content;
using Shared.Items;

namespace Shared.Tests.Content;

public sealed class CombatContentTests
{
    [Theory]
    [InlineData("wooden", 4)]
    [InlineData("stone", 5)]
    [InlineData("copper", 6)]
    public void Sword_HasDamageAndWorkbenchRecipe(string material, int damage)
    {
        var content = GameContent.Load();
        var item = content.Items.Get($"base:{material}_sword");
        Assert.Equal(damage, item.Damage);
        Assert.Equal(1, item.MaxStackSize);
        var recipe = content.Recipes.Get(item.Name);
        Assert.Equal(content.Blocks.Get("base:crafting_table").Id, recipe.Station);
        Assert.Equal(new ItemStack(item.Id, 1), recipe.Result);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("\"six\"")]
    public void Damage_RejectsInvalidValue(string value) => Assert.Throws<ContentLoadException>(() => ContentLoader.Load([
        new ContentJsonFile("base/item.json", $$"""{"type":"item","name":"base:sword","maxStackSize":1,"damage":{{value}}}""")
    ]));

    [Theory]
    [InlineData("\"attack\":{\"damage\":0,\"reach\":1,\"cooldownTicks\":20}")]
    [InlineData("\"attack\":{\"damage\":3,\"reach\":0,\"cooldownTicks\":20}")]
    [InlineData("\"attack\":{\"damage\":3,\"reach\":1,\"cooldownTicks\":0}")]
    [InlineData("\"spawn\":{\"group\":\"oops\",\"minLight\":0,\"maxLight\":7}")]
    [InlineData("\"spawn\":{\"group\":\"hostile\",\"minLight\":8,\"maxLight\":7}")]
    [InlineData("\"spawn\":{\"group\":\"passive\",\"minLight\":9,\"maxLight\":16}")]
    [InlineData("\"spawn\":{\"group\":\"passive\",\"minLight\":9,\"maxLight\":15,\"ground\":\"base:missing\"}")]
    public void Mob_RejectsInvalidAttackAndSpawning(string extra) => Assert.Throws<ContentLoadException>(() => ContentLoader.Load([
        new ContentJsonFile("base/mob.json", $$"""{"type":"mob","name":"base:test","health":8,"speed":2,"size":{"width":0.6,"height":1.8},"behavior":"base:passive",{{extra}}}""")
    ]));
}
