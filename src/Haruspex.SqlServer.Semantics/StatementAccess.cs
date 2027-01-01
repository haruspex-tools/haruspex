using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// The closed list of what each kind of statement and table source does to the objects it names. A kind that isn't here is said not to be handled
/// (<see cref="UnfollowedReason.StatementNotHandled"/>), so a new one is never silent. Why it is a list, and not a search for names wherever they are:
/// docs/decisions/0281-what-each-statement-does-to-what-it-names-is-a-closed-list.md.
/// </summary>
internal static class StatementAccess
{
    /// <summary>The rows, by ScriptDom's type.</summary>
    public static IReadOnlyDictionary<Type, AccessRow> All { get; } = new Dictionary<Type, AccessRow>(
    [
        // ---- Queries, writes and the statements that hold them ----
        Module<SelectStatement>("reads its sources, and makes the table of INTO", (n, s) =>
        {
            if (s.Into is { } into)
                n.Object(into, NameUse.Writes, WriteOperations.Create, makes: true, ofCaller: true);
        }),
        Module<InsertStatement>("writes its target, which its specification says"),
        Module<UpdateStatement>("writes its target, which its specification says"),
        Module<DeleteStatement>("writes its target, which its specification says"),
        Module<MergeStatement>("writes its target, which its specification says"),
        Module<ExecuteStatement>("runs what its specification says"),
        Module<DeclareVariableStatement>("names types, and reads what its values read", (n, s) =>
        {
            foreach (var declared in s.Declarations)
                n.CursorValue(declared.Value);
        }),
        Module<DeclareTableVariableStatement>("names types, and what its defaults and checks call"),
        Module<SetVariableStatement>("reads what its value reads, takes a cursor, or sets a member of a value", (n, s) =>
        {
            n.CursorValue(s.Expression);
            n.MemberOf(s);
        }),
        Module<IfStatement>("holds statements"),
        Module<WhileStatement>("holds statements"),
        Module<BeginEndBlockStatement>("holds statements"),
        Module<BeginEndAtomicBlockStatement>("holds statements"),
        Module<TryCatchStatement>("holds statements"),
        Module<ReturnStatement>("reads what its value reads"),
        Module<PrintStatement>("reads what its value reads"),
        Module<ThrowStatement>("reads what its values read"),
        Module<RaiseErrorStatement>("reads what its values read"),
        Module<RaiseErrorLegacyStatement>("reads what its values read"),
        Module<WaitForStatement>("holds a statement, or waits"),
        Module<SetRowCountStatement>("reads a value"),
        Module<SetTextSizeStatement>("reads a value"),
        Module<SetErrorLevelStatement>("reads a value"),
        .. None("a step of the flow",
            typeof(BreakStatement), typeof(ContinueStatement), typeof(GoToStatement), typeof(LabelStatement), typeof(LineNoStatement)),
        .. None("a transaction",
            typeof(BeginTransactionStatement), typeof(CommitTransactionStatement), typeof(RollbackTransactionStatement), typeof(SaveTransactionStatement)),
        .. None("a setting of the session, or who it runs as",
            typeof(PredicateSetStatement), typeof(SetStatisticsStatement), typeof(SetOffsetsStatement), typeof(SetCommandStatement),
            typeof(SetTransactionIsolationLevelStatement), typeof(SetUserStatement), typeof(ExecuteAsStatement), typeof(RevertStatement)),

        // ---- Cursors ----
        Module<DeclareCursorStatement>("makes a cursor, whose query is read here", (n, s) => n.DeclaredCursor(s)),
        Module<OpenCursorStatement>("names a cursor, read where its name is"),
        Module<FetchCursorStatement>("names a cursor, read where its name is"),
        Module<CloseCursorStatement>("names a cursor, read where its name is"),
        Module<DeallocateCursorStatement>("names a cursor, read where its name is"),

        // ---- Rows without DML ----
        Caller<TruncateTableStatement>("empties a table", (n, s) => n.Object(s.TableName, NameUse.Writes, WriteOperations.Truncate)),
        Caller<BulkInsertStatement>("adds a file's rows", (n, s) => n.Object(s.To, NameUse.Writes, WriteOperations.Insert, how: "BULK INSERT", allColumns: true)),
        Caller<InsertBulkStatement>("adds the client's rows", (n, s) => n.Object(s.To, NameUse.Writes, WriteOperations.Insert, how: "INSERT BULK", allColumns: s.ColumnDefinitions.Count == 0)),
        Caller<CopyStatement>("adds a file's rows", (n, s) => n.Object(s.Into, NameUse.Writes, WriteOperations.Insert, how: "COPY INTO", allColumns: true)),
        Caller<ReadTextStatement>("reads a text column", (n, s) => n.ObjectOfColumn(s.Column, NameUse.Reads)),
        Caller<WriteTextStatement>("writes a text column", (n, s) => n.ObjectOfColumn(s.Column, NameUse.Writes, WriteOperations.Update, "WRITETEXT")),
        Caller<UpdateTextStatement>("writes a text column, and may read another", (n, s) =>
        {
            n.ObjectOfColumn(s.Column, NameUse.Writes, WriteOperations.Update, "UPDATETEXT");
            if (s.SourceColumn is { } source)
                n.ObjectOfColumn(source, NameUse.Reads);
        }),

        // ---- Tables, their indexes and their statistics ----
        Caller<CreateTableStatement>("makes a table", (n, s) =>
        {
            n.Define(s.SchemaObjectName, makes: true);
            if (s.CloneSource is { } cloned)
                n.Object(cloned, NameUse.Reads, allColumns: true);
        }),
        .. AlterTables(
            typeof(AlterTableAddTableElementStatement), typeof(AlterTableAlterColumnStatement), typeof(AlterTableDropTableElementStatement),
            typeof(AlterTableConstraintModificationStatement), typeof(AlterTableSetStatement), typeof(AlterTableRebuildStatement), typeof(AlterTableAlterIndexStatement),
            typeof(AlterTableAlterPartitionStatement), typeof(AlterTableChangeTrackingModificationStatement), typeof(AlterTableFileTableNamespaceStatement),
            typeof(AlterTableAddClusterByStatement)),
        Caller<AlterTableSwitchStatement>("moves the rows of one table into another", (n, s) =>
        {
            n.Define(s.SchemaObjectName);
            n.Define(s.TargetTable);
        }),
        Caller<AlterTableTriggerModificationStatement>("enables or disables triggers", (n, s) => n.Triggers(s.SchemaObjectName, [], s.TriggerNames, s.All)),
        Caller<EnableDisableTriggerStatement>("enables or disables triggers", (n, s) => n.Triggers(s)),
        .. Indexes(
            typeof(CreateIndexStatement), typeof(AlterIndexStatement), typeof(CreateXmlIndexStatement), typeof(CreateSelectiveXmlIndexStatement),
            typeof(CreateJsonIndexStatement), typeof(CreateVectorIndexStatement), typeof(CreateSemanticIndexStatement)),
        Caller<CreateColumnStoreIndexStatement>("changes a table's indexes", (n, s) => n.Define(s.OnName)),
        Caller<CreateSpatialIndexStatement>("changes a table's indexes", (n, s) => n.Define(s.Object)),
        Caller<DropIndexStatement>("changes a table's indexes", (n, s) =>
        {
            foreach (var clause in s.DropIndexClauses)
            {
                n.Define(clause switch
                {
                    DropIndexClause { Object: var table } => table,
                    BackwardsCompatibleDropIndexClause { Index: var table } => table,
                    _ => null,
                });
            }
        }),
        Caller<CreateStatisticsStatement>("names a table, whose statistics it makes", (n, s) => n.Object(s.OnName, NameUse.References)),
        Caller<UpdateStatisticsStatement>("names a table, whose statistics it reads again", (n, s) => n.Object(s.SchemaObjectName, NameUse.References)),
        Caller<DropStatisticsStatement>("names tables, whose statistics it drops", (n, s) => n.Each(s.Objects, NameUse.References)),
        Caller<SetIdentityInsertStatement>("names a table, and changes a setting of the session", (n, s) => n.Object(s.Table, NameUse.References)),
        Caller<RenameEntityStatement>("renames an object", (n, s) => n.Define(s.OldName)),
        .. None("a part of a table, which the statement around it names", typeof(IndexDefinition)),

        // ---- Other objects ----
        Caller<CreateSynonymStatement>("makes a synonym, and names what it stands for", (n, s) =>
        {
            n.Define(s.Name, makes: true);
            n.Object(s.ForName, NameUse.References);
        }),
        Caller<CreateSequenceStatement>("makes a sequence", (n, s) => n.Define(s.Name, makes: true)),
        Caller<AlterSequenceStatement>("changes a sequence", (n, s) => n.Define(s.Name)),
        Caller<CreateTypeTableStatement>("makes a type", (n, s) => n.Type(s.Name, NameUse.Writes, makes: true)),
        Caller<CreateTypeUddtStatement>("makes a type", (n, s) => n.Type(s.Name, NameUse.Writes, makes: true)),
        Caller<CreateTypeUdtStatement>("makes a type of an assembly", (n, s) =>
        {
            n.Type(s.Name, NameUse.Writes, makes: true);
            n.Assembly(s.AssemblyName?.Name, NameUse.References);
        }),
        Caller<DropTypeStatement>("drops a type", (n, s) => n.Type(s.Name, NameUse.Writes)),
        Caller<CreateXmlSchemaCollectionStatement>("makes an XML schema collection", (n, s) => n.XmlSchemaCollection(s.Name, NameUse.Writes, makes: true)),
        Caller<AlterXmlSchemaCollectionStatement>("changes an XML schema collection", (n, s) => n.XmlSchemaCollection(s.Name, NameUse.Writes)),
        Caller<DropXmlSchemaCollectionStatement>("drops an XML schema collection", (n, s) => n.XmlSchemaCollection(s.Name, NameUse.Writes)),
        Caller<CreateAssemblyStatement>("makes an assembly", (n, s) => n.Assembly(s.Name, NameUse.Writes, makes: true)),
        Caller<AlterAssemblyStatement>("changes an assembly", (n, s) => n.Assembly(s.Name, NameUse.Writes)),
        Caller<DropAssemblyStatement>("drops assemblies", (n, s) =>
        {
            foreach (var name in s.Objects)
                n.Assembly(name, NameUse.Writes);
        }),
        Caller<CreateAggregateStatement>("makes an aggregate of an assembly", (n, s) =>
        {
            n.Define(s.Name, makes: true, mayBeOfAnotherKind: true);
            n.Assembly(s.AssemblyName?.Name, NameUse.References);
        }),
        Caller<CreateDefaultStatement>("makes a default", (n, s) => n.Define(s.Name, makes: true, mayBeOfAnotherKind: true)),
        Caller<CreateRuleStatement>("makes a rule", (n, s) => n.Define(s.Name, makes: true, mayBeOfAnotherKind: true)),
        Caller<CreateSecurityPolicyStatement>("makes a security policy", (n, s) => n.Define(s.Name, makes: true, mayBeOfAnotherKind: true)),
        Caller<AlterSecurityPolicyStatement>("changes a security policy", (n, s) => n.Define(s.Name, mayBeOfAnotherKind: true)),
        Caller<CreateExternalTableStatement>("makes an external table, which the model doesn't hold", (n, s) => n.Define(s.SchemaObjectName, makes: true, mayBeOfAnotherKind: true)),
        .. Drops(false, typeof(DropTableStatement), typeof(DropViewStatement), typeof(DropProcedureStatement), typeof(DropFunctionStatement), typeof(DropSynonymStatement), typeof(DropSequenceStatement)),
        .. Drops(true, typeof(DropAggregateStatement), typeof(DropDefaultStatement), typeof(DropRuleStatement), typeof(DropSecurityPolicyStatement), typeof(DropExternalTableStatement)),
        Caller<DropTriggerStatement>("drops triggers", (n, s) => n.DroppedTriggers(s)),
        Caller<AlterSchemaStatement>("moves an object to another schema", (n, s) => n.Moved(s)),

        // ---- Definitions of modules, which the model holds where a script has them ----
        .. Modules(
            typeof(CreateProcedureStatement), typeof(AlterProcedureStatement), typeof(CreateOrAlterProcedureStatement),
            typeof(CreateFunctionStatement), typeof(AlterFunctionStatement), typeof(CreateOrAlterFunctionStatement),
            typeof(CreateExternalFunctionStatement), typeof(AlterExternalFunctionStatement), typeof(CreateOrAlterExternalFunctionStatement),
            typeof(CreateViewStatement), typeof(AlterViewStatement), typeof(CreateOrAlterViewStatement),
            typeof(CreateTriggerStatement), typeof(AlterTriggerStatement), typeof(CreateOrAlterTriggerStatement)),
        Caller<CreateSchemaStatement>("makes a schema, and may make objects in it", (n, s) =>
        {
            // What it makes without a schema is in the one it makes, which isn't followed.
            if (s.StatementList is { Statements.Count: > 0 })
                n.Unfollowed(UnfollowedReason.StatementNotHandled, "CREATE SCHEMA with objects", s);
        }),

        // ---- Permissions, owners, signatures and labels ----
        .. Permissions("names what the permission is on", typeof(GrantStatement), typeof(DenyStatement), typeof(RevokeStatement), typeof(GrantStatement80), typeof(DenyStatement80), typeof(RevokeStatement80), typeof(AlterAuthorizationStatement)), // cspell:disable-line (ScriptDom's names)
        Caller<AddSignatureStatement>("signs a module", (n, s) => n.Signed(s)),
        Caller<DropSignatureStatement>("takes a module's signature away", (n, s) => n.Signed(s)),
        Caller<AddSensitivityClassificationStatement>("labels columns", (n, s) => n.EachOfColumns(s.Columns)),
        Caller<DropSensitivityClassificationStatement>("takes columns' labels away", (n, s) => n.EachOfColumns(s.Columns)),

        // ---- Full-text ----
        Caller<CreateFullTextIndexStatement>("names a table, which it indexes", (n, s) => n.Object(s.OnName, NameUse.References)),
        Caller<AlterFullTextIndexStatement>("names a table, whose index it changes", (n, s) => n.Object(s.OnName, NameUse.References)),
        Caller<DropFullTextIndexStatement>("names a table, whose index it drops", (n, s) => n.Object(s.TableName, NameUse.References)),
        .. None("a full-text catalogue, stop list or property list, which is no node of the graph",
            typeof(CreateFullTextCatalogStatement), typeof(AlterFullTextCatalogStatement), typeof(DropFullTextCatalogStatement), typeof(CreateFullTextStopListStatement),
            typeof(AlterFullTextStopListStatement), typeof(DropFullTextStopListStatement), typeof(CreateSearchPropertyListStatement), typeof(AlterSearchPropertyListStatement),
            typeof(DropSearchPropertyListStatement)),

        // ---- Partitions ----
        Caller<AlterPartitionFunctionStatement>("changes each table on the function", (n, s) => n.Unfollowed(UnfollowedReason.PartitionFunction, "ALTER PARTITION FUNCTION", s)),
        Caller<AlterPartitionSchemeStatement>("changes where tables' next partitions go", (n, s) => n.Unfollowed(UnfollowedReason.PartitionFunction, "ALTER PARTITION SCHEME", s)),
        .. None("a partition function or scheme, which no table can be on while it is made or dropped",
            typeof(CreatePartitionFunctionStatement), typeof(DropPartitionFunctionStatement), typeof(CreatePartitionSchemeStatement), typeof(DropPartitionSchemeStatement)),

        // ---- Service Broker ----
        Caller<CreateQueueStatement>("makes a queue, which runs its activation procedure", (n, s) => n.Queue(s, makes: true)),
        Caller<AlterQueueStatement>("changes a queue, which runs its activation procedure", (n, s) => n.Queue(s, makes: false)),
        Caller<DropQueueStatement>("drops a queue", (n, s) => n.Define(s.Name, mayBeOfAnotherKind: true)),
        Caller<ReceiveStatement>("takes a queue's messages", (n, s) =>
        {
            n.Object(s.Queue, NameUse.Writes, WriteOperations.Delete, how: "RECEIVE", mayBeOfAnotherKind: true);
            n.Unfollowed(UnfollowedReason.ServiceBroker, "RECEIVE", s);
        }),
        Caller<GetConversationGroupStatement>("reads a queue", (n, s) =>
        {
            n.Object(s.Queue, NameUse.Reads, mayBeOfAnotherKind: true);
            n.Unfollowed(UnfollowedReason.ServiceBroker, "GET CONVERSATION GROUP", s);
        }),
        Caller<CreateServiceStatement>("names a queue", (n, s) => n.Object(s.QueueName, NameUse.References, mayBeOfAnotherKind: true)),
        Caller<AlterServiceStatement>("names a queue", (n, s) => n.Object(s.QueueName, NameUse.References, mayBeOfAnotherKind: true)),
        Caller<CreateMessageTypeStatement>("may name an XML schema collection", (n, s) => n.XmlSchemaCollection(s.XmlSchemaCollectionName, NameUse.References)),
        Caller<AlterMessageTypeStatement>("may name an XML schema collection", (n, s) => n.XmlSchemaCollection(s.XmlSchemaCollectionName, NameUse.References)),
        Caller<CreateEventNotificationStatement>("may name a queue, and sends a message to one for each event", (n, s) =>
        {
            n.Object(s.Scope?.QueueName, NameUse.References, mayBeOfAnotherKind: true);
            n.Unfollowed(UnfollowedReason.ServiceBroker, "CREATE EVENT NOTIFICATION", s);
        }),
        .. Broker(
            (typeof(BeginDialogStatement), "BEGIN DIALOG"), (typeof(SendStatement), "SEND"), (typeof(EndConversationStatement), "END CONVERSATION"),
            (typeof(MoveConversationStatement), "MOVE CONVERSATION"), (typeof(BeginConversationTimerStatement), "BEGIN CONVERSATION TIMER")),
        .. None("a contract, a route or another part of Service Broker that is no node of the graph",
            typeof(CreateContractStatement), typeof(DropContractStatement), typeof(DropMessageTypeStatement), typeof(DropServiceStatement), typeof(DropEventNotificationStatement),
            typeof(CreateRouteStatement), typeof(AlterRouteStatement), typeof(DropRouteStatement), typeof(CreateRemoteServiceBindingStatement),
            typeof(AlterRemoteServiceBindingStatement), typeof(DropRemoteServiceBindingStatement), typeof(CreateBrokerPriorityStatement), typeof(AlterBrokerPriorityStatement),
            typeof(DropBrokerPriorityStatement)),

        // ---- What other names depend on ----
        Caller<DbccStatement>("names an object in a string, by its command", (n, s) => n.Dbcc(s)),
        Caller<UseStatement>("changes the database that every later name is in", (n, s) => n.Unfollowed(UnfollowedReason.StatementNotHandled, "USE", s)),
        Caller<UseFederationStatement>("changes the database that every later name is in", (n, s) => n.Unfollowed(UnfollowedReason.StatementNotHandled, "USE FEDERATION", s)),
        Caller<AlterResourceGovernorStatement>("may name a function that classifies sessions", (n, s) => n.Object(s.ClassifierFunction, NameUse.References)),
        .. Any("text that ScriptDom was given and didn't parse", typeof(TSqlStatementSnippet), typeof(SelectStatementSnippet)),
        .. Any("a query over streams, which SQL Server doesn't run", typeof(CreateExternalStreamingJobStatement)),

        // ---- What names no object of the project ----
        .. None("a schema, which is no node of the graph: SQL Server drops only an empty one", typeof(DropSchemaStatement)),
        .. None("a key, a certificate or a credential",
            typeof(CreateMasterKeyStatement), typeof(AlterMasterKeyStatement), typeof(DropMasterKeyStatement), typeof(OpenMasterKeyStatement), typeof(CloseMasterKeyStatement),
            typeof(BackupMasterKeyStatement), typeof(RestoreMasterKeyStatement), typeof(AlterServiceMasterKeyStatement), typeof(BackupServiceMasterKeyStatement),
            typeof(RestoreServiceMasterKeyStatement), typeof(CreateSymmetricKeyStatement), typeof(AlterSymmetricKeyStatement), typeof(DropSymmetricKeyStatement),
            typeof(OpenSymmetricKeyStatement), typeof(CloseSymmetricKeyStatement), typeof(CreateAsymmetricKeyStatement), typeof(AlterAsymmetricKeyStatement),
            typeof(DropAsymmetricKeyStatement), typeof(CreateCertificateStatement), typeof(AlterCertificateStatement), typeof(DropCertificateStatement),
            typeof(BackupCertificateStatement), typeof(CreateColumnMasterKeyStatement), typeof(DropColumnMasterKeyStatement), typeof(CreateColumnEncryptionKeyStatement),
            typeof(AlterColumnEncryptionKeyStatement), typeof(DropColumnEncryptionKeyStatement), typeof(CreateDatabaseEncryptionKeyStatement),
            typeof(AlterDatabaseEncryptionKeyStatement), typeof(DropDatabaseEncryptionKeyStatement), typeof(CreateCredentialStatement), typeof(AlterCredentialStatement),
            typeof(DropCredentialStatement), typeof(CreateCryptographicProviderStatement), typeof(AlterCryptographicProviderStatement), typeof(DropCryptographicProviderStatement)),
        .. None("a login, a user or a role",
            typeof(CreateLoginStatement), typeof(AlterLoginAddDropCredentialStatement), typeof(AlterLoginEnableDisableStatement), typeof(AlterLoginOptionsStatement),
            typeof(DropLoginStatement), typeof(CreateUserStatement), typeof(AlterUserStatement), typeof(DropUserStatement), typeof(CreateRoleStatement), typeof(AlterRoleStatement),
            typeof(DropRoleStatement), typeof(CreateServerRoleStatement), typeof(AlterServerRoleStatement), typeof(DropServerRoleStatement), typeof(CreateApplicationRoleStatement),
            typeof(AlterApplicationRoleStatement), typeof(DropApplicationRoleStatement)),
        .. None("a database, its files or its settings",
            typeof(CreateDatabaseStatement), typeof(DropDatabaseStatement), typeof(AlterDatabaseAddFileStatement), typeof(AlterDatabaseAddFileGroupStatement),
            typeof(AlterDatabaseCollateStatement), typeof(AlterDatabaseModifyFileStatement), typeof(AlterDatabaseModifyFileGroupStatement), typeof(AlterDatabaseModifyNameStatement),
            typeof(AlterDatabasePerformCutoverStatement), typeof(AlterDatabaseRebuildLogStatement), typeof(AlterDatabaseRemoveFileStatement),
            typeof(AlterDatabaseRemoveFileGroupStatement), typeof(AlterDatabaseSetStatement), typeof(AlterDatabaseScopedConfigurationSetStatement),
            typeof(AlterDatabaseScopedConfigurationClearStatement), typeof(BackupDatabaseStatement), typeof(BackupTransactionLogStatement), typeof(RestoreStatement),
            typeof(CheckpointStatement), typeof(DiskStatement), typeof(CreateFederationStatement), typeof(AlterFederationStatement), typeof(DropFederationStatement)),
        .. None("the server, or a session of it",
            typeof(AlterServerConfigurationStatement), typeof(AlterServerConfigurationSetBufferPoolExtensionStatement), typeof(AlterServerConfigurationSetDiagnosticsLogStatement),
            typeof(AlterServerConfigurationSetExternalAuthenticationStatement), typeof(AlterServerConfigurationSetFailoverClusterPropertyStatement),
            typeof(AlterServerConfigurationSetHadrClusterStatement), typeof(AlterServerConfigurationSetSoftNumaStatement), typeof(ReconfigureStatement), typeof(ShutdownStatement), // cspell:disable-line (ScriptDom's names)
            typeof(KillStatement), typeof(KillStatsJobStatement), typeof(KillQueryNotificationSubscriptionStatement), typeof(CreateEndpointStatement), typeof(AlterEndpointStatement),
            typeof(DropEndpointStatement), typeof(CreateAvailabilityGroupStatement), typeof(AlterAvailabilityGroupStatement), typeof(DropAvailabilityGroupStatement)),
        .. None("the resource governor's pools, groups and classifiers",
            typeof(ResourcePoolStatement), typeof(CreateResourcePoolStatement), typeof(AlterResourcePoolStatement), typeof(DropResourcePoolStatement),
            typeof(ExternalResourcePoolStatement), typeof(CreateExternalResourcePoolStatement), typeof(AlterExternalResourcePoolStatement), typeof(DropExternalResourcePoolStatement),
            typeof(CreateWorkloadGroupStatement), typeof(AlterWorkloadGroupStatement), typeof(DropWorkloadGroupStatement), typeof(CreateWorkloadClassifierStatement),
            typeof(DropWorkloadClassifierStatement)),
        .. None("an audit of the server, or an event session",
            typeof(CreateServerAuditStatement), typeof(AlterServerAuditStatement), typeof(DropServerAuditStatement), typeof(CreateServerAuditSpecificationStatement),
            typeof(AlterServerAuditSpecificationStatement), typeof(DropServerAuditSpecificationStatement), typeof(DropDatabaseAuditSpecificationStatement),
            typeof(EventSessionStatement), typeof(CreateEventSessionStatement), typeof(AlterEventSessionStatement), typeof(DropEventSessionStatement)),
        .. Permissions("may name objects it audits", typeof(CreateDatabaseAuditSpecificationStatement), typeof(AlterDatabaseAuditSpecificationStatement)),
        .. None("an external source, model, library, language, file format or stream, which is no node of the graph",
            typeof(CreateExternalDataSourceStatement), typeof(AlterExternalDataSourceStatement), typeof(DropExternalDataSourceStatement), typeof(CreateExternalFileFormatStatement),
            typeof(DropExternalFileFormatStatement), typeof(CreateExternalLanguageStatement), typeof(AlterExternalLanguageStatement), typeof(DropExternalLanguageStatement),
            typeof(CreateExternalLibraryStatement), typeof(AlterExternalLibraryStatement), typeof(DropExternalLibraryStatement), typeof(CreateExternalModelStatement),
            typeof(AlterExternalModelStatement), typeof(DropExternalModelStatement), typeof(CreateExternalStreamStatement), typeof(DropExternalStreamStatement),
            typeof(DropExternalStreamingJobStatement)),

        // ---- Table sources ----
        Module<NamedTableReference>("reads an object", (n, s) => n.Source(s)),
        Module<SchemaObjectFunctionTableReference>("runs a function", (n, s) => n.Source(s)),
        Module<FullTextTableReference>("reads a table", (n, s) => n.Object(s.TableName, NameUse.Reads, allColumns: WrittenNamesFinder.TakesAll(s.Columns))),
        Module<SemanticTableReference>("reads a table", (n, s) => n.Object(s.TableName, NameUse.Reads, allColumns: WrittenNamesFinder.TakesAll(s.Columns))),
        Module<ChangeTableChangesTableReference>("reads a table's changes", (n, s) => n.Object(s.Target, NameUse.Reads)),
        Module<ChangeTableVersionTableReference>("reads a table's changes", (n, s) => n.Object(s.Target, NameUse.Reads)),
        Module<OpenXmlTableReference>("may take its columns from a table", (n, s) => n.Object(s.TableName, NameUse.References, allColumns: true)),
        Module<BuiltInFunctionTableReference>("runs one of the server's functions", (n, s) => n.BuiltIn(s.Name, s.Parameters)),
        Module<GlobalFunctionTableReference>("runs one of the server's functions, or below the level that has it another of its name", (n, s) => n.Source(s, s.Name)),
        Module<OpenJsonTableReference>("runs one of the server's functions, or below the level that has it another of its name", (n, s) => n.Source(s, null)),
        Module<OpenQueryTableReference>("runs a query on another server", (n, s) => n.Unfollowed(UnfollowedReason.RunsElsewhere, "OPENQUERY", s, s.LinkedServer)),
        Module<OpenRowsetTableReference>("reads another server, by an object's name or a query", (n, s) =>
            n.Unfollowed(s.Object is null ? UnfollowedReason.RunsElsewhere : UnfollowedReason.ReadsElsewhere, "OPENROWSET", s, s.Object)),
        Module<AdHocTableReference>("reads another server's object", (n, s) => n.Unfollowed(UnfollowedReason.ReadsElsewhere, "OPENDATASOURCE", s, s.Object?.SchemaObjectName)),
        Module<InternalOpenRowset>("reads what only the server's own code may", (n, s) => n.Unfollowed(UnfollowedReason.StatementNotHandled, "OPENROWSET of the server's own", s)),
        Module<BulkOpenRowset>("reads files", (n, s) => n.Unfollowed(UnfollowedReason.ReadsElsewhere, "OPENROWSET BULK", s)),
        Module<OpenRowsetCosmos>("reads another service", (n, s) => n.Unfollowed(UnfollowedReason.ReadsElsewhere, "OPENROWSET of Cosmos DB", s)),
        Module<PivotedTableReference>("reads the source in it, and may run an aggregate", (n, s) => n.Aggregate(s.AggregateFunctionIdentifier)),
        .. None("holds other sources, which are read as they are met",
            typeof(QualifiedJoin), typeof(UnqualifiedJoin), typeof(JoinParenthesisTableReference), typeof(OdbcQualifiedJoinTableReference), typeof(UnpivotedTableReference),
            typeof(QueryDerivedTable), typeof(DataModificationTableReference), typeof(PredictTableReference), typeof(VectorSearchTableReference)),
        .. None("reads values, or a variable",
            typeof(InlineDerivedTable), typeof(VariableTableReference), typeof(VariableMethodCallTableReference),
            typeof(AIGenerateChunksTableReference), typeof(AIGenerateFixedChunksTableReference)),
    ]);

    private static KeyValuePair<Type, AccessRow> Module<T>(string reason, Action<WrittenNamesFinder, T>? read = null)
        where T : TSqlFragment =>
        new(typeof(T), Row(reason, read) with { InModule = true });

    private static KeyValuePair<Type, AccessRow> Caller<T>(string reason, Action<WrittenNamesFinder, T> read)
        where T : TSqlFragment =>
        new(typeof(T), Row(reason, read));

    private static AccessRow Row<T>(string reason, Action<WrittenNamesFinder, T>? read)
        where T : TSqlFragment =>
        new(reason, read is null ? null : (names, node) => read(names, (T)node));

    private static IEnumerable<KeyValuePair<Type, AccessRow>> Each<T>(string reason, Action<WrittenNamesFinder, T>? read, params Type[] types)
        where T : TSqlFragment =>
        types.Select(t => new KeyValuePair<Type, AccessRow>(t, Row(reason, read)));

    private static IEnumerable<KeyValuePair<Type, AccessRow>> None(string reason, params Type[] types) => Each<TSqlFragment>(reason, null, types);

    private static IEnumerable<KeyValuePair<Type, AccessRow>> Any(string reason, params Type[] types) =>
        Each<TSqlFragment>(reason, (names, node) => names.Unfollowed(UnfollowedReason.StatementNotHandled, node.GetType().Name, node), types);

    private static IEnumerable<KeyValuePair<Type, AccessRow>> AlterTables(params Type[] types) =>
        Each<AlterTableStatement>("changes a table", (names, node) => names.Define(node.SchemaObjectName), types);

    private static IEnumerable<KeyValuePair<Type, AccessRow>> Indexes(params Type[] types) =>
        Each<IndexStatement>("changes a table's indexes", (names, node) => names.Define(node.OnName), types);

    private static IEnumerable<KeyValuePair<Type, AccessRow>> Drops(bool mayBeOfAnotherKind, params Type[] types) =>
        Each<DropObjectsStatement>("drops objects", (names, node) => names.Each(node.Objects, NameUse.Writes, WriteOperations.Define, mayBeOfAnotherKind), types);

    private static IEnumerable<KeyValuePair<Type, AccessRow>> Modules(params Type[] types) =>
        Each<TSqlStatement>("defines a module, whose text is its own", (names, node) => names.Module(node), types);

    private static IEnumerable<KeyValuePair<Type, AccessRow>> Permissions(string reason, params Type[] types) => Each<TSqlFragment>(reason, null, types);

    private static IEnumerable<KeyValuePair<Type, AccessRow>> Broker(params (Type Type, string What)[] types) =>
        types.SelectMany(t => Each<TSqlFragment>("may start a queue's procedure", (names, node) => names.Unfollowed(UnfollowedReason.ServiceBroker, t.What, node), t.Type));
}
