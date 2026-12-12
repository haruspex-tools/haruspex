// The application's own schema that tests/fixtures/shop/haruspex.json imports as '@shop/types', as a project that emits
// "valibot" writes it: a Valibot schema, since the generated Valibot module uses it as it is. EmitCheckTests compiles the shop's
// Valibot module against it under '@shop/valibot-types' (mapped in tsconfig.json), beside the Zod one.
import * as v from 'valibot'

export const ProductAttributesSchema = v.pipe(
  v.string(),
  v.transform((text) => JSON.parse(text) as unknown),
  v.object({ colour: v.optional(v.string()), weightGrams: v.optional(v.number()) }),
)
