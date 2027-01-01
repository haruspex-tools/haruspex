using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// The schemas a script surely leaves in the database: one a batch creates, itself or in dynamic SQL written as a literal
/// (<c>EXEC (N'CREATE SCHEMA sales')</c>, since <c>CREATE SCHEMA</c> must be its batch's only statement), or creates only where it isn't
/// there (<c>IF SCHEMA_ID(N'sales') IS NULL</c>, <c>IF NOT EXISTS (SELECT … FROM sys.schemas WHERE name = N'sales')</c>).
/// </summary>
/// <remarks>
/// Under any other condition it may not run, so nothing is read. Nor is a <c>CREATE SCHEMA</c> that may be refused: one owned by
/// anyone but <c>dbo</c>, whom the source needn't create, or one that creates objects of its own.
/// </remarks>
internal static class SchemaCreations
{
    /// <summary>The schemas <paramref name="statement"/>, one of a batch's own, creates.</summary>
    /// <param name="statement">The statement.</param>
    public static IReadOnlyList<string> Of(TSqlStatement statement) => statement switch
    {
        CreateSchemaStatement direct when Created(direct) is { } name => [name],
        IfStatement { ElseStatement: null } guarded =>
            [.. Of(guarded.ThenStatement is BeginEndBlockStatement block ? block.StatementList.Statements : [guarded.ThenStatement]).Where(name => IsMissing(guarded.Predicate, name))],
        _ => [.. Of([statement])],
    };

    /// <summary>The schemas created in dynamic SQL, which <c>CREATE SCHEMA</c> needs anywhere but alone in a batch (111, 156), and as no other user.</summary>
    private static IEnumerable<string> Of(IList<TSqlStatement> statements) =>
        statements.Where(s => s is ExecuteStatement { ExecuteSpecification.ExecuteContext: null })
            .Select(s => LiteralDynamicSql.Batch(s, surely: true) is { Batches: [{ Statements: [CreateSchemaStatement created] }] } ? Created(created) : null)
            .OfType<string>();

    private static string? Created(CreateSchemaStatement statement) =>
        statement is { Name.Value: var name, StatementList: null or { Statements.Count: 0 }, Owner: var owner } && (owner is null || owner.Value.Equals("dbo", StringComparison.OrdinalIgnoreCase)) ? name : null;

    /// <summary>Whether <paramref name="condition"/> holds exactly where the schema <paramref name="name"/> isn't there.</summary>
    private static bool IsMissing(BooleanExpression condition, string name)
    {
        bool Names(ScalarExpression? value) => value is StringLiteral literal && literal.Value.Equals(name, StringComparison.OrdinalIgnoreCase);
        return condition switch
        {
            BooleanParenthesisExpression { Expression: var inner } => IsMissing(inner, name),
            BooleanIsNullExpression { IsNot: false, Expression: FunctionCall { CallTarget: null, Parameters: [var id] } call } =>
                call.FunctionName.Value.Equals("SCHEMA_ID", StringComparison.OrdinalIgnoreCase) && Names(id),
            BooleanNotExpression
            {
                Expression: ExistsPredicate
                {
                    Subquery.QueryExpression: QuerySpecification
                    {
                        FromClause.TableReferences: [NamedTableReference { SchemaObject: { SchemaIdentifier.Value: var schema, DatabaseIdentifier: null, BaseIdentifier.Value: var view } }],
                        WhereClause.SearchCondition: BooleanComparisonExpression { ComparisonType: BooleanComparisonType.Equals, FirstExpression: ColumnReferenceExpression { MultiPartIdentifier.Identifiers: [.., var column] }, SecondExpression: var value },
                        GroupByClause: null,
                        HavingClause: null,
                        TopRowFilter: null,
                    },
                },
            } => Names(value) && (schema.ToUpperInvariant(), view.ToUpperInvariant(), column.Value.ToUpperInvariant()) is ("SYS", "SCHEMAS", "NAME") or ("INFORMATION_SCHEMA", "SCHEMATA", "SCHEMA_NAME"),
            _ => false,
        };
    }
}
