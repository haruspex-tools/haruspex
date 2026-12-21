using Haruspex.Collections;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// A call in FROM of one of the table-valued regular-expression functions, <c>REGEXP_MATCHES(t.notes, N'[0-9]+') AS m</c> or
/// <c>REGEXP_SPLIT_TO_TABLE(t.tags, N',') AS v</c>, whose columns are fixed: <c>match_id</c>, <c>start_position</c>,
/// <c>end_position</c>, <c>match_value</c> and <c>substring_matches</c>, or <c>value</c> and <c>ordinal</c> (observed:
/// Regexp_matches_and_regexp_split_to_table_have_fixed_columns_never_null_and_no_rows_for_a_null_argument).
/// </summary>
/// <param name="Syntax">The call.</param>
/// <param name="Arguments">The scope its arguments are read in.</param>
/// <param name="Function">Which of the two it calls.</param>
public sealed record RegexpTableCall(GlobalFunctionTableReference Syntax, QueryScope Arguments, BuiltInFunction Function)
    : RelationSymbol(Syntax?.Alias?.Value ?? Function?.Name ?? "", ColumnsOf(Function))
{
    internal static EquatableArray<string> ColumnsOf(BuiltInFunction? function) => function == RowsetFunctions.RegexpMatches
        ? ["match_id", "start_position", "end_position", "match_value", "substring_matches"]
        : ["value", "ordinal"];
}
