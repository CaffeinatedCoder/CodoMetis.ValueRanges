using System.Text.Json.Serialization;
using CodoMetis.ValueRanges.Serialization;

namespace CodoMetis.ValueRanges.Core;

/// <summary>
/// Names the range set type of a range type: <c>Int32Range</c> produces <c>Int32RangeSet</c>,
/// <c>DateRange</c> produces <c>DateRangeSet</c>.
/// </summary>
/// <remarks>
/// <para>
/// It has no members. Every range type implements it beside <see cref="IRangeFactory{TRange,T}"/>,
/// and the operations whose result is a set (<c>Union</c> and <c>Except</c> of two ranges) take
/// their receiver as this interface, because that is where C# can read the set type from:
/// <c>a.Union(b)</c> on two <c>DateRange</c>s returns a <c>DateRangeSet</c> with no type argument
/// written.
/// </para>
/// <para>
/// Code that is generic over a range and needs its set adds a third type parameter and this
/// constraint, and builds the set through <see cref="IRangeSetFactory{TSet,TRange,T}"/>:
/// <c>TSet.From(ranges)</c>.
/// </para>
/// <para>
/// A value declared as this interface is a range, and serializes as one: like the other range
/// interfaces it writes through the runtime type and refuses a read.
/// </para>
/// </remarks>
/// <typeparam name="TRange">The concrete range type.</typeparam>
/// <typeparam name="T">The element type of the range.</typeparam>
/// <typeparam name="TSet">The range set type of <typeparamref name="TRange"/>.</typeparam>
[JsonConverter(typeof(InterfaceDeclaredJsonConverter))]
public interface IRangeSetProducer<TRange, T, TSet>
    where TRange : IRangeFactory<TRange, T>, IRange<T>, IRangeSetProducer<TRange, T, TSet>
    where TSet : IRangeSetFactory<TSet, TRange, T>, IRangeSet<TRange, T>
    where T : struct, IComparable<T>, IEquatable<T>;
