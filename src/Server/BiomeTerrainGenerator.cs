using Shared.Blocks;
using Shared.Voxels;

namespace Server;

/// <summary>Поверхность версии 2. Все решения зависят только от сида и мировых координат.</summary>
internal sealed class BiomeTerrainGenerator : IWorldGenerator
{
    internal enum Biome { Meadow, Forest, Desert, Mountains }

    private const int TreeCell = 8;
    private const int TreeReach = 2;
    private const int MinHeight = -32;
    private const int MaxHeight = 176;
    private const int EntranceCell = 96;
    private const int EntranceReach = 8;
    private readonly BaseBlocks _blocks;
    private readonly int _seed;
    private readonly FastNoiseLite _temperature;
    private readonly FastNoiseLite _moisture;
    private readonly FastNoiseLite _highlands;
    private readonly FastNoiseLite _rolling;
    private readonly FastNoiseLite _dunes;
    private readonly FastNoiseLite _ridges;
    private readonly FastNoiseLite _caveA;
    private readonly FastNoiseLite _caveB;
    private readonly FastNoiseLite _rooms;

    public BiomeTerrainGenerator(BaseBlocks blocks, int seed)
    {
        _blocks = blocks;
        _seed = seed;
        _temperature = Noise(seed, 11, 1f / 700, 2);
        _moisture = Noise(seed, 12, 1f / 650, 2);
        _highlands = Noise(seed, 13, 1f / 850, 3);
        _rolling = Noise(seed, 14, 1f / 130, 3);
        _dunes = Noise(seed, 15, 1f / 65, 2);
        _ridges = Noise(seed, 16, 1f / 240, 4);
        _ridges.SetFractalType(FastNoiseLite.FractalType.Ridged);
        _caveA = Noise(seed, 17, 1f / 34, 2);
        _caveB = Noise(seed, 18, 1f / 39, 2);
        _rooms = Noise(seed, 19, 1f / 58, 2);
    }

    private static FastNoiseLite Noise(int seed, int salt, float frequency, int octaves)
    {
        var noise = new FastNoiseLite(unchecked(seed * 31 + salt * 1_000_003));
        noise.SetNoiseType(FastNoiseLite.NoiseType.OpenSimplex2);
        noise.SetFrequency(frequency);
        noise.SetFractalType(FastNoiseLite.FractalType.FBm);
        noise.SetFractalOctaves(octaves);
        return noise;
    }

    /// <summary>Веса смешиваются до округления высоты; граница биома не создаёт вертикальную стену.</summary>
    internal (Biome Biome, double Forest, double Desert, double Mountains) Climate(int x, int z)
    {
        var mountains = Smooth(0.18, 0.48, _highlands.GetNoise(x, z));
        var desert = (1 - mountains) * Smooth(-0.05, 0.3, _temperature.GetNoise(x, z))
            * (1 - Smooth(-0.3, 0.1, _moisture.GetNoise(x, z)));
        var forest = (1 - mountains) * (1 - desert) * Smooth(-0.05, 0.3, _moisture.GetNoise(x, z));
        var biome = mountains >= 0.5 ? Biome.Mountains
            : desert >= 0.5 ? Biome.Desert
            : forest >= 0.5 ? Biome.Forest : Biome.Meadow;
        return (biome, forest, desert, mountains);
    }

    public int SurfaceHeight(int x, int z)
    {
        var (_, _, desert, mountains) = Climate(x, z);
        var rolling = _rolling.GetNoise(x, z);
        var plain = 8 + 9 * rolling;
        var dune = 9 + 5 * _dunes.GetNoise(x, z) + 2 * rolling;
        var ridge = (_ridges.GetNoise(x, z) + 1) / 2;
        var peak = 28 + 120 * Math.Pow(ridge, 1.7) + 10 * rolling;
        return Math.Clamp((int)Math.Floor(Lerp(Lerp(plain, dune, desert), peak, mountains)), MinHeight, MaxHeight);
    }

    private (BlockId Top, BlockId Under) SurfaceBlocks(int x, int z, int height)
    {
        var climate = Climate(x, z);
        if (climate.Biome == Biome.Desert || height <= 2)
            return (_blocks.Sand, _blocks.Sand);
        if (climate.Biome == Biome.Mountains && height >= 45)
            return (_blocks.Stone, _blocks.Stone);
        return (_blocks.Grass, _blocks.Dirt);
    }

    public Chunk Generate(ChunkPos position)
    {
        var origin = position.Origin;
        if (origin.Y >= MaxHeight + 12)
            return new Chunk(position);
        var chunk = new Chunk(position);
        for (var lx = 0; lx < ChunkMath.Size; lx++)
        for (var lz = 0; lz < ChunkMath.Size; lz++)
        {
            var x = origin.X + lx;
            var z = origin.Z + lz;
            var height = SurfaceHeight(x, z);
            var (top, under) = SurfaceBlocks(x, z, height);
            var entrance = EntranceNear(x, z, EntranceReach);
            for (var ly = 0; ly < Math.Min(ChunkMath.Size, height - origin.Y); ly++)
            {
                var y = origin.Y + ly;
                if (IsCarved(x, y, z, height, entrance))
                    continue;
                var depth = height - 1 - y;
                chunk.Set(new LocalPos(lx, ly, lz), depth == 0 ? top : depth <= 3 ? under : _blocks.Stone);
            }
        }
        PlaceOre(chunk);
        PlaceTrees(chunk);
        return chunk;
    }

    private readonly record struct Tree(int X, int Z, int Base, int Height);
    internal readonly record struct Entrance(int X, int Z, int Floor, int Direction);

    /// <summary>Редкий вход находится внутри своей ячейки; соседние ячейки не могут задеть его радиус.</summary>
    private Entrance? EntranceNear(int x, int z, int reach)
    {
        var cx = FloorDiv(x, EntranceCell);
        var cz = FloorDiv(z, EntranceCell);
        var hash = Hash(cx, 0, cz, 10);
        if ((hash & 3) != 0)
            return null;
        var ex = cx * EntranceCell + 12 + (int)((hash >> 8) % 72);
        var ez = cz * EntranceCell + 12 + (int)((hash >> 24) % 72);
        var dx = x - ex;
        var dz = z - ez;
        var direction = ez - cz * EntranceCell <= EntranceCell / 2 ? 1 : -1;
        var along = direction * dz;
        if (dx * dx + dz * dz > reach * reach && !(Math.Abs(dx) <= reach && along is >= 0 and <= 32))
            return null;
        if (Climate(ex, ez).Biome is Biome.Desert or Biome.Mountains)
            return null;
        return new Entrance(ex, ez, SurfaceHeight(ex, ez) - 16, direction);
    }

    internal Entrance? EntranceInCell(int cellX, int cellZ)
    {
        var hash = Hash(cellX, 0, cellZ, 10);
        if ((hash & 3) != 0)
            return null;
        var ex = cellX * EntranceCell + 12 + (int)((hash >> 8) % 72);
        var ez = cellZ * EntranceCell + 12 + (int)((hash >> 24) % 72);
        if (Climate(ex, ez).Biome is Biome.Desert or Biome.Mountains)
            return null;
        var direction = ez - cellZ * EntranceCell <= EntranceCell / 2 ? 1 : -1;
        return new Entrance(ex, ez, SurfaceHeight(ex, ez) - 16, direction);
    }

    private bool IsCarved(int x, int y, int z, int height, Entrance? entrance)
    {
        if (entrance is { } e)
        {
            var dx = x - e.X;
            var dz = z - e.Z;
            var horizontal = dx * dx + dz * dz;
            var dy = y - (e.Floor + 4);
            if (horizontal + dy * dy <= 36)
                return true;
            var along = e.Direction * dz;
            if (Math.Abs(dx) <= 2 && along is >= 0 and <= 32)
            {
                var floor = height - (32 - along) / 2;
                return y >= floor && y < Math.Min(height, floor + 3);
            }
        }
        if (y >= height - 6 || y < -128)
            return false;
        var a = _caveA.GetNoise(x, y, z);
        if (Math.Abs(a) >= 0.10f)
            return false;
        var b = _caveB.GetNoise(x, y, z);
        return Math.Abs(b) < 0.10f || _rooms.GetNoise(x, y, z) > 0.42f;
    }

    private Tree? TreeAt(int cellX, int cellZ)
    {
        var hash = Hash(cellX, 0, cellZ, 1);
        var x = cellX * TreeCell + 1 + (int)((hash >> 16) % (TreeCell - 2));
        var z = cellZ * TreeCell + 1 + (int)((hash >> 24) % (TreeCell - 2));
        var climate = Climate(x, z);
        var chance = 0.025 + 0.85 * climate.Forest * (1 - climate.Desert) * (1 - climate.Mountains);
        if ((hash & 0xffff) / 65536.0 >= chance)
            return null;
        var height = SurfaceHeight(x, z);
        if (SurfaceBlocks(x, z, height).Top != _blocks.Grass)
            return null;
        if (EntranceNear(x, z, EntranceReach) != null)
            return null;
        return new Tree(x, z, height, 4 + (int)((hash >> 32) % 3));
    }

    private IEnumerable<Tree> TreesNear(int minX, int minZ, int maxX, int maxZ)
    {
        for (var cx = FloorDiv(minX, TreeCell); cx <= FloorDiv(maxX, TreeCell); cx++)
        for (var cz = FloorDiv(minZ, TreeCell); cz <= FloorDiv(maxZ, TreeCell); cz++)
            if (TreeAt(cx, cz) is { } tree)
                yield return tree;
    }

    private BlockId TreeBlock(Tree tree, int x, int y, int z)
    {
        var dx = Math.Abs(x - tree.X);
        var dz = Math.Abs(z - tree.Z);
        if (dx == 0 && dz == 0 && y >= tree.Base && y < tree.Base + tree.Height)
            return _blocks.Log;
        var layer = y - (tree.Base + tree.Height);
        return layer switch
        {
            -2 or -1 when dx <= 2 && dz <= 2 && (dx != 2 || dz != 2) => _blocks.Leaves,
            0 when dx <= 1 && dz <= 1 => _blocks.Leaves,
            1 when dx + dz <= 1 => _blocks.Leaves,
            _ => default,
        };
    }

    private void PlaceTrees(Chunk chunk)
    {
        var o = chunk.Position.Origin;
        var trees = TreesNear(o.X - TreeReach, o.Z - TreeReach,
            o.X + ChunkMath.Size - 1 + TreeReach, o.Z + ChunkMath.Size - 1 + TreeReach)
            .Where(t => t.Base < o.Y + ChunkMath.Size && t.Base + t.Height + 1 >= o.Y).ToArray();
        foreach (var trunks in (ReadOnlySpan<bool>)[false, true])
        foreach (var tree in trees)
        for (var x = Math.Max(o.X, tree.X - TreeReach); x <= Math.Min(o.X + ChunkMath.Size - 1, tree.X + TreeReach); x++)
        for (var z = Math.Max(o.Z, tree.Z - TreeReach); z <= Math.Min(o.Z + ChunkMath.Size - 1, tree.Z + TreeReach); z++)
        for (var y = Math.Max(o.Y, tree.Base); y <= Math.Min(o.Y + ChunkMath.Size - 1, tree.Base + tree.Height + 1); y++)
        {
            var block = TreeBlock(tree, x, y, z);
            if (block.IsAir || (block == _blocks.Log) != trunks || y < SurfaceHeight(x, z))
                continue;
            var p = new LocalPos(x - o.X, y - o.Y, z - o.Z);
            if (trunks || chunk.Get(p).IsAir)
                chunk.Set(p, block);
        }
    }

    public (int X, int Z) SpawnColumnNear(int x, int z)
    {
        for (var radius = 0; radius <= 16; radius++)
        for (var dx = -radius; dx <= radius; dx++)
        for (var dz = -radius; dz <= radius; dz++)
        {
            if (Math.Max(Math.Abs(dx), Math.Abs(dz)) != radius)
                continue;
            var px = x + dx;
            var pz = z + dz;
            var height = SurfaceHeight(px, pz);
            if (EntranceNear(px, pz, EntranceReach) != null)
                continue;
            if (TreesNear(px - TreeReach, pz - TreeReach, px + TreeReach, pz + TreeReach)
                .All(tree => TreeBlock(tree, px, height, pz).IsAir && TreeBlock(tree, px, height + 1, pz).IsAir))
                return (px, pz);
        }
        return (x, z);
    }

    public int[] NaturalTops(int chunkX, int chunkZ)
    {
        var ox = chunkX << ChunkMath.Bits;
        var oz = chunkZ << ChunkMath.Bits;
        var tops = new int[ChunkMath.Size * ChunkMath.Size];
        for (var z = 0; z < ChunkMath.Size; z++)
        for (var x = 0; x < ChunkMath.Size; x++)
        {
            var wx = ox + x;
            var wz = oz + z;
            var height = SurfaceHeight(wx, wz);
            var entrance = EntranceNear(wx, wz, EntranceReach);
            var top = height;
            while (IsCarved(wx, top - 1, wz, height, entrance))
                top--;
            tops[x + z * ChunkMath.Size] = top;
        }
        foreach (var tree in TreesNear(ox - TreeReach, oz - TreeReach,
            ox + ChunkMath.Size - 1 + TreeReach, oz + ChunkMath.Size - 1 + TreeReach))
        for (var x = Math.Max(ox, tree.X - TreeReach); x <= Math.Min(ox + ChunkMath.Size - 1, tree.X + TreeReach); x++)
        for (var z = Math.Max(oz, tree.Z - TreeReach); z <= Math.Min(oz + ChunkMath.Size - 1, tree.Z + TreeReach); z++)
        {
            ref var top = ref tops[x - ox + (z - oz) * ChunkMath.Size];
            for (var y = tree.Base + tree.Height + 1; y >= Math.Max(tree.Base, top); y--)
                if (!TreeBlock(tree, x, y, z).IsAir)
                {
                    top = y + 1;
                    break;
                }
        }
        return tops;
    }

    private void PlaceOre(Chunk chunk)
    {
        var p = chunk.Position;
        var state = Hash(p.X, p.Y, p.Z, 3);
        for (var vein = 0; vein < 10; vein++)
        {
            var x = Next(ChunkMath.Size);
            var y = Next(ChunkMath.Size);
            var z = Next(ChunkMath.Size);
            var size = 4 + Next(7);
            for (var i = 0; i < size; i++)
            {
                var local = new LocalPos(x, y, z);
                if (chunk.Get(local) == _blocks.Stone)
                    chunk.Set(local, _blocks.CopperOre);
                switch (Next(6))
                {
                    case 0: x = Math.Min(x + 1, ChunkMath.Size - 1); break;
                    case 1: x = Math.Max(x - 1, 0); break;
                    case 2: y = Math.Min(y + 1, ChunkMath.Size - 1); break;
                    case 3: y = Math.Max(y - 1, 0); break;
                    case 4: z = Math.Min(z + 1, ChunkMath.Size - 1); break;
                    default: z = Math.Max(z - 1, 0); break;
                }
            }
        }
        int Next(int bound)
        {
            state = Mix(state);
            return (int)(state % (ulong)bound);
        }
    }

    private ulong Hash(int x, int y, int z, int salt) =>
        Mix(Mix(Mix(Mix((ulong)(uint)_seed ^ ((ulong)(uint)salt << 32)) ^ (uint)x) ^ (uint)y) ^ (uint)z);

    private static ulong Mix(ulong v)
    {
        v += 0x9E3779B97F4A7C15;
        v = (v ^ (v >> 30)) * 0xBF58476D1CE4E5B9;
        v = (v ^ (v >> 27)) * 0x94D049BB133111EB;
        return v ^ (v >> 31);
    }

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;
    private static int FloorDiv(int a, int b) => a >= 0 ? a / b : -((-a + b - 1) / b);
    private static double Smooth(double a, double b, double x)
    {
        var t = Math.Clamp((x - a) / (b - a), 0, 1);
        return t * t * (3 - 2 * t);
    }
}
