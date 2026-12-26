#nullable enable
using System;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using Vintagestory.ServerMods;

namespace AlgernonsTerrainSampler.Supported.Watersheds;

/// <summary>
/// Watersheds' methods for one column, as calls made ready once: through reflection every column made its coordinate, its
/// arguments, its answer and each of the answer's values anew, for the garbage collector to clear up.
/// </summary>
internal static class WatershedsCalls
{
    /// <summary>The method's height at a place. Whatever else it asks for (its streams' influences) is nothing.</summary>
    public static Func<int, int, int> Height(object genTerra, MethodInfo method) => At<int>(genTerra, method, height => height);

    /// <summary>The method's height, climate and densities at a place; null when what it answers has not got them all.</summary>
    public static Func<int, int, TerrainColumnSample>? Column(object genTerra, MethodInfo method)
    {
        string[] names =
        [
            nameof(TerrainColumnSample.Height), nameof(TerrainColumnSample.ClimateColor), nameof(TerrainColumnSample.Rainfall),
            nameof(TerrainColumnSample.Temperature), nameof(TerrainColumnSample.ForestDensity), nameof(TerrainColumnSample.ShrubDensity),
        ];
        (PropertyInfo Ours, PropertyInfo? Theirs)[] values =
            [.. names.Select(name => (typeof(TerrainColumnSample).GetProperty(name)!, method.ReturnType.GetProperty(name, BindingFlags.Public | BindingFlags.Instance)))];
        if (values.Any(value => value.Theirs?.PropertyType != value.Ours.PropertyType))
            return null;

        return At<TerrainColumnSample>(genTerra, method, answer =>
        {
            ParameterExpression theirs = Expression.Variable(method.ReturnType);
            Expression ours = Expression.MemberInit(
                Expression.New(typeof(TerrainColumnSample)),
                values.Select(value => Expression.Bind(value.Ours, Expression.Property(theirs, value.Theirs!))));
            if (!method.ReturnType.IsValueType)
            {
                Expression none = Expression.MemberInit(
                    Expression.New(typeof(TerrainColumnSample)),
                    Expression.Bind(values[0].Ours, Expression.Field(null, typeof(TerraGenConfig), nameof(TerraGenConfig.seaLevel))));
                ours = Expression.Condition(Expression.ReferenceEqual(theirs, Expression.Constant(null)), none, ours);
            }

            return Expression.Block([theirs], Expression.Assign(theirs, answer), ours);
        });
    }

    private static Func<int, int, T> At<T>(object genTerra, MethodInfo method, Func<Expression, Expression> read)
    {
        ParameterInfo[] parameters = method.GetParameters();
        Type coordinate = parameters[0].ParameterType;
        ConstructorInfo place = coordinate.GetConstructor([typeof(int), typeof(int)]) ?? throw new MissingMethodException(coordinate.FullName, ".ctor");
        ParameterExpression x = Expression.Parameter(typeof(int));
        ParameterExpression z = Expression.Parameter(typeof(int));
        Expression[] arguments = [Expression.New(place, x, z), .. parameters.Skip(1).Select(parameter => Expression.Default(parameter.ParameterType))];
        return Expression.Lambda<Func<int, int, T>>(read(Expression.Call(Expression.Constant(genTerra), method, arguments)), x, z).Compile();
    }
}
