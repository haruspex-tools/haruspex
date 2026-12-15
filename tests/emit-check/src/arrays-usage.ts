// What TypeScript lets a caller of EmitCheckTests' generated/arrays.* functions pass: a list whose item breaks a bound its type can't
// say, which arrays.mjs runs and the schema refuses; a list where the type is an object is refused here. tsc fails if any is wrong.
import * as valibot from '../generated/arrays.valibot-mssql'
import * as zod from '../generated/arrays.mssql'

export async function usage(db: zod.Queryable & valibot.Queryable): Promise<void> {
  await zod.addLines(db, { lines: [{ qty: 500 }] })
  await valibot.addLines(db, { lines: [{ qty: 500 }] })
  await valibot.addLines(db, { lines: { qty: 5 } })
  // @ts-expect-error A list of what a line isn't.
  await valibot.addLines(db, { lines: [{ qty: 'five' }] })
  // @ts-expect-error A list for a record.
  await valibot.addCounts(db, { counts: [1] })
}
