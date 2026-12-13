// The application's own type and schema that tests/fixtures/shop/haruspex.json imports as '@shop/types', as a project that emits
// "types" and "zod" together writes them: one name for both, since the generated Zod module imports it as a schema and the module
// of plain types as a type. The value is the JSON text as the driver hands it over. EmitCheckTests compiles the shop's and the
// market's plain types against it under '@shop/plain-types' (mapped in tsconfig.json).
import { z } from 'zod'

export const ProductAttributesSchema = z.string()
export type ProductAttributesSchema = z.infer<typeof ProductAttributesSchema>
