// What a caller receives that the document doesn't hold: a row keyed by column name, and how many items an array result has.

/** @typedef {import("../api.d.mts").IrRowField} IrRowField */

/** @type {typeof import("../api.d.mts").rowFields} */
export const rowFields = (type) => {
  const unnamed = type.fields.filter((field) => field.unnamed === true);
  const first = unnamed[0];
  return type.fields.flatMap((field) => {
    if (field.name !== undefined) return [/** @type {IrRowField} */ (field)];
    return field === first ? [keyed(unnamed, first)] : [];
  });
};

/**
 * The one field the columns without a name arrive as, under the key "".
 * @param {readonly import("../types.d.mts").IrField[]} columns
 * @param {import("../types.d.mts").IrField} first
 * @returns {IrRowField}
 */
function keyed(columns, first) {
  if (columns.length === 1) {
    const { unnamed: _, ...column } = first;
    return { ...column, name: "" };
  }
  const { presence } = first;
  if (first.nullable) return { name: "", type: { kind: "unknown", reason: "unnamed-column" }, presence, nullable: false };
  const items = columns.map(({ type, nullable, nullableBecause }) =>
    nullable ? { type, nullable, nullableBecause } : { type, nullable: /** @type {const} */ (false) },
  );
  return { name: "", type: { kind: "tuple", items }, presence, nullable: false };
}

/** @type {typeof import("../api.d.mts").fewestItems} */
export const fewestItems = ({ type, encoding, cardinality, mayBeAbsent, mayBeMissing }) => {
  if ("ref" in type || type.kind !== "array") return null;
  // FOR JSON over no rows returns no row, which is read as null and not as [].
  const ofRows = encoding === "json" || (cardinality === "one" && !mayBeAbsent && !mayBeMissing);
  return ofRows ? Math.max(type.minItems ?? 1, 1) : (type.minItems ?? null);
};

/** @type {typeof import("../api.d.mts").mostItems} */
export const mostItems = ({ type, cardinality }) => {
  if ("ref" in type || type.kind !== "array") return null;
  return cardinality === "many" ? (type.maxItems ?? null) : Math.min(type.maxItems ?? 1, 1);
};
