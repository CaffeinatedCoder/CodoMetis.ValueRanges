using System.Collections;
using System.Data.Common;
using System.Linq.Expressions;
using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Npgsql;
using Npgsql.EntityFrameworkCore.PostgreSQL.Storage.Internal.Mapping;
using NpgsqlTypes;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Storage;

/// <summary>
/// Maps a range set type to its PostgreSQL multirange column
/// (e.g. <c>datemultirange</c>), converting through an <see cref="NpgsqlRange{T}"/> array
/// at the provider boundary. Reads re-normalize through the set type's <c>From</c>,
/// so the set invariant holds regardless of what the database returns.
/// </summary>
/// <typeparam name="TSet">The range set type, e.g. <c>DateRangeSet</c>.</typeparam>
/// <typeparam name="TRange">The range type the set is composed of.</typeparam>
/// <typeparam name="T">The element type of the ranges.</typeparam>
internal sealed class ValueRangeSetTypeMapping<TSet, TRange, T> : RelationalTypeMapping, IStoreTextMapping<TSet>, INpgsqlRangeTypeMapping
    where TSet : class, IRangeSetFactory<TSet, TRange, T>, IRangeSet<TRange, T>
    where TRange : class, IRangeFactory<TRange, T>, IRange<T>
    where T : struct, IComparable<T>, IEquatable<T>
{
    private readonly Func<T, T>?       _toStore;
    private readonly Func<T, string?>? _infinityText;

    /// <param name="storeType">The PostgreSQL type, e.g. <c>tsrange</c>.</param>
    /// <param name="toStore">A bound as the store holds it — see <see cref="RangeTypeDefinition{TRange,T,TSet}"/>.</param>
    /// <param name="infinityText"><c>-infinity</c> / <c>infinity</c> for a bound Npgsql maps to it.</param>
    internal ValueRangeSetTypeMapping(string storeType, Func<T, T>? toStore, Func<T, string?>? infinityText)
        : base(new RelationalTypeMappingParameters(
                   new CoreTypeMappingParameters(
                       typeof(TSet),
                       new ValueConverter<TSet, NpgsqlRange<T>[]>(
                           model => RangeProviderConversion.ToProvider(model, toStore),
                           provider => RangeProviderConversion.SetFromProvider<TSet, TRange, T>(provider)),
                       new ImmutableValueComparer<TSet>(),
                       new ImmutableValueComparer<TSet>(),
                       jsonValueReaderWriter: LiteralJsonValueReaderWriter<TSet>.Instance),
                   storeType))
    {
        _toStore      = toStore;
        _infinityText = infinityText;
    }

    private ValueRangeSetTypeMapping(RelationalTypeMappingParameters parameters, Func<T, T>? toStore, Func<T, string?>? infinityText)
        : base(parameters)
    {
        _toStore      = toStore;
        _infinityText = infinityText;
    }

    /// <inheritdoc />
    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters)
        => new ValueRangeSetTypeMapping<TSet, TRange, T>(parameters, _toStore, _infinityText);

    /// <summary>
    /// The same column mapped as the provider's own type, an <see cref="NpgsqlRange{T}"/> array with no
    /// converter: what a migration snapshot records the property as (#561). An array is compared and
    /// copied element by element, where EF Core's default for an array is the reference.
    /// </summary>
    internal RelationalTypeMapping ForProviderType()
        => new ValueRangeSetTypeMapping<TSet, TRange, T>(
            new RelationalTypeMappingParameters(
                new CoreTypeMappingParameters(
                    typeof(NpgsqlRange<T>[]),
                    comparer: new ValueComparer<NpgsqlRange<T>[]>(
                        (left, right) => left == right || left != null && right != null && left.SequenceEqual(right),
                        ranges => ranges.Aggregate(0, (hash, range) => HashCode.Combine(hash, range.GetHashCode())),
                        ranges => ranges.ToArray())),
                StoreType),
            _toStore, _infinityText);

    /// <summary>The C# of a default value or a seed: the provider's array of ranges (#858); see <see cref="ValueRangeTypeMapping{TRange,T}"/>.</summary>
    public override Expression GenerateCodeLiteral(object value)
        => ProviderRangeCodeLiteral.Ranges(value switch
                                           {
                                               TSet model                => RangeProviderConversion.ToProvider(model, _toStore),
                                               NpgsqlRange<T>[] provider => provider,
                                               _ => throw new InvalidOperationException(
                                                        $"Cannot generate C# for a value of type '{value.GetType()}' in a '{StoreType}' column.")
                                           });

    /// <inheritdoc />
    protected override void ConfigureParameter(DbParameter parameter)
    {
        base.ConfigureParameter(parameter);

        if (parameter is not NpgsqlParameter npgsqlParameter) return;

        if (npgsqlParameter.Value is TSet model)
            npgsqlParameter.Value = RangeProviderConversion.ToProvider(model, _toStore);

        npgsqlParameter.DataTypeName = StoreType;
    }

    /// <inheritdoc />
    public override string GenerateSqlLiteral(object? value)
        => value is null ? $"NULL::{StoreType}" : base.GenerateSqlLiteral(value);

    /// <inheritdoc />
    protected override string GenerateNonNullSqlLiteral(object value)
    {
        // A range set prints PostgreSQL multirange literals itself, e.g. {[1,3],[5,7]}.
        var set = value switch
                  {
                      TSet model => model,
                      NpgsqlRange<T>[] provider => RangeProviderConversion.SetFromProvider<TSet, TRange, T>(provider),
                      _ => throw new InvalidOperationException(
                               $"Cannot generate a '{StoreType}' SQL literal for a value of type '{value.GetType()}'.")
                  };

        // The store text: the invariant literal, or for a temporal multirange the value as Npgsql
        // would bind it (see ValueRangeTypeMapping).
        // A year before 1 goes in PostgreSQL's era form, which only a literal needs (#626).
        return $"'{PostgresEra.Literal(FormatStoreText(set), StoreType)}'::{StoreType}";
    }

    /// <summary>
    /// The invariant literal, or for a temporal type the value as Npgsql would bind it: bounds
    /// truncated to the store's microsecond, the extremes as <c>infinity</c>, the range rebuilt so it
    /// collapses or merges as the server would (<see cref="RangeStoreText"/>).
    /// </summary>
    public string FormatStoreText(TSet value)
        => _toStore is null && _infinityText is null
               ? value.ToString(null, System.Globalization.CultureInfo.InvariantCulture)
               : RangeStoreText.Format<TSet, TRange, T>(value, _toStore ?? (static bound => bound), _infinityText ?? (static _ => null));

    /// <inheritdoc />
    public TSet ParseStoreText(string text)
        => TSet.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

    /// <inheritdoc />
    public Microsoft.EntityFrameworkCore.Storage.Json.JsonValueReaderWriter ProviderDocument(Microsoft.EntityFrameworkCore.Storage.Json.JsonValueReaderWriter<TSet> literal)
        => new ProviderLiteralJsonValueReaderWriter<TSet, NpgsqlRange<T>[]>(literal, (ValueConverter<TSet, NpgsqlRange<T>[]>)Converter!);

    // Npgsql 11 accepts a WITHOUT OVERLAPS key or a PERIOD foreign key only over a mapping that implements
    // INpgsqlRangeTypeMapping; it checks the mapping, not the store type name (#150). The comparer it asks for
    // orders key values in the update pipeline. Every range type and range set is already IComparable<T> in
    // PostgreSQL's order, so EF's default applies and none is supplied. Npgsql reads the interface nowhere else.
    IComparer? INpgsqlRangeTypeMapping.CreateCurrentValueComparer(Type clrType) => null;
}
