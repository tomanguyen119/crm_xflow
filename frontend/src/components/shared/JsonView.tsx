export function prettyJson(value: unknown): string {
  if (value === null || value === undefined || value === '') return '';
  if (typeof value === 'string') {
    try {
      return JSON.stringify(JSON.parse(value), null, 2);
    } catch {
      return value;
    }
  }
  return JSON.stringify(value, null, 2);
}

export function JsonView({ value, className = 'max-h-80' }: { value: unknown; className?: string }) {
  const text = prettyJson(value);
  if (!text) return <span className="text-slate-400">—</span>;
  return <pre className={`overflow-auto rounded-md bg-slate-900 p-3 font-mono text-xs leading-relaxed text-slate-100 ${className}`}>{text}</pre>;
}
