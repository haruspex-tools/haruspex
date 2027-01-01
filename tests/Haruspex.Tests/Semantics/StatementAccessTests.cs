using System.Reflection;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.Tests.Semantics;

/// <summary>
/// Every kind of statement and table source has a row in the closed list, each row that reads names has an example, and taking a row or what it reads away shows.
/// </summary>
public class StatementAccessTests
{
    private static readonly IReadOnlyList<Type> Kinds =
        [.. typeof(TSqlFragment).Assembly.GetExportedTypes().Where(t => !t.IsAbstract && (typeof(TSqlStatement).IsAssignableFrom(t) || typeof(TableReference).IsAssignableFrom(t)))];

    /// <summary>For each row that reads names, a statement and what it reads.</summary>
    public static TheoryData<string, string, string> Examples { get; } = new()
    {
        { "SelectStatement", "SELECT h.id INTO dbo.copied FROM apiary.hive AS h", "writes (Create) dbo.copied: missing, wants dbo.copied made | reads apiary.hive" },
        { "DeclareVariableStatement", "DECLARE @a int = c", "references c: caller's Cursor Unsaid" },
        { "SetVariableStatement", "SET @c = c", "references c: caller's Cursor Unsaid" },
        { "DeclareCursorStatement", "DECLARE c CURSOR LOCAL FOR SELECT h.id FROM apiary.hive AS h", "writes (Define) c: own Cursor Local made | reads apiary.hive" },
        { "TruncateTableStatement", "TRUNCATE TABLE apiary.hive", "writes (Truncate) apiary.hive" },
        { "BulkInsertStatement", "BULK INSERT apiary.hive FROM 'c:\\x.csv'", "writes (Insert) apiary.hive * by BULK INSERT" },
        { "InsertBulkStatement", "INSERT BULK apiary.hive (id int)", "writes (Insert) apiary.hive by INSERT BULK" },
        { "CopyStatement", "COPY INTO apiary.hive FROM 'https://example.com/x.csv'", "writes (Insert) apiary.hive * by COPY INTO" },
        { "ReadTextStatement", "READTEXT apiary.hive.body @p 0 1", "reads apiary.hive" },
        { "WriteTextStatement", "WRITETEXT apiary.hive.body @p 'x'", "writes (Update) apiary.hive by WRITETEXT" },
        { "UpdateTextStatement", "UPDATETEXT apiary.hive.body @p 0 1 dbo.swarm.body @q", "writes (Update) apiary.hive by UPDATETEXT | reads dbo.swarm" },
        { "CreateTableStatement", "CREATE TABLE apiary.made (id int)", "writes (Define) apiary.made: missing, wants apiary.made made" },
        { "AlterTableAddTableElementStatement", "ALTER TABLE apiary.hive ADD x int", "writes (Define) apiary.hive" },
        { "AlterTableAlterColumnStatement", "ALTER TABLE apiary.hive ALTER COLUMN n int", "writes (Define) apiary.hive" },
        { "AlterTableDropTableElementStatement", "ALTER TABLE apiary.hive DROP COLUMN n", "writes (Define) apiary.hive" },
        { "AlterTableConstraintModificationStatement", "ALTER TABLE apiary.hive NOCHECK CONSTRAINT ck", "writes (Define) apiary.hive" },
        { "AlterTableSetStatement", "ALTER TABLE apiary.hive SET (LOCK_ESCALATION = AUTO)", "writes (Define) apiary.hive" },
        { "AlterTableRebuildStatement", "ALTER TABLE apiary.hive REBUILD", "writes (Define) apiary.hive" },
        { "AlterTableAlterIndexStatement", "ALTER TABLE apiary.hive ALTER INDEX ix REBUILD WITH (BUCKET_COUNT = 8)", "writes (Define) apiary.hive" },
        { "AlterTableAlterPartitionStatement", "ALTER TABLE apiary.hive SPLIT RANGE (1)", "writes (Define) apiary.hive" },
        { "AlterTableChangeTrackingModificationStatement", "ALTER TABLE apiary.hive ENABLE CHANGE_TRACKING", "writes (Define) apiary.hive" },
        { "AlterTableFileTableNamespaceStatement", "ALTER TABLE apiary.hive DISABLE FILETABLE_NAMESPACE", "writes (Define) apiary.hive" },
        { "AlterTableSwitchStatement", "ALTER TABLE apiary.hive SWITCH TO dbo.swarm", "writes (Define) apiary.hive | writes (Define) dbo.swarm" },
        { "AlterTableTriggerModificationStatement", "ALTER TABLE apiary.hive DISABLE TRIGGER hive_audit", "writes (Define) apiary.hive | writes (Define) apiary.hive_audit" },
        { "EnableDisableTriggerStatement", "DISABLE TRIGGER ALL ON apiary.hive", "writes (Define) apiary.hive | writes (Define) apiary.hive_audit" },
        { "CreateIndexStatement", "CREATE INDEX ix ON apiary.hive (id)", "writes (Define) apiary.hive" },
        { "AlterIndexStatement", "ALTER INDEX ix ON apiary.hive REBUILD", "writes (Define) apiary.hive" },
        { "CreateXmlIndexStatement", "CREATE PRIMARY XML INDEX ix ON apiary.hive (doc)", "writes (Define) apiary.hive" },
        { "CreateSelectiveXmlIndexStatement", "CREATE SELECTIVE XML INDEX ix ON apiary.hive (doc) FOR (p = '/a')", "writes (Define) apiary.hive" },
        { "CreateJsonIndexStatement", "CREATE JSON INDEX ix ON apiary.hive (doc)", "writes (Define) apiary.hive" },
        { "CreateVectorIndexStatement", "CREATE VECTOR INDEX ix ON apiary.hive (doc) WITH (METRIC = 'cosine')", "writes (Define) apiary.hive" },
        { "CreateColumnStoreIndexStatement", "CREATE CLUSTERED COLUMNSTORE INDEX ix ON apiary.hive", "writes (Define) apiary.hive" },
        { "CreateSpatialIndexStatement", "CREATE SPATIAL INDEX ix ON apiary.hive (doc)", "writes (Define) apiary.hive" },
        { "DropIndexStatement", "DROP INDEX ix ON apiary.hive, dbo.swarm.ix", "writes (Define) apiary.hive | writes (Define) dbo.swarm" },
        { "CreateStatisticsStatement", "CREATE STATISTICS st ON apiary.hive (id)", "references apiary.hive" },
        { "UpdateStatisticsStatement", "UPDATE STATISTICS apiary.hive", "references apiary.hive" },
        { "DropStatisticsStatement", "DROP STATISTICS apiary.hive.st", "references apiary.hive" },
        { "SetIdentityInsertStatement", "SET IDENTITY_INSERT apiary.hive ON", "references apiary.hive" },
        { "RenameEntityStatement", "RENAME OBJECT apiary.hive TO comb", "writes (Define) apiary.hive" },
        { "CreateSynonymStatement", "CREATE SYNONYM apiary.nook FOR apiary.hive", "writes (Define) apiary.nook: missing, wants apiary.nook made | references apiary.hive" },
        { "CreateSequenceStatement", "CREATE SEQUENCE apiary.tag2 AS int", "writes (Define) apiary.tag2: missing, wants apiary.tag2 made" },
        { "AlterSequenceStatement", "ALTER SEQUENCE apiary.tag RESTART", "writes (Define) apiary.tag" },
        { "CreateTypeTableStatement", "CREATE TYPE apiary.ids AS TABLE (id int)", "writes (Define) apiary.ids made" },
        { "CreateTypeUddtStatement", "CREATE TYPE apiary.weight FROM int", "writes (Define) apiary.weight made" },
        { "CreateTypeUdtStatement", "CREATE TYPE apiary.shape EXTERNAL NAME bees.Shape", "writes (Define) apiary.shape: missing, wants apiary.shape of Types made | references bees: missing, wants any.bees of Assemblies" },
        { "DropTypeStatement", "DROP TYPE apiary.weight", "writes (Define) apiary.weight" },
        { "CreateXmlSchemaCollectionStatement", "CREATE XML SCHEMA COLLECTION apiary.notes AS N''", "writes (Define) apiary.notes made" },
        { "AlterXmlSchemaCollectionStatement", "ALTER XML SCHEMA COLLECTION apiary.notes ADD N''", "writes (Define) apiary.notes" },
        { "DropXmlSchemaCollectionStatement", "DROP XML SCHEMA COLLECTION apiary.notes", "writes (Define) apiary.notes" },
        { "CreateAssemblyStatement", "CREATE ASSEMBLY bees FROM 0x01", "writes (Define) bees: missing, wants any.bees of Assemblies made" },
        { "AlterAssemblyStatement", "ALTER ASSEMBLY bees FROM 0x01", "writes (Define) bees: missing, wants any.bees of Assemblies" },
        { "DropAssemblyStatement", "DROP ASSEMBLY bees", "writes (Define) bees: missing, wants any.bees of Assemblies" },
        { "CreateAggregateStatement", "CREATE AGGREGATE apiary.total (@n int) RETURNS int EXTERNAL NAME bees.Total", "writes (Define) apiary.total: kind not held, wants apiary.total made | references bees: missing, wants any.bees of Assemblies" },
        { "CreateDefaultStatement", "CREATE DEFAULT apiary.none AS 0", "writes (Define) apiary.none: kind not held, wants apiary.none made" },
        { "CreateRuleStatement", "CREATE RULE positive AS @n > 0", "writes (Define) positive: kind not held, wants any.positive made" },
        { "CreateSecurityPolicyStatement", "CREATE SECURITY POLICY apiary.seen ADD FILTER PREDICATE apiary.near(n) ON apiary.hive", "references apiary.hive | executes apiary.near | writes (Define) apiary.seen: kind not held, wants apiary.seen made" },
        { "AlterSecurityPolicyStatement", "ALTER SECURITY POLICY apiary.seen WITH (STATE = OFF)", "writes (Define) apiary.seen: kind not held, wants apiary.seen" },
        { "CreateExternalTableStatement", "CREATE EXTERNAL TABLE apiary.far (id int) WITH (DATA_SOURCE = s)", "writes (Define) apiary.far: kind not held, wants apiary.far made" },
        { "DropTableStatement", "DROP TABLE apiary.hive, dbo.swarm", "writes (Define) apiary.hive | writes (Define) dbo.swarm" },
        { "DropViewStatement", "DROP VIEW apiary.strong", "writes (Define) apiary.strong" },
        { "DropProcedureStatement", "DROP PROCEDURE apiary.tidy", "writes (Define) apiary.tidy" },
        { "DropFunctionStatement", "DROP FUNCTION apiary.price", "writes (Define) apiary.price" },
        { "DropSynonymStatement", "DROP SYNONYM apiary.nest", "writes (Define) apiary.nest" },
        { "DropSequenceStatement", "DROP SEQUENCE apiary.tag", "writes (Define) apiary.tag" },
        { "DropAggregateStatement", "DROP AGGREGATE apiary.total", "writes (Define) apiary.total: kind not held, wants apiary.total" },
        { "DropDefaultStatement", "DROP DEFAULT apiary.none", "writes (Define) apiary.none: kind not held, wants apiary.none" },
        { "DropRuleStatement", "DROP RULE positive", "writes (Define) positive: kind not held, wants any.positive" },
        { "DropSecurityPolicyStatement", "DROP SECURITY POLICY apiary.seen", "writes (Define) apiary.seen: kind not held, wants apiary.seen" },
        { "DropExternalTableStatement", "DROP EXTERNAL TABLE apiary.far", "writes (Define) apiary.far: kind not held, wants apiary.far" },
        { "DropTriggerStatement", "DROP TRIGGER apiary.hive_audit", "writes (Define) apiary.hive_audit" },
        { "AlterSchemaStatement", "ALTER SCHEMA dbo TRANSFER apiary.hive", "writes (Define) apiary.hive | writes (Define) dbo.hive: kind not held, wants dbo.hive made" },
        { "CreateProcedureStatement", "CREATE PROCEDURE apiary.tidy AS RETURN", "writes (Define) apiary.tidy made | ! StatementNotHandled CreateProcedureStatement" },
        { "AlterProcedureStatement", "ALTER PROCEDURE apiary.tidy AS RETURN", "writes (Define) apiary.tidy | ! StatementNotHandled AlterProcedureStatement" },
        { "CreateOrAlterProcedureStatement", "CREATE OR ALTER PROCEDURE apiary.tidy AS RETURN", "writes (Define) apiary.tidy made | ! StatementNotHandled CreateOrAlterProcedureStatement" },
        { "CreateFunctionStatement", "CREATE FUNCTION apiary.price () RETURNS int AS BEGIN RETURN 1; END", "writes (Define) apiary.price made | ! StatementNotHandled CreateFunctionStatement" },
        { "AlterFunctionStatement", "ALTER FUNCTION apiary.price () RETURNS int AS BEGIN RETURN 1; END", "writes (Define) apiary.price | ! StatementNotHandled AlterFunctionStatement" },
        { "CreateOrAlterFunctionStatement", "CREATE OR ALTER FUNCTION apiary.price () RETURNS int AS BEGIN RETURN 1; END", "writes (Define) apiary.price made | ! StatementNotHandled CreateOrAlterFunctionStatement" },
        { "CreateViewStatement", "CREATE VIEW apiary.strong AS SELECT 1 AS n", "writes (Define) apiary.strong made | ! StatementNotHandled CreateViewStatement" },
        { "AlterViewStatement", "ALTER VIEW apiary.strong AS SELECT 1 AS n", "writes (Define) apiary.strong | ! StatementNotHandled AlterViewStatement" },
        { "CreateOrAlterViewStatement", "CREATE OR ALTER VIEW apiary.strong AS SELECT 1 AS n", "writes (Define) apiary.strong made | ! StatementNotHandled CreateOrAlterViewStatement" },
        { "CreateTriggerStatement", "CREATE TRIGGER apiary.hive_audit ON apiary.hive AFTER UPDATE AS RETURN", "writes (Define) apiary.hive_audit made | references apiary.hive | ! StatementNotHandled CreateTriggerStatement" },
        { "AlterTriggerStatement", "ALTER TRIGGER guard ON DATABASE FOR DROP_TABLE AS RETURN", "writes (Define) guard | ! StatementNotHandled AlterTriggerStatement" },
        { "CreateOrAlterTriggerStatement", "CREATE OR ALTER TRIGGER apiary.hive_audit ON apiary.hive AFTER UPDATE AS RETURN", "writes (Define) apiary.hive_audit made | references apiary.hive | ! StatementNotHandled CreateOrAlterTriggerStatement" },
        { "CreateSchemaStatement", "CREATE SCHEMA shed CREATE TABLE tools (id int)", "writes (Define) tools: missing, wants any.tools made | ! StatementNotHandled CREATE SCHEMA with objects" },
        { "AddSignatureStatement", "ADD SIGNATURE TO OBJECT::apiary.tidy BY CERTIFICATE c", "references apiary.tidy" },
        { "DropSignatureStatement", "DROP SIGNATURE FROM apiary.tidy BY CERTIFICATE c", "references apiary.tidy" },
        { "AddSensitivityClassificationStatement", "ADD SENSITIVITY CLASSIFICATION TO apiary.hive.n WITH (LABEL = 'x')", "references apiary.hive" },
        { "DropSensitivityClassificationStatement", "DROP SENSITIVITY CLASSIFICATION FROM apiary.hive.n", "references apiary.hive" },
        { "CreateFullTextIndexStatement", "CREATE FULLTEXT INDEX ON apiary.hive (body) KEY INDEX pk", "references apiary.hive" },
        { "AlterFullTextIndexStatement", "ALTER FULLTEXT INDEX ON apiary.hive ENABLE", "references apiary.hive" },
        { "DropFullTextIndexStatement", "DROP FULLTEXT INDEX ON apiary.hive", "references apiary.hive" },
        { "AlterPartitionFunctionStatement", "ALTER PARTITION FUNCTION pf() SPLIT RANGE (1)", "! PartitionFunction ALTER PARTITION FUNCTION" },
        { "AlterPartitionSchemeStatement", "ALTER PARTITION SCHEME ps NEXT USED [PRIMARY]", "! PartitionFunction ALTER PARTITION SCHEME" },
        { "CreateQueueStatement", "CREATE QUEUE apiary.post WITH ACTIVATION (PROCEDURE_NAME = apiary.tidy, MAX_QUEUE_READERS = 1, EXECUTE AS SELF)", "writes (Define) apiary.post: kind not held, wants apiary.post made | executes apiary.tidy | ! ServiceBroker CREATE QUEUE" },
        { "AlterQueueStatement", "ALTER QUEUE apiary.post WITH STATUS = ON", "writes (Define) apiary.post: kind not held, wants apiary.post | ! ServiceBroker ALTER QUEUE" },
        { "DropQueueStatement", "DROP QUEUE apiary.post", "writes (Define) apiary.post: kind not held, wants apiary.post" },
        { "ReceiveStatement", "RECEIVE * FROM apiary.post", "writes (Delete) apiary.post: kind not held, wants apiary.post by RECEIVE | ! ServiceBroker RECEIVE" },
        { "GetConversationGroupStatement", "GET CONVERSATION GROUP @g FROM apiary.post", "reads apiary.post: kind not held, wants apiary.post | ! ServiceBroker GET CONVERSATION GROUP" },
        { "CreateServiceStatement", "CREATE SERVICE s ON QUEUE apiary.post", "references apiary.post: kind not held, wants apiary.post" },
        { "AlterServiceStatement", "ALTER SERVICE s ON QUEUE apiary.post", "references apiary.post: kind not held, wants apiary.post" },
        { "CreateMessageTypeStatement", "CREATE MESSAGE TYPE m VALIDATION = VALID_XML WITH SCHEMA COLLECTION apiary.notes", "references apiary.notes" },
        { "AlterMessageTypeStatement", "ALTER MESSAGE TYPE m VALIDATION = VALID_XML WITH SCHEMA COLLECTION apiary.notes", "references apiary.notes" },
        { "CreateEventNotificationStatement", "CREATE EVENT NOTIFICATION e ON QUEUE apiary.post FOR QUEUE_ACTIVATION TO SERVICE 's', 'x'", "references apiary.post: kind not held, wants apiary.post | ! ServiceBroker CREATE EVENT NOTIFICATION" },
        { "BeginDialogStatement", "BEGIN DIALOG @h FROM SERVICE a TO SERVICE 'b' ON CONTRACT c", "! ServiceBroker BEGIN DIALOG" },
        { "SendStatement", "SEND ON CONVERSATION @h MESSAGE TYPE m (@b)", "! ServiceBroker SEND" },
        { "EndConversationStatement", "END CONVERSATION @h", "! ServiceBroker END CONVERSATION" },
        { "MoveConversationStatement", "MOVE CONVERSATION @h TO @g", "! ServiceBroker MOVE CONVERSATION" },
        { "BeginConversationTimerStatement", "BEGIN CONVERSATION TIMER (@h) TIMEOUT = 5", "! ServiceBroker BEGIN CONVERSATION TIMER" },
        { "DbccStatement", "DBCC CHECKIDENT ('apiary.hive', RESEED, 4)", "writes (Define) apiary.hive by DBCC CHECKIDENT" },
        { "UseStatement", "USE master", "! StatementNotHandled USE" },
        { "UseFederationStatement", "USE FEDERATION ROOT WITH RESET", "! StatementNotHandled USE FEDERATION" },
        { "AlterResourceGovernorStatement", "ALTER RESOURCE GOVERNOR WITH (CLASSIFIER_FUNCTION = apiary.price)", "references apiary.price" },
        { "NamedTableReference", "SELECT h.id FROM apiary.hive AS h", "reads apiary.hive" },
        { "SchemaObjectFunctionTableReference", "SELECT n.id FROM apiary.near(1) AS n", "executes apiary.near" },
        { "FullTextTableReference", "SELECT k.[KEY] FROM CONTAINSTABLE(apiary.hive, *, 'x') AS k", "reads apiary.hive *" },
        { "SemanticTableReference", "SELECT k.score FROM SEMANTICKEYPHRASETABLE(apiary.hive, *) AS k", "reads apiary.hive *" },
        { "ChangeTableChangesTableReference", "SELECT c.id FROM CHANGETABLE(CHANGES apiary.hive, 0) AS c", "reads apiary.hive" },
        { "ChangeTableVersionTableReference", "SELECT c.id FROM CHANGETABLE(VERSION apiary.hive, (id), (1)) AS c", "reads apiary.hive" },
        { "OpenXmlTableReference", "SELECT x.id FROM OPENXML(@d, '/a') WITH apiary.hive AS x", "references apiary.hive *" },
        { "BuiltInFunctionTableReference", "SELECT f.name FROM ::fn_listextendedproperty(NULL, 'SCHEMA', 'apiary', 'TABLE', 'hive', NULL, NULL) AS f", "references apiary.hive" },
        { "OpenQueryTableReference", "SELECT q.n FROM OPENQUERY(far, 'SELECT 1 AS n') AS q", "! RunsElsewhere OPENQUERY" },
        { "OpenRowsetTableReference", "SELECT q.n FROM OPENROWSET('p', 's', far.dbo.t) AS q", "! ReadsElsewhere OPENROWSET" },
        { "AdHocTableReference", "SELECT q.n FROM OPENDATASOURCE('p', 's').d.dbo.t AS q", "! ReadsElsewhere OPENDATASOURCE" },
        { "BulkOpenRowset", "SELECT q.BulkColumn FROM OPENROWSET(BULK 'c:\\x', SINGLE_BLOB) AS q", "! ReadsElsewhere OPENROWSET BULK" },
        { "PivotedTableReference", "SELECT p.[1] FROM apiary.hive PIVOT (apiary.total(n) FOR id IN ([1])) AS p", "executes apiary.total: kind not held, wants apiary.total | reads apiary.hive *" },
    };

    // Rows ScriptDom's parser for SQL Server 2025 never makes, or that can't be written in a test's script; and the functions it knows by name in FROM, none of
    // which takes a name in a string. What a call of one of those does below the level that has it is in ObjectGraphTests, since only the level says it.
    private static readonly HashSet<string> NotParsed =
        ["AlterTableAddClusterByStatement", "CreateSemanticIndexStatement", "CreateExternalFunctionStatement", "AlterExternalFunctionStatement", "CreateOrAlterExternalFunctionStatement",
         "TSqlStatementSnippet", "SelectStatementSnippet", "CreateExternalStreamingJobStatement", "InternalOpenRowset", "OpenRowsetCosmos",
         "GlobalFunctionTableReference", "OpenJsonTableReference"];

    [Fact]
    public void Every_statement_and_table_source_has_a_row_and_every_row_is_of_one()
    {
        Assert.Equal(Kinds.Select(t => t.Name).Order(StringComparer.Ordinal), StatementAccess.All.Keys.Select(t => t.Name).Order(StringComparer.Ordinal));
        Assert.All(StatementAccess.All.Values, row => Assert.NotEmpty(row.Reason));
    }

    [Fact]
    public void A_kind_with_no_row_is_said_not_to_be_handled()
    {
        foreach (var kind in Kinds)
        {
            var node = (TSqlFragment)Activator.CreateInstance(kind)!;
            var without = StatementAccess.All.Where(r => r.Key != kind).ToDictionary(r => r.Key, r => r.Value);

            Assert.Contains(NamesOf(node, without).Unfollowed, u => u.Reason == UnfollowedReason.StatementNotHandled && u.What == kind.Name);
        }
    }

    [Fact]
    public void Every_row_that_reads_names_has_an_example()
    {
        var examples = Examples.Select(e => e.Data.Item1).ToHashSet();

        Assert.Equal([], StatementAccess.All.Where(r => r.Value.Read is not null).Select(r => r.Key.Name).Where(n => !examples.Contains(n) && !NotParsed.Contains(n)).Order(StringComparer.Ordinal));
        Assert.Equal(examples.Count, Examples.Count);
    }

    [Theory]
    [MemberData(nameof(Examples))]
    public void Each_row_reads_what_its_statement_names_and_without_it_that_is_lost(string kind, string sql, string expected)
    {
        Assert.Equal(expected, string.Join(" | ", WrittenNamesReader.Read(sql)));

        var type = Kinds.Single(k => k.Name == kind);
        var emptied = StatementAccess.All.ToDictionary(r => r.Key, r => r.Key == type ? r.Value with { Read = null } : r.Value);
        Assert.NotEqual(expected, string.Join(" | ", WrittenNamesReader.Read(sql, rows: emptied)));
    }

    /// <summary>
    /// ScriptDom's own visitor passes over some parts of a node, such as a security policy's predicates, whose names would be missed and nothing said. These are the ones it
    /// passes over that hold more than one word: only a policy's predicates name an object, and <see cref="WrittenNamesFinder"/> visits them itself. The others hold a
    /// setting, a password, the kind of an index, or columns of the table the statement names.
    /// </summary>
    [Fact]
    public void The_parts_the_parsers_visitor_passes_over_are_known()
    {
        var concrete = typeof(TSqlFragment).Assembly.GetExportedTypes().Where(t => typeof(TSqlFragment).IsAssignableFrom(t) && !t.IsAbstract).ToList();
        var passed = new List<string>();
        foreach (var type in concrete)
        {
            foreach (var (property, held) in Parts(type))
            {
                if (concrete.Find(t => held.IsAssignableFrom(t) && !IsWord(t)) is not { } kind)
                    continue;
                var part = (TSqlFragment)Activator.CreateInstance(kind)!;
                var node = (TSqlFragment)Activator.CreateInstance(type)!;
                if (property.GetValue(node) is System.Collections.IList list)
                    list.Add(part);
                else
                    property.SetValue(node, part);
                var met = new Met();
                node.Accept(met);
                if (!met.Nodes.Contains(part))
                    passed.Add($"{type.Name}.{property.Name}");
            }
        }

        Assert.Equal([.. PassedOver.Append("AlterSecurityPolicyStatement.SecurityPredicateActions").Append("CreateSecurityPolicyStatement.SecurityPredicateActions").Order(StringComparer.Ordinal)], passed.Order(StringComparer.Ordinal));
    }

    /// <summary>What the visitor's own order of reading leaves out would be missed too, so each part of each example is met but for those known.</summary>
    [Theory]
    [MemberData(nameof(Examples))]
    public void Each_part_of_an_example_is_met(string kind, string sql, string expected)
    {
        Assert.NotEmpty(kind + expected);
        var model = WrittenNamesReader.Model("CREATE TABLE dbo.hive (id int NOT NULL);");
        var root = WrittenNamesReader.Body(sql);
        var finder = new WrittenNamesFinder(root, new NameResolver(model), model, new NamePlace(new("body.sql", 1, 1, 1000, 1), SchemaSearch.Caller), StatementAccess.All);
        root.Accept(finder);

        var missed = new List<string>();
        Walk(root);
        Assert.Equal([], missed);

        void Walk(TSqlFragment node)
        {
            foreach (var (property, _) in Parts(node.GetType()).Where(p => !PassedOver.Contains($"{node.GetType().Name}.{p.Property.Name}")))
            {
                var value = property.GetValue(node);
                foreach (var part in value is System.Collections.IEnumerable list ? list.OfType<TSqlFragment>() : new[] { value }.OfType<TSqlFragment>())
                {
                    if (IsWord(part.GetType()))
                        continue;

                    // A statement's WITH is read through its queries, not as a node.
                    if (part is not (WithCtesAndXmlNamespaces or CommonTableExpression or XmlNamespaces or XmlNamespacesElement) && !finder.HasMet(part))
                        missed.Add($"{node.GetType().Name}.{property.Name}");
                    Walk(part);
                }
            }
        }
    }

    private static readonly HashSet<string> PassedOver =
        ["AddSensitivityClassificationStatement.Options", "AlterSecurityPolicyStatement.SecurityPolicyOptions", "BackupEncryptionOption.Encryptor",
         "ColumnEncryptionDefinition.Parameters", "CreateSecurityPolicyStatement.SecurityPolicyOptions", "ExternalTableDistributionOption.Value",
         "GenericConfigurationOption.GenericOptionState", "IndexDefinition.IndexType", "TableDistributionOption.Value", "TableIndexOption.Value",
         "UniqueConstraintDefinition.IndexType", "ViewDistributionOption.Value"];

    /// <summary>An identifier or a literal, which has no parts: <see cref="NamePropertiesTests"/> says who reads each.</summary>
    private static bool IsWord(Type type) => typeof(Identifier).IsAssignableFrom(type) || typeof(Literal).IsAssignableFrom(type);

    private static IEnumerable<(PropertyInfo Property, Type Held)> Parts(Type type) =>
        from property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
        where property.GetIndexParameters().Length == 0
        let isList = property.PropertyType.IsGenericType && property.PropertyType.GetGenericTypeDefinition() == typeof(IList<>)
        let held = isList ? property.PropertyType.GetGenericArguments()[0] : property.PropertyType
        where typeof(TSqlFragment).IsAssignableFrom(held) && (isList || property.CanWrite)
        select (property, held);

    private sealed class Met : TSqlFragmentVisitor
    {
        public HashSet<TSqlFragment> Nodes { get; } = new(ReferenceEqualityComparer.Instance);

        public override void Visit(TSqlFragment node) => Nodes.Add(node);
    }

    private static WrittenNames NamesOf(TSqlFragment node, IReadOnlyDictionary<Type, AccessRow> rows)
    {
        var model = WrittenNamesReader.Model("CREATE TABLE dbo.hive (id int NOT NULL);");
        return WrittenNames.In(node, new NameResolver(model), model, new NamePlace(new("body.sql", 1, 1, 1000, 1), SchemaSearch.Caller), rows);
    }
}
