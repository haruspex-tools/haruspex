# Plain types for teams that validate elsewhere

**Date:** 13 Dec 2026

**Decision.** When `"emit"` names `"types"`, haruspex writes a module of TypeScript types and nothing else,
`haruspex.types.ts`: a type for every named object type, every procedure's results and every procedure's parameters, under the
names the Zod module gives them. Each type is identical to the one Zod infers, but for the differences listed below. Nothing in
the module checks a value, sent or received, and its header says so. It is for a team that checks values with a tool
that reads types, or that checks nothing and wants what a procedure returns written down. No IR change.

- **Identical, not only compatible.** Types that accept each other's values can still hide an `unknown`, an optional key or a
  wider member, so `EmitCheckTests` compiles, for every type of every fixture, a comparison that holds only for identical types
  (`TypesEquality`). `TypesAgainstZodTests` plants each kind of wrong type and shows that the comparison fails.
- **`"mapping"` may stand on `"types"`**, since the helper works on types alone
  ([decision 0066](0066-a-mapper-accounts-for-every-key-of-a-generated-row.md)).
- **`"mssql"` may not**, and `"types"` without `"zod"` or `"valibot"` beside it is refused with HAR3012. A function refuses a value
  the server would change before it is sent ([decision 0054](0054-a-parameter-is-checked-against-its-declared-type.md)), and tells a
  result of another shape apart from the caller's fault
  ([decision 0056](0056-a-function-throws-three-kinds-of-failure.md)). Types are gone when the program runs, so it could do neither.
- **An object is an `interface`**, as typescript-eslint's `consistent-type-definitions` asks
  ([decision 0062](0062-generated-files-pass-typescript-eslint-s-strict-rules-with-no-disable-header.md)).

**Where a type differs from Zod's.**

| Thing | Zod's type | The plain type | Why |
|---|---|---|---|
| XML | a string with a brand ([decision 0133](0133-an-xml-value-is-a-kind-of-its-own-a-branded-string.md)) | `string` | only Zod's parse can make a branded value, so nobody could read or send one |
| A value set compared by canonical form ([decision 0043](0043-a-value-set-is-canonical-by-a-fold-observed-from-the-server.md)) | the union of its values | `string`, and a comment that lists the values | Zod's schema gives back the value the set lists; unchecked, the value is whatever case and spacing the column holds, so the union would be false |
| An object | takes part in an index signature | an interface, which isn't assignable to one such as `Record<string, unknown>` (TS2322) | the choice of `interface`; `{ ...row }` is assignable |

`TypesAgainstZodTests.The_stated_differences_from_zod_s_types_are_what_the_compiler_sees` pins all three. The comparison of every
fixture takes XML's brand, and no other, out of the Zod module, and reads a canonical set as one compared by the column's
collation.

**A type describes what arrives, not what a schema made of it.** Where a Zod schema changes a value on its way through, its type
is of the changed value, and nothing here changes one. So each thing the Zod emitter can write was gone through:

| In the Zod module | What the driver or `JSON.parse` gives | The plain type |
|---|---|---|
| A canonical set, read by `z.preprocess` | the string as the column holds it | `string`, the second difference above |
| XML's brand | a string | `string`, the first |
| JSON text in a column, checked as what it parses to | a string | `string`, with what it parses to in the comment |
| A date, a time or a binary value in JSON | a string | `string`, with its form in the comment |
| A `bigint` | a string in a row, a number in JSON | the same |
| A parameter's JSON or `vector`, which `.transform` makes text | nothing: it is sent | the value before it is made text, with a comment to send what `JSON.stringify` writes of it |
| A key the schema strips | the key | nothing is said of a key the type doesn't list |

The Zod emitter writes no default, coercion or trimming. What the generated functions make of a call, rather than a schema, the header
says: a JSON result is the parsed document, and null where there is no row; a result set the call didn't return is `[]`; several are a
tuple, or an object by name.

An `interface` has one more consequence, for haruspex rather than for its reader: two of one name in a module merge without an
error, where two `type`s fail to compile. So the tests check that a module gives each name once.

An override's `type` and `import` name a TypeScript type here, and a schema in the other two modules. The imported
file isn't read, so haruspex can't tell whether the name is exported as both. The compiler can, and refuses the module where it isn't.

**What a comment says.** A type can't hold a length, a range or a scale, and SQL Server changes some values outside one without an
error. A parameter's comment therefore says what its declared type holds and what may become of a value outside it. Each
sentence says only what holds however the caller binds the value: "may", where one way of binding is refused and another isn't.
Each rests on an observation, in `ParameterObservationTests` unless another class is named:

| The comment says | Observed by |
|---|---|
| A longer string may be cut short | `A_string_too_long_is_cut_short_without_an_error_when_sent_as_max`; refused at its declared length, `A_string_too_long_for_its_declared_length_is_refused_as_a_broken_stream` |
| An `nvarchar(n)` holds n UTF-16 code units | `Nvarchar_n_holds_n_utf16_code_units_whatever_the_characters` |
| A longer binary value may be cut short | `BinaryObservationTests.Converting_between_binary_types_cuts_or_pads_without_an_error_or_null_under_any_options` |
| A character the code page lacks may be replaced | `A_varchar_parameter_replaces_characters_its_code_page_lacks_without_an_error` |
| A decimal of more places may lose them | `A_decimal_of_more_places_is_rounded_without_an_error`, `Money_of_more_places_loses_them_without_an_error` |
| A fraction sent to a whole number may be dropped | `An_integer_parameter_drops_a_fraction_without_an_error` |
| A number holds a `bigint` exactly only up to 2^53 | `A_bigint_sent_as_a_number_past_2_to_the_53_is_already_rounded` |
| The text each date and time type reads | `An_iso_8601_string_converts_exactly_to_each_date_and_time_type` |
| A finer fraction of a second may be rounded | `A_fraction_finer_than_the_type_holds_is_rounded_without_an_error` |
| An offset may be dropped, or a missing one taken as zero | `An_offset_is_dropped_by_a_type_without_one_and_taken_as_zero_by_one_with_it` |
| XML that isn't well formed is refused | `XmlObservationTests` (error 9400) |

A column of a table-valued parameter's row says only what its type holds, since there a longer value fails the call (error 8037)
instead. A value in a parameter's JSON says the same, since what becomes of it is the procedure's to decide. A value read has no note of
its length or range, which leave its reader nothing to do.

A sentence about one variant of a union, or about an array's items, says so ("In one of its forms", "Each item"), since the type beside
it is of every variant: on `string | number`, a list of the string's values would otherwise be read as true of the number.

**No comment holds a tag.** Typia's documentation says it compiles tags such as `@maxLength` into checks. None of its verdicts has been
observed here, and a check that decides otherwise than SQL Server would refuse a value the database returns. A description from the
database has its `@` escaped for the same reason.

**Rejected.**

- *The types Zod's module exports, for everyone.* `import type` from `haruspex.zod.ts` runs no Zod, but compiling it needs Zod
  installed, and a tool that reads types would have to read through Zod's own.
- *A type checked only to accept the same values as Zod's*, as the Valibot module's are
  ([decision 0197](0197-a-valibot-module-beside-the-zod-one.md)). A field widened to `any` passes that.
- *Functions without checks over the types.* They would look like the checked ones, and return a result under a type nothing had
  held it to.
- *Branded types for lengths and ranges* (`string & { maxLength: 20 }`). Each caller would cast to make one, and a cast checks nothing.

**Why.** The types are the part of the Zod module that a team with its own validator can use, and until now it had to install Zod to
read them. Holding them identical to Zod's by test lets a project move between the two without changing a line that uses a type.
