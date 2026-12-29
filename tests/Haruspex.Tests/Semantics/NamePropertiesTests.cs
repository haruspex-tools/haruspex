using System.Reflection;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.Tests.Semantics;

/// <summary>
/// The lists that a person decides, held to what there is: each property of ScriptDom's nodes that may hold a name is in <c>tests/coverage/names.txt</c>, and each
/// function of SQL Server's is known to take a name in a string or to take none.
/// </summary>
public class NamePropertiesTests
{
    private static readonly HashSet<Type> MayName =
        [typeof(string), typeof(Identifier), typeof(IdentifierOrValueExpression), typeof(IdentifierOrScalarExpression), typeof(StringLiteral), typeof(Literal), typeof(ValueExpression), typeof(ColumnReferenceExpression)];

    [Fact]
    public void Each_property_that_may_hold_a_name_is_listed_once_with_its_reason()
    {
        var there = typeof(TSqlFragment).Assembly.GetExportedTypes().Where(t => typeof(TSqlFragment).IsAssignableFrom(t))
            .SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Where(p => MayName.Contains(Held(p.PropertyType))).Select(p => $"{t.Name}.{p.Name}"));
        var lines = File.ReadAllLines(Path.Combine(RepositoryPaths.Root, "tests", "coverage", "names.txt")).Where(l => l.Length > 0 && l[0] != '#').ToList();

        Assert.StartsWith("[", lines[0], StringComparison.Ordinal);
        Assert.Equal(there.Order(StringComparer.Ordinal), lines.Where(l => l[0] != '[').Order(StringComparer.Ordinal));
        Assert.All(lines.Where(l => l[0] == '['), l => Assert.True(l.Length > 10 && l[^1] == ']', l));
    }

    [Fact]
    public void Each_function_is_known_to_take_a_name_in_a_string_or_none()
    {
        // These aren't calls of a function by its name to ScriptDom, or have a row or a rule of their own.
        string[] others = ["$PARTITION", "NEXT VALUE FOR", "OPENDATASOURCE", "OPENQUERY", "OPENROWSET", "OPENXML", "PREDICT", "UPDATE", "VECTOR_SEARCH"];
        var listed = File.ReadAllLines(Path.Combine(RepositoryPaths.Root, "tests", "coverage", "sql-server-2025-functions.txt"))
            .Where(l => l.Length > 0 && l[0] is not ('#' or '[' or '@')).Select(l => l.StartsWith("sys.", StringComparison.OrdinalIgnoreCase) ? l[4..] : l);

        Assert.Equal([], listed.Concat(BuiltInFunctions.All.Select(f => f.Name).Where(n => !n.StartsWith("@@", StringComparison.Ordinal) && !n.Contains(' '))).Distinct(StringComparer.OrdinalIgnoreCase).Where(f => !NamingFunctions.IsListed(f) && !others.Contains(f)));
        Assert.True(NamingFunctions.MayName("object_id"));
        Assert.True(NamingFunctions.MayName("fn_nobody_listed"));
        Assert.False(NamingFunctions.MayName("len"));
    }

    private static Type Held(Type type) => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IList<>) ? type.GetGenericArguments()[0] : type;
}
