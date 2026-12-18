import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Pencil, Plus, Trash2 } from 'lucide-react';
import clsx from 'clsx';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { ProjectCostCategories } from '@/lib/analyticsReports';
import { serverFieldErrors } from '@/lib/errors';
import { formatDate, formatMoney, formatNumber, toDateInput } from '@/lib/format';
import { useApiMutation } from '@/lib/hooks';
import { tx } from '@/lib/i18n-helpers';
import type { ProjectCostEntry, ProjectCostSummary } from '@/types/analyticsReports';
import { Button } from '@/components/ui/Button';
import { Card } from '@/components/ui/Card';
import { DataTable } from '@/components/ui/DataTable';
import { ConfirmDialog, Modal } from '@/components/ui/Modal';
import { MoneyInput } from '@/components/ui/MoneyInput';
import { Field, Input, Select, Textarea } from '@/components/ui/form';
import { ErrorState, LoadingState } from '@/components/ui/states';

interface FormValue { entryDate: string; category: string; amount: number | null; description: string }

function CostEntryDialog({ projectId, entry, onClose }: { projectId: number; entry: ProjectCostEntry | 'new' | null; onClose: () => void }) {
  const { t } = useTranslation();
  const editing = entry && entry !== 'new' ? entry : null;
  const [v, setV] = useState<FormValue>(() => editing
    ? { entryDate: toDateInput(editing.entryDate), category: editing.category, amount: editing.amount, description: editing.description }
    : { entryDate: toDateInput(new Date()), category: 'LABOR', amount: null, description: '' });
  const [errors, setErrors] = useState<Record<string, string>>({});
  const save = useApiMutation({
    fn: (body: FormValue) => editing
      ? api.put(`projects/${projectId}/costs/${editing.id}`, { ...body, rowVersion: editing.rowVersion })
      : api.post(`projects/${projectId}/costs`, body),
    invalidate: [['projects', projectId, 'costs']],
    onSuccess: onClose,
    onError: (e) => { setErrors(serverFieldErrors(e, ['entryDate', 'category', 'amount', 'description'])); },
  });
  const submit = () => {
    const local: Record<string, string> = {};
    if (!v.entryDate) local.entryDate = t('validation.required');
    if (!v.amount || v.amount <= 0) local.amount = t('reportsX.costs.amountPositive');
    if (!v.description.trim()) local.description = t('validation.required');
    setErrors(local);
    if (Object.keys(local).length === 0) save.mutate({ ...v, description: v.description.trim() });
  };
  return (
    <Modal open={!!entry} onClose={onClose} title={editing ? t('reportsX.costs.edit') : t('reportsX.costs.add')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={save.isPending} onClick={submit}>{t('common.save')}</Button></>}>
      <div className="grid grid-cols-2 gap-3">
        <Field label={t('reportsX.costs.entryDate')} required error={errors.entryDate} htmlFor="cost-date">
          <Input id="cost-date" type="date" value={v.entryDate} max={toDateInput(new Date())} invalid={!!errors.entryDate} onChange={(e) => setV({ ...v, entryDate: e.target.value })} />
        </Field>
        <Field label={t('reportsX.costs.category')} required error={errors.category} htmlFor="cost-category">
          <Select id="cost-category" value={v.category} onChange={(e) => setV({ ...v, category: e.target.value })}>
            {ProjectCostCategories.map((c) => <option key={c} value={c}>{tx(`reportsX.costCategory.${c}`)}</option>)}
          </Select>
        </Field>
        <Field label={t('reportsX.costs.amount')} required error={errors.amount} htmlFor="cost-amount" className="col-span-2">
          <MoneyInput id="cost-amount" value={v.amount} invalid={!!errors.amount} onChange={(amount) => setV({ ...v, amount })} />
        </Field>
        <Field label={t('reportsX.costs.description')} required error={errors.description} htmlFor="cost-description" className="col-span-2">
          <Textarea id="cost-description" maxLength={500} rows={2} value={v.description} invalid={!!errors.description} onChange={(e) => setV({ ...v, description: e.target.value })} />
        </Field>
      </div>
    </Modal>
  );
}

/**
 * Project tab "Costs": planned budget (edited on the project form) vs actual cost entries, by category.
 * Visible with projects.costs.view; the project manager (projects.costs.manage) records, corrects and deletes entries.
 */
export function ProjectCostsPanel({ projectId }: { projectId: number }) {
  const { t } = useTranslation();
  const q = useQuery({ queryKey: ['projects', projectId, 'costs'], queryFn: () => api.get<ProjectCostSummary>(`projects/${projectId}/costs`) });
  const [editing, setEditing] = useState<ProjectCostEntry | 'new' | null>(null);
  const [deleting, setDeleting] = useState<ProjectCostEntry | null>(null);
  const del = useApiMutation({
    fn: (e: ProjectCostEntry) => api.del(`projects/${projectId}/costs/${e.id}`),
    invalidate: [['projects', projectId, 'costs']], success: t('reportsX.costs.deleted'), onSuccess: () => setDeleting(null),
  });
  if (q.isLoading) return <LoadingState />;
  if (q.error || !q.data) return <ErrorState error={q.error} onRetry={() => void q.refetch()} />;
  const s = q.data;
  const over = s.variance !== null && s.variance > 0;
  return (
    <div className="space-y-4" data-testid="project-costs">
      <div className="grid grid-cols-2 gap-3 lg:grid-cols-4">
        {[
          { key: 'budget', label: t('reportsX.costs.budget'), value: s.budget === null ? t('reportsX.costs.noBudget') : formatMoney(s.budget) },
          { key: 'actual', label: t('reportsX.costs.actual'), value: formatMoney(s.actualCost) },
          { key: 'variance', label: t('reportsX.costs.variance'), value: s.variance === null ? '—' : formatMoney(s.variance), alert: over },
          { key: 'used', label: t('reportsX.costs.used'), value: s.usedPercent === null ? '—' : `${formatNumber(s.usedPercent)}%`, alert: over },
        ].map((k) => (
          <div key={k.key} className="rounded-xl border border-slate-200 bg-white p-4 shadow-sm" data-testid={`cost-${k.key}`}>
            <div className="text-xs text-slate-500">{k.label}</div>
            <div className={clsx('mt-1 text-xl font-semibold tabular-nums', k.alert ? 'text-red-600' : 'text-slate-900')}>{k.value}</div>
          </div>
        ))}
      </div>
      {over && <p className="text-sm font-medium text-red-600">{t('reportsX.costs.overBudget')}</p>}
      <p className="text-xs text-slate-500">{t('reportsX.costs.budgetHint')}</p>
      <Card title={t('reportsX.costs.entries')} bodyClassName="p-0"
        actions={s.canManage && <Button size="sm" icon={<Plus className="h-4 w-4" />} onClick={() => setEditing('new')}>{t('reportsX.costs.add')}</Button>}>
        <DataTable<ProjectCostEntry> rows={s.entries} rowKey={(e) => e.id} empty={t('reportsX.costs.empty')}
          footer={s.entries.length > 0 ? (
            <tfoot><tr className="bg-slate-50 font-semibold"><td className="px-3 py-2 text-sm" colSpan={2}>{t('reportsX.total')}</td>
              <td className="px-3 py-2 text-right text-sm">{formatMoney(s.actualCost)}</td><td colSpan={s.canManage ? 3 : 2} /></tr></tfoot>
          ) : undefined}
          columns={[
            { key: 'entryDate', header: t('reportsX.costs.entryDate'), render: (e) => formatDate(e.entryDate) },
            { key: 'category', header: t('reportsX.costs.category'), render: (e) => tx(`reportsX.costCategory.${e.category}`) },
            { key: 'amount', header: t('reportsX.costs.amount'), align: 'right', render: (e) => formatMoney(e.amount) },
            { key: 'description', header: t('reportsX.costs.description'), render: (e) => <span className="whitespace-pre-line">{e.description}</span> },
            { key: 'by', header: t('reportsX.costs.recordedBy'), render: (e) => <span className="text-xs text-slate-500">{e.updatedByName ?? e.createdByName ?? '—'}</span> },
            ...(s.canManage ? [{
              key: 'x', header: '', align: 'right' as const, render: (e: ProjectCostEntry) => (
                <div className="flex justify-end gap-1">
                  <Button size="sm" variant="ghost" icon={<Pencil className="h-4 w-4" />} title={t('reportsX.costs.edit')} aria-label={t('reportsX.costs.edit')} onClick={() => setEditing(e)} />
                  <Button size="sm" variant="ghost" icon={<Trash2 className="h-4 w-4 text-red-500" />} title={t('common.delete')} aria-label={t('common.delete')} onClick={() => setDeleting(e)} />
                </div>
              ),
            }] : []),
          ]} />
      </Card>
      {s.byCategory.length > 0 && (
        <Card title={t('reportsX.costs.byCategory')}>
          <ul className="space-y-1.5">
            {s.byCategory.map((c) => (
              <li key={c.category} className="flex items-center gap-3 text-sm">
                <span className="w-40 shrink-0 text-slate-700">{tx(`reportsX.costCategory.${c.category}`)}</span>
                <span className="relative h-3 flex-1" aria-hidden>
                  <span className="absolute inset-y-0 left-0 rounded-r bg-brand-700" style={{ width: `${s.actualCost ? (c.amount / s.actualCost) * 100 : 0}%`, minWidth: 2 }} />
                </span>
                <span className="w-36 shrink-0 text-right font-medium tabular-nums">{formatMoney(c.amount)}</span>
              </li>
            ))}
          </ul>
        </Card>
      )}
      {editing && <CostEntryDialog projectId={projectId} entry={editing} onClose={() => setEditing(null)} />}
      <ConfirmDialog open={!!deleting} onClose={() => setDeleting(null)} danger loading={del.isPending} onConfirm={() => deleting && del.mutate(deleting)}
        message={deleting ? t('reportsX.costs.deleteConfirm', { amount: formatMoney(deleting.amount), description: deleting.description }) : undefined} />
    </div>
  );
}
