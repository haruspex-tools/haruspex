using System.Text.Json.Nodes;
using Haruspex.Collections;
using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// The folds a document's canonical value sets carry (<see cref="IrDocumentFolds"/>): each set holds its own fold, wherever its type
/// stands, so the table the writer writes holds exactly them. A table type with an identity, computed or rowversion column has no
/// row type, so there its column's type is the only place the set stands. Two different folds under one name can still be built,
/// and are refused when the folds are gathered.
/// </summary>
public class IrDocumentFoldsTests
{
    private const string Name = "Latin1_General_100_CI_AS.codepage";

    private static readonly IrFold Fold = new("\u0000", new Dictionary<string, string> { ["O"] = "Oo" }.ToEquatableMap(c => c.Key, c => c.Value));

    private static readonly IrScalar State = new(IrScalarKind.String, null, "varchar(10)", new IrFacets(
        Values: new IrValueSet([new IrValue("HELD", IsString: true), new IrValue("OPEN", IsString: true)], new IrCanonicalMatch(Name, Fold), [new IrFactSource(IrFactSourceKind.Check, "ck_state")])));
    private static readonly IrDocument Empty = new(new IrSource("tsql"), [], new Dictionary<string, IrObjectType>(), []);

    private static IrObject Procedure(EquatableArray<IrParameter> parameters, EquatableArray<IrResult>? results) =>
        new("depot.p", "p", IrObjectKind.Procedure, "procedures/p.sql:1:1", parameters, results);

    /// <summary>A document whose one canonical set stands in <paramref name="place"/>, nested in an array where it can be.</summary>
    private static IrDocument WithSetIn(string place) => place switch
    {
        "parameter" => Empty with { Objects = [Procedure([new IrParameter("@states", new IrArray(State), HasDefault: false, Passing: new IrPassedIn())], [])] },
        "result" => Empty with { Objects = [Procedure([], [new IrResult(IrEncoding.Json, new IrArray(State), [])])] },
        "named type's field" => Empty with { Types = new Dictionary<string, IrObjectType> { ["Row"] = new([new IrField("state", State, IrPresence.Always, [])]) } },
        "named type's field's read" => Empty with
        {
            Types = new Dictionary<string, IrObjectType>
            {
                ["Row"] = new([new IrField("state", new IrScalar(IrScalarKind.String, null, null), IrPresence.Always, []) { Reads = [new IrKeyRead(IrKeyReadBy.WithColumn, State)] }]),
            },
        },
        "table type's column" => Empty with
        {
            // A type with an identity column has no row type, so the parameter that takes it is unknown.
            Objects = [Procedure([new IrParameter("@crates", new IrUnknownType(IrUnknownReason.UnsupportedSqlType), HasDefault: false, Passing: new IrPassedTable("depot.crate_list"))], [])],
            Unknowns = [new IrUnknown("depot.p", "parameters.@crates", IrUnknownReason.UnsupportedSqlType, "The table type depot.crate_list has an identity column.", "procedures/p.sql:2:5")],
            TableTypes = new Dictionary<string, IrTableType>
            {
                ["depot.crate_list"] = new(
                    "depot",
                    "crate_list",
                    [
                        new IrTableColumn("serial", "int", Nullable: false) { Generated = IrColumnGeneration.Identity },
                        new IrTableColumn("state", "varchar(10)", Nullable: false) { Type = State, Collation = "Latin1_General_100_CI_AS" },
                    ],
                    "types/crate_list.sql:1:1"),
            }.ToEquatableMap(t => t.Key, t => t.Value),
        },
        _ => throw new ArgumentOutOfRangeException(nameof(place), place, null),
    };

    [Theory]
    [InlineData("parameter")]
    [InlineData("result")]
    [InlineData("named type's field")]
    [InlineData("named type's field's read")]
    [InlineData("table type's column")]
    public void A_canonical_set_s_fold_is_gathered_wherever_its_type_stands(string place)
    {
        var folds = IrDocumentFolds.Of(WithSetIn(place));

        Assert.Equal(Name, Assert.Single(folds).Key);
        Assert.Equal(Fold, folds[Name]);
    }

    [Theory]
    [InlineData("parameter")]
    [InlineData("result")]
    [InlineData("named type's field")]
    [InlineData("table type's column")]
    public void The_written_folds_hold_the_set_s_fold_and_read_back_equal(string place)
    {
        var document = WithSetIn(place);
        var text = IrJsonWriter.Write(document);

        Assert.Equal([Name], JsonNode.Parse(text)!["folds"]!.AsObject().Select(f => f.Key));
        Assert.Equal(document, IrJsonReader.Read(text));
    }

    [Fact]
    public void A_document_with_no_canonical_set_writes_no_folds() =>
        Assert.Empty(JsonNode.Parse(IrJsonWriter.Write(Empty))!["folds"]!.AsObject());

    [Fact]
    public void Two_different_folds_under_one_name_are_refused_when_gathered_and_when_written()
    {
        // A document combining two databases can hold the same collation's fold as two versions of haruspex observed it: the name
        // is the collation's and the kind of string's, not the fold's content.
        var other = State with { Facets = State.Facets! with { Values = State.Facets.Values! with { Match = new IrCanonicalMatch(Name, Fold with { Ignored = "-" }) } } };
        var document = WithSetIn("named type's field") with
        {
            Types = new Dictionary<string, IrObjectType> { ["Row"] = new([new IrField("state", State, IrPresence.Always, []), new IrField("was", other, IrPresence.Always, [])]) },
        };

        var gathered = Assert.Throws<InvalidOperationException>(() => IrDocumentFolds.Of(document));
        var written = Assert.Throws<ArgumentException>(() => IrJsonWriter.Write(document));

        Assert.Contains(Name, gathered.Message, StringComparison.Ordinal);
        Assert.Contains($"Two value sets carry different folds named {Name}", written.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void One_fold_carried_by_several_sets_is_written_once()
    {
        var document = WithSetIn("named type's field") with
        {
            Types = new Dictionary<string, IrObjectType> { ["Row"] = new([new IrField("state", State, IrPresence.Always, []), new IrField("was", State, IrPresence.Always, [])]) },
        };

        Assert.Single(IrDocumentFolds.Of(document));
        Assert.Equal(document, IrJsonReader.Read(IrJsonWriter.Write(document)));
    }
}
