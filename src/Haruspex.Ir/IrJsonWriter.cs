using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Haruspex.Collections;

namespace Haruspex.Ir;

/// <summary>
/// Writes an <see cref="IrDocument"/> as JSON that is the same byte for byte on every machine: keys in a
/// fixed order, collections sorted, LF line endings, no byte order mark and nothing that varies between runs
/// (no timestamps, no absolute paths). A CI check compares the file, so any variation would be a false alarm.
/// </summary>
/// <remarks>
/// Written by hand with <see cref="Utf8JsonWriter"/> rather than by a reflection serialiser, so that the key
/// order is the order in this file and the code stays trimming- and AOT-safe.
/// </remarks>
public static class IrJsonWriter
{
    private static readonly JsonWriterOptions Options = new()
    {
        Indented = true,
        NewLine = "\n",
        // The file is data, never embedded in HTML, so escaping '<' or non-ASCII would only hurt readability.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>The document as the JSON text of an IR file: the same document always gives the same bytes.</summary>
    public static string Write(IrDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.Source.WrittenBy is null && document.Source.Baseline?.WrittenBy is not null)
        {
            // A reader told whose claims the baseline holds and not whose the document's own are couldn't tell which build to trust.
            throw new ArgumentException("The document names the build that wrote its baseline and not its own, so it can't be written: name both, or neither.", nameof(document));
        }

        RequireBuildsRead(document.Source, nameof(document));
        RequireFolders(document.Source, nameof(document));
        if (document.Source.Baseline is { } other)
        {
            RequireBuildsRead(other, nameof(document));
            RequireFolders(other, nameof(document));
        }

        var folds = Folds(document);
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, Options))
        {
            json.WriteStartObject();
            json.WriteString("irVersion", document.Version);

            json.WriteStartObject("source");
            WriteSource(json, document.Source);
            if (document.Source.Baseline is { } baseline)
            {
                // Left out for a document of one database, which has no other.
                json.WriteStartObject("baseline");
                WriteSource(json, baseline);
                json.WriteEndObject();
            }

            json.WriteEndObject();

            json.WriteStartArray("objects");
            foreach (var obj in IrDocumentOrder.Objects(document))
                WriteObject(json, obj);
            json.WriteEndArray();

            json.WriteStartObject("types");
            foreach (var (name, type) in IrDocumentOrder.Types(document))
            {
                json.WritePropertyName(name);
                WriteObjectType(json, type);
            }

            json.WriteEndObject();

            // Left out when no parameter takes a table type: the format says "none" one way.
            if (document.TableTypes.Count > 0)
            {
                json.WriteStartObject("tableTypes");
                foreach (var (key, type) in document.TableTypes.OrderBy(t => t.Key, StringComparer.Ordinal))
                {
                    json.WritePropertyName(key);
                    WriteTableType(json, type);
                }

                json.WriteEndObject();
            }

            // Each left out when empty, as tableTypes is (0.48).
            if (document.XmlSchemaCollections.Count > 0)
            {
                json.WriteStartObject("xmlSchemaCollections");
                foreach (var (key, collection) in document.XmlSchemaCollections.OrderBy(t => t.Key, StringComparer.Ordinal))
                {
                    json.WritePropertyName(key);
                    WriteXmlSchemaCollection(json, collection);
                }

                json.WriteEndObject();
            }

            if (document.ClrTypes.Count > 0)
            {
                json.WriteStartObject("clrTypes");
                foreach (var (key, type) in document.ClrTypes.OrderBy(t => t.Key, StringComparer.Ordinal))
                {
                    json.WritePropertyName(key);
                    WriteClrType(json, type);
                }

                json.WriteEndObject();
            }

            if (document.Assemblies.Count > 0)
            {
                json.WriteStartObject("assemblies");
                foreach (var (name, assembly) in document.Assemblies.OrderBy(t => t.Key, StringComparer.Ordinal))
                {
                    json.WritePropertyName(name);
                    WriteAssembly(json, assembly);
                }

                json.WriteEndObject();
            }

            // The declarations under one key, so that none is read for a part of the same name; left out when nothing is declared, and
            // each list in it left out when empty: the format says "none" one way.
            if (document.Declarations is { IsEmpty: false } declarations)
            {
                json.WriteStartObject("declarations");
                if (declarations.Columns.Count > 0)
                {
                    json.WriteStartArray("columns");
                    foreach (var column in IrDocumentOrder.Columns(declarations))
                    {
                        json.WriteStartObject();
                        json.WriteString("column", column.Column);
                        json.WriteString("schema", column.Schema);
                        if (column.Pointer is not null)
                            json.WriteString("pointer", column.Pointer);
                        json.WriteStartObject("files");
                        foreach (var (file, sha256) in column.Files.OrderBy(f => f.Key, StringComparer.Ordinal))
                            json.WriteString(file, sha256);
                        json.WriteEndObject();
                        json.WriteEndObject();
                    }

                    json.WriteEndArray();
                }

                if (declarations.Endpoints.Count > 0)
                {
                    json.WriteStartArray("endpoints");
                    foreach (var endpoint in IrDocumentOrder.Endpoints(declarations))
                    {
                        json.WriteStartObject();
                        json.WriteString("method", endpoint.Method);
                        json.WriteString("url", endpoint.Address);
                        json.WriteString("schema", endpoint.Schema);
                        if (endpoint.Pointer is not null)
                            json.WriteString("pointer", endpoint.Pointer);
                        json.WriteStartObject("files");
                        foreach (var (file, sha256) in endpoint.Files.OrderBy(f => f.Key, StringComparer.Ordinal))
                            json.WriteString(file, sha256);
                        json.WriteEndObject();
                        if (endpoint.Document is { } service)
                        {
                            json.WriteStartObject("document");
                            json.WriteString("url", service.Address);
                            json.WriteString("openapi", service.OpenApi);
                            json.WriteEndObject();
                        }

                        json.WriteEndObject();
                    }

                    json.WriteEndArray();
                }

                if (declarations.Parameters.Count > 0)
                {
                    json.WriteStartArray("parameters");
                    foreach (var parameter in IrDocumentOrder.Parameters(declarations))
                    {
                        json.WriteStartObject();
                        json.WriteString("parameter", parameter.Parameter);
                        json.WriteString("schema", parameter.Schema);
                        if (parameter.Pointer is not null)
                            json.WriteString("pointer", parameter.Pointer);
                        json.WriteStartObject("files");
                        foreach (var (file, sha256) in parameter.Files.OrderBy(f => f.Key, StringComparer.Ordinal))
                            json.WriteString(file, sha256);
                        json.WriteEndObject();
                        json.WriteEndObject();
                    }

                    json.WriteEndArray();
                }

                if (declarations.Functions.Count > 0)
                {
                    json.WriteStartArray("functions");
                    foreach (var function in IrDocumentOrder.Functions(declarations))
                    {
                        json.WriteStartObject();
                        json.WriteString("function", function.Function);
                        if (function.Column is not null)
                            json.WriteString("column", function.Column);
                        json.WriteString("schema", function.Schema);
                        if (function.Pointer is not null)
                            json.WriteString("pointer", function.Pointer);
                        json.WriteStartObject("files");
                        foreach (var (file, sha256) in function.Files.OrderBy(f => f.Key, StringComparer.Ordinal))
                            json.WriteString(file, sha256);
                        json.WriteEndObject();
                        json.WriteEndObject();
                    }

                    json.WriteEndArray();
                }
                json.WriteEndObject();
            }

            json.WriteStartArray("unknowns");
            foreach (var unknown in IrDocumentOrder.Unknowns(document))
            {
                json.WriteStartObject();
                json.WriteString("object", unknown.Object);
                json.WriteString("path", unknown.Path);
                json.WriteString("reason", IrWireNames.Of(unknown.Reason));
                json.WriteString("detail", unknown.Detail);
                json.WriteString("at", unknown.At);
                json.WriteEndObject();
            }

            json.WriteEndArray();

            json.WriteStartArray("overrides");
            foreach (var claim in IrDocumentOrder.Overrides(document))
            {
                json.WriteStartObject();
                json.WriteString("object", claim.Object);
                json.WriteString("path", claim.Path);
                json.WriteString("setting", IrWireNames.Of(claim.Setting));
                if (claim.Via is not null)
                    json.WriteString("via", claim.Via);
                if (claim.Why is not null)
                    json.WriteString("why", claim.Why);
                json.WriteEndObject();
            }

            json.WriteEndArray();

            json.WriteStartObject("folds");
            foreach (var (name, fold) in folds.OrderBy(f => f.Key, StringComparer.Ordinal))
            {
                json.WriteStartObject(name);
                json.WriteString("ignored", fold.Ignored);
                json.WriteStartObject("classes");
                foreach (var (representative, units) in fold.Classes.OrderBy(c => c.Key, StringComparer.Ordinal))
                    json.WriteString(representative, units);
                json.WriteEndObject();
                json.WriteEndObject();
            }

            json.WriteEndObject();
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray()) + "\n";
    }

    /// <summary>An xml schema collection's definition (0.48): its name, and each schema document's namespace and digest in order.</summary>
    private static void WriteXmlSchemaCollection(Utf8JsonWriter json, IrXmlSchemaCollection collection)
    {
        json.WriteStartObject();
        json.WriteString("schema", collection.Schema);
        json.WriteString("name", collection.Name);
        json.WriteString("at", collection.At);
        json.WriteStartArray("schemas");
        foreach (var schema in collection.Schemas)
        {
            json.WriteStartObject();
            json.WriteString("targetNamespace", schema.TargetNamespace);
            json.WriteString("sha256", schema.Sha256);
            json.WriteEndObject();
        }

        json.WriteEndArray();
        json.WriteEndObject();
    }

    /// <summary>A CLR type's definition (0.48): its name, and the assembly and class its values come from.</summary>
    private static void WriteClrType(Utf8JsonWriter json, IrClrType type)
    {
        json.WriteStartObject();
        json.WriteString("schema", type.Schema);
        json.WriteString("name", type.Name);
        json.WriteString("at", type.At);
        json.WriteString("assembly", type.Assembly);
        json.WriteString("class", type.Class);
        json.WriteEndObject();
    }

    /// <summary>An assembly (0.48): its version, the digest of its bytes, its permission set and the assemblies it references.</summary>
    private static void WriteAssembly(Utf8JsonWriter json, IrAssembly assembly)
    {
        json.WriteStartObject();
        json.WriteString("at", assembly.At);
        json.WriteString("version", assembly.Version);
        json.WriteString("sha256", assembly.Sha256);
        json.WriteString("permissionSet", IrWireNames.Of(assembly.PermissionSet));
        json.WriteStartArray("references");
        foreach (var reference in assembly.References)
            json.WriteStringValue(reference);
        json.WriteEndArray();
        json.WriteEndObject();
    }

    /// <summary>A table type's definition (0.26): its name, columns in their order, keys and conditions.</summary>
    private static void WriteTableType(Utf8JsonWriter json, IrTableType type)
    {
        json.WriteStartObject();
        json.WriteString("schema", type.Schema);
        json.WriteString("name", type.Name);
        json.WriteString("at", type.At);
        json.WriteStartArray("columns");
        foreach (var column in type.Columns)
        {
            json.WriteStartObject();
            json.WriteString("name", column.Name);
            if (column.Sql is not null)
                json.WriteString("sql", column.Sql);
            if (column.Type is not null)
            {
                json.WritePropertyName("type");
                WriteType(json, column.Type);
            }

            json.WriteBoolean("nullable", column.Nullable);
            if (column.Generated is { } generated)
                json.WriteString("generated", IrWireNames.Of(generated));
            if (column.Collation is not null)
                json.WriteString("collation", column.Collation);
            if (column.XmlSchemaCollection is not null)
                json.WriteString("xmlSchemaCollection", column.XmlSchemaCollection);
            if (column.ClrType is not null)
                json.WriteString("clrType", column.ClrType);
            json.WriteEndObject();
        }

        json.WriteEndArray();
        json.WriteStartArray("keys");
        foreach (var key in type.Keys)
        {
            json.WriteStartObject();
            json.WriteStartArray("columns");
            foreach (var column in key.Columns)
                json.WriteStringValue(column);
            json.WriteEndArray();
            if (key.IgnoresDuplicates)
                json.WriteBoolean("ignoresDuplicates", true);
            json.WriteEndObject();
        }

        json.WriteEndArray();
        json.WriteStartArray("checks");
        foreach (var check in type.Checks)
            json.WriteStringValue(check);
        json.WriteEndArray();
        json.WriteEndObject();
    }

    /// <summary>
    /// Refuses a source whose packages declared builds are not all packages it read, its own or a reference found, which the reader
    /// refuses: a package not read can't be read as a build.
    /// </summary>
    private static void RequireBuildsRead(IrSource source, string parameter)
    {
        foreach (var name in source.Builds)
        {
            if (name != source.Package?.Name && !source.References.Any(r => r.Name == name && r.Sha256 is not null))
                throw new ArgumentException($"The source declares {name} a build, which is no package it read, so it can't be written.", parameter);
        }
    }

    /// <summary>
    /// The folds the document's canonical matches carry, which the file's <c>folds</c> holds exactly. Refuses two different folds
    /// under one name: the file names a set's fold by its name alone.
    /// </summary>
    private static EquatableMap<string, IrFold> Folds(IrDocument document)
    {
        try
        {
            return IrDocumentFolds.Of(document);
        }
        catch (InvalidOperationException e)
        {
            throw new ArgumentException($"The document can't be written. {e.Message}", nameof(document), e);
        }
    }

    /// <summary>
    /// Refuses a source whose folders the reader refuses: one folder, which <see cref="IrSource.Path"/> says alone, a folder named
    /// twice, or folders beside a path.
    /// </summary>
    private static void RequireFolders(IrSource source, string parameter)
    {
        if (source.Paths.Count == 0)
            return;
        if (source.Paths.Count == 1)
            throw new ArgumentException($"The source names one folder in Paths, {source.Paths[0]}, so it can't be written: one folder is its Path.", parameter);
        if (source.Paths.Distinct(StringComparer.Ordinal).Count() < source.Paths.Count)
            throw new ArgumentException("The source names a folder twice in Paths, so it can't be written.", parameter);
        if (source.Path is not null)
            throw new ArgumentException($"The source names both a Path, {source.Path}, and Paths, so it can't be written: a source read from several folders has no one path.", parameter);
    }

    /// <summary>
    /// A source's own properties: its dialect, the build that wrote its claims, where it was read from, its package and references,
    /// the packages declared builds, the callers' session and its files.
    /// </summary>
    private static void WriteSource(Utf8JsonWriter json, IrSource source)
    {
        json.WriteString("dialect", source.Dialect);
        if (source.WrittenBy is { } build)
        {
            // Left out when not known: a document written through the library may name no build.
            json.WriteStartObject("writtenBy");
            json.WriteString("version", build.Version);
            if (build.Commit is { } commit)
                json.WriteString("commit", commit);
            json.WriteEndObject();
        }

        if (source.Path is { } read)
            json.WriteString("path", read);
        if (source.Paths.Count > 0)
        {
            // Left out for a source of one folder, a project or a package, which path names instead.
            json.WriteStartArray("paths");
            foreach (var folder in source.Paths)
                json.WriteStringValue(folder);
            json.WriteEndArray();
        }

        WritePackage(json, source);
        if (source.Builds.Count > 0)
        {
            // Left out when none is declared: the format says "none" one way.
            json.WriteStartArray("builds");
            foreach (var name in source.Builds)
                json.WriteStringValue(name);
            json.WriteEndArray();
        }

        // Left out when none is declared or the source records its own: the format says "none" one way.
        if (source.CompatibilityLevel is { } level)
            json.WriteNumber("compatibilityLevel", level);

        // Left out when it isn't known or nothing needs it, which the rest of the document tells apart (IrDatabaseCollation).
        if (source.Collation is { } collation)
            json.WriteString("collation", collation);

        if (source.Assumptions.Count > 0)
        {
            // Left out when nothing is assumed: the format says "none" one way.
            json.WriteStartArray("assumptions");
            foreach (var name in source.Assumptions)
                json.WriteStringValue(name);
            json.WriteEndArray();
        }

        if (source.Session.Count > 0)
        {
            // Left out when nothing is declared: then every claim holds whatever the callers set.
            json.WriteStartObject("session");
            foreach (var option in source.Session.OrderBy(o => o.Name, StringComparer.Ordinal))
                json.WriteBoolean(option.Name, option.On);
            json.WriteEndObject();
        }

        if (source.Files.Count > 0)
        {
            // Left out when there are none (a package's document): the format says "none" one way.
            json.WriteStartObject("files");
            foreach (var (path, sha256) in source.Files.OrderBy(f => f.Key, StringComparer.Ordinal))
                json.WriteString(path, sha256);
            json.WriteEndObject();
        }
    }

    /// <summary>
    /// The package and the packages it refers to (0.19), each left out when there is none, as for a document read from a
    /// folder. References are sorted by name, then by database, the same database first (<see cref="IrSource.References"/>).
    /// </summary>
    private static void WritePackage(Utf8JsonWriter json, IrSource source)
    {
        if (source.Package is { } package)
        {
            json.WriteString("package", package.Name);
            json.WriteString("sha256", package.Sha256);
        }

        if (source.References.Count == 0)
            return;
        json.WriteStartArray("references");
        foreach (var reference in source.References)
        {
            json.WriteStartObject();
            json.WriteString("package", reference.Name);
            if (reference.Sha256 is { } sha256)
                json.WriteString("sha256", sha256);
            if (reference.Database is { } database)
                json.WriteString("database", database);
            json.WriteEndObject();
        }

        json.WriteEndArray();
    }

    private static void WriteObject(Utf8JsonWriter json, IrObject obj)
    {
        json.WriteStartObject();
        json.WriteString("id", obj.Id);
        json.WriteString("name", obj.Name);
        WriteDescription(json, obj.Description);
        json.WriteString("kind", IrWireNames.Of(obj.Kind));
        json.WriteString("at", obj.At);
        if (obj.Text is { } text)
            json.WriteString("text", text);
        json.WriteBoolean("returnsCode", obj.ReturnsCode);

        json.WriteStartArray("parameters");
        foreach (var parameter in obj.Parameters)
        {
            json.WriteStartObject();
            json.WriteString("name", parameter.Name);
            WriteDescription(json, parameter.Description);
            json.WritePropertyName("type");
            WriteType(json, parameter.Type);
            if (parameter.TableType is { } tableType)
                json.WriteString("tableType", tableType);
            if (parameter.XmlSchemaCollection is { } collection)
                json.WriteString("xmlSchemaCollection", collection);
            if (parameter.ClrType is { } clrType)
                json.WriteString("clrType", clrType);
            if (parameter.Content is { } content)
            {
                json.WritePropertyName("content");
                WriteType(json, content);
            }

            // Inferred from the body's reads (0.49), never beside a declaration's content; or why it isn't, where the body reads it as JSON.
            if (parameter.InferredContent is { } inferred)
            {
                json.WritePropertyName("inferredContent");
                WriteType(json, inferred);
            }

            if (parameter.ContentNotInferred is { } notInferred)
            {
                json.WriteStartObject("contentNotInferred");
                json.WriteString("because", IrWireNames.Of(notInferred.Because));
                json.WriteString("detail", notInferred.Detail);
                json.WriteString("at", notInferred.At);
                json.WriteEndObject();
            }

            json.WriteBoolean("hasDefault", parameter.HasDefault);
            json.WriteBoolean("output", parameter.IsOutput);

            // Written only where the walk said something (0.43): a parameter with neither says nothing, and may be NULL.
            switch (parameter.Null)
            {
                case IrNullRefused refused:
                    json.WriteBoolean("refusesNull", true);
                    json.WriteStartArray("refusedBy");
                    foreach (var refusal in refused.By)
                    {
                        json.WriteStartObject();
                        json.WriteString("at", refusal.At);
                        json.WriteString("error", refusal.Error);
                        json.WriteEndObject();
                    }

                    json.WriteEndArray();

                    // Only a refused parameter's refused NULL default is said (0.45), where it decides whether the parameter may be left out.
                    if (refused.DefaultRefused)
                        json.WriteBoolean("defaultRefused", true);
                    break;
                case IrNullAccepted accepted:
                    // Reasons alone, with no flag: they explain, and claim nothing a parameter that says nothing doesn't.
                    WriteReasons(json, "acceptedBecause", accepted.Because);
                    break;
                case IrNullUntested:
                    break;
            }

            json.WriteEndObject();
        }

        json.WriteEndArray();

        if (obj.Results is null)
        {
            // Null, not empty: an empty list would claim the object returns nothing.
            json.WriteNull("results");
        }
        else
        {
            json.WriteStartArray("results");
            foreach (var result in obj.Results)
            {
                json.WriteStartObject();

                // Written only when named, so an unnamed set says nothing.
                if (result.Name is { } name)
                    json.WriteString("name", name);
                json.WriteString("encoding", IrWireNames.Of(result.Encoding));
                json.WritePropertyName("type");
                WriteType(json, result.Type);
                json.WriteBoolean("mayBeAbsent", result.MayBeAbsent);
                if (result.MayBeAbsent)
                    WriteReasons(json, "absentBecause", result.AbsentBecause);
                json.WriteBoolean("mayBeMissing", result.MayBeMissing);
                if (result.MayBeMissing)
                    WriteReasons(json, "missingBecause", result.MissingBecause);
                json.WriteString("cardinality", IrWireNames.Of(result.Cardinality));
                json.WriteEndObject();
            }

            json.WriteEndArray();
        }

        json.WriteEndObject();
    }

    private static void WriteObjectType(Utf8JsonWriter json, IrObjectType type)
    {
        json.WriteStartObject();
        json.WriteString("kind", "object");

        // Written only when true: a type that is not recursive leaves it out.
        if (type.Recursive)
            json.WriteBoolean("recursive", true);

        // Likewise only when true: a name the naming rules gave says nothing.
        if (type.Open)
            json.WriteBoolean("open", true);
        if (type.NameDeclared)
            json.WriteBoolean("nameDeclared", true);
        if (type.Identity is { } identity)
        {
            json.WriteStartObject("identity");
            json.WriteString(IrWireNames.Of(identity.Owner), identity.Object);
            json.WriteString("path", identity.Path);
            json.WriteEndObject();
        }

        json.WriteStartArray("fields");
        foreach (var field in type.Fields)
        {
            json.WriteStartObject();

            // A column without a name says so in the name's place (0.44), and has none.
            if (field.Name is { } name)
                json.WriteString("name", name);
            else
                json.WriteBoolean("unnamed", true);
            WriteDescription(json, field.Description);
            json.WritePropertyName("type");
            WriteType(json, field.Type);
            json.WriteString("presence", IrWireNames.Of(field.Presence));

            // Only when true (0.49): a key of inferred content a strict read not certain to run requires.
            if (field.MayBeRequired)
                json.WriteBoolean("mayBeRequired", true);
            json.WriteBoolean("nullable", field.Nullable);
            if (field.Nullable)
                WriteReasons(json, "nullableBecause", field.NullableBecause);
            WriteReads(json, field.Reads);
            WriteFrom(json, field.From);
            if (field.Sides is { } sides)
            {
                json.WriteStartObject("sides");
                switch (sides)
                {
                    case IrBaselineOnly only:
                        WriteSide(json, "baseline", only.Baseline);
                        break;
                    case IrCandidateOnly only:
                        WriteSide(json, "candidate", only.Candidate);
                        break;
                    case IrBothSides both:
                        WriteSide(json, "baseline", both.Baseline);
                        WriteSide(json, "candidate", both.Candidate);
                        break;
                }

                json.WriteEndObject();
            }

            json.WriteEndObject();
        }

        json.WriteEndArray();
        json.WriteEndObject();
    }

    /// <summary>A description (0.33), left out when there is none, so that there is one way to say none.</summary>
    private static void WriteDescription(Utf8JsonWriter json, string? description)
    {
        if (description is not null)
            json.WriteString("description", description);
    }

    /// <summary>How a key of a parameter's inferred JSON is read (0.49), left out where it isn't said, so that there is one way to say so.</summary>
    private static void WriteReads(Utf8JsonWriter json, EquatableArray<IrKeyRead> reads)
    {
        if (reads.Count == 0)
            return;
        json.WriteStartArray("reads");
        foreach (var read in reads)
        {
            json.WriteStartObject();
            json.WriteString("by", IrWireNames.Of(read.By));
            if (read.Type is { } type)
            {
                json.WritePropertyName("type");
                WriteType(json, type);
            }

            if (read.Collation is { } collation)
                json.WriteString("collation", collation);
            if (read.Certain)
                json.WriteBoolean("certain", true);
            json.WriteEndObject();
        }

        json.WriteEndArray();
    }

    /// <summary>A field's source columns (0.25), left out when it has none, so that there is one way to say none.</summary>
    private static void WriteFrom(Utf8JsonWriter json, EquatableArray<IrSourceColumn> from)
    {
        if (from.Count == 0)
            return;
        json.WriteStartArray("from");
        foreach (var column in from)
        {
            json.WriteStartObject();
            json.WriteString("column", column.Column);
            if (column.Sql is { } sql)
                json.WriteString("sql", sql);
            json.WriteString("at", column.At);
            json.WriteEndObject();
        }

        json.WriteEndArray();
    }

    /// <summary>One database's field in a combined one (0.25); a side that database doesn't give has no case to write it.</summary>
    private static void WriteSide(Utf8JsonWriter json, string name, IrFieldSide side)
    {
        json.WriteStartObject(name);
        json.WriteString("presence", IrWireNames.Of(side.Presence));
        json.WriteBoolean("nullable", side.NullableBecause.Count > 0);
        if (side.NullableBecause.Count > 0)
            WriteReasons(json, "nullableBecause", side.NullableBecause);
        if (side.Sql is { } sql)
            json.WriteString("sql", sql);
        WriteFrom(json, side.From);
        json.WriteEndObject();
    }

    private static void WriteReasons(Utf8JsonWriter json, string name, EquatableArray<IrNullReason> reasons)
    {
        json.WriteStartArray(name);
        foreach (var reason in reasons)
        {
            json.WriteStartObject();
            json.WriteString("rule", IrWireNames.Of(reason.Rule));
            json.WriteString("at", reason.At);
            if (reason.Detail is { } detail)
                json.WriteString("detail", detail);
            json.WriteEndObject();
        }

        json.WriteEndArray();
    }

    private static void WriteType(Utf8JsonWriter json, IrType type)
    {
        json.WriteStartObject();
        switch (type)
        {
            case IrScalar scalar:
                json.WriteString("kind", IrWireNames.Of(scalar.Kind));
                if (scalar.Format is { } format)
                    json.WriteString("format", IrWireNames.Of(format));
                if (scalar.Sql is not null)
                    json.WriteString("sql", scalar.Sql);
                if (scalar.Facets is { IsEmpty: false } facets)
                    WriteFacets(json, facets);
                break;
            case IrArray array:
                json.WriteString("kind", "array");
                json.WritePropertyName("items");
                WriteType(json, array.Items);

                // Written only when they say something: an array whose items are never null and unbounded leaves them out.
                if (array.ItemsNullable)
                {
                    json.WriteBoolean("itemsNullable", true);
                    WriteReasons(json, "itemsNullableBecause", array.ItemsNullableBecause);

                    // Only when true (0.49): a strict read not certain to run fails on a null item.
                    if (array.ItemsMayBeNonNull)
                        json.WriteBoolean("itemsMayBeNonNull", true);
                }

                if (array.MinItems is { } minItems)
                    json.WriteNumber("minItems", minItems);
                if (array.MaxItems is { } maxItems)
                    json.WriteNumber("maxItems", maxItems);
                break;
            case IrTuple tuple:
                json.WriteString("kind", "tuple");
                json.WriteStartArray("items");
                foreach (var element in tuple.Items)
                {
                    json.WriteStartObject();
                    json.WritePropertyName("type");
                    WriteType(json, element.Type);
                    json.WriteBoolean("nullable", element.Nullable);
                    if (element.Nullable)
                        WriteReasons(json, "nullableBecause", element.NullableBecause);
                    json.WriteEndObject();
                }

                json.WriteEndArray();
                break;
            case IrRecord record:
                json.WriteString("kind", "record");
                json.WritePropertyName("values");
                WriteType(json, record.Values);
                json.WriteBoolean("valuesNullable", record.ValuesNullable);
                if (record.ValuesNullable)
                    WriteReasons(json, "valuesNullableBecause", record.ValuesNullableBecause);
                break;
            case IrUnion union:
                json.WriteString("kind", "union");
                json.WriteStartArray("variants");
                foreach (var variant in union.Variants)
                    WriteType(json, variant);
                json.WriteEndArray();
                break;
            case IrRef reference:
                json.WriteString("ref", reference.Name);
                break;
            case IrJsonText text:
                json.WriteString("kind", "json-text");
                if (text.Content is { } content)
                {
                    json.WritePropertyName("content");
                    WriteType(json, content);
                }

                break;
            case IrAnyJson any:
                json.WriteString("kind", "any-json");
                if (any.ObjectOrArray)
                    json.WriteBoolean("objectOrArray", true);
                break;
            case IrImport import:
                json.WriteString("kind", "import");
                json.WriteString("name", import.Name);
                json.WriteString("from", import.From);
                break;
            case IrUnknownType unknown:
                json.WriteString("kind", "unknown");
                json.WriteString("reason", IrWireNames.Of(unknown.Reason));
                break;
        }

        json.WriteEndObject();
    }

    /// <summary>
    /// The facets, each only when known, in a fixed order. Numbers (bounds, numeric values) are written as JSON
    /// numbers from their exact decimal text, so a reader that parses them as decimals loses nothing; one that
    /// parses doubles rounds them, as it would any JSON number.
    /// </summary>
    private static void WriteFacets(Utf8JsonWriter json, IrFacets facets)
    {
        if (facets.Length is { } length)
        {
            json.WriteStartObject(length.IsFixed ? "length" : "maxLength");
            json.WriteNumber("value", length.Value);
            json.WriteString("unit", IrWireNames.Of(length.Unit));
            if (length.Encoding != IrByteEncoding.Unknown)
            {
                json.WriteString("encoding", IrWireNames.Of(length.Encoding));
            }

            WriteSource(json, length.From);
            json.WriteEndObject();
        }

        if (facets.MinLength is { } minLength)
        {
            json.WriteStartObject("minLength");
            json.WriteNumber("value", minLength.Value);

            // Left out in UTF-16 code units, the unit a minimum has when it says none, so that each minimum is written one way.
            if (minLength.Unit != IrLengthUnit.Utf16)
                json.WriteString("unit", IrWireNames.Of(minLength.Unit));
            WriteSource(json, minLength.From);
            json.WriteEndObject();
        }

        if (facets.Digits is { } digits)
        {
            json.WriteStartObject("digits");
            json.WriteNumber("precision", digits.Precision);
            json.WriteNumber("scale", digits.Scale);
            WriteSource(json, digits.From);
            json.WriteEndObject();
        }

        WriteBound(json, "min", facets.Min);
        WriteBound(json, "max", facets.Max);

        if (facets.Values is { } values)
        {
            json.WriteStartObject("values");
            json.WriteString("match", IrWireNames.Of(values.Match));
            json.WriteStartArray("items");
            foreach (var item in values.Items)
            {
                if (item.IsString)
                    json.WriteStringValue(item.Text);
                else
                    json.WriteRawValue(Number(item.Text));
            }

            json.WriteEndArray();
            json.WriteStartArray("from");
            foreach (var from in values.From)
                WriteSourceObject(json, from);
            json.WriteEndArray();
            if (values.Match is IrCanonicalMatch canonical)
                json.WriteString("fold", canonical.FoldName);
            json.WriteEndObject();
        }

        if (facets.Whole is { } whole)
        {
            json.WriteStartObject("whole");
            WriteSource(json, whole.From);
            json.WriteEndObject();
        }

        if (facets.Step is { } step)
        {
            json.WriteStartObject("step");
            json.WritePropertyName("value");
            json.WriteRawValue(Number(step.Value));
            WriteSource(json, step.From);
            json.WriteEndObject();
        }
    }

    private static void WriteBound(Utf8JsonWriter json, string name, IrBound? bound)
    {
        if (bound is null)
            return;
        json.WriteStartObject(name);
        json.WritePropertyName("value");
        json.WriteRawValue(Number(bound.Value));
        json.WriteBoolean("inclusive", bound.Inclusive);
        WriteSource(json, bound.From);
        json.WriteEndObject();
    }

    private static void WriteSource(Utf8JsonWriter json, IrFactSource from)
    {
        json.WritePropertyName("from");
        WriteSourceObject(json, from);
    }

    private static void WriteSourceObject(Utf8JsonWriter json, IrFactSource from)
    {
        json.WriteStartObject();
        json.WriteString(IrWireNames.Of(from.Kind), from.Ref);
        json.WriteEndObject();
    }

    /// <summary>Plain decimal text, checked, because it is written raw.</summary>
    private static string Number(string text) =>
        IsPlainDecimal(text) ? text : throw new ArgumentException($"'{text}' is not a plain decimal number.", nameof(text));

    /// <summary>
    /// Whether <paramref name="text"/> is how the IR writes a number: an optional minus, digits without a leading zero, and
    /// optionally a point and more digits, with no exponent. The reader holds a file to the same form.
    /// </summary>
    public static bool IsPlainDecimal(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var body = text.StartsWith('-') ? text[1..] : text;
        var parts = body.Split('.');
        return parts.Length <= 2 && parts.All(p => p.Length > 0 && p.All(char.IsAsciiDigit))
            && (parts[0] == "0" || parts[0][0] != '0');
    }
}
