/** @type {typeof import("../api.d.mts").IrFormatError} */
export const IrFormatError = class IrFormatError extends Error {
  /**
   * @param {string} path
   * @param {string} problem
   */
  constructor(path, problem) {
    super(`${path} ${problem}`);
    this.name = "IrFormatError";
    this.path = path;
  }
};
