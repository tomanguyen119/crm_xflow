import { Plus, Trash2 } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { formatMoney } from '@/lib/format';
import { percentSum, splitByPercent } from '@/lib/quotation';
import { Button } from '@/components/ui/Button';
import { Input } from '@/components/ui/form';

export interface Installment { name: string; percent: number | ''; dueDate: string; condition: string; isDeploymentTrigger: boolean }

export const newInstallment = (name: string, percent: number | ''): Installment => ({ name, percent, dueDate: '', condition: '', isDeploymentTrigger: false });

export function installmentsValid(items: Installment[]): boolean {
  return items.length > 0 && items.every((i) => i.name.trim() && Number(i.percent) > 0) && Math.abs(percentSum(items.map((i) => Number(i.percent))) - 100) < 0.001;
}

/** Editable list of installments; percentages must add up to 100. Amounts are previewed with the backend split rule. */
export function InstallmentEditor({ items, onChange, total, currency = 'VND', touched }: { items: Installment[]; onChange: (items: Installment[]) => void; total: number; currency?: string; touched?: boolean }) {
  const { t } = useTranslation();
  const sum = percentSum(items.map((i) => Number(i.percent) || 0));
  const valid = Math.abs(sum - 100) < 0.001;
  const amounts = valid && items.every((i) => Number(i.percent) > 0) ? splitByPercent(total, items.map((i) => Number(i.percent)), currency) : null;
  const set = (idx: number, patch: Partial<Installment>) => onChange(items.map((it, i) => (i === idx ? { ...it, ...patch } : it)));
  return (
    <div>
      <div className="overflow-x-auto">
        <table className="min-w-[860px] text-sm">
          <thead className="bg-slate-50 text-left text-xs uppercase text-slate-500">
            <tr>
              <th className="w-8 px-2 py-2">#</th><th className="px-2 py-2">{t('contracts.installmentName')}</th><th className="w-28 px-2 py-2 text-right">{t('contracts.percent')}</th>
              <th className="w-36 px-2 py-2 text-right">{t('common.amount')}</th><th className="w-40 px-2 py-2">{t('contracts.dueDate')}</th><th className="px-2 py-2">{t('contracts.condition')}</th>
              <th className="w-28 px-2 py-2 text-center">{t('contracts.deploymentTrigger')}</th><th className="w-8" />
            </tr>
          </thead>
          <tbody className="divide-y divide-slate-100">
            {items.map((it, i) => (
              <tr key={i}>
                <td className="px-2 py-1.5 text-slate-500">{i + 1}</td>
                <td className="px-2 py-1.5"><Input value={it.name} invalid={touched && !it.name.trim()} onChange={(e) => set(i, { name: e.target.value })} /></td>
                <td className="px-2 py-1.5"><Input type="number" step="0.01" min={0} max={100} className="text-right" value={it.percent} invalid={touched && !(Number(it.percent) > 0)} onChange={(e) => set(i, { percent: e.target.value === '' ? '' : Number(e.target.value) })} /></td>
                <td className="px-2 py-1.5 text-right tabular-nums text-slate-700">{amounts ? formatMoney(amounts[i], currency) : '—'}</td>
                <td className="px-2 py-1.5"><Input type="date" value={it.dueDate} onChange={(e) => set(i, { dueDate: e.target.value })} /></td>
                <td className="px-2 py-1.5"><Input value={it.condition} onChange={(e) => set(i, { condition: e.target.value })} /></td>
                <td className="px-2 py-1.5 text-center"><input type="checkbox" className="h-4 w-4 rounded border-slate-300 text-brand-700" checked={it.isDeploymentTrigger} onChange={(e) => set(i, { isDeploymentTrigger: e.target.checked })} /></td>
                <td><Button size="sm" variant="ghost" icon={<Trash2 className="h-4 w-4 text-red-500" />} disabled={items.length === 1} onClick={() => onChange(items.filter((_, j) => j !== i))} aria-label={t('common.delete')} /></td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      <div className="mt-2 flex flex-wrap items-center justify-between gap-2">
        <Button size="sm" variant="secondary" icon={<Plus className="h-4 w-4" />} onClick={() => onChange([...items, newInstallment(`${t('contracts.installment')} ${items.length + 1}`, Math.max(0, Math.round((100 - sum) * 100) / 100) || '')])}>
          {t('contracts.addInstallment')}
        </Button>
        <span className={`text-sm font-medium ${valid ? 'text-accent-700' : 'text-red-600'}`} data-testid="percent-sum">
          {valid ? `${t('common.total')}: 100%` : t('validation.percentSum', { sum })}
        </span>
      </div>
    </div>
  );
}
