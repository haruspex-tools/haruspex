using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.Tests.Syntax;

/// <summary>What <see cref="TableCreationReader"/> reads of a <c>CREATE TABLE</c>, and which clauses it doesn't.</summary>
public class TableCreationReaderTests
{
    /// <summary>
    /// Every property of ScriptDom's definition of a table, its columns, constraints and indexes. A clause the reader doesn't know is a
    /// warning too many (<see cref="TableCreation.NotRead"/>), so a property a new version adds changes this list, which says to read it.
    /// </summary>
    [Theory]
    [InlineData(typeof(CreateTableStatement), "AsEdge AsFileTable AsNode ClonePointInTime CloneSource CtasColumns Definition FederationScheme FileStreamOn OnFileGroupOrPartitionScheme Options SchemaObjectName SelectStatement TextImageOn")]
    [InlineData(typeof(TableDefinition), "ColumnDefinitions Indexes SystemTimePeriod TableConstraints")]
    [InlineData(typeof(ColumnDefinition), "Collation ColumnIdentifier ComputedColumnExpression Constraints DataType DefaultConstraint Encryption GeneratedAlways IdentityOptions Index IsHidden IsMasked IsPersisted IsRowGuidCol MaskingFunction StorageOptions")]
    [InlineData(typeof(ColumnStorageOptions), "IsFileStream SparseOption")]
    [InlineData(typeof(IdentityOptions), "IdentityIncrement IdentitySeed IsIdentityNotForReplication")]
    [InlineData(typeof(UniqueConstraintDefinition), "Clustered Columns ConstraintIdentifier FileStreamOn IndexOptions IndexType IsEnforced IsPrimaryKey OnFileGroupOrPartitionScheme")]
    [InlineData(typeof(ForeignKeyConstraintDefinition), "Columns ConstraintIdentifier DeleteAction IsEnforced NotForReplication ReferenceTableName ReferencedTableColumns UpdateAction")]
    [InlineData(typeof(CheckConstraintDefinition), "CheckCondition ConstraintIdentifier NotForReplication")]
    [InlineData(typeof(DefaultConstraintDefinition), "Column ConstraintIdentifier Expression WithValues")]
    [InlineData(typeof(IndexDefinition), "Columns FileStreamOn FilterPredicate IncludeColumns IndexOptions IndexType Name OnFileGroupOrPartitionScheme Unique")]
    [InlineData(typeof(SystemVersioningTableOption), "ConsistencyCheckEnabled HistoryTable OptionKind OptionState RetentionPeriod")]
    public void Every_property_of_a_table_s_definition_is_one_the_reader_knows(Type fragment, string properties)
    {
        ArgumentNullException.ThrowIfNull(fragment);
        var known = fragment.GetProperties().Where(p => p.DeclaringType != typeof(TSqlFragment)).Select(p => p.Name).Order(StringComparer.Ordinal);

        Assert.Equal(properties, string.Join(' ', known));
    }

    [Fact]
    public void The_keys_foreign_keys_and_names_a_table_declares_are_read_as_written()
    {
        var read = Read("""
            CREATE TABLE dbo.t (
                id int IDENTITY(5, -2) CONSTRAINT pk_t PRIMARY KEY NONCLUSTERED,
                q int CONSTRAINT df_q DEFAULT 1 REFERENCES q ON DELETE CASCADE,
                r int INDEX ix_r,
                CONSTRAINT ck_t CHECK (q > 0),
                CONSTRAINT fk_t FOREIGN KEY (q, r) REFERENCES sales.r (a, b) ON UPDATE SET NULL,
                INDEX ix_t UNIQUE CLUSTERED (q, r DESC));
            """);

        Assert.Equal(
            new TableCreation(
                [
                    new DeclaredKey("pk_t", ["id"], DeclaredKeyKind.PrimaryKey, true, false),
                    new DeclaredKey("ix_r", ["r"], DeclaredKeyKind.Index, false, null),
                    new DeclaredKey("ix_t", ["q", "r"], DeclaredKeyKind.Index, true, true),
                ],
                [
                    new ForeignKey(null, ["q"], new ObjectName("dbo", "q"), []) { OnDelete = ForeignKeyAction.Cascade },
                    new ForeignKey("fk_t", ["q", "r"], new ObjectName("sales", "r"), ["a", "b"]) { IsQualified = true, OnUpdate = ForeignKeyAction.SetNull },
                ],
                [new DeclaredName("df_q"), new DeclaredName("ck_t")])
            {
                Identity = new IdentityNumbers(5, -2),
            },
            read with
            {
                Keys = [.. read.Keys.Select(k => k with { At = null })],
                ForeignKeys = [.. read.ForeignKeys.Select(k => k with { At = null })],
                ConstraintNames = [.. read.ConstraintNames.Select(n => n with { At = null })],
            });
        Assert.Equal([2, 4, 7], read.Keys.Select(k => k.At!.Line));
        Assert.Equal([3, 6], read.ForeignKeys.Select(k => k.At!.Line));
        Assert.Equal([3, 5], read.ConstraintNames.Select(n => n.At!.Line));
    }

    [Fact]
    public void A_clause_a_column_has_twice_is_read_where_its_second_is()
    {
        var read = Read("""
            CREATE TABLE dbo.t (
                a int NULL
                    NOT NULL,
                b int UNIQUE
                    UNIQUE CHECK (b > 1),
                c int PRIMARY KEY CHECK (c > 1) REFERENCES dbo.q);
            """);

        Assert.Null(read.NotRead);
        Assert.Equal([("a", RepeatedClause.Nullability, 3), ("b", "UNIQUE", 5)], read.Repeated.Select(r => (r.Column, r.Clause, r.At.Line)));
    }

    [Theory]
    [InlineData("CREATE TABLE dbo.t (a int SPARSE);", "SPARSE, COLUMN_SET or FILESTREAM")]
    [InlineData("CREATE TABLE dbo.t (a int, INDEX i (a) WHERE a > 1);", "an index's WHERE")]
    [InlineData("CREATE TABLE dbo.t (a int, INDEX i (a) WITH (DATA_COMPRESSION = PAGE));", "an index's WITH")]
    [InlineData("CREATE TABLE dbo.t (a int, INDEX i (a) WITH (IGNORE_DUP_KEY = ON));", "an index's WITH")]
    [InlineData("CREATE TABLE dbo.t (a int, INDEX i UNIQUE (a) WITH (IGNORE_DUP_KEY = ON));", null)]
    [InlineData("CREATE TABLE dbo.t (a int) WITH (DATA_COMPRESSION = PAGE);", "WITH")]
    [InlineData("CREATE TABLE dbo.t (a int IDENTITY(1.5, 1));", "IDENTITY")]
    [InlineData("CREATE TABLE dbo.t (a int PRIMARY KEY UNIQUE);", "both PRIMARY KEY and UNIQUE on a column")]
    [InlineData("CREATE TABLE elsewhere.dbo.t (a int);", "a database's name")]
    [InlineData("CREATE TABLE dbo.t (a int) ON [primary];", null)]
    [InlineData("CREATE TABLE dbo.t (a int) ON archive;", "ON")]
    public void A_clause_the_reader_does_not_know_is_named(string sql, string? clause) => Assert.Equal(clause, Read(sql).NotRead);

    private static TableCreation Read(string sql)
    {
        using var reader = new StringReader(sql);
        var script = Assert.IsType<TSqlScript>(new TSql170Parser(true).Parse(reader, out var errors));
        Assert.Empty(errors);
        return TableCreationReader.Read(Assert.IsType<CreateTableStatement>(Assert.Single(Assert.Single(script.Batches).Statements)), new SourceSpan("t.sql", 1, 1, 99, 1), NameComparison.For(null));
    }
}
