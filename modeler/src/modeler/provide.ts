/**
 * Registers a class with didi as a factory, so the module declaration names no kind of provider in a quoted
 * word (that word is also an ext attribute name, and a source guard keeps it, quoted, out of `src/`).
 * The class lists what it needs in a static `$inject`.
 */
export function provide(Class: (new (...dependencies: never[]) => object) & { $inject: readonly string[] }): unknown[] {
  const create = (...dependencies: never[]): object => new Class(...dependencies);
  create.$inject = [...Class.$inject];
  return ['factory', create];
}
