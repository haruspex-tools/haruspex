// The conformance kit: runs a backend over the rows SQL Server returned for haruspex's own fixtures, and over values that
// couldn't have been returned. What each part is for: conformance.d.mts.
import { pathKey } from "./lib/names.mjs";
import { readIr } from "./lib/read.mjs";
import { cases } from "./lib/cases.mjs";
import { excluded } from "./lib/excluded.mjs";
import { lost } from "./lib/lost.mjs";
import { handedOver, resultsOf, runsOf, textOf } from "./lib/views.mjs";

/** @typedef {import("./conformance.d.mts").ConformancePlace} Place */

/** @type {typeof import("./conformance.d.mts").conformance} */
export const conformance = async ({ view, load, cannotRefuse = () => undefined, only = () => true, print = console.log }) => {
  if (view !== "json" && view !== "mssql") throw new TypeError(`view is ${JSON.stringify(view)}, and must be "json" or "mssql".`);
  if (typeof load !== "function") throw new TypeError("load must be a function that gives a document's check.");

  /** @type {string[]} */
  const failures = [];
  /** @type {(Place & { reason: string })[]} */
  const notRefused = [];
  const counts = { procedures: 0, accepted: 0, refused: 0 };
  let observed = 0;
  let sent = 0;

  for (const { ir, rows } of cases) {
    const document = readIr(ir);
    const { procedure, runs } = runsOf(rows);
    if (!only(procedure)) continue;
    const object = document.objects.find(({ id }) => id === procedure);
    if (object?.results == null) throw new Error(`${procedure} has rows and no results in its IR: the package was made wrongly.`);
    counts.procedures++;

    /** @type {import("./conformance.d.mts").ConformanceBackend["check"]} */
    let check;
    try {
      const backend = await load(document, ir);
      if (typeof backend?.check !== "function") throw new TypeError("load gave no check function");
      check = backend.check.bind(backend);
    } catch (error) {
      failures.push(`${procedure}: load failed: ${said(error)}`);
      continue;
    }

    /** @type {Set<string>} */
    const seen = new Set();
    for (const { run, sets } of runs) {
      const results = resultsOf(object.results, sets, view);
      const { value, plain } = handedOver(results, view);
      observed++;
      const where = `${procedure}, run "${run}"`;
      const answer = await asked(check, procedure, value);
      if (answer.problem !== undefined) failures.push(`${where}: ${answer.problem}`);
      else if (answer.issues.length > 0) {
        const told = answer.issues.slice(0, 3).map((issue) => `\n    ${toldOf(issue, plain)}`);
        failures.push(`${where}: refused what SQL Server returned:${told.join("")}`);
      } else {
        const gone = lost(plain, answer.value);
        if (gone.length > 0) failures.push(`${where}: accepted what SQL Server returned, and handed back something else:${gone.slice(0, 3).map((what) => `\n    ${what}`).join("")}`);
        else counts.accepted++;
      }

      for (const { results: changed, ...place } of excluded(document, object.results, results, view, seen)) {
        sent++;
        const { value: wrong } = handedOver(changed, view);
        const said = await asked(check, procedure, wrong);
        const at = `${procedure} ${place.path}`;
        const what = place.claim === "never-null" ? "a null where the IR says never null" : "no key where the IR says the key is always there";
        if (said.problem !== undefined) failures.push(`${at}: given ${what}, ${said.problem}`);
        else if (said.issues.length > 0) counts.refused++;
        else {
          const reason = cannotRefuse({ object: procedure, ...place });
          if (typeof reason === "string" && reason.trim() !== "") notRefused.push({ object: procedure, ...place, reason });
          else failures.push(`${at}: accepted ${what}`);
        }
      }
    }
  }

  if (observed === 0) failures.push("No run was checked, so nothing is known of the backend.");
  if (sent > 0 && counts.refused === 0) failures.push(`Not one of ${sent} values the IR excludes was refused, so the backend checks nothing the kit can see.`);
  const passed = failures.length === 0;
  const text = written({ passed, failures, notRefused, counts, observed, sent });
  print(text);
  return { passed, failures, notRefused, ...counts, text };
};

/**
 * A check's answer, waited for, or what is wrong with it: one that can't be read as a yes or a no is neither.
 * @param {import("./conformance.d.mts").ConformanceBackend["check"]} check
 * @param {string} procedure
 * @param {unknown} value
 * @returns {Promise<{ problem: string, issues?: undefined, value?: undefined } | { problem?: undefined, issues: readonly unknown[], value: unknown }>}
 */
async function asked(check, procedure, value) {
  /** @type {unknown} */
  let answer;
  try {
    answer = await check(procedure, value);
  } catch (error) {
    return { problem: `check threw: ${said(error)}` };
  }
  if (typeof answer !== "object" || answer === null) return { problem: `check answered ${short(answer)}, which is not { issues, value }` };
  const { issues = [], value: kept } = /** @type {{ issues?: unknown, value?: unknown }} */ (answer);
  if (!Array.isArray(issues)) return { problem: "check answered with issues that are not a list" };
  if (issues.length === 0 && !("value" in answer)) return { problem: "check found no issue and answered with no value" };
  return { issues, value: kept };
}

/** @param {unknown} error */
const said = (error) => (error instanceof Error ? `${error.name}: ${error.message}` : short(error));

/**
 * An issue with the value it is about, found by its path, whose steps are keys or, as Standard Schema allows, objects that hold one.
 * @param {unknown} issue
 * @param {unknown} value
 */
function toldOf(issue, value) {
  const { message, path } = /** @type {{ message?: unknown, path?: unknown }} */ (typeof issue === "object" && issue !== null ? issue : { message: issue });
  const steps = Array.isArray(path) ? path.map((step) => (typeof step === "object" && step !== null ? step.key : step)) : [];
  const got = steps.reduce((at, key) => (at === null || at === undefined ? at : at[key]), /** @type {any} */ (value));
  const at = steps.map((step) => (typeof step === "number" ? `[${step}]` : pathKey(String(step)))).join("");
  return `${at === "" ? "the whole value" : at}: ${typeof message === "string" ? message : short(message)} (got ${short(got)})`;
}

/** A value on one line, cut short. @param {unknown} value */
function short(value) {
  let text;
  try {
    text = textOf(value) ?? String(value);
  } catch {
    text = String(value);
  }
  return text.length > 200 ? `${text.slice(0, 200)}…` : text;
}

/** @param {{ passed: boolean, failures: readonly string[], notRefused: readonly (Place & { reason: string })[], counts: { procedures: number, accepted: number, refused: number }, observed: number, sent: number }} report */
function written({ passed, failures, notRefused, counts, observed, sent }) {
  const lines = [
    `${passed ? "Passed" : "Failed"}: ${counts.procedures} procedures.`,
    `  ${counts.accepted} of ${observed} runs' results accepted, with every key kept.`,
    `  ${counts.refused} of ${sent} values the IR excludes refused.`,
  ];
  if (notRefused.length > 0) {
    lines.push(`  ${notRefused.length} more accepted, which the backend says it can't refuse:`);
    for (const reason of new Set(notRefused.map((place) => place.reason))) {
      const places = notRefused.filter((place) => place.reason === reason);
      lines.push(`    ${reason} (${places.length})`, ...places.map(({ object, path, claim }) => `      ${object} ${path}: ${claim}`));
    }
  }
  // After the long list, so that a pass ends with what it doesn't show.
  lines.push("Not checked: whether the backend refuses a value outside a bound, a length, a number of digits or items, a value set or a type.");
  if (failures.length > 0) lines.push(`${failures.length} failures:`, ...failures.map((failure) => `  ${failure}`));
  return lines.join("\n");
}
