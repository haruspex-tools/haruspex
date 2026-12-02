# JSON a CLR function returns may be declared

**Date:** 29 Nov 2026. IR 0.40 was agreed with the coordinator on 29 Nov 2026, and is provisional until the maintainer settles it
at the merge.

**Decision.** JSON text a CLR function returns may be declared to be of a schema: a scalar function's value, in the config file
(`functions["rest.get_plan"].jsonSchema`, named so by
[decision 0163](0163-what-no-release-has-carried-changes-without-compatibility.md)) or in the SQL (the extended property
`haruspex.jsonSchema` on the function); and a table function's column, by `columns["io.read_lines.payload"]` or by the property
on the column. The schema is read as a column's JSON is
([decision 0093](0093-a-column-s-json-is-part-of-its-type-completed-by-the-config.md)), and its top can't allow `null`
(HAR3115). The declaration is a claim about the function's .NET code, which the project doesn't hold, and is recorded as
declared, never as proven.

- **It gives the content only.** A declared value is the function's declared `nvarchar`, its facts kept, holding JSON of the
  schema's type, as a declared column is: `json_query` nests it live, inside `FOR JSON PATH` and `AUTO` alike, and
  `JSON_VALUE`, `JSON_QUERY` and `OPENJSON`, with or without `WITH`, walk the schema
  ([decision 0097](0097-a-path-into-json-of-known-shape-is-walked-step-by-step.md)). NULL stays wherever the server can give it:
  a scalar call keeps `function-result` (and `null-input` under `RETURNS NULL ON NULL INPUT`), a table function's column
  `nullable-column`, and a value the server may compute again keeps `computed-again`
  ([decision 0150](0150-a-value-the-server-may-compute-again-is-proved-by-no-filter.md)).
- **What can be declared.** A CLR scalar function of the project returning `nvarchar`, of a length or `max`, directly or
  through an alias type; a CLR table function's `nvarchar` column. A `functions` entry or an annotation for anything else is
  HAR4118: a function the project doesn't define, a table function (whose column is declared instead), a CLR function of
  another type, and, in the config file, a T-SQL function. An annotation on a T-SQL scalar function stays HAR4116, a warning,
  saying its JSON is inferred from its body. A T-SQL table function's column stays HAR4113: it holds what its query returns, so
  the table column it reads is the one to declare.
- **Agreement.** Where the config file and the SQL both declare one, they must name the same file and pointer; otherwise the run
  stops (HAR4114) and neither is taken.
- **IR 0.40.** The document's `functions` lists each declaration an object's claim rests on, `{ function, column?, schema,
  pointer?, files }`, with the SHA-256 of every schema file it read, so `check` reports a changed schema file, a changed, added or
  removed annotation, or a changed config entry. Each object whose body calls a declared function or reads a declared column, or
  reaches a body that does, lists a `function-json` claim naming it in `via` (`rest.get_plan`, `io.read_lines.payload`). A
  document is labelled 0.40 exactly when it holds a declaration or a claim, and the reader refuses a label that disagrees either
  way. The emitters take a declared value as they take a declared column's JSON text, so the generated validator checks it.

Observed on SQL Server 2025 RTM-CU10, 29 Nov 2026 (`ClrJsonObservationTests`): ten texts (two objects, an array, `1`, `"x"`,
`null`, `abc`, an object cut short, empty text and NULL) through a T-SQL variable, a CLR scalar function and a CLR table
function's column, each declared `nvarchar(4000)` and `nvarchar(max)`, in ten shapes (`json_query` under `FOR JSON PATH` and
`AUTO`, the plain value under `PATH`, `OPENJSON` with and without `WITH`, `JSON_VALUE` and `JSON_QUERY` lax and strict, and
`json_query` of the whole text). The three sources agreed in every cell, rows and error number, both widths alike:

| The text | `json_query` under `FOR JSON` | plain under `FOR JSON` | `OPENJSON` | a path, lax | a path, strict |
|---|---|---|---|---|---|
| an object or an array | nested live | an escaped string | its rows | the value, or NULL where it is missing | the value, or 13608 |
| a JSON scalar, `null` included, text that isn't JSON, empty text | 13609 | the string | 13609 | 13609 | 13609 |
| an object cut short | 13609 | the string | 13609 | `JSON_VALUE` reads up to the path it finds; `JSON_QUERY` 13609 | the same |
| NULL | the key left out | left out | no rows | NULL | NULL |

The one difference between the sources was `FOR JSON AUTO` over a CLR table function: it takes one for no table. Its columns
go where they stand, in the deepest object opened before them, before or after a table in the `FROM`, applied or joined, and
alone in the `FROM` the query is refused (13600). Until this decision haruspex took one for a table and nested its columns under
its alias, which the server never writes; it now places them as `OPENJSON`'s, and a T-SQL inline or multi-statement function is
still a table (`For_json_auto_takes_a_clr_table_function_for_no_table_and_a_t_sql_one_for_a_table`;
[decision 0144](0144-for-json-auto-is-typed-from-observed-nesting.md)). The server takes the property on a CLR scalar
function, at the function's own level, and on a CLR table function's column
(`The_server_takes_the_property_on_a_clr_scalar_function_and_on_a_clr_table_functions_column`).

**Context.** On-premises databases call REST services and read files through CLR functions, and pass on the JSON they return:
`json_query(rest.get_plan(p.id))` under `FOR JSON`, or `OPENJSON(l.payload)` over a line a CLR function read. CLR1 typed such a
function from its declaration ([decision 0148](0148-a-clr-function-is-typed-from-its-declaration.md)), so its value was a
string and its JSON of unknown content, and nothing could declare it: an annotation on a function was HAR4116, and on a table
function's column HAR4113, whose reason (the column reads a table column) is a T-SQL function's, not a CLR one's.

**Alternatives.**
- *Record a CLR table function's column in `columns`*, as the config file declares it. A column's key names no kind of owner, so a
  document holding one couldn't be told from a 0.28 one, and a reader that joins `columns` to tables would meet a function. Both
  kinds of a function's declaration are recorded in `functions`, so the label follows from the document.
- *Declare it under `procedures`, or as a `parameters`-like key such as `rest.get_plan.@RETURN_VALUE`.* `procedures` keys a
  procedure, and a function has no parameter for its result; SQL Server has no level for one either (15135), so the property goes
  on the function, and the config key names the function.
- *Read a declaration on a T-SQL function too.* Its JSON is inferred from its body where the body is a form read, and a declaration
  could only contradict that; where the body isn't read, the function's own reads are what to declare.
- *Take `nchar` too.* A CLR function may return `nchar`, padded with blanks, which was not observed under the JSON functions, so it
  is refused until it is.
- *Make a declared value non-null.* The declaration is about what the text holds, and a .NET method may return null whatever its
  schema says; NULL is the value's own.

**Reason.** The function's code isn't in the project, so a declaration is the only thing that can say what its text holds, and
the server reads that text as it reads any string's. Reading it as a declared column's JSON keeps one meaning for declared JSON,
and keeping NULL where the server gives it keeps the claim to what the declaration says.

**What it costs.** A .NET method that returns JSON of another shape gives NULLs where the types say otherwise, under a lax path;
the generated validator is the guard. A team that declares the same function in the config file and in the SQL must keep the two
the same. A document that declares one is 0.40, which a 0.39 reader refuses.

**In the code:** `FunctionDeclaration`, `FunctionDeclarationCheck`, `ColumnDeclarationCheck.Problem`, `JsonSchemaAnnotations` and
`ColumnSchema.DeclareFunction` in the config layer; `DeclaredFunction`, `DeclaredFunctions`, `Typer.CallFunction` and
`Typer.ReadClrTable` in the inference; `IrFunctionDeclaration`, `IrDeclarations.Functions` and `IrOverrideSetting.FunctionJson` in
the IR; `Typer.SourceKind` for `AUTO`; `ClrFunctionJsonTests`, `ForJsonAutoTests`, `ClrJsonObservationTests` and
`ClrFunctionObservationTests`.
