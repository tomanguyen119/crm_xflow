import { tx } from '@/lib/i18n-helpers';
import { codeKey, toggle } from '@/lib/integrationX';

/** Checkbox list of dotted codes (API scopes or outbound event types) with translated label + description. */
export function CodeChecklist({ codes, value, onChange, kind, disabled }: {
  codes: readonly string[]; value: string[]; onChange: (v: string[]) => void; kind: 'scopes' | 'events'; disabled?: boolean;
}) {
  return (
    <div className="grid grid-cols-1 gap-2 sm:grid-cols-2">
      {codes.map((code) => (
        <label key={code} className="flex cursor-pointer items-start gap-2 rounded-md border border-slate-200 p-2 text-sm hover:bg-slate-50">
          <input type="checkbox" className="mt-0.5 h-4 w-4 rounded border-slate-300 text-brand-700" disabled={disabled}
            checked={value.includes(code)} onChange={() => onChange(toggle(value, code))} aria-label={code} />
          <span>
            <span className="block font-medium text-slate-800">{tx(`integrationX.${kind}.${codeKey(code)}`, { defaultValue: code })}</span>
            <code className="text-xs text-slate-500">{code}</code>
          </span>
        </label>
      ))}
    </div>
  );
}
