// Not checked, or checked more loosely than the IR claims:
// - A key that a type doesn't list is let through, as a later version of the database may add one.
// - GetPlantWaterLogItem.watered_at: datetime (local), checked only as a string.
// - GetPlantWaterLogItem.litres: its exclusive bound is checked as an inclusive one.
// - GetPlantWaterLogItem.litres: that it has at most 5 digits, 2 of them after the point, isn't checked.
// - GetPlantRow.kind: its value set isn't checked, since a value may arrive written another way (collation).
// - ListPlantsResult1: a rowset, whose values arrive as the driver makes them, so it has no function.
// - ThirstyPlantsResult1: a rowset, whose values arrive as the driver makes them, so it has no function.

const isObject = (value) => typeof value === "object" && value !== null && !Array.isArray(value);

export const isGetPlantWaterLogItem = (value) =>
  isObject(value) &&
  (Object.hasOwn(value, "watered_at") && typeof value["watered_at"] === "string") &&
  (Object.hasOwn(value, "litres") && (typeof value["litres"] === "number" && value["litres"] >= 0 && value["litres"] <= 999.99));

export const isGetPlantRow = (value) =>
  isObject(value) &&
  (Object.hasOwn(value, "id") && (typeof value["id"] === "number" && value["id"] >= -2147483648 && value["id"] <= 2147483647 && Number.isInteger(value["id"]))) &&
  (Object.hasOwn(value, "name") && (typeof value["name"] === "string" && value["name"].length <= 60)) &&
  (Object.hasOwn(value, "kind") && (typeof value["kind"] === "string" && value["kind"].length <= 10)) &&
  (!Object.hasOwn(value, "water_log") || (Array.isArray(value["water_log"]) && value["water_log"].length >= 1 && value["water_log"].every((item) => isGetPlantWaterLogItem(item))));

export const isGetPlantResult1 = (value) =>
  (value === null || isGetPlantRow(value));
