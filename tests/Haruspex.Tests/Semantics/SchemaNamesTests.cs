using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Sources;

namespace Haruspex.Tests.Semantics;

/// <summary>
/// The rule a name written without a schema is resolved by (<see cref="SchemaNames.Resolve"/>), by where it is written. By the
/// caller's rule: the one object of that name in any schema, ignoring case; several, in a stable order, when which is read
/// depends on the caller; none, when it means <c>dbo</c>'s. In a module's definition: its own schema's object, or else
/// <c>dbo</c>'s, and never another schema's. Each user of it (FROM, a write's target, EXEC, a table-valued function, an alias
/// type) has its own tests of what it makes of each.
/// </summary>
public class SchemaNamesTests
{
    // A collation that compares ASCII names ignoring case, as each case below assumes.
    private static readonly NameComparison IgnoringCase = NameComparison.For("SQL_Latin1_General_CP1_CI_AS");

    private static readonly DatabaseModel Shop = Model("""
        CREATE TABLE sales.customer (id int NOT NULL);
        GO
        CREATE TABLE dbo.other (id int NOT NULL);
        GO
        CREATE VIEW archive.Customer AS SELECT o.id FROM dbo.other AS o;
        GO
        CREATE TABLE dbo.customer (id int NOT NULL);
        GO
        CREATE VIEW archive.archived AS SELECT o.id FROM dbo.other AS o;
        """);

    private static DatabaseModel Model(string sql)
    {
        using var dir = new TempDirectory();
        dir.File("schema.sql", sql);
        var read = SqlScriptFolder.Read(dir.Path);
        Assert.Empty(read.Diagnostics);
        return read.Model;
    }

    private static IEnumerable<SchemaObject> Readable(DatabaseModel model) => model.Tables.Cast<SchemaObject>().Concat(model.Readable);

    [Fact]
    public void A_name_one_schema_has_means_that_object()
    {
        var one = Assert.IsType<OneObject>(SchemaNames.Resolve(Readable(Shop), "OTHER", SchemaSearch.Caller, [], IgnoringCase));

        Assert.Equal("dbo.other", one.Named.Name.ToString());
    }

    [Fact]
    public void A_name_several_schemas_have_means_each_in_the_order_of_their_names()
    {
        var several = Assert.IsType<SeveralObjects>(SchemaNames.Resolve(Readable(Shop), "CUSTOMER", SchemaSearch.Caller, [], IgnoringCase));

        Assert.Equal(["archive.Customer view", "dbo.customer table", "sales.customer table"], several.Candidates.Select(o => $"{o.Name} {SchemaNames.Kind(o)}"));
    }

    [Fact]
    public void A_name_no_schema_has_means_dbo_s()
    {
        var none = Assert.IsType<NoObject>(SchemaNames.Resolve(Readable(Shop), "missing", SchemaSearch.Caller, [], IgnoringCase));

        Assert.Equal(new ObjectName("dbo", "missing"), none.InDbo);
    }

    [Fact]
    public void Only_the_kinds_asked_for_count()
    {
        // The view archive.Customer is not a table, so among tables alone customer is still two, and other is one.
        Assert.Equal(2, Assert.IsType<SeveralObjects>(SchemaNames.Resolve(Shop.Tables, "customer", SchemaSearch.Caller, [], IgnoringCase)).Candidates.Count);
        Assert.IsType<NoObject>(SchemaNames.Resolve(Shop.Procedures, "customer", SchemaSearch.Caller, [], IgnoringCase));
    }

    [Theory]
    [InlineData("sales", "customer", "sales.customer")]
    [InlineData("SALES", "Customer", "sales.customer")]
    [InlineData("archive", "customer", "archive.Customer")]
    [InlineData("dbo", "customer", "dbo.customer")]
    [InlineData("sales", "other", "dbo.other")]
    // Observed: A_name_in_a_procedure_is_looked_for_in_the_procedures_schema_whoever_calls, and
    // A_name_the_procedures_schema_lacks_is_dbos_and_never_another_schemas.
    public void A_name_in_a_module_means_its_own_schemas_object_and_else_dbos(string schema, string name, string means) =>
        Assert.Equal(means, Assert.IsType<OneObject>(SchemaNames.Resolve(Readable(Shop), name, SchemaSearch.Within(schema), [], IgnoringCase)).Named.Name.ToString());

    [Fact]
    public void A_name_in_a_module_never_means_another_schemas_object()
    {
        // Only archive has archived: by the caller's rule a caller who runs it at all reads that, but a module in sales fails.
        Assert.Equal("archive.archived", Assert.IsType<OneObject>(SchemaNames.Resolve(Readable(Shop), "archived", SchemaSearch.Caller, [], IgnoringCase)).Named.Name.ToString());
        Assert.Equal(new ObjectName("dbo", "archived"), Assert.IsType<NoObject>(SchemaNames.Resolve(Readable(Shop), "archived", SchemaSearch.Within("sales"), [], IgnoringCase)).InDbo);
    }

    private static NameChange Change(string? schema, string name, bool appears = false) =>
        new(NameSet.Objects, schema, name, appears, "DROP VIEW", new SourceLocation("q.sql", 1, 1));

    [Theory]
    // In a module of sales: its own schema has customer, so a change there or without a schema reaches it, and one of dbo doesn't.
    [InlineData("sales", "customer", "sales", true)]
    [InlineData("sales", "customer", null, true)]
    [InlineData("sales", "customer", "dbo", false)]
    [InlineData("sales", "customer", "archive", false)]
    // sales has no other, so the search goes on to dbo: a change in either reaches it.
    [InlineData("sales", "other", "sales", true)]
    [InlineData("sales", "other", "dbo", true)]
    [InlineData("sales", "other", "archive", false)]
    // Where the caller decides, any schema may be searched.
    [InlineData(null, "other", "archive", true)]
    public void A_change_reaches_a_name_where_the_search_may_look_up_to_the_schema_it_finds(string? module, string name, string? changed, bool reaches)
    {
        var search = module is null ? SchemaSearch.Caller : SchemaSearch.Within(module);

        var resolved = SchemaNames.Resolve(Readable(Shop), name, search, [Change(changed, name), Change("sales", "unrelated")], IgnoringCase);

        Assert.Equal(reaches, resolved is ChangedName);
    }

    [Fact]
    public void A_changed_name_keeps_what_it_finds_until_the_change_runs()
    {
        var changed = Assert.IsType<ChangedName>(SchemaNames.Resolve(Readable(Shop), "other", SchemaSearch.Within("sales"), [Change("sales", "other", appears: true)], IgnoringCase));

        Assert.Equal(["dbo.other"], changed.Found.Select(f => f.Name.ToString()));
        Assert.True(Assert.Single(changed.Changes).Appears);
    }
}
