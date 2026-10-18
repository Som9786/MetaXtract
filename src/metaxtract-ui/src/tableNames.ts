import type { AvailableTables } from './api';

/**
 * Matches typed or pasted names to available tables like the backend does: schema.table, or a bare table
 * name when only one schema has it (case-insensitive; [brackets] and "quotes" allowed).
 */
export function matchTableNames(text: string, tables: AvailableTables['tables']): { matched: string[]; unmatched: string[] } {
  const matched: string[] = [];
  const unmatched: string[] = [];
  for (const raw of text.split(/[\n,;\t]+/).map((s) => s.trim().replace(/^[["]+|[\]"]+$/g, '')).filter(Boolean)) {
    const name = raw.replace('].[', '.').replace('"."', '.').toLowerCase();
    const exact = tables.filter((t) => t.fullName.toLowerCase() === name);
    const found = exact.length ? exact : tables.filter((t) => t.name.toLowerCase() === name);
    if (found.length === 1) {
      if (!matched.includes(found[0].fullName)) matched.push(found[0].fullName);
    } else unmatched.push(found.length > 1 ? `${raw} (in ${found.length} schemas)` : raw);
  }
  return { matched, unmatched };
}
