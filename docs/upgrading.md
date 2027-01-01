# Upgrading haruspex

How to move a project from one version of haruspex to a later one. A new version may correct a claim it made of your database or prove
a new one, and it writes the generated code its own way, so an upgrade is a change to review, like a change to the database. The
steps are the same for every upgrade; [what each release changes](#what-each-release-changes) is the part that differs.

What a version number promises is in [what an upgrade can change](versioning.md). Until 1.0, any release may change anything.

## Before you upgrade

Read two things for each release you pass over, not only the one you move to:

- its [release notes](releases/README.md), whose "Type changes" section names each rule that changed what haruspex claims, which
  way and why;
- its row in [the table below](#what-each-release-changes), which says what you may have to do.

Commit the lock file, so that everyone and CI run one version of haruspex, and upgrade in a change of its own. The generated code
then changes for one reason only.

## The steps

They assume the output folder is `src/db`, and that the generated files are committed, `haruspex.ir.json` with them. With several
modules, give `check` and `generate` `--all`, and run step 4 for each, with `--config`. If your config file names a
[baseline](configuration.md#the-baseline-baseline), step 4's replaces it for that run alone.

**1. Start from output that is up to date.** With the version you have:

```sh haruspex-upgrade before
npx haruspex check
```

It must pass. If it doesn't, something has changed since the last `generate`: the database, the config file, or the generated files
themselves, which a formatter or a hand edit may have touched. Generate, read the difference and commit it first.

**2. Install the new version**, named in full, and the version of Zod or Valibot its release notes ask for, if you use one:

```sh
npm install --save-dev haruspex@<version>
```

**3. See what changes**, before anything is written:

```sh haruspex-upgrade changes
npx haruspex check
```

It fails when it finds any change, which is expected here. Nothing but haruspex is different, so each change it reports is the upgrade's:

- **A change of claim** ([HAR6014](diagnostics/HAR6014.md)), such as a field that became nullable. The release notes say why the
  rule changed.
- **A change to the text alone** ([HAR6015](diagnostics/HAR6015.md)): the claims are the same, and the new version writes a module
  differently. That can still change what the application does: the generated code may refuse a value it took before, or send one
  in another form. `check` compares the text only when no claim changed, and step 4 compares claims alone. So look for this in step 5,
  whatever this step printed.
- **A deprecated name** in the config file ([HAR3026](diagnostics/HAR3026.md)) or on the command line
  ([HAR6047](diagnostics/HAR6047.md)), a warning that says what to write instead. Change it now; a later version removes it.

The messages of this step and the next are written for a change to the database. Their advice to change back the SQL, or to ship a change
in two steps, isn't for an upgrade, which changes no SQL.

**4. Ask whether the application already running still fits**, before `generate` writes over the IR it was built with:

```sh haruspex-upgrade fit
npx haruspex check --baseline src/db/haruspex.ir.json --fit-only
```

The run always warns that another build wrote the baseline ([HAR6043](diagnostics/HAR6043.md)), which is expected here: the old version's
claims are what this step compares with. Don't follow the warning's advice to give the baseline as the source it was inferred from.
The new version would infer that source with its own rules, and find no difference from itself.

Each error ([HAR6026](diagnostics/HAR6026.md)) names something the running application can meet today, since the database hasn't
changed:

- **At a result**, the old version claimed something of your database that the new one doesn't, such as that a field is never NULL. A
  value that breaks the old claim is one the application's schema refuses. Under [plain types](configuration.md#plain-types) alone
  nothing refuses it, and it reaches code that doesn't expect it.
- **At a parameter**, the new version knows of a call that fails and the old one didn't, such as one that sends NULL to a procedure
  that refuses it. There the call fails, whatever the schema.

Deploying the application with the new types is the fix for both, once its code fits them.

**5. Generate**, and read the difference:

```sh haruspex-upgrade generate
npx haruspex generate
```

```sh
git diff src/db
```

The IR always differs, because it names the version that wrote it. In the modules, look at what the application sends:

- **A check added or tightened** on a parameter. The application gets an error before the call for a value it fails, whether or not the
  server would have taken it.
- **A parameter sent as another type**, in `haruspex.mssql.ts`. A test double that keeps what it is sent sees the new form.

Then compile the application. A field that became nullable may fail to compile where the code assumed it never was, which is a place
to fix.

**6. Check again, and commit** the lock file, the generated files and your own changes together:

```sh haruspex-upgrade after
npx haruspex check
```

**7. Move `$schema`**, if your `haruspex.json` names a release's: the address holds the version,
`https://haruspex.tools/schemas/v<version>/haruspex.schema.json`, so an editor that reads the old one doesn't know the new
version's settings. The run reads it only as text, so nothing fails if you leave it.

To go back, install the old version and generate again. Don't keep the new version's files with it: an older haruspex refuses an IR
newer than it knows.

## If the new version can't read your IR

Steps 3 and 4 compare with the IR the old version wrote, and a version of haruspex reads some versions of the IR and not others. Where
it can't, `check` says so ([HAR6012](diagnostics/HAR6012.md)), and so does a baseline ([HAR6030](diagnostics/HAR6030.md)). `generate`
still writes new files, and can't list what changed. So:

- skip step 4, since no other file says what the old version claimed;
- read `git diff src/db` for what changed.

## An IR kept as a baseline

Some projects keep an IR file where another run reads it, such as [a database's pipeline](command-line.md#checking-against-a-baseline)
that checks each application against that application's committed IR. The haruspex that reads the file must be one that knows its
version of the IR: an older one refuses a newer file. So where one repository's haruspex reads an IR another's wrote, upgrade the one
that reads first. [A backend of your own](writing-a-backend.md) reads the IR too: take the package it reads with from the same release.

## What each release changes

A row for each release, newest first, saying what it changes for a project that uses the one before it.

| Release | Config file | Command line | IR | Generated code |
|---|---|---|---|---|
| [0.1.0](releases/0.1.0.md) | The first release | The first release | Writes 0.49, or 0.46, 0.47 or 0.48 for a document that holds nothing newer. Reads those four. | The first release |

There is no release before 0.1.0 to upgrade from.

**From [a preview](../README.md#a-preview-from-npm-tarballs)**, install the release, generate again and review the whole module, since
its files may hold a format no release carries. An earlier preview's code may also take or send some values differently. These are
examples of what 0.1.0 does, not all of it:

- **JSON text the application writes** for a `json` parameter, or for a `json` column of a table type, is checked before the call,
  and most of what SQL Server was seen to refuse is refused there, such as the number `1e30`
  ([decision 0203](decisions/0203-a-json-value-s-text-is-checked-for-what-the-server-was-seen-to-refuse.md)).
- **A few plain numbers from 1e21 up**, in the JSON of a `json` parameter, are refused where they went through before. SQL Server's `json` type stored each
  as a slightly different number without an error: `3.8e+22` as `3.7999999999999996e+22`. The application gets an error that names the number, and nothing is sent.
  To keep such a value exactly, send it as text in the JSON (`"38000000000000000000000"`) or in a parameter and column of its own, such as a `decimal(38,0)`. Either
  changes the procedure that reads it ([decision 0214](decisions/0214-a-json-number-is-judged-by-what-the-type-keeps-of-it.md)).
- **A number for a `decimal`, `money` or `smallmoney`** is refused when it has more places than the type or is outside its range, however
  small the difference. So a value read from a row at a scale of 23 or more may be refused when it is sent back
  ([decision 0202](decisions/0202-a-decimal-sent-is-held-to-its-places-exactly.md)).
- **A `decimal` of more than 15 digits, and `money`**, are sent as text, so that the number arrives as JavaScript writes it. An `OUTPUT`
  parameter of type `money` is sent and read as its 8 bytes. A test double sees text or bytes where it saw a number
  ([decision 0204](decisions/0204-a-number-sent-to-a-decimal-is-its-shortest-text.md)).
- **A table type's `char(n)` or `varchar(n)` column** is sent as `nvarchar`, so what the procedure is given may change ([decision 0303](decisions/0303-a-table-row-s-text-is-sent-as-nvarchar.md)):
  - **A character the column can hold always arrives.** One that the database's code page lacks arrived as `?`.
  - **One the column can't hold arrives as its nearest look-alike**, where most were `?`, and that may be a quotation mark, `;`, `%` or `\`. Look for a procedure that builds SQL from the column's text, and have it pass the text as a parameter of `sp_executesql`.
  - **A value that is too long once converted is refused**, where some were cut without an error, but for blanks at its end, which are cut off. With the driver's `enableAnsiWarnings: false` it is cut, also in a UTF-8 or double-byte database, which refused it.
  - **A test double** sees `sql.NVarChar` where it saw `sql.Char` or `sql.VarChar`.
- **A `date`, `datetime2` or `datetimeoffset` the type can't hold** is refused before the call, as a `ParameterError`, where the server refused it: a year before 1, an offset past 14:00,
  or an instant outside the years 1 to 9999 in UTC ([decision 0273](decisions/0273-a-generated-check-holds-every-fact-the-ir-has.md)).
- **A `bigint` in JSON** must be a whole number in its range. SQL Server writes no other, but a test double that gives `1.5` is refused.
- **A list of values in a `CHECK` on a `NOT NULL` `char(n)` or `nchar(n)` column** under a binary collation (`_BIN` or `_BIN2`) gives a union in place of `string`. Its strings have their
  trailing spaces: `char(3)` with `IN ('ab', 'xyz')` is `"ab " | "xyz"`. Code that gives such a field any string, or compares it with `'ab'`, no longer
  compiles. The comparison was never true, since the value always arrived with its spaces. An override that declares the set exact (`"values": "exact"`) now
  warns that the inference agrees ([HAR4111](diagnostics/HAR4111.md)). Remove it.
- **`--verbose` with `--quiet`** is refused as [HAR6019](diagnostics/HAR6019.md), where it was [HAR6001](diagnostics/HAR6001.md). The exit code is still 2. With `--format json` or `sarif`
  the report now holds the refusal, where standard output was empty.
- **A string with trailing spaces converted to a `varchar`**, such as `'ab '` in a `CASE` beside `'none'`, or a `char(3)` column's `'ab'`, is a union with the string both as it is and
  without them: `"ab" | "ab " | "none"`. SQL Server cuts them where the caller's `ANSI_PADDING` is off, and the generated check refused that row.
- **Two `char` values in one `CASE`, `COALESCE`, `ISNULL`, `GREATEST` or `LEAST`** give a string of at most their length, where it was exactly that. SQL Server may cut one's trailing
  spaces where the caller's `ANSI_PADDING` is off. A check that refused a shorter string now takes it.
  An `ISNULL` of a `char` column that may be null gives the same, since such a column may hold its value without them.
- **Some computed `binary(n)`, `nchar(n)` and `char(n)` values** are at most n long, where they were exactly n. SQL Server doesn't pad a short `binary(n)` or `nchar(n)` that `OPENJSON … WITH` reads, a
  parameter holds or a function returns, and while the caller's `ANSI_PADDING` is off it cuts others. A check that refused a shorter value now takes it. The TypeScript types don't change, so code still
  compiles, but code that counts on n bytes should test for them. What a call may send is the same, and what an `OUTPUT` parameter gives back may be shorter. To have the exact length again, cast to another
  length and back: `CAST(CAST(@id AS binary(17)) AS binary(16))` ([decision 0285](decisions/0285-an-exact-length-is-a-fact-of-the-value.md)).
- **A `FOR JSON` result that isn't one JSON value** fails as a `ResultError` that names the procedure, where it was the error `JSON.parse` throws. Code that catches that error round a call
  should test for `'HaruspexResultError'`.
- **Each function sets `stream` and `arrayRowMode` to `false`** on the request it is given, whatever the pool's options are. The module compiles with `@types/mssql` 9.1.5 or later.
- **A name in the SQL that the generated code can't hold** is reported at its procedure, with exit code 1, where it was reported at `haruspex.json` with 2
  ([HAR5008](diagnostics/HAR5008.md), [HAR5009](diagnostics/HAR5009.md), [HAR5010](diagnostics/HAR5010.md) and [HAR5205](diagnostics/HAR5205.md)). A script that tells 1 from 2 sees the
  change. A name that a schema file declares stays at `haruspex.json`, with 2, and so does a `__proto__` key in JSON that the SQL writes, where the procedure returns declared JSON too. With a
  baseline the name may be the baseline's alone, and the message then says so. The warning [HAR5206](diagnostics/HAR5206.md) is placed at the procedure too.
- **The mapping helper's types** are stricter where they were wrong, so a mapper may stop compiling. An `xml` column is a value: its account is `'used'` or `'ignored: '` and a reason, where it had
  to name the members of a string. A tuple's items have their own types by place, where each had the type of all of them, so a cast or a test that told them apart
  may now be reported as unneeded.
- **Some reasons are worded otherwise**, and no type or check changes with them:
  - Where a value may be null because it is read again after a test (`read-twice`), the comment says "it is read a second time after it was tested, and may then be null". It said that `COALESCE` or an inline function
    reads its argument twice, also where the SQL has neither.
  - The comment on a value read past the end of an array of one says "1 item", where it said "1 items". The IR's file changes with it.
  - A `STUFF` that isn't modelled for its NULL replacement or its negative length says so in the report and the IR's file, where it said that the position was outside the string.
- **A comment on a result's length** says that a collation "isn't known" where it said "isn't declared". No check changes.
- **A date or time `OUTPUT` parameter** comes back as a `Date`. Before, a call whose procedure set one always failed. The application sends the same
  text, but a test double sees a `Date` where it saw text, and gives one back. A value outside the type is a `ParameterError`
  before the call, where it was the server's error 8114
  ([decision 0207](decisions/0207-a-date-or-time-output-parameter-is-bound-as-its-own-type.md)).
- **An `OUTPUT` parameter that can't be received**, of type `xml` or `json` or of a type haruspex doesn't know, such as `sql_variant`, no longer gives a function that fails or doesn't compile.
  A warning says which parameter and why ([HAR5206](diagnostics/HAR5206.md)). Where the type is an alias, adding its `CREATE TYPE` to the source gives the parameter its type.
  - **Without a default**, the procedure has no function. If the application calls it, return the value in a result set, or give the parameter a default.
  - **With a default**, the function leaves the parameter out: it takes no value for it and doesn't return what the procedure sets it to
    ([decision 0208](decisions/0208-an-output-parameter-that-can-t-be-received-is-left-out-where-it-has-a-default.md)). A caller that gives one no longer compiles.
  - **A `json` one with a default changes what its function returns.** `output` has no key for it, and where it was the only `OUTPUT` parameter there is no `output`: a function that returned
    `{ result, output }` returns the result itself.
- **A parameter written `= DEFAULT`** has NULL as its default. So where the procedure refuses NULL, the parameter must now be given, as one written
  `= NULL` must. A call that leaves it out no longer compiles, and it always failed on the server
  ([decision 0161](decisions/0161-a-parameter-whose-null-default-a-guard-refuses-is-required.md)).
- **An unknown's reason shows `'…'` in place of a string of your SQL,** and a syntax error does too, since a string may be a password
  ([decision 0267](decisions/0267-a-message-shows-no-string-the-sql-holds.md)). No type changes, but the reasons in a committed `haruspex.ir.json` and
  `haruspex.jsonschema.json` do. Search the ones you committed before for passwords, in the login of an `OPENROWSET` or an argument of an `EXEC`. If you find
  one, change the password in SQL Server: the file's history keeps the old one, and so may CI's logs. Generate the file again before you use it as a baseline, since `check` repeats the reasons in it.
- **A call to a service with an OpenAPI document** may now be unknown where it was typed. An operation that couldn't be read was left out, such as one behind a `$ref` that leads to nothing, so a call
  of it took the response of another path that matched. The unknown's reason says what couldn't be read. Correct the document, or declare the call in `endpoints`
  ([decision 0278](decisions/0278-an-operation-that-can-t-be-read-answers-for-its-url.md)).
- **A REST call that puts a number in its URL** may now be unknown where it was typed, in two cases ([decision 0286](decisions/0286-a-number-in-a-url-may-be-a-fixed-path-s-digits.md)):
  - **Another declared path may hold the number.** With `/plans/{id}` and `/plans/5` both declared, for the same method, `'https://billing.example/plans/' + CAST(@id AS varchar(11))` was typed as a plan, and may get what
    `/plans/5` sends. `/plans/new` changes nothing. No setting brings the type back while both are declared.
  - **The number is converted to `char` or `nchar`.** `CAST(@id AS char(12))` adds spaces after the number, and the URL holds them. Convert to `varchar(11)`, which adds none.
- **Text converted to a `char` or `nchar` it doesn't fill** is no longer read as known text, in a URL or in JSON put together as text. `'{"tier":"' + CAST('x' AS char(3)) + '"}'` was typed as `"x"`, and holds `x` and two spaces.
- **A key of a REST response that its document says is `writeOnly`** is optional wherever the document says so: in a branch of an `anyOf`, under `then` or in `patternProperties`, for example. Before, only the key's own schema,
  what its `$ref` names and an `allOf` were read, so such a key was always there, and a reply without it failed the generated validator.
- **A REST response whose `unlisted` schema has a `$recursiveRef`** in a place where it may say that a key is `writeOnly`, such as `patternProperties` or `then`, is unknown. Before, the key was typed as always there, and a reply may leave it out.
- **A REST response whose schema is in another dialect of JSON Schema** than 2020-12 or OpenAPI 3.1's own is unknown, wherever the dialect is named: in the `jsonSchemaDialect` of any document read, or in a `$schema`. Before,
  only the service's document was looked at. One that names OpenAPI 3.1's own dialect was unknown and now has its type.
- **A JSON Schema you declare is read by the draft its `$schema` names** ([decision 0289](decisions/0289-a-schema-is-read-by-the-draft-it-names.md)). Before, every file was read as 2020-12.
  - **In draft 4**, `const`, a number as `exclusiveMinimum` or `exclusiveMaximum`, and `true` or `false` as a schema are no longer checked, with a warning (HAR3151), since that draft doesn't have them. If the file is
    really written in a later draft, name that one.
  - **In a service's `unlisted`**, in draft 7 or older, what stands beside a `$ref` no longer counts, so a key it lists as `required` may be left out. `const`, or `true` or `false` as a schema, in draft 4 makes the response unknown.
  - **In a dialect haruspex doesn't read**, such as draft 3 or one of your own, the declaration isn't used ([HAR3153](diagnostics/HAR3153.md)). Name the draft the file is written in, or remove `$schema` if that is 2020-12.
- **A `$ref` in a JSON Schema you declare counts the addresses schemas give themselves** in `$id`, or `id` in draft 4 ([decision 0291](decisions/0291-a-pointer-starts-at-the-nearest-schema-with-an-address.md)). Before, they were ignored.
  - **A pointer** (`#/$defs/s`) under a schema with its own `$id` starts at that schema, so its type may change. It was read from the file's root.
  - **Where a `$ref` may name either of two schemas**, the declaration isn't used ([HAR3153](diagnostics/HAR3153.md)). The case you are most likely to meet is a schema in an OpenAPI 3.1 document's `components` that has an `$id`,
    and `$ref`s that start at `#/components`. Remove the `$id`.
    Another is a draft 4 schema that a tool generated, where each property has an `id` such as `/properties/a`. A `$ref` to `#/definitions/s` under one names nothing by draft 4's rules. Remove each such `id`.
  - **A `$ref` to the address of a schema in the same file** reads that schema ([decision 0302](decisions/0302-a-file-may-hold-the-schema-an-address-names.md)), so a bundled schema can be declared as it is. Before, a URL was an error (HAR3112), and a
    file's name was read from the file beside. **So a type may change though none of your files did**, where the two differ. A warning says so then ([HAR3154](diagnostics/HAR3154.md)).
    **And a run that passed may fail**: a declaration that was left unused with a warning is read now, and what is wrong in it is an error, such as schemas that refer to each other ([HAR3114](diagnostics/HAR3114.md)).
  - **Where files refer to each other**, a `$ref` may name a schema that an earlier file holds. Before, the file of that name was read, with no warning. Now the declaration isn't used, and a service's response is unknown.
  - **In a service's document and its `unlisted`**, a `$ref` with the name of a file makes the response unknown where the same document holds a schema with that address.
- **A schema you declare from an OpenAPI document is read by that document's version** ([decision 0291](decisions/0291-a-pointer-starts-at-the-nearest-schema-with-an-address.md)). Before, it was read as JSON Schema 2020-12.
  - **`nullable: true` in OpenAPI 3.0 now allows null**, so a type that was never null may be. **It can also stop a run that passed**, where haruspex can't type a null:

    | Error | Where the null is | What to do |
    |---|---|---|
    | [HAR3110](diagnostics/HAR3110.md) | a key of a procedure's declared JSON that isn't `required`, or that is `readOnly` or `writeOnly` | Remove `nullable`. Or make the key `required`, and remove `readOnly` and `writeOnly`. |
    | [HAR3104](diagnostics/HAR3104.md) | the whole of a procedure's declared JSON | Remove `nullable`. If the query may match no rows, use `"mayBeAbsent": true`. |
    | [HAR3115](diagnostics/HAR3115.md) | the whole of a column's, a parameter's or a function's JSON | Remove `nullable`. A column with no value is NULL in SQL, which haruspex reads from the column. |

    Where another keyword beside `nullable`, such as `enum` or `allOf`, may refuse null, haruspex ignores `nullable` there, with a warning (HAR3151), and the run goes on.

    If you can't change the document, copy the schema into a file of its own, and declare that.
  - **A `required` key that is `readOnly` or `writeOnly` is now optional** in the type, such as a `readOnly` `id`. In OpenAPI 3.0 a request leaves out a `readOnly` key and a reply a `writeOnly` one, whatever `required` says, and haruspex
    doesn't know which of the two a column, a parameter, a function or a procedure's JSON holds. In Swagger 2.0 this is so of `readOnly` alone, and in OpenAPI 3.1 of neither. An endpoint's `response` is a reply, so there only `writeOnly`
    counts, in 3.0 and 3.1. If the key is always there, declare a copy of the schema without the mark.
  - **`const` in OpenAPI 3.0 or Swagger 2.0**, and `anyOf` and `oneOf` in Swagger 2.0, are no longer checked, with a warning (HAR3151), since that version doesn't have them.
  - **In OpenAPI 3.1**, `jsonSchemaDialect` names the draft the schemas are read by. One haruspex doesn't read leaves the declaration unused ([HAR3153](diagnostics/HAR3153.md)). So does any other version of OpenAPI, 3.2 included.
- **The variable that `EXEC @r = …` sets may now be NULL** where it was never null, since `EXEC` may run a scalar function, whose value may be NULL
  ([decision 0306](decisions/0306-a-return-code-is-never-null-only-where-a-procedure-surely-runs.md)). The type changes where a result returns `@r`, after one of these calls:
  - a scalar function;
  - a synonym, also one for a procedure, or a name in a variable (`EXEC @r = @name`);
  - a procedure of another database or a linked server, or one the project doesn't have or that several schemas have;
  - a number other than 1 of a numbered procedure (`dbo.get_order;2`);
  - a system procedure haruspex doesn't list, such as `sp_who` or `xp_fixeddrives`. The return codes of `sp_executesql`, `sp_getapplock`, `sp_releaseapplock`, `sp_xml_preparedocument`, `sp_xml_removedocument` and
    `sp_invoke_external_rest_endpoint` are still never null;
  - a procedure of the project whose name starts `sp_`, called without a schema or in `dbo`, or starts `xp_`, called without one. SQL Server may have a procedure of its own by that name, and would run that;
  - a procedure that another script of the project defines again or changes.

  Where you know that a procedure runs, return `ISNULL(@r, 0)`, or declare the field `"nullable": false` under `paths` in the config file. A call of any other procedure of the project by its own name needs neither.
- **A variable too small for a return code may now be NULL**, such as `DECLARE @r tinyint; EXEC @r = dbo.p;`. Inside a `TRY`, a caller's too, SQL Server drops a code that doesn't fit and leaves the variable as it was. Declare it `int`.
- **A variable that a `CATCH` reads may now be NULL** where the call in the `TRY` passes it `OUTPUT` and its `WITH RESULT SETS` declares more sets than the procedure sends. SQL Server sets the variable before it refuses the call.
- **A numbered procedure** is read as its number 1 alone, and each other number (`get_order;2`) gives a warning ([HAR1025](diagnostics/HAR1025.md),
  [decision 0213](decisions/0213-only-number-1-of-a-numbered-procedure-is-read.md)).
  - **One whose number 1 isn't in the source** has no function now. It had one with another number's parameters and results. Add the script that creates number 1.
  - **A procedure that runs `EXEC get_order;2`** has unknown results there, where it had number 1's.
  - **A source that creates both numbers** is read, where it stopped the run.
- **A procedure whose function would be named `clockTime`**, such as `clock_time`, is refused, since the module now uses that name itself,
  and nothing is written. Give the function another name in the config file ([HAR5201](diagnostics/HAR5201.md)).
- **A parameter the caller may leave out, named as a member every object inherits**, such as `@constructor = 1` or `@toString OUTPUT`,
  is refused, and nothing is written. Every call that left it out was refused before. Rename the parameter ([HAR5010](diagnostics/HAR5010.md)).
- **`INSERT … EXEC` of a procedure that runs dynamic SQL under `WITH RESULT SETS`** is no longer warned of as failing every call ([HAR2105](diagnostics/HAR2105.md)), nor typed as if nothing after it
  ran. SQL Server ran it and stored the rows ([decision 0270](decisions/0270-a-callee-not-all-read-can-only-send-more-sets.md)).
- **A result set that a call declares over dynamic SQL may be missing.** `EXEC … WITH RESULT SETS` over dynamic SQL, or over a procedure haruspex can't read, was said to return every declared set. A `TRY` in there may
  take the error SQL Server raises of a set that doesn't match, so each may now be missing (`mayBeMissing`), and a function gives an empty array for it. Where several are declared, any may be the first to arrive, so the first one's type is the
  union of them all. The same goes for a procedure haruspex reads, where a set
  sent inside a `TRY` doesn't match its declaration. The way out for what haruspex can't read is to leave out `WITH RESULT SETS` and declare the results in the config file ([`results`](configuration.md#declared-results-results)): the called
  procedure's or, for a direct `EXEC (N'…')` or `sp_executesql`, those of the procedure that runs it. Declaring them and keeping the clause isn't enough ([decision 0276](decisions/0276-a-try-may-take-a-declaration-s-error.md)).
- **Declared results no longer make a column never null under `WITH RESULT SETS` or `INSERT … EXEC`.** They say what a direct call of the procedure returns, and under those clauses it may take another path and send a NULL. So a
  column the call declares `NOT NULL`, or one of a table variable that `INSERT … EXEC` fills, may now be null where only a declaration of the called procedure's results said otherwise. A declaration that
  only such calls use now gets the warning [HAR4203](diagnostics/HAR4203.md). The way out is to leave `WITH RESULT SETS` out of the call, so that the declaration types it. For a value read back from a table variable, override its
  path with `"nullable": false` and why, where the data rules out null ([decision 0287](decisions/0287-declared-results-say-what-a-direct-call-returns.md)).
- **A column, parameter or variable written `json`** is unknown in a project that has a type of its own called `json`, which only SQL Server 2022 and earlier create. It was typed as SQL Server's `json`, though it held whatever
  that type takes. Give the type another name, or write it with its schema, `dbo.json`. The same holds of `vector` without a length and a type called `vector`, for what rests on its type, such as `DATALENGTH` ([decision 0297](decisions/0297-a-project-s-own-type-called-json-leaves-the-name-unknown.md)).
- **A column of a type that a script or a procedure drops and makes again** may now be unknown where it was typed, if the drop is by `sp_droptype` or the new type by `sp_addtype`. It was typed as the first definition says. Define the type once, as it
  is at the end ([decision 0299](decisions/0299-sp-droptype-takes-away-dbo-s-type-of-the-name.md)).
- **Two warnings no longer come from a loop or a recursion that isn't read to its end yet:** that a JSON path never finds a value ([HAR2102](diagnostics/HAR2102.md)), where a later pass finds one, and that every
  call fails ([HAR2105](diagnostics/HAR2105.md)), where a procedure that calls itself does send the declared sets. Neither is given any more, even where it is true, of
  what is inside a loop that returns a result set or runs dynamic SQL, inside a procedure whose recursion never settles, or in a
  body with a `GOTO` that jumps back
  ([decision 0282](decisions/0282-a-warning-comes-only-from-the-reading-that-settled.md)).
- **The warning of a declared result column that is too narrow** ([HAR2104](diagnostics/HAR2104.md)) says what SQL Server does with each pair of types. No type changes. It
  no longer says that JSON text is cut by a declared type as long as its own, or that a `money` or a `float` may not fit a string long enough for it.
  It is new where a call that returns such a column fails, rows or none: a `json`, `xml` or `sql_variant` value sent to a string, a string sent to a `varbinary`, or a date sent to a number (11538).
  It is also new for text that a declared `char` or `varchar` may cut only because its characters take more bytes there, such as an `nvarchar(100)` sent to a
  `varchar(100)`. A project whose database has a UTF-8, Japanese, Chinese or Korean collation may gain warnings. Text that is only ever ASCII isn't cut.
- **Some claims were wrong, and are looser now.** The server could always give the value or the missing row, and the schema refused it. Code that
  relied on the claim may no longer compile.
  - **A long aggregate that `HAVING` proves isn't null** proved every other whose first 77 characters were the same, such as one of the same `CASE` that differs in its last
    condition. Now it proves only itself, and the other may be null.
  - **An expression grouped under `ROLLUP`, `CUBE` or `GROUPING SETS`** was never null where nothing in it could be, as with
    `SELECT ISNULL(label, 'none') … GROUP BY ROLLUP (ISNULL(label, 'none'))`. It is null in the subtotal rows. So it may be null now, and so may what is built over it
    ([decision 0269](decisions/0269-a-grouped-expression-is-null-in-a-subtotal-row.md)). Where `GROUPING(x)` or `GROUPING_ID` says that the row isn't a subtotal over `x`, as in
    `CASE WHEN GROUPING(x) = 1 THEN 'all' ELSE x END`, or `x IS NOT NULL` does, it isn't null for that reason, and nor is a grouped column, which was nullable there before
    ([decision 0283](decisions/0283-grouping-proves-that-a-row-does-not-total-over-an-item.md)).
    A computed column, or a column of an `APPLY`, that is the grouped expression under another name is no longer said to be refused.
  - **A query file's parameter compared with two long strings** of different types, whose first 77 characters were the same, took the type of the first. Now it is unknown, and
    needs its type declared.
  - **An expression over a `json` column, or over a column of a type haruspex doesn't model** (`text`, `ntext`, `image`, `sql_variant`, `hierarchyid`,
    `geography`, `geometry` or a CLR type), took on what is known of the column: that it is JSON, or is never null. `DATALENGTH(doc)` was JSON text, and a
    `CASE` without an `ELSE` was never null. Now a function that reads such a column is unknown and may be null, but for the few whose
    result doesn't rest on what it holds: `DATALENGTH` is an `int`, and so is a checksum the server takes of one. `LAG`, `LEAD`, `FIRST_VALUE` and
    `LAST_VALUE` of a `json` column are JSON, and of the other types unknown. A project that fails on unknowns can now fail where the claim was wrong and nothing said so. Give the
    result's type in the config file, or, for a `json` column, read it through `CAST(doc AS nvarchar(max))`, which is a string to such a function.
  - **A function over JSON text that isn't a column**, such as `LOWER(JSON_MODIFY(doc, '$.a', 1))`, is unknown now where it was JSON text, since most
    functions may leave text that isn't JSON. A `CASE` that gives the text or NULL still gives JSON text.
  - **JSON cast to any string type but `nvarchar(max)`** is that string, not JSON text. A shorter one may be cut short, and a `varchar`, even
    `varchar(max)`, may change a character: U+FF02 can become a plain quote, which ends a string early. `TRY_CAST` of a `json` value to
    one may be null.
  - **A `CASE`, `IIF`, `COALESCE` or `UNION ALL` over JSON of the type `json`,** put inside other JSON, was a string where the server writes an
    object or an array: `JSON_OBJECT('x': CASE WHEN … THEN JSON_OBJECT('a': t.doc) END)`, where `doc` is a `json` column. A constructor given a
    `json` value is of that type too. The key is now what the results hold, so code that parsed the string reads the object instead.
    Beside text that may not be JSON it is JSON whose shape isn't known, since the server converts the text or fails, and so is
    `COALESCE(JSON_ARRAY(t.doc), N'none')` returned as a column. `DATALENGTH` of such a choice was a `bigint`, and is an `int`.
  - **A number that a value of the type `json` can't hold.** SQL Server leaves out a `float`, a `real` or an item of a vector past the range
    of a decimal of 10 places where the caller's `ANSI_WARNINGS` and `ARITHABORT` are off, so `JSON_ARRAY(t.score, t.doc)`, where `score` is a `float`
    and `doc` a `json` column, may hold one item. It is now an array of one or two items, not a pair; the key of such a
    number in `JSON_OBJECT`, and each key after it, may be left out; a vector converted to `json` may hold
    fewer items than it has dimensions; and `JSON_MODIFY` of a value of the type `json` that writes such a number gives JSON whose shape
    isn't known. Declare either option on in the config file, or convert the number to a decimal, to keep the claims.
  - **`JSON_QUERY` of an item of a `JSON_ARRAY` whose earlier items may be NULL,** and `OPENJSON … WITH … AS JSON` over one, claimed only the items whose
    shape is known: `JSON_QUERY(JSON_ARRAY(JSON_QUERY(CASE … END), t.doc), '$[0]')` finds `doc` where the first is NULL and left out. It is unknown now.
  - **`'$' AS JSON` in `OPENJSON … WITH` over an object held as text** was claimed to be the object, and SQL Server gives NULL. It is unknown now, saying so.
    Over an array, or an object of the type `json`, the claim was right and stays.
  - **A column declared `json` in `OPENJSON … WITH`, without `AS JSON`,** put inside other JSON, was a string where the server parses the string and
    writes the object or the array it holds. The key is unknown now, and so is `DATALENGTH` of the column.
  - **A `vector(n)` that `OPENJSON … WITH` read from a document of the type `json`,** kept in a variable, a temporary table or an `OUTPUT` parameter, was
    claimed to hold n numbers, and SQL Server may give an empty array, or one of another length. It is unknown now. So is a vector that came from anything haruspex doesn't
    follow, such as a column `SELECT … INTO` made or an `OUTPUT` parameter of a procedure outside the project, and an `OUTPUT` parameter whose own procedure isn't followed to
    its end, or a multi-statement function's column where its body isn't, as an encrypted one's isn't. So is `inserted.v` in the `OUTPUT` of a
    statement that stores such a vector in the column `v`. A procedure with such an `OUTPUT` parameter has no function, or leaves the parameter out where it has a default ([HAR5206](diagnostics/HAR5206.md)). Read the document
    as text, `OPENJSON(CAST(@p AS nvarchar(max)))`, or convert the vector's own JSON, `CAST(JSON_QUERY(@p, '$.x') AS vector(3))`: both are checked, and both are typed
    ([decision 0184](decisions/0184-a-vector-is-json-text-holding-its-dimensions-reals.md)).
  - **A `json` parameter of an inline function,** put inside other JSON there, as in `SELECT @doc AS doc FOR JSON PATH`, was a string that holds JSON, and SQL Server writes
    the JSON itself. The key is unknown now, or what the config file declares the parameter to hold.
  - **`ISNULL` of JSON that is never NULL and a masked column.** SQL Server gives a caller without `UNMASK` the mask, so
    `ISNULL(JSON_OBJECT('id': t.id), t.secret)` isn't JSON for them, and it was claimed to be. It is unknown now, unless the config file says the
    callers hold `UNMASK`.
  - **JSON that holds a call given a masked column whose value the claim doesn't rest on.** `(SELECT COUNT(t.secret) AS n FROM … FOR JSON PATH)` is the mask, not JSON, for a
    caller without `UNMASK`. So is JSON that holds a user's function given one, `t.secret COLLATE …`, `FORMATMESSAGE` or a masked key of
    `JSON_OBJECT` or `JSON_OBJECTAGG`. All were claimed to be JSON and are unknown now, with the same exception. A user's function given a masked column also
    keeps only its type, whether it may be null and its greatest length.
  - **JSON that holds what a method reads from a masked column.** `t.place.STAsText()`, `t.place.Lat` and `t.node.ToString()` as an argument of a call are masked now, and so are
    `{fn EXTRACT(YEAR FROM t.born)}` and `t.doc.value('sql:column("secret")', 'int')`, with the same exception.
  - **JSON that holds what haruspex can't find, in a project with a masked column.** The column of a table the project doesn't have may be masked, so
    `JSON_OBJECT('n': COUNT(g.secret))` over a missing `g` is unknown now, and so is one that calls a missing function, or a view or function whose body names something missing,
    a view or function of another database, or a computed column that calls a function reading a masked one. So is a call such as `MIS.value(…)` or `S.mis.value(…)`, a column's
    method, where the column is `mis` or its source is `s` and haruspex can't tell that the database ignores case: give the database's `collation` in the config file, or write
    both names as declared. The column of a temporary table or a table variable is named by the server's collation, so write that one as declared.
    So too is `s.mis.value(…)` or `s.mis.STAsText()` where haruspex doesn't know that the type of `mis` has the method: a database `s` may have the function, and
    `mis.value(…)` may be one of a schema `mis`. It knows the methods of `xml`, `geography`, `geometry` and `hierarchyid`, by their exact names. It doesn't know those of a CLR type of your
    own, nor the type of a `geography`, `geometry` or `hierarchyid` column of a temporary table, or one that a `CAST` gives a derived table. A system view
    written in another case, such as `SYS.objects`, is the same: a project may have a schema of that name where case tells names apart. In another
    database, as in `held.SYS.objects`, that database's collation decides, and isn't known where the project doesn't refer to it. A `FOR JSON` result
    that holds a value it can't find is unknown as a whole. Add the missing object to the project, or declare `"unmask": true`. A project without a masked column keeps every claim.
  - **A column of another database's table, written in another case,** where that database's collation tells case apart and this one's doesn't. The old
    version took `N` for the table's `n`. SQL Server refuses it, or reads an outer query's `N`, of its own type, and so does this version, with or without a masked column.
  - **An inline function's parameter given a masked column of another type,** and what the function computes from it, claimed what the column
    can't promise a caller without `UNMASK`: a `char(20)` parameter's fixed length, or JSON that holds it. They claim no more than the mask now, with the same
    exception, and so does the name column of an `UNPIVOT` that lists a masked column, which was one of the listed names.
  - **A number written to a temporary table's or a table variable's column whose `CHECK` gives a range.** The type claimed only the range of the other rows written there.
  - **What a temporary table holds after `ALTER TABLE #a SWITCH TO #t`** in the procedure, one it calls or a trigger. The columns of `#t` were claimed to hold only what
    was inserted there, such as always `1`, and not the rows that came from `#a`. They are unknown now. Write `INSERT #t SELECT … FROM #a` instead to have them typed.
  - **A view, a function, a procedure or a trigger that a script changes in a string it runs,** as `EXEC ('ALTER VIEW dbo.stock …')` does, **and a name that a script gives to an object of another
    kind,** by `DROP VIEW dbo.stock` and then `CREATE SYNONYM dbo.stock`. What reads it is unknown now. Keep one definition of each name in the folder.
    A string that `sp_executesql` runs counts whatever name its first argument is given, as in `sp_executesql @statement = N'…'`, since the server takes the first for the text.
  - **A name written without a schema that a script makes or drops in the procedure's own schema.** Where `arch.load` reads `stock`, a script's `DROP SYNONYM arch.stock` leaves the name to `dbo.stock`. What reads it is
    unknown now. Write the schema.
  - **A name written without a schema where the project shows, without defining it, that the procedure's own schema has the table.** Where `arch.load` reads `stock`, an `ALTER TABLE arch.stock`, an index or a trigger
    on it, a foreign key to it, or a view or an inline function that reads it means that `stock` isn't `dbo.stock`. Add the table's definition to the folder.
  - **A synonym, a sequence or a type that a deployment script or a string which can't be read names, and what the strings in either name** ([HAR1021](diagnostics/HAR1021.md)).
  - **The results of a procedure that writes to a table which a foreign key added by a string, a body or a deployment script reaches with an action.** The triggers of the key's own table may fire.
  - **The results of a procedure that writes to a name which a deployment script or a string that can't be read may change so that other triggers fire:** by a foreign key with an action, or by giving the name to a
    view or a synonym. So are those of one that writes `stock` in `arch` where a script drops `arch.stock`, since the write may go to `dbo.stock`. And so are those of one
    that writes to a table which only a string makes, where a trigger or such a key names it through a SQLCMD variable.
  - **The results of a procedure that writes to a table the project doesn't define, where a foreign key with an action references that table.** The project has the key and the triggers of the key's own table,
    and those may fire.
  - **An object that another script may change through a SQLCMD variable nothing sets.** Beside `ALTER VIEW [$(Schema)].stock`, the view `dbo.stock` is unknown now, since the deployment may give
    `Schema` the value `dbo`. Write the schema in the script, or set the variable there with `:setvar`
    ([HAR2003](diagnostics/HAR2003.md), [decision 0217](decisions/0217-what-the-project-s-code-does-counts-wherever-it-is-written.md)).
    So is a synonym of the project's where a deployment script drops and creates synonyms through such a variable, `DROP SYNONYM dbo.[$(Name)]` and `CREATE SYNONYM dbo.[$(Name)] FOR …`. A run no longer stops
    with [HAR1002](diagnostics/HAR1002.md) where it creates two synonyms through two variables. The same holds of a sequence, with `DROP SEQUENCE` and `CREATE SEQUENCE`. And `CREATE SYNONYM sales.[$(Name)] FOR …` leaves
    unknown what a module of `sales` names without a schema, since the synonym may be what that name means.
    So is an object named in a string that is run and that such a variable keeps from being read, as in `EXEC ('ALTER TABLE dbo.stock …; SET $(Option) ON')`.
  - **A column compared in the `ON` of a join inside an `OUTER APPLY`, or on an outer join's optional side,** where the column's own table is outside that side, may be null.
  - **A row an existence guard found, read again** `FOR SYSTEM_TIME AS OF`, with `TABLESAMPLE` or with `READPAST`, may not be there.
  - **The JSON in a column of a CTE that is read by its name with `FORCESCAN`, `NOLOCK` or another hint that scans or reads uncommitted.** A `FOR JSON` subquery there that looks a row up by a key may give it
    twice, and its array is no longer held to one item. Put the hint on the tables that need it to keep the claim for the others.
  - **A scalar function called with its database's name**, `Ledger.dbo.f(p.code)`, may look a row up by a scan, so a query that calls one may have any
    number of rows ([decision 0242](decisions/0242-a-scan-can-repeat-or-miss-a-row.md)). It may also be a CLR function or aggregate, so a filter may not
    prove a value beside it to be never null.
  - **A scalar function that changes its own parameter and then looks a row up by it** may give its caller's row twice, so a query that calls one may have any number of rows, and the array of a `FOR JSON` query that does is no longer
    held to one item ([decision 0284](decisions/0284-a-parameter-holds-its-argument-until-the-body-assigns-it.md)).
  - **A T-SQL function that calls a function the source doesn't hold**, or reads such a view or table, missing or in another database, may reach a CLR function, so a filter no longer proves its value never
    null. The reason `computed-again` names what to add; adding a reference to its database is enough only for a table
    ([decision 0150](decisions/0150-a-value-the-server-may-compute-again-is-proved-by-no-filter.md)).
  - **A value computed from a view, table or function the source doesn't hold**, read straight from it, is no longer proved never null by a filter either, as in
    `SELECT x.v FROM (SELECT CASE WHEN r.g = 1 THEN 1 END AS v FROM Ledger.dbo.rates AS r) AS x WHERE x.v IS NOT NULL`.
  - **`MAX`, `SUM` or another aggregate of a CLR function's value**, or of one that may be, is no longer proved never null by `HAVING` or a `CASE` that tests it. `COUNT` still is.
  - **`ISNULL` of a CLR function's value**, or of one that may be, may be null. Where something tests the value, the server may leave the `ISNULL` out and then compute the value again: `SELECT ISNULL(x.v, 0) … WHERE x.v IS NOT NULL` returned NULL.
    To keep NULL out, put the `ISNULL` inside, before the test: none was seen from that form. It is still called nullable. For the claim, store the value first, in a temporary table or a table variable, and read it from there
    ([`computed-again`](reasons/computed-again.md)).
  - **`UNPIVOT`, `INTERSECT` and a tested parameter of an inline function no longer keep a CLR function's value from being null**, or one that may be a CLR function's. SQL Server may compute the value again after it left the NULLs out, and gave NULL for each.
    So an `UNPIVOT`'s value is nullable where a listed column is such a value, over an `ISNULL` written inside too; an `INTERSECT`'s column is, where the left query computes it, though the right side is never null; and so is `@v` in
    `RETURN SELECT @v AS v WHERE @v IS NOT NULL`, or in a `CASE` that tests it, where the caller passes such a value. `ISNULL` of any of them is too. Some of these gave no NULL
    ([decision 0150](decisions/0150-a-value-the-server-may-compute-again-is-proved-by-no-filter.md) names them). For the claim, store the value first, in a temporary table or a table variable.
  - **A test proves nothing of such a value in a set operation's column, or a `VALUES` list's, that converts it either.** Where one query gives an `int` and another a `bigint`, a `WHERE x.v IS NOT NULL` over their `UNION ALL` was taken to prove the column,
    and SQL Server gave NULL. Such a column is now nullable, as one whose queries are all of one type already was.
  - **A tested parameter of an inline function may be null where the caller gives it a value that differs each time:** a subquery, or a call such as `NEWID()`, `RAND()` or a T-SQL function's. SQL Server writes the argument out for each place `@v` is, so in
    `RETURN SELECT @v AS v WHERE @v IS NOT NULL` it tests one value and gives another, and `COALESCE(@v, 0)` gave NULL. The reason is [`read-twice`](reasons/read-twice.md). For the claim, compute the value first, in a derived table's column or a variable, and pass that.
  - **A test proves nothing of a value that may differ each time in a `VALUES` list of several rows, or in a `UNION ALL`, that reads no table.** In `CROSS APPLY (VALUES (dbo.pick(p.code)), (1)) AS x(v)` with `WHERE x.v IS NOT NULL`, SQL Server
    computes `dbo.pick` again after the test, and gave NULL; with `WHERE x.v IN (1, 2)` it gave other numbers. So such a value is nullable and has no set of values after the test
    ([`computed-again`](reasons/computed-again.md)). Lists of columns, parameters, constants, subqueries and dates keep their claims, but for an inline function's parameter whose argument holds a subquery
    or a call, `RAND()` and `GETDATE()` included. A call of a built-in function that reads only its arguments doesn't count. For the claim, store the value first, in a temporary table or a table variable.
  - **A column that `EXEC … WITH RESULT SETS` declares `NOT NULL` may be null** where haruspex can't read what the call runs, such as dynamic SQL, and where the procedure's own column is a value
    SQL Server may compute again or that a `UNION` or a `VALUES` list may round to NULL. SQL Server doesn't always check the declaration, and let a NULL through. To state that a field of a procedure
    that runs dynamic SQL is never null, leave out the clause and declare the procedure's results with `haruspex.results`, or give the field's path `"nullable": false` in the config file. A query file
    that runs dynamic SQL itself takes neither, so move the SQL into a procedure
    ([`computed-again`](reasons/computed-again.md#a-column-declared-not-null), [decision 0268](decisions/0268-a-declared-not-null-holds-only-where-the-server-checks-it.md)).
  - **A number that may be null and that SQL Server may compute again has no set of values,** and no range but its type's: an integer, a `float`, a `real` or money, an `ISNULL` or an `INTERSECT` of one included. The value may not be one the query gives.
    A `decimal`, a string and a value never null keep their set ([`computed-again`](reasons/computed-again.md)).
  - **In a module created with `ANSI_NULLS` off, `IN`, a simple `CASE` and a variable's comparison prove nothing not null.** There `t.a IN (t.b)`, `t.a IN (SELECT …)` and `CASE t.a WHEN t.b` match NULL with NULL, though `t.a = t.b` doesn't, and
    `@x = t.b` matches a NULL `@x`. What they test is now nullable, a computed column's `CASE` in a table created so included. So is a column tested against
    a subquery's column that is never null, `t.a IN (SELECT k.id …)`, and a variable compared with one, `@x = t.id`, though no NULL can match there. For the claim, add `AND t.a IS NOT NULL`, or create the module with the setting on, which changes the rows it returns
    ([decision 0277](decisions/0277-ansi-nulls-off-is-read-by-each-form-s-own-rule.md)).
  - **A column of a table that `INSERT … EXEC` fills** also takes the rows that a procedure sent before it failed, where the procedure that called it caught the error. Those rows stay in the
    table, and haruspex left them out: a column was typed never null, one of a few known values or JSON by the rows of the `CATCH` alone.
  - **A procedure that calls itself in a `TRY`** may return the result sets that the inner call sent before it failed. Those that it sends only before an error were left out. Where it may send
    more at each depth, its results are now unknown ([`unresolved-recursion`](reasons/unresolved-recursion.md)): declare them with `haruspex.results`.
  - **A multi-statement function's parameter that its body changes** is read as what the body gave it. It was read as the call's argument throughout, so JSON the function wrote from it could be claimed to
    hold a key that isn't there, or one never null that is. Such a key may now be omitted, and JSON put in the parameter has no known shape. A cursor's query that reads a parameter now claims any value of its type, or null,
    even where the body never changes it. For the claim, select the parameter's value outside the cursor ([decision 0284](decisions/0284-a-parameter-holds-its-argument-until-the-body-assigns-it.md)).
  - **`QUOTENAME` of a string column or parameter** may be null, for text that holds the character U+0000, **and so is `STR` with a length of 0.**
  - **A string literal over 8,000 bytes** (over 4,000 characters for `N'…'`) was as long as itself. The server makes it `max`, so what was built from it was
    refused as too long, or was held to the literal cut short. It has no most length now, and `LEN`, `DATALENGTH`, `CHARINDEX` and
    `PATINDEX` of one are `bigint`. A `varchar` literal over 4,000 characters in a `VALUES` list beside an `N'…'`, in `FROM` or in an
    `INSERT`, is cut to 4,000, and its set of values holds it cut; cut in an `INSERT`, it is no longer read as JSON. A set operation that
    mixes operators or nests others in parentheses claims no set of values that holds a string of 4,000 characters or more.
  - **JSON text that SQL Server may cut** was still read as JSON. It is now a string of the expression's own type, so generated code that
    parsed it returns the text. It happens to a `varchar` over 4,000 characters, a literal or a column declared to hold JSON, beside an `N'…'`
    or an `nvarchar` column in a `CASE`, `COALESCE`, set operation or `VALUES`. Where the national string is a literal in ASCII, leave out its `N` to
    keep the JSON: `IIF(…, d.details, '{}')`. A cast of the column to `nvarchar(max)` keeps the document whole, but its type is then a plain
    string, as any cast column's is. It also happens to the second argument of an `ISNULL` whose first is of a shorter type, or is a `varchar`
    when the second is national. Beside `JSON_QUERY` of a string that isn't `max`, which is `nvarchar(4000)`, such a `varchar` is now unknown.
  - **A document that may hold text SQL Server writes as it is** was still read as JSON, and is now unknown. It happens where a value is JSON in some
    rows and other text in others, as in `JSON_OBJECT('a': ISNULL(JSON_QUERY(c.j), 'abc'))`, which gives `{"a":abc}`: generated code failed on it. To write
    a string, cast the JSON to `nvarchar(max)` and add `+ ''`; to write JSON, make every value JSON, such as `'[]'`, and put
    `JSON_QUERY` around the whole. The cast alone isn't enough for JSON held as text, and `+ ''` alone is refused for the type
    `json`, beside which SQL Server converts the other text to `json`, or fails. `JSON_MODIFY` of a column or parameter that
    isn't known to hold JSON is unknown too, since it gives back the text `[1]x` as it is: write `JSON_QUERY` around the
    document. Where the document is the statement's own `FOR JSON`, the procedure's results are no longer listed
    ([decision 0249](decisions/0249-a-document-is-json-only-where-no-value-may-be-written-raw.md)).
  - **With a baseline, an unknown inside a recursive function's type** could be `unknown` in the generated code but not counted: one only the
    baseline has, or one in a procedure whose own release doesn't call the function. It is counted now for each procedure that returns it, so a
    project that fails on unknowns can now fail on it. One only the baseline has is known again once the baseline moves on to a release that types it.
  - **A string cut by characters, or changed in case**, was claimed too short under some collations, so generated code refused
    rows it should take. `LEFT(name, 3)` may be 24 bytes in a UTF-8 database, not 3. Its length is now SQL Server's, wherever
    the string's collation is known: a project or a package records the database's, and a folder of scripts doesn't. There
    `LEFT`, `RIGHT`, `SUBSTRING`, `STUFF`, `UPPER` and `LOWER` are now claimed longer in a procedure's own columns, and are
    unknown inside another expression, a derived table or a view, so a value made from one may be unknown too, or no longer
    surely non-null. A number or a date made directly from one, as in `TRY_CONVERT(int, RIGHT(code, 2))`, keeps its type.
    **Declaring the database's collation brings those claims back**: set `"collation"` in the config file, to what
    `SELECT DATABASEPROPERTYEX(DB_NAME(), 'Collation')` gives. Only a collation whose characters are wider keeps a length
    longer than before, since SQL Server's is
    ([decision 0243](decisions/0243-a-string-cut-by-characters-is-as-long-as-its-collation-allows.md)).
  - **A column that is only `NULL`** was read as an `int` through a derived table, a CTE or a `VALUES` list, so `ISNULL(d.n, 'abc')` over
    `(SELECT NULL AS n) AS d` was claimed an `int`, and generated code refused the row. It is now a `varchar(3)`, as SQL Server returns it. `ABS`, `ROUND` and the
    like of a `NULL` are now a `float`, and not an `int`. A module that uses such a column where SQL Server refuses a `NULL`, as in `SUM(d.n)`, is now said to be refused
    ([decision 0258](decisions/0258-a-column-that-is-only-null-is-the-null-literal-to-what-reads-it.md)).
  - **JSON text that may take another collation** was still read as JSON, and is now a string too. A parameter, a variable or an expression
    combined with a `varchar` column takes the column's collation, whose code page may turn a character into a quotation mark. It happens
    unless both are known to be of the database's collation, which a column read through a view, a derived table or a subquery isn't. Declare
    the parameter `nvarchar` to keep its characters and the JSON. For the same reason a CASE, IIF or COALESCE that the server folds to one
    string is of an unknown type where another result is a subquery and their lengths differ.
  - **A string without `N` in a `CHECK`, a filter or a `CASE`** was read as written, though SQL Server first converts it to the database's
    code page. `CHECK (mark IN ('Ω', 'ok'))` in a database of code page 1252 lets in `O` and refuses `Ω`, but the generated comment, and
    the union under `"values": "exact"`, named `Ω`; and a `CASE` over such a filter could be typed never null and be null. Now no set is
    claimed where the text may change. Text outside ASCII keeps its set only where the database's `collation` is known, its code page holds the
    text, and the column is `nvarchar` or of the same code page. Write `N'Ω'` to compare with the character itself.
  - **A JSON path or key without `N`** was read as written, though SQL Server converts it to the database's code page too: `'$."Ω"'` finds `O`
    under code page 1252, and `JSON_OBJECT('Ω': 1)` writes it. One with text outside ASCII now gives an unknown, or for `JSON_VALUE` and `OPENJSON`
    a plain type, and a parameter's JSON isn't inferred from it, unless the database's `collation` is known and its code page holds the text.
    Write `N'$."Ω"'`. A path in `OPENJSON … WITH` isn't converted, and is read as before.
  - **An XML method's path without `N`** was followed in the schema collection as written, though SQL Server converts it as it does a JSON path:
    `'(/r/Ω)[1]'` was typed never null where the collection requires `Ω`, and SQL Server read `O`. Where the code page isn't known to hold the
    text, nothing is taken from the collection now. Write `N'(/r/Ω)[1]'`.
  - **An XML method's name in another case**, as in `mis.Value('(/a)[1]', 'int')` over an `xml` column `mis`, was read as the method. SQL Server
    knows `value`, `query`, `exist` and `nodes` in lower case only, whatever the database's collation, and calls the function `Value` in the schema `mis`. The result now has that
    function's type. `t.mis.Value(…)` and `@x.Value(…)`, which SQL Server refuses, are unknown.
  - **An XML schema collection written without `N`**, by `CREATE` or `ALTER … ADD`, was read as written, though SQL Server converts it too: an
    enumeration of `Ω` gave `z.enum(["Ω", "ok"])` where SQL Server stores and returns `O`. Where the code page isn't known to hold the text, or
    its XML declaration names an encoding that may change the text, nothing is taken from it now, and a parameter typed by it doesn't
    fit a baseline, since its definition isn't known. Write `AS N'…'`.
  - **A literal continued on the next line**, with a backslash before the line break, held both. The server removes them, so its length, its set
    of values, and a description or a column's name written so, no longer have them.
- **A write to a table that the project only alters or drops** is warned of now ([HAR2101](diagnostics/HAR2101.md)). A database may have a trigger on it that the project doesn't show. Add the table's definition to
  the source folder, or acknowledge the warning.
- **`OUTPUT inserted.… INTO` on a table with an `INSTEAD OF` trigger** was typed as the stored row, though SQL Server gives the row the statement
  proposed: a `NOT NULL` column may be null, and a value may break its `CHECK`. Every column of `inserted` is now nullable there and keeps only its
  type, or for an `UPDATE` the columns it sets and those computed. `ISNULL` over one is nullable too, as SQL Server drops it; `COALESCE` of the column itself isn't. An identity read this way is 0, not the new row's number. Read the row
  from the table after the write to have its stored values
  ([decision 0246](decisions/0246-inserted-under-an-instead-of-trigger-is-the-row-proposed.md)).
- **A query over a CTE that gives one row at most**, such as one of a lookup by a whole key or of an aggregate, is known to, as the same query over a derived table was. The function still returns an
  array, and the Zod and Valibot modules refuse one of two rows, so a test double that gives more must give one. Where the CTE always has its row, a scalar subquery over it, a variable set from it or
  a `FOR JSON` result of it is no longer typed as null for want of a row.
- **A `SELECT` with no `FROM` whose columns are aggregates in scalar subqueries**, such as `SELECT (SELECT STRING_AGG(…) FROM …) AS names`, is known to give one row, or one at most where it has a `WHERE`,
  though an aggregate reads a row by another table's key or through a function. The function still returns an array, and the Zod and Valibot modules refuse one of two rows. A `FOR JSON` result of one with `WITHOUT_ARRAY_WRAPPER` is
  one object ([decision 0242](decisions/0242-a-scan-can-repeat-or-miss-a-row.md)).
- **A read of a temporary table or a table variable that one statement filled with one row at most**, such as one row of `VALUES`, an aggregate or a lookup by a whole key, is known to give one row
  at most. The function still returns an array, and the Zod and Valibot modules refuse one of two rows, so a test double that gives more must give one. `NOLOCK` and `READ UNCOMMITTED` no longer take a
  temporary table's or a table variable's keys away either. A join from such a table by another table's key
  gets the note [HAR2112](diagnostics/HAR2112.md), since a scan is all that keeps it from one row ([decision 0262](decisions/0262-a-body-s-own-table-filled-once-with-one-row-has-one-at-most.md)).
- **A procedure is executed by its name with every part bracketed**, `request.execute('[sales].[get_order]')`, so a procedure whose name
  holds a space, a quote, a hyphen or a semicolon can be called, where the driver refused every call. A test double that matches the name
  it is given sees the brackets ([decision 0222](decisions/0222-a-procedure-is-executed-by-its-name-with-every-part-bracketed.md)).
- **A string in the JSON of a parameter**, where haruspex infers it from the procedure, is refused by the Zod module when it is longer in UTF-16 code units
  than what reads it keeps, as a parameter of its own is and as the Valibot module does. Before, characters outside the Basic Multilingual Plane, such as
  emoji, counted once, so a string of them could be cut in the middle of one and stored
  ([decision 0181](decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md)).
- **A number or a boolean in the JSON of a parameter**, where haruspex infers it from the procedure, is refused when every read of it is as text
  too short for it, such as `1234567` or `true` where the procedure reads `varchar(3)`. Before, the server stored `123` or `tru`. The Zod and Valibot
  modules check both, the plain types and the JSON Schema only the boolean. Lengthen the column the procedure reads it as, or send
  a string that fits ([decision 0181](decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md)).
- **A string longer than one character in the JSON of a parameter**, where the procedure reads it with a column written with no length, as in
  `OPENJSON(@item) WITH (code varchar '$.code')`, is refused, and so is a number or a boolean of more than one character. SQL Server keeps one
  character there, so `"abc"` was accepted and `a` stored. Write the length the procedure needs, `varchar(10)`
  ([decision 0181](decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md)).
- **A list of plain values in the JSON of a parameter**, such as `[1,2]` or the `tags` of `{"name":"x","tags":["a","b"]}`, was refused where the
  procedure reads it with a column at `'$'`, as in `OPENJSON(@item, '$.tags') WITH (tag varchar(20) '$')`. Any object or array is accepted there
  now, and the other keys keep their types. Where another column of that `WITH` names a key, each item is a plain value or the object the named keys
  describe, which still refuses any other key. A list alone has no type for its elements, because haruspex doesn't describe what such a column reads: to give them one, declare the parameter's
  JSON under [`parameters`](configuration.md#json-a-parameter-takes-parameters). The generated comment on any JSON inferred for a parameter
  now says so ([decision 0181](decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md)).
- **A key read by itself in a parameter's JSON that the procedure also reads whole**, as `JSON_VALUE(@event, '$.kind')` beside `JSON_QUERY(@event)` or
  `OPENJSON(@event)`, was held to its own read, so a longer string or an object there was refused although the procedure returns or stores it. It is any JSON
  now, less what a read certain to run fails on, so its type is wider: code that takes the parameter's type may have to narrow it. To hold
  the key to a type of your own, declare the parameter's JSON under [`parameters`](configuration.md#json-a-parameter-takes-parameters)
  ([decision 0181](decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md)).
- **A list in a parameter's JSON that the procedure also counts or tests for a row**, as in `IF NOT EXISTS (SELECT NULL FROM OPENJSON(@lines)) RETURN`,
  took items of any JSON, so one with a string its column cuts, or with a misspelt key, was accepted. Its items are now held to the columns that read
  them, as they are without the test, and so is an object, which no longer takes a key no read names. A list tested by `JSON_QUERY(@order, '$.lines') IS NULL` is the same. Where the
  procedure reads `value` too, nothing changes ([decision 0181](decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md)).
- **With a baseline, a parameter whose JSON haruspex infers** was a plain string wherever a read of it had only moved to another line or been worded
  another way, so an edit elsewhere in the file could lose its type. It keeps the type now where both databases take the same JSON, so generated
  code takes an object there, or an array, and no longer a string of JSON: pass the value itself. A key that only one of the two lets be null
  still makes the parameter a string ([decision 0253](decisions/0253-each-key-of-a-parameter-s-json-lists-its-reads.md)).
- **`check --baseline` compares the type each key of a parameter's JSON is read into**, where before it named the procedure beside "fits" and left the types to be compared by hand. So a
  check that passed may fail ([HAR6026](diagnostics/HAR6026.md)), with a value that shows the loss: a time that `datetime2(0)` rounds where `datetime2(7)` kept it. A
  type that can't be shown to keep as much is a warning ([HAR6049](diagnostics/HAR6049.md),
  [decision 0185](decisions/0185-a-baseline-s-json-content-is-judged-by-a-witness.md)).
- **`check --baseline` compares the database's collation** where a parameter is `char` or `varchar`, or a `WITH` column reads a key of its JSON as one, and fails where the code page is another or a
  UTF-8 one now counts a limited length in bytes. An IR an older haruspex wrote gives no collation, so against one the check warns once that it isn't known
  ([decision 0254](decisions/0254-a-source-gives-its-collation-where-what-a-caller-sends-is-held-in-it.md)).
- **A number or a boolean at a key read as short text and as another type**, as `varchar(3)` and, in one branch, `int`, was taken whatever its length, and stored cut to `tru` or
  `1.0` where that branch didn't run. One that neither read keeps is refused now, in the generated function's types too for a boolean. A value that either keeps is
  accepted as before. To send a longer one, make the procedure's column long enough for it
  ([decision 0181](decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md)).
- **A null at a key that a strict `WITH` column of a `json` parameter reads**, as in `OPENJSON(@order) WITH (qty int 'strict $.qty')`, was taken, and the call then
  failed with error 13608. The key's type no longer allows null where that read is certain to run, and JSON declared to allow it is warned of (HAR2107). To let a caller send null, make the
  path lax, which gives NULL for it. A string parameter is as before, since the same column gives NULL there
  ([decision 0181](decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md)).
- **With a baseline, the count of unknowns** may be lower. An unknown inside a value that is unknown as a whole in the other database, or in the other of two
  objects at one path, was counted though the combined types have no such place. Where `check` prints or tests the count, expect the lower one: no unknown the types have is left out
  ([decision 0223](decisions/0223-an-unknown-is-counted-where-a-claim-in-the-output-rests-on-it.md)).
- **An array at a key that a `WITH` column of `vector(n)` reads**, as in `OPENJSON(@item) WITH (embedding vector(3))`, was refused, though SQL Server takes it.
  From a string parameter the key now takes an array of n numbers or a string. It refuses a number or a boolean, which the column fails on, unless the read may not run and another read keeps it.
  From a `json` parameter it takes any value, but SQL Server 2025 RTM-CU10 fails on the array: make the parameter `nvarchar(max)`, or convert what `JSON_QUERY` gives
  ([decision 0181](decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md)).
- **A union of objects in the JSON Schema** says what the Zod module says of the same union. An object declared to hold any key no longer
  refuses the keys its sibling lists, so a value refused before is accepted. Two variants whose nested objects differ are told apart there
  too, so a value of neither, with one's nested key and a value the key can't hold, was accepted before and is refused.
- **An object in a union beside a value that may hold any key**, such as a map from `JSON_OBJECTAGG`, JSON that nothing declares or an object
  declared to allow other keys, refuses a key it doesn't list, in the Zod and Valibot modules and the JSON Schema. Before, the Zod and Valibot
  modules took the other's value for the object's and dropped its keys. The value the server returns is accepted as before, and now keeps every key, except
  one more than an object below the top of a recursive type, which can still be lost.
  So too for objects inside tuples and the values of maps, which refuse the keys only their siblings list. If you add a key to such an object in the
  database, an application generated before the change refuses it: regenerate and deploy the application before the database change, or together with it
  ([decision 0239](decisions/0239-an-object-beside-one-of-any-keys-is-closed-there.md)).
- **A name written in another case than it is declared**, under a collation that tells case apart, or without its accent, under one that
  ignores accents, may be unknown now. The database may compare its names by another collation than its own, and most sources don't
  say. Give it as [`catalogCollation`](configuration.md#the-collation-of-the-databases-names-catalogcollation), or write the name
  as it is declared ([decision 0248](decisions/0248-a-name-is-claimed-only-where-each-catalog-collation-agrees.md)).
- **An object that a script defines in one case and changes in another**, as by `CREATE PROCEDURE dbo.Cafe` and then `ALTER PROCEDURE dbo.cafe`, is unknown now, unless haruspex knows that the
  database's names ignore case. Before, the second statement was taken to change the first's object, but where case counts it is about another. The same goes for a `CREATE OR ALTER`, and for a
  `CREATE` after a `DROP … IF EXISTS`, that names the object in another case ([decision 0119](decisions/0119-names-that-differ-only-in-case-are-an-error.md)).
  - **Where haruspex knows that case counts**, it is an error, and nothing is written ([HAR1002](diagnostics/HAR1002.md)). It knows that from a `collation` that counts case with a
    [`catalogCollation`](configuration.md#the-collation-of-the-databases-names-catalogcollation) of `DATABASE_DEFAULT`. From that `collation` alone it doesn't, and the object is unknown.
  - **Where a string that a script runs makes the second object**, as `IF OBJECT_ID('dbo.cafe') IS NULL EXEC ('CREATE PROCEDURE dbo.cafe …')` does, both are unknown and there is no error, even where case counts.
  - **A key that a script adds to a table in another case**, by `ALTER TABLE` or `CREATE UNIQUE INDEX`, isn't taken for the table's, so a query that looks a row up by it may have any number of rows.

  Write the name in one case throughout. If the database ignores case, giving its [`collation`](configuration.md#the-databases-collation-collation) is enough.
- **An object that a script renames or moves**, by `sp_rename`, `sp_changeobjectowner` or `ALTER SCHEMA … TRANSFER`, is unknown, and so is one
  declared under the name it is given. Before, both were claimed from their `CREATE`, which was wrong once the script had run. Write the change into
  the `CREATE`. Where the old name is in a variable, everything in the project is unknown: write it as a literal
  ([decision 0255](decisions/0255-what-a-script-renames-is-doubted-not-followed.md)).
- **An object that a script defines in a transaction** is unknown where nothing shows that the script commits it, as where the `COMMIT` is missing or is under a variable. Before, it was
  claimed from the script, though SQL Server rolls back what is open when the script's connection ends. A mask that `DROP MASKED` takes away in such a transaction stays. End the
  transaction with a `COMMIT` ([HAR2003](diagnostics/HAR2003.md), [decision 0264](decisions/0264-a-definition-counts-only-where-it-is-surely-committed.md)).
- **The parameters of a procedure that a script renames, moves, drops or alters after its `CREATE`** have no type, as its results already had none
  where another script altered it. The schemas take any value for them, and the function sends one as the type the driver picks for it. Before, both
  had the type in the `CREATE`, so a longer string could be cut with no error. Where such a procedure has an `OUTPUT` parameter without a default, it has no
  function, with a warning ([HAR5206](diagnostics/HAR5206.md)). With a baseline, they have none where a script changes the procedure in either database, and where it is only one
  of the two a warning says which ([HAR6048](diagnostics/HAR6048.md)). `check` with a baseline then fails on the procedure
  ([HAR6026](diagnostics/HAR6026.md)). Write the change into the `CREATE`; where only the baseline's script makes it there is nothing to write. The check fails until a release
  without such a script is the baseline
  ([decision 0261](decisions/0261-a-changed-procedure-s-parameters-have-no-type.md)).
- **A query file's parameter passed to a procedure or a function that a script changes after its `CREATE`** takes no type from it. Before, it took the
  type in the `CREATE`. Where nothing else in the file decides the type, `generate` with the `mssql` output stops with
  [HAR5202](diagnostics/HAR5202.md) and writes nothing. Write the change into the `CREATE`, or declare the type in the query file, on a line of its own:

  ```sql
  -- @param @height nvarchar(20)
  ```

  With a baseline, a query file passed to a procedure or a function changed in only one of the two databases is left out of the module, the rest is written and `generate` exits 1
  ([HAR6033](diagnostics/HAR6033.md)) until the file has that line, which settles it for both. That is so without the `mssql` output too, where it exited 0. A changed procedure's own
  parameters only give a warning, since no line in the project can give them a type; a query's text can't be sent without one.

  The same holds for one passed to a table-valued function of another database, or written without its schema where two schemas have a function of that name
  ([decision 0261](decisions/0261-a-changed-procedure-s-parameters-have-no-type.md)).
- **The columns of `WITH RESULT SETS (AS OBJECT …)` and `OPENXML … WITH` a table's name, and a table read from another database's project**, are unknown where a script or a body of
  the table's own project alters its columns by `ALTER TABLE`, renames it or changes it otherwise. Before, all were claimed from its `CREATE`. Write
  the change into the `CREATE`. An `ALTER TABLE` that adds a check or a key leaves the claims as they were
  ([decision 0255](decisions/0255-what-a-script-renames-is-doubted-not-followed.md)).
- **A constraint, key, column, table or module that a script disables, masks, changes or drops by another spelling** (a space at the
  end, or an accent or a case the database's collation may ignore) loses the claim that rested on it. The script was taken for one
  about nothing.
- **A key named `constructor` or `prototype`** in a map, any JSON or an object declared to allow other keys is kept and checked by the Valibot
  module, as the Zod module does. Before, it was dropped without a check, so a map of numbers was accepted with text at such a key, and is refused now.
- **A key of JSON that may be absent, named as a member every object inherits**, such as `constructor` or `valueOf`, stops the run, and nothing is
  written. So does one that only some objects of a union have. The Zod and Valibot modules refused every value without the key before. So does one in a
  union whose value haruspex can't check, since another object of the union was given back with a function at the key. Name it otherwise, or have
  it always written ([HAR5011](diagnostics/HAR5011.md)).
- **A recursive type with a null inside a map, an array, a tuple or a union**, such as an array of itself from `JSON_ARRAYAGG` with
  `NULL ON NULL`, has a Zod module that compiles. Before, TypeScript refused it (TS7023). It takes the same values as before, and the null is
  written `z.union([…, z.null()])`.
- **A procedure named `record` or `set`**, whose type then has the name of one of TypeScript's own, no longer stops a Zod or Valibot module that sends JSON, or a Valibot module with a recursive
  map, from compiling (TS2315).
- **An imported schema named as a recursive type with "Fields" after it**, such as `import { ComponentsNodeFields }` beside a type `ComponentsNode` that
  holds itself, is refused where the Valibot module is emitted, and nothing is written. That module did not compile before (TS2440). Import it under another
  name ([HAR5004](diagnostics/HAR5004.md)).
- **A file of SQL that isn't UTF-8**, or UTF-16 or UTF-32 with its byte order mark, is an error naming the file, the line and the column. Before, each character that didn't decode was
  read as U+FFFD without a word, so a column's name, a `CHECK`'s value or a query file's text could be wrong in the generated code. An
  accented letter in a comment is enough. One run names every such file, and the error's page says how to convert many at once
  ([HAR1020](diagnostics/HAR1020.md), [decision 0244](decisions/0244-a-file-of-sql-is-decoded-strictly.md)). A file that holds a NUL character is refused
  too, and so is a DACPAC whose deployment script is in another encoding ([HAR1005](diagnostics/HAR1005.md)).
- **A procedure whose `UPDATE` or `MERGE` sets a property of a column**, such as `SET g.STSrid = 1, h.STSrid = 2` on two `geometry` columns, was taken to set one column twice, which SQL Server
  refuses. It listed no result sets, or had unknown ones, and now has the ones it returns. The other way round, one that does set a column twice, by its property (`SET g = NULL, g.STSrid = 2`) or by `.WRITE` or
  `.modify` beside another write of it, had results though no call of it succeeds. Now they are unknown, or for a temporary table the paths
  through that write list none. A list that also holds a name the server refuses for another reason, such as `SET a = 1, a = 2, n.b = 1` where `n` is no source, isn't checked any more, so its procedure has results
  again, though SQL Server still refuses it. `check` reports each such procedure once, until `generate` is run, and keeps failing where the results are unknown until the `SET` is put right
  ([decision 0227](decisions/0227-a-compound-assignment-to-a-column-is-its-operation-stored-in-the-column.md)).
- **A statement that fails whenever it runs**, such as `CREATE TABLE #d (a int, a int)` in a procedure, is warned of, with the error and which calls fail. Nothing generated changes, and neither does
  an exit code ([HAR2113](diagnostics/HAR2113.md)).
- **A variable set beside a column of a type that never fits it**, `UPDATE … SET @v = c = e` where one of the two is `json`, `vector`, `xml`, `sql_variant` or a CLR type and the other isn't, or where both are vectors
  of different lengths, was not seen to be refused. For a table variable or a permanent table, SQL Server doesn't create the module, so its results are unknown now
  ([HAR2109](diagnostics/HAR2109.md)). For a temporary table, a call that reaches the write fails, so what follows it isn't listed any more ([HAR2113](diagnostics/HAR2113.md)). Declare the variable with the column's
  type ([decision 0227](decisions/0227-a-compound-assignment-to-a-column-is-its-operation-stored-in-the-column.md)).
- **SQL more than 25,000 levels deep**, such as a condition of that many `AND`s, and a chain of views, functions, procedures or triggers whose levels add up to more, is an error naming the file and the
  line, or the objects, with exit code 1. Before, haruspex crashed on it with no message, and on Windows at a few hundred to a few thousand levels. SQL below the limit that crashed there is read now. The limit is
  haruspex's own, and SQL Server may accept the SQL ([HAR1028](diagnostics/HAR1028.md), [decision 0274](decisions/0274-sql-that-is-too-deep-is-an-error.md)). A YAML document more than 64 arrays and objects deep is
  an error too, where a deep one crashed ([HAR3117](diagnostics/HAR3117.md)).
- **What follows `GO` on its line** must be a count, a comment or nothing. `GO x`, and in a folder `GO SELECT 1`, were accepted, a name after `GO` as a call of a procedure in the next batch, and are an error now, as
  both versions of `sqlcmd` report one. Move what follows to the next line. `GO;` is a separator as before, but in a folder's script it is an error in the few places where `sqlcmd` would have the server read `GO` as a name and
  deploy something else, such as after `SELECT 1` at the end of a procedure. Delete the `;`. `GO 0` is an error too, since one version runs the batch and the other doesn't. `GO 2`, which stopped the run, is read
  ([HAR1001](diagnostics/HAR1001.md), [decision 0259](decisions/0259-go-with-a-count-runs-its-batch-that-often.md)).
- **An object in `dbo` named as one of SQL Server's own**, such as a table `dbo.sysfiles` or a procedure `dbo.sp_who`, is warned of. SQL Server uses its own object by that name, so the types haruspex gave were of the
  wrong one. A procedure so named has no schemas and no function any more, and what reads or calls such an object is unknown, so `check` fails until the object is renamed or the results are declared. A procedure named `sp_…` in
  another schema than `dbo` is followed where it is called, which gives types that were unknown ([HAR1029](diagnostics/HAR1029.md),
  [decision 0290](decisions/0290-a-name-the-server-keeps-for-itself-is-never-the-project-s.md)).
- **A function of your own named like a built-in one that gives rows**, such as `dbo.string_split`, is read where SQL Server runs it: below the compatibility level that has the built-in one, 130 for `STRING_SPLIT` and
  `OPENJSON`, 160 for `GENERATE_SERIES`, and 170 for `REGEXP_MATCHES` and `REGEXP_SPLIT_TO_TABLE`. A call without a schema was given the built-in one's columns. At a level known to be lower it has your function's
  now. In a folder of scripts that gives no level it is unknown, and `check` fails on a procedure whose whole result becomes unknown. Declare [`compatibilityLevel`](configuration.md), or write the function with its schema
  (`dbo.[openjson](…)` for `openjson`). The same holds of a synonym, and of a script that renames an object to such a name. Where a declared level is lower and SQL Server finds no such function, though another schema has
  one, a view or inline function that calls it is now warned of ([HAR2109](diagnostics/HAR2109.md),
  [decision 0294](decisions/0294-a-built-in-rowset-function-s-name-is-the-project-s-below-its-level.md)).
- **A string literal with `COLLATE`**, such as `'open' COLLATE Latin1_General_BIN`, is typed, where it was unknown. So some columns go from unknown to a string, and what is built from such a literal has its own type,
  such as the `int` of a `LEN`. With `N` before it, the literal's value is known too, so its column is that string alone in TypeScript. A variable set to such a literal is no longer nullable. Code that treated the
  column as unknown, or tested the variable's column for null, may have a check to remove. A `varchar` literal beyond ASCII is still unknown
  ([decision 0300](decisions/0300-a-string-literal-with-collate-keeps-its-type.md)).
- **A procedure, function or trigger that uses a variable it doesn't declare**, such as `CREATE PROCEDURE dbo.p AS SELECT @total AS total`, was given a type, though SQL Server refuses to create it (137, or 1087 for a table
  variable). Now what reads it is unknown, with a warning ([HAR2109](diagnostics/HAR2109.md)). A variable read in the `DECLARE` that declares it, such as `DECLARE @a int = 1, @b int = @a`, is refused too. Declare it in a statement before
  ([decision 0296](decisions/0296-a-module-is-refused-for-the-error-sql-server-gives-first.md)).
- **A module that declares a variable as `text`, `ntext` or `image`**, such as `DECLARE @note text`, was given a type too, though SQL Server refuses to create it (2739). Now what reads it is unknown, with a warning
  ([HAR2109](diagnostics/HAR2109.md)). Declare it as `varchar(max)`, `nvarchar(max)` or `varbinary(max)`. A query file that declares one gets the warning as well.
- **An `UPDATE` or `MERGE` whose `SET` names a column of another source than what it writes**, such as `UPDATE i SET o.qty = 1 FROM dbo.item AS i JOIN dbo.stock AS o ON o.id = i.id`, was given a type, or said to be refused for the value
  (206), though SQL Server refuses to create the module for the name (4104). Now what reads it is unknown, with a warning ([HAR2109](diagnostics/HAR2109.md)). Name the target's own column.
- **A `MERGE` into a recursive CTE**, such as `WITH tree AS (SELECT id, parent FROM dbo.node UNION ALL SELECT n.id, n.parent FROM dbo.node AS n JOIN tree ON tree.id = n.parent) MERGE tree USING …`, was given a type, or said to be
  refused for a fault after it, though SQL Server refuses to create the module for the write (4417). Now what reads it is unknown, with a warning ([HAR2109](diagnostics/HAR2109.md)). Write to the table itself.
- **A binary that stores what it and a `datetime` or `smalldatetime` give**, such as `DECLARE @b varbinary(8), @when datetime; SET @b += @when`, was given a type, though SQL Server refuses to create the module (257). Now what
  reads it is unknown, with a warning ([HAR2109](diagnostics/HAR2109.md)). Convert the value with `CAST` or `CONVERT`.
- **A procedure with an error of its own over a view that lists string columns of two collations**, such as `SELECT CAST(1 AS date) AS d FROM dbo.names`, where `dbo.names` lists `first` and a `last` with a `COLLATE`, was given a type, though SQL
  Server refuses to create it (529). Now what reads it is unknown, with a warning ([HAR2109](diagnostics/HAR2109.md)). Correct the error it names.
- **A `MERGE` that reads a table with no row there**, such as `MERGE dbo.stock AS s USING dbo.delivery AS d ON d.id = s.id WHEN NOT MATCHED THEN INSERT (id, qty) VALUES (d.id, s.qty)`, or a `WHEN NOT MATCHED BY SOURCE` whose `SET` reads the source, was
  given a type, or said to be refused for a value's type (206), though SQL Server refuses to create the module for the name (4104). Now what reads it is unknown, with a warning ([HAR2109](diagnostics/HAR2109.md)). Read the table that has a row: the
  source in an `INSERT`, the target `BY SOURCE`.
- **A module that uses a `geography`, `geometry` or `hierarchyid` beside a string as no such value can be used**, such as `SELECT DISTINCT COALESCE(place, 'POINT(1 1)')`, was given a type, though SQL Server refuses to create
  it (421). So was one that uses what a method gives so, such as `ORDER BY place.STBuffer(1)` (249). Now what reads either is unknown, with a warning ([HAR2109](diagnostics/HAR2109.md)). Convert the value to a string first, with
  `place.STAsText()`. A query `FOR JSON … WITHOUT_ARRAY_WRAPPER` of such a value isn't warned of as several objects any more, since SQL Server refuses to write it (13604).
  Where the server checks such a document as it creates the module, in a subquery, a derived table, a CTE or a view, the module is warned of (HAR2109)
  ([decision 0301](decisions/0301-a-value-of-a-clr-type-keeps-its-type.md)).
- **A module that combines strings of two collations with a `text` or an `ntext`**, such as `SELECT DATALENGTH(COALESCE(note, title))`, where `note` is an `ntext` and `title` a string with another `COLLATE`, was given a type, though SQL
  Server refuses to create it (4189, or 457 for a `text`). So was one that casts a string made of two such strings to a `text` or an `ntext` (446, 4189). Now what reads it is unknown, with a warning ([HAR2109](diagnostics/HAR2109.md)). Give one of them the other's collation with `COLLATE`, or convert the `ntext` to
  `nvarchar(max)` with a `COLLATE` ([decision 0257](decisions/0257-strings-whose-collations-conflict-refuse-their-module.md)).
- **A warning that SQL Server refuses an object** no longer says "unless it finds another error first". The number in it is the error SQL Server gives for what the warning names, and if the object has other errors, SQL Server may report one of those
  first. A script that compares a warning's text sees the change; its code is the same ([decision 0305](decisions/0305-a-warning-s-number-is-the-error-of-what-it-names.md)).

A change to haruspex that asks something of you adds it to the row of the release that will carry it, so this table is
written with the code and not after it ([contributing](../CONTRIBUTING.md#writing)).
