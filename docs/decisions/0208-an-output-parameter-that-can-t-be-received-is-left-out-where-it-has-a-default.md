# An OUTPUT parameter that can't be received is left out where it has a default

**Date:** 14 Dec 2026

**Decision.** Where no type of the mssql driver is known to receive an `OUTPUT` parameter (`xml`, `json`, or a type haruspex doesn't know) and the
parameter has a default, the procedure's generated function leaves the parameter out. The function's type takes no value for it, a value that reaches it anyway is a
`ParameterError` before the connection is touched, nothing is bound, and nothing the function returns claims to hold it.
[HAR5206](../diagnostics/HAR5206.md) warns of each one. Without a default, the procedure still has no function.

```ts
listKites(db: Queryable, params: types.ListKitesParams & { log?: never }): Promise<types.ListKites>
```

**Context.** One such parameter cost a procedure its whole function, though a call that leaves it out runs. Observed on 14 Dec 2026 with mssql 12.7.14 on SQL Server 2025
RTM-CU10, for `xml`, `json`, `sql_variant` and an alias of it, `hierarchyid`, `geography`, `geometry`, `text` and `ntext`, with a default that fits the type: the result sets, the other
`OUTPUT` parameters and the return code all come back
(`OutputParameterTests.Every_type_the_driver_can_t_receive_may_be_left_out_where_it_has_a_default`). A call that gives an `xml` or `json` one fails, NULL included.

**What follows from it.**

- **A NULL is refused too.** The driver has to declare a type for it, which fails the call as a value does. `undefined` is leaving it out, as for every parameter.
- **What the schema's `parse` returns doesn't compile as the argument**, since its type may hold the parameter. The function's comment says to pass the other properties.
- **The shape is that of a procedure without the parameter.** Where it was the only `OUTPUT` one, one result set is returned itself
  ([decision 0060](0060-a-call-returns-its-one-result-itself.md)). So a procedure that gains such a parameter changes none of its callers.
- **The warning doesn't promise that the call works.** The server takes a default that doesn't fit its type (`@log xml = N'<a>'`), and a body that refuses the default, and
  fails each call that uses it, with its own error
  (`A_default_that_can_t_be_used_fails_the_call_that_leaves_the_parameter_out_with_the_server_s_error`). The IR says that there is a default, not which. Any caller of the procedure
  meets the same error, and so does a function that leaves out a parameter of another type.

**The schemas still describe the parameter.** They and the IR say what the procedure takes, and another driver may receive it. Only the functions are written for this one. The comment on such a parameter, in the
plain types too, says that what it holds comes back only through a driver that can receive it, where any other parameter's says that it comes back, and of one with a default, that it does only when it is given a value.

**Alternatives.**

- *No function*, as before. It loses a working call for a value few callers want.
- *Keep the parameter in the type, with a comment that says to leave it out*, as `json`'s was. The call that doesn't read the comment fails at run time.
- *Take the key out of the type, and no more* (TypeScript's `Omit<…, 'log'>`). TypeScript then takes a variable that holds it, whose value would be dropped without a word.
- *Leave it out of the schemas.* They would say the procedure has no such parameter, which is false, and a module's schemas would depend on which other files are written.
- *Return `{ result, output }` with an empty `output`.* A key that is always empty says nothing.
- *Run the procedure in a batch that converts the value.* Rejected for dates in [decision 0207](0207-a-date-or-time-output-parameter-is-bound-as-its-own-type.md), for reasons that hold here.

**Reason.** The function offers exactly what works through the driver, and says what it doesn't.

**In the code:** `FunctionPlanner.IsNotReceived`, `MssqlFunction.LeftOut` and `MssqlPrinter`; `tests/emit-check/src/left-out-usage.ts` holds what TypeScript refuses.
