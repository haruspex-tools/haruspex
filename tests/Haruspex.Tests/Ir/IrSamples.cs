using Haruspex.Collections;
using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// An IR document built by hand that holds every type node and every optional property of the format at least once, so a
/// test of the reader, the writer or the schema that passes on it has met the whole format. Its names are invented: a shop's
/// orders.
/// </summary>
internal static class IrSamples
{
    private static readonly IrFactSource FromType = new(IrFactSourceKind.Type, "nvarchar(40)");

    private static readonly IrNullReason Column = new(IrNullRule.NullableColumn, "sales.orders.note");

    /// <summary>A column a field is read from (0.26), with no SQL type, as a column of a type the IR doesn't type would have.</summary>
    private static readonly IrSourceColumn OrderId = new("sales.orders.order_id", null, "tables/orders.sql:2:5");

    private static readonly IrSourceColumn Channel = new("sales.orders.channel", "varchar(10)", "tables/orders.sql:6:5");

    private static readonly IrScalar Int = new(IrScalarKind.Number, IrFormat.Int32, "int");

    private static readonly IrScalar Note = new(IrScalarKind.String, null, "nvarchar(40)", new IrFacets(Length: new IrLength(40, IsFixed: false, IrLengthUnit.Utf16, IrByteEncoding.Unknown, FromType)));

    /// <summary>A parameter's text a body may read as JSON (0.49).</summary>
    private static readonly IrScalar Text = new(IrScalarKind.String, null, "nvarchar(max)");

    /// <summary>A case-insensitive fold that ignores two characters, which <see cref="Everything"/>'s canonical set carries.</summary>
    private static readonly IrFold Latin1Fold = new("\u0000\u00ad", new Dictionary<string, string> { ["A"] = "Aa", ["AE"] = "\u00c6\u00e6", [" "] = " " }.ToEquatableMap(c => c.Key, c => c.Value));

    /// <summary>The document.</summary>
    public static IrDocument Everything { get; } = new(
        new IrSource("tsql")
        {
            Session = [new IrSessionOption("ansiWarnings", true), new IrSessionOption("concatNullYieldsNull", false)],
            Package = new IrPackage("shop.dacpac", Hash('a')),
            References =
            [
                new IrPackageReference("master.dacpac", null, "master"),
                new IrPackageReference("ledger.dacpac", Hash('c'), "$(Ledger)"),
                new IrPackageReference("catalogue.dacpac", Hash('b'), null),
            ],
        },
        [
            new IrObject(
                "sales.get_order",
                "GetOrder",
                IrObjectKind.Procedure,
                "procedures/get_order.sql:1:1",
                [
                    new IrParameter("@order_id", Int, HasDefault: false, Passing: new IrPassedIn()),
                    new IrParameter("@total", new IrScalar(IrScalarKind.Number, IrFormat.Decimal, "decimal(7,2)"), HasDefault: true, Passing: new IrPassedOut()),
                ],
                [
                    new IrResult(IrEncoding.Json, new IrRef("OrderRow"), [new IrNullReason(IrNullRule.NoRows, "procedures/get_order.sql:4:5")])
                    {
                        Name = "order",
                        Cardinality = IrCardinality.AtMostOne,
                    },
                    new IrResult(IrEncoding.Rowset, new IrArray(new IrRef("LineRow")), []) { Name = "lines" },
                ])
            {
                ReturnsCode = true,
            },
            new IrObject("sales.run_report", "RunReport", IrObjectKind.Procedure, "procedures/run_report.sql:1:1", [], null),
            new IrObject(
                "sql/find_orders.sql",
                "FindOrders",
                IrObjectKind.Query,
                "sql/find_orders.sql:1:1",
                [
                    new IrParameter("@customer_id", Int, HasDefault: false, Passing: new IrPassedIn()),
                    new IrParameter("@since", new IrUnknownType(IrUnknownReason.UndecidedParameter), HasDefault: false, Passing: new IrPassedIn()),
                ],
                [new IrResult(IrEncoding.Rowset, new IrArray(new IrRef("FindOrdersRow")), [])])
            {
                Text = "select order_id from sales.orders\nwhere customer_id = @customer_id and (@since is null or @since < 1);\n",
            },
        ],
        new Dictionary<string, IrObjectType>(StringComparer.Ordinal)
        {
            ["OrderRow"] = new(
            [
                new IrField(
                    "note",
                    new IrScalar(IrScalarKind.String, null, "nvarchar(40)", new IrFacets(Length: new IrLength(40, IsFixed: false, IrLengthUnit.Utf16, IrByteEncoding.Unknown, FromType))),
                    IrPresence.OmittedWhenNull,
                    [Column]),
                new IrField(
                    "code",
                    new IrScalar(IrScalarKind.String, null, "char(3)", new IrFacets(
                        Length: new IrLength(3, IsFixed: true, IrLengthUnit.Bytes, IrByteEncoding.Utf8, new IrFactSource(IrFactSourceKind.Type, "char(3)")),
                        MinLength: new IrMinLength(1, new IrFactSource(IrFactSourceKind.Check, "ck_orders_code")),
                        Values: new IrValueSet(
                            [new IrValue("new", IsString: true), new IrValue("old", IsString: true)],
                            IrValueMatch.Collation,
                            [new IrFactSource(IrFactSourceKind.Check, "ck_orders_code"), new IrFactSource(IrFactSourceKind.Expression, "procedures/get_order.sql:3:9")]))),
                    IrPresence.Always,
                    []),
                new IrField(
                    "state",
                    new IrScalar(IrScalarKind.String, null, "varchar(8)", new IrFacets(Values: new IrValueSet(
                        [new IrValue("due", IsString: true), new IrValue("paid", IsString: true)],
                        new IrCanonicalMatch("Latin1_General_100_CI_AS.codepage", Latin1Fold),
                        [new IrFactSource(IrFactSourceKind.Check, "ck_orders_state")]))),
                    IrPresence.Always,
                    []),
                new IrField(
                    "total",
                    new IrScalar(IrScalarKind.Number, IrFormat.Decimal, "decimal(7,2)", new IrFacets(
                        Digits: new IrDigits(7, 2, new IrFactSource(IrFactSourceKind.Type, "decimal(7,2)")),
                        Min: new IrBound("-1", Inclusive: false, new IrFactSource(IrFactSourceKind.Check, "ck_orders_total")),
                        Max: new IrBound("99999.99", Inclusive: true, new IrFactSource(IrFactSourceKind.Type, "decimal(7,2)")),
                        Values: new IrValueSet([new IrValue("0", IsString: false), new IrValue("-2.5", IsString: false)], IrValueMatch.Exact, [new IrFactSource(IrFactSourceKind.Engine, "$action")]))),
                    IrPresence.Always,
                    []),
                new IrField("lines", new IrArray(new IrRef("LineRow")) { ItemsNullableBecause = [Column], MinItems = 1, MaxItems = 3 }, IrPresence.Always, []),
                new IrField("pair", new IrTuple([new IrElement(Int, []), new IrElement(new IrScalar(IrScalarKind.Boolean, null, "bit"), [Column])]), IrPresence.Always, []),
                new IrField("tags", new IrRecord(new IrScalar(IrScalarKind.Date, null, "date"), [Column]), IrPresence.Always, []),
                new IrField("plain", new IrRecord(new IrScalar(IrScalarKind.Uuid, null, "uniqueidentifier"), []), IrPresence.Always, []),
                new IrField("either", new IrUnion([Int, new IrScalar(IrScalarKind.Time, null, "time(0)")]), IrPresence.Always, []),
                new IrField("payload", new IrJsonText(new IrRef("LineRow")), IrPresence.Always, []),
                new IrField("stored", new IrJsonText(), IrPresence.Always, []),
                new IrField("settings", new IrImport("OrderSettingsSchema", "./settings.js"), IrPresence.Always, []),
                new IrField("when", new IrScalar(IrScalarKind.Datetime, IrFormat.Offset, "datetimeoffset"), IrPresence.Always, []),
                new IrField("odd", new IrUnknownType(IrUnknownReason.UnsupportedExpression), IrPresence.Always, [new IrNullReason(IrNullRule.Unknown, "procedures/get_order.sql:5:9")]),
            ])
            {
                Identity = new IrTypeIdentity(IrTypeOwner.Procedure, "sales.get_order", "results[0]"),
                NameDeclared = true,
            },
            ["LineRow"] = new([new IrField("sku", Int, IrPresence.Always, []), new IrField("parts", new IrArray(new IrRef("LineRow")), IrPresence.Always, [])])
            {
                Identity = new IrTypeIdentity(IrTypeOwner.Function, "sales.line_tree", "<sales.line_tree>"),
                Recursive = true,
            },
            ["Bare"] = new([]),
            ["FindOrdersRow"] = new([new IrField("order_id", Int, IrPresence.Always, [])])
            {
                Identity = new IrTypeIdentity(IrTypeOwner.Query, "sql/find_orders.sql", "results[0][]"),
            },
        },
        [
            new IrUnknown("sales.get_order", "results[0].odd", IrUnknownReason.UnsupportedExpression, "An expression that is not modelled yet.", "procedures/get_order.sql:5:9"),
            new IrUnknown("sales.run_report", "results", IrUnknownReason.DynamicSql, "Dynamic SQL.", "procedures/run_report.sql:2:5"),
            new IrUnknown("sql/find_orders.sql", "parameters.@since", IrUnknownReason.UndecidedParameter, "Its uses don't decide its type.", "sql/find_orders.sql:2:42"),
        ])
    {
        Overrides =
        [
            new IrOverride("sales.get_order", "results[0].settings", IrOverrideSetting.Type, "Settings are checked by the application."),
            new IrOverride("sales.get_order", "results", IrOverrideSetting.Results, null) { Via = "sales.run_report" },
        ],
    };

    /// <summary>
    /// <see cref="Everything"/> combined with a baseline (0.24): its source names the baseline's, a key one of the two databases
    /// lacks may be left out whatever its value, and a result set only one of them returns may be missing.
    /// </summary>
    public static IrDocument Combined { get; } = Everything with
    {
        Source = Everything.Source with { Baseline = new IrSource("tsql") { Package = new IrPackage("shop-release.dacpac", Hash('d')) } },
        Objects =
        [
            .. Everything.Objects.Select(o => o.Id != "sales.get_order" ? o : o with
            {
                Results = [.. o.Results!, new IrResult(IrEncoding.Rowset, new IrArray(new IrRef("FindOrdersRow")), []) { MissingBecause = [new IrNullReason(IrNullRule.NotInBoth, "procedures/get_order.sql:9:5")], Name = "notes" }],
            }),
        ],
        Types = new Dictionary<string, IrObjectType>(Everything.Types)
        {
            ["FindOrdersRow"] = Everything.Types["FindOrdersRow"] with
            {
                Fields = [.. Everything.Types["FindOrdersRow"].Fields, new IrField("channel", new IrScalar(IrScalarKind.String, null, "varchar(10)"), IrPresence.Optional, [Column])],
            },
        },
    };

    /// <summary>
    /// <see cref="Combined"/> saying where its fields came from (0.25): the columns each is read from, and how each database gave it,
    /// so that it holds every property the format has.
    /// </summary>
    public static IrDocument Derived { get; } = Combined with
    {
        Source = Combined.Source with
        {
            Path = "database",
            Files = new Dictionary<string, string> { ["tables/orders.sql"] = Hash('e') }.ToEquatableMap(f => f.Key, f => f.Value),
        },
        Types = Combined.Types.ToDictionary(t => t.Key, t => t.Key != "FindOrdersRow" ? t.Value : t.Value with
        {
            Fields =
            [
                .. t.Value.Fields.Select(f => f.Name == "channel"
                    ? f with
                    {
                        From = [Channel],
                        Sides = new IrCandidateOnly(new IrFieldSide(IrPresence.Always, [Column], "varchar(10)") { From = [Channel] }),
                    }
                    : f with
                    {
                        From = [OrderId],
                        Sides = new IrBothSides(IrFieldSide.Of(f) with { From = [OrderId] }, IrFieldSide.Of(f) with { From = [OrderId] }),
                    }),
            ],
        }),
    };

    /// <summary>
    /// <see cref="Derived"/> with a table-valued parameter (0.26): its table type's definition, with a column of every kind,
    /// and its row, so that it holds every property of the format.
    /// </summary>
    public static IrDocument Whole { get; } = Derived with
    {
        Objects =
        [
            .. Derived.Objects.Select(o => o.Id != "sales.get_order" ? o : o with
            {
                Parameters = [.. o.Parameters, new IrParameter("@lines", new IrArray(new IrRef("LineListRow")), HasDefault: true, Passing: new IrPassedTable("sales.line_list"))],
            }),
        ],
        Types = new Dictionary<string, IrObjectType>(Derived.Types)
        {
            ["LineListRow"] = new([new IrField("sku", Int, IrPresence.Always, []), new IrField("note", Note, IrPresence.Always, [new IrNullReason(IrNullRule.NullableColumn, "sales.line_list.note")])])
            {
                Identity = new IrTypeIdentity(IrTypeOwner.TableType, "sales.line_list", "<sales.line_list>"),
            },
        },
        TableTypes = new Dictionary<string, IrTableType>
        {
            ["sales.line_list"] = new(
                "sales",
                "line_list",
                [
                    new IrTableColumn("sku", "int", Nullable: false) { Type = Int },
                    new IrTableColumn("note", "nvarchar(40)", Nullable: true) { Type = Note, Collation = "Latin1_General_100_CI_AS" },
                    new IrTableColumn("serial", "int", Nullable: false) { Type = Int, Generated = IrColumnGeneration.Identity },
                    new IrTableColumn("loud", null, Nullable: true) { Generated = IrColumnGeneration.Computed },
                ],
                "types/line_list.sql:1:1")
            {
                Keys = [new IrTableKey(["sku"]) { IgnoresDuplicates = true }, new IrTableKey(["serial"])],
                Checks = ["sku > 0"],
            },
        }.ToEquatableMap(t => t.Key, t => t.Value),
    };

    /// <summary>
    /// <see cref="Whole"/> with binary values (0.27): a parameter of no length, a field of a fixed length and one of a maximum, so
    /// that it holds every kind of scalar the format has.
    /// </summary>
    public static IrDocument Binary { get; } = Whole with
    {
        Objects =
        [
            .. Whole.Objects.Select(o => o.Id != "sales.get_order" ? o : o with
            {
                Parameters = [.. o.Parameters, new IrParameter("@photo", new IrScalar(IrScalarKind.Bytes, null, "varbinary(max)"), HasDefault: true, Passing: new IrPassedIn())],
            }),
        ],
        Types = Whole.Types.ToDictionary(t => t.Key, t => t.Key switch
        {
            "OrderRow" => t.Value with { Fields = [.. t.Value.Fields, new IrField("signature", Bytes("binary(32)", 32, isFixed: true), IrPresence.OmittedWhenNull, [Column])] },
            "LineRow" => t.Value with { Fields = [.. t.Value.Fields, new IrField("thumbnail", Bytes("varbinary(8000)", 8000, isFixed: false), IrPresence.Always, [])] },
            _ => t.Value,
        }),
    };

    /// <summary>
    /// <see cref="Binary"/> with a column declared to hold JSON of a schema (0.28): the declaration and the files it read, a claim
    /// that an object reads it, any JSON and any JSON object or array, and a string whose value set and minimum length a
    /// declaration states, so that it holds every property and every type node the format has.
    /// </summary>
    public static IrDocument Declared { get; } = Binary with
    {
        Types = Binary.Types.ToDictionary(t => t.Key, t => t.Key != "OrderRow" ? t.Value : t.Value with
        {
            Open = true,
            Fields =
            [
                .. t.Value.Fields,
                new IrField("extras", new IrJsonText(new IrAnyJson()), IrPresence.Always, [Column]),
                new IrField("live", new IrAnyJson(ObjectOrArray: true), IrPresence.OmittedWhenNull, [new IrNullReason(IrNullRule.JsonNullOrAbsent, "procedures/get_order.sql:6:9")]),
                new IrField("mode", new IrScalar(IrScalarKind.String, null, null, new IrFacets(
                    Length: new IrLength(10, IsFixed: false, IrLengthUnit.CodePoints, IrByteEncoding.Unknown, new IrFactSource(IrFactSourceKind.Declared, "sales.orders.settings")),
                    MinLength: new IrMinLength(1, new IrFactSource(IrFactSourceKind.Declared, "sales.orders.settings")),
                    Values: new IrValueSet([new IrValue("fast", IsString: true), new IrValue("slow", IsString: true)], IrValueMatch.Exact, [new IrFactSource(IrFactSourceKind.Declared, "sales.orders.settings")]))), IrPresence.Optional, []),
            ],
        }),
        Declarations = new()
        {
            Columns =
            [
                new IrColumnDeclaration(
                    "sales.orders.settings",
                    "schemas/order-settings.schema.json",
                    "/$defs/settings",
                    new Dictionary<string, string> { ["schemas/order-settings.schema.json"] = Hash('a'), ["schemas/common.schema.json"] = Hash('b') }.ToEquatableMap(f => f.Key, f => f.Value)),
            ],
        },
        Overrides = [.. Binary.Overrides, new IrOverride("sales.get_order", "results", IrOverrideSetting.ColumnJson, null) { Via = "sales.orders.settings" }],
    };

    /// <summary>An invented build of haruspex: a preview's version and the whole commit it was built from.</summary>
    public static IrBuild Build { get; } = new("0.0.0-preview-0123abcd") { Commit = "0123abcd" + new string('e', 32) };

    /// <summary>
    /// <see cref="Declared"/> with the build that wrote it named (0.30), its own source's and its baseline's: so that it holds every
    /// property the format has. The baseline names another build, as one read from an older file of the same version would.
    /// </summary>
    public static IrDocument Stamped { get; } = Declared with
    {
        Source = Declared.Source with
        {
            WrittenBy = Build,
            Baseline = Declared.Source.Baseline with { WrittenBy = new IrBuild("0.0.0-preview-4567cdef") { Commit = "4567cdef" + new string('f', 32) } },
        },
    };

    /// <summary>
    /// <see cref="Stamped"/> with packages the config file declared builds (0.31): its own package and one it refers to, and its
    /// baseline's package, so that it holds every property the format has.
    /// </summary>
    public static IrDocument Built { get; } = Stamped with
    {
        Source = Stamped.Source with
        {
            Builds = ["shop.dacpac", "catalogue.dacpac"],
            Baseline = Stamped.Source.Baseline with { Builds = ["shop-release.dacpac"] },
        },
    };

    /// <summary>
    /// <see cref="Built"/> with its baseline read from several folders (0.32), so that it holds every property the format has: its
    /// own source names its one <c>path</c>, and its baseline, read from two folders, their <c>paths</c>.
    /// </summary>
    public static IrDocument Folders { get; } = Built with
    {
        Source = Built.Source with { Baseline = Built.Source.Baseline with { Path = null, Paths = ["release/tables", "release/procedures"] } },
    };

    /// <summary>
    /// <see cref="Folders"/> with a description on its first object, that object's first parameter and the first field of
    /// <c>FindOrdersRow</c> (0.33), so that it holds every property the format has.
    /// </summary>
    public static IrDocument Described { get; } = Folders with
    {
        Objects =
        [
            Folders.Objects[0] with
            {
                Description = "One order, with its lines.",
                Parameters = [Folders.Objects[0].Parameters[0] with { Description = "The order to read." }, .. Folders.Objects[0].Parameters.Skip(1)],
            },
            .. Folders.Objects.Skip(1),
        ],
        Types = Folders.Types.ToDictionary(
            t => t.Key,
            t => t.Key == "FindOrdersRow" ? t.Value with { Fields = [t.Value.Fields[0] with { Description = "The order's own number." }, .. t.Value.Fields.Skip(1)] } : t.Value,
            StringComparer.Ordinal),
    };

    /// <summary>
    /// <see cref="Described"/> with an XML value (0.34) in <c>FindOrdersRow</c>, typed by a schema collection, a number read from
    /// XML, NULL by the rule <c>xml-value</c>, and an XML parameter, so that it holds every property and kind the format has, and
    /// still holds an XML value with any one property taken away.
    /// </summary>
    public static IrDocument Xml { get; } = Described with
    {
        Objects = [Described.Objects[0] with { Parameters = [.. Described.Objects[0].Parameters, new IrParameter("@spec", new IrScalar(IrScalarKind.Xml, null, "xml"), true, new IrPassedIn())] }, .. Described.Objects.Skip(1)],
        Types = Described.Types.ToDictionary(
            t => t.Key,
            t => t.Key == "FindOrdersRow"
                ? t.Value with
                {
                    Fields =
                    [
                        .. t.Value.Fields,
                        new IrField("spec", new IrScalar(IrScalarKind.Xml, null, "xml(sales.spec_schema)"), IrPresence.Always, [new IrNullReason(IrNullRule.NullableColumn, "procedures/find_orders.sql:3:12")]),
                        new IrField("weight", new IrScalar(IrScalarKind.Number, IrFormat.Decimal, "decimal(9,2)"), IrPresence.Always, [new IrNullReason(IrNullRule.XmlValue, "procedures/find_orders.sql:3:20")]),
                    ],
                }
                : t.Value,
            StringComparer.Ordinal),
    };

    /// <summary>
    /// <see cref="Xml"/> with facts an XML schema collection proves (0.35): the number <c>weight</c> read from XML is bounded below
    /// and above by its node's simple type, and so is <c>OrderRow</c>'s <c>grams</c>, so that it holds every property and kind the
    /// format has, and still holds such a fact with any one property, or either type, taken away.
    /// </summary>
    public static IrDocument SchemaFacts { get; } = Xml with
    {
        Types = Xml.Types.ToDictionary(
            t => t.Key,
            t => t.Key == "OrderRow"
                ? t.Value with
                {
                    Fields =
                    [
                        .. t.Value.Fields,
                        new IrField(
                            "grams",
                            new IrScalar(IrScalarKind.Number, IrFormat.Int32, "int", new IrFacets(Min: new IrBound("1", true, new IrFactSource(IrFactSourceKind.XmlSchema, "sales.spec_schema spec/@grams")))),
                            IrPresence.Always,
                            [new IrNullReason(IrNullRule.XmlValue, "procedures/list_orders.sql:4:10")]),
                    ],
                }
                : t.Key == "FindOrdersRow"
                ? t.Value with
                {
                    Fields =
                    [
                        .. t.Value.Fields.Select(f => f.Name == "weight"
                            ? f with
                            {
                                Type = ((IrScalar)f.Type) with
                                {
                                    Facets = new IrFacets(
                                        Min: new IrBound("0", false, new IrFactSource(IrFactSourceKind.XmlSchema, "sales.spec_schema spec/@weight")),
                                        Max: new IrBound("500", true, new IrFactSource(IrFactSourceKind.XmlSchema, "sales.spec_schema spec/@weight"))),
                                },
                            }
                            : f),
                    ],
                }
                : t.Value,
            StringComparer.Ordinal),
    };

    /// <summary>A binary value of a length its type gives.</summary>
    public static IrScalar Bytes(string sql, int length, bool isFixed) =>
        new(IrScalarKind.Bytes, null, sql, new IrFacets(Length: new IrLength(length, isFixed, IrLengthUnit.Bytes, IrByteEncoding.Unknown, new IrFactSource(IrFactSourceKind.Type, sql))));

    /// <summary>Every type node in a document, nested ones included, each once per place it appears.</summary>
    public static IEnumerable<IrType> TypeNodes(IrDocument document) =>
        document.Objects.SelectMany(o => o.Parameters.Select(p => p.Type).Concat(o.Results?.Select(r => r.Type) ?? []))
            .Concat(document.Types.Values.SelectMany(t => t.Fields.Select(f => f.Type)))
            .SelectMany(IrTypeTree.Within);

    /// <summary>
    /// <see cref="SchemaFacts"/> with a REST endpoint's response declared (0.36), and the claim that <c>sales.get_order</c> reads it,
    /// so that it holds every property the format has.
    /// </summary>
    public static IrDocument Endpoints { get; } = SchemaFacts with
    {
        Declarations = SchemaFacts.Declarations with
        {
            Endpoints =
            [
                new IrEndpointDeclaration(
                    "GET",
                    "https://billing.example/plans/{id}",
                    "schemas/plan.schema.json",
                    "/$defs/plan",
                    new Dictionary<string, string> { ["schemas/plan.schema.json"] = Hash('c'), ["schemas/tier.schema.json"] = Hash('d') }.ToEquatableMap(f => f.Key, f => f.Value)),
            ],
        },
        Overrides = [.. SchemaFacts.Overrides, new IrOverride("sales.get_order", "results", IrOverrideSetting.EndpointJson, null) { Via = "GET https://billing.example/plans/{id}" }],
    };

    /// <summary>
    /// <see cref="Endpoints"/> with a parameter declared to hold JSON (0.37): <c>sales.get_order</c>'s first parameter given what it
    /// parses to, its declaration, and the claim that <c>sales.get_order</c> reads it, so that it holds every property the format has.
    /// </summary>
    public static IrDocument Parameters { get; } = Endpoints with
    {
        Objects = [.. Endpoints.Objects.Select(o => o.Id == "sales.get_order" && o.Parameters.Count > 0
            ? o with { Parameters = [o.Parameters[0] with { Content = new IrScalar(IrScalarKind.String, null, null, null) }, .. o.Parameters.Skip(1)] }
            : o)],
        Declarations = Endpoints.Declarations with
        {
            Parameters =
            [
                new IrParameterDeclaration(
                    "sales.get_order.@order_id",
                    "schemas/order.schema.json",
                    "/$defs/order",
                    new Dictionary<string, string> { ["schemas/order.schema.json"] = Hash('e'), ["schemas/customer.schema.json"] = Hash('f') }.ToEquatableMap(f => f.Key, f => f.Value)),
            ],
        },
        Overrides = [.. Endpoints.Overrides, new IrOverride("sales.get_order", "results", IrOverrideSetting.ParameterJson, null) { Via = "sales.get_order.@order_id" }],
    };

    /// <summary>
    /// <see cref="Parameters"/> with the JSON CLR functions are declared to return (0.40): a scalar function's value and a table
    /// function's column, each declared, and the claim that <c>sales.get_order</c> reads each, so that it holds every property the
    /// format has.
    /// </summary>
    public static IrDocument Functions { get; } = Parameters with
    {
        Declarations = Parameters.Declarations with
        {
            Functions =
            [
                new IrFunctionDeclaration("rest.get_plan", null, "schemas/plan.schema.json", null, new Dictionary<string, string> { ["schemas/plan.schema.json"] = Hash('a'), ["schemas/tier.schema.json"] = Hash('c') }.ToEquatableMap(f => f.Key, f => f.Value)),
                new IrFunctionDeclaration("io.read_lines", "payload", "schemas/line.schema.json", "/$defs/line", new Dictionary<string, string> { ["schemas/line.schema.json"] = Hash('b'), ["schemas/sku.schema.json"] = Hash('d') }.ToEquatableMap(f => f.Key, f => f.Value)),
            ],
        },
        Overrides =
        [
            .. Parameters.Overrides,
            new IrOverride("sales.get_order", "results", IrOverrideSetting.FunctionJson, null) { Via = "rest.get_plan" },
            new IrOverride("sales.get_order", "results", IrOverrideSetting.FunctionJson, null) { Via = "io.read_lines.payload" },
        ],
    };

    /// <summary>
    /// <see cref="Functions"/> with what 0.41 added: <c>FindOrdersRow</c>'s <c>weight</c> drawn from a set a filter proves, and a new
    /// field of <c>OrderRow</c>, <c>rank</c>, drawn from another, so that it holds every property and kind the format has, and still
    /// holds such a fact with any one property, or either type, taken away.
    /// </summary>
    public static IrDocument Filtered { get; } = Functions with
    {
        Types = Functions.Types.ToDictionary(
            t => t.Key,
            t => t.Key == "OrderRow"
                ? t.Value with
                {
                    Fields =
                    [
                        .. t.Value.Fields,
                        new IrField(
                            "rank",
                            new IrScalar(IrScalarKind.Number, IrFormat.Int32, "int", new IrFacets(Values: new IrValueSet([new IrValue("1", IsString: false)], IrValueMatch.Exact, [new IrFactSource(IrFactSourceKind.Filter, "procedures/list_orders.sql:5:7")]))),
                            IrPresence.Always,
                            []),
                    ],
                }
                : t.Key == "FindOrdersRow"
                ? t.Value with
                {
                    Fields =
                    [
                        .. t.Value.Fields.Select(f => f.Name == "weight"
                            ? f with
                            {
                                Type = ((IrScalar)f.Type) with
                                {
                                    Facets = (((IrScalar)f.Type).Facets ?? new IrFacets()) with
                                    {
                                        Values = new IrValueSet(
                                            [new IrValue("10", IsString: false), new IrValue("20", IsString: false)],
                                            IrValueMatch.Exact,
                                            [new IrFactSource(IrFactSourceKind.Filter, "procedures/find_orders.sql:6:7")]),
                                    },
                                },
                            }
                            : f),
                    ],
                }
                : t.Value,
            StringComparer.Ordinal),
    };

    /// <summary>
    /// <see cref="Filtered"/> with what 0.42 added: an operation of a service's OpenAPI document, recorded with its service, and the
    /// claim that <c>sales.get_order</c> reads it, so that it holds every property the format has.
    /// </summary>
    public static IrDocument Documented { get; } = Filtered with
    {
        Declarations = Filtered.Declarations with
        {
            Endpoints =
            [
                .. Filtered.Declarations.Endpoints,
                new IrEndpointDeclaration(
                    "GET",
                    "https://gateway.example/billing/plans/{id}",
                    "openapi/billing.json",
                    "/paths/~1plans~1{id}/get/responses",
                    new Dictionary<string, string> { ["openapi/billing.json"] = Hash('f'), ["openapi/shared.json"] = Hash('a') }.ToEquatableMap(f => f.Key, f => f.Value),
                    new IrServiceDocument("https://gateway.example/billing", "openapi/billing.json")),
            ],
        },
        Overrides = [.. Filtered.Overrides, new IrOverride("sales.get_order", "results", IrOverrideSetting.EndpointJson, null) { Via = "GET https://gateway.example/billing/plans/{id}" }],
    };

    /// <summary>
    /// <see cref="Documented"/> with what 0.43 added: <c>sales.get_order</c>'s first parameter refused NULL by the errors that end a
    /// NULL's paths, and the first input parameter of another object accepted NULL with a reason, so that it holds every property the
    /// format has.
    /// </summary>
    public static IrDocument Refusing { get; } = Documented with
    {
        Objects = [.. Documented.Objects.Select((o, i) => o.Id == "sales.get_order"
            ? o with
            {
                Parameters =
                [
                    o.Parameters[0] with { Passing = new IrPassedIn(new IrNullRefused([new IrRefusal("procedures/get_order.sql:4:24", "THROW 50001"), new IrRefusal("procedures/get_order.sql:6:5", "RAISERROR severity 16")], defaultRefused: false)) },
                    .. o.Parameters.Skip(1),
                ],
            }
            : i == Documented.Objects.Select((x, j) => (x, j)).First(p => p.x.Id != "sales.get_order" && p.x.Parameters.Any(q => !q.IsOutput && q.TableType is null)).j
            ? o with
            {
                Parameters = [.. o.Parameters.Select((q, k) => k == o.Parameters.Select((r, n) => (r, n)).First(p => !p.r.IsOutput && p.r.TableType is null).n
                    ? q with { Passing = new IrPassedIn(new IrNullAccepted([new IrNullReason(IrNullRule.NullAccepted, "procedures/list_orders.sql:5:1") { Detail = "a NULL reaches the RETURN at procedures/list_orders.sql:5:1 with no error" }])) }
                    : q)],
            }
            : o)],
    };

    /// <summary>
    /// <see cref="Refusing"/> with what 0.44 added: a result column without a name, in the place of a query's row, so that it holds
    /// every property the format has.
    /// </summary>
    public static IrDocument Unnamed { get; } = Refusing with
    {
        Types = Refusing.Types.ToDictionary(
            t => t.Key,
            t => t.Key == "FindOrdersRow" ? t.Value with { Fields = [.. t.Value.Fields, new IrField(null, Int, IrPresence.Always, [])] } : t.Value,
            StringComparer.Ordinal),
    };

    /// <summary>
    /// <see cref="Unnamed"/> with what 0.45 added: the refused parameter of <c>sales.get_order</c> given a NULL default, so that it
    /// holds every property the format has.
    /// </summary>
    public static IrDocument NullDefault { get; } = Unnamed with
    {
        Objects = [.. Unnamed.Objects.Select(o => o.Id == "sales.get_order"
            ? o with { Parameters = [o.Parameters[0] with { HasDefault = true, Passing = new IrPassedIn(new IrNullRefused(o.Parameters[0].RefusedBy, defaultRefused: true)) }, .. o.Parameters.Skip(1)] }
            : o)],
    };

    /// <summary>
    /// <see cref="NullDefault"/> with what 0.47 added: a side that says <c>optional</c>, the candidate's <c>channel</c>, a key its
    /// database may leave out whatever its value, so that it holds every property and value the format has. It is labelled 0.47,
    /// and every sample before it 0.46.
    /// </summary>
    public static IrDocument OptionalSide { get; } = NullDefault with
    {
        Types = NullDefault.Types.ToDictionary(
            t => t.Key,
            t => t.Key != "FindOrdersRow" ? t.Value : t.Value with
            {
                Fields = [.. t.Value.Fields.Select(f => f is { Name: "channel", Sides: IrCandidateOnly only } ? f with { Sides = new IrCandidateOnly(only.Candidate with { Presence = IrPresence.Optional }) } : f)],
            },
            StringComparer.Ordinal),
    };

    /// <summary>
    /// <see cref="OptionalSide"/> with what 0.48 added: an xml parameter typed by a schema collection and a parameter of a CLR type,
    /// each naming its definition, a table type's column of each, the collection's schemas, the CLR type's class, and its assembly
    /// with the one that assembly references, so that it holds every property and value the format has. It is labelled 0.48.
    /// </summary>
    public static IrDocument UserTypes { get; } = OptionalSide with
    {
        Objects = [.. OptionalSide.Objects.Select(o => o.Id != "sales.get_order" ? o : o with
        {
            Parameters =
            [
                .. o.Parameters,
                new IrParameter("@shape", new IrScalar(IrScalarKind.Xml, null, "xml(DOCUMENT sales.spec_schema)"), HasDefault: false, Passing: new IrPassedIn()) { XmlSchemaCollection = "sales.spec_schema" },
                new IrParameter("@spot", new IrUnknownType(IrUnknownReason.UnsupportedSqlType), HasDefault: true, Passing: new IrPassedIn()) { ClrType = "geo.point" },
            ],
        })],
        Unknowns = [.. OptionalSide.Unknowns, new IrUnknown("sales.get_order", "parameters.@spot", IrUnknownReason.UnsupportedSqlType, "The type geo.point is not modelled yet.", "procedures/get_order.sql:1:60")],
        TableTypes = OptionalSide.TableTypes.ToEquatableMap(t => t.Key, t => t.Value with
        {
            Columns =
            [
                .. t.Value.Columns,
                new IrTableColumn("spec", "xml(sales.spec_schema)", Nullable: true) { Type = new IrScalar(IrScalarKind.Xml, null, "xml(sales.spec_schema)"), XmlSchemaCollection = "sales.spec_schema" },
                new IrTableColumn("spot", "geo.point", Nullable: true) { ClrType = "geo.point" },
            ],
        }),
        XmlSchemaCollections = new Dictionary<string, IrXmlSchemaCollection>
        {
            ["sales.spec_schema"] = new("sales", "spec_schema", [new IrXmlSchema("urn:spec", Hash('1')), new IrXmlSchema("", Hash('2'))], "types/spec_schema.sql:1:1"),
        }.ToEquatableMap(t => t.Key, t => t.Value),
        ClrTypes = new Dictionary<string, IrClrType>
        {
            ["geo.point"] = new("geo", "point", "GeoClr", "Geo.Point", "types/point.sql:3:1"),
        }.ToEquatableMap(t => t.Key, t => t.Value),
        Assemblies = new Dictionary<string, IrAssembly>
        {
            ["GeoClr"] = new("1.0.0.0", Hash('3'), IrPermissionSet.Safe, ["GeoCore"], "types/point.sql:1:1"),
            ["GeoCore"] = new("2.1.0.0", Hash('4'), IrPermissionSet.ExternalAccess, [], "types/core.sql:1:1"),
        }.ToEquatableMap(t => t.Key, t => t.Value),
    };

    /// <summary>
    /// <see cref="UserTypes"/> with what 0.49 added: a parameter whose JSON is inferred from the body's reads, of a closed object
    /// type with a required key and a nullable optional one that a read not certain to run may require, an array of them whose null item such a
    /// read may fail on, and a parameter the body reads as JSON whose JSON isn't inferred, with
    /// the use that stops it, and a parameter's declared JSON that is a whole number with a step (decisions 0190 and 0194), so that it holds every property
    /// and value the format has, a declared compatibility level (decision 0200), the database's collation (decision 0254) and an assumption (decision 0245) among them. It is labelled 0.49.
    /// </summary>
    public static IrDocument Inferred { get; } = UserTypes with
    {
        Source = UserTypes.Source with { CompatibilityLevel = 120, Collation = "Latin1_General_100_CI_AS", Assumptions = ["scansFindEachKeyOnce"] },
        Objects = [.. UserTypes.Objects.Select(o => o.Id != "sales.get_order" ? o : o with
        {
            Parameters =
            [
                o.Parameters[0] with { Content = WholeNumber },
                .. o.Parameters.Skip(1),
                new IrParameter("@items", Text, HasDefault: false, Passing: new IrPassedIn())
                {
                    InferredContent = new IrUnion(
                    [
                        new IrRef("GetOrderItemsJson"),
                        new IrArray(new IrRef("GetOrderItemsJson"))
                        {
                            ItemsNullableBecause = [new IrNullReason(IrNullRule.Parameter, "procedures/get_order.sql:10:5") { Detail = "OPENJSON(@items) gives a row for a JSON null item." }],
                            ItemsMayBeNonNull = true,
                        },
                    ]),
                },
                new IrParameter("@notes", Text, HasDefault: true, Passing: new IrPassedIn())
                {
                    ContentNotInferred = new IrContentNotInferred(IrNotInferredBecause.OtherUse, "@notes is passed to sales.log_notes.", "procedures/get_order.sql:12:5"),
                },
                new IrParameter("@tags", Text, HasDefault: true, Passing: new IrPassedIn())
                {
                    ContentNotInferred = new IrContentNotInferred(IrNotInferredBecause.PathNotRead, "The path in JSON_VALUE(@tags, @path) is not a literal.", "procedures/get_order.sql:13:12"),
                },
            ],
        })],
        Types = new Dictionary<string, IrObjectType>(UserTypes.Types)
        {
            ["GetOrderItemsJson"] = new IrObjectType(
            [
                new IrField("sku", new IrScalar(IrScalarKind.String, null, "varchar(20)", new IrFacets(Length: new IrLength(20, IsFixed: false, IrLengthUnit.Utf16, IrByteEncoding.Unknown, new IrFactSource(IrFactSourceKind.Type, "varchar(20)")))), IrPresence.Always, [])
                {
                    Reads =
                    [
                        new IrKeyRead(IrKeyReadBy.WithColumn, new IrScalar(IrScalarKind.String, null, "varchar(20)", new IrFacets(Length: new IrLength(20, IsFixed: false, IrLengthUnit.Bytes, IrByteEncoding.Utf8, new IrFactSource(IrFactSourceKind.Type, "varchar(20)"))))) { Certain = true },
                        new IrKeyRead(IrKeyReadBy.JsonValue, new IrScalar(IrScalarKind.String, null, "nvarchar(4000)", new IrFacets(Length: new IrLength(4000, IsFixed: false, IrLengthUnit.Utf16, IrByteEncoding.Unknown, new IrFactSource(IrFactSourceKind.Engine, "JSON_VALUE"))))),
                        new IrKeyRead(IrKeyReadBy.Object, null),
                    ],
                },
                new IrField("qty", new IrUnion([new IrScalar(IrScalarKind.Number, IrFormat.Int16, "smallint"), new IrScalar(IrScalarKind.String, null, null)]), IrPresence.Optional,
                    [new IrNullReason(IrNullRule.Parameter, "procedures/get_order.sql:10:5") { Detail = "OPENJSON(@items) WITH (qty smallint '$.qty') reads JSON null as NULL." }])
                {
                    MayBeRequired = true,
                    Reads = [new IrKeyRead(IrKeyReadBy.WithColumn, new IrScalar(IrScalarKind.Number, IrFormat.Int16, "smallint")) { Collation = "Latin1_General_CI_AS" }],
                },
            ]),
        },
    };

    /// <summary>
    /// A number declared whole, at least 1 and a multiple of 5 (0.49), as a parameter's declared <c>integer</c> with a
    /// <c>multipleOf</c> is read.
    /// </summary>
    private static IrScalar WholeNumber => new(IrScalarKind.Number, null, null, new IrFacets(
        Min: new IrBound("1", true, new IrFactSource(IrFactSourceKind.Declared, "sales.get_order.@order_id")),
        Whole: new IrWhole(new IrFactSource(IrFactSourceKind.Declared, "sales.get_order.@order_id")),
        Step: new IrStep("5", new IrFactSource(IrFactSourceKind.Declared, "sales.get_order.@order_id"))));

    /// <summary>A SHA-256 as the IR writes one, made of one digit: a sample needs its form, not a real file's.</summary>
    private static string Hash(char digit) => new(digit, 64);
}
