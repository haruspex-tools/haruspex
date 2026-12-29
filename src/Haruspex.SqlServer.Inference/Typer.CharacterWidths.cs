using System.Collections.Frozen;
using Haruspex.Collections;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// How long a string is that a function cuts, or changes, by characters: LEFT, RIGHT, SUBSTRING, STUFF, UPPER and LOWER. The
// server counts bytes or UTF-16 units and allows for the collation's widest character. Why, and why a length that isn't known
// is claimed as the widest in one place alone:
// docs/decisions/0243-a-string-cut-by-characters-is-as-long-as-its-collation-allows.md.
internal sealed partial class Typer
{
    /// <summary>
    /// A string whose length the width of a character decides, over <paramref name="text"/>: of that length where every width
    /// it may have gives the same. Where they differ it is unknown, since what cuts a value to this one's length (ISNULL, a set
    /// operation's column, SELECT … INTO) cuts it by the server's (observed:
    /// A_length_the_collation_decides_decides_what_isnull_keeps). One place cuts nothing: a column the statement itself sends
    /// (<see cref="IsSent"/>), which is claimed as long as the widest character makes it. So is one whose reader's claims don't
    /// depend on its length (<see cref="AnyLength"/>).
    /// </summary>
    /// <param name="call">The function's call.</param>
    /// <param name="text">The string it cuts.</param>
    /// <param name="widths">What is known of the width.</param>
    /// <param name="national">Whether the result is national.</param>
    /// <param name="length">The length each width gives.</param>
    /// <param name="because">Why it may be null.</param>
    /// <param name="scope">The scope it is read in.</param>
    private Value ByCharacters(TSqlFragment call, ScalarExpression text, CharacterWidths widths, bool national, Func<int, int> length, EquatableArray<IrNullReason> because, ReadScope scope)
    {
        var lengths = widths.Possible(national).Select(length).ToList();
        var longest = lengths.Max();
        var value = Typed(ScalarType.CharacterString(national, varying: true, longest), because, call);
        if (lengths.TrueForAll(l => l == longest) || ReferenceEquals(call, scope.LengthMoot))
            return value;
        return IsSent(call, scope)
            ? value with { ShortestLength = lengths.Min() }
            : NotModelled(call, $"its length depends on the collation of {Text(text)}, since SQL Server allows for that collation's widest character: it may be {lengths.Min()} or up to {longest}. " + (model.DefaultCollation is null
                ? "The source doesn't record the database's collation; the config file's \"collation\" says which."
                : "Which collation it has isn't known here; a COLLATE after the string says which."));
    }

    /// <summary>
    /// A string whose reader gives a value of the same type, as often NULL, whatever width its collation gives a character: as
    /// long as the widest makes it, where <see cref="ByCharacters"/> would else say it is unknown. The readers are an allow list:
    /// <c>LEN</c>, <c>DATALENGTH</c>, <c>CHARINDEX</c>, <c>PATINDEX</c>, <c>ASCII</c>, <c>UNICODE</c>, <c>ISDATE</c>,
    /// <c>ISNUMERIC</c>, <c>PARSE</c>, <c>TRY_PARSE</c>, and a conversion to a number, a bit, a date or time or a
    /// uniqueidentifier. The longest length is the safe one there: a longer string may lose digits as a decimal
    /// (<c>Conversions.Rounds</c>), which adds a reason to be NULL and takes none away (observed:
    /// What_reads_a_cut_string_for_a_number_or_a_date_is_of_one_type_under_every_collation).
    /// </summary>
    private Value AnyLength(ScalarExpression text, ReadScope scope) => Expression(text, scope.LengthMootAt(Strip(text)));

    /// <summary>
    /// The scope an expression reads a string of its own in, where only the length of what it gives depends on that string's, so
    /// that a reader of any length (<see cref="AnyLength"/>) may read through it: <c>NULLIF</c>, <c>+</c>, the trimming functions
    /// and the cuts by characters.
    /// </summary>
    private static ReadScope Through(TSqlFragment at, ScalarExpression text, ReadScope scope) =>
        ReferenceEquals(at, scope.LengthMoot) ? scope.LengthMootAt(Strip(text)) : scope;

    /// <summary>
    /// Whether an expression is directly a column the statement sends to whoever called it, as rows or in its <c>FOR JSON</c>
    /// text (<see cref="ReadScope.Sent"/>). DISTINCT, TOP and ORDER BY leave a column's type as it is.
    /// </summary>
    private static bool IsSent(TSqlFragment at, ReadScope scope) =>
        scope.Sent is { } query && ReferenceEquals(scope.Query, query)
        && query.SelectElements.Any(e => e is SelectScalarExpression scalar && ReferenceEquals(Strip(scalar.Expression), at));

    /// <summary>
    /// The width of a character of a string, by its collation. A column's is its own and a <c>COLLATE</c>'s the one it names.
    /// Any other expression has the database's or that of a string in it (observed:
    /// A_string_cut_by_characters_is_as_long_as_its_collation_s_widest_allow), so a width is known only where all of them give
    /// it. Which of them it is needn't be known.
    /// </summary>
    private CharacterWidths WidthsOf(ScalarExpression expression, ReadScope scope)
    {
        var text = expression;
        while (text is ParenthesisExpression { Collation: null } parenthesis)
            text = parenthesis.Expression;
        if (text is PrimaryExpression { Collation: { } collation } collated)
            return CollatedWidths(collated, collation.Value, scope);
        return text switch
        {
            ColumnReferenceExpression column => WidthsOf(column, scope),
            ScalarSubquery subquery => WidthsOf(subquery, scope),
            _ => WidthsWithin(text, scope),
        };
    }

    /// <summary>The widths of each subquery's one column, by where it is read.</summary>
    private readonly SubqueryWidths subqueryWidths = new();

    /// <summary>
    /// A subquery's: its one column's (observed: A_string_cut_by_characters_is_as_long_as_its_collation_s_widest_allow). Unknown for a
    /// <c>FOR</c> clause's text.
    /// </summary>
    private CharacterWidths WidthsOf(ScalarSubquery subquery, ReadScope scope) =>
        ForOf(subquery.QueryExpression) is not null ? CharacterWidths.Unknown
        : subqueryWidths.Of(subquery, scope) ?? Keep(subquery, scope, Nested(subquery.QueryExpression, scope));

    /// <summary>
    /// Keeps the widths of the one column of a subquery's row, giving them. What isn't a string is of the database's collation once
    /// converted to one.
    /// </summary>
    private CharacterWidths Keep(ScalarSubquery subquery, ReadScope scope, Row row)
    {
        var widths = row is not { Unlisted: null, Columns: [var only] } ? CharacterWidths.Unknown
            : TypeOf(only.Value) is { IsString: false } ? DatabaseWidths
            : only.Widths;
        subqueryWidths.Keep(subquery, scope, widths);
        return widths;
    }

    /// <summary>The widths every string an expression may give its collation from has, the database's among them.</summary>
    private CharacterWidths WidthsWithin(ScalarExpression text, ReadScope scope)
    {
        var finder = new CollationFinder(ofResult: true);
        text.Accept(finder);
        if (finder.HoldsQuery)
            return CharacterWidths.Unknown;

        // The * of COUNT(*) and a part of a date are written as columns and are none.
        var columns = finder.Columns.Where(c => c.ColumnType != ColumnType.Wildcard && !finder.DateParts.Contains(c));
        return finder.Collations.Select(NamedWidths).Concat(columns.Select(c => WidthsOf(c, scope))).Concat(finder.Subqueries.Select(s => WidthsOf(s, scope))).Aggregate(DatabaseWidths, (all, one) => all.Meet(one));
    }

    /// <summary>
    /// The widths of a string under a <c>COLLATE</c>: those of the collation it names. SQL Server ignores one over a national
    /// string that differs from the string's own only in <c>_UTF8</c>, so there a <c>varchar</c> made of the string is as wide
    /// as its own collation makes it. A width is then known only where both give it (observed:
    /// A_collate_that_changes_only_utf8_is_ignored_over_a_national_string).
    /// </summary>
    private CharacterWidths CollatedWidths(PrimaryExpression text, string collation, ReadScope scope)
    {
        var named = NamedWidths(collation);
        var name = string.Equals(collation, "DATABASE_DEFAULT", StringComparison.OrdinalIgnoreCase) ? model.DefaultCollation : collation;
        if (name is null || !CollationCatalogue.HasUtf8Counterpart(name) || TypeOf(Expression(text, scope)) is { IsNational: false })
            return named;
        var own = text switch
        {
            ParenthesisExpression parenthesis => WidthsOf(parenthesis.Expression, scope),
            ColumnReferenceExpression column => WidthsOf(column, scope),
            ScalarSubquery subquery => WidthsOf(subquery, scope),
            _ => WidthsWithin(text, scope),
        };
        return named with { InVarChar = named.Meet(own).InVarChar };
    }

    private CharacterWidths WidthsOf(ColumnReferenceExpression column, ReadScope scope) => binder.Resolve(column, scope.Bound) switch
    {
        TableColumn table => WidthsOf(table, scope),
        RelationColumn relation => WidthsOf(relation, scope),
        _ => CharacterWidths.Unknown,
    };

    /// <summary>A table's column.</summary>
    private CharacterWidths WidthsOf(TableColumn bound, ReadScope scope) =>
        TypeOf(FromColumn(bound, scope)) is { IsString: false } ? DatabaseWidths
        : bound.Table.Name.Name.StartsWith('#') ? CharacterWidths.Unknown
        : DeclaredWidths(bound.Column, DatabaseWidths);

    /// <summary>A relation's column, as the relation recorded it.</summary>
    private CharacterWidths WidthsOf(RelationColumn bound, ReadScope scope)
    {
        var relation = scope.Of(bound.Source);
        return relation.Values is { } values && bound.Ordinal >= 0 && bound.Ordinal < values.Count && TypeOf(values[bound.Ordinal]) is { IsString: false } ? DatabaseWidths
            : relation.Widths is { } widths && bound.Ordinal >= 0 && bound.Ordinal < widths.Count ? widths[bound.Ordinal]
            : CharacterWidths.Unknown;
    }

    /// <summary>
    /// A declared column's: its COLLATE's, or without one <paramref name="otherwise"/>, the database's for a permanent table's
    /// and a table variable's. A temporary table's is tempdb's, which no source records. A computed column's is its
    /// expression's, which isn't followed (observed:
    /// A_string_cut_by_characters_is_as_long_as_its_collation_s_widest_allow).
    /// </summary>
    internal CharacterWidths DeclaredWidths(Column column, CharacterWidths otherwise) =>
        column.IsComputed ? CharacterWidths.Unknown : column.Collation is { } own ? NamedWidths(own) : otherwise;

    /// <summary>The widths under the database's collation.</summary>
    internal CharacterWidths DatabaseWidths => CharacterWidths.Of(model.DefaultCollation);

    /// <summary>
    /// The widths of the names <c>UNPIVOT</c> gives, which are of the collation the database compares its names by, whatever the columns'
    /// are (observed: The_names_unpivot_gives_are_of_the_catalog_s_collation). Where the source doesn't say which that is, what every one it may
    /// be gives.
    /// </summary>
    private CharacterWidths NameWidths => model.CatalogCollation is { } catalog
        ? NamedWidths(catalog)
        : DatabaseWidths.Meet(CharacterWidths.Of(CatalogCollations.Latin1)).Meet(CharacterWidths.Of(CatalogCollations.Contained));

    /// <summary>The widths under a collation a <c>COLLATE</c> names, <c>DATABASE_DEFAULT</c> being the database's.</summary>
    private CharacterWidths NamedWidths(string collation) =>
        string.Equals(collation, "DATABASE_DEFAULT", StringComparison.OrdinalIgnoreCase) ? DatabaseWidths : CharacterWidths.Of(collation);

    /// <summary>
    /// An <c>OPENJSON</c>'s columns: a <c>COLLATE</c>'s in its <c>WITH</c>, or without one the document's own.
    /// <c>key</c> is binary whatever the document's (observed:
    /// A_string_cut_by_characters_is_as_long_as_its_collation_s_widest_allow).
    /// </summary>
    private EquatableArray<CharacterWidths> OpenJsonWidths(OpenJsonTableReference reference, ReadScope scope)
    {
        var document = WidthsOf(reference.Variable, scope);
        return reference.SchemaDeclarationItems.Count == 0
            ? [CharacterWidths.Of("Latin1_General_BIN2"), document, DatabaseWidths]
            : [.. reference.SchemaDeclarationItems.Select(i => i.ColumnDefinition.Collation is { } own ? NamedWidths(own.Value) : document)];
    }

    /// <summary>The functions whose first argument is a part of a date (<c>month</c>), which is written as a column
    /// is.</summary>
    private static readonly FrozenSet<BuiltInFunction> TakePart = new[]
    {
        ScalarFunctions.DateName, ScalarFunctions.DatePart, ScalarFunctions.DateAdd, ScalarFunctions.DateDiff, ScalarFunctions.DateDiffBig, ScalarFunctions.DateTruncate,
        ScalarFunctions.DateBucket,
    }.ToFrozenSet();
}
