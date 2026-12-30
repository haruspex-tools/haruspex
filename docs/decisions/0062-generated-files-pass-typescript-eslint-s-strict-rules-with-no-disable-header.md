# Generated files pass typescript-eslint's strict rules, with no disable header

**Date:** 17 Nov 2026

**Decision.** The modules haruspex writes pass ESLint's recommended rules, typescript-eslint's `strict` and `stylistic` sets,
and the two rules a team's config commonly adds to them: `method-signature-style`, so a type's functions are properties
(`request: () => sql.Request`), and `explicit-function-return-type`, so every helper says what it returns. They carry no
`/* eslint-disable */` header. The Zod modules, the functions and the mapping helper pass typescript-eslint's `strict-type-checked` and `stylistic-type-checked` sets too, in a
project whose `tsconfig.json` has `noUncheckedIndexedAccess` on. Without it TypeScript types an index as always there, and the sets refuse a helper that allows for one
that isn't. The tests lint every fixture's modules with exactly these rules, any warning failing.

The Valibot modules and the plain types aren't promised to pass the two type-checked sets. They write out the type of a union or of a recursive value, and the sets refuse a union with
a variant that adds nothing to it, such as `never` or a second one that comes to the same type, which the schema beside it has.

**Context.** A real application's trial of the npm preview, 17 Nov 2026, ran typescript-eslint's strict rules over the
generated files and found two kinds of error: methods in the `Queryable` and Standard Schema interfaces, and no return type
on the Zod module's helpers. The tests then held the files to the recommended rules alone.

**Alternatives.**
- *An `/* eslint-disable */` header.* It hides every rule, so a defect a linter would have caught in generated code goes
  unseen, by the team and by haruspex's own tests; and a config that reports unused directives
  (`reportUnusedDisableDirectives`) then reports the header itself. Teams that don't want to lint generated files already
  list them in their config's `ignores`.
- *Leave them to the team's ignore list.* Teams that lint everything they commit, as the trial's did, meet the errors first.
- *Zod, Valibot and mssql installed in the lint package*, for the type-checked sets, which need the project's types. The emit check's package has them already, at the
  versions the modules are compiled with, and the lint's `tsconfig.json` maps each name to it.

**Reason.** Each change makes the output no worse to read: a function property says the same as a method, and the return
types are short (`z.ZodString`, `string`, `(value: unknown) => unknown`). Under `strictFunctionTypes` a property's
parameters are checked more strictly than a method's, and neither interface's functions take a parameter an implementation
could narrow, so every pool, transaction and validator that fitted before still fits. Nothing generated asks a team to change
its linter.

**In the code:** `MssqlPrinter`'s prelude and `ZodPrinter`'s helpers; `tests/emit-lint/eslint.config.mjs`, run by
`EmitCheckTests`.
