using System.Text.RegularExpressions;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// The names that are in strings: in SQL that is run from one, in the arguments of the server's own procedures and functions, and in any other string that is an object's name. Whatever of them can't
/// be read whole is among <see cref="WrittenNames.Unfollowed"/>, and no string's text is ever shown.
/// </summary>
internal sealed partial class WrittenNamesFinder
{
    private readonly List<RunText> texts = [];
    private readonly List<BoundName> bound = [];
    private readonly List<StringLiteral> strings = [];
    private readonly HashSet<TSqlFragment> readStrings = new(ReferenceEqualityComparer.Instance);

    // The database that the names read now are in, where the source names another, and whether what they say is only possible.
    private string? database = place.Database;
    private bool isDoubted = place.IsDoubted;

    /// <summary>The model of the database that the text runs in; null for another that the project doesn't hold.</summary>
    private DatabaseModel? Running => database is null ? Model : Model.Databases.GetValueOrDefault(database);

    // ---- SQL that is run from a string ----

    /// <summary>Reads the SQL that <c>EXEC (…)</c> runs.</summary>
    private void RunStrings(ExecutableStringList list, ExecuteSpecification node)
    {
        List<Literal> literals = [.. list.Strings.OfType<Literal>()];
        if (literals.Count != list.Strings.Count || literals.Count == 0 || literals.Any(l => l is not StringLiteral) || !ReadText(literals, node))
            Unfollowed(UnfollowedReason.DynamicSql, "EXECUTE", node);
    }

    /// <summary>
    /// Reads what a call of <c>sp_executesql</c> runs, and the types of the parameters that it declares. The server takes the text from the first argument and the declarations from the second, whatever
    /// names they are given (observed).
    /// </summary>
    /// <returns>Whether all of it was read.</returns>
    private bool ReadExecutesql(IList<ExecuteParameter> given, TSqlFragment at)
    {
        // Without an argument the call is refused. One named for the text and given later is not where the server looks for it.
        if (given.Count == 0)
            return true;
        var isInOrder = !given.Skip(1).Any(p => p.Variable is { Name: var name } && SystemNames.May(name, "@stmt"));
        var isRead = given[0].ParameterValue is StringLiteral or IdentifierLiteral && ReadText([(Literal)given[0].ParameterValue], at);
        if (given.Count == 1 || given[1].ParameterValue is NullLiteral or DefaultLiteral)
            return isRead && isInOrder;
        if (given[1].ParameterValue is not (StringLiteral or IdentifierLiteral) || given[1].ParameterValue is not Literal declared)
            return false;
        readStrings.Add(declared);
        if (string.IsNullOrWhiteSpace(declared.Value))
            return isRead && isInOrder;
        if (LiteralDynamicSql.Parameters(declared) is not { } parameters)
            return false;
        foreach (var parameter in parameters)
            Inside(parameter, null);
        return isRead && isInOrder && !LiteralDynamicSql.HoldsVariable(declared.Value);
    }

    /// <summary>
    /// Reads SQL that is run from literals, as the one who runs it: its names without a schema are the caller's, it has the temporary tables of the body, and the changed rows of a trigger are no tables to
    /// it (observed).
    /// </summary>
    /// <param name="literals">The literals it is written as, in order.</param>
    /// <param name="at">What runs it.</param>
    /// <param name="isDescribed">Whether it is only described.</param>
    /// <returns>Whether all that it does is known: it parses, it runs in this database, and it holds nothing that a deployment replaces.</returns>
    private bool ReadText(IReadOnlyList<Literal> literals, TSqlFragment at, bool isDescribed = false)
    {
        // What doesn't parse, or has the client's GO in it, may still hold names that can be seen.
        if (LiteralDynamicSql.ParsedFrom(literals) is not { Batches.Count: <= 1 } script)
            return false;
        readStrings.UnionWith(literals);
        if (script.Batches is not [var batch])
            return true;

        // USE changes the database for what follows it. Under an IF or in a loop it may have been run or not.
        var uses = new UseFinder();
        batch.Accept(uses);
        var isSimple = uses.Found.All(batch.Statements.Contains);
        var outer = (database, isDoubted);
        isDoubted |= !isSimple || literals.Any(l => LiteralDynamicSql.HoldsVariable(LiteralDynamicSql.TextOf(l) ?? ""));
        var isRead = !isDoubted && uses.Found.Count == 0 && database is null;
        var from = 0;
        for (var i = 0; i <= batch.Statements.Count; i++)
        {
            if (i < batch.Statements.Count && batch.Statements[i] is not UseStatement)
                continue;
            if (i > from)
                ReadStatements([.. batch.Statements.Skip(from).Take(i - from)], at, isDescribed);
            if (i < batch.Statements.Count && ((UseStatement)batch.Statements[i]).DatabaseName is { Value: var other })
                database = resolver.IsHere(other) ? null : other;
            from = i + 1;
        }

        (database, isDoubted) = outer;
        return isRead;
    }

    private void ReadStatements(List<TSqlStatement> read, TSqlFragment at, bool isDescribed)
    {
        var list = new StatementList { ScriptTokenStream = read[0].ScriptTokenStream, FirstTokenIndex = read[0].FirstTokenIndex, LastTokenIndex = read[^1].LastTokenIndex };
        foreach (var statement in read)
            list.Statements.Add(statement);
        if (Running is { } running)
            OwnRowsetFunctions.Settle(list, running);
        if (!isDescribed && !place.IsDescribed)
            texts.Add(new RunText(list, database, isDoubted));
        Inside(list, own.ForText(StatementOf(at)), isDescribed);
    }

    /// <summary>Reads a fragment of a string's, which has a token stream of its own and so a finder of its own.</summary>
    private void Inside(TSqlFragment fragment, IReadOnlySet<string>? before, bool isDescribed = false)
    {
        var inside = place with
        {
            Search = SchemaSearch.Caller,
            InDmlTrigger = false,
            IsDynamic = true,
            Database = database,
            IsDoubted = isDoubted,
            IsDescribed = place.IsDescribed || isDescribed,
        };
        var finder = new WrittenNamesFinder(fragment, resolver, Model, inside, rows, before);

        // What a module's body does is the module's, and not done here.
        if (fragment is StatementList { Statements: [var only] } && RunText.Defines(only))
            finder.Visit(only);
        else
            fragment.Accept(finder);
        var found = finder.Result();
        names.AddRange(found.Names);
        unfollowed.AddRange(found.Unfollowed);
        texts.AddRange(found.Texts);
        bound.AddRange(found.Bound);
    }

    private sealed class UseFinder : TSqlFragmentVisitor
    {
        public List<TSqlStatement> Found { get; } = [];

        public override void Visit(UseStatement node) => Found.Add(node);
    }

    // ---- The server's own functions ----

    /// <summary>Reads the name that an argument of a function gives.</summary>
    /// <returns>Whether all that it may name was read.</returns>
    private bool ReadFunction(NamedArgument what, IReadOnlyList<ScalarExpression> given)
    {
        var first = Given(given, 0);
        return what switch
        {
            NamedArgument.Object => ReadObject(first, NameUse.References),
            NamedArgument.Type => ReadType(first),
            NamedArgument.Assembly => first.IsNull || (first is { Text: { } assembly, Value: { } at } && ReadAssembly(assembly, at)),
            NamedArgument.Cursor => ReadCursor(first, Given(given, 1)),
            NamedArgument.Securable => ReadSecurable(first, Given(given, 1)),
            NamedArgument.Property => ReadProperty([.. Enumerable.Range(1, 6).Select(i => Given(given, i))], isList: true),
            NamedArgument.Text => first.IsNull || (first.Value is Literal literal && first.Text is not null && ReadText([literal], literal, isDescribed: true)),
        };
    }

    /// <summary>An argument by its place, without the parentheses around it; null where there is none.</summary>
    private static CallArgument Given(IReadOnlyList<ScalarExpression> given, int place)
    {
        var value = place < given.Count ? given[place] : null;
        while (value is ParenthesisExpression { Expression: var inside })
            value = inside;
        return value switch
        {
            null or NullLiteral or DefaultLiteral => new CallArgument(null, true, value),
            StringLiteral or IdentifierLiteral => new CallArgument(((Literal)value).Value, false, value),
            _ => new CallArgument(null, false, value),
        };
    }

    /// <summary><c>CURSOR_STATUS</c>: a local cursor is this body's own and a variable is no cursor's name, so only a global one is another's.</summary>
    private bool ReadCursor(CallArgument scope, CallArgument name)
    {
        if (scope is not { Text: { } which })
            return scope.IsNull;
        if (NameComparison.Folds(which, "local") || NameComparison.Folds(which, "variable"))
            return true;
        if (!NameComparison.Folds(which, "global") || name is not { Text: { } cursor, Value: { } at })
            return name.IsNull;
        readStrings.Add(at);
        var meaning = new NameMeaning(MeaningKind.Cursor) { IsOwn = own.HasCursor(cursor, isGlobal: true, StatementOf(at)), Cursor = CursorScope.Global };
        Add(new NameParts(null, null, null, cursor), at, NameUse.References, WriteOperations.None, meaning);
        return true;
    }

    /// <summary>What a permission is asked of, by its class: an object, a type, a schema or another of those that have a node. Every other class has none.</summary>
    private bool ReadSecurable(CallArgument name, CallArgument kind)
    {
        // Without a class it is the server.
        if (kind.IsNull || name.IsNull)
            return true;
        if (kind.Text is not { } of || name is not { Text: { } text, Value: { } at })
            return false;
        return of.ToUpperInvariant() switch
        {
            "OBJECT" => ReadObject(name, NameUse.References),
            "TYPE" => ReadType(name),
            "ASSEMBLY" => ReadAssembly(text, at),
            "XML SCHEMA COLLECTION" or "XML_SCHEMA_COLLECTION" => ReadCollection(InString(text), at),
            "SCHEMA" => ReadSchema(text, at),
            "DATABASE_DDL_TRIGGER" => ReadDdlTrigger(name, onServer: false, NameUse.References),
            "SERVER_DDL_TRIGGER" => ReadDdlTrigger(name, onServer: true, NameUse.References),
            "SERVER" or "DATABASE" or "APPLICATION ROLE" or "ASYMMETRIC KEY" or "AVAILABILITY GROUP" or "CERTIFICATE" or "CONTRACT" or "ENDPOINT" or "FULLTEXT CATALOG" or "FULLTEXT STOPLIST"
                or "LOGIN" or "MESSAGE TYPE" or "REMOTE SERVICE BINDING" or "PARTITION_FUNCTION" or "ROLE" or "ROUTE" or "SEARCH PROPERTY LIST" or "SERVER ROLE" or "SERVICE" or "SYMMETRIC KEY" or "USER" => true,
            _ => false,
        };
    }

    // ---- The server's own procedures ----

    /// <summary>Reads the names that the arguments of a procedure of the server's give.</summary>
    /// <param name="listed">What they name.</param>
    /// <param name="given">The arguments.</param>
    /// <param name="call">The procedure's name.</param>
    /// <returns>Whether all that it may name was read.</returns>
    private bool ReadProcedure(ListedProcedure listed, IList<ExecuteParameter> given, SchemaObjectName call)
    {
        if (listed.Arguments == ArgumentNames.None)
            return true;
        var arguments = Renaming.Arguments(given, [.. listed.Parameters]);

        // The procedure has no parameter for one of them, so the call is refused.
        if (arguments.Length == 0)
            return true;
        foreach (var argument in arguments.Where(a => a is { Text: not null, Value: not null }))
            readStrings.Add(argument.Value!); // Never null: the Where above keeps only those with a value.
        var first = arguments[0];
        switch (listed.Arguments)
        {
            case ArgumentNames.Names:
                return ReadObject(first, NameUse.References);
            case ArgumentNames.Changes:
                return first.Text?.Contains('%', StringComparison.Ordinal) != true && ReadObject(first, NameUse.Writes);
            case ArgumentNames.NamesObjectOrType:
                return ReadOneOf(first, parts => [(parts, false), (parts, true)], NameUse.References) is not null;
            case ArgumentNames.NamesModule:
                return ReadModule(first, arguments[1], "DATABASE_DDL_TRIGGER", "SERVER_DDL_TRIGGER", NameUse.References);
            case ArgumentNames.Trigger:
                return ReadModule(first, arguments[3], "DATABASE", "SERVER", NameUse.Writes);
            case ArgumentNames.Property:
                return ReadProperty(arguments[^6..], isList: false);
            case ArgumentNames.Columns:
                return ReadColumns(arguments);
            case ArgumentNames.Renames:
                return ReadRename(call, arguments[1]);
            case ArgumentNames.Binds:
                return ReadBinding(first, arguments[1]);
            case ArgumentNames.Unbinds:
                return ReadUnbinding(first);
            case ArgumentNames.MakesType or ArgumentNames.DropsType:
                if (first is not { Text: { } type, Value: { } at })
                    return first.IsNull;

                // It is dbo's type whoever runs it, and the name is taken whole.
                var parts = new NameParts(null, null, "dbo", type);
                var makes = listed.Arguments == ArgumentNames.MakesType;
                Add(parts, at, NameUse.Writes, WriteOperations.Define, resolver.Type(parts, SchemaSearch.Caller), makes: makes, made: MadeKind.Type);
                return !LiteralDynamicSql.HoldsVariable(type);
        }

        return false;
    }

    /// <summary>A module by its name, or a trigger on the database or the server where another argument says so.</summary>
    private bool ReadModule(CallArgument name, CallArgument kind, string onDatabase, string onServer, NameUse use)
    {
        if (kind.IsNull || (kind.Text is { } of && NameComparison.Folds(of, "OBJECT")))
            return ReadObject(name, use);
        if (kind.Text is not { } other)
            return false;
        return NameComparison.Folds(other, onDatabase) ? ReadDdlTrigger(name, onServer: false, use) : NameComparison.Folds(other, onServer) && ReadDdlTrigger(name, onServer: true, use);
    }

    /// <summary><c>sp_columns</c>: the name, the schema and the database are each an argument and may be a pattern.</summary>
    private bool ReadColumns(CallArgument[] arguments)
    {
        var (name, owner, qualifier) = (arguments[0], arguments[1], arguments[2]);
        if (name.IsNull)
            return true;
        if (name is not { Text: { } table, Value: { } at } || (owner.Text is null && !owner.IsNull) || (qualifier.Text is null && !qualifier.IsNull)
            || $"{table}{owner.Text}".AsSpan().ContainsAny('%', '[') || LiteralDynamicSql.HoldsVariable($"{table} {owner.Text} {qualifier.Text}"))
        {
            return false;
        }

        var parts = new NameParts(null, Blank(qualifier.Text), Blank(owner.Text), table);
        Add(parts, at, NameUse.References, WriteOperations.None, Meaning(parts, at, ofCaller: true));
        return true;
    }

    /// <summary>What a call of <c>sp_rename</c> or <c>sp_changeobjectowner</c> renames or moves, and the name that then has it.</summary>
    private bool ReadRename(SchemaObjectName call, CallArgument renamed)
    {
        // What can rename nothing is no change (Renaming).
        if (StatementOf(call) is not { } statement || Renaming.Of(statement) is not { } renaming)
            return true;
        if (renaming.Parts is not { } written || renaming.PartThrough is not null)
            return false;
        var called = written.Count > 3 ? written[^4] : null;
        List<(NameParts Parts, bool IsType)> may = [];
        if (renaming.Whole is var (schema, whole))
        {
            var parts = new NameParts(null, null, schema, whole);
            if (renaming.Kinds.HasFlag(RenamedKinds.Listed))
                may.Add((parts, false));
            if (renaming.Kinds.HasFlag(RenamedKinds.Type))
                may.Add((parts, true));
        }

        if (renaming.Part is var (of, table, _))
            may.Add((new NameParts(null, called, of, table), false));
        TSqlFragment at = Renaming.Called(statement) is var (_, arguments) && arguments.Count > 0 ? arguments[0].ParameterValue : call;
        if (ReadOneOf(may, at, NameUse.Writes) is not { } read)
            return false;
        foreach (var (old, isType, _) in read.Where(r => renaming.Whole is { Name: var name } && r.Parts.Name == name))
        {
            if (renaming.New is not { } given || renamed.Value is null)
                continue;
            var now = renaming.Statement == RedefiningStatement.ChangeOwner ? old with { Schema = given } : old with { Name = given };
            Add(now, renamed.Value, NameUse.Writes, WriteOperations.Define, isType ? resolver.Type(now, SchemaSearch.Caller) : Meaning(now, renamed.Value, mayBeOfAnotherKind: true, ofCaller: true), makes: true);
        }

        return renaming.New is not null && !written.Any(p => p is not null && LiteralDynamicSql.HoldsVariable(p)) && !LiteralDynamicSql.HoldsVariable(renaming.New);
    }

    /// <summary>A default or a rule, and what has it from now on.</summary>
    private bool ReadBinding(CallArgument rule, CallArgument target)
    {
        var before = names.Count;
        var isRead = ReadObject(rule, NameUse.References);
        var given = names.Count > before ? names[^1] : null;
        if (ReadOneOf(target, MayBeBound, NameUse.Writes) is not { } read)
            return false;
        if (given is not null)
            Bind(read, given);
        return isRead;
    }

    private bool ReadUnbinding(CallArgument target)
    {
        if (ReadOneOf(target, MayBeBound, NameUse.Writes) is not { } read)
            return false;
        Bind(read, null);
        return true;
    }

    private void Bind(IReadOnlyList<(NameParts Parts, bool IsType, NameMeaning Meaning)> to, WrittenName? name)
    {
        if (database is null && !place.IsDescribed)
            bound.AddRange(to.Select(t => new BoundName(isDoubted ? t.Meaning with { IsSure = false } : t.Meaning, name)));
    }

    /// <summary>What a name that a default is bound to may be of: a column with its table, or a type.</summary>
    private static IEnumerable<(NameParts Parts, bool IsType)> MayBeBound(NameParts given)
    {
        if (given.Schema is { } table)
            yield return (new NameParts(null, given.Server, given.Database, table), false);
        if (given is { Server: null, Database: null })
            yield return (given, true);
    }

    private static readonly HashSet<string> ObjectLevels = new(StringComparer.OrdinalIgnoreCase)
    {
        "AGGREGATE", "DEFAULT", "FUNCTION", "PROCEDURE", "QUEUE", "RULE", "SEQUENCE", "SYNONYM", "TABLE", "VIEW",
    };

    private static readonly HashSet<string> OtherLevels = new(StringComparer.OrdinalIgnoreCase)
    {
        "CONTRACT", "EVENT NOTIFICATION", "FILEGROUP", "MESSAGE TYPE", "PARTITION FUNCTION", "PARTITION SCHEME", "PLAN GUIDE", "REMOTE SERVICE BINDING", "ROLE", "ROUTE", "SERVICE",
        "COLUMN", "CONSTRAINT", "INDEX", "PARAMETER", "LOGICAL FILE NAME",
    };

    /// <summary>What an extended property is of, by the kind and the name of each level. Each name is taken whole.</summary>
    /// <param name="levels">The six arguments.</param>
    /// <param name="isList">Whether a name that is left out asks for every object of the schema, as <c>fn_listextendedproperty</c> does.</param>
    private bool ReadProperty(CallArgument[] levels, bool isList)
    {
        var (kind, name, innerKind, inner, lastKind, last) = (levels[0], levels[1], levels[2], levels[3], levels[4], levels[5]);
        readStrings.UnionWith(levels.Where(l => l.Text is not null).Select(l => l.Value).OfType<TSqlFragment>());
        if ((kind.Text is null && !kind.IsNull) || (innerKind.Text is null && !innerKind.IsNull) || (lastKind.Text is null && !lastKind.IsNull))
            return false;

        // It is the database's, or it is of something that is no object.
        if (kind.Text is not { } of || (OtherLevels.Contains(of) && innerKind.IsNull))
            return true;
        switch (of.ToUpperInvariant())
        {
            case "ASSEMBLY":
                return name.IsNull || (name is { Text: { } assembly, Value: { } its } && ReadAssembly(assembly, its));
            case "TRIGGER":
                return ReadDdlTrigger(name, onServer: false, NameUse.References);
            case "TYPE":
                return name.IsNull || (name is { Text: { } own, Value: { } there } && ReadType(new NameParts(null, null, null, own), there));
            case "USER" when innerKind.IsNull:
                return true;
            case "SCHEMA":
                break;
            default:
                return false;
        }

        if (innerKind.Text is not { } what)
            return true;
        if (name is not { Text: { } schema })
            return name.IsNull;
        if (OtherLevels.Contains(what))
            return true;
        if (inner is not { Text: { } one, Value: { } at })
            return inner.IsNull && (!isList || name.Value is null || ReadSchema(schema, name.Value));
        var parts = new NameParts(null, null, schema, one);
        var isRead = ObjectLevels.Contains(what) ? ReadObject(parts, at, NameUse.References)
            : what.ToUpperInvariant() switch
            {
                "TYPE" or "TABLE_TYPE" => ReadType(parts, at),
                "XML SCHEMA COLLECTION" => ReadCollection(parts, at),
                _ => false,
            };
        if (lastKind.Text is not { } part || OtherLevels.Contains(part))
            return isRead;
        if (!NameComparison.Folds(part, "TRIGGER"))
            return false;
        return last is { Text: { } trigger, Value: { } on } ? isRead & ReadObject(new NameParts(null, null, schema, trigger), on, NameUse.References) : isRead && last.IsNull;
    }

    // ---- What a name in a string means ----

    /// <summary>Reads an object's name. It is looked for in every schema where the string gives none, since whose it is isn't written.</summary>
    /// <returns>Whether the name is known.</returns>
    private bool ReadObject(CallArgument name, NameUse use)
    {
        if (name is not { Text: { } text, Value: { } at })
            return name.IsNull;
        readStrings.Add(at);
        return InString(text) is { } parts && ReadObject(parts, at, use);
    }

    private bool ReadObject(NameParts parts, TSqlFragment at, NameUse use)
    {
        Add(parts, at, use, Defines(use), Meaning(parts, at, mayBeOfAnotherKind: true, ofCaller: true));
        return !LiteralDynamicSql.HoldsVariable(parts.ToString());
    }

    private bool ReadType(CallArgument name)
    {
        if (name is not { Text: { } text, Value: { } at })
            return name.IsNull;
        readStrings.Add(at);
        return InString(text) is { } parts && ReadType(parts, at);
    }

    private bool ReadType(NameParts parts, TSqlFragment at)
    {
        // A string may name a type of the server's own that SQL has a word for, such as int, which is no name there.
        var meaning = resolver.Type(parts, SchemaSearch.Caller);
        if (!IsSystemType(parts) && (parts.Schema is not null || BuiltInType.Named(parts.Name) is null || meaning.Objects.Count > 0))
            Add(parts, at, NameUse.References, WriteOperations.None, meaning);
        return !LiteralDynamicSql.HoldsVariable(parts.ToString());
    }

    private bool ReadAssembly(string name, TSqlFragment at)
    {
        readStrings.Add(at);
        Add(new NameParts(null, null, null, name), at, NameUse.References, WriteOperations.None, resolver.Assembly(name));
        return !LiteralDynamicSql.HoldsVariable(name);
    }

    private bool ReadCollection(NameParts? parts, TSqlFragment at)
    {
        if (parts is null)
            return false;
        readStrings.Add(at);
        Add(parts, at, NameUse.References, WriteOperations.None, resolver.XmlSchemaCollection(parts, SchemaSearch.Caller));
        return !LiteralDynamicSql.HoldsVariable(parts.ToString());
    }

    private bool ReadSchema(string name, TSqlFragment at)
    {
        readStrings.Add(at);
        Add(new NameParts(null, null, null, name), at, NameUse.References, WriteOperations.None, resolver.WholeSchema(name));
        return !LiteralDynamicSql.HoldsVariable(name);
    }

    private bool ReadDdlTrigger(CallArgument name, bool onServer, NameUse use)
    {
        if (name is not { Text: { } text, Value: { } at })
            return name.IsNull;
        readStrings.Add(at);
        if (InString(text) is not { Server: null, Database: null, Schema: null, Name: var one })
            return false;
        Add(new NameParts(null, null, null, one), at, use, Defines(use), resolver.DdlTrigger(one, onServer));
        return true;
    }

    private IReadOnlyList<(NameParts Parts, bool IsType, NameMeaning Meaning)>? ReadOneOf(CallArgument name, Func<NameParts, IEnumerable<(NameParts Parts, bool IsType)>> readings, NameUse use)
    {
        if (name is not { Text: { } text, Value: { } at })
            return name.IsNull ? [] : null;
        readStrings.Add(at);
        return InString(text) is { } parts && !LiteralDynamicSql.HoldsVariable(text) ? ReadOneOf([.. readings(parts)], at, use) : null;
    }

    /// <summary>
    /// Reads a name that the server may take in several ways, such as a type's or a table's with its column: each way that finds something in the project. The server takes the one that there is, and where
    /// there are two it refuses the call or takes one of them, so neither is then sure.
    /// </summary>
    /// <returns>What was found; null where nothing was and the name may be taken in several ways, so that what it is of isn't known.</returns>
    private IReadOnlyList<(NameParts Parts, bool IsType, NameMeaning Meaning)>? ReadOneOf(List<(NameParts Parts, bool IsType)> may, TSqlFragment at, NameUse use)
    {
        if (may.Any(m => m.IsType && IsSystemType(m.Parts)))
            return [];
        List<(NameParts Parts, bool IsType, NameMeaning Meaning)> each =
            [.. may.Select(m => (m.Parts, m.IsType, m.IsType ? resolver.Type(m.Parts, SchemaSearch.Caller) : Meaning(m.Parts, at, mayBeOfAnotherKind: true, ofCaller: true)))];
        var found = each.Count == 1 ? each : [.. each.Where(e => e.Meaning.Objects.Count > 0 || e.Meaning.MayBeAny || e.Meaning.Kind is MeaningKind.Elsewhere or MeaningKind.TemporaryTable)];
        if (found.Count == 0)
            return null;
        foreach (var (parts, _, meaning) in found)
            Add(parts, at, use, Defines(use), meaning, isSure: found.Count == 1);
        return [.. found.Select(f => (f.Parts, f.IsType, found.Count == 1 ? f.Meaning : f.Meaning with { IsSure = false }))];
    }

    // ---- Any other string ----

    /// <summary>
    /// Notes each other string that is the name of an object or a type of the project, which may be one and may be data. A name with its schema counts anywhere, and one without only where the system's
    /// views are read, as in <c>WHERE name = N'hive'</c>: elsewhere a word such as <c>'order'</c> is mostly data. Where SQL is run that isn't known, so does each name with its schema inside a string,
    /// which may be a piece of it.
    /// </summary>
    private void OtherStrings()
    {
        var readsSystem = names.Exists(n => n.Use == NameUse.Reads && n.Meaning.Kind == MeaningKind.System);
        var runsUnknown = unfollowed.Exists(u => u.Reason is UnfollowedReason.DynamicSql or UnfollowedReason.SystemProcedure or UnfollowedReason.RunsElsewhere);
        foreach (var literal in strings.Where(s => !readStrings.Contains(s) && s.Value.Length > 0))
        {
            var pieces = runsUnknown ? QualifiedName().Matches(literal.Value).Select(m => m.Value) : [];
            foreach (var parts in pieces.Append(literal.Value).Distinct(StringComparer.Ordinal).Select(ObjectNameText.Parts).OfType<IReadOnlyList<string?>>())
            {
                if (parts is not [.., { } name] || (parts.Count == 1 && !readsSystem))
                    continue;
                var named = new NameParts(null, null, parts.Count > 1 ? parts[^2] : null, name);
                if (parts.Count > 1 && named.Schema is null)
                    continue;
                foreach (var meaning in new[] { resolver.Object(named, SchemaSearch.Caller), resolver.Type(named, SchemaSearch.Caller) }.Where(m => m.Objects.Count > 0))
                    AddString(named, literal, new NameMeaning(MeaningKind.Defined) { Objects = meaning.Objects });
            }
        }
    }

    private void AddString(NameParts parts, TSqlFragment at, NameMeaning meaning)
    {
        if (database is null)
            names.Add(new WrittenName(parts, NameUse.References, WriteOperations.None, meaning, place.Source.At(at), At(StatementOf(at), at)) { IsDynamic = place.IsDynamic, IsString = true });
    }

    /// <summary>A name of two parts or more in a text, each part plain or in brackets or quotation marks.</summary>
    [GeneratedRegex("""(?<![\w@#$\]".])(?:\[(?:[^\]]|\]\])+\]|"[^"]+"|[\p{L}_][\w@#$]*)(?:\.(?:\[(?:[^\]]|\]\])+\]|"[^"]+"|[\p{L}_][\w@#$]*))+""", RegexOptions.CultureInvariant)]
    private static partial Regex QualifiedName();
}
