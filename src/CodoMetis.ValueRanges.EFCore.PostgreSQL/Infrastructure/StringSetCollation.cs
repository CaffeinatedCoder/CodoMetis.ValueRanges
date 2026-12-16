using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.EntityFrameworkCore.Metadata.Conventions.Infrastructure;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Infrastructure;

/// <summary>
/// A string set column compares its elements as memory does only under a collation that compares bytes (#483).
/// </summary>
/// <remarks>
/// <para>
/// <c>@&gt;</c>, <c>&lt;@</c>, <c>&amp;&amp;</c>, <c>=</c> and <c>array_remove</c> compare <c>text</c> elements with the
/// column's collation. Under a nondeterministic one, <c>A</c> equals <c>a</c>: on a case-insensitive column
/// <c>Contains("a")</c> is true for <c>{A}</c>, and <c>ExecuteUpdate</c> with <c>Remove("a")</c> stored <c>{}</c>,
/// where memory compares ordinally and keeps <c>{A}</c>. A deterministic collation breaks every tie by the bytes, so
/// it agrees; but a name doesn't say which kind it is, so only the byte-order collations PostgreSQL ships are allowed.
/// </para>
/// <para>
/// Writing <c>COLLATE "C"</c> into the operators instead was measured and rejected: the GIN index carries the
/// column's collation, and an operand collated otherwise turns every indexed <c>@&gt;</c> into a sequential scan,
/// on an ordinary <c>en_US</c> column too (PostgreSQL 16 and 18).
/// </para>
/// </remarks>
internal static class StringSetCollation
{
    /// <summary>The collations that order and compare text by its bytes, the database default among them.</summary>
    private static readonly HashSet<string> ByteOrder = ["C", "POSIX", "ucs_basic", "pg_c_utf8", "default"];

    public static bool ComparesBytes(string collation) => ByteOrder.Contains(collation);

    /// <summary><see cref="StringSet"/> and <see cref="StringSet{TElement}"/>, the set types over <c>text</c>.</summary>
    public static bool IsStringSet(Type type)
        => type == typeof(StringSet) || type is { IsGenericType: true } && type.GetGenericTypeDefinition() == typeof(StringSet<>);

    /// <summary>
    /// The annotation on a property whose collation may not compare bytes, naming it, for the query guard (#507). The
    /// read-optimized model a query runs on drops collations, which only migrations need.
    /// </summary>
    public const string ElementAnnotation = "CodoMetis:ValueRanges:Collation";

    /// <summary>The collation <see cref="ElementAnnotation"/> names on a property, or <see langword="null"/>.</summary>
    public static string? OfElement(IReadOnlyProperty property) => property.FindAnnotation(ElementAnnotation)?.Value as string;

    /// <summary>
    /// The collation a store type declares, <c>text COLLATE "ci"</c> as <c>HasColumnType</c> may write it, or
    /// <see langword="null"/>. A name qualified with <c>pg_catalog</c> gives its last part, as <see cref="ComparesBytes"/> knows it; any other
    /// schema stays in the name.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>UseCollation</c> is not the only way to give a column a collation: a column type that says <c>COLLATE</c> is
    /// written as it is, into the table's DDL and into the column definition list Npgsql writes for a JSON column it
    /// reads with <c>jsonb_to_recordset(…) AS ("Name" text COLLATE "ci")</c>, and the column compares under it (#905).
    /// </para>
    /// <para>
    /// It reads the name as PostgreSQL does (#913): a comment or no space at all may stand between the keyword and the
    /// name (<c>COLLATE"ci"</c>, <c>COLLATE /* x */ "ci"</c>), an unquoted name folds to lower case (<c>UCS_BASIC</c>
    /// is <c>ucs_basic</c>), and <c>U&amp;"…"</c> spells a name with Unicode escapes. Where the keyword stands and no
    /// name can be read after it, the store type itself comes back: no byte-order collation has that name, so the value
    /// is refused, and the message quotes what was not understood.
    /// </para>
    /// </remarks>
    public static string? OfStoreType(string? storeType)
    {
        if (storeType is null) return null;

        // Only a COLLATE outside parentheses is the column's: one inside a CHECK or a DEFAULT expression collates that
        // expression (#928). A second one is not what this reads, so it fails closed.
        string? found = null;
        var depth = 0;
        for (var at = 0; at < storeType.Length;)
        {
            if (Skipped(storeType, ref at)) continue;

            switch (storeType[at])
            {
                case '(': depth++; at++; continue;
                case ')': depth--; at++; continue;
            }

            if (IsIdentifierStart(storeType[at]) && !IsUnicodeQuote(storeType, at))
            {
                var start = at;
                while (at < storeType.Length && IsIdentifierPart(storeType[at])) at++;
                if (depth != 0 || !string.Equals(storeType[start..at], "COLLATE", StringComparison.OrdinalIgnoreCase)) continue;
                if (found is not null || QualifiedName(storeType, ref at) is not { } name) return storeType;
                found = name;
                continue;
            }

            if (Name(storeType, ref at) is null) at++;
        }

        return found;
    }

    /// <summary>
    /// A name with an optional schema. <c>pg_catalog."C"</c> gives its last part, as <see cref="ComparesBytes"/> knows it;
    /// any other schema stays in it, so a collation of its own named <c>"C"</c> is not taken for the built-in one (#928).
    /// <see langword="null"/> if no name follows.
    /// </summary>
    private static string? QualifiedName(string text, ref int at)
    {
        SkipBlank(text, ref at);
        var parts = new List<string>();
        for (var name = Name(text, ref at); name is not null; name = Name(text, ref at))
        {
            parts.Add(name);
            SkipBlank(text, ref at);
            if (at >= text.Length || text[at] != '.') break;
            at++;
            SkipBlank(text, ref at);
        }

        // U&"…" UESCAPE '!' names its own escape character, which this does not read.
        SkipBlank(text, ref at);
        if (parts.Count == 0 || NextWordIs(text, at, "UESCAPE")) return null;
        return parts.Count == 1 || parts is [.., "pg_catalog", _] ? parts[^1] : string.Join('.', parts);
    }

    /// <summary>A quoted name, a <c>U&amp;"…"</c> one or an unquoted one folded to lower case; <see langword="null"/> if none stands at <paramref name="at"/>.</summary>
    private static string? Name(string text, ref int at)
    {
        if (at >= text.Length) return null;
        if (text[at] == '"') return Quoted(text, ref at);
        if (IsUnicodeQuote(text, at))
        {
            at += 2;
            return Quoted(text, ref at) is { } escaped ? Unescaped(escaped) : null;
        }

        if (!IsIdentifierStart(text[at])) return null;
        var start = at;
        while (at < text.Length && IsIdentifierPart(text[at])) at++;
        return FoldedToLowerCase(text[start..at]);
    }

    private static string? Quoted(string text, ref int at)
    {
        var name = new System.Text.StringBuilder();
        for (at++; at < text.Length; at++)
        {
            if (text[at] != '"') { name.Append(text[at]); continue; }
            if (at + 1 < text.Length && text[at + 1] == '"') { name.Append('"'); at++; continue; }
            at++;
            return name.ToString();
        }

        return null;
    }

    /// <summary>The escapes of a <c>U&amp;"…"</c> name: <c>\XXXX</c>, <c>\+XXXXXX</c> and <c>\\</c>; <see langword="null"/> for any other.</summary>
    private static string? Unescaped(string escaped)
    {
        var name = new System.Text.StringBuilder();
        for (var i = 0; i < escaped.Length; i++)
        {
            if (escaped[i] != '\\') { name.Append(escaped[i]); continue; }
            if (i + 1 < escaped.Length && escaped[i + 1] == '\\') { name.Append('\\'); i++; continue; }

            var (digits, from) = i + 1 < escaped.Length && escaped[i + 1] == '+' ? (6, i + 2) : (4, i + 1);
            if (from + digits > escaped.Length
             || !int.TryParse(escaped.AsSpan(from, digits), System.Globalization.NumberStyles.AllowHexSpecifier, System.Globalization.CultureInfo.InvariantCulture, out var code)
             || code > 0x10FFFF || code is >= 0xD800 and <= 0xDFFF)
                return null;

            name.Append(char.ConvertFromUtf32(code));
            i = from + digits - 1;
        }

        return name.ToString();
    }

    /// <summary>
    /// Skips one stretch of white space, a comment or a string literal, whether it did: a standard one, an <c>E'…'</c>
    /// one, whose backslash escapes a quote, and a dollar-quoted one, <c>$$…$$</c> or <c>$tag$…$tag$</c> (#928).
    /// </summary>
    private static bool Skipped(string text, ref int at)
    {
        var start = at;
        SkipBlank(text, ref at);
        if (at >= text.Length) return at > start;

        if (text[at] is 'E' or 'e' && at + 1 < text.Length && text[at + 1] == '\'' && (at == 0 || !IsIdentifierPart(text[at - 1])))
        {
            for (at += 2; at < text.Length; at++)
            {
                if (text[at] == '\\') { at++; continue; }
                if (text[at] != '\'') continue;
                if (at + 1 < text.Length && text[at + 1] == '\'') { at++; continue; }
                at++;
                break;
            }
        }
        else if (text[at] == '\'')
        {
            for (at++; at < text.Length; at++)
                if (text[at] == '\'')
                {
                    if (at + 1 < text.Length && text[at + 1] == '\'') { at++; continue; }
                    at++;
                    break;
                }
        }
        else if (text[at] == '$' && DollarTag(text, at) is { } tag)
        {
            var end = text.IndexOf(tag, at + tag.Length, StringComparison.Ordinal);
            at = end < 0 ? text.Length : end + tag.Length;
        }

        return at > start;
    }

    /// <summary>The opening tag of a dollar-quoted string at <paramref name="at"/>, <c>$$</c> or <c>$tag$</c>, or <see langword="null"/>.</summary>
    private static string? DollarTag(string text, int at)
    {
        var end = at + 1;
        if (end < text.Length && text[end] != '$' && !(IsIdentifierStart(text[end]))) return null;
        while (end < text.Length && text[end] != '$' && IsIdentifierPart(text[end]) && text[end] != '$') end++;
        return end < text.Length && text[end] == '$' ? text[at..(end + 1)] : null;
    }

    /// <summary>Skips white space, <c>--</c> comments and <c>/* */</c> comments, which nest in PostgreSQL.</summary>
    private static void SkipBlank(string text, ref int at)
    {
        while (at < text.Length)
        {
            if (char.IsWhiteSpace(text[at])) { at++; continue; }
            if (text[at] == '-' && at + 1 < text.Length && text[at + 1] == '-')
            {
                while (at < text.Length && text[at] is not ('\n' or '\r')) at++;
                continue;
            }

            if (text[at] == '/' && at + 1 < text.Length && text[at + 1] == '*')
            {
                var depth = 0;
                while (at < text.Length)
                {
                    if (text[at] == '/' && at + 1 < text.Length && text[at + 1] == '*') { depth++; at += 2; continue; }
                    if (text[at] == '*' && at + 1 < text.Length && text[at + 1] == '/') { depth--; at += 2; if (depth == 0) break; continue; }
                    at++;
                }

                continue;
            }

            return;
        }
    }

    private static bool NextWordIs(string text, int at, string word)
        => at + word.Length <= text.Length
        && string.Compare(text, at, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) == 0
        && (at + word.Length == text.Length || !IsIdentifierPart(text[at + word.Length]));

    private static bool IsUnicodeQuote(string text, int at)
        => at + 2 < text.Length && text[at] is 'U' or 'u' && text[at + 1] == '&' && text[at + 2] == '"';

    private static bool IsIdentifierStart(char c) => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or '_' || c >= '\u0080';

    private static bool IsIdentifierPart(char c) => IsIdentifierStart(c) || c is >= '0' and <= '9' or '$';

    /// <summary>PostgreSQL folds the ASCII letters of an unquoted name to lower case.</summary>
    private static string FoldedToLowerCase(string name)
        => string.Create(name.Length, name, static (span, source) =>
        {
            for (var i = 0; i < source.Length; i++)
                span[i] = source[i] is >= 'A' and <= 'Z' ? (char)(source[i] + 32) : source[i];
        });

    /// <summary>
    /// For a text column whose store type is not one of PostgreSQL's own text types, such as a domain over text, a
    /// collation name that stands for "unknown"; <see langword="null"/> for a built-in one or none (#914). A domain's
    /// collation is in the database, not in the model, so the guard can't read it and refuses rather than guess.
    /// </summary>
    /// <remarks>
    /// The type name is read with the tokenizer <see cref="OfStoreType"/> uses, so a comment, a line break, a quoted
    /// name or a column constraint after the name (<c>text /* x */ COLLATE "C"</c>, <c>"text"</c>, <c>text DEFAULT
    /// 'x'</c>) is the type <c>text</c>, as PostgreSQL reads it. A column type that declares a byte-order collation
    /// compares bytes whatever its type's own collation is.
    /// </remarks>
    public static string? UnknownTextType(string? storeType, string? column = null, bool json = false)
    {
        if (storeType is null) return null;
        if (OfStoreType(storeType) is { } declared && ComparesBytes(declared)) return null;
        return TypeName(storeType) is { } name && (BuiltInText.Contains(name) || ExtensionText.Contains(name[(name.LastIndexOf('.') + 1)..]))
            ? null
            : UnknownTextTypeMarker + storeType + "\0" + column + "\0" + (json ? "json" : "");
    }

    /// <summary>Whether a store type, or an array of it, is one of PostgreSQL's text types that have a collation; <c>true</c> where none is known.</summary>
    public static bool IsTextType(string? storeType) => storeType is null || TypeName(storeType) is { } name && CollatedText.Contains(name);

    /// <summary>The extension types Npgsql maps a string to, which an extension installs in a schema of its choosing.</summary>
    private static readonly HashSet<string> ExtensionText = ["citext", "ltree", "lquery", "ltxtquery"];

    /// <summary>
    /// The name of the type a store type begins with, its words joined by one space, a schema other than
    /// <c>pg_catalog</c> kept (<c>character varying</c>, <c>public.ci_text</c>); <see langword="null"/> where none
    /// can be read. It ends at a type modifier, <c>(</c> or <c>[</c>, and at the first word of a column constraint.
    /// </summary>
    internal static string? TypeName(string storeType)
    {
        var words = new List<string>();
        var at = 0;
        while (true)
        {
            SkipBlank(storeType, ref at);
            if (at >= storeType.Length || !(storeType[at] == '"' || IsIdentifierStart(storeType[at]))) break;
            if (ConstraintWords.Any(word => NextWordIs(storeType, at, word))) break;
            if (QualifiedName(storeType, ref at) is not { } word) return null;
            words.Add(word);
        }

        return words.Count == 0 ? null : string.Join(' ', words);
    }

    /// <summary>The words that end a type name in a column definition: its collation, its constraints, <c>ARRAY</c>.</summary>
    private static readonly string[] ConstraintWords =
    [
        "COLLATE", "CONSTRAINT", "NOT", "NULL", "CHECK", "DEFAULT", "GENERATED", "UNIQUE", "PRIMARY", "REFERENCES",
        "DEFERRABLE", "INITIALLY", "COMPRESSION", "STORAGE", "ARRAY"
    ];

    /// <summary>
    /// The store type, the column and whether it is read from a JSON document, as <see cref="UnknownTextType"/> recorded them, or <see langword="null"/> for a collation
    /// name.
    /// </summary>
    public static (string StoreType, string? Column, bool Json)? OfUnknownTextType(string collation)
    {
        if (!collation.StartsWith(UnknownTextTypeMarker, StringComparison.Ordinal)) return null;
        var parts = collation[UnknownTextTypeMarker.Length..].Split('\0');
        return (parts[0], parts.Length > 1 && parts[1].Length > 0 ? parts[1] : null, parts.Length > 2 && parts[2] == "json");
    }

    // No collation can be named with a NUL character, so the marker never meets a real one.
    private const string UnknownTextTypeMarker = "\0type:";

    // PostgreSQL's own text types, whose collation the model or the default gives, and the built-in or common extension
    // types Npgsql maps a string to that carry no collation at all. Anything else is a domain or a type of its own.
    private static readonly HashSet<string> CollatedText =
    [
        "text", "character varying", "varchar", "character", "char", "bpchar", "citext", "name",
        "char varying", "national character", "national character varying", "national char", "national char varying",
        "nchar", "nchar varying"
    ];

    private static readonly HashSet<string> BuiltInText =
    [
        .. CollatedText,
        "json", "jsonb", "jsonpath", "xml", "uuid", "inet", "cidr", "macaddr", "macaddr8", "bit", "bit varying", "varbit",
        "tsvector", "tsquery", "ltree", "lquery", "ltxtquery", "regconfig"
    ];

    public static string Remedy
        => "Remove the collation, or use \"C\" (docs/efcore.md#store-a-value-set-in-an-array-column).";

    /// <summary>The remedy where the collation came from the column type, which a string set's mapping takes as text[] only (#915).</summary>
    public static string ColumnTypeRemedy
        => "Take the COLLATE clause out of the column type, HasColumnType(\"text[]\"), and use UseCollation(\"C\") if the column "
         + "needs a collation (docs/efcore.md#store-a-value-set-in-an-array-column).";
}

/// <summary>Adds <see cref="StringSetCollationConvention"/>, beside whatever other plugins add.</summary>
internal sealed class ValueRangesConventionSetPlugin : IConventionSetPlugin
{
    /// <inheritdoc />
    public ConventionSet ModifyConventions(ConventionSet conventionSet)
    {
        conventionSet.ModelFinalizingConventions.Add(new StringSetCollationConvention());
        return conventionSet;
    }
}

/// <summary>
/// Rejects, when the model is built, a string set column configured with a collation that may not compare bytes
/// (<see cref="StringSetCollation"/>). A compiled model is checked when it is generated.
/// </summary>
internal sealed class StringSetCollationConvention : IModelFinalizingConvention
{
    /// <inheritdoc />
    public void ProcessModelFinalizing(IConventionModelBuilder modelBuilder, IConventionContext<IConventionModelBuilder> context)
    {
        foreach (var entityType in modelBuilder.Metadata.GetEntityTypes())
            Check(entityType);
    }

    /// <summary>Whether <paramref name="columnType"/> names an enum type the model declares.</summary>
    private static bool IsDeclaredEnum(IReadOnlyModel model, string? columnType)
        => columnType is not null
        && StringSetCollation.TypeName(columnType) is { } name
        // An unqualified name only where the enum is declared without a schema: one in another schema is found through
        // the search path, which the model doesn't know.
        && model.GetPostgresEnums().Any(declared => declared.Schema is null && name == declared.Name || name == $"{declared.Schema ?? "public"}.{declared.Name}");

    private static void Check(IConventionTypeBase type)
    {
        // Inside a JSON document a set is its literal, which no collation reads.
        if (type.IsMappedToJson()) return;

        foreach (var property in type.GetDeclaredProperties())
        {
            // UseCollation, or a column type that declares one, HasColumnType("text COLLATE \"ci\"") (#905).
            if ((property.GetCollation() ?? StringSetCollation.OfStoreType(property.GetColumnType())) is not { } collation)
            {
                // A PostgreSQL enum the model declares, HasPostgresEnum or MapEnum, carries no collation: compared with a
                // string set it is cast to text, which takes the database default. Named so, the guard doesn't take its
                // type for a domain over text, whose collation it can't see (the review of PR #874).
                if (!StringSetCollation.IsStringSet(property.ClrType) && IsDeclaredEnum(type.Model, property.GetColumnType()))
                    property.Builder.HasAnnotation(StringSetCollation.ElementAnnotation, "default");
                continue;
            }

            // A value from this column compared with a string set compares under its collation too, and the query
            // guard has only the read-optimized model, which keeps no collation (#507). A byte-order one is named as
            // well: it overrides a domain's own, UseCollation("C") on a column of a domain the guard would refuse (#914).
            if (!StringSetCollation.IsStringSet(property.ClrType))
            {
                property.Builder.HasAnnotation(StringSetCollation.ElementAnnotation, collation);
                continue;
            }

            if (StringSetCollation.ComparesBytes(collation))
                continue;

            // A collation the column type declares can't be changed to "C" there: Npgsql maps a string set to text[]
            // only, not to text[] COLLATE "C" (#915).
            var declared = property.GetCollation() is null;
            throw new InvalidOperationException(
                $"'{type.DisplayName()}.{property.Name}' is a {property.ClrType.ShortDisplayName()} column with the collation "
              + $"'{collation}'" + (declared ? $", which its column type '{property.GetColumnType()}' declares" : "") + ". "
              + "A string set compares its elements ordinally in memory, and the database compares them "
              + "with the column's collation: under a case- or accent-insensitive one, Contains, the subset operators, == "
              + "and Remove would answer differently, and Remove in ExecuteUpdate would delete elements memory keeps. "
              + (declared ? StringSetCollation.ColumnTypeRemedy : StringSetCollation.Remedy));
        }

        foreach (var complexProperty in type.GetDeclaredComplexProperties())
            Check(complexProperty.ComplexType);
    }
}
