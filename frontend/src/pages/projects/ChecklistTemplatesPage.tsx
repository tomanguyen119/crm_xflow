import { useEffect, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { ArrowDown, ArrowUp, Ban, Info, Pencil, Plus, Trash2 } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { ApprovalTypes, ProductLines } from '@/lib/codes';
import { serverFieldErrors } from '@/lib/errors';
import { useApiMutation } from '@/lib/hooks';
import { useEnumLabel } from '@/lib/i18n-helpers';
import {
  templateItemCount, TemplatePhases, validateTemplate, type ChecklistTemplate, type ChecklistTemplateListItem, type TemplateFormErrors, type TemplateItem,
} from '@/lib/projectTasks';
import { Badge } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { Card, PageHeader } from '@/components/ui/Card';
import { DataTable } from '@/components/ui/DataTable';
import { Checkbox, EnumSelect, Field, Input, Select } from '@/components/ui/form';
import { ConfirmDialog, Modal } from '@/components/ui/Modal';
import { ErrorState, LoadingState } from '@/components/ui/states';

const blankItem = (): TemplateItem => ({ phaseCode: 'SURVEY', title: '', skillCode: '', durationDays: 1, isMilestone: false, requiresCustomerApproval: false, approvalType: null, isCustomerVisible: true });

interface FormState { code: string; name: string; productLine: string; isActive: boolean; items: TemplateItem[] }

/** Editor of one template (create when id is null). Items are fully replaced on save. */
function TemplateEditor({ id, open, onClose, existingCodes }: { id: number | null; open: boolean; onClose: () => void; existingCodes: string[] }) {
  const { t } = useTranslation();
  const label = useEnumLabel();
  const detail = useQuery({ queryKey: ['projects', 'templates', id], queryFn: () => api.get<ChecklistTemplate>(`projects/checklist-templates/${id}`), enabled: open && id !== null });
  const [v, setV] = useState<FormState>({ code: '', name: '', productLine: '', isActive: true, items: [blankItem()] });
  const [touched, setTouched] = useState(false);
  const [server, setServer] = useState<Record<string, string>>({});
  useEffect(() => {
    if (!open) return;
    setTouched(false); setServer({});
    if (id === null) setV({ code: '', name: '', productLine: '', isActive: true, items: [blankItem()] });
  }, [open, id]);
  useEffect(() => {
    if (open && id !== null && detail.data) {
      const d = detail.data;
      setV({ code: d.code, name: d.name, productLine: d.productLine, isActive: d.isActive, items: d.items.map((i) => ({ ...i, skillCode: i.skillCode ?? '' })) });
    }
  }, [open, id, detail.data]);

  const errors: TemplateFormErrors = validateTemplate(v, id === null);
  if (id === null && !errors.code && existingCodes.includes(v.code.trim().toUpperCase())) errors.code = 'projectTasks.tplCodeExists';
  const hasErrors = Object.keys(errors).length > 0;
  const err = (k: 'code' | 'name' | 'productLine' | 'items') => server[k] || (touched && errors[k] ? t(errors[k] as 'validation.required') : undefined);

  const save = useApiMutation({
    fn: () => {
      const items = v.items.map((i) => ({
        phaseCode: i.phaseCode, title: i.title.trim(), skillCode: i.skillCode?.trim() ? i.skillCode.trim().toUpperCase() : null, durationDays: i.durationDays,
        isMilestone: i.isMilestone, requiresCustomerApproval: i.requiresCustomerApproval, approvalType: i.requiresCustomerApproval ? i.approvalType : null, isCustomerVisible: i.isCustomerVisible,
      }));
      const body = { name: v.name.trim(), productLine: v.productLine, isActive: v.isActive, items };
      return id === null ? api.post('projects/checklist-templates', { ...body, code: v.code.trim().toUpperCase() }) : api.put(`projects/checklist-templates/${id}`, { ...body, rowVersion: detail.data?.rowVersion });
    },
    invalidate: [['projects', 'templates']],
    onSuccess: onClose,
    onError: (e) => { setServer(serverFieldErrors(e, ['code', 'name', 'productLine', 'items'])); return false; },
  });

  const setItem = (idx: number, patch: Partial<TemplateItem>) => setV({ ...v, items: v.items.map((x, i) => (i === idx ? { ...x, ...patch } : x)) });
  const move = (idx: number, dir: -1 | 1) => {
    const j = idx + dir;
    if (j < 0 || j >= v.items.length) return;
    const items = [...v.items];
    [items[idx], items[j]] = [items[j], items[idx]];
    setV({ ...v, items });
  };
  const totalDays = v.items.reduce((s, i) => s + (Number.isFinite(i.durationDays) ? i.durationDays : 0), 0);

  return (
    <Modal open={open} onClose={onClose} size="xl" title={id === null ? t('projectTasks.tplCreate') : t('projectTasks.tplEdit')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={save.isPending} disabled={id !== null && !detail.data}
        onClick={() => { setTouched(true); if (!hasErrors) save.mutate(); }}>{t('common.save')}</Button></>}>
      {id !== null && detail.isLoading ? <LoadingState /> : id !== null && detail.error ? <ErrorState error={detail.error} onRetry={() => void detail.refetch()} /> : (
        <div className="space-y-4">
          <div className="grid grid-cols-1 gap-3 sm:grid-cols-4">
            <Field label={t('projectTasks.tplCode')} required error={err('code')} hint={id === null ? t('projectTasks.tplCodeHint') : undefined}>
              <Input value={v.code} disabled={id !== null} onChange={(e) => setV({ ...v, code: e.target.value.toUpperCase() })} />
            </Field>
            <Field label={t('common.name')} required error={err('name')} className="sm:col-span-2"><Input value={v.name} onChange={(e) => setV({ ...v, name: e.target.value })} /></Field>
            <Field label={t('projects.productLine')} required error={err('productLine')}>
              <EnumSelect group="productLine" codes={ProductLines} value={v.productLine} onChange={(e) => setV({ ...v, productLine: e.target.value })} />
            </Field>
          </div>
          <Checkbox label={t('projectTasks.tplActive')} checked={v.isActive} onChange={(e) => setV({ ...v, isActive: e.target.checked })} />
          <div>
            <div className="mb-2 flex items-center justify-between">
              <div className="text-sm font-semibold text-slate-800">{t('projectTasks.tplItems')} <span className="font-normal text-slate-500">· {t('projectTasks.tplTotalDays', { count: totalDays })}</span></div>
              <Button size="sm" variant="secondary" icon={<Plus className="h-4 w-4" />} onClick={() => setV({ ...v, items: [...v.items, blankItem()] })}>{t('projectTasks.tplAddItem')}</Button>
            </div>
            {err('items') && <p className="mb-2 text-xs text-red-600" role="alert">{err('items')}</p>}
            <div className="overflow-x-auto rounded-lg border border-slate-200">
              <table className="min-w-full text-sm">
                <thead className="bg-slate-50 text-left text-xs text-slate-500">
                  <tr>
                    <th className="px-2 py-2">#</th><th className="px-2 py-2">{t('projects.phase')}</th><th className="px-2 py-2">{t('projects.taskTitle')}</th>
                    <th className="px-2 py-2">{t('projects.skill')}</th><th className="px-2 py-2">{t('projectTasks.tplDuration')}</th><th className="px-2 py-2">{t('projectTasks.tplFlags')}</th><th />
                  </tr>
                </thead>
                <tbody>
                  {v.items.map((it, idx) => {
                    const itemErr = touched ? errors.itemErrors?.[idx] : undefined;
                    return (
                      <tr key={idx} className="border-t border-slate-100 align-top" data-testid="template-item">
                        <td className="px-2 py-2 text-slate-400">{idx + 1}</td>
                        <td className="px-2 py-2"><Select aria-label={t('projects.phase')} value={it.phaseCode} onChange={(e) => setItem(idx, { phaseCode: e.target.value })}>
                          {TemplatePhases.map((p) => <option key={p} value={p}>{label('projectStatus', p)}</option>)}
                        </Select></td>
                        <td className="min-w-[14rem] px-2 py-2">
                          <Input aria-label={t('projects.taskTitle')} value={it.title} invalid={!!itemErr && !it.title.trim()} onChange={(e) => setItem(idx, { title: e.target.value })} />
                          {itemErr && <p className="mt-1 text-xs text-red-600">{t(itemErr as 'validation.required')}</p>}
                        </td>
                        <td className="w-28 px-2 py-2"><Input aria-label={t('projects.skill')} value={it.skillCode ?? ''} onChange={(e) => setItem(idx, { skillCode: e.target.value.toUpperCase() })} /></td>
                        <td className="w-24 px-2 py-2"><Input aria-label={t('projectTasks.tplDuration')} type="number" min={1} max={365} value={Number.isFinite(it.durationDays) ? it.durationDays : ''}
                          onChange={(e) => setItem(idx, { durationDays: e.target.value === '' ? NaN : Number(e.target.value) })} /></td>
                        <td className="px-2 py-2">
                          <div className="flex flex-col gap-1">
                            <Checkbox label={t('projects.milestone')} checked={it.isMilestone} onChange={(e) => setItem(idx, { isMilestone: e.target.checked })} />
                            <Checkbox label={t('projects.customerVisible')} checked={it.isCustomerVisible} onChange={(e) => setItem(idx, { isCustomerVisible: e.target.checked, requiresCustomerApproval: e.target.checked && it.requiresCustomerApproval })} />
                            <Checkbox label={t('projects.requiresApproval')} checked={it.requiresCustomerApproval} onChange={(e) => setItem(idx, { requiresCustomerApproval: e.target.checked, isCustomerVisible: e.target.checked || it.isCustomerVisible })} />
                            {it.requiresCustomerApproval && (
                              <EnumSelect aria-label={t('projects.approvalType')} group="approvalType" codes={ApprovalTypes} value={it.approvalType ?? ''} onChange={(e) => setItem(idx, { approvalType: e.target.value || null })} />
                            )}
                          </div>
                        </td>
                        <td className="whitespace-nowrap px-2 py-2 text-right">
                          <Button size="sm" variant="ghost" icon={<ArrowUp className="h-4 w-4" />} aria-label={t('projectTasks.moveUp')} disabled={idx === 0} onClick={() => move(idx, -1)} />
                          <Button size="sm" variant="ghost" icon={<ArrowDown className="h-4 w-4" />} aria-label={t('projectTasks.moveDown')} disabled={idx === v.items.length - 1} onClick={() => move(idx, 1)} />
                          <Button size="sm" variant="ghost" icon={<Trash2 className="h-4 w-4 text-red-500" />} aria-label={t('common.delete')} disabled={v.items.length === 1}
                            onClick={() => setV({ ...v, items: v.items.filter((_, i) => i !== idx) })} />
                        </td>
                      </tr>
                    );
                  })}
                </tbody>
              </table>
            </div>
          </div>
        </div>
      )}
    </Modal>
  );
}

/** Product deployment checklists (prj.ChecklistTemplates): the plan generated for a new project of that product line. */
export default function ChecklistTemplatesPage() {
  const { t } = useTranslation();
  const label = useEnumLabel();
  const q = useQuery({ queryKey: ['projects', 'templates', 'all'], queryFn: () => api.get<ChecklistTemplateListItem[]>('projects/checklist-templates') });
  const [editing, setEditing] = useState<number | null | 'new'>(null);
  const [toDeactivate, setToDeactivate] = useState<ChecklistTemplateListItem | null>(null);
  const deactivate = useApiMutation({
    fn: (id: number) => api.del(`projects/checklist-templates/${id}`), invalidate: [['projects', 'templates']],
    success: t('projectTasks.tplDeactivated'), onSuccess: () => setToDeactivate(null),
  });
  return (
    <div>
      <PageHeader title={t('projectTasks.tplTitle')} subtitle={t('projectTasks.tplSubtitle')}
        actions={<Button icon={<Plus className="h-4 w-4" />} onClick={() => setEditing('new')}>{t('projectTasks.tplCreate')}</Button>} />
      <div className="mb-4 flex gap-3 rounded-lg border border-sky-200 bg-sky-50 p-3 text-sm text-sky-900">
        <Info className="mt-0.5 h-4 w-4 shrink-0" /><span>{t('projectTasks.tplExplain')}</span>
      </div>
      <Card bodyClassName="p-0">
        <DataTable<ChecklistTemplateListItem> rows={q.data} loading={q.isLoading} error={q.error} onRetry={() => void q.refetch()} rowKey={(x) => x.id}
          onRowClick={(x) => setEditing(x.id)} columns={[
            { key: 'code', header: t('projectTasks.tplCode'), render: (x) => <span className="font-mono text-xs">{x.code}</span> },
            { key: 'name', header: t('common.name'), render: (x) => <span className="font-medium">{x.name}</span> },
            { key: 'productLine', header: t('projects.productLine'), render: (x) => label('productLine', x.productLine) },
            { key: 'items', header: t('projectTasks.tplItems'), align: 'right', render: (x) => templateItemCount(x) },
            { key: 'isActive', header: t('common.status'), render: (x) => (x.isActive ? <Badge tone="success">{t('projectTasks.tplActiveBadge')}</Badge> : <Badge>{t('projectTasks.tplInactiveBadge')}</Badge>) },
            { key: 'actions', header: '', align: 'right', render: (x) => (
              <div className="flex justify-end gap-1" onClick={(e) => e.stopPropagation()}>
                <Button size="sm" variant="ghost" icon={<Pencil className="h-4 w-4" />} aria-label={t('common.edit')} onClick={() => setEditing(x.id)} />
                {x.isActive && <Button size="sm" variant="ghost" icon={<Ban className="h-4 w-4 text-red-500" />} aria-label={t('projectTasks.tplDeactivate')} onClick={() => setToDeactivate(x)} />}
              </div>
            ) },
          ]} />
      </Card>
      <TemplateEditor open={editing !== null} id={editing === 'new' || editing === null ? null : editing} onClose={() => setEditing(null)}
        existingCodes={(q.data ?? []).map((x) => x.code.toUpperCase())} />
      <ConfirmDialog open={!!toDeactivate} onClose={() => setToDeactivate(null)} danger confirmLabel={t('projectTasks.tplDeactivate')}
        message={t('projectTasks.tplDeactivateConfirm', { name: toDeactivate?.name ?? '' })} loading={deactivate.isPending}
        onConfirm={() => toDeactivate && deactivate.mutate(toDeactivate.id)} />
    </div>
  );
}
