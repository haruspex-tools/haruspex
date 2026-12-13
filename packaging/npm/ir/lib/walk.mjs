// The walks over types.

/** @type {typeof import("../api.d.mts").children} */
export const children = (type) => {
  if ("ref" in type) return [];
  switch (type.kind) {
    case "array":
      return [{ type: type.items, step: "item" }];
    case "tuple":
      return type.items.map((element, index) => ({ type: element.type, step: "element", index }));
    case "record":
      return [{ type: type.values, step: "value" }];
    case "union":
      return type.variants.map((variant, index) => ({ type: variant, step: "variant", index }));
    case "json-text":
      return type.content === undefined ? [] : [{ type: type.content, step: "content" }];
    default:
      return [];
  }
};

/** @type {typeof import("../api.d.mts").within} */
export const within = (type) => {
  const found = [];
  const pending = [type];
  for (let next = pending.pop(); next !== undefined; next = pending.pop()) {
    found.push(next);
    pending.push(...children(next).map((child) => child.type).reverse());
  }
  return found;
};

/** @type {typeof import("../api.d.mts").references} */
export const references = (type) => [...new Set(within(type).flatMap((node) => ("ref" in node ? [node.ref] : [])))];

/** @type {typeof import("../api.d.mts").typeNamed} */
export const typeNamed = (document, name) => {
  const type = Object.hasOwn(document.types, name) ? document.types[name] : undefined;
  if (type === undefined) throw new RangeError(`The document has no type named ${JSON.stringify(name)}.`);
  return type;
};
