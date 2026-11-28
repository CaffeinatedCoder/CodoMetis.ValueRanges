using System.Globalization;
using CodoMetis.ValueRanges.Core;
using Npgsql;
using CodoMetis.ValueRanges.Oracles;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// Asks PostgreSQL for every binary predicate over every ordered pair of range shapes and
/// requires the in-memory implementation to give the same answer.
/// </summary>
/// <remarks>
/// <para>
/// The per-predicate tests elsewhere pick the shapes a human thought to try, which is how
/// <c>IsAdjacentTo</c> (6.2.1) and <c>IsStrictlyLeftOf</c> (7.0.0) both shipped answering
/// <see langword="false"/> for a whole family of receivers: each was written as a switch on the
/// receiver's shape whose inner switch handled the operand's, so the two directions could drift
/// apart without any single test noticing. A full matrix has no such blind spot — it asks every
/// combination in both orders, and the server decides.
/// </para>
/// <para>
/// The literals sent to PostgreSQL are the model's own <c>ToString</c> output, so a formatting
/// change that altered a value would move the server's answer with it rather than hiding.
/// </para>
/// </remarks>
[TestClass]
public sealed class ShapeMatrixParityTests
{
    private static string Literal(object range)
        => ((IFormattable)range).ToString(null, CultureInfo.InvariantCulture);

    /// <summary>
    /// The eight operators the range algebra mirrors, paired with the method that must agree
    /// with each. Both operand orders are generated, so a one-directional method is exercised
    /// from both sides.
    /// </summary>
    private static readonly (string Name, string Operator)[] Predicates =
    [
        ("Contains",             "@>"),
        ("IsContainedBy",        "<@"),
        ("Overlaps",             "&&"),
        ("IsStrictlyLeftOf",     "<<"),
        ("IsStrictlyRightOf",    ">>"),
        ("DoesNotExtendRightOf", "&<"),
        ("DoesNotExtendLeftOf",  "&>"),
        ("IsAdjacentTo",         "-|-")
    ];

    private static bool InMemory<TRange, T>(string predicate, TRange a, IRange<T> b)
        where TRange : IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
        => predicate switch
        {
            "Contains"             => a.Contains(b),
            "IsContainedBy"        => a.IsContainedBy(b),
            "Overlaps"             => a.Overlaps(b),
            "IsStrictlyLeftOf"     => a.IsStrictlyLeftOf(b),
            "IsStrictlyRightOf"    => a.IsStrictlyRightOf(b),
            "DoesNotExtendRightOf" => a.DoesNotExtendRightOf(b),
            "DoesNotExtendLeftOf"  => a.DoesNotExtendLeftOf(b),
            "IsAdjacentTo"         => a.IsAdjacentTo(b),
            _                      => throw new ArgumentOutOfRangeException(nameof(predicate))
        };

    private static async Task AssertMatrixAgrees<TRange, T>(
        string storeType,
        (string Name, TRange Range)[] shapes
    )
        where TRange : IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        var cases = new List<(string Label, bool Expected)>();
        var sql = new List<string>();

        foreach (var (leftName, left) in shapes)
        foreach (var (rightName, right) in shapes)
        foreach (var (predicate, @operator) in Predicates)
        {
            cases.Add(($"{predicate}: '{leftName}' vs '{rightName}'", InMemory<TRange, T>(predicate, left, right)));
            sql.Add($"('{Literal(left!)}'::{storeType} {@operator} '{Literal(right!)}'::{storeType})");
        }

        var server = await Evaluate(sql);

        var disagreements = cases
           .Select((c, index) => (c.Label, Model: c.Expected, Server: server[index]))
           .Where(row => row.Model != row.Server)
           .Select(row => $"{row.Label}: model={row.Model}, PostgreSQL={row.Server}")
           .ToList();

        Assert.AreEqual(
            0, disagreements.Count,
            $"{disagreements.Count} of {cases.Count} {storeType} comparisons disagree with PostgreSQL:\n"
          + string.Join("\n", disagreements));
    }

    /// <summary>Evaluates every boolean expression in one round trip, in batches.</summary>
    private static async Task<List<bool>> Evaluate(List<string> expressions)
    {
        await using var connection = new NpgsqlConnection(ContainerLifecycle.ConnectionString);
        await connection.OpenAsync();

        var results = new List<bool>();

        foreach (var batch in expressions.Chunk(400))
        {
            var projection = string.Join(", ", batch.Select((expression, index) => $"{expression} AS c{index}"));

            await using var command = new NpgsqlCommand($"SELECT {projection}", connection);
            await using var reader  = await command.ExecuteReaderAsync();
            await reader.ReadAsync();

            for (var index = 0; index < batch.Length; index++) results.Add(reader.GetBoolean(index));
        }

        return results;
    }

    /// <summary>
    /// A discrete domain, where the model's closed canonical form and PostgreSQL's half-open one
    /// have to be compared through the same literals.
    /// </summary>
    [TestMethod]
    public async Task Int32Range_EveryShapePair_AgreesWithPostgres()
    {
        ContainerLifecycle.RequireDatabase();

        await AssertMatrixAgrees<Int32Range, int>("int4range",
        [
            ("empty",   Int32Range.Empty),
            ("[1,5]",   Int32Range.CreateFinite(1, 5)),
            ("[6,10]",  Int32Range.CreateFinite(6, 10)),   // discretely adjacent to [1,5]
            ("[3,8]",   Int32Range.CreateFinite(3, 8)),    // overlaps [1,5]
            ("[20,30]", Int32Range.CreateFinite(20, 30)),  // disjoint from everything finite above
            ("(,0]",    Int32Range.CreateUnboundedStart(0)),
            ("(,5]",    Int32Range.CreateUnboundedStart(5)),
            ("[6,)",    Int32Range.CreateUnboundedEnd(6)),
            ("[1,)",    Int32Range.CreateUnboundedEnd(1)),
            ("(,)",     Int32Range.Infinite)
        ]);
    }

    /// <summary>
    /// A continuous domain, where inclusivity rather than a step decides every boundary case —
    /// so the shapes here vary it on both sides of each meeting point.
    /// </summary>
    [TestMethod]
    public async Task DecimalRange_EveryShapePair_AgreesWithPostgres()
    {
        ContainerLifecycle.RequireDatabase();

        await AssertMatrixAgrees<DecimalRange, decimal>("numrange",
        [
            ("empty", DecimalRange.Empty),
            ("[1,5)", DecimalRange.CreateFinite(1m, 5m)),
            ("[5,9)", DecimalRange.CreateFinite(5m, 9m)),
            ("(1,5]", DecimalRange.CreateFinite(1m, 5m, false, true)),
            ("[5,9]", DecimalRange.CreateFinite(5m, 9m, true, true)),
            ("(5,9)", DecimalRange.CreateFinite(5m, 9m, false, false)),
            ("[3,7)", DecimalRange.CreateFinite(3m, 7m)),
            ("(,5)",  DecimalRange.CreateUnboundedStart(5m, false)),
            ("(,5]",  DecimalRange.CreateUnboundedStart(5m, true)),
            ("[5,)",  DecimalRange.CreateUnboundedEnd(5m)),
            ("(5,)",  DecimalRange.CreateUnboundedEnd(5m, false)),
            ("(,)",   DecimalRange.Infinite)
        ]);
    }

    /// <summary>
    /// The custom float8range: continuous like numrange, over finite doubles only (#153).
    /// </summary>
    [TestMethod]
    public async Task Float64Range_EveryShapePair_AgreesWithPostgres()
    {
        ContainerLifecycle.RequireDatabase();

        await AssertMatrixAgrees<Float64Range, double>("float8range",
        [
            ("empty", Float64Range.Empty),
            ("[1,5)", Float64Range.CreateFinite(1, 5)),
            ("[5,9)", Float64Range.CreateFinite(5, 9)),
            ("(1,5]", Float64Range.CreateFinite(1, 5, false, true)),
            ("[5,9]", Float64Range.CreateFinite(5, 9, true, true)),
            ("(5,9)", Float64Range.CreateFinite(5, 9, false, false)),
            ("[3,7)", Float64Range.CreateFinite(3, 7)),
            ("(,5)",  Float64Range.CreateUnboundedStart(5, false)),
            ("(,5]",  Float64Range.CreateUnboundedStart(5, true)),
            ("[5,)",  Float64Range.CreateUnboundedEnd(5)),
            ("(5,)",  Float64Range.CreateUnboundedEnd(5, false)),
            ("(,)",   Float64Range.Infinite)
        ]);
    }

    /// <summary>
    /// The custom float4range: continuous like numrange, over finite floats only (#153).
    /// </summary>
    [TestMethod]
    public async Task Float32Range_EveryShapePair_AgreesWithPostgres()
    {
        ContainerLifecycle.RequireDatabase();

        await AssertMatrixAgrees<Float32Range, float>("float4range",
        [
            ("empty", Float32Range.Empty),
            ("[1,5)", Float32Range.CreateFinite(1, 5)),
            ("[5,9)", Float32Range.CreateFinite(5, 9)),
            ("(1,5]", Float32Range.CreateFinite(1, 5, false, true)),
            ("[5,9]", Float32Range.CreateFinite(5, 9, true, true)),
            ("(5,9)", Float32Range.CreateFinite(5, 9, false, false)),
            ("[3,7)", Float32Range.CreateFinite(3, 7)),
            ("(,5)",  Float32Range.CreateUnboundedStart(5, false)),
            ("(,5]",  Float32Range.CreateUnboundedStart(5, true)),
            ("[5,)",  Float32Range.CreateUnboundedEnd(5)),
            ("(5,)",  Float32Range.CreateUnboundedEnd(5, false)),
            ("(,)",   Float32Range.Infinite)
        ]);
    }

    /// <summary>
    /// A date domain, which is discrete like <see cref="int"/> but canonicalizes through a
    /// different step and renders through a different literal form.
    /// </summary>
    [TestMethod]
    public async Task DateRange_EveryShapePair_AgreesWithPostgres()
    {
        ContainerLifecycle.RequireDatabase();

        DateOnly D(int month, int day) => new(2024, month, day);

        await AssertMatrixAgrees<DateRange, DateOnly>("daterange",
        [
            ("empty",       DateRange.Empty),
            ("[Jan,Mar]",   DateRange.CreateFinite(D(1, 1), D(3, 31))),
            ("[Apr,Jun]",   DateRange.CreateFinite(D(4, 1), D(6, 30))),  // adjacent by one day
            ("[Mar,May]",   DateRange.CreateFinite(D(3, 1), D(5, 31))),  // overlapping
            ("[Nov,Dec]",   DateRange.CreateFinite(D(11, 1), D(12, 31))),
            ("(,Mar]",      DateRange.CreateUnboundedStart(D(3, 31))),
            ("[Apr,)",      DateRange.CreateUnboundedEnd(D(4, 1))),
            ("(,)",         DateRange.Infinite)
        ]);
    }

    // -------------------------------------------------------------------------
    // A range on the left, a multirange on the right
    // -------------------------------------------------------------------------

    private static bool InMemory<TRange, T>(string predicate, TRange a, IRangeSet<TRange, T> b)
        where TRange : IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
        => predicate switch
        {
            "Contains"             => a.Contains(b),
            "IsContainedBy"        => a.IsContainedBy(b),
            "Overlaps"             => a.Overlaps(b),
            "IsStrictlyLeftOf"     => a.IsStrictlyLeftOf(b),
            "IsStrictlyRightOf"    => a.IsStrictlyRightOf(b),
            "DoesNotExtendRightOf" => a.DoesNotExtendRightOf(b),
            "DoesNotExtendLeftOf"  => a.DoesNotExtendLeftOf(b),
            "IsAdjacentTo"         => a.IsAdjacentTo(b),
            _                      => throw new ArgumentOutOfRangeException(nameof(predicate))
        };

    /// <summary>
    /// The eight predicates with a range on the left and a multirange on the right
    /// (<c>anyrange op anymultirange</c>), plus <c>RangeSet.IsContainedBy</c> against a range
    /// (<c>anymultirange &lt;@ anyrange</c>), over every range shape and every set built from at
    /// most two shapes — so every set has a first and a last element that differ.
    /// </summary>
    private static async Task AssertRangeSetMatrixAgrees<TRange, T, TSet>(
        string rangeType,
        string multirangeType,
        (string Name, TRange Range)[] shapes
    )
        where TSet : class, IRangeSetFactory<TSet, TRange, T>, IRangeSet<TRange, T>
        where TRange : IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        var sets = new List<(string Name, TSet Set)> { ("{}", TSet.Empty) };
        for (var i = 0; i < shapes.Length; i++)
        for (var j = i; j < shapes.Length; j++)
            sets.Add(($"{{{shapes[i].Name} {shapes[j].Name}}}", TSet.From([shapes[i].Range, shapes[j].Range])));

        var cases = new List<(string Label, bool Expected)>();
        var sql   = new List<string>();

        foreach (var (rangeName, range) in shapes)
        foreach (var (setName, set) in sets)
        {
            string a = $"'{Literal(range!)}'::{rangeType}", m = $"'{set}'::{multirangeType}";

            foreach (var (predicate, @operator) in Predicates)
            {
                cases.Add(($"{predicate}: '{rangeName}' vs set '{setName}'", InMemory<TRange, T>(predicate, range, set)));
                sql.Add($"({a} {@operator} {m})");
            }

            cases.Add(($"RangeSet.IsContainedBy: set '{setName}' vs '{rangeName}'", set.IsContainedBy(range)));
            sql.Add($"({m} <@ {a})");
        }

        var server = await Evaluate(sql);

        var disagreements = cases
           .Select((c, index) => (c.Label, Model: c.Expected, Server: server[index]))
           .Where(row => row.Model != row.Server)
           .Select(row => $"{row.Label}: model={row.Model}, PostgreSQL={row.Server}")
           .ToList();

        Assert.AreEqual(
            0, disagreements.Count,
            $"{disagreements.Count} of {cases.Count} {rangeType} × {multirangeType} comparisons disagree with PostgreSQL:\n"
          + string.Join("\n", disagreements));
    }

    [TestMethod]
    public async Task Int32Range_EveryShapeAgainstEverySet_AgreesWithPostgres()
    {
        ContainerLifecycle.RequireDatabase();

        await AssertRangeSetMatrixAgrees<Int32Range, int, Int32RangeSet>("int4range", "int4multirange",
        [
            ("empty",   Int32Range.Empty),
            ("[1,5]",   Int32Range.CreateFinite(1, 5)),
            ("[6,10]",  Int32Range.CreateFinite(6, 10)),
            ("[3,8]",   Int32Range.CreateFinite(3, 8)),
            ("[20,30]", Int32Range.CreateFinite(20, 30)),
            ("(,0]",    Int32Range.CreateUnboundedStart(0)),
            ("(,5]",    Int32Range.CreateUnboundedStart(5)),
            ("[6,)",    Int32Range.CreateUnboundedEnd(6)),
            ("[25,)",   Int32Range.CreateUnboundedEnd(25)),
            ("(,)",     Int32Range.Infinite)
        ]);
    }

    [TestMethod]
    public async Task DateRange_EveryShapeAgainstEverySet_AgreesWithPostgres()
    {
        ContainerLifecycle.RequireDatabase();

        DateOnly D(int month, int day) => new(2024, month, day);

        await AssertRangeSetMatrixAgrees<DateRange, DateOnly, DateRangeSet>("daterange", "datemultirange",
        [
            ("empty",     DateRange.Empty),
            ("[Jan,Mar]", DateRange.CreateFinite(D(1, 1), D(3, 31))),
            ("[Apr,Jun]", DateRange.CreateFinite(D(4, 1), D(6, 30))),
            ("[Mar,May]", DateRange.CreateFinite(D(3, 1), D(5, 31))),
            ("[Nov,Dec]", DateRange.CreateFinite(D(11, 1), D(12, 31))),
            ("(,Mar]",    DateRange.CreateUnboundedStart(D(3, 31))),
            ("[Apr,)",    DateRange.CreateUnboundedEnd(D(4, 1))),
            ("(,)",       DateRange.Infinite)
        ]);
    }

    /// <summary>
    /// The empty range is contained by every range and every set, itself included — ∅ ⊆ S holds
    /// vacuously, and it is what PostgreSQL's <c>@&gt;</c> answers. Asserted here across both
    /// containment overloads and both container kinds, because the model answered
    /// <see langword="false"/> for the single-range case until 7.0.0.
    /// </summary>
    /// <remarks>
    /// <c>RangeSet.Contains(RangeSet)</c> already answered <see langword="true"/>, by iterating
    /// zero elements — and since <c>From</c> drops empty elements, <c>RangeSet.Empty</c> and
    /// <c>Int32Range.Empty</c> are each other's normalized form. So the model was answering the
    /// same question two ways before this was corrected, which is why the multirange half of this
    /// test passes with or without the fix.
    /// </remarks>
    [TestMethod]
    public async Task EmptyRange_IsContainedByEverything_AsInPostgres()
    {
        ContainerLifecycle.RequireDatabase();

        var finite = Int32Range.CreateFinite(1, 5);
        var set    = Int32RangeSet.From([finite]);

        Assert.IsTrue(finite.Contains(Int32Range.Empty));
        Assert.IsTrue(Int32Range.Empty.IsContainedBy(finite));
        Assert.IsTrue(Int32Range.Infinite.Contains(Int32Range.Empty));
        Assert.IsTrue(Int32Range.Empty.Contains(Int32Range.Empty), "∅ ⊆ ∅");
        Assert.IsTrue(set.Contains(Int32Range.Empty));
        Assert.IsTrue(set.Contains(Int32RangeSet.Empty));
        Assert.IsTrue(Int32RangeSet.Empty.Contains(Int32Range.Empty),
            "the empty set contains the empty range, as From makes them the same value");

        // …while the converse still fails: ∅ contains nothing non-empty.
        Assert.IsFalse(Int32Range.Empty.Contains(finite));
        Assert.IsFalse(Int32RangeSet.Empty.Contains(finite));

        var server = await Evaluate(
        [
            "('[1,5]'::int4range @> 'empty'::int4range)",
            "('empty'::int4range <@ '[1,5]'::int4range)",
            "('(,)'::int4range @> 'empty'::int4range)",
            "('empty'::int4range @> 'empty'::int4range)",
            "('{[1,6)}'::int4multirange @> 'empty'::int4range)",
            "('{}'::int4multirange @> 'empty'::int4range)",
            "('empty'::int4range @> '[1,5]'::int4range)",
            "('{}'::int4multirange @> '[1,5]'::int4range)"
        ]);

        CollectionAssert.AreEqual(new[] { true, true, true, true, true, true, false, false }, server);
    }

    // -------------------------------------------------------------------------
    // The algebra: the same matrix over the operations that produce values
    // -------------------------------------------------------------------------

    /// <summary>
    /// Evaluates each expression and returns PostgreSQL's own text for the result.
    /// </summary>
    private static async Task<List<string>> EvaluateText(List<string> expressions)
    {
        await using var connection = new NpgsqlConnection(ContainerLifecycle.ConnectionString);
        await connection.OpenAsync();

        var results = new List<string>();

        foreach (var batch in expressions.Chunk(200))
        {
            var projection = string.Join(", ", batch.Select((expression, index) => $"({expression})::text AS c{index}"));

            await using var command = new NpgsqlCommand($"SELECT {projection}", connection);
            await using var reader  = await command.ExecuteReaderAsync();
            await reader.ReadAsync();

            for (var index = 0; index < batch.Length; index++) results.Add(reader.GetString(index));
        }

        return results;
    }

    /// <summary>
    /// <c>Intersect</c>, <c>Merge</c>, <c>Union</c>, <c>Except</c> and <c>Gap</c> over every ordered
    /// shape pair, against <c>*</c>, <c>range_merge</c>, <c>+</c>, <c>-</c> and the multirange form
    /// the EF Core translation of <c>Gap</c> emits — plus <c>RangeSet.Gaps</c> over the pair.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The predicate matrix above compares booleans; this compares values, which is where a wrong
    /// answer is both more damaging and easier to miss — nothing throws and the result is a
    /// well-formed range. <c>Except</c> shipped returning its receiver unchanged whenever the two
    /// operands were unbounded in opposite directions, because <c>ExceptEngine</c> dispatched on
    /// the receiver's shape and its inner switch had no arm for the opposing unbounded operand: the
    /// <c>_</c> fallback was the identity. Fixed in 7.0.0.
    /// </para>
    /// <para>
    /// The server's text is re-parsed through the model before comparing, so the discrete
    /// canonical forms (PostgreSQL half-open, the model closed) are not themselves the difference —
    /// the comparison is about the value, not its rendering.
    /// </para>
    /// </remarks>
    private static async Task AssertAlgebraAgrees<TRange, T, TSet>(
        string rangeType,
        string multirangeType,
        (string Name, TRange Range)[] shapes
    )
        where TSet : class, IRangeSetFactory<TSet, TRange, T>, IRangeSet<TRange, T>
        where TRange : IRangeFactory<TRange, T>, IRange<T>, IRangeSetProducer<TRange, T, TSet>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        var labels = new List<(string Label, bool IsSet, string Model)>();
        var sql    = new List<string>();

        foreach (var (leftName, left) in shapes)
        foreach (var (rightName, right) in shapes)
        {
            string a = $"'{Literal(left!)}'::{rangeType}", b = $"'{Literal(right!)}'::{rangeType}";
            string setA = $"{multirangeType}({a})", setB = $"{multirangeType}({b})";

            labels.Add(($"Intersect '{leftName}' ∩ '{rightName}'", false, Literal(left.Intersect(right)!)));
            sql.Add($"{a} * {b}");

            labels.Add(($"Merge '{leftName}' ⊔ '{rightName}'", false, Literal(left.Merge(right)!)));
            sql.Add($"range_merge({a}, {b})");

            labels.Add(($"Union '{leftName}' ∪ '{rightName}'", true, left.Union(right).ToString()!));
            sql.Add($"{setA} + {setB}");

            labels.Add(($"Except '{leftName}' ∖ '{rightName}'", true, left.Except(right).ToString()!));
            sql.Add($"{setA} - {setB}");

            // PostgreSQL has no gap function; this is the form the EF Core translation emits.
            labels.Add(($"Gap '{leftName}' ⋯ '{rightName}'", false, Literal(left.Gap(right)!)));
            sql.Add($"range_merge({multirangeType}(range_merge({a}, {b})) - {setA} - {setB})");

            // The two set forms over the pair's union, which has a gap exactly when the pair does,
            // and the uncovered part of the right operand as a window.
            var pair = left.Union(right);
            labels.Add(($"Gaps '{leftName}' ∪ '{rightName}'", true, pair.Gaps().ToString()!));
            sql.Add($"{multirangeType}(range_merge({setA} + {setB})) - ({setA} + {setB})");

            labels.Add(($"Gaps(window '{rightName}') of '{leftName}'", true,
                        TSet.From([left]).Gaps(right).ToString()!));
            sql.Add($"{setB} - {setA}");
        }

        var server = await EvaluateText(sql);

        var disagreements = new List<string>();

        for (var index = 0; index < labels.Count; index++)
        {
            var (label, isSet, model) = labels[index];
            var text = server[index];

            string asModel;
            try
            {
                asModel = isSet
                              ? StringOverloads.Parse<TSet>(text, CultureInfo.InvariantCulture).ToString()!
                              : Literal(StringOverloads.Parse<TRange>(text, CultureInfo.InvariantCulture)!);
            }
            catch (Exception exception)
            {
                asModel = $"<could not parse '{text}': {exception.GetType().Name}>";
            }

            if (asModel != model) disagreements.Add($"{label}: model={model}, PostgreSQL={text} (as model: {asModel})");
        }

        Assert.AreEqual(
            0, disagreements.Count,
            $"{disagreements.Count} of {labels.Count} {rangeType} results disagree with PostgreSQL:\n"
          + string.Join("\n", disagreements));
    }

    [TestMethod]
    public async Task Int32Range_Algebra_AgreesWithPostgres()
    {
        ContainerLifecycle.RequireDatabase();

        await AssertAlgebraAgrees<Int32Range, int, Int32RangeSet>("int4range", "int4multirange",
        [
            ("empty",   Int32Range.Empty),
            ("[1,5]",   Int32Range.CreateFinite(1, 5)),
            ("[6,10]",  Int32Range.CreateFinite(6, 10)),
            ("[3,8]",   Int32Range.CreateFinite(3, 8)),
            ("[20,30]", Int32Range.CreateFinite(20, 30)),
            ("(,0)",    Int32Range.CreateUnboundedStart(0)),
            ("(,5)",    Int32Range.CreateUnboundedStart(5)),
            ("[6,)",    Int32Range.CreateUnboundedEnd(6)),
            ("[1,)",    Int32Range.CreateUnboundedEnd(1)),
            ("(,)",     Int32Range.Infinite)
        ]);
    }

    /// <summary>
    /// The continuous domain needs shapes that overlap *across* the two unbounded directions —
    /// <c>(-∞,9]</c> against <c>[5,+∞)</c> — or the opposing-unbounded case never arises. The first
    /// version of this sweep used <c>(-∞,5)</c> and <c>[5,+∞)</c>, which are disjoint, and reported
    /// zero disagreements over the very defect it was written to catch.
    /// </summary>
    [TestMethod]
    public async Task DecimalRange_Algebra_AgreesWithPostgres()
    {
        ContainerLifecycle.RequireDatabase();

        await AssertAlgebraAgrees<DecimalRange, decimal, DecimalRangeSet>("numrange", "nummultirange",
        [
            ("empty", DecimalRange.Empty),
            ("[1,5)", DecimalRange.CreateFinite(1m, 5m)),
            ("[5,9)", DecimalRange.CreateFinite(5m, 9m)),
            ("(1,5]", DecimalRange.CreateFinite(1m, 5m, false, true)),
            ("(5,9)", DecimalRange.CreateFinite(5m, 9m, false, false)),
            ("[3,7)", DecimalRange.CreateFinite(3m, 7m)),
            ("(,5)",  DecimalRange.CreateUnboundedStart(5m, false)),
            ("(,9]",  DecimalRange.CreateUnboundedStart(9m, true)),
            ("[5,)",  DecimalRange.CreateUnboundedEnd(5m)),
            ("(3,)",  DecimalRange.CreateUnboundedEnd(3m, false)),
            ("(,)",   DecimalRange.Infinite)
        ]);
    }

    /// <summary>
    /// The custom float8range: continuous like numrange, over finite doubles only (#153).
    /// </summary>
    [TestMethod]
    public async Task Float64Range_Algebra_AgreesWithPostgres()
    {
        ContainerLifecycle.RequireDatabase();

        await AssertAlgebraAgrees<Float64Range, double, Float64RangeSet>("float8range", "float8multirange",
        [
            ("empty", Float64Range.Empty),
            ("[1,5)", Float64Range.CreateFinite(1, 5)),
            ("[5,9)", Float64Range.CreateFinite(5, 9)),
            ("(1,5]", Float64Range.CreateFinite(1, 5, false, true)),
            ("(5,9)", Float64Range.CreateFinite(5, 9, false, false)),
            ("[3,7)", Float64Range.CreateFinite(3, 7)),
            ("(,5)",  Float64Range.CreateUnboundedStart(5, false)),
            ("(,9]",  Float64Range.CreateUnboundedStart(9, true)),
            ("[5,)",  Float64Range.CreateUnboundedEnd(5)),
            ("(3,)",  Float64Range.CreateUnboundedEnd(3, false)),
            ("(,)",   Float64Range.Infinite)
        ]);
    }

    /// <summary>
    /// The custom float4range: continuous like numrange, over finite floats only (#153).
    /// </summary>
    [TestMethod]
    public async Task Float32Range_Algebra_AgreesWithPostgres()
    {
        ContainerLifecycle.RequireDatabase();

        await AssertAlgebraAgrees<Float32Range, float, Float32RangeSet>("float4range", "float4multirange",
        [
            ("empty", Float32Range.Empty),
            ("[1,5)", Float32Range.CreateFinite(1, 5)),
            ("[5,9)", Float32Range.CreateFinite(5, 9)),
            ("(1,5]", Float32Range.CreateFinite(1, 5, false, true)),
            ("(5,9)", Float32Range.CreateFinite(5, 9, false, false)),
            ("[3,7)", Float32Range.CreateFinite(3, 7)),
            ("(,5)",  Float32Range.CreateUnboundedStart(5, false)),
            ("(,9]",  Float32Range.CreateUnboundedStart(9, true)),
            ("[5,)",  Float32Range.CreateUnboundedEnd(5)),
            ("(3,)",  Float32Range.CreateUnboundedEnd(3, false)),
            ("(,)",   Float32Range.Infinite)
        ]);
    }

    /// <summary>
    /// The date domain, where a gap between two stays is the question a booking system asks most:
    /// discrete like <see cref="int"/>, but through <c>datemultirange</c> and the date literal.
    /// </summary>
    [TestMethod]
    public async Task DateRange_Algebra_AgreesWithPostgres()
    {
        ContainerLifecycle.RequireDatabase();

        DateOnly D(int month, int day) => new(2024, month, day);

        await AssertAlgebraAgrees<DateRange, DateOnly, DateRangeSet>("daterange", "datemultirange",
        [
            ("empty",     DateRange.Empty),
            ("[Jan,Mar]", DateRange.CreateFinite(D(1, 1), D(3, 31))),
            ("[Apr,Jun]", DateRange.CreateFinite(D(4, 1), D(6, 30))),
            ("[Mar,May]", DateRange.CreateFinite(D(3, 1), D(5, 31))),
            ("[Nov,Dec]", DateRange.CreateFinite(D(11, 1), D(12, 31))),
            ("(,Mar]",    DateRange.CreateUnboundedStart(D(3, 31))),
            ("[Apr,)",    DateRange.CreateUnboundedEnd(D(4, 1))),
            ("[Dec,)",    DateRange.CreateUnboundedEnd(D(12, 1))),
            ("(,)",       DateRange.Infinite)
        ]);
    }
}
