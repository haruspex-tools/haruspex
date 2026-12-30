using System.Globalization;
using System.Xml.Linq;
using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Sources.Dacpacs;

/// <summary>
/// Reads one package's elements into what the database's sources declare (<see cref="SchemaDeclarations"/>, the same a folder's
/// scripts fill), so that the passes after reading and the model are one for a folder and a package. Every element is read,
/// passed over for a reason given here, or counted in one note, so none is lost in silence.
/// </summary>
internal static class PackageReader
{
    /// <summary>
    /// Elements passed over without a word, since none says anything haruspex can claim from: security (users, roles, logins,
    /// permissions, row-level security, which filters rows but never changes a column), storage (filegroups, partitions,
    /// compression), schemas, statistics and indexes' storage, and defaults (a
    /// column's <c>DEFAULT</c> decides what an insert writes when given nothing, not what a column can hold). A permission can
    /// change what a procedure returns: a caller without <c>UNMASK</c> reads a masked column's mask. But a grant of it says nothing
    /// of the callers, whom no package names, so it is passed over too; the config file declares whether they hold it, and the
    /// mask itself is read with its column (<see cref="TableReader.Column"/>).
    /// </summary>
    private static readonly HashSet<string> Irrelevant = new(StringComparer.Ordinal)
    {
        "SqlUser", "SqlRole", "SqlRoleMembership", "SqlLogin", "SqlPermissionStatement", "SqlApplicationRole",
        "SqlFilegroup", "SqlFile", "SqlPartitionFunction", "SqlPartitionScheme",
        "SqlStatistic", ModelXml.SqlDefaultConstraint, "SqlFullTextCatalog",
        "SqlFullTextStopList", "SqlDatabaseCredential", "SqlMasterKey", "SqlCertificate", "SqlSymmetricKey",
        "SqlAsymmetricKey", ModelXml.SqlDatabaseOptions,
    };

    /// <summary>The parts of a table that live in elements of their own, read with it (<see cref="TableReader"/>).</summary>
    private static readonly HashSet<string> TableParts = new(StringComparer.Ordinal)
    {
        ModelXml.SqlCheckConstraint, ModelXml.SqlPrimaryKeyConstraint, ModelXml.SqlUniqueConstraint, ModelXml.SqlIndex, ModelXml.SqlForeignKeyConstraint,
        ModelXml.SqlFullTextIndex,
    };

    private static readonly HashSet<string> Modules = new(StringComparer.Ordinal)
    {
        ModelXml.SqlProcedure, ModelXml.SqlScalarFunction, ModelXml.SqlInlineTableValuedFunction, ModelXml.SqlMultiStatementTableValuedFunction,
        ModelXml.SqlView, ModelXml.SqlDmlTrigger,
    };

    /// <summary>Reads the package's schema into <paramref name="into"/>.</summary>
    /// <param name="package">The package.</param>
    /// <param name="into">What the database's sources declare.</param>
    /// <param name="quiet">Whether to leave out the note of what isn't modelled, for a package of the system's objects.</param>
    /// <param name="declaredBuild">Whether the config file declares it built from a project (<c>builds</c>), so that its key constraints hold.</param>
    public static void Read(DacPackage package, SchemaDeclarations into, bool quiet = false, bool declaredBuild = false)
    {
        into.Spellings.Add(package.Name, package.Model);
        var elements = package.Model.Elements(ModelXml.Name("Element")).ToList();
        var parts = elements.Where(e => TableParts.Contains(ModelXml.TypeOf(e))).ToLookup(Owner, StringComparer.Ordinal);

        // A table's defaults are read apart from its other parts, whose places in a location count only those parts (PackageLocation).
        var defaults = elements.Where(e => ModelXml.TypeOf(e) == ModelXml.SqlDefaultConstraint).ToLookup(Owner, StringComparer.Ordinal);

        // A package built for a warehouse holds keys the engine never checks, and no property haruspex reads says so, so none holds.
        var sqlServer = package.Dsp.Length == 0 || TargetPlatform.IsSqlServer(package.Dsp);
        if (!sqlServer)
            into.Diagnostics.Add(SourceCodes.OtherPlatform.At(new FileLocation(package.Path), TargetPlatform.Warning(package.Name, package.Dsp)));
        var tables = new TableReader(package.Name, package.Origin, sqlServer && (declaredBuild || package.Origin == PackageOrigin.Built), into.Diagnostics, sqlServer);
        var statements = into.Keeper is { } keeper ? new PackageStatements(keeper, package.Name) : null;
        var modules = new List<XElement>();
        var ddlTriggers = new List<XElement>();
        var notModelled = new SortedDictionary<string, int>(StringComparer.Ordinal);
        HashSet<ObjectName> tableFunctions = [.. Named(elements, ModelXml.SqlInlineTableValuedFunction), .. Named(elements, ModelXml.SqlMultiStatementTableValuedFunction)];
        var defined = new PackageObjects(
            Named(elements, ModelXml.SqlTable),
            Named(elements, ModelXml.SqlView),
            tableFunctions,
            new HashSet<ObjectName>([.. tableFunctions, .. Named(elements, ModelXml.SqlScalarFunction)]),
            Named(elements, ModelXml.SqlProcedure));
        foreach (var element in elements)
        {
            var type = ModelXml.TypeOf(element);
            switch (type)
            {
                case ModelXml.SqlSchema:
                    into.Schemas.Add(new CreatedSchema(ElementName.Last(ModelXml.Named(element))));
                    break;
                case ModelXml.SqlTable:
                    var (table, keys, added) = tables.Read(element, [.. parts[ModelXml.NameOf(element) ?? ""]], [.. defaults[ModelXml.NameOf(element) ?? ""]]);
                    into.Define(into.Tables, table.Name, table, table.Span.Start);
                    into.CascadingKeys.AddRange(keys);
                    into.AddedConstraints.AddRange(added);
                    statements?.Table(element, [.. parts[ModelXml.NameOf(element) ?? ""]], [.. defaults[ModelXml.NameOf(element) ?? ""]]);
                    break;
                case ModelXml.SqlTableType:
                    var tableType = tables.ReadType(element);
                    into.Define(into.UserTypes, tableType.Name, tableType, tableType.Span.Start);
                    break;
                case ModelXml.SqlUserDefinedDataType or ModelXml.SqlUserDefinedType:
                    var userType = UserType(element, package.Name);
                    into.Define(into.UserTypes, userType.Name, userType with { IsPackaged = true }, userType.Span.Start);
                    break;
                case ModelXml.SqlSynonym when Synonym(element, package.Name, into.Diagnostics) is { } synonym:
                    into.Synonyms.TryAdd(synonym.Name, synonym);
                    break;
                case ModelXml.SqlXmlSchemaCollection:
                    var collection = XmlSchemaCollection(element, package.Name);
                    into.Define(into.XmlSchemaCollections, collection.Name, collection, collection.Span.Start);
                    break;
                case ModelXml.SqlAssembly:
                    into.Define(Assembly(element, package.Name));
                    break;
                case ModelXml.SqlSequence:
                    var sequence = Sequence(element, package.Name);
                    into.Define(into.Sequences, sequence.Name, sequence, sequence.Span.Start);
                    break;
                case ModelXml.SqlColumnStoreIndex:
                    ReadKeyScan(element, isColumnstore: true, package.Name, into);
                    break;
                case ModelXml.SqlIndex when IndexedObject(element) is not { } on || !defined.IsTable(on):
                    ReadKeyScan(element, isColumnstore: false, package.Name, into);
                    statements?.Other(element);
                    break;
                case ModelXml.SqlForeignKeyConstraint when ElementName.ObjectOrNull(Owner(element)) is null:
                    // One whose own table the package leaves out is read with no table, and may be of any.
                    if (TableReader.Cascading(element, WrittenName.Any, PackageLocation.Whole(package.Name + "/" + ModelXml.NameOf(element), 1).Start) is { } unplaced)
                        into.CascadingKeys.Add(unplaced);
                    statements?.Other(element);
                    break;
                case ModelXml.SqlSecurityPolicy:
                    // A predicate whose table the package leaves empty may be of any.
                    foreach (var predicate in ModelXml.Elements(element, ModelXml.Predicates))
                        into.KeyScans.AddPolicy(ModelXml.References(predicate, ModelXml.TargetObject).Select(t => ElementName.ObjectOrNull(ModelXml.NameOf(t))).FirstOrDefault(), ElementName.Object(ModelXml.Named(element)));
                    statements?.Other(element);
                    break;
                case ModelXml.SqlExtendedProperty:
                    if (PackageProperties.Read(element, package.Name, defined) is { } property)
                        into.ExtendedProperties.Add(property);
                    break;
                case ModelXml.SqlDatabaseDdlTrigger or ModelXml.SqlServerDdlTrigger:
                    ddlTriggers.Add(element);
                    break;
                case var module when Modules.Contains(module):
                    modules.Add(element);
                    break;
                case var _ when TableParts.Contains(type) || Irrelevant.Contains(type):
                    break;
                default:
                    notModelled[type] = notModelled.GetValueOrDefault(type) + 1;
                    statements?.Other(element);
                    break;
            }
        }

        ReadModules(modules, package.Name, into, notModelled);
        ReadDdlTriggers(ddlTriggers, package.Name, into);

        // Its deployment scripts, which a deployment runs every time, for what they change (DeploymentScripts).
        foreach (var (part, text) in package.Deployment)
            DeploymentScripts.Read(text, package.Name + "/" + part, into);
        if (notModelled.Count > 0 && !quiet)
        {
            var counts = string.Join(", ", notModelled.Select(n => $"{n.Value.ToString(CultureInfo.InvariantCulture)} {n.Key}"));
            into.Diagnostics.Add(SourceCodes.NotModelled.At(new FileLocation(package.Path), $"{package.Name} holds elements haruspex doesn't model, which are passed over: {counts}."));
        }
    }

    /// <summary>
    /// The database's settings, from the package's <c>SqlDatabaseOptions</c>; null when it has none, or names no collation. The
    /// compatibility level is written there when it differs from the provider's, and otherwise in the header, or for an extract
    /// nowhere (<see cref="DacPackage.CompatibilityMode"/>). Each option is written only when it differs from DacFx's default,
    /// which is on for <c>ANSI_PADDING</c> and <c>QUOTED_IDENTIFIER</c> and off for the rest (observed: projects with every option
    /// on and every option off).
    /// </summary>
    public static DatabaseSettings? Settings(DacPackage package)
    {
        var options = package.Model.Elements(ModelXml.Name("Element")).FirstOrDefault(e => ModelXml.TypeOf(e) == ModelXml.SqlDatabaseOptions);
        if (options is null || ModelXml.Property(options, ModelXml.Collation) is not { } collation)
            return null;
        bool On(string name) => ModelXml.IsTrue(options, name);
        bool OnUnlessOff(string name) => ModelXml.Property(options, name) != "False";
        return new DatabaseSettings(
            collation,
            TypeSpecifier.Number(options, ModelXml.CompatibilityMode) ?? package.CompatibilityMode,
            On(ModelXml.IsAnsiNullsOn),
            On(ModelXml.IsAnsiNullDefaultOn),
            OnUnlessOff(ModelXml.IsAnsiPaddingOn),
            On(ModelXml.IsAnsiWarningsOn),
            On(ModelXml.IsArithAbortOn),
            On(ModelXml.IsConcatNullYieldsNullOn),
            On(ModelXml.IsNumericRoundAbortOn),
            OnUnlessOff(ModelXml.IsQuotedIdentifierOn))
        {
            CatalogCollation = CatalogCollationOf(options),
        };
    }

    /// <summary>
    /// The collation the database's names compare by, where the package says: contained (<c>1</c>), or one of the two values
    /// <c>CATALOG_COLLATION</c> takes, as DacFx numbers them. Null otherwise, which says nothing: DacFx writes the option for Azure SQL
    /// Database alone, and leaves it out of an extract of a database that has one of its own (observed, 24 Dec 2026).
    /// </summary>
    private static string? CatalogCollationOf(XElement options) => (ModelXml.Property(options, ModelXml.Containment), ModelXml.Property(options, ModelXml.CatalogCollation)) switch
    {
        ("1", _) => CatalogCollations.Contained,
        (_, "0") => CatalogCollations.DatabaseDefault,
        (_, "2") => CatalogCollations.Latin1,
        _ => null,
    };

    /// <summary>
    /// The modules, parsed in parallel (parsing is most of a large package's reading time) and added in the package's order,
    /// so the outcome doesn't depend on which finishes first. Each body is searched, as a folder's script is, for every statement
    /// in it that weakens a claim about a table (<see cref="WeakeningStatements"/>): a load procedure that turns checks or a key
    /// off is in the package as it is in the project.
    /// </summary>
    /// <param name="modules">The modules' elements, in the package's order.</param>
    /// <param name="package">The package's file name, for locations.</param>
    /// <param name="into">What the database's sources declare.</param>
    /// <param name="notModelled">The count of elements not read, by kind, which a module with neither text nor a reason to be read without it joins.</param>
    private static void ReadModules(List<XElement> modules, string package, SchemaDeclarations into, SortedDictionary<string, int> notModelled)
    {
        var read = modules
            .AsParallel()
            .AsOrdered()
            .Select(element =>
            {
                var diagnostics = new List<Diagnostic>();
                // Another number of a numbered procedure is an element named after its group's, whose own name finds its text
                // (PackageLines); without its text, as an encrypted one's in an extract, the name is all that says which it is.
                var number = ModelXml.TypeOf(element) == ModelXml.SqlProcedure && ElementName.Parts(ModelXml.Named(element)) is [_, _, var written] ? written : null;
                var name = ElementName.Object(ModelXml.Named(element));
                var file = number is null ? PackageLocation.File(package, name) : PackageLocation.File(package, name, number);
                var module = ModuleTextReader.Read(element, file, diagnostics, out var parsed);
                var other = number is null ? null : new OtherNumber(name, number, module?.Span.Start ?? PackageLocation.Whole(file, 1).Start);
                return (Element: element, File: file, Module: other is null ? module : null, Other: other, Parsed: parsed, Diagnostics: diagnostics);
            })
            .ToList();
        foreach (var (element, file, module, other, parsed, diagnostics) in read)
        {
            into.Diagnostics.AddRange(diagnostics);
            if (parsed is not null)
                WeakeningStatements.Read(parsed, file, into, deployment: false, []);
            else if (ModelXml.TypeOf(element) switch { ModelXml.SqlProcedure => ModuleKind.Procedure, ModelXml.SqlDmlTrigger => ModuleKind.TableTrigger, _ => (ModuleKind?)null } is { } unread)
                Unread(element, unread, into);
            if (other is not null)
            {
                into.OtherNumbers.Add(other);
                continue;
            }

            if (module is null && diagnostics.Count == 0)
            {
                var kind = $"{ModelXml.TypeOf(element)} without its text";
                notModelled[kind] = notModelled.GetValueOrDefault(kind) + 1;
                into.Keeper?.Miss(ModelXml.TypeOf(element), PackageLocation.Whole(file, 1).Start);
            }

            switch (module)
            {
                case Procedure procedure:
                    into.Define(into.Procedures, procedure.Name, procedure, procedure.Span.Start);
                    break;
                case Function function:
                    into.Define(into.Functions, function.Name, function, function.Span.Start);
                    break;
                case View view:
                    if (!into.Views.TryGetValue(view.Name, out var definitions))
                        into.Views[view.Name] = definitions = [];
                    definitions.Add(new ViewDefinition(view, RedefiningStatement.CreateView));
                    break;
                case Trigger trigger:
                    into.Triggers.Add(trigger);
                    break;
                case null:
                    break;
            }
        }
    }

    /// <summary>
    /// The triggers on the database and the server, each body searched as a module's is (<see cref="ReadModules"/>): one may turn a
    /// check off for every statement that fires it.
    /// </summary>
    private static void ReadDdlTriggers(List<XElement> triggers, string package, SchemaDeclarations into)
    {
        foreach (var element in triggers)
        {
            var file = PackageLocation.File(package, ElementName.Last(ModelXml.Named(element)));
            if (ModuleTextReader.ReadDdlTrigger(element, file, into.Diagnostics, out var parsed) is { } trigger)
                into.DdlTriggers.Add(trigger);
            if (parsed is not null)
                WeakeningStatements.Read(parsed, file, into, deployment: false, []);
            else
                Unread(element, ModuleKind.DatabaseTrigger, into);
        }
    }

    /// <summary>
    /// The table or view an index is of: what its relationship names, or, where the package leaves that empty, as a package of Microsoft's
    /// <c>msdb</c> does, the first two parts of the index's own name. Null when neither says, so that it may be any.
    /// </summary>
    /// <remarks>A table's keys are read by the relationship alone (<see cref="Owner"/>), since a package that leaves it empty leaves the index's columns empty too.</remarks>
    private static ObjectName? IndexedObject(XElement index) =>
        ElementName.ObjectOrNull(Owner(index)) ?? (ModelXml.NameOf(index) is { } name && ElementName.Parts(name).Count > 2 ? ElementName.Object(name) : null);

    /// <summary>
    /// A columnstore index, or an index of a view (<see cref="KeyScans"/>). One the package marks as disabled is passed over: the server reads neither
    /// (observed: A_disabled_columnstore_index_or_view_index_leaves_a_lookup_by_key_a_seek).
    /// </summary>
    private static void ReadKeyScan(XElement index, bool isColumnstore, string package, SchemaDeclarations into)
    {
        if (ModelXml.IsTrue(index, ModelXml.IsDisabled))
            return;
        var on = IndexedObject(index);
        var name = ModelXml.Named(index);
        into.KeyScans.AddIndex(
            on,
            ElementName.Last(name),
            ModelXml.IsTrue(index, ModelXml.IsClustered),
            isColumnstore,
            ModelXml.IsTrue(index, ModelXml.IsUnique),
            PackageLocation.Whole(on is { } of ? PackageLocation.File(package, of) : package + "/" + name, 1).Start);
    }

    /// <summary>
    /// What a procedure or a trigger that wasn't parsed may do to a transaction: what its text has the words for, or, where an extract has no text for one
    /// that is encrypted, anything. One that isn't T-SQL (a CLR module) is assumed to do none of it, as is every module the source doesn't have.
    /// </summary>
    private static void Unread(XElement element, ModuleKind kind, SchemaDeclarations into)
    {
        var text = ModuleTextReader.Text(element);
        into.ModuleTransactions.Add(kind, text is not null || ModelXml.IsTrue(element, ModelXml.IsEncrypted) ? ModuleTransactions.Said(text) : TransactionEffects.None);
    }

    /// <summary>The names of the package's elements of one type.</summary>
    private static HashSet<ObjectName> Named(IEnumerable<XElement> elements, string type) =>
        [.. elements.Where(e => ModelXml.TypeOf(e) == type).Select(e => ElementName.Object(ModelXml.Named(e)))];

    /// <summary>The table a part of one names (a constraint's <c>DefiningTable</c>, an index's <c>IndexedObject</c>), as written.</summary>
    private static string Owner(XElement part) =>
        ModelXml.References(part, ModelXml.DefiningTable).Concat(ModelXml.References(part, ModelXml.IndexedObject))
            .Select(ModelXml.NameOf).FirstOrDefault() ?? "";

    /// <summary>
    /// An alias type, with its base type from its own element's properties and its nullability as declared (<c>IsNullable</c>
    /// false for NOT NULL, true for NULL, absent for neither); or a CLR type.
    /// </summary>
    private static UserType UserType(XElement element, string package)
    {
        var name = ElementName.Object(ModelXml.Named(element));
        var span = PackageLocation.Whole(PackageLocation.File(package, name), 1);
        if (ModelXml.TypeOf(element) == ModelXml.SqlUserDefinedType || TypeSpecifier.Read(element) is not { } baseType)
        {
            return new ClrType(name, span)
            {
                Assembly = ModelXml.References(element, ModelXml.Assembly).Select(a => ElementName.Last(ModelXml.Named(a))).FirstOrDefault(),
                Class = ModelXml.Property(element, ModelXml.ClassName),
            };
        }
        var nullability = ModelXml.Property(element, ModelXml.IsNullable) switch
        {
            "False" => DeclaredNullability.NotNull,
            "True" => DeclaredNullability.Null,
            _ => DeclaredNullability.NotDeclared,
        };
        return new AliasType(name, span, baseType, nullability);
    }

    /// <summary>
    /// An assembly, with its definition when the package holds its bytes in one source (a build or an extract writes them as a
    /// binary literal) and a permission set this reader knows. DacFx writes the permission set as its <c>AssemblyPermissionSet</c>
    /// enumeration's number (1 safe, 2 external access, 3 unsafe, read from DacFx's own metadata), and leaves it out for safe, the
    /// default, as it leaves out every property at its default (observed in <c>versions/kiln-clr-extract.dacpac</c>).
    /// </summary>
    private static ClrAssembly Assembly(XElement element, string package)
    {
        var name = ElementName.Last(ModelXml.Named(element));
        var span = PackageLocation.Whole(package + "/" + ModelXml.Named(element), 1);
        ClrPermissionSet? permissionSet = ModelXml.Property(element, ModelXml.PermissionSet) switch
        {
            null or "1" => ClrPermissionSet.Safe,
            "2" => ClrPermissionSet.ExternalAccess,
            "3" => ClrPermissionSet.Unsafe,
            _ => null,
        };
        var sources = ModelXml.Elements(element, ModelXml.AssemblySources).Where(s => ModelXml.TypeOf(s) == ModelXml.SqlAssemblySource).ToList();
        var definition = permissionSet is { } set && sources is [var source] && ModelXml.Property(source, ModelXml.Source) is { } literal && ClrAssemblyImage.Bytes(literal) is { } bytes
            ? ClrAssemblyImage.Read(name, bytes, set)
            : null;
        return new ClrAssembly(name, span, definition);
    }

    /// <summary>
    /// An XML schema collection, with its schemas as the package holds them: one literal, every schema <c>ADD</c> gave it joined
    /// into it, as a build or an extract writes it; none known when it isn't a string literal.
    /// </summary>
    private static XmlSchemaCollection XmlSchemaCollection(XElement element, string package)
    {
        var name = ElementName.Object(ModelXml.Named(element));
        var (read, text, isNational, _) = PackageProperties.Value(ModelXml.Property(element, ModelXml.SchemaExpression));
        return new XmlSchemaCollection(name, PackageLocation.Whole(PackageLocation.File(package, name), 1), read && text is not null ? [text] : []) { WithoutN = read && text is not null && !isNational ? [text] : [] };
    }

    /// <summary>
    /// A sequence, with its type from its specifier: a build writes none for a sequence that declares none, which the server
    /// takes as <c>bigint</c> (observed: a sequence without <c>AS</c> built with Microsoft.Build.Sql 2.3.0, in
    /// <c>tests/dacpacs/turnstile</c>), and an alias type by its name. A specifier it can't read leaves the type unknown.
    /// </summary>
    private static Sequence Sequence(XElement element, string package)
    {
        var name = ElementName.Object(ModelXml.Named(element));
        var type = ModelXml.Elements(element, ModelXml.TypeSpecifier).FirstOrDefault() is { } specifier ? TypeSpecifier.Read(specifier) : Model.Sequence.Undeclared;
        return new Sequence(name, PackageLocation.Whole(PackageLocation.File(package, name), 1), type) { Creation = PackageCreation.OfSequence(element), IsPackaged = true };
    }

    /// <summary>A synonym, with the name it stands for parsed from its script as written; null, reported, when it doesn't parse.</summary>
    private static Synonym? Synonym(XElement element, string package, List<Diagnostic> diagnostics)
    {
        var name = ElementName.Object(ModelXml.Named(element));
        var span = PackageLocation.Whole(PackageLocation.File(package, name), 1);
        var script = ModelXml.Property(element, ModelXml.ForObjectScript) ?? "";
        using var reader = new StringReader(script);
        var target = new Syntax.SqlParser(true).ParseSchemaObjectName(reader, out var errors);
        foreach (var (error, message) in Syntax.SyntaxErrors.Shown(errors, script))
            diagnostics.Add(new Diagnostic(SourceCodes.Of(error), message, new SourceLocation(span.File, error.Line, error.Column)));
        return errors.Count > 0 ? null : new Synonym(name, span, new SynonymTarget(
            target.ServerIdentifier?.Value, target.DatabaseIdentifier?.Value, target.SchemaIdentifier?.Value, target.BaseIdentifier.Value, Syntax.FragmentText.OneLine(target)));
    }
}
