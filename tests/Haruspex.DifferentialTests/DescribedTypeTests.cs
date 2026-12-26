using Haruspex.DifferentialTests.Server;
using Haruspex.DifferentialTests.Validation;
using Haruspex.Ir;

namespace Haruspex.DifferentialTests;

/// <summary>
/// The SQL type the IR gives each column of a procedure's first rowset is the one SQL Server describes for it
/// (<c>sys.dm_exec_describe_first_result_set_for_object</c>). The validator checks values against the IR's kinds and facets,
/// which a wrong precision or length can still pass; this checks the type itself, which the expressions compute
/// (Haruspex.SqlServer.Inference's README.md, "Expressions"). Nullability is not compared: the server's description of it is
/// its own estimate, looser than what haruspex proves (COALESCE is described as nullable whatever its arguments). A fixture that
/// declares no collation may claim a string cut by characters longer than the server's (<see cref="UndeclaredWidths"/>).
/// </summary>
public class DescribedTypeTests(SqlServerFixture server)
{
    public static TheoryData<string> Fixtures { get; } = [.. Runs.Fixtures];

    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task Each_typed_rowset_column_has_the_type_sql_server_describes(string fixture)
    {
        await server.RequireAsync();
        var cancel = TestContext.Current.CancellationToken;
        var document = Fixture.Named(fixture).Ir;
        var differences = new List<string>();

        // The server describes procedures from metadata, which a read session's user may not see; nothing is written.
        await using var session = await server.WriteAsync(cancel);
        var collation = await UndeclaredWidths.CollationAsync(session, cancel);
        var declared = new Lazy<IrDocument>(() => Fixture.Named(fixture).IrDeclaring(collation));
        foreach (var procedure in document.Objects.Where(p => !Runs.NotRun.ContainsKey(p.Id)))
        {
            if (procedure.Results is not [{ Encoding: IrEncoding.Rowset, Type: IrArray { Items: IrRef row } }, ..])
                continue;

            var described = new Dictionary<string, string>(StringComparer.Ordinal);
            // An xml column typed by a schema collection is described as xml beside the collection it is bound to, which the IR
            // spells in the type, with DOCUMENT where it is one (decision 0133).
            await using (var command = session.Command(
                // A column without a name is found by its place, as the IR's path finds it (decision 0159).
                "SELECT ISNULL(name, CONCAT('[#', column_ordinal, ']')), system_type_name + IIF(xml_collection_name IS NULL, '', '(' + IIF(is_xml_document = 1, 'DOCUMENT ', '') + xml_collection_schema + '.' + xml_collection_name + ')') " +
                // A procedure the server can't describe gives one row of its error, with no type.
                "FROM sys.dm_exec_describe_first_result_set_for_object(OBJECT_ID(@name), 0) WHERE system_type_name IS NOT NULL;"))
            {
                command.Parameters.AddWithValue("@name", procedure.Id);
                await using var reader = await command.ExecuteReaderAsync(cancel);
                while (await reader.ReadAsync(cancel))
                    described[reader.GetString(0)] = reader.GetString(1);
            }

            // A procedure whose first result set the server cannot describe (temporary tables, branches of other shapes) is
            // left to the value checks.
            if (described.Count == 0)
                continue;

            // The column's type with the collation declared, read only for one that differs: the row type's name may be another.
            string? Declared(int i) =>
                declared.Value.Objects.Single(p => p.Id == procedure.Id).Results is [{ Type: IrArray { Items: IrRef same } }, ..]
                    && declared.Value.Types[same.Name].Fields[i].Type is IrScalar scalar ? scalar.Sql : null;

            foreach (var (field, i) in document.Types[row.Name].Fields.Select((f, i) => (f, i)))
            {
                var key = IrValidator.KeyOf(field, i);
                if (field.Type is IrScalar { Sql: { } sql } && described.TryGetValue(key, out var type) && !string.Equals(sql, type, StringComparison.OrdinalIgnoreCase)
                    && !UndeclaredWidths.Explain(sql, Declared(i), type))
                {
                    differences.Add($"{procedure.Id}.{key}: the IR says {sql}, SQL Server describes {type}");
                }
            }
        }

        Assert.True(differences.Count == 0, "Types the IR claims differ from SQL Server's:\n" + string.Join("\n", differences));
    }
}
