using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

using One = Expression<Func<ConditionOrderCases.Item, bool>>;

/// <summary>
/// A converted condition in front of one that raises for exactly the rows the first excludes, in every place of a statement (#1074). Both
/// EF test projects compile this file: <c>ConditionOrderSqlTests</c> holds which statement keeps the published SQL, and
/// <c>ConditionOrderParityTests</c> the answers against memory.
/// </summary>
public static class ConditionOrderCases
{
    /// <summary>
    /// Each holds a <c>double</c> or <c>float</c>. .NET 11 converts both to other digits than PostgreSQL, .NET 10 the <c>float</c>. Of twelve
    /// rows, every third is excluded.
    /// </summary>
    public static readonly (string Name, One Value)[] Guards =
    [
        (OfADouble, i => i.Prices.Contains((decimal)i.Weight)), ("a cast of a float", i => i.Prices.Contains((decimal)i.Small)), ("a kept one in a set", i => i.Set.Contains(i.Lesser)),
        ("a kept one beside a stored one", i => i.Prices.Contains(i.Stored) && i.Lesser <= i.Limit), ("a product", i => i.Prices.Contains((decimal)i.Small * 1.1m)), ("a rounded one", i => i.Prices.Contains(Math.Round((decimal)i.Small)))
    ];

    public const string OfADouble = "a cast";

    /// <summary>The one that asks with a query of its own, which counts wherever it stands.</summary>
    public const string Queried = "a quotient of an element";

    /// <summary>Each can raise, and does so for the rows a guard excludes. One stands for each arm of the list that leaves it out.</summary>
    public static readonly (string Name, One Value)[] Raising =
    [
        ("a quotient", i => i.Stored / i.Divisor > 1m), ("a remainder of integers", i => i.Id % i.Whole < 5), ("a quotient in a range", i => i.Prices.Contains(i.Stored / i.Divisor)), ("a quotient of doubles", i => 1 / (i.Negative - 4 + 8 * i.Whole) < 9 && i.Whole / i.Whole == 1),
        ("a square root", i => Math.Sqrt(i.Negative) > 1), ("a logarithm", i => Math.Log(i.Negative) > 1), ("an integer sum", i => i.Big + 1 > 0), ("a negated integer", i => -(i.Big - int.MaxValue) - 2 > -9 && i.Big * 2 > 0), ("a cast to int", i => (int)i.Huge > 0), ("a number read from text", i => Convert.ToInt32(i.Text) > 1),
        ("a date", i => new DateOnly(2020, 2, i.Day).Day > 1), ("a product of doubles", i => i.Huge * i.Huge > 1), ("a product of decimals kept as real", i => i.Lesser * i.Vast > 1m),
        ("a function of the consumer's own", i => ConditionContext.Own(i.Divisor) > 0m), ("a condition's branch", i => (i.Divisor == 7m ? 1m : i.Stored / i.Divisor) > 1m),
        // What an array holds is asked in the filter itself, not in a join (the second review's third blocker).
        (Queried, i => i.Numbers.Any(n => n / i.Divisor > 1m)), ("a quotient added to a set", i => i.Set.Add(i.Stored / i.Divisor).Contains(2.5m))
    ];

    /// <summary>None can raise, so the conversion stays.</summary>
    public static readonly (string Name, One Value)[] Harmless =
    [
        ("a comparison", i => i.Stored > 1m), ("a sum of decimals", i => (i.Stored + i.Limit) * 2m - 1m > 0m), ("a quotient by a constant", i => i.Stored / 3m > 0m && i.Id % 5 < 9), ("a count of elements", i => i.Numbers.Length > 1), ("text", i => i.Text != "y" && i.Text.StartsWith("5")),
        ("a bound", i => i.Prices.UpperBound() > i.Stored || !i.Prices.IsEmpty()), ("a pick", i => Math.Max(i.Stored, i.Limit) > 0m && Math.Abs(Math.Floor(i.Stored)) < 9m), ("a widened integer", i => (decimal)i.Id < 99m && (double)i.Id < 99), ("a range of ordered bounds", i => DecimalRange.CreateFinite(i.Low, i.High, true, true).Contains(i.Low) || i.Id > 0)
    ];

    /// <summary>
    /// What the list tells by its form: which of them can raise. Each raises for the rows the filter excludes, and holds for the others.
    /// </summary>
    public static readonly (string Name, bool Raises, Expression<Func<Odd, bool>> Value)[] Forms =
    [
        ("a document's number with a precision", true, o => o.Doc.Price > 1m), ("a document's range of integers", true, o => o.Doc.Whole.Contains(2)), ("a document's range of long integers", true, o => o.Doc.Long.Contains(2L)),
        ("a document's number", false, o => o.Doc.Plain > 1m && o.Doc.Exact > 1 && o.Doc.Number > 1), ("a document's text and date", false, o => o.Doc.Text != "y" && o.Doc.Day > new DateOnly(2000, 1, 1)),
        ("an element by a column", true, o => new[] { o.A, o.B }[o.At] > 1m), ("an array's first element", false, o => o.Numbers[0] > 1m),
        ("a big integer as a double", true, o => (double)o.Many < 9), ("a product of big integers", true, o => o.Many * o.Many < 99),
        ("the larger of a real and a product", true, o => Math.Max(o.Lesser, o.Vast * o.Vast) > 1m), ("one of a real and a product", true, o => (o.Id > 0 ? o.Vast * o.Vast : o.Lesser) > 1m), ("the larger of a real and a stored one", false, o => Math.Max(o.Lesser, o.A) > 1m), ("a real and the larger of two stored ones", false, o => o.Doubles[0] < (double)Math.Max(o.A, o.B) && (double)(o.Id > 0 ? o.A : o.B) > 1),
        ("an array of a real and a product", true, o => new[] { o.Lesser, o.Vast * o.Vast }.Max() > 1m), ("a list of a real and a product", true, o => new[] { o.Lesser, o.Vast * o.Vast }.Count(x => x > 1m) > 1), ("one of a list of a real and a product", true, o => new[] { o.Lesser, o.Vast * o.Vast }[1] > 1m),
        ("a list of a real and a stored one", false, o => new[] { o.Lesser, o.A }.Any(x => x > 1m)), ("a real among a stored one and a product", false, o => new[] { o.A, o.Vast * o.Vast }.Contains(o.Lesser) || o.Id > 0),
        ("any of its patterns", true, o => o.Patterns.Any(p => EF.Functions.Like(o.Text, p))), ("a pattern of its own", false, o => EF.Functions.Like(o.Text, o.Pattern) || o.Id > 0), ("a pattern with an escape of its own", true, o => EF.Functions.Like(o.Text, "5!%", "!") || o.Id > 0),
        ("a constant pattern", false, o => EF.Functions.Like(o.Text, "5%") && (o.Text.StartsWith("5%") || o.Text.EndsWith("\\") || o.Text.Contains("a_b") || o.Id > 0)),
        ("any of its numbers", false, o => o.Numbers.Contains(o.A)), ("any of numbers kept otherwise", false, o => o.Doubles.Contains(2.5) || o.Id > 0),
        ("a cast to an unsigned one", true, o => (ulong)o.Vast < 9), ("a sum of its integers", true, o => o.Integers.Sum() > 1), ("a sum of its doubles", true, o => o.Doubles.Sum() > 1), ("a sum of its floats", true, o => o.Floats.Sum() > 1), ("a sum of its numbers", false, o => o.Numbers.Sum() > 1m),
        ("rounded to two digits", false, o => Math.Round(o.A, 2) > 1m)
    ];

    /// <summary>What the guide names as something that can or can't fail (<c>docs/efcore.md</c>), where <see cref="Forms"/> and the places have no row for it.</summary>
    public static readonly (string Name, bool IsKept, Expression<Func<Odd, bool>> Value)[] Named =
    [
        ("a comparison of text", false, o => o.Text == "5"), ("of a Guid", false, o => o.Key != Guid.Empty), ("of a date", false, o => o.On > new DateOnly(2020, 1, 1)), ("of a time", false, o => o.From > new TimeOnly(9, 0)), ("of a timestamp", false, o => o.When > DateTime.UnixEpoch), ("of a TimeSpan", true, o => o.Span > TimeSpan.FromHours(1)), ("of bytes", true, o => o.Bytes == new byte[] { 1 }),
        ("a decimal by a constant", false, o => o.A / 3m > 1m), ("a decimal by a parameter", true, o => o.A / o.B > 1m), ("rounded to two digits", false, o => Math.Round(o.A, 2) > 1m && Math.Floor(o.A) + Math.Ceiling(o.A) + Math.Truncate(o.A) > 1m), ("rounded to a column's digits", true, o => Math.Round(o.A, o.At) > 1m),
        ("a question of a range", false, o => o.Prices.Overlaps(o.Prices) && !o.Prices.IsEmpty()), ("bounds of decimals", false, o => o.Prices.LowerBound() < o.Prices.UpperBound()), ("the upper bound of integers", true, o => o.Whole.UpperBound() > 1), ("the lower bound of integers", false, o => o.Whole.LowerBound() > 1),
        ("a set's count", false, o => o.Set.Count > 1), ("a range set's count", true, o => o.Several.Count > 1), ("a question of a set", false, o => o.Set.Contains(o.A) && o.Several.Contains(3)),
        ("an arc tangent of two floats", true, o => (decimal)MathF.Atan2(o.Small, o.Small) > 0m), ("an arc tangent of a float", false, o => (decimal)MathF.Atan(o.Small) > 0m), ("an arc tangent of two doubles", false, o => (decimal)Math.Atan2(o.Small, 2.0) > 0m),
        ("a constant start", false, o => o.Text.StartsWith("50%")), ("a constant end", false, o => o.Text.EndsWith("a\\")), ("a constant part", false, o => o.Text.Contains("a_b")), ("a column's start", true, o => o.Text.StartsWith(o.Pattern)),
        ("a real picked beside a long, and a product", true, Unconverted())
    ];

    /// <summary>
    /// <c>Math.Abs(o.Maybe ?? (long)o.Id) &lt; o.Vast * o.Vast</c> as a library builds it. The C# compiler converts the <c>long</c> to
    /// <c>decimal</c>, and without that EF Core calls what is picked a <c>long</c>, though PostgreSQL picks it in <c>real</c>.
    /// </summary>
    private static Expression<Func<Odd, bool>> Unconverted()
    {
        var odd    = Expression.Parameter(typeof(Odd), "o");
        var vast   = Expression.Property(odd, nameof(ConditionOrderCases.Odd.Vast));
        var picked = Expression.Coalesce(Expression.Property(odd, nameof(ConditionOrderCases.Odd.Maybe)), Expression.Convert(Expression.Property(odd, nameof(ConditionOrderCases.Odd.Id)), typeof(long)));
        return Expression.Lambda<Func<Odd, bool>>(Expression.LessThan(Expression.Call(typeof(Math), nameof(Math.Abs), null, picked), Expression.Multiply(vast, vast)), odd);
    }

    public delegate IQueryable<int> Asked(IQueryable<Item> items, IQueryable<Part> parts, One guard, One second, One both);

    /// <summary>
    /// Every place, and whether PostgreSQL can compute the second condition there for a row that is dropped later. Where it can and the second
    /// can raise, the statement keeps the published SQL; anywhere else it is converted. The guard is converted wherever it stands.
    /// </summary>
    public static readonly (string Name, bool IsMovable, Asked Query)[] Places =
    [
        ("a filter", true, (i, _, _, _, both) => i.Where(both).Select(x => x.Id)), ("two filters", true, (i, _, guard, second, _) => i.Where(guard).Where(x => x.Id > 0).Where(second).Select(x => x.Id)),
        ("a denied one", true, (i, _, _, _, both) => i.Where(Expression.Lambda<Func<Item, bool>>(Expression.Not(both.Body), both.Parameters)).Select(x => x.Id)),
        ("an inner join", true, (i, p, guard, second, _) => p.Join(i.Where(guard), x => x.ItemId, x => x.Id, (_, x) => x).Where(second).Select(x => x.Id)),
        ("a left join", true, (i, p, _, _, both) => from part in p join item in i.Where(both) on part.ItemId equals item.Id into found from item in found.DefaultIfEmpty() select item == null ? -part.Id : part.Id),
        ("a DISTINCT", true, (i, _, guard, second, _) => i.Where(guard).Distinct().Where(second).Select(x => x.Id)), ("a UNION", true, (i, _, guard, second, _) => i.Where(guard).Union(i.Where(guard).Where(x => x.Id > 6)).Where(second).Select(x => x.Id)),
        ("a UNION ALL", true, (i, _, guard, second, _) => i.Where(guard).Concat(i.Where(guard).Where(x => x.Id > 6)).Where(second).Select(x => x.Id)),
        ("after a UNION", true, (i, _, guard, second, _) => i.Where(x => x.Id > 0).Union(i.Where(x => x.Id > 6)).Where(guard).Where(second).Select(x => x.Id)),
        ("after an EXCEPT", true, (i, _, guard, second, _) => i.Except(i.Where(x => x.Id > 90)).Where(guard).Where(second).Select(x => x.Id)),
        ("inside Any", true, (i, p, _, _, both) => p.Where(part => i.Where(x => x.Id == part.ItemId).Any(both)).Select(part => part.Id)),
        ("inside Count", true, (i, p, _, _, both) => p.Where(part => i.Where(x => x.Id == part.ItemId).Count(both) > 0).Select(part => part.Id)),
        ("a LIMIT between them", true, (i, _, guard, second, _) => i.Where(guard).OrderBy(x => x.Id).Take(50).Where(second).Select(x => x.Id)),
        ("a sorting key", true, (i, _, guard, second, _) => i.Where(guard).OrderBy(second).ThenBy(x => x.Id).Select(x => x.Id)),
        ("a grouping key", true, (i, _, guard, second, _) => i.Where(guard).GroupBy(second).Select(g => g.Max(x => x.Id))),
        // What an inner query shows, read by a condition outside (the second review's first and seventh blocker).
        ("a column of a UNION", true, (i, _, guard, second, _) => i.Where(guard).Select(Shown(second)).Union(i.Where(guard).Select(Shown(second))).Where(x => x.Is).Select(x => x.Id)),
        ("a column of a DISTINCT", true, (i, _, guard, second, _) => i.Where(guard).Select(Shown(second)).Distinct().Where(x => x.Is).Select(x => x.Id)),
        ("shown by a DISTINCT inside", true, (i, _, guard, second, _) => i.Where(guard).Select(second).Distinct().Select(x => x ? 1 : 0)),
        ("the first of each window", true, (i, p, guard, second, _) => p.SelectMany(part => i.Where(guard).Where(x => x.Id == part.ItemId).OrderBy(x => x.Id).Take(2)).Where(second).Select(x => x.Id)),

        // What is shown beside a HAVING or a LIMIT, or by a query of its own, and a guard that is only shown (the fourth review).
        ("counted beside a HAVING", true, (i, _, guard, second, _) => i.GroupBy(x => x.Id).Where(g => g.AsQueryable().Count(guard) > 0).Select(g => g.AsQueryable().Count(second))),
        ("shown beside a LIMIT", true, (i, _, guard, second, _) => i.Where(guard).OrderBy(x => x.Id).Take(50).Select(second).Select(x => x ? 1 : 0)),
        ("shown beside an OFFSET", true, (i, _, guard, second, _) => i.Where(guard).OrderBy(x => x.Id).Skip(1).Select(second).Select(x => x ? 1 : 0)),
        ("shown by a subquery", true, (i, p, guard, second, _) => p.Select(part => i.Where(guard).Where(x => x.Id == part.ItemId).OrderBy(x => x.Id).Select(second).Select(x => x ? 2 : 1).FirstOrDefault())),
        // PostgreSQL 19 can aggregate one table before the join.
        ("counted by a group of a join", true, (i, p, guard, second, _) => i.Where(guard).Join(p, x => x.Id, x => x.ItemId, (x, _) => x).GroupBy(x => x.Id).Select(g => g.AsQueryable().Count(second))),
        ("beside a guard that is shown", true, (i, _, guard, second, _) => i.Where(x => x.Id % 3 != 0).Where(second).Select(guard).Select(x => x ? 1 : 0)),

        ("selected", false, (i, _, _, _, both) => i.Select(both).Select(x => x ? 1 : 0)), ("selected behind the filter", false, (i, _, guard, second, _) => i.Where(guard).Select(second).Select(x => x ? 1 : 0)),
        ("a DISTINCT of what is selected", false, (i, _, guard, second, _) => i.Where(guard).Select(Number(second)).Distinct()),
        ("sorted, and shown", false, (i, _, guard, second, _) => i.Where(guard).OrderBy(x => x.Id).Select(second).Select(x => x ? 1 : 0)),
        ("counted by a group", false, (i, _, guard, second, _) => i.Where(guard).GroupBy(x => x.Id).Select(g => g.AsQueryable().Count(second))),
        // EF Core computes the key in a derived table.
        ("counted by a computed group", false, (i, _, guard, second, _) => i.Where(guard).GroupBy(x => x.Id * 2m).Select(g => g.AsQueryable().Count(second)))
    ];

    private static Expression<Func<Item, int>> Number(One second) => Expression.Lambda<Func<Item, int>>(Expression.Condition(second.Body, Expression.Constant(1), Expression.Constant(0)), second.Parameters);

    private static Expression<Func<Item, Showing>> Shown(One second)
    {
        Expression<Func<Item, Showing>> shape = i => new Showing { Id = i.Id, Is = true };
        var made = (MemberInitExpression)shape.Body;
        return Expression.Lambda<Func<Item, Showing>>(made.Update(made.NewExpression, [made.Bindings[0], Expression.Bind(typeof(Showing).GetProperty(nameof(Showing.Is))!, new Swap(second.Parameters[0], shape.Parameters[0]).Visit(second.Body)!)]), shape.Parameters);
    }

    public static One Both(One guard, One second) => Expression.Lambda<Func<Item, bool>>(Expression.AndAlso(guard.Body, new Swap(second.Parameters[0], guard.Parameters[0]).Visit(second.Body)!), guard.Parameters);

    private sealed class Swap(Expression from, Expression to) : ExpressionVisitor
    {
        public override Expression? Visit(Expression? node) => node == from ? to : base.Visit(node);
    }

    public sealed record Showing
    {
        public int Id { get; init; }

        public bool Is { get; init; }
    }

    public sealed class Part
    {
        public int Id { get; set; }

        public int ItemId { get; set; }

        public decimal Value { get; set; }

        public float Factor { get; set; } = 1;

        /// <summary>Zero for an item every guard excludes.</summary>
        public decimal Divisor { get; set; }
    }

    public sealed class Item
    {
        public int Id { get; set; }

        public bool Marked { get; set; }

        public double Weight { get; set; }

        public float Small { get; set; }

        /// <summary>Kept as <c>real</c>.</summary>
        public decimal Lesser { get; set; }

        /// <summary>Kept as <c>real</c>.</summary>
        public decimal Vast { get; set; }

        public decimal Limit { get; set; }

        public decimal Stored { get; set; }

        public decimal Divisor { get; set; }

        public int Whole { get; set; }

        public double Negative { get; set; }

        public int Big { get; set; }

        public double Huge { get; set; }

        public string Text { get; set; } = "";

        public int Day { get; set; }

        public decimal Low { get; set; }

        public decimal High { get; set; }

        public decimal[] Numbers { get; set; } = [3m, 8m];

        public DecimalRange Prices { get; set; } = DecimalRange.CreateFinite(0m, 100m, true, true);

        public DecimalSet Set { get; set; } = DecimalSet.From([2.5m, 3m]);

        /// <summary>A quotient in the views, and in the virtual column.</summary>
        public decimal Ratio { get; set; }
    }

    /// <summary>What <see cref="Forms"/> asks: a document, a big integer, arrays and patterns.</summary>
    public sealed class Odd
    {
        public int Id { get; set; }

        public float Small { get; set; }

        public decimal A { get; set; }

        public decimal B { get; set; }

        /// <summary>An index, -1 in a row that is excluded.</summary>
        public int At { get; set; }

        public System.Numerics.BigInteger Many { get; set; }

        /// <summary>Kept as <c>real</c>.</summary>
        public decimal Lesser { get; set; }

        /// <summary>Kept as <c>real</c>.</summary>
        public decimal? Maybe { get; set; }

        public decimal Vast { get; set; }

        public string Text { get; set; } = "5";

        public string Pattern { get; set; } = "5%";

        public string[] Patterns { get; set; } = [];

        public decimal[] Numbers { get; set; } = [2.5m];

        public int[] Integers { get; set; } = [];

        public double[] Doubles { get; set; } = [];

        public float[] Floats { get; set; } = [];

        public DecimalRange Prices { get; set; } = DecimalRange.CreateFinite(0m, 100m, true, true);

        public Guid Key { get; set; }

        public DateOnly On { get; set; }

        public TimeOnly From { get; set; }

        public DateTime When { get; set; } = DateTime.UnixEpoch;

        public TimeSpan Span { get; set; }

        public byte[] Bytes { get; set; } = [];

        public Int32Range Whole { get; set; } = Int32Range.Empty;

        public DecimalSet Set { get; set; } = DecimalSet.Empty;

        public RangeSet<Int32Range, int> Several { get; set; } = RangeSet<Int32Range, int>.Empty;

        public Paper Doc { get; set; } = new();
    }

    /// <summary>A JSON document.</summary>
    public sealed class Paper
    {
        /// <summary><c>numeric(10,2)</c>, which nothing holds the document to.</summary>
        public decimal Price { get; set; }

        public decimal Plain { get; set; }

        public double Exact { get; set; }

        public int Number { get; set; }

        public string Text { get; set; } = "";

        public DateOnly Day { get; set; }

        public Int32Range Whole { get; set; } = Int32Range.Empty;

        public Int64Range Long { get; set; } = Int64Range.Empty;
    }

    public class OddContext(DbContextOptions options) : DbContext(options)
    {
        public DbSet<Odd> Odds => Set<Odd>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Odd>(odd =>
            {
                odd.Property(o => o.Id).ValueGeneratedNever();
                odd.Property(o => o.Lesser).HasConversion<float>();
                odd.Property(o => o.Maybe).HasConversion<float?>();
                odd.OwnsOne(o => o.Doc, doc =>
                {
                    doc.ToJson();
                    doc.Property(d => d.Price).HasPrecision(10, 2);
                });
            });
    }

    /// <summary>Twelve rows as <see cref="Rows"/>.</summary>
    public static IEnumerable<Odd> Odds()
    {
        for (var id = 1; id <= 12; id++)
        {
            var bad = id % 3 == 0;
            yield return new Odd
            {
                Id = id, Small = bad ? 500.5f : 2.5f, A = 2.5m, B = 3m, At = bad ? -1 : 1, Maybe = id % 2 == 0 ? 2.5m : null, Many = bad ? System.Numerics.BigInteger.Pow(10, 100_000) : 5, Lesser = 2.5m, Vast = bad ? 1e25m : 2m, Pattern = bad ? "5\\" : "5%", Patterns = bad ? ["5\\"] : ["5%"],
                Integers = bad ? [int.MaxValue, int.MaxValue] : [1, 2], Doubles = bad ? [double.MaxValue, double.MaxValue] : [1, 2.5], Floats = bad ? [float.MaxValue, float.MaxValue] : [1, 2],
                Doc = new Paper { Price = bad ? 1234567890123m : 2m, Plain = 2m, Exact = 2, Number = 2, Text = "x", Day = new DateOnly(2020, 1, 1), Whole = Int32Range.CreateFinite(1, bad ? int.MaxValue : 9, true, true), Long = Int64Range.CreateFinite(1, bad ? long.MaxValue : 9, true, true) }
            };
        }
    }

    /// <summary>What the items are read from: a table, or a query EF Core can or can't see.</summary>
    public enum Source { Table, View, Query, Function, TableNamingAView, VirtualColumn }

    /// <summary>Twelve rows, of which every third is excluded by every guard and raises in every second condition.</summary>
    public static IEnumerable<object> Rows()
    {
        for (var id = 1; id <= 12; id++)
        {
            var bad = id % 3 == 0;
            yield return new Item
            {
                Id = id, Weight = bad ? 500.5 : 2.5, Small = bad ? 500.5f : 2.5f, Lesser = bad ? 500.5m : 2.5m, Vast = bad ? 1e27m : 2m, Limit = bad ? 1m : 2.5m, Stored = id % 2 == 0 ? 2.5m : 3m, Divisor = bad ? 0m : 2m, Whole = bad ? 0 : 2,
                Negative = bad ? -4 : 4, Big = bad ? int.MaxValue : 5, Huge = bad ? 1e300 : 5, Text = bad ? "x" : "5", Day = bad ? 40 : 4, Low = bad ? 9m : 1m, High = bad ? 1m : 9m
            };
            yield return new Part { Id = id, ItemId = id, Value = 9m, Divisor = bad ? 0m : 1m };
        }
    }

    public const string Schema = """
        CREATE FUNCTION own(x numeric) RETURNS numeric LANGUAGE sql VOLATILE AS 'SELECT 1 / x';
        CREATE VIEW divided AS SELECT "Id", "Marked", "Weight", "Small", "Lesser", "Vast", "Limit", "Stored", "Divisor", "Whole", "Negative", "Big", "Huge", "Text", "Day", "Low", "High", "Numbers", "Prices", "Set", "Stored" / "Divisor" AS "Ratio" FROM "Items";
        CREATE FUNCTION parts_over(x numeric) RETURNS SETOF "Parts" LANGUAGE sql STABLE AS 'SELECT * FROM "Parts" WHERE "Value" / x > 1';
        CREATE FUNCTION all_items() RETURNS SETOF divided LANGUAGE sql STABLE AS 'SELECT * FROM divided';
        """;

    /// <param name="options">The provider and its server.</param>
    /// <param name="source">What the items are read from.</param>
    /// <param name="table">What <c>ToTable</c> names, where it is not <c>Items</c>.</param>
    public class ConditionContext(DbContextOptions options, Source source = Source.Table, string? table = null) : DbContext(options)
    {
        public (Source, string?) From => (source, table);

        public DbSet<Item> Items => Set<Item>();

        public DbSet<Part> Parts => Set<Part>();

        public static decimal Own(decimal value) => 1m / value;

        public IQueryable<Item> AllItems() => FromExpression(() => AllItems());

        /// <summary>The parts whose value is more than <paramref name="divisor"/>; it divides by it.</summary>
        public IQueryable<Part> PartsOver(decimal divisor) => FromExpression(() => PartsOver(divisor));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasDbFunction(() => Own(default)).HasName("own");
            modelBuilder.HasDbFunction(typeof(ConditionContext).GetMethod(nameof(PartsOver))!).HasName("parts_over");
            modelBuilder.Entity<Part>().Property(p => p.Id).ValueGeneratedNever();
            modelBuilder.Entity<Item>(item =>
            {
                item.Property(i => i.Id).ValueGeneratedNever();
                item.Property(i => i.Lesser).HasConversion<float>();
                item.Property(i => i.Vast).HasConversion<float>();
                if (table is not null) item.ToTable(table);
                switch (source)
                {
                    case Source.View:             item.ToView("divided"); break;
                    case Source.Query:            item.ToSqlQuery("SELECT * FROM divided"); break;
                    case Source.TableNamingAView: item.ToTable("divided"); break;
                    case Source.VirtualColumn:    item.ToTable("computed").Property(i => i.Ratio).HasComputedColumnSql("\"Stored\" / \"Divisor\"", stored: false); break;
                    case Source.Function:
                        modelBuilder.HasDbFunction(typeof(ConditionContext).GetMethod(nameof(AllItems))!).HasName("all_items");
                        item.ToFunction("all_items");
                        break;
                }
            });
        }
    }

    /// <summary>One model for each source.</summary>
    public sealed class BySource : Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime) => (context.GetType(), (context as ConditionContext)?.From, designTime);
    }
}
