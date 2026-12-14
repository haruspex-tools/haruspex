// Type-level checks on the functions of EmitCheckTests.LeftOut (generated/left-out.mssql.ts), whose OUTPUT parameters with a default
// the mssql driver can't receive: TypeScript refuses a value for one, and what comes back doesn't claim it. tsc fails if any is
// wrong, with exactOptionalPropertyTypes (tsconfig.json) and without it (tsconfig.optional.json). The same calls, untyped, run in left-out.mjs.
import * as valibot from '../generated/left-out.valibot-mssql'
import { ListKitesParamsSchema, type ListKites, type ListKitesParams } from '../generated/left-out.zod'
import { countKites, listKites, whereNext, type Queryable } from '../generated/left-out.mssql'

export async function usage(db: Queryable, whole: ListKitesParams): Promise<void> {
  // Its one result is the result itself, as if the procedure had no OUTPUT parameter.
  const kites: ListKites = await listKites(db, { colour: 'red' })

  // Every parameter left out, so the parameters' object may be too.
  await whereNext(db)
  await whereNext(db, {})

  // @ts-expect-error A value.
  await listKites(db, { colour: 'red', log: '<a/>' })
  // @ts-expect-error A NULL, which the driver fails to send too.
  await listKites(db, { colour: 'red', log: null })
  // @ts-expect-error A value of a type haruspex doesn't know.
  await whereNext(db, { spot: 'POINT(1 1)' })
  // @ts-expect-error The same function over Valibot's schemas.
  await valibot.listKites(db, { colour: 'red', log: '<a/>' })

  // A variable that holds one, whose extra property a type without it would let through.
  const given = { colour: 'red', log: '<a/>' }
  // @ts-expect-error
  await listKites(db, given)
  const plain = { colour: 'red' }
  await listKites(db, plain)

  // What the schema's parse returns may hold one, so its other properties are passed; so is a type without the property.
  // @ts-expect-error
  await listKites(db, ListKitesParamsSchema.parse({ colour: 'red' }))
  const { log, ...rest } = whole
  await listKites(db, rest)
  const without: Omit<ListKitesParams, 'log'> = whole
  await listKites(db, without)

  // The other OUTPUT parameters come back, and those left out aren't there to read.
  const { output } = await countKites(db, { colour: 'red' })
  const n: number | null = output.n
  const spare: number | null | undefined = output.spare
  // @ts-expect-error
  const logged: unknown = output.log
  // @ts-expect-error
  const seen: unknown = output['last_seen#']

  void [kites, log, n, spare, logged, seen]
}
