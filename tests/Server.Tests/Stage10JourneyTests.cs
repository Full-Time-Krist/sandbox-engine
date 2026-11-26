using System.Numerics;
using Server.Entities;
using Server.Tests.Storage;
using Shared;
using Shared.Blocks;
using Shared.Content;
using Shared.Items;
using Shared.Physics;
using Shared.Protocol;
using Shared.Voxels;

namespace Server.Tests;

public sealed class Stage10JourneyTests
{
    [Fact]
    public void Biomes_CaveOreAndTorch_SurviveRestartInOneWorld()
    {
        using var directory = new TempDirectory();
        var content = GameContent.Load();
        var generator = new BiomeTerrainGenerator(BaseBlocks.From(content.Blocks), seed: 43);
        var ore = content.Blocks.Get("base:copper_ore").Id;
        var torch = content.Blocks.Get("base:torch").Id;
        BlockPos mined = default;
        BlockPos placed = default;

        using (var server = TestServers.Create(savePath: directory.SaveFile, seed: 43, defaultMode: GameMode.Creative))
        {
            var client = TestServers.JoinAndLoad(server);
            Assert.Equal(WorldGeneration.Biomes, server.World.GenerationVersion);
            foreach (var (x, z, biome) in new[]
                     {
                         (0, 0, BiomeTerrainGenerator.Biome.Meadow),
                         (0, 64, BiomeTerrainGenerator.Biome.Forest),
                         (128, 0, BiomeTerrainGenerator.Biome.Desert),
                         (0, -64, BiomeTerrainGenerator.Biome.Mountains),
                     })
            {
                Assert.Equal(biome, generator.Climate(x, z).Biome);
                var height = generator.SurfaceHeight(x, z);
                TestServers.Teleport(server, client, new Vector3d(x + 0.5, height + 2, z + 0.5));
                var surface = new BlockPos(x, height - 1, z);
                TestServers.TickUntil(server, () => server.World.Chunks.Contains(surface.Chunk), "загрузится биом");
                Assert.False(server.World.Chunks.GetBlock(surface).IsAir);
            }

            var entrance = generator.EntranceInCell(-1, 0)!.Value;
            TestServers.Teleport(server, client, new Vector3d(entrance.X + 0.5, entrance.Floor + 2, entrance.Z + 0.5));
            TestServers.TickUntil(server, () =>
                (from x in Enumerable.Range(-3, 3)
                 from y in Enumerable.Range(-2, 3)
                 from z in Enumerable.Range(0, 3)
                 select new ChunkPos(x, y, z)).All(server.World.Chunks.Contains), "загрузится пещера");

            var chunks = server.World.Chunks;
            var found = false;
            Vector3d feet = default;
            foreach (var chunk in chunks.All.Where(c => c.Position.Y is -2 or -1 && c.Position.X is >= -3 and <= -1
                         && c.Position.Z is >= 0 and <= 2))
            {
                var origin = chunk.Position.Origin;
                for (var lx = 1; lx < ChunkMath.Size - 1 && !found; lx++)
                for (var ly = 2; ly < ChunkMath.Size - 1 && !found; ly++)
                for (var lz = 1; lz < ChunkMath.Size - 1 && !found; lz++)
                {
                    var target = new BlockPos(origin.X + lx, origin.Y + ly, origin.Z + lz);
                    if (chunks.GetBlock(target) != ore)
                        continue;
                    foreach (var (dx, dz) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                    {
                        var air = target + new BlockPos(dx, 0, dz);
                        if (!chunks.GetBlock(air).IsAir || !chunks.GetBlock(air + new BlockPos(0, -1, 0)).IsAir
                            || !content.Blocks.CanSupport(chunks.GetBlock(air + new BlockPos(0, -2, 0))))
                            continue;
                        mined = target;
                        placed = air + new BlockPos(0, -1, 0);
                        feet = new Vector3d(air.X + 0.5, air.Y - 1, air.Z + 0.5);
                        found = true;
                        break;
                    }
                }
                if (found)
                    break;
            }
            Assert.True(found, "В фиксированной пещере нет доступной медной руды");

            server.SetGameMode(client.PlayerId, GameMode.Survival);
            TestServers.Teleport(server, client, feet);
            var inventory = server.PlayerInventory(client.PlayerId);
            var pickaxe = content.Items.Get("base:stone_pickaxe");
            inventory.Set(0, new ItemStack(pickaxe.Id, 1));
            var eye = feet + new Vector3d(0, PlayerPhysics.EyeHeight, 0);
            var targetCenter = new Vector3d(mined.X + 0.5, mined.Y + 0.5, mined.Z + 0.5);
            client.Send(new UseItem(ItemAction.Primary, eye, (targetCenter - eye).ToVector3()));
            TestServers.Tick(server, Mining.BreakTicks(content.Blocks.Get("base:copper_ore").Mining, pickaxe.Tool) + 1);
            Assert.True(chunks.GetBlock(mined).IsAir);
            Assert.True(TestServers.OnGround(server, content.Items.Get("base:copper_ore").Id) > 0
                || Enumerable.Range(0, Inventory.Size).Any(slot => inventory[slot].Item == content.Items.Get("base:copper_ore").Id));

            inventory.Set(0, new ItemStack(content.Items.Get("base:torch").Id, 1));
            client.Send(new UseItem(ItemAction.Secondary, eye, -Vector3.UnitY));
            server.Tick();
            Assert.Equal(torch, chunks.GetBlock(placed));
            Assert.True(server.World.Light.GetBlock(placed) > 0);
        }

        using var reopened = TestServers.Create(savePath: directory.SaveFile, seed: 999);
        var reopenedClient = TestServers.JoinAndLoad(reopened);
        Assert.Equal(43, reopened.World.Seed);
        Assert.Equal(WorldGeneration.Biomes, reopened.World.GenerationVersion);
        TestServers.Teleport(reopened, reopenedClient, new Vector3d(placed.X + 0.5, placed.Y, placed.Z + 0.5));
        TestServers.TickUntil(reopened, () => reopened.World.Chunks.Contains(placed.Chunk), "пещера вернётся из сохранения");
        Assert.True(reopened.World.Chunks.GetBlock(mined).IsAir);
        Assert.Equal(torch, reopened.World.Chunks.GetBlock(placed));
    }
}
