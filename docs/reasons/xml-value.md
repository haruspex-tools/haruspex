# The null rule `xml-value`

A null rule, `IrNullRule.XmlValue` in the IR's model. A value may be null because XML's value(), or an OPENXML column, is null where its path finds no node, or the XML is null.

## What it means

It is read from XML by `.value()` (0.34), or as a column of `OPENXML … WITH`, either of which is NULL where its path finds no
node, or the XML is NULL. A `.value()` has it unless the instance's XML schema collection proves its path always finds a node
([decision 0139](../decisions/0139-xml-is-typed-from-its-schema-collection-where-the-schema-proves-it.md)), so untyped XML's
always does, over a column never NULL too. So does one whose path has no `N` and a character the database's code page isn't
known to hold, which SQL Server may read as another name, or whose collection was created or added to with such text; and so does every `OPENXML` column, even one that a table named in `WITH` declares
`NOT NULL`.

## What to do

Where the collection requires the node, and the path or the collection's text has a character outside ASCII, write that text as
`N'…'`.

## What it rests on

Observed against SQL Server in `Xml_value_is_its_type_arguments_type_and_null_where_the_path_finds_no_node` (`XmlObservationTests`),
and for `OPENXML` in `Openxml_with_columns_are_their_declared_types_converted_as_cast_converts_text` and
`Openxml_with_a_table_s_name_is_null_where_its_path_finds_nothing_whatever_the_table_declares`
(`XmlExpressionObservationTests`).

See [why a type is what it is](README.md) for how `haruspex explain` and the generated comments use this code.
