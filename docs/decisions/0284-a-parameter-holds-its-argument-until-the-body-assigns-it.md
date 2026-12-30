# A parameter holds its argument until the body assigns it

**Date:** 30 Dec 2026.

**Decision.** The body of a multi-statement function is walked with each parameter holding the call's argument, as a variable that has been given a value. An assignment replaces it: `SET`,
`SELECT @p =`, `FETCH INTO`, `UPDATE … SET @p =` or a compound one, on some paths or on all, as for a procedure's parameter. An inline function's parameter is its argument throughout, since such
a function has no statement to assign one.

**Context.** A call's argument was read wherever the body named the parameter, whatever the body had given it before. So of

```sql
CREATE FUNCTION dbo.f (@p int) RETURNS @r TABLE (v nvarchar(max) NULL) AS
BEGIN SET @p = NULL; INSERT @r VALUES ((SELECT @p AS a FOR JSON PATH, WITHOUT_ARRAY_WRAPPER)); RETURN; END;
```

`dbo.f(5)` was typed `{"a": number}`, and SQL Server gives `{}`. A parameter given other JSON was typed as the argument's, one given a value outside the argument's `CHECK` was held to it, and a
path into the new JSON was said never to find anything ([HAR2102](../diagnostics/HAR2102.md)). Procedures were right, since the walk holds their parameters. So were scalar functions, whose bodies
are read only where nothing assigns a parameter.

**Alternatives.**
- *Read the argument only where the body never assigns the parameter.* It keeps the argument in a cursor's query (below), but needs a second rule for what counts as an assignment, and claims
  less of a parameter assigned under a guard, `IF @p IS NULL SET @p = 7`.
- *Read a changed parameter as any value of its type.* True, and simpler, but a variable given the same value keeps what is known of it.

**Reason.** SQL Server treats a parameter as a variable that starts with a value. The walk already has rules for a variable on every path, and one rule for both can't disagree with itself.

**What it costs.** A cursor's query takes a parameter as it was when the cursor was declared, which the walk doesn't follow, so there it is any value of its type, or NULL, as a variable is. That is so
even where the body never changes the parameter, and the claim that is lost was true. A parameter given JSON text is any text of its type from there, as a procedure's is.

**A scalar function's lookup.** A function that looks a row up by a variable of its own may give its caller's row twice, so the query that calls it isn't held to one row
([decision 0242](0242-a-scan-can-repeat-or-miss-a-row.md)). A parameter the body assigns is now such a variable. Observed, the caller's row came twice where the body gave the parameter what a query found, by `SELECT @p = … FROM` or by `SET`
(`A_scalar_function_with_a_lookup_of_its_own_gives_the_callers_row_twice_whatever_it_is_given`). The same test saw it once in two forms, where the server used a seek: `SET @p = (SELECT … WHERE id = @p)`, since a `SET` whose own query reads
the parameter keeps the server from inlining the function, and a `SET` under `IF @p IS NULL`. Those lose the claim with the others, and so does a body that only tidies its parameter, `SET @p = ISNULL(@p, 0)`: the claim would rest on the plan
the server picks, which nothing promises.

**In the code:** `Walker.Walk`, `Typer.Variable` and `Cardinality.BodyLookedUp`; `AssignedParameterTests`, `AssignedParameterObservationTests` and `RepeatedLookupTests`.
