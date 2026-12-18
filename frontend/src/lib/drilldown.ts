/** Dashboard drill-down: list pages read their initial filters from the URL query (?status=NEW&statusGroup=SLA_OVERDUE...). */

/** Builds `path?key=value` skipping empty values. */
export function drillLink(path: string, params: Record<string, string | number | null | undefined>): string {
  const q = new URLSearchParams();
  for (const [k, v] of Object.entries(params)) if (v !== null && v !== undefined && v !== '') q.set(k, String(v));
  const s = q.toString();
  return s ? `${path}?${s}` : path;
}

/** Initial list filters from a query string: only the allowed keys; `fallback` when none of them is present. */
export function filtersFromSearch(search: string, keys: readonly string[], fallback: Record<string, string> = {}): Record<string, string> {
  const sp = new URLSearchParams(search);
  const out: Record<string, string> = {};
  for (const k of keys) { const v = sp.get(k); if (v) out[k] = v; }
  return Object.keys(out).length ? out : fallback;
}
