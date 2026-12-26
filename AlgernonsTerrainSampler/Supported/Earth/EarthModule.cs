#nullable enable
using System;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Threading;
using AlgernonsTerrainSampler.Modules;
using Vintagestory.API.Server;
using ModSystem = Vintagestory.API.Common.ModSystem;

namespace AlgernonsTerrainSampler.Supported.Earth;

internal sealed class EarthModule : TerrainModule
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    public override string Name => "Earth";

    public override WorldTerrain? Open(ModuleWorld world)
    {
        if (world.FindSystem("EarthMap.EarthMapSystem") is not { } core)
            return null;

        // It only builds worlds made as its own, though it stands in GenTerra's place in every world.
        object? settings = Value(core, "Params");
        if (settings == null || Value(settings, "Enabled") is not true)
            return new Idle("earth " + core.Mod.Info.Version, core.GetType().Assembly);

        EarthTerrain terrain = new(world.Api, core, ModuleWorld.Need(core.GetType().GetProperty("Model", Any)?.GetValue(core), "Model"));
        _ = terrain.Height(world.MapSizeX / 2, world.MapSizeZ / 2);
        return terrain;

        static object? Value(object of, string name) => of.GetType().GetProperty(name, Any)?.GetValue(of) ?? of.GetType().GetField(name, Any)?.GetValue(of);
    }

    /// <summary>The mod in a world that is not one of its own, which it leaves to the game.</summary>
    private sealed class Idle(string fingerprint, Assembly mod) : WorldTerrain, ILeavesTheLand
    {
        public Assembly Mod => mod;

        public override string Fingerprint => fingerprint;

        public override bool KnowsTheLand => true;
    }
}

/// <summary>
/// The land of the Earth mod, which builds a world from maps of the real one in vanilla <c>GenTerra</c>'s place. The
/// sampler asks the mod's own model for a column's height; world generation asks it on several threads at once.
/// </summary>
/// <remarks>
/// Rivers and lakes are settled with the columns round them a chunk at a time, so a column with water near it is asked
/// for with its chunk. The mod can fetch finer heights for the land it generates. The sampler never has it fetch
/// any: until they are there it gets the coarser ones the mod has itself.
/// </remarks>
internal sealed class EarthTerrain : WorldTerrain, IBuildsLand
{
    private const int Size = Mapping.CHUNK_SIZE;
    private const int ByWater = int.MinValue;
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    private readonly int highest;
    private readonly Func<int, int, int> single;
    private readonly Action<int, int, int[]> chunk;
    private readonly ThreadLocal<(int X, int Z, int[] Tops)> last = new(() => (int.MinValue, 0, new int[Size * Size]));

    public EarthTerrain(ICoreServerAPI api, ModSystem core, object model)
    {
        Assembly mod = core.GetType().Assembly;
        this.highest = api.WorldManager.MapSizeY - 2;

        Type store = Need(mod.GetType("EarthMap.Core.ColumnStore"), "ColumnStore");
        MethodInfo near = Need(store.GetMethod("Near", Any, [model.GetType(), typeof(double), typeof(double)]), "ColumnStore.Near");
        ConstantExpression land = Expression.Constant(model, model.GetType());
        ParameterExpression x = Expression.Parameter(typeof(int)), z = Expression.Parameter(typeof(int));
        ParameterExpression column = Expression.Variable(near.ReturnType);
        Expression water = Expression.Field(column, "Water");
        Expression inland = Expression.OrElse(Is(water, 2), Is(water, 3));
        Expression byWater = Expression.OrElse(Expression.OrElse(Expression.Field(column, "River"), Expression.Field(column, "NearRiver")), inland);
        this.single = Expression.Lambda<Func<int, int, int>>(
            Expression.Block(
                [column],
                Expression.Assign(column, Expression.Call(near, land, Expression.Convert(x, typeof(double)), Expression.Convert(z, typeof(double)))),
                Expression.Condition(byWater, Expression.Constant(ByWater), Expression.Field(column, "Top"))),
            x, z).Compile();

        Type settler = Need(mod.GetType("EarthMap.ChunkSettler"), "ChunkSettler");
        object own = Activator.CreateInstance(settler, Any, null, [model], null)!;
        MethodInfo settle = Need(settler.GetMethod("Settle", Any), "ChunkSettler.Settle");
        MethodInfo scratch = Need(settler.GetMethod("NewScratch", Any), "ChunkSettler.NewScratch");
        MethodInfo index = Need(settler.GetMethod("Own", Any), "ChunkSettler.Own");
        ConstantExpression settling = Expression.Constant(own, settler);
        ParameterExpression columns = Expression.Variable(scratch.ReturnType), i = Expression.Variable(typeof(int));
        ParameterExpression tops = Expression.Parameter(typeof(int[]));
        LabelTarget done = Expression.Label();
        this.chunk = Expression.Lambda<Action<int, int, int[]>>(
            Expression.Block(
                [columns, i],
                Expression.Assign(columns, Expression.Call(settling, scratch)),
                Expression.Call(settling, settle, x, z, columns),
                Expression.Loop(
                    Expression.Block(
                        Expression.IfThen(Expression.GreaterThanOrEqual(i, Expression.Constant(Size * Size)), Expression.Break(done)),
                        Expression.Assign(
                            Expression.ArrayAccess(tops, i),
                            Expression.Field(
                                Expression.ArrayAccess(columns, Expression.Call(settling, index, Expression.Modulo(i, Expression.Constant(Size)), Expression.Divide(i, Expression.Constant(Size)))),
                                "Top")),
                        Expression.PreIncrementAssign(i)),
                    done)),
            x, z, tops).Compile();

        this.Fingerprint = $"{mod.GetName().Name}{core.Mod.Info.Version} {FinerSquares(api, mod)}";

        static Expression Is(Expression value, byte kind) => Expression.Equal(value, Expression.Constant(kind));
    }

    /// <summary>The mod and how many squares of finer heights it has, for the tile cache's identity.</summary>
    public override string Fingerprint { get; }

    /// <summary>Its heights are the ones the world ends up with.</summary>
    public bool GameRaisesSeaFloor => false;

    /// <summary>The height of the ground at a column.</summary>
    public int Height(int worldX, int worldZ)
    {
        int top = this.single(worldX, worldZ);
        if (top == ByWater)
        {
            (int chunkX, int chunkZ) = (worldX / Size, worldZ / Size);
            (int X, int Z, int[] Tops) at = this.last.Value;
            if (at.X != chunkX || at.Z != chunkZ)
            {
                // Named only once it is whole: a failure half way must not leave a chunk that looks done.
                this.last.Value = (int.MinValue, 0, at.Tops);
                this.chunk(chunkX, chunkZ, at.Tops);
                this.last.Value = at = (chunkX, chunkZ, at.Tops);
            }

            top = at.Tops[(worldZ % Size * Size) + (worldX % Size)];
        }

        return Math.Clamp(top, 1, this.highest);
    }

    public override void Dispose()
    {
        this.last.Dispose();
        base.Dispose();
    }

    // Tiles made before a square of finer heights came would stay coarse, so they are not used again after a restart with more.
    private static string FinerSquares(ICoreServerAPI api, Assembly mod)
    {
        ModSystem? elevation = api.ModLoader.Systems.FirstOrDefault(system => system.GetType().Assembly == mod && system.GetType().Name == "EarthElevationSystem");
        if (elevation?.GetType().GetProperty("WorldUses", Any)?.GetValue(elevation) is not true)
            return "built in";
        return elevation.GetType().GetMethod("Census", Any)?.Invoke(elevation, null) is System.Runtime.CompilerServices.ITuple { Length: > 1 } squares ? $"{squares[1]}" : "";
    }

    private static T Need<T>(T? value, string name)
        where T : class
        => ModuleWorld.Need(value, name);
}
