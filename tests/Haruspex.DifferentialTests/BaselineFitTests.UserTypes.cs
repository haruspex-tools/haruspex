using System.Data;
using Haruspex.Ir;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// The IR's definitions of <c>xml</c> schema collections (0.48) held to the server: two collections the IR holds equal take the
/// same documents, and one an <c>ALTER XML SCHEMA COLLECTION … ADD</c> gave more documents, which the IR holds apart, refuses one
/// the first took. Each collection is created in a database of its own, whose writes are committed: a collection created in the
/// shared database's open transaction deadlocks the call that uses it (observed, 1205). Why:
/// docs/decisions/0170-the-ir-carries-an-xml-schema-collection-s-and-a-clr-type-s-definition.md.
/// </summary>
public partial class BaselineFitTests
{
    private const string Order = """<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"><xs:element name="order"><xs:complexType><xs:sequence><xs:element name="qty" type="xs:int"/><xs:any processContents="lax" minOccurs="0" maxOccurs="unbounded"/></xs:sequence></xs:complexType></xs:element></xs:schema>""";

    private const string Notes = """<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:notes"><xs:element name="note" type="xs:int"/></xs:schema>""";

    /// <summary>Documents a call may send: well-formed and not, of the collection's element and not, one top-level node and two.</summary>
    private static readonly string[] Documents =
    [
        "<order><qty>2</qty></order>",
        "<order><qty>two</qty></order>",
        "<order/>",
        "<order><qty>2</qty><gift/></order>",
        "<order><qty>2</qty><n:note xmlns:n=\"urn:notes\">7</n:note></order>",
        "<order><qty>2</qty><n:note xmlns:n=\"urn:notes\">soon</n:note></order>",
        "<order><qty>2</qty></order><order><qty>3</qty></order>",
        "<basket/>",
        "",
    ];

    private const string TakeProcedure = "CREATE PROCEDURE drift.take @v xml(drift.sc) AS SELECT CAST(1 AS int) AS id;";

    /// <summary>The scripts that create the collection: one literal of its schemas, then each script an addition to it.</summary>
    private static string[] Collection(string schemas, params string[] added) =>
        [$"CREATE XML SCHEMA COLLECTION drift.sc AS N'{schemas}';", .. added.Select(a => $"ALTER XML SCHEMA COLLECTION drift.sc ADD N'{a}';")];

    public static TheoryData<string, string[], string[]> Alike => new()
    {
        {
            "spelt otherwise",
            Collection(Order),
            Collection(Order.Replace("<xs:sequence>", "<!-- the lines of an order -->\n  <xs:sequence>", StringComparison.Ordinal)
                .Replace("""<xs:element name="qty" type="xs:int"/>""", """<xs:element type="xs:int" name="qty"></xs:element>""", StringComparison.Ordinal))
        },
        { "given at once or added to", Collection(Order + Notes), Collection(Order, Notes) },
    };

    [Theory]
    [MemberData(nameof(Alike))]
    public async Task Collections_the_IR_holds_equal_take_the_same_documents(string how, string[] first, string[] second)
    {
        Assert.NotNull(how);
        Assert.Empty(IrFit.Of(Taking(first), Taking(second), new IrFitOptions()));
        Assert.Equal(await AcceptedAsync(first), await AcceptedAsync(second));
    }

    [Fact]
    public async Task A_collection_added_to_is_refused_and_fails_a_document_its_wildcard_took()
    {
        var (before, after) = (Collection(Order), Collection(Order, Notes));

        var finding = Assert.Single(IrFit.Of(Taking(before), Taking(after), new IrFitOptions()));
        Assert.Equal(IrChangeKind.XmlSchemaCollectionChanged, finding.Change.Kind);

        // The note the lax wildcard passed over is validated once its element is declared, and "soon" is no int.
        var (was, now) = (await AcceptedAsync(before), await AcceptedAsync(after));
        Assert.Null(was[5]);
        Assert.Equal(6926, now[5]);
    }

    private static IrDocument Taking(string[] collection) =>
        InferProcedure.Infer("drift.*", ("schema.sql", "CREATE SCHEMA drift;"), ("type.sql", string.Join("\nGO\n", collection)), ("take.sql", TakeProcedure));

    /// <summary>Each of <see cref="Documents"/> sent to a procedure of the collection <paramref name="collection"/> creates: null where it is taken, or the server's error number.</summary>
    private async Task<int?[]> AcceptedAsync(string[] collection)
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await server.ScratchAsync();
        await database.ExecuteAsync("CREATE SCHEMA drift;", token);
        foreach (var batch in collection)
            await database.ExecuteAsync(batch, token);
        await database.ExecuteAsync(TakeProcedure, token);
        var errors = new List<int?>();
        foreach (var document in Documents)
            errors.Add(await CallAsync(database, new SqlParameter("@v", SqlDbType.NVarChar, -1) { Value = document }, token));
        return [.. errors];
    }
}
