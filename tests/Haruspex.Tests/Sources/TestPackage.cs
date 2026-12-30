using System.IO.Compression;
using System.Text;

namespace Haruspex.Tests.Sources;

/// <summary>
/// A DACPAC a test writes for itself: a <c>model.xml</c> holding the elements given, and the database references given in its
/// header, zipped as a package is, with the <c>Origin.xml</c> of a build (<c>Microsoft.Build.Sql</c>'s), so that it is read as
/// one. For a case no built package in <c>tests/dacpacs</c> shows, or one built packages can't (a
/// reference named one way and a body another); the elements are written in the shapes DacFx writes them, which those packages
/// show.
/// </summary>
internal static class TestPackage
{
    /// <summary>A reference in a package's header: the package's file name, and the database when it is another.</summary>
    /// <param name="Package">The referenced package's file name, as its <c>LogicalName</c> and, unless <paramref name="Recorded"/> is given, the end of its recorded path.</param>
    /// <param name="Database">Null for the same database; otherwise the database as <c>ExternalParts</c> names it, without its brackets (<c>$(Ledger)</c>, <c>master</c>).</param>
    /// <param name="Server">Null for this server; otherwise the server, which <c>ExternalParts</c> names before the database.</param>
    /// <param name="Recorded">The path its build recorded, its <c>FileName</c>; when null, <c>C:\build\</c> and <paramref name="Package"/>.</param>
    public sealed record Reference(string Package, string? Database = null, string? Server = null, string? Recorded = null);

    /// <summary>Writes the package to <paramref name="path"/>.</summary>
    /// <param name="path">Where.</param>
    /// <param name="elements">The <c>Element</c>s of its model, as XML.</param>
    /// <param name="collation">The database's default collation, in its <c>SqlDatabaseOptions</c>; none when null.</param>
    /// <param name="references">Its database references.</param>
    public static void Write(string path, string elements, string? collation = "SQL_Latin1_General_CP1_CI_AS", string settings = "", params Reference[] references)
    {
        var header = string.Concat(references.Select(r =>
            $"""<CustomData Category="Reference" Type="SqlSchema"><Metadata Name="FileName" Value="{r.Recorded ?? $@"C:\build\{r.Package}"}" /><Metadata Name="LogicalName" Value="{r.Package}" />{(r.Database is null ? "" : $"""<Metadata Name="ExternalParts" Value="{(r.Server is null ? "" : $"[{r.Server}].")}[{r.Database}]" />""")}</CustomData>"""));
        var options = collation is null ? "" : $"""<Element Type="SqlDatabaseOptions"><Property Name="Collation" Value="{collation}" />{settings}</Element>""";
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var origin = new StreamWriter(zip.CreateEntry("Origin.xml").Open(), new UTF8Encoding(false)))
        {
            origin.Write("""
                <?xml version="1.0" encoding="utf-8"?>
                <DacOrigin xmlns="http://schemas.microsoft.com/sqlserver/dac/Serialization/2012/02">
                  <Operation><ProductName>Microsoft.Data.Tools.Schema.Tasks.Sql, Version=170.0.0.0, Culture=neutral, PublicKeyToken=89845dcd8080cc91</ProductName></Operation>
                </DacOrigin>
                """);
        }

        using var writer = new StreamWriter(zip.CreateEntry("model.xml").Open(), new UTF8Encoding(false));
        writer.Write($"""
            <?xml version="1.0" encoding="utf-8"?>
            <DataSchemaModel DspName="Microsoft.Data.Tools.Schema.Sql.Sql170DatabaseSchemaProvider" xmlns="http://schemas.microsoft.com/sqlserver/dac/Serialization/2012/02">
              <Header>{header}</Header>
              <Model>{options}{elements}</Model>
            </DataSchemaModel>
            """);
    }

    /// <summary>A table's element: its columns, each <c>name type</c> with <c>?</c> after the type when nullable (<c>"id int"</c>, <c>"note varchar(20)?"</c>).</summary>
    public static string Table(string schema, string name, params string[] columns) =>
        $"""<Element Type="SqlTable" Name="[{schema}].[{name}]"><Relationship Name="Columns">{string.Concat(columns.Select(c => Column(schema, name, c)))}</Relationship></Element>""";

    /// <summary>A table's CHECK constraint's element, declared in the table without a name, as DacFx writes one.</summary>
    public static string Check(string schema, string table, string expression) =>
        $"""<Element Type="SqlCheckConstraint"><Property Name="CheckExpressionScript"><Value><![CDATA[{expression}]]></Value></Property><Relationship Name="DefiningTable"><Entry><References Name="[{schema}].[{table}]" /></Entry></Relationship><Annotation Type="SqlInlineConstraintAnnotation" Disambiguator="1" /></Element>""";

    /// <summary>A key's or an index's element, of one column of a table.</summary>
    /// <param name="type"><c>SqlPrimaryKeyConstraint</c>, <c>SqlUniqueConstraint</c> or <c>SqlIndex</c>, which is written as a unique one.</param>
    /// <param name="schema">The table's schema.</param>
    /// <param name="table">The table.</param>
    /// <param name="name">The key's name.</param>
    /// <param name="column">Its column.</param>
    /// <param name="isClustered">What its <c>IsClustered</c> says; null where it isn't written.</param>
    public static string Key(string type, string schema, string table, string name, string column, bool? isClustered = null)
    {
        var isIndex = type == "SqlIndex";
        var clustered = isClustered is { } says ? $"""<Property Name="IsClustered" Value="{says}" />""" : "";
        return $"""<Element Type="{type}" Name="[{schema}].{(isIndex ? $"[{table}]." : "")}[{name}]">{clustered}{(isIndex ? """<Property Name="IsUnique" Value="True" />""" : "")}<Relationship Name="ColumnSpecifications"><Entry><Element Type="SqlIndexedColumnSpecification"><Relationship Name="Column"><Entry><References Name="[{schema}].[{table}].[{column}]" /></Entry></Relationship></Element></Entry></Relationship><Relationship Name="{(isIndex ? "IndexedObject" : "DefiningTable")}"><Entry><References Name="[{schema}].[{table}]" /></Entry></Relationship></Element>""";
    }

    /// <summary>
    /// A column's DEFAULT's element. Written in the table when <paramref name="inline"/>, as DacFx marks one, with the table's or column's
    /// <c>AttachedAnnotation</c> of the same number; otherwise added by <c>ALTER TABLE</c>.
    /// </summary>
    public static string Default(string schema, string table, string column, string expression, bool inline) =>
        $"""<Element Type="SqlDefaultConstraint"><Property Name="DefaultExpressionScript"><Value><![CDATA[{expression}]]></Value></Property><Relationship Name="DefiningTable"><Entry><References Name="[{schema}].[{table}]" /></Entry></Relationship><Relationship Name="ForColumn"><Entry><References Name="[{schema}].[{table}].[{column}]" /></Entry></Relationship>{(inline ? """<Annotation Type="SqlInlineConstraintAnnotation" Disambiguator="1" />""" : "")}</Element>""";

    /// <summary>A scalar function's element, without parameters, that returns an <c>int</c>.</summary>
    public static string ScalarFunction(string schema, string name, string body) =>
        $"""<Element Type="SqlScalarFunction" Name="[{schema}].[{name}]"><Relationship Name="FunctionBody"><Entry><Element Type="SqlScriptFunctionImplementation"><Property Name="BodyScript"><Value><![CDATA[ {body}]]></Value></Property><Annotation Type="SysCommentsObjectAnnotation"><Property Name="HeaderContents" Value="CREATE FUNCTION {schema}.{name} () RETURNS int AS" /></Annotation></Element></Entry></Relationship><Relationship Name="Type"><Entry><Element Type="SqlTypeSpecifier"><Relationship Name="Type"><Entry><References ExternalSource="BuiltIns" Name="[int]" /></Entry></Relationship></Element></Entry></Relationship></Element>""";

    /// <summary>Copies the package at <paramref name="package"/> to <paramref name="path"/>, its <c>model.xml</c> as <paramref name="change"/> gives it.</summary>
    public static void Copy(string package, string path, Func<string, string> change)
    {
        File.Copy(package, path);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Update);
        var entry = zip.GetEntry("model.xml")!;
        string text;
        using (var reader = new StreamReader(entry.Open()))
            text = reader.ReadToEnd();
        entry.Delete();
        using var writer = new StreamWriter(zip.CreateEntry("model.xml").Open(), new UTF8Encoding(false));
        writer.Write(change(text));
    }

    /// <summary>Adds a part to the package at <paramref name="path"/>, such as <c>postdeploy.sql</c>, with a byte order mark as a build writes it.</summary>
    public static void Part(string path, string name, string text)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Update);
        using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(true));
        writer.Write(text);
    }

    /// <summary>Adds a part of these bytes to the package at <paramref name="path"/>.</summary>
    public static void Part(string path, string name, byte[] bytes)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Update);
        using var stream = zip.CreateEntry(name).Open();
        stream.Write(bytes);
    }

    /// <summary>A procedure's element, its header and body as written.</summary>
    public static string Procedure(string schema, string name, string body) =>
        $"""<Element Type="SqlProcedure" Name="[{schema}].[{name}]"><Property Name="BodyScript"><Value><![CDATA[{"\n"}{body}]]></Value></Property><Property Name="IsAnsiNullsOn" Value="True" /><Annotation Type="SysCommentsObjectAnnotation"><Property Name="HeaderContents" Value="CREATE PROCEDURE {schema}.{name} AS" /></Annotation></Element>""";

    /// <summary>A view's element, its header and query as written.</summary>
    public static string View(string schema, string name, string query) =>
        $"""<Element Type="SqlView" Name="[{schema}].[{name}]"><Property Name="QueryScript"><Value><![CDATA[{"\n"}{query}]]></Value></Property><Property Name="IsAnsiNullsOn" Value="True" /><Annotation Type="SysCommentsObjectAnnotation"><Property Name="HeaderContents" Value="CREATE VIEW {schema}.{name} AS" /></Annotation></Element>""";

    /// <summary>A synonym's element, standing for the name written.</summary>
    public static string Synonym(string schema, string name, string target) =>
        $"""<Element Type="SqlSynonym" Name="[{schema}].[{name}]"><Property Name="ForObjectScript"><Value><![CDATA[{target}]]></Value></Property></Element>""";

    /// <summary>An alias type's element: <c>CREATE TYPE schema.name FROM base</c>, NOT NULL when <paramref name="notNull"/>.</summary>
    public static string AliasType(string schema, string name, string baseType, int? length = null, bool notNull = false) =>
        $"""<Element Type="SqlUserDefinedDataType" Name="[{schema}].[{name}]">{(notNull ? """<Property Name="IsNullable" Value="False" />""" : "")}{(length is { } l ? $"""<Property Name="Length" Value="{l}" />""" : "")}<Relationship Name="Type"><Entry><References ExternalSource="BuiltIns" Name="[{baseType}]" /></Entry></Relationship></Element>""";

    private static string Column(string schema, string table, string column)
    {
        var parts = column.Split(' ');
        var nullable = parts[1].EndsWith('?');
        var type = parts[1].TrimEnd('?');
        var length = type.Contains('(', StringComparison.Ordinal) ? type[(type.IndexOf('(', StringComparison.Ordinal) + 1)..^1] : null;
        var name = length is null ? type : type[..type.IndexOf('(', StringComparison.Ordinal)];
        var reference = name.Contains('.', StringComparison.Ordinal)
            ? $"""<References Name="[{name.Replace(".", "].[", StringComparison.Ordinal)}]" />"""
            : $"""<References ExternalSource="BuiltIns" Name="[{name}]" />""";
        return $"""<Entry><Element Type="SqlSimpleColumn" Name="[{schema}].[{table}].[{parts[0]}]">{(nullable ? "" : """<Property Name="IsNullable" Value="False" />""")}<Relationship Name="TypeSpecifier"><Entry><Element Type="SqlTypeSpecifier">{(length is null ? "" : $"""<Property Name="Length" Value="{length}" />""")}<Relationship Name="Type"><Entry>{reference}</Entry></Relationship></Element></Entry></Relationship></Element></Entry>""";
    }
}
