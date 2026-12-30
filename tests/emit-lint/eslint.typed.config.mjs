// typescript-eslint's strict and stylistic sets with type information, as a project that lints with types applies them to the files it
// commits, over the Zod modules, the functions and the mapping helper. The types of zod and mssql are read from the emit check's packages
// (tsconfig.json). No rule is turned off. The Valibot modules and the plain types are left out, since the rules on unions refuse types they
// write out (decision 0062).
import { defineConfig } from 'eslint/config'
import tseslint from 'typescript-eslint'

export default defineConfig({ ignores: ['generated/**/*.valibot.ts', 'generated/**/*.types.ts'] }, tseslint.configs.strictTypeChecked, tseslint.configs.stylisticTypeChecked, {
  languageOptions: { parserOptions: { projectService: true, tsconfigRootDir: import.meta.dirname } },
})
