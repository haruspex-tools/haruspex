# A document's names are read as SQL Server reads them

**Date:** 29 Dec 2026

**Decision.** Where SQL Server checks a `FOR XML` at `CREATE`, haruspex reads the names the document is written with, and the types of its columns, as the
server does, and warns of the module it refuses (HAR2109). A name haruspex can't read for certain is left alone, and so is whatever comes after it in that document.

**Context.** `FOR XML` was checked for a column without a name, a name given twice, a binary column and an attribute in the wrong place
([decision 0234](0234-what-else-sql-server-refuses-at-create-refuses-its-module.md)). A document with a name that is no XML name was typed, though its module can't be created.

**What is refused,** in the places decision 0234 gives (observed: `RefusedXmlDocumentObservationTests`):

| Mode | Refused | Error |
|---|---|---|
| any | a `geography` or a `geometry` as a column | 6865 |
| any | a row's or a root's name that is no XML name, as in `RAW('a b')` | 6850 |
| any | a prefix that isn't declared in a row's or a root's name | 6846 |
| any | `xmlns` as a row's or a root's name | 6867 |
| any | an empty name for the root, `ROOT('')` | 6861 |
| `PATH` | a step that is no XML name, `[a b]` | 6850 |
| the same | a step with a prefix that isn't declared, `[p:a]` | 6846 |
| the same | a step that is empty, `[/a]`, `[a/]` or `[a//b]` | 6849 |
| the same | `xmlns` as a step | 6867 |
| the same | an `xml` as `text()`, `data()`, `comment()` or an instruction | 6853 |
| `EXPLICIT` | `ELEMENTS` | 6825 |
| the same | a statement with a `WITH XMLNAMESPACES` | 6868 |
| the same | a first column that is no `int`, or a second that is neither an `int` nor `NULL` | 6803, 6804 |
| the same | first two columns with other names than `1 AS Tag, NULL AS Parent` gives | 6820 |
| the same | a column whose name gives no element and tag, `[id]` | 6802 |
| the same | a name that ends in no directive the server has, `[r!1!id!other]` | 6824 |
| the same | another element for a tag than an earlier column gave it | 6812 |

**Which error comes first** (observed: `Which_fault_of_a_document_comes_first`). `RAW` takes its columns in turn, then the row's name, then the rows without an element, then the root's name and last a name given
twice; a column's type comes before its missing name. `AUTO` does the same without a row. `PATH` looks for a spatial column first, whatever else is wrong (observed: `A_document_holds_no_spatial_value`). It then takes the row's name, the root's, then its columns in turn, and each column's steps from the left, once it has looked for a slash at
either end. `EXPLICIT` takes `ELEMENTS`, `WITH XMLNAMESPACES`, a binary or a spatial column, the root's name, the number of columns, the types of the first two, their names and then the others in turn.

**A `NULL` tag in a query file.** A module's document is refused for a `NULL AS Tag` at `CREATE`. What a query file returns itself, without `TYPE`, is refused for it only as a row
comes, so a query without rows runs, and nothing is said (observed: `A_file_haruspex_warns_of_is_refused_before_it_runs_with_the_error_it_names`).

**A document that isn't read to its end.** The server may refuse the module for that one, and give its error before that of a document around it, beside it or after it. The later refusal is
still sure, so it is said, and the message says "error 6850, unless it finds another error first" (observed: `A_document_that_isn_t_read_may_be_refused_before_one_that_is`).

**Left out,** where nothing is said:

- a name with a character beyond Latin-1, or with a middle dot, since which of those XML allows isn't looked up;
- a name with more than one colon, or one before or after which there is no plain name;
- a prefix other than `xml` in a statement with a `WITH XMLNAMESPACES`, which may declare it, and `xsi` with `ELEMENTS XSINIL`, which does;
- a column's prefix, or `xmlns`, in `RAW` and `AUTO` (6846, 6867), and with a `WITH XMLNAMESPACES` a name given twice beside one;
- an unusual end to an `EXPLICIT` column's name (6817, 6827, 6843) and an instruction's own name in a `PATH` (6854, 6879);
- what `XMLDATA` and `XMLSCHEMA` refuse of their own (6847, 6855, 6860, 6863), and a binary column in `AUTO` (6830, 6831).

A document in an aggregate, `MAX((SELECT …))`, is refused for the subquery first (130), and the warning names the document's error.

**Not chosen:**

- **To declare the prefixes a `WITH XMLNAMESPACES` lists.** It would refuse a few more, and the names it is written with have rules of their own.
- **To say nothing of a document after one that isn't read.** The module is refused either way, and a warning that names an error the server may not give first is worth more than none.
