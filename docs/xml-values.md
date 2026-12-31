# XML values

This page is a section of the [README of `Haruspex.SqlServer.Inference`](../src/Haruspex.SqlServer.Inference/README.md), whose file names and terms it uses.

A value of `xml`, typed by a schema collection or not, is a scalar of kind `xml`, with no facets: its type declares no length, and
text that becomes XML is parsed and written again, so what was known of the text isn't known of it
([decision 0133](decisions/0133-an-xml-value-is-a-kind-of-its-own-a-branded-string.md); `SqlTypes`). Everything a
client is handed is the text the server writes the instance as: the mssql driver hands over a rowset's `xml` column as a string,
`""` for an empty instance, which is not NULL, and `FOR JSON` and the JSON constructors write it as a JSON string of the same text
(`An_xml_column_is_null_only_where_it_is_and_an_empty_instance_is_not`,
`The_driver_hands_over_xml_as_its_text_and_sends_text_as_xml`). The driver can't receive an `xml` `OUTPUT` parameter, which fails
the call with error 257 however it is bound (`An_xml_output_parameter_fails_the_call_whatever_it_is_bound_as`); the IR still types
it, and the mssql emitter, with a warning (HAR5206), leaves the parameter out of the function where it has a default, and leaves out the function where it has none. Observed in `XmlObservationTests`, `XmlExpressionObservationTests` and `XmlSchemaObservationTests`; the
unit tests are `XmlTests`, `XmlExpressionTests` and `XmlSchemaTests`, and the fixture `tests/fixtures/loom`.

- **Conversions.** `CAST(… AS xml)` and `CONVERT(xml, …)`, with or without a style, are `xml`, NULL only when the operand is; text
  that isn't well formed is an error (9400), and so is an instance converted into text or a binary type too short for it (6354),
  under the callers' `ANSI_WARNINGS` and `ARITHABORT` off too, where an overflow would be NULL
  (`A_conversion_to_xml_is_null_only_for_null_and_try_forms_also_for_text_that_is_not_xml`,
  `A_conversion_to_or_from_xml_fails_rather_than_giving_null_even_under_the_callers_options`, `Conversions.FailsRatherThanNull`).
  `TRY_CAST` and `TRY_CONVERT` make either NULL (`failed-conversion`).
- **Beside text, and compared.** `CASE`, `IIF`, `COALESCE`, `ISNULL` and `UNION ALL` of `xml` and text are `xml`, the text parsed as XML,
  by type precedence (`Text_beside_xml_takes_xml_by_precedence`). `xml` can't be compared, so `MIN`, `MAX`, `NULLIF`, a percentile
  ordered by it and `STRING_AGG` of it are refused (8117, 305, 8116), and unknown
  (`Xml_can_t_be_compared_so_min_max_nullif_and_string_agg_of_it_are_refused`).
- **`x.value('path', 'type')`** is the type its literal second argument names, read as a declaration reads a type
  (`nvarchar` is `nvarchar(1)`, `decimal` `decimal(18,0)`, in any case, bracketed or in `sys`), with that type's facets: a longer
  value is cut to the type's length. It is nullable, `xml-value`: NULL where the path finds no node or `x` is NULL
  (`Xml_value_is_its_type_arguments_type_and_null_where_the_path_finds_no_node`), unless `x`'s schema collection proves the node
  is there (below). `json` and `vector(n)` are given as those types
  to a client that supports them and as `varchar(max)` to one that doesn't, and the server refuses `xml`, `text`, `ntext`,
  `image`, `sql_variant`, the CLR types and a type not built in, so each is unknown
  (`Xml_value_of_json_or_vector_is_typed_by_what_the_client_supports`, `Xml_value_refuses_a_type_it_cannot_give`).
- **`x.exist('path')`** is a `bit`, NULL exactly when `x` is: an empty instance, and a NULL `sql:variable` or `sql:column` in the
  path, give 0 (`Xml_exist_is_a_bit_null_exactly_when_the_xml_is`).
- **`x.query('path')`** is untyped `xml`, whatever collection `x` is typed by, NULL exactly when `x` is: where the path finds
  nothing it is an empty instance, not NULL (`Query_is_untyped_xml_null_exactly_when_its_instance_is`,
  [decision 0137](decisions/0137-xml-s-nodes-query-for-xml-and-openxml-are-typed-as-the-server-gives-them.md)).
- **`x.nodes('path') AS t(c)`** in `FROM` or `APPLY`, on a column (`o.lines.nodes(…)`, `lines.nodes(…)`), a variable or another
  node, is a source (`XmlNodesCall`, `Typer.XmlNodes`): a row for each node the path finds, none for a NULL instance or a path that
  finds nothing, so any number for each outer row, and an `OUTER APPLY` keeps the outer row with NULL
  (`Nodes_gives_a_row_for_each_node_and_none_for_null`). Its one column is the node, which is never NULL and which `value()`,
  `exist()`, `query()` and `nodes()` read as any `xml` value; the server refuses it anywhere else, alone in a select list, in `*`,
  a conversion, `GROUP BY` or `COUNT` (493, 525), so read there it is unknown
  (`A_nodes_column_is_never_null_and_is_read_only_by_xml_s_methods`). Two columns in its list (8159), a path that isn't a literal
  (8172) and a value that isn't `xml` (9506) are refused, and unknown (`Nodes_takes_one_column_a_literal_path_and_only_xml`).
- **Typed by a schema collection** ([decision 0139](decisions/0139-xml-is-typed-from-its-schema-collection-where-the-schema-proves-it.md);
  `Typer.XmlPathReach`, Semantics' `XmlPaths`). SQL Server validates a typed instance against its collection on every write, so a
  node the schemas require is there. Only a table's column, a variable or a parameter declared `xml(collection)`, and a node that
  `nodes()` gives over one, are read so, and only a path of named child elements, perhaps ending in an attribute, with or without
  `[1]`, after a prolog of `declare namespace` and `declare default element namespace`; a batch with `WITH XMLNAMESPACES` proves
  nothing. A path without `N` is converted to the database's code page first, so `'/r/Ω'` reads `O` under 1252, and one that code
  page isn't known to hold proves nothing (`Typer.OtherText`, "Paths into JSON";
  `An_xml_path_without_n_is_the_text_the_databases_code_page_makes_of_it`). A collection whose text has no `N` is converted too,
  by `CREATE` and by `ALTER … ADD`, and where its XML declaration names an encoding, the converted bytes are then read in that one.
  So a collection written so proves nothing, and the IR holds no definition of it, unless it names no encoding and the code page
  holds the text, or the text is ASCII and names an encoding known to keep ASCII, as `utf-8` does and `hz-gb-2312` doesn't
  (`XmlSchemaText.IsAsWritten`;
  `A_schema_collection_written_without_n_is_the_text_the_databases_code_page_makes_of_it`). Where every step of `value()`'s path is required and its last node is an attribute, or an element of a simple type or
  simple content that isn't nillable, it is NULL only where `x` is (`A_required_node_s_value_is_never_null_in_a_typed_instance`;
  `xsi:nil` gives NULL, `A_nil_element_s_value_is_null`; the server refuses `value()` of other content, 9314). A `DOCUMENT`
  instance's top-level element is required only when the collection declares one global element that isn't abstract, since any
  of them may be its root (`A_document_s_root_is_any_global_element_of_any_schema_in_the_collection`); a `CONTENT` instance's
  never is (`A_content_instance_may_be_empty_or_have_several_top_level_elements`); a node `nodes()` gives is there. An attribute
  with a default or fixed value is always there (`A_default_or_fixed_attribute_is_written_into_the_instance`). `nodes()` gives at
  least one row for each outer row where its path is required and the instance is never NULL, and at most one where no step may
  repeat (`Nodes_gives_as_many_rows_as_the_schema_allows`). Nothing is proved through an element that heads a substitution group
  or is abstract (`A_substitution_group_s_member_stands_where_its_head_is_declared`), an element of a complex type an instance may
  replace with `xsi:type` (`An_instance_may_name_a_derived_type_in_xsi_type`), or content with an element wildcard
  (`A_wildcard_may_take_an_element_of_a_declared_name_before_it`); an attribute wildcard doesn't stop a declared attribute
  (`A_declared_attribute_is_validated_beside_an_attribute_wildcard`). A nillable element's children are never required
  (`A_nil_element_has_no_children_but_keeps_its_attributes`). Whatever node a followed path reaches, its simple type's facets are
  given to `value()`'s result where the conversion keeps them (Semantics' `XmlValueFacts`, the IR's fact source `xml-schema`, IR
  0.35): the server converts the canonical text as `CAST` converts `nvarchar` and refuses XML's methods without `ANSI_WARNINGS`
  (1934), so a number's bounds hold to a whole-number type, widened to the target's places for a `decimal` that rounds, and a
  string's lengths, in UTF-16 code units, and its enumeration hold to `nvarchar(n)`
  (`Value_converts_the_canonical_text_as_cast_converts_nvarchar`, `Xml_s_methods_require_ansi_warnings`,
  `A_length_facet_counts_utf_16_code_units`). Observed in `XmlSchemaObservationTests`; the unit tests are `XmlSchemaTests`.
- **`FOR XML`.** A subquery is a value: `xml` with `TYPE` and `nvarchar(max)` without, in every mode and with any other option,
  NULL exactly when its query returns no rows (`empty-subquery`), a `ROOT` included, and never over a row, even one whose every
  column is NULL; so never NULL when its query always returns one row, as an aggregate without `GROUP BY` does
  (`A_for_xml_subquery_is_xml_with_type_and_nvarchar_max_without_and_null_only_over_no_rows`, `Typer.ForXmlValue`). A column of
  its query not modelled leaves it unknown, since the server may refuse it there. A derived table or CTE whose query is
  `FOR XML` is exactly one row, over no rows too, whose one column (the column list must name it, 8155) is that same value
  (`A_for_xml_derived_table_or_cte_is_one_row_of_what_the_query_builds`, `Typer.ForXmlRelation`); one whose query is
  `FOR JSON` is unknown. `STUFF((SELECT ',' + name … FOR XML PATH('')),
  1, 1, '')` is then `nvarchar(max)` by `STUFF`'s own rule, and nullable: without `TYPE` the text escapes `&`, `<` and `>`, which
  is its value's matter, not its type's (`The_stuff_idiom_escapes_what_xml_escapes_and_is_null_over_no_rows`). A result set a
  procedure or query file returns as `FOR XML` stays unknown, with a note, HAR2026: the mssql driver joins its rows into one
  string and never parses it (`For_xml_is_joined_into_one_row_and_never_parsed`), and `FOR JSON` builds the same data, which is
  typed (`XmlResultNotes`).
- **`OPENXML(handle, 'pattern' [, flags]) WITH (…)`** gives its `WITH` columns, each of its declared type, the text its path finds
  converted as `CAST` converts `nvarchar`: a string cut short silently, a `char` padded, a decimal rounded, text that doesn't
  convert an error, an overflow an error or NULL under the callers' options (`Typer.Converting`); and NULL where the path
  finds nothing (`xml-value`, at the call). `WITH` a table named with its schema gives that table's columns, read the same way,
  so NULL even where the table declares `NOT NULL`
  (`Openxml_with_columns_are_their_declared_types_converted_as_cast_converts_text`,
  `Openxml_with_a_table_s_name_is_null_where_its_path_finds_nothing_whatever_the_table_declares`, `Typer.OpenXmlRelation`). Only
  the types observed are read: strings, numbers, `bit`, dates and times, `uniqueidentifier`, binary and untyped `xml`; any other
  is unknown, and so is a table's computed or hidden column or one of its own collation. Without `WITH` it is the edge table
  (`Openxml_without_with_is_the_edge_table`), which isn't modelled, and neither is a table named without its schema. `sp_xml_preparedocument` and `sp_xml_removedocument` are in the catalogue of system
  procedures: each returns no result set and changes nothing a query reads but the document `OPENXML` reads
  (`Sp_xml_preparedocument_and_sp_xml_removedocument_return_no_result_set`).
- **Schema collections.** A typed `xml` is bound to its collection by the rules that find an alias type: by its schema, or
  without one in a module's schema and then `dbo`, and outside a module the one collection of that name
  (`An_unqualified_xml_schema_collection_is_found_as_an_alias_type_is`, `SchemaRules.ResolveXmlCollection`), and its `sql` is
  spelt with the collection it is bound to, `xml(DOCUMENT dbo.card_schema)`; one bound to none is spelt as written. Nothing is
  typed from a collection yet: a typed column is `xml` as an untyped one is, and `value()` of one is its type argument's. A fit
  refuses a typed `xml` parameter, since a collection may narrow under its name, and takes an untyped one.
- **The target** of a method is any expression (`@x.value(…)`, `CAST(… AS xml).exist(…)`) or a column of the query
  (`p.spec.value(…)`); `spec.value(…)` is the column's method when `spec` is a column in scope, and the server refuses it as
  ambiguous (327) when a function `spec.value` exists too
  (`A_method_of_a_column_named_as_a_schema_with_a_function_of_that_name_is_refused_as_ambiguous`, `Typer.XmlMethodCall`). Both
  arguments must be literals (`Xml_methods_take_only_literal_arguments`). A method's name is read through `XmlMethods`, exactly and in lower case,
  as the server matches it whatever the collation: `spec.Value(…)` is a call of the function `Value` in the schema `spec`, and the server refuses `p.spec.Value(…)`,
  `@x.Value(…)` (227) and `p.spec.Nodes(…) AS n(c)` (317), so those are unknown (`An_xml_method_s_name_is_matched_exactly_in_lower_case`).
