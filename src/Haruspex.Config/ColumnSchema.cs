using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;

namespace Haruspex.Config;

/// <summary>
/// A column's JSON Schema, named as <c>file#pointer</c> relative to the config file's folder, read and translated into a
/// <see cref="ColumnDeclaration"/>: the same for a declaration in the config file (<c>columns</c>) and for one in the SQL (an
/// extended property, <see cref="JsonSchemaAnnotations"/>), so that the two declare a column alike
/// (docs/decisions/0093-a-column-s-json-is-part-of-its-type-completed-by-the-config.md,
/// docs/decisions/0141-a-column-s-json-schema-may-be-named-in-the-sql.md).
/// </summary>
internal static class ColumnSchema
{
    /// <summary>The declaration <paramref name="reference"/> makes; null when it has a problem, reported at <paramref name="at"/>.</summary>
    /// <param name="files">The schema files read so far, which reports a file it can't read.</param>
    /// <param name="directory">The config file's folder, which the reference is relative to.</param>
    /// <param name="key">The column as the IR records it, <c>schema.table.column</c>.</param>
    /// <param name="table">The table.</param>
    /// <param name="column">The column's name.</param>
    /// <param name="reference">The schema's file, relative to <paramref name="directory"/>, then <c>#</c> and a JSON Pointer inside it when it isn't the whole file.</param>
    /// <param name="at">Where the reference is written: a problem with it, rather than inside the schema, is reported there.</param>
    /// <param name="problems">Where every problem is reported.</param>
    public static ColumnDeclaration? Declare(SchemaFiles files, string directory, string key, ObjectName table, string column, string reference, DiagnosticLocation at, List<Diagnostic> problems) =>
        Read(files, directory, key, reference, at, problems, DeclaredJson.Column) is var (content, types, schema, pointer, hashes, unread)
            ? new ColumnDeclaration(table, column, content, types, new IrColumnDeclaration(key, schema, pointer, hashes), at) { Unknown = unread }
            : null;

    /// <summary>
    /// The declaration of a parameter's JSON <paramref name="reference"/> makes; null when it has a problem, reported at
    /// <paramref name="at"/>, or is in a dialect haruspex doesn't read, which leaves the parameter as if not declared.
    /// </summary>
    /// <param name="files">The schema files read so far, which reports a file it can't read.</param>
    /// <param name="directory">The config file's folder, which the reference is relative to.</param>
    /// <param name="owner">The procedure or function.</param>
    /// <param name="parameter">The parameter's name, with its <c>@</c>.</param>
    /// <param name="reference">The schema's file, relative to <paramref name="directory"/>, then <c>#</c> and a JSON Pointer inside it when it isn't the whole file.</param>
    /// <param name="at">Where the reference is written: a problem with it, rather than inside the schema, is reported there.</param>
    /// <param name="problems">Where every problem is reported.</param>
    public static ParameterDeclaration? DeclareParameter(SchemaFiles files, string directory, ObjectName owner, string parameter, string reference, DiagnosticLocation at, List<Diagnostic> problems)
    {
        var key = ParameterDeclaration.Key(owner, parameter);
        return ReadChecked(files, directory, key, reference, at, problems, DeclaredJson.Parameter, out var check) is (var content, var types, var schema, var pointer, var hashes, null)
            ? new ParameterDeclaration(owner, parameter, content, types, new IrParameterDeclaration(key, schema, pointer, hashes), at) { Check = check }
            : null;
    }

    /// <summary>
    /// The declaration of a CLR scalar function's JSON <paramref name="reference"/> makes; null when it has a problem, reported at
    /// <paramref name="at"/>, or is in a dialect haruspex doesn't read, which leaves the function as if not declared.
    /// </summary>
    /// <param name="files">The schema files read so far, which reports a file it can't read.</param>
    /// <param name="directory">The config file's folder, which the reference is relative to.</param>
    /// <param name="function">The function.</param>
    /// <param name="reference">The schema's file, relative to <paramref name="directory"/>, then <c>#</c> and a JSON Pointer inside it when it isn't the whole file.</param>
    /// <param name="at">Where the reference is written: a problem with it, rather than inside the schema, is reported there.</param>
    /// <param name="problems">Where every problem is reported.</param>
    public static FunctionDeclaration? DeclareFunction(SchemaFiles files, string directory, ObjectName function, string reference, DiagnosticLocation at, List<Diagnostic> problems)
    {
        var key = FunctionDeclaration.Key(function);
        return Read(files, directory, key, reference, at, problems, DeclaredJson.Function) is (var content, var types, var schema, var pointer, var hashes, null)
            ? new FunctionDeclaration(function, null, content, types, new IrFunctionDeclaration(key, null, schema, pointer, hashes), at)
            : null;
    }

    /// <summary>
    /// The JSON a schema named by <paramref name="reference"/> describes, read as a column's JSON is, whose writer isn't the database:
    /// an object may hold keys it doesn't list, and a key it doesn't require may be left out. Shared with the response declared for
    /// an external REST endpoint (<c>endpoints</c>, docs/decisions/0140-a-rest-response-is-typed-from-a-schema-declared-for-its-endpoint.md),
    /// whose top may allow <c>null</c>, which never arrives; a column's may not, nor a parameter's
    /// (docs/decisions/0143-a-parameter-s-json-may-be-declared.md). Null when it has a problem, reported at <paramref name="at"/>.
    /// </summary>
    /// <param name="key">What is declared, which names the object types the schema defines.</param>
    /// <param name="what">What holds the JSON: a column, a parameter or an endpoint's response, whose tops differ.</param>
    /// <returns>
    /// The JSON's type, the object types it refers to, the schema file as recorded, the pointer, every file's hash, and why the schema
    /// isn't read, when it reaches one in a dialect haruspex doesn't read (<see cref="DeclaredSchema.Unread"/>): the type is then any
    /// JSON, and says nothing.
    /// </returns>
    public static (IrType Content, EquatableMap<string, IrObjectType> Types, string Schema, string? Pointer, EquatableMap<string, string> Files, string? Unread)? Read(
        SchemaFiles files, string directory, string key, string reference, DiagnosticLocation at, List<Diagnostic> problems, DeclaredJson what) =>
        ReadChecked(files, directory, key, reference, at, problems, what, out _);

    /// <summary>
    /// As <see cref="Read"/>, with
    /// <paramref name="check"/>, which asks the schema as written whether it allows a value; null where the schema isn't read.
    /// </summary>
    public static (IrType Content, EquatableMap<string, IrObjectType> Types, string Schema, string? Pointer, EquatableMap<string, string> Files, string? Unread)? ReadChecked(
        SchemaFiles files, string directory, string key, string reference, DiagnosticLocation at, List<Diagnostic> problems, DeclaredJson what, out DeclaredSchemaCheck? check)
    {
        check = null;
        var hash = reference.IndexOf('#', StringComparison.Ordinal);
        var schemaPath = hash < 0 ? reference : reference[..hash];
        var pointer = hash < 0 ? null : reference[(hash + 1)..];
        var errors = problems.Count(p => p.IsError);
        if (DeclaredSchema.IsRemote(schemaPath))
        {
            problems.Add(ConfigCodes.ForeignReference.At(at, DeclaredSchema.Remote(schemaPath)));
            return null;
        }

        // A location in the SQL is an extended property's, perhaps in a package someone else built; any other is the config file's.
        if (files.Load(directory, schemaPath, at, schemaPath, byUser: at is not SourceLocation) is not { } document)
            return null;
        if (JsonPointer.Resolve(document.Root, "", pointer ?? "") is not var (root, rootPath))
        {
            problems.Add(ConfigCodes.MissingReference.At(at, $"points at \"{pointer}\" in {schemaPath}, which names nothing: a pointer is a JSON Pointer, such as #/$defs/person."));
            return null;
        }

        var types = new Dictionary<string, IrObjectType>(StringComparer.Ordinal);
        var translator = DeclaredSchema.ForColumn(document, (root, rootPath), problems, files, key, types, Uri.UnescapeDataString(pointer ?? ""));
        var content = what switch
        {
            DeclaredJson.Response => translator.Response(),
            DeclaredJson.Parameter => translator.Parameter(),
            DeclaredJson.Function => translator.Function(),
            _ => translator.Column(),
        };
        if (problems.Count(p => p.IsError) != errors)
            return null;
        if (translator.Unread is not null)
            (content, types) = (new IrAnyJson(), []);
        if (content is null)
            return null;
        check = new DeclaredSchemaCheck(document, root, rootPath, translator.Files.Select(files.Loaded).OfType<SchemaDocument>().ToEquatableMap(d => d.File, d => d))
        {
            Pointer = Uri.UnescapeDataString(pointer ?? ""),
        };
        return (
            content,
            types.ToEquatableMap(t => t.Key, t => t.Value),
            files.Relative(document.File),
            string.IsNullOrEmpty(pointer) ? null : pointer,
            translator.Files.ToEquatableMap(files.Relative, files.Sha256),
            translator.Unread);
    }
}
