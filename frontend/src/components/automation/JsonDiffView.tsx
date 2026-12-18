import { useMemo, useState } from 'react';
import clsx from 'clsx';
import { useTranslation } from 'react-i18next';
import { diffLines, type DiffRow } from '@/lib/automationX';
import { Checkbox } from '@/components/ui/form';

const tone: Record<DiffRow['kind'], [string, string]> = {
  same: ['', ''],
  removed: ['bg-red-50 text-red-800', 'bg-slate-50'],
  added: ['bg-slate-50', 'bg-emerald-50 text-emerald-800'],
  changed: ['bg-amber-50 text-amber-900', 'bg-amber-50 text-amber-900'],
};

/** Side-by-side line diff of two JSON documents (already pretty-printed). */
export function JsonDiffView({ left, right, leftTitle, rightTitle }: { left: string; right: string; leftTitle: string; rightTitle: string }) {
  const { t } = useTranslation();
  const rows = useMemo(() => diffLines(left, right), [left, right]);
  const changes = rows.filter((r) => r.kind !== 'same').length;
  const [onlyChanges, setOnlyChanges] = useState(false);
  const shown = onlyChanges ? rows.filter((r) => r.kind !== 'same') : rows;
  return (
    <div data-testid="wf-diff">
      <div className="mb-2 flex items-center justify-between text-xs text-slate-600">
        <span>{changes === 0 ? t('automationX.versions.noDiff') : t('automationX.versions.diffCount', { count: changes })}</span>
        <Checkbox label={t('automationX.versions.onlyChanges')} checked={onlyChanges} onChange={(e) => setOnlyChanges(e.target.checked)} />
      </div>
      <div className="max-h-[480px] overflow-auto rounded-md border border-slate-200 font-mono text-[11px] leading-5">
        <table className="w-full table-fixed border-collapse">
          <thead className="sticky top-0 bg-slate-100 text-left font-sans text-xs text-slate-700">
            <tr><th className="w-10" /><th className="px-2 py-1">{leftTitle}</th><th className="w-10" /><th className="px-2 py-1">{rightTitle}</th></tr>
          </thead>
          <tbody>
            {shown.map((r, i) => (
              <tr key={i} data-kind={r.kind}>
                <td className="select-none border-r border-slate-100 px-1 text-right text-slate-400">{r.leftNo ?? ''}</td>
                <td className={clsx('whitespace-pre-wrap break-all px-2', tone[r.kind][0])}>{r.left ?? ''}</td>
                <td className="select-none border-x border-slate-100 px-1 text-right text-slate-400">{r.rightNo ?? ''}</td>
                <td className={clsx('whitespace-pre-wrap break-all px-2', tone[r.kind][1])}>{r.right ?? ''}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </div>
  );
}
