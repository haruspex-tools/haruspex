/**
 * Every procedure of haruspex's fixtures with a recorded run: its IR file's text, and its rows' (tests/fixtures/README.md says what
 * they hold). The module is written when the package is packed (packaging/npm/packages.mjs), so a clone doesn't hold it.
 */
export declare const cases: readonly { readonly ir: string; readonly rows: string }[];
