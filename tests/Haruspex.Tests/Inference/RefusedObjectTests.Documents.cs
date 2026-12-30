namespace Haruspex.Tests.Inference;

// A document SQL Server refuses for the columns FOR XML writes it from, and FOR XML or FOR JSON on a query whose rows are taken: DocumentRefusals and
// DocumentForRows (observed: RefusedXmlDocumentObservationTests).
public partial class RefusedObjectTests
{
    /// <summary>A document refused for its columns, and one for where it stands.</summary>
    private static readonly string[] OneOfEach = ["SELECT (SELECT w.id, w.id FROM dbo.w AS w FOR XML RAW) AS z", "SELECT w.id INTO #t FROM dbo.w AS w FOR XML RAW"];

    [Theory]
    [InlineData("SELECT (SELECT w.id, w.id FROM dbo.w AS w FOR XML RAW) AS z", "the FOR XML of its query at defined.sql:1:36 names id twice, which SQL Server refuses (error 6810), so the procedure cannot be created; give one of the two another name with AS, or add ELEMENTS.")]
    [InlineData("SELECT d.a FROM (SELECT w.id, w.id FROM dbo.w AS w FOR XML AUTO) AS d (a)", "the FOR XML of its derived table d names id twice, which SQL Server refuses (error 6810), so the procedure cannot be created; give one of the two another name with AS, or add ELEMENTS.")]
    [InlineData("SELECT d.a FROM (SELECT w.id + 1 FROM dbo.w AS w FOR XML RAW) AS d (a)", "the FOR XML of its derived table d has no name for column 1, which SQL Server refuses (error 6809), so the procedure cannot be created; name it with AS, or add ELEMENTS.")]
    // A nested document is a column with a name, so the third is the one without.
    [InlineData("SELECT (SELECT w.id, (SELECT 1 AS a FOR XML PATH, TYPE) AS x, w.id + 1 FROM dbo.w AS w FOR XML RAW) AS z", "the FOR XML of its query at defined.sql:1:36 has no name for column 3, which SQL Server refuses (error 6809), so the procedure cannot be created; name it with AS, or add ELEMENTS.")]
    [InlineData("SELECT d.a FROM (SELECT w.id, w.b FROM dbo.w AS w FOR XML RAW) AS d (a)", "the FOR XML of its derived table d is RAW, and its column b is binary, which SQL Server refuses (error 6829), so the procedure cannot be created; add BINARY BASE64.")]
    [InlineData("SELECT d.a FROM (SELECT w.id, 0x01 FROM dbo.w AS w FOR XML RAW, ELEMENTS) AS d (a)", "the FOR XML of its derived table d is RAW, and its column 2 is binary, which SQL Server refuses (error 6829), so the procedure cannot be created; add BINARY BASE64.")]
    [InlineData("SELECT d.a FROM (SELECT w.b FROM dbo.w AS w FOR XML EXPLICIT) AS d (a)", "the FOR XML of its derived table d is EXPLICIT, and its column b is binary, which SQL Server refuses (error 6829), so the procedure cannot be created; add BINARY BASE64.")]
    [InlineData("SELECT d.a FROM (SELECT w.id FROM dbo.w AS w FOR XML EXPLICIT) AS d (a)", "the FOR XML of its derived table d is EXPLICIT over 1 column, which SQL Server refuses (error 6801), so the procedure cannot be created; select a Tag, a Parent and a column named as in [item!1!id], or write it as PATH.")]
    [InlineData("SELECT d.a FROM (SELECT w.id, w.f FROM dbo.w AS w FOR XML EXPLICIT) AS d (a)", "the FOR XML of its derived table d is EXPLICIT over 2 columns, which SQL Server refuses (error 6801), so the procedure cannot be created; select a Tag, a Parent and a column named as in [item!1!id], or write it as PATH.")]
    [InlineData("SELECT d.a FROM (SELECT w.id FROM dbo.w AS w FOR XML RAW('')) AS d (a)", "the FOR XML of its derived table d has RAW('') without ELEMENTS, which gives its rows no element, which SQL Server refuses (error 6864), so the procedure cannot be created; add ELEMENTS, or name the rows' element.")]
    [InlineData("SELECT d.a FROM (SELECT w.id, w.id + 1 FROM dbo.w AS w FOR XML RAW('')) AS d (a)", "the FOR XML of its derived table d has no name for column 2, which SQL Server refuses (error 6809), so the procedure cannot be created; name it with AS, or add ELEMENTS.")]
    [InlineData("SELECT d.a FROM (SELECT w.id AS [@id] FROM dbo.w AS w FOR XML PATH('')) AS d (a)", "the FOR XML of its derived table d has the attribute @id, and PATH('') gives its rows no element, which SQL Server refuses (error 6864), so the procedure cannot be created; name the rows' element, or write the column as an element, without the @.")]
    [InlineData("SELECT d.a FROM (SELECT w.x AS [@x] FROM dbo.w AS w FOR XML PATH) AS d (a)", "the FOR XML of its derived table d has the attribute @x, which is of type xml, which SQL Server refuses (error 6851), so the procedure cannot be created; write it as an element, without the @, or convert it to a string.")]
    [InlineData("SELECT d.a FROM (SELECT w.f AS [a/f], w.id AS [a/@id] FROM dbo.w AS w FOR XML PATH) AS d (a)", "the FOR XML of its derived table d has the attribute a/@id after content of the same element, which SQL Server refuses (error 6852), so the procedure cannot be created; select an element's attributes before what it holds.")]
    [InlineData("SELECT d.a FROM (SELECT w.id AS [@id], w.f AS [@id] FROM dbo.w AS w FOR XML PATH) AS d (a)", "the FOR XML of its derived table d names the attribute @id twice, which SQL Server refuses (error 6810), so the procedure cannot be created; give one of the two another name with AS.")]
    [InlineData("SELECT d.a FROM (SELECT w.id FROM dbo.w AS w FOR XML RAW('a b')) AS d (a)", "the FOR XML of its derived table d names its row's element a b, which is no XML name, which SQL Server refuses (error 6850), so the procedure cannot be created; start it with a letter or an underscore, and use only letters, digits, and the characters _ - . after it.")]
    [InlineData("SELECT d.a FROM (SELECT w.id FROM dbo.w AS w FOR XML AUTO, ELEMENTS, ROOT('1a')) AS d (a)", "the FOR XML of its derived table d names its root's element 1a, which is no XML name, which SQL Server refuses (error 6850), so the procedure cannot be created; start it with a letter or an underscore, and use only letters, digits, and the characters _ - . after it.")]
    [InlineData("SELECT d.a FROM (SELECT w.id FROM dbo.w AS w FOR XML PATH('e:r')) AS d (a)", "the FOR XML of its derived table d names its row's element e:r, whose prefix nothing declares, which SQL Server refuses (error 6846), so the procedure cannot be created; declare the prefix in a WITH XMLNAMESPACES before the statement, or leave it out.")]
    [InlineData("SELECT d.a FROM (SELECT w.id FROM dbo.w AS w FOR XML PATH, ROOT('xmlns')) AS d (a)", "the FOR XML of its derived table d names its root's element xmlns, and xmlns is reserved, which SQL Server refuses (error 6867), so the procedure cannot be created; give the element another name.")]
    [InlineData("SELECT d.a FROM (SELECT w.id FROM dbo.w AS w FOR XML PATH, ROOT('')) AS d (a)", "the FOR XML of its derived table d has ROOT(''), which names no element, which SQL Server refuses (error 6861), so the procedure cannot be created; name the root's element, or leave ROOT out.")]
    [InlineData("SELECT d.a FROM (SELECT w.f AS [a//b], w.f AS n, w.id AS [@id] FROM dbo.w AS w FOR XML PATH) AS d (a)", "the FOR XML of its derived table d names its column a//b, a path with a step missing, which SQL Server refuses (error 6849), so the procedure cannot be created; name it as in [a/b], with a name on each side of a slash.")]
    [InlineData("SELECT d.a FROM (SELECT w.f AS [a b] FROM dbo.w AS w FOR XML PATH) AS d (a)", "the FOR XML of its derived table d names its column a b, which is no path of XML names, which SQL Server refuses (error 6850), so the procedure cannot be created; name each step with letters, digits, and the characters _ - . as in [a/b], or [a/@b] for an attribute.")]
    [InlineData("SELECT d.a FROM (SELECT w.f AS [a:b], w.id AS [@id] FROM dbo.w AS w FOR XML PATH) AS d (a)", "the FOR XML of its derived table d names its column a:b, with a prefix that nothing declares, which SQL Server refuses (error 6846), so the procedure cannot be created; declare the prefix in a WITH XMLNAMESPACES before the statement, or leave it out.")]
    [InlineData("SELECT d.a FROM (SELECT w.f AS [a/xmlns] FROM dbo.w AS w FOR XML PATH) AS d (a)", "the FOR XML of its derived table d names its column a/xmlns, and xmlns is reserved, which SQL Server refuses (error 6867), so the procedure cannot be created; give the column another name.")]
    [InlineData("SELECT d.a FROM (SELECT w.f AS Tag, NULL AS Parent, w.id AS [w!1!id] FROM dbo.w AS w FOR XML EXPLICIT) AS d (a)", "the FOR XML of its derived table d is EXPLICIT, and its first column, the Tag, is of type float, which SQL Server refuses (error 6803), so the procedure cannot be created; select the tag's number as an int, 1 AS Tag.")]
    [InlineData("SELECT d.a FROM (SELECT NULL AS Tag, NULL AS Parent, w.id AS [w!1!id] FROM dbo.w AS w FOR XML EXPLICIT) AS d (a)", "the FOR XML of its derived table d is EXPLICIT, and its first column, the Tag, is NULL, which SQL Server refuses (error 6803), so the procedure cannot be created; select the tag's number as an int, 1 AS Tag.")]
    [InlineData("SELECT d.a FROM (SELECT 1 AS b, w.f AS Parent, w.id AS [w!1!id] FROM dbo.w AS w FOR XML EXPLICIT) AS d (a)", "the FOR XML of its derived table d is EXPLICIT, and its second column, the Parent, is of type float, which SQL Server refuses (error 6804), so the procedure cannot be created; select the parent's tag as an int, or NULL AS Parent.")]
    [InlineData("SELECT d.a FROM (SELECT 1 AS Tag, NULL, w.id AS [w!1!id] FROM dbo.w AS w FOR XML EXPLICIT) AS d (a)", "the FOR XML of its derived table d is EXPLICIT, and its first two columns aren't named Tag and Parent, which SQL Server refuses (error 6820), so the procedure cannot be created; name the first Tag and the second Parent.")]
    [InlineData("SELECT d.a FROM (SELECT 1 AS Tag, NULL AS Parent, w.id FROM dbo.w AS w FOR XML EXPLICIT) AS d (a)", "the FOR XML of its derived table d is EXPLICIT, and its column id doesn't name an element and its tag, which SQL Server refuses (error 6802), so the procedure cannot be created; name it as in [item!1!id].")]
    [InlineData("SELECT d.a FROM (SELECT 1 AS Tag, NULL AS Parent, w.id + 1 FROM dbo.w AS w FOR XML EXPLICIT) AS d (a)", "the FOR XML of its derived table d is EXPLICIT, and its column 3 doesn't name an element and its tag, which SQL Server refuses (error 6802), so the procedure cannot be created; name it as in [item!1!id].")]
    [InlineData("SELECT d.a FROM (SELECT 1 AS Tag, NULL AS Parent, w.id AS [w!1!id!no] FROM dbo.w AS w FOR XML EXPLICIT) AS d (a)", "the FOR XML of its derived table d is EXPLICIT, and its column w!1!id!no ends in no directive, which SQL Server refuses (error 6824), so the procedure cannot be created; end it with one, such as element or cdata, as in [item!1!id!element].")]
    [InlineData("SELECT d.a FROM (SELECT 1 AS Tag, NULL AS Parent, w.id AS [w!1!id], w.f AS [v!1!f] FROM dbo.w AS w FOR XML EXPLICIT) AS d (a)", "the FOR XML of its derived table d is EXPLICIT, and its column v!1!f names another element than a column before it does for the same tag, which SQL Server refuses (error 6812), so the procedure cannot be created; name one element for each tag, or give this one a tag of its own.")]
    [InlineData("SELECT d.a FROM (SELECT w.id, w.id, CAST('/' AS hierarchyid) AS h FROM dbo.w AS w FOR XML RAW) AS d (a)", "the FOR XML of its derived table d names id twice, which SQL Server refuses (error 6810), so the procedure cannot be created; give one of the two another name with AS, or add ELEMENTS.")]
    [InlineData("SELECT d.a FROM (SELECT w.id, CAST('POINT(1 2)' AS geography) AS place FROM dbo.w AS w FOR XML RAW) AS d (a)", "the FOR XML of its derived table d is RAW, and its column place is of type geography, which SQL Server refuses (error 6865), so the procedure cannot be created; select it as text, with its method STAsText().")]
    [InlineData("SELECT d.a FROM (SELECT w.id, CAST('POINT(1 2)' AS geometry) FROM dbo.w AS w FOR XML PATH('a b')) AS d (a)", "the FOR XML of its derived table d is PATH, and its column 2 is of type geometry, which SQL Server refuses (error 6865), so the procedure cannot be created; select it as text, with its method STAsText().")]
    [InlineData("SELECT d.a FROM (SELECT w.x AS [a/data()] FROM dbo.w AS w FOR XML PATH) AS d (a)", "the FOR XML of its derived table d names its column a/data(), which is of type xml, which SQL Server refuses (error 6853), so the procedure cannot be created; write it as an element or as [*], or convert it to a string.")]
    [InlineData("WITH XMLNAMESPACES ('urn:e' AS e) SELECT d.a FROM (SELECT w.id FROM dbo.w AS w FOR XML EXPLICIT, ELEMENTS) AS d (a)", "the FOR XML of its derived table d is EXPLICIT with ELEMENTS, which SQL Server refuses (error 6825), so the procedure cannot be created; leave ELEMENTS out, and end a column's name in !element to write it as one.")]
    [InlineData("SELECT (SELECT w.f AS [日] FROM dbo.w AS w FOR XML PATH) AS c; SELECT d.a FROM (SELECT w.id FROM dbo.w AS w FOR XML PATH('')) AS e (b) CROSS JOIN (SELECT w.id FROM dbo.w AS w FOR XML PATH, ROOT('')) AS d (a)", "the FOR XML of its derived table d has ROOT(''), which names no element, which SQL Server refuses (error 6861, unless it finds another error first), so the procedure cannot be created; name the root's element, or leave ROOT out.")]
    [InlineData("WITH XMLNAMESPACES ('urn:e' AS e) SELECT d.a FROM (SELECT w.id FROM dbo.w AS w FOR XML EXPLICIT) AS d (a)", "the FOR XML of its derived table d is EXPLICIT in a statement with WITH XMLNAMESPACES, which SQL Server refuses (error 6868), so the procedure cannot be created; write it as PATH, or select the namespaces as columns of the document.")]
    [InlineData("SELECT w.id, w.id FROM dbo.w AS w FOR XML RAW, TYPE", "the FOR XML of its query at defined.sql:1:28 names id twice, which SQL Server refuses (error 6810), so the procedure cannot be created; give one of the two another name with AS, or add ELEMENTS.")]
    [InlineData("SELECT w.id, w.id AS id FROM dbo.w AS w UNION SELECT 1, 2 FOR XML RAW, TYPE", "the FOR XML of its query at defined.sql:1:28 names id twice, which SQL Server refuses (error 6810), so the procedure cannot be created; give one of the two another name with AS, or add ELEMENTS.")]
    [InlineData("DECLARE k CURSOR FOR SELECT w.id FROM dbo.w AS w FOR JSON PATH; SELECT 5 AS z", "it has FOR JSON on a cursor's query, which SQL Server refuses (error 13602), so the procedure cannot be created; remove it, or select the document as a value instead, SELECT (SELECT … FOR JSON …) AS document.")]
    [InlineData("SELECT w.id INTO #t FROM dbo.w AS w FOR XML RAW; SELECT 5 AS z", "it has FOR XML on a SELECT INTO, which SQL Server refuses (error 6819), so the procedure cannot be created; remove it, or select the document as a value instead, SELECT (SELECT … FOR XML …) AS document.")]
    // Found as the text is read, so over a table that isn't there, and before what a query of the set operation gives.
    [InlineData("SELECT n.id INTO #t FROM dbo.nowhere AS n UNION SELECT 1, 2 FOR JSON PATH; SELECT 5 AS z", "it has FOR JSON on a SELECT INTO, which SQL Server refuses (error 13602), so the procedure cannot be created; remove it, or select the document as a value instead, SELECT (SELECT … FOR JSON …) AS document.")]
    public void A_document_the_server_refuses_refuses_its_module(string body, string message)
    {
        var (outcome, reader) = InKind("procedure", "", body, "Latin1_General_100_CI_AS", 170, Typed);

        Assert.Equal($"{reader}: {message}", Assert.Single(Refusals(outcome)).Message);
        Assert.Null(outcome.Expected().Objects[0].Results);
    }

    [Theory]
    [InlineData("SELECT w.id, w.f AS ID, w.f AS [id ] FROM dbo.w AS w FOR XML RAW")]
    [InlineData("SELECT w.id, w.id, w.id + 1 FROM dbo.w AS w FOR XML RAW, ELEMENTS")]
    [InlineData("SELECT w.id, w.id FROM dbo.w AS w FOR XML AUTO, ELEMENTS XSINIL")]
    [InlineData("SELECT w.x, w.x, w.x.query('/a') FROM dbo.w AS w FOR XML RAW")]
    [InlineData("SELECT w.x AS id, w.id FROM dbo.w AS w FOR XML RAW")]
    [InlineData("SELECT w.id, (SELECT 1 AS a FOR XML PATH, TYPE) FROM dbo.w AS w FOR XML RAW")]
    [InlineData("SELECT w.b FROM dbo.w AS w FOR XML RAW, BINARY BASE64")]
    [InlineData("SELECT w.id, w.b FROM dbo.w AS w FOR XML AUTO")]
    [InlineData("SELECT w.b FROM dbo.w AS w FOR XML PATH")]
    [InlineData("SELECT w.id FROM dbo.w AS w FOR XML RAW(''), ELEMENTS")]
    [InlineData("SELECT w.id, v.id FROM dbo.w AS w JOIN dbo.w AS v ON v.id = w.id FOR XML AUTO")]
    [InlineData("SELECT 1 AS Tag, NULL AS Parent, w.id AS [w!1!id] FROM dbo.w AS w FOR XML EXPLICIT")]
    [InlineData("SELECT w.id AS [a/@id], w.f AS b, w.id AS [a/@id] FROM dbo.w AS w FOR XML PATH")]
    [InlineData("SELECT w.id AS [@id], w.id AS [@ID], w.f AS [a/f], w.id AS [b/@id] FROM dbo.w AS w FOR XML PATH")]
    [InlineData("SELECT w.id AS [a/@id], w.f AS [a/f] FROM dbo.w AS w FOR XML PATH('')")]
    [InlineData("SELECT 1 AS tag, 1 AS PARENT, w.id AS [1w!02!a b!ELEMENT], w.id AS [w!1] FROM dbo.w AS w FOR XML EXPLICIT")]
    [InlineData("SELECT w.f AS [é.a-b/xml:c], w.f AS [XMLNS/@xml:lang], w.f AS [a/processing-instruction(p)] FROM dbo.w AS w FOR XML PATH('xml:r'), ROOT('_')")]
    // It isn't known what the server makes of a name: one with a letter beyond Latin-1, a SQLCMD variable, xsi with XSINIL, an instruction's, or one with more than a prefix wrong.
    [InlineData("SELECT w.f AS [日], w.f AS [1a] FROM dbo.w AS w FOR XML PATH")]
    [InlineData("SELECT w.f AS [a·], w.f AS [1a] FROM dbo.w AS w FOR XML PATH")]
    [InlineData("SELECT w.id, w.id FROM dbo.w AS w FOR XML RAW('日')")]
    [InlineData("SELECT w.id, w.id FROM dbo.w AS w FOR XML RAW('$(row)')")]
    [InlineData("SELECT w.id, w.id FROM dbo.w AS w FOR XML RAW, ROOT('$(root)')")]
    [InlineData("SELECT w.f AS [@xsi:nil], w.f AS [1a] FROM dbo.w AS w FOR XML PATH, ELEMENTS XSINIL")]
    [InlineData("SELECT w.f AS [processing-instruction(xml)], w.f AS [1a] FROM dbo.w AS w FOR XML PATH")]
    [InlineData("SELECT w.f AS [a::b], w.f AS [1a] FROM dbo.w AS w FOR XML PATH")]
    [InlineData("SELECT w.f AS [@e:a/b], w.f AS [1a] FROM dbo.w AS w FOR XML PATH")]
    [InlineData("SELECT 1 AS Tag, NULL AS Parent, w.id AS [é!1!a], w.id AS b FROM dbo.w AS w FOR XML EXPLICIT")]
    [InlineData("SELECT 1 AS Tag, NULL AS Parent, w.id AS [w!4294967296!a], w.id AS b FROM dbo.w AS w FOR XML EXPLICIT")]
    [InlineData("SELECT 1 AS Tag, NULL AS Parent, w.id AS [w!1!a!cdata!element], w.id AS b FROM dbo.w AS w FOR XML EXPLICIT")]
    // cdata is refused for some types (6843), and XMLDATA beside a row's or a root's name (6860).
    [InlineData("SELECT 1 AS Tag, NULL AS Parent, w.x AS [w!1!!cdata], w.id AS b FROM dbo.w AS w FOR XML EXPLICIT")]
    [InlineData("SELECT w.id, w.id FROM dbo.w AS w FOR XML RAW, XMLDATA, ROOT('1a')")]
    // So is an inline schema with a sql_variant, with RAW('') and in PATH (6847, 6863, 6855).
    [InlineData("SELECT CAST(w.f AS sql_variant) AS id, w.id FROM dbo.w AS w FOR XML RAW, XMLSCHEMA")]
    [InlineData("SELECT w.id, w.id FROM dbo.w AS w FOR XML RAW(''), XMLSCHEMA")]
    [InlineData("SELECT w.f AS f, w.id AS [@id] FROM dbo.w AS w FOR XML PATH, XMLSCHEMA")]
    // A type or a name that isn't known may be one the server takes, or refuses for itself.
    [InlineData("SELECT w.id, w.id, dbo.other(w.id) AS o FROM dbo.w AS w FOR XML RAW")]
    [InlineData("SELECT *, w.id FROM dbo.nowhere AS w FOR XML RAW")]
    [InlineData("SELECT w.id, w.id, hierarchyid::GetRoot() AS h FROM dbo.w AS w FOR XML RAW")]
    [InlineData("SELECT w.id AS [$(name)], w.id AS [$(name)] FROM dbo.w AS w FOR XML RAW")]
    public void A_document_the_server_takes_or_refuses_for_something_else_refuses_nothing(string document)
    {
        var (outcome, _) = InKind("procedure", "", $"SELECT ({document}) AS z", "Latin1_General_100_CI_AS", 170, Typed);

        Assert.Empty(Refusals(outcome));
    }

    [Theory]
    [InlineData("WITH XMLNAMESPACES ('urn:e' AS e) SELECT (SELECT w.f AS [e:a] FROM dbo.w AS w FOR XML PATH) AS z", 0)]
    [InlineData("WITH XMLNAMESPACES ('urn:e' AS e) SELECT 1 AS a; SELECT (SELECT w.f AS [e:a] FROM dbo.w AS w FOR XML PATH) AS z", 1)]
    [InlineData("SELECT (SELECT w.f AS [e:a] FROM dbo.w AS w FOR XML PATH) AS z; WITH XMLNAMESPACES ('urn:e' AS e) SELECT 1 AS a", 1)]
    [InlineData("WITH XMLNAMESPACES ('urn:e' AS e) SELECT (SELECT w.f AS [1a] FROM dbo.w AS w FOR XML PATH) AS z", 1)]
    [InlineData("WITH XMLNAMESPACES ('urn:e' AS e) UPDATE w SET w.id = LEN((SELECT v.f AS [e:a] FROM dbo.w AS v FOR XML PATH)) FROM dbo.w AS w", 0)]
    public void A_prefix_may_be_declared_for_the_documents_of_one_statement(string body, int refused) =>
        Assert.Equal(refused, Refusals(InKind("procedure", "", body, "Latin1_General_100_CI_AS", 170, Typed).Outcome).Count);

    [Theory]
    // It is checked when the statement runs, without TYPE.
    [InlineData("SELECT w.id, w.id FROM dbo.w AS w FOR XML RAW")]
    // It waits for its table, and fails when it runs.
    [InlineData("SELECT n.id, n.id FROM dbo.nowhere AS n FOR XML RAW, TYPE")]
    [InlineData("DECLARE k CURSOR FOR SELECT (SELECT w.id FROM dbo.w AS w FOR JSON PATH) AS j; SELECT 5 AS z")]
    [InlineData("SELECT (SELECT w.id FROM dbo.w AS w FOR JSON PATH) AS j INTO #t; SELECT 5 AS z")]
    public void A_document_not_checked_at_create_refuses_nothing(string body) =>
        Assert.Empty(Refusals(InKind("procedure", "", body, "Latin1_General_100_CI_AS", 170, Typed).Outcome));

    [Theory]
    [InlineData(90, 0)]
    [InlineData(100, 2)]
    [InlineData(null, 2)]
    [InlineData(180, 0)]
    public void A_document_is_refused_at_every_level_it_was_observed_at(int? level, int refused) =>
        Assert.Equal(refused, OneOfEach.Sum(b => Refusals(InKind("procedure", "", b, "Latin1_General_100_CI_AS", level, Typed).Outcome).Count));

    [Theory]
    [InlineData("DECLARE @v int; SELECT @v = w.id FROM dbo.w AS w FOR JSON PATH; SELECT 5 AS z", 0)]
    [InlineData("DECLARE @v int; SELECT @v = w.id FROM dbo.w AS w FOR XML RAW; SELECT 5 AS z", 0)]
    [InlineData("DECLARE @v nvarchar(max); SELECT @v = (SELECT w.id FROM dbo.w AS w FOR JSON PATH); SELECT 5 AS z", 1)]
    [InlineData("DECLARE @v int; SELECT @v = w.id FROM dbo.w AS w; SELECT 5 AS z", 1)]
    public void Nothing_comes_after_a_select_that_sets_a_variable_and_ends_in_a_for_clause(string body, int sets)
    {
        var (outcome, _) = InKind("procedure", "", body, "Latin1_General_100_CI_AS", 170, Typed);

        Assert.Empty(Refusals(outcome));
        Assert.Equal(sets, outcome.Expected().Objects[0].Results?.Count);
    }
}
