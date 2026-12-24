using System.Data;
using System.Data.Common;
using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore.Storage;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// The mapping of a part of a bound that is the bound itself under another .NET type, <c>DateTimeOffset.UtcDateTime</c>:
/// Npgsql's mapping of that type and store type for every literal, parameter and read, but not its class (#1081).
/// </summary>
/// <remarks>
/// Npgsql refuses to compare or assign a <c>timestamp with time zone</c> and a <c>timestamp without time zone</c> when both
/// carry its own mappings, on a plain column too. 10.7.0 handed this part on with the bound's mapping, which is this
/// library's, so <c>UpperBound()!.Value.UtcDateTime &gt; r.At</c> and an <c>ExecuteUpdate</c> of it into a <c>timestamp</c>
/// column ran, converting in the session's time zone as PostgreSQL does, and gave memory's answer in a UTC session. This
/// keeps that, while a captured UTC <see cref="DateTime"/> compared with it is still bound as Npgsql binds one.
/// </remarks>
internal sealed class SessionZoneTimestampMapping : RelationalTypeMapping
{
    private readonly RelationalTypeMapping _provider;

    /// <summary>Whether it types a clock time Npgsql declares as a moment: a value compared with it is sent by its ticks, whatever its kind (#1055).</summary>
    internal bool OfAClockTime { get; }

    public SessionZoneTimestampMapping(RelationalTypeMapping provider, bool ofAClockTime = false)
        : this(new RelationalTypeMappingParameters(new CoreTypeMappingParameters(provider.ClrType, provider.Converter), provider.StoreType, StoreTypePostfix.None, provider.DbType), provider, ofAClockTime)
    {
    }

    private SessionZoneTimestampMapping(RelationalTypeMappingParameters parameters, RelationalTypeMapping provider, bool ofAClockTime) : base(parameters)
        => (_provider, OfAClockTime) = (provider, ofAClockTime);

    /// <summary>Npgsql's mapping of the type and store type; a column's, with its converter, where a value read of that column has the part (#1055).</summary>
    internal RelationalTypeMapping Provider => _provider;

    /// <inheritdoc />
    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters) => new SessionZoneTimestampMapping(parameters, _provider, OfAClockTime);

    /// <inheritdoc />
    protected override string GenerateNonNullSqlLiteral(object value) => _provider.GenerateProviderValueSqlLiteral(OfItsKind(value));

    /// <inheritdoc />
    public override DbParameter CreateParameter(DbCommand command, string name, object? value, bool? nullable = null, ParameterDirection direction = ParameterDirection.Input)
        // Npgsql refuses a Utc DateTime for a timestamp. 10.7.0 sent its ticks, as the library's mapping of a bound does (#1055).
        => _provider.CreateParameter(command, name, OfItsKind(value), nullable, direction);

    /// <summary>A <see cref="DateTime"/> of the kind Npgsql writes in the store type; the ticks are the value.</summary>
    private object? OfItsKind(object? value)
        => value is not DateTime time                                                         ? value
         : _provider.StoreType.StartsWith("timestamp without", StringComparison.Ordinal) ? time.Kind == DateTimeKind.Utc ? DateTime.SpecifyKind(time, DateTimeKind.Unspecified) : time
         // Under the legacy timestamp behaviour Npgsql takes any other for local time (#1055).
         : !OfAClockTime || time.Kind == DateTimeKind.Utc || TimestampAtUtc.Legacy ? time : DateTime.SpecifyKind(time, DateTimeKind.Utc);

    /// <inheritdoc />
    public override MethodInfo GetDataReaderMethod() => _provider.GetDataReaderMethod();

    /// <inheritdoc />
    public override Expression CustomizeDataReaderExpression(Expression expression)
    {
        var read = _provider.CustomizeDataReaderExpression(expression);
        return !TimestampAtUtc.Legacy && !OfAClockTime && read.Type == typeof(DateTime) && _provider.StoreType.StartsWith("timestamp with ", StringComparison.Ordinal) ? Expression.Call(InUtcMethod, read) : read;
    }

    private static readonly MethodInfo InUtcMethod = typeof(SessionZoneTimestampMapping).GetMethod(nameof(InUtc), BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>
    /// A <c>timestamptz</c> as it is read. Npgsql gives every one <see cref="DateTimeKind.Utc"/> but the infinities, which it reads as the first and the last <see cref="DateTime"/> of
    /// no kind: a conversion to a <see cref="DateTimeOffset"/> took those for local time and threw (#1055).
    /// </summary>
    private static DateTime InUtc(DateTime value) => value.Kind == DateTimeKind.Unspecified && (value == DateTime.MinValue || value == DateTime.MaxValue) ? DateTime.SpecifyKind(value, DateTimeKind.Utc) : value;
}
