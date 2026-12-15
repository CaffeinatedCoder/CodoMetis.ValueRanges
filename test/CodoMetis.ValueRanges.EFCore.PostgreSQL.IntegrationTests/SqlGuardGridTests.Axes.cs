using System.Linq.Expressions;
using CodoMetis.ValueRanges.Core;
using Microsoft.EntityFrameworkCore;
using Measure64 = CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.FiniteFloatOperandParityTests.Measure<double>;
using Measure32 = CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.FiniteFloatOperandParityTests.Measure<float>;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

// The axes of the grid: the questions (each names the step of the SQL processor it depends on), the value sources and
// what memory and PostgreSQL's order answer for each.
public sealed partial class SqlGuardGridTests
{
    /// <summary>What a cell's reference is, by the guard the question asks.</summary>
    internal enum Rule
    {
        /// <summary>
        /// A float range or set operand: a stored value answers in PostgreSQL's order, anything else as memory does,
        /// which throws for a <c>NaN</c> or an infinity.
        /// </summary>
        Operand,

        /// <summary>
        /// A comparison with a float length: a <c>NaN</c> the application hands it is refused, and every other value
        /// answers in PostgreSQL's order, a stored one and one computed from it included.
        /// </summary>
        Length,

        /// <summary>A comparison of a set's element: memory and PostgreSQL agree for the comparison asked.</summary>
        Element,

        /// <summary>A string set compared with a value: exactly, as memory does, or refused for the value's collation.</summary>
        Collation
    }

    /// <summary>Where a value comes from, as the guards and the documentation tell them apart.</summary>
    internal enum Kind
    {
        /// <summary>What a mapped table stores, however it is reached: answers in PostgreSQL's order (#232, #853).</summary>
        Stored,

        /// <summary>A value the query computes, a list it builds or a subquery: tested where it is used.</summary>
        Computed,

        /// <summary>A value the application hands over: refused when it is bound, or tested in SQL behind a conversion.</summary>
        Bound
    }

    /// <summary>A filter question: <c>(r, v) =&gt; bool</c> over the table's row and a value of <see cref="ValueType"/>.</summary>
    /// <remarks><c>Step</c>: The step of the processor the question depends on, as its source calls it.</remarks>
    /// <remarks><c>Postgres</c>: The answer in PostgreSQL's order for a value; <c>null</c> is SQL NULL.</remarks>
    internal sealed record Question(string Step, string Name, Type ValueType, Rule Rule, LambdaExpression Linq, Func<GridRow, object?, bool> Postgres)
    {
        public Delegate Memory { get; } = Linq.Compile();
    }

    private static Question Ask<T>(string step, string name, Rule rule, Expression<Func<GridRow, T, bool>> linq, Func<GridRow, T, bool> postgres)
        => new(step, name, typeof(T), rule, linq, (row, v) => v is T value && postgres(row, value));

    internal static IReadOnlyList<Question> Questions { get; } = AllQuestions();

    private static List<Question> AllQuestions()
    {
        // Locals, so the query reads them as parameters: EF Core writes a static readonly array inline.
        Float64Range[] NoRanges = [];
        Float64Range[] SomeRanges = [Float64Range.CreateFinite(3, 6, true, true)];
        return
    [
        Ask<double>("FiniteFloatSql.Columns", "Score.Contains(v)", Rule.Operand, (r, v) => r.Score.Contains(v), (r, v) => PgContains(r.Score, v)),
        Ask<double>("FiniteFloatSql.Columns", "Bands.Contains(v)", Rule.Operand, (r, v) => r.Bands.Contains(v), (r, v) => r.Bands.Any(b => PgContains(b, v))),
        Ask<double>("FiniteFloatSql.Columns", "Weights.Contains(v)", Rule.Operand, (r, v) => r.Weights.Contains(v), (r, v) => r.Weights.Values.Any(w => PgCompare(w, v) == 0)),
        Ask<double>("FiniteFloatSql.Columns", "@ranges.Any(x => x.Contains(v))", Rule.Operand, (r, v) => SomeRanges.Any(x => x.Contains(v)), (_, v) => PgContains(SomeRanges[0], v)),
        Ask<double>("ValueSetSqlGuard.Check", "Weights.Add(v).Count == 3", Rule.Operand, (r, v) => r.Weights.Add(v).Count == 3,
                    (r, v) => r.Weights.Values.Append(v).DistinctBy(w => double.IsNaN(w) ? double.NaN : w).Count() == 3),
        // Not == : EF Core compensates a NULL operand to false (v IS NOT NULL AND …), and false == false is true, so a NULL
        // arm would answer where memory throws on v.Value. || keeps the operand first, so every row asks it.
        Ask<double>("MultirangeCount.Expand", "Bands.Contains(v) or Bands.Count == 2", Rule.Operand, (r, v) => r.Bands.Contains(v) || r.Bands.Count == 2,
                    (r, v) => r.Bands.Any(b => PgContains(b, v)) || r.Bands.Count == 2),
        Ask<double>("EmptyCollectionRewriter.Rewrite", "@none.Any(x => x.Contains(v))", Rule.Operand, (r, v) => NoRanges.Any(x => x.Contains(v)), (_, _) => false),
        Ask<double>("FloatLengthWidening.Retype", "Score.Length < v", Rule.Length, (r, v) => r.Score.Length < v,
                    (r, v) => r.Score is Float64Range.Finite f && PgCompare(f.End - f.Start, v) < 0),
        Ask<double>("SetElementSubquery.Expand", "Weights.Values.Any(w => w > v)", Rule.Element, (r, v) => r.Weights.Values.Any(w => w > v),
                    (r, v) => r.Weights.Values.Any(w => PgCompare(w, v) > 0)),
        Ask<float>("FiniteFloatSql.Columns", "Ratio.Contains(v)", Rule.Operand, (r, v) => r.Ratio.Contains(v), (r, v) => PgContains(r.Ratio, v)),
        Ask<float>("FiniteFloatSql.Columns", "Spans.Contains(v)", Rule.Operand, (r, v) => r.Spans.Contains(v), (r, v) => r.Spans.Any(b => PgContains(b, v))),
        Ask<float>("FiniteFloatSql.Columns", "Lights.Contains(v)", Rule.Operand, (r, v) => r.Lights.Contains(v), (r, v) => r.Lights.Values.Any(w => PgCompare(w, v) == 0)),
        Ask<float>("FloatLengthWidening.Retype", "Ratio.Length < v", Rule.Length, (r, v) => r.Ratio.Length < v,
                   (r, v) => r.Ratio is Float32Range.Finite f && PgCompare(f.End - f.Start, v) < 0),
        Ask<Measure64>("FiniteFloatSql.Columns", "Wrapped.Contains(v)", Rule.Operand, (r, v) => r.Wrapped.Contains(v),
                       (r, v) => r.Wrapped.Values.Any(w => PgCompare(w.Value, v.Value) == 0)),
        Ask<Measure32>("FiniteFloatSql.Columns", "WrappedLights.Contains(v)", Rule.Operand, (r, v) => r.WrappedLights.Contains(v),
                       (r, v) => r.WrappedLights.Values.Any(w => PgCompare(w.Value, v.Value) == 0)),
        Ask<string>("ValueSetSqlGuard.Check", "Tags.Contains(v)", Rule.Collation, (r, v) => r.Tags.Contains(v),
                    (r, v) => r.Tags.Values.Any(t => string.Equals(t, v, StringComparison.OrdinalIgnoreCase))),
        Ask<string>("ValueSetSqlGuard.Check", "Tags.Add(v).Count == 1", Rule.Collation, (r, v) => r.Tags.Add(v).Count == 1,
                    (r, v) => r.Tags.Values.Append(v).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1)
    ];
    }

    /// <summary>PostgreSQL's order of <c>float8</c>: <c>NaN</c> equals itself and sorts above every number (#232).</summary>
    internal static int PgCompare(double left, double right)
        => double.IsNaN(left) ? (double.IsNaN(right) ? 0 : 1) : double.IsNaN(right) ? -1 : left.CompareTo(right);

    /// <summary>Whether <paramref name="range"/> holds <paramref name="value"/> in PostgreSQL's order, its bounds read through the shape interfaces.</summary>
    internal static bool PgContains<T>(IRange<T> range, double value) where T : struct, IComparable<T>, IEquatable<T>, IConvertible
    {
        bool After(T start, bool inclusive) => PgCompare(Convert.ToDouble(start), value) is var c && (inclusive ? c <= 0 : c < 0);
        bool Before(T end, bool inclusive) => PgCompare(value, Convert.ToDouble(end)) is var c && (inclusive ? c <= 0 : c < 0);
        return range switch
        {
            IFiniteRange<T> f         => After(f.Start, f.StartInclusive) && Before(f.End, f.EndInclusive),
            IUnboundedStartRange<T> s => Before(s.End, s.EndInclusive),
            IUnboundedEndRange<T> e   => After(e.Start, e.StartInclusive),
            IInfinityRange<T>         => true,
            _                         => false
        };
    }

    /// <summary>
    /// A value source: an expression that asks the question of the value the source gives a row. Its templates
    /// use the markers of <see cref="M"/>; <see cref="Inliner"/> puts the question, the mapping's column and the
    /// constant in their place.
    /// </summary>
    /// <remarks><c>Build</c>: The template for a value type, or null where the source has no form for it.</remarks>
    /// <remarks><c>Mapped</c>: Whether the source reads a column, so that it is asked once per mapping; one that does not is asked once.</remarks>
    /// <remarks><c>Values</c>: The values the source gives row <c>id</c> under a data set, as memory holds them; a null is SQL NULL.</remarks>
    /// <remarks><c>NotModeled</c>: Why a mapping has no cell for this source, or null.</remarks>
    internal sealed record Source(
        string Name,
        Kind Kind,
        bool Mapped,
        Func<Type, object?, LambdaExpression?> Build,
        Func<Data, int, Type, object?[]> Values,
        Func<Mapping, string?>? NotModeled = null)
    {
        /// <summary>Whether the application hands the value over, which the float length's check refuses wherever it enters (#734).</summary>
        public bool Handed => Kind == Kind.Bound || Name.Contains("other float type", StringComparison.Ordinal);
    }

    private static object? Typed(double x, Type type)
        => type == typeof(double) ? x
         : type == typeof(float) ? (float)x
         : type == typeof(Measure64) ? new Measure64(x)
         : type == typeof(Measure32) ? new Measure32((float)x)
         : null;

    /// <summary>The value of row <paramref name="id"/>'s value columns in <paramref name="type"/>.</summary>
    private static object? Stored(Data data, int id, Type type) => type == typeof(string) ? OwnerOf(id) : Typed(ValueOf(data, id), type);

    /// <summary>The value an application hands over: <c>1.5</c>, or <c>NaN</c> where the data set is about values that are not finite.</summary>
    private static object? Handed(Data data, Type type) => type == typeof(string) ? "A" : Typed(ParameterOf(data), type);

    private static object? Finite(Type type) => type == typeof(string) ? "zz" : Typed(20, type);

    private static string? OnlyTheElementType(Mapping mapping)
        => mapping.Path is nameof(GridValues.Own) or nameof(GridValues.Small) ? null : "an array column holds its element in its own store type; the grid's arrays are double precision[] and real[]";

    private static string? NoJson(Mapping mapping)
        => mapping.Json ? "the grid's JSON document is on the table and on the navigation's rows, not on a TPC type or a function's row; "
                        + "EF Core 11 throws NullReferenceException building an entity with a JSON property that a function returns "
                        + "(TheJsonReasonForAFunctionsRow_StillHolds fails when it no longer does)" : null;

    private static string? OnlyFloats(Mapping mapping)
        => mapping.Path is nameof(GridValues.Own) or nameof(GridValues.Small) || mapping.Type == typeof(string) ? null
         : "a one-column function returns one store type; the grid's return double precision, real and text";

    private static LambdaExpression? Generic(string template, Type type, object? argument = null)
    {
        var method = typeof(SqlGuardGridTests).GetMethod(template, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        if (method.IsGenericMethodDefinition)
        {
            var constraints = method.GetGenericArguments()[0].GenericParameterAttributes;
            if (constraints.HasFlag(System.Reflection.GenericParameterAttributes.NotNullableValueTypeConstraint) && !type.IsValueType) return null;
            method = method.MakeGenericMethod(type);
        }

        return (LambdaExpression?)method.Invoke(null, method.GetParameters().Length == 0 ? [] : [argument]);
    }

    internal static IReadOnlyList<Source> Sources { get; } =
    [
        new("a column", Kind.Stored, true, (t, _) => Generic(nameof(ColumnOf), t), (d, id, t) => [Stored(d, id, t)]),
        new("a computed value (CASE)", Kind.Computed, true, (t, _) => Generic(nameof(ComputedOf), t), (d, id, t) => [Stored(d, id, t)]),
        new("arithmetic with a constant (v + 0)", Kind.Computed, true,
            (t, _) => t == typeof(double) ? PlusZeroOf() : t == typeof(float) ? SmallPlusZeroOf() : null, (d, id, t) => [Stored(d, id, t)]),
        new("a parameter", Kind.Bound, false, (t, p) => Generic(nameof(HandedParameterOf), t, p), (d, _, t) => [Handed(d, t)]),
        new("a constant (EF.Constant)", Kind.Bound, false, (t, p) => Generic(nameof(ConstantOf), t, p), (d, _, t) => [Handed(d, t)]),
        new("a parameter of the other float type (EF.Parameter)", Kind.Computed, false,
            (t, p) => t == typeof(double) ? WidenedParameter((double)p!) : t == typeof(float) ? NarrowedParameter((float)p!) : null,
            (d, _, t) => [t == typeof(double) ? (double)(float)ParameterOf(d) : Handed(d, t)]),
        new("a constant of the other float type (EF.Constant)", Kind.Computed, false,
            (t, p) => t == typeof(double) ? WidenedConstant((double)p!) : t == typeof(float) ? NarrowedConstant((float)p!) : null,
            (d, _, t) => [t == typeof(double) ? (double)(float)ParameterOf(d) : Handed(d, t)]),
        new("a captured list", Kind.Bound, false, (t, p) => Generic(nameof(CapturedOf), t, p), (d, _, t) => [Handed(d, t), Finite(t)]),
        new("a list the query builds", Kind.Computed, true, (t, _) => Generic(nameof(BuiltListOf), t), (d, id, t) => [Stored(d, id, t)]),
        new("an element of an array column", Kind.Stored, true,
            (t, _) => t == typeof(double) ? ElementOf() : t == typeof(float) ? SmallElementOf() : null, (d, id, t) => [Stored(d, id, t)], OnlyTheElementType),
        new("an array column's elements (Any)", Kind.Stored, true,
            (t, _) => t == typeof(double) ? ArrayAnyOf() : t == typeof(float) ? SmallArrayAnyOf() : null, (d, id, t) => [Stored(d, id, t)], OnlyTheElementType),
        new("a slice of an array column (Skip)", Kind.Computed, true,
            (t, _) => t == typeof(double) ? SliceOf() : t == typeof(float) ? SmallSliceOf() : null, (d, id, t) => [Stored(d, id, t)], OnlyTheElementType),
        new("a scalar subquery", Kind.Computed, true, (t, _) => Generic(nameof(SubqueryOf), t), (d, id, t) => [Stored(d, id, t)]),
        new("a set operation with a NULL arm", Kind.Stored, true, (t, _) => t == typeof(string) ? NullArmOfText() : Generic(nameof(NullArmOf), t),
            (d, id, t) => [Stored(d, id, t), null]),
        new("a set operation with a finite constant arm", Kind.Stored, true, (t, _) => Generic(nameof(ConstantArmOf), t),
            (d, id, t) => [Stored(d, id, t), Finite(t)]),
        new("a set operation with a computed arm", Kind.Computed, true, (t, _) => Generic(nameof(ComputedArmOf), t),
            (d, id, t) => [Stored(d, id, t), Stored(d, id, t)]),
        new("a TPC type's own column", Kind.Stored, true, (t, _) => Generic(nameof(DogOf), t), (d, id, t) => [Stored(d, id, t)], NoJson),
        new("a one-column table-valued function", Kind.Stored, true,
            (t, _) => t == typeof(double) ? FunctionValueOf() : t == typeof(float) ? FunctionSmallOf() : t == typeof(string) ? FunctionNameOf() : null,
            (d, id, t) => [Stored(d, id, t)], m => OnlyFloats(m) ?? NoJson(m)),
        new("a several-column table-valued function", Kind.Stored, true,
            (t, _) => t == typeof(string) ? FunctionNameRowsOf() : Generic(nameof(FunctionRowsOf), t), (d, id, t) => [Stored(d, id, t)], NoJson),
        new("a table-valued function mapped to a table's entity", Kind.Stored, true,
            (t, _) => t == typeof(string) ? FunctionOwnedByOf() : Generic(nameof(FunctionEntityOf), t), (d, id, t) => [Stored(d, id, t)], NoJson),
        new("a navigation with a query filter", Kind.Stored, true, (t, _) => Generic(nameof(NavigationOf), t), (d, id, t) => [Stored(d, id, t)]),
        // PostgreSQL reads a property of a JSON collection through jsonb_to_recordset's column list, typed as the
        // property's column type, where a single JSON property is read with ->> as text (#971). The grid asks a string
        // of it; a float of a JSON collection is not one of the float guards' cells here.
        new(JsonCollectionSource, Kind.Stored, true, (t, _) => t == typeof(string) ? JsonCollectionOf() : null, (d, id, t) => [Stored(d, id, t)],
            m => m.Json ? null : "a JSON collection holds the document's properties, not the table's columns"),
        new("EF.Functions.Collate(column, case-insensitive)", Kind.Computed, true,
            (t, _) => t == typeof(string) ? CollatedOf("grid_case_insensitive") : null, (_, id, _) => [OwnerOf(id)]),
        new("EF.Functions.Collate(column, C)", Kind.Computed, true,
            (t, _) => t == typeof(string) ? CollatedOf("C") : null, (_, id, _) => [OwnerOf(id)])
    ];

    // The templates. M.Q is the question, M.V the cell's mapping on a row, M.K a finite constant of the value type.
    private static Expression<Func<GridContext, GridRow, bool>> ColumnOf<T>() => (c, r) => M.Q(r, M.V<T>(r));

    private static Expression<Func<GridContext, GridRow, bool>> ComputedOf<T>() => (c, r) => M.Q(r, r.Id > 0 ? M.V<T>(r) : M.V<T>(r));

    private static Expression<Func<GridContext, GridRow, bool>> PlusZeroOf() => (c, r) => M.Q(r, M.V<double>(r) + 0);

    private static Expression<Func<GridContext, GridRow, bool>> SmallPlusZeroOf() => (c, r) => M.Q(r, M.V<float>(r) + 0);

    private static Expression<Func<GridContext, GridRow, bool>> HandedParameterOf<T>(T p) => (c, r) => M.Q(r, p);

    private static Expression<Func<GridContext, GridRow, bool>> ConstantOf<T>(T p) => (c, r) => M.Q(r, EF.Constant(p));

    private static Expression<Func<GridContext, GridRow, bool>> WidenedParameter(double p)
    {
        var pf = (float)p;
        return (c, r) => M.Q(r, (double)EF.Parameter(pf));
    }

    private static Expression<Func<GridContext, GridRow, bool>> NarrowedParameter(float p)
    {
        var pd = (double)p;
        return (c, r) => M.Q(r, (float)EF.Parameter(pd));
    }

    private static Expression<Func<GridContext, GridRow, bool>> WidenedConstant(double p)
    {
        var pf = (float)p;
        return (c, r) => M.Q(r, (double)EF.Constant(pf));
    }

    private static Expression<Func<GridContext, GridRow, bool>> NarrowedConstant(float p)
    {
        var pd = (double)p;
        return (c, r) => M.Q(r, (float)EF.Constant(pd));
    }

    private static Expression<Func<GridContext, GridRow, bool>> CapturedOf<T>(T p)
    {
        T[] values = [p, M.Finite<T>()];
        return (c, r) => values.Any(v => M.Q(r, v));
    }

    private static Expression<Func<GridContext, GridRow, bool>> BuiltListOf<T>() => (c, r) => new[] { M.V<T>(r) }.Any(v => M.Q(r, v));

    private static Expression<Func<GridContext, GridRow, bool>> ElementOf() => (c, r) => M.Q(r, r.Arr[0]);

    private static Expression<Func<GridContext, GridRow, bool>> SmallElementOf() => (c, r) => M.Q(r, r.SmallArr[0]);

    private static Expression<Func<GridContext, GridRow, bool>> ArrayAnyOf() => (c, r) => r.Arr.Any(v => M.Q(r, v));

    private static Expression<Func<GridContext, GridRow, bool>> SmallArrayAnyOf() => (c, r) => r.SmallArr.Any(v => M.Q(r, v));

    private static Expression<Func<GridContext, GridRow, bool>> SliceOf() => (c, r) => r.Arr.Skip(0).Any(v => M.Q(r, v));

    private static Expression<Func<GridContext, GridRow, bool>> SmallSliceOf() => (c, r) => r.SmallArr.Skip(0).Any(v => M.Q(r, v));

    private static Expression<Func<GridContext, GridRow, bool>> SubqueryOf<T>()
        => (c, r) => M.Q(r, c.Rows.Where(o => o.Id == r.Id).Select(o => M.V<T>(o)).First());

    private static Expression<Func<GridContext, GridRow, bool>> NullArmOf<T>() where T : struct
        => (c, r) => c.Rows.Where(o => o.Id == r.Id).Select(o => (T?)M.V<T>(o))
                      .Concat(c.Rows.Where(o => o.Id == r.Id).Select(o => (T?)null))
                      .Any(v => M.Q(r, v!.Value));

    private static Expression<Func<GridContext, GridRow, bool>> NullArmOfText()
        => (c, r) => c.Rows.Where(o => o.Id == r.Id).Select(o => M.V<string>(o))
                      .Concat(c.Rows.Where(o => o.Id == r.Id).Select(o => (string)null!))
                      .Any(v => M.Q(r, v));

    private static Expression<Func<GridContext, GridRow, bool>> ConstantArmOf<T>()
        => (c, r) => c.Rows.Where(o => o.Id == r.Id).Select(o => M.V<T>(o))
                      .Concat(c.Rows.Where(o => o.Id == r.Id).Select(o => M.K<T>()))
                      .Any(v => M.Q(r, v));

    private static Expression<Func<GridContext, GridRow, bool>> ComputedArmOf<T>()
        => (c, r) => c.Rows.Where(o => o.Id == r.Id).Select(o => M.V<T>(o))
                      .Concat(c.Rows.Where(o => o.Id == r.Id).Select(o => o.Id > 0 ? M.V<T>(o) : M.V<T>(o)))
                      .Any(v => M.Q(r, v));

    private static Expression<Func<GridContext, GridRow, bool>> DogOf<T>() => (c, r) => c.Animals.Any(a => a.Id == r.Id && M.Q(r, M.V<T>((GridDog)a)));

    private static Expression<Func<GridContext, GridRow, bool>> FunctionValueOf() => (c, r) => c.ValueOf(r.Id).Any(f => M.Q(r, f.Value));

    private static Expression<Func<GridContext, GridRow, bool>> FunctionSmallOf() => (c, r) => c.SmallOf(r.Id).Any(f => M.Q(r, f.Value));

    private static Expression<Func<GridContext, GridRow, bool>> FunctionNameOf() => (c, r) => c.NameOf(M.V<string>(r)).Any(f => M.Q(r, f.Name));

    private static Expression<Func<GridContext, GridRow, bool>> FunctionRowsOf<T>() => (c, r) => c.ValuesOf(r.Id).Any(f => M.Q(r, M.V<T>(f)));

    private static Expression<Func<GridContext, GridRow, bool>> FunctionNameRowsOf() => (c, r) => c.NameRowsOf(M.V<string>(r)).Any(f => M.Q(r, f.Name));

    private static Expression<Func<GridContext, GridRow, bool>> FunctionEntityOf<T>() => (c, r) => c.ReadingsOf(r.Id).Any(f => M.Q(r, M.V<T>(f)));

    private static Expression<Func<GridContext, GridRow, bool>> FunctionOwnedByOf() => (c, r) => c.ReadingsOwnedBy(M.V<string>(r)).Any(f => M.Q(r, M.V<string>(f)));

    private static Expression<Func<GridContext, GridRow, bool>> NavigationOf<T>() => (c, r) => r.Children.Any(h => M.Q(r, M.V<T>(h)));

    private const string JsonCollectionSource = "an element of a JSON collection (Any)";

    private static Expression<Func<GridContext, GridRow, bool>> JsonCollectionOf() => (c, r) => r.Docs.Any(d => M.Q(r, M.V<string>(d)));

    private static Expression<Func<GridContext, GridRow, bool>> CollatedOf(string collation)
        => (c, r) => M.Q(r, EF.Functions.Collate(M.V<string>(r), collation));

    /// <summary>The markers of a template, replaced before the query runs. None of them runs.</summary>
    internal static class M
    {
        /// <summary>The cell's question, asked of <paramref name="r"/> and <paramref name="v"/>.</summary>
        public static bool Q<T>(GridRow r, T v) => throw new NotSupportedException("a marker");

        /// <summary>The cell's mapping, the column it names, on the row source <paramref name="o"/>.</summary>
        public static T V<T>(object o) => throw new NotSupportedException("a marker");

        /// <summary>A finite constant of the value type, written as a literal.</summary>
        public static T K<T>() => throw new NotSupportedException("a marker");

        /// <summary>A finite value of the value type, for a captured list.</summary>
        public static T Finite<T>() => (T)SqlGuardGridTests.Finite(typeof(T))!;
    }

    /// <summary>Puts the question, the mapping's column, the constant and the context into a template.</summary>
    internal sealed class Inliner(LambdaExpression question, Mapping? mapping, Expression context) : ExpressionVisitor
    {
        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node.Method.DeclaringType != typeof(M)) return base.VisitMethodCall(node);

            switch (node.Method.Name)
            {
                case nameof(M.Q):
                    var row = Visit(node.Arguments[0]);
                    var value = Visit(node.Arguments[1]);
                    if (value.Type != question.Parameters[1].Type) value = Expression.Convert(value, question.Parameters[1].Type);
                    return new Replacer(new() { [question.Parameters[0]] = row, [question.Parameters[1]] = value }).Visit(question.Body);

                case nameof(M.V):
                    var source = Visit(node.Arguments[0]);
                    while (source is UnaryExpression { NodeType: ExpressionType.Convert, Type: var type, Operand: var operand } && type == typeof(object)) source = operand;
                    var path = mapping?.Path ?? throw new InvalidOperationException("a template that reads a column has no mapping");
                    // An element of the JSON collection is a document itself: a JSON mapping's path is read from below Doc.
                    var steps = path.Split('.');
                    if (source.Type == typeof(GridDoc) && steps[0] == nameof(GridRow.Doc)) steps = steps[1..];
                    return steps.Aggregate(source, Expression.Property);

                case nameof(M.K):
                    return Expression.Constant(Finite(node.Type), node.Type);

                default:
                    return base.VisitMethodCall(node);
            }
        }

        protected override Expression VisitParameter(ParameterExpression node) => node.Type == typeof(GridContext) ? context : node;
    }

    internal sealed class Replacer(Dictionary<ParameterExpression, Expression> replacements) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => replacements.TryGetValue(node, out var to) ? to : node;
    }
}
