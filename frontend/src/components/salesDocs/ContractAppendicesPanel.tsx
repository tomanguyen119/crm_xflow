import { useEffect, useState } from 'react';
import { Ban, Check, Pencil, Plus, Send, Trash2, X } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { formatDate, formatDateTime, formatMoney, todayInput, toDateInput } from '@/lib/format';
import { useApiMutation, useApiQuery } from '@/lib/hooks';
import { P } from '@/lib/permissions';
import type { Contract } from '@/types/models';
import type { ContractAppendix, ContractAppendixItem } from '@/types/salesDocs';
import { Button } from '@/components/ui/Button';
import { Card } from '@/components/ui/Card';
import { DataTable } from '@/components/ui/DataTable';
import { Field, Input, Textarea } from '@/components/ui/form';
import { Modal, PromptDialog } from '@/components/ui/Modal';
import { FilesPanel } from '@/components/shared/FilesPanel';
import { DocBadge } from './DocBadge';

const ACTIVE_CONTRACT = ['SIGNED', 'IN_PROGRESS', 'COMPLETED'];
type ItemDraft = { itemDescription: string; oldValue: string; newValue: string; amountDelta: string };
const blankItem = (): ItemDraft => ({ itemDescription: '', oldValue: '', newValue: '', amountDelta: '0' });

export function appendixFormValid(v: { appendixNumber: string; title: string; effectiveDate: string; reason: string; items: ItemDraft[] }) {
  return !!v.appendixNumber.trim() && !!v.title.trim() && !!v.effectiveDate && !!v.reason.trim() && v.items.length > 0
    && v.items.every((i) => i.itemDescription.trim() && i.newValue.trim() && i.amountDelta.trim() !== '' && !Number.isNaN(Number(i.amountDelta)));
}

function AppendixDialog({ contract, appendix, open, onClose }: { contract: Contract; appendix: ContractAppendix | null; open: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const [v, setV] = useState({ appendixNumber: '', title: '', effectiveDate: todayInput(), reason: '', items: [blankItem()] });
  const [touched, setTouched] = useState(false);
  useEffect(() => {
    if (!open) return;
    setTouched(false);
    setV(appendix
      ? { appendixNumber: appendix.appendixNumber, title: appendix.title, effectiveDate: toDateInput(appendix.effectiveDate), reason: appendix.reason,
        items: (appendix.items ?? []).map((i) => ({ itemDescription: i.itemDescription, oldValue: i.oldValue ?? '', newValue: i.newValue, amountDelta: String(i.amountDelta) })) }
      : { appendixNumber: '', title: '', effectiveDate: todayInput(), reason: '', items: [blankItem()] });
  }, [open, appendix]);
  const m = useApiMutation({
    fn: () => {
      const body = {
        appendixNumber: v.appendixNumber.trim(), title: v.title.trim(), effectiveDate: v.effectiveDate, reason: v.reason.trim(), rowVersion: appendix?.rowVersion ?? null,
        items: v.items.map((i): ContractAppendixItem => ({ itemDescription: i.itemDescription.trim(), oldValue: i.oldValue.trim() || null, newValue: i.newValue.trim(), amountDelta: Number(i.amountDelta) })),
      };
      return appendix ? api.put<ContractAppendix>(`contract-appendices/${appendix.id}`, body) : api.post<ContractAppendix>(`contracts/${contract.id}/appendices`, body);
    },
    invalidate: [['contract-appendices', contract.id]], success: t('common.saved'), onSuccess: onClose,
  });
  const setItem = (n: number, patch: Partial<ItemDraft>) => setV((x) => ({ ...x, items: x.items.map((i, k) => (k === n ? { ...i, ...patch } : i)) }));
  const req = (ok: boolean) => (touched && !ok ? t('validation.required') : undefined);
  const total = v.items.reduce((s, i) => s + (Number(i.amountDelta) || 0), 0);
  return (
    <Modal open={open} onClose={onClose} size="xl" title={appendix ? t('salesDocs.appendix.edit') : t('salesDocs.appendix.create')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={m.isPending} onClick={() => { setTouched(true); if (appendixFormValid(v)) m.mutate(); }}>{t('common.save')}</Button></>}>
      <div className="space-y-3">
        <div className="grid grid-cols-1 gap-3 sm:grid-cols-3">
          <Field label={t('salesDocs.appendix.number')} required error={req(!!v.appendixNumber.trim())}><Input value={v.appendixNumber} maxLength={50} onChange={(e) => setV({ ...v, appendixNumber: e.target.value })} /></Field>
          <Field label={t('salesDocs.appendix.effectiveDate')} required error={req(!!v.effectiveDate)}><Input type="date" value={v.effectiveDate} onChange={(e) => setV({ ...v, effectiveDate: e.target.value })} /></Field>
          <Field label={t('salesDocs.appendix.valueDelta')}><Input readOnly value={formatMoney(total, contract.currency)} /></Field>
        </div>
        <Field label={t('salesDocs.appendix.title')} required error={req(!!v.title.trim())}><Input value={v.title} maxLength={300} onChange={(e) => setV({ ...v, title: e.target.value })} /></Field>
        <Field label={t('salesDocs.appendix.reason')} required error={req(!!v.reason.trim())}><Textarea rows={2} value={v.reason} maxLength={2000} onChange={(e) => setV({ ...v, reason: e.target.value })} /></Field>
        <div>
          <div className="mb-1 flex items-center justify-between text-sm font-medium text-slate-700">{t('salesDocs.appendix.items')}
            <Button size="sm" variant="ghost" icon={<Plus className="h-4 w-4" />} disabled={v.items.length >= 50} onClick={() => setV({ ...v, items: [...v.items, blankItem()] })}>{t('salesDocs.appendix.addItem')}</Button>
          </div>
          <div className="space-y-2">
            {v.items.map((i, n) => (
              <div key={n} className="grid grid-cols-1 gap-2 sm:grid-cols-[2fr_1fr_1fr_9rem_auto]">
                <Input aria-label={t('salesDocs.appendix.itemDescription')} placeholder={t('salesDocs.appendix.itemDescription')} value={i.itemDescription} maxLength={500} invalid={touched && !i.itemDescription.trim()} onChange={(e) => setItem(n, { itemDescription: e.target.value })} />
                <Input aria-label={t('salesDocs.appendix.oldValue')} placeholder={t('salesDocs.appendix.oldValue')} value={i.oldValue} maxLength={1000} onChange={(e) => setItem(n, { oldValue: e.target.value })} />
                <Input aria-label={t('salesDocs.appendix.newValue')} placeholder={t('salesDocs.appendix.newValue')} value={i.newValue} maxLength={1000} invalid={touched && !i.newValue.trim()} onChange={(e) => setItem(n, { newValue: e.target.value })} />
                <Input aria-label={t('salesDocs.appendix.amountDelta')} placeholder={t('salesDocs.appendix.amountDelta')} type="number" step="1000" value={i.amountDelta} onChange={(e) => setItem(n, { amountDelta: e.target.value })} />
                <Button size="sm" variant="ghost" aria-label={t('common.delete')} icon={<Trash2 className="h-4 w-4" />} disabled={v.items.length <= 1} onClick={() => setV({ ...v, items: v.items.filter((_, k) => k !== n) })} />
              </div>
            ))}
          </div>
          <p className="mt-1 text-xs text-slate-500">{t('salesDocs.appendix.valueHint')}</p>
        </div>
      </div>
    </Modal>
  );
}

type Decision = { kind: 'approve' | 'reject' | 'cancel'; appendix: ContractAppendix };

/** Contract appendices: list on the contract, create/edit drafts, submit, approve/reject (another person), cancel. */
export function ContractAppendicesPanel({ contract }: { contract: Contract }) {
  const { t } = useTranslation();
  const { can, user } = useAuth();
  const list = useApiQuery<ContractAppendix[]>(['contract-appendices', contract.id], `contracts/${contract.id}/appendices`);
  const rows = Array.isArray(list.data) ? list.data : [];
  const [editing, setEditing] = useState<ContractAppendix | null | 'new'>(null);
  const [decision, setDecision] = useState<Decision | null>(null);
  const [selected, setSelected] = useState<number | null>(null);
  const act = useApiMutation({
    fn: ({ kind, id, note }: { kind: 'submit' | 'approve' | 'reject' | 'cancel'; id: number; note?: string }) => api.post<ContractAppendix>(`contract-appendices/${id}/${kind}`, kind === 'submit' ? undefined : { note: note || null }),
    invalidate: [['contract-appendices', contract.id]], success: t('salesDocs.appendix.done'), onSuccess: () => setDecision(null),
  });
  const canEdit = can(P.ContractsUpdate);
  const current = rows.find((r) => r.id === selected) ?? null;
  return (
    <div className="space-y-4">
      <Card title={t('salesDocs.appendix.listTitle')} bodyClassName="p-0"
        actions={canEdit && ACTIVE_CONTRACT.includes(contract.status) && <Button size="sm" icon={<Plus className="h-4 w-4" />} onClick={() => setEditing('new')}>{t('salesDocs.appendix.create')}</Button>}>
        <DataTable<ContractAppendix> rows={rows} loading={list.isLoading} error={list.error} onRowClick={(a) => setSelected(a.id === selected ? null : a.id)}
          empty={<div className="py-6 text-center text-sm text-slate-500">{ACTIVE_CONTRACT.includes(contract.status) ? t('salesDocs.appendix.empty') : t('salesDocs.appendix.contractNotActive')}</div>}
          columns={[
            { key: 'appendixNumber', header: t('salesDocs.appendix.number'), render: (a) => <span className="font-medium">{a.appendixNumber}</span> },
            { key: 'title', header: t('salesDocs.appendix.title') },
            { key: 'effectiveDate', header: t('salesDocs.appendix.effectiveDate'), render: (a) => formatDate(a.effectiveDate) },
            { key: 'valueDelta', header: t('salesDocs.appendix.valueDelta'), align: 'right', render: (a) => formatMoney(a.valueDelta, a.currency) },
            { key: 'status', header: t('common.status'), render: (a) => <DocBadge kind="appendix" code={a.status} /> },
            { key: 'actions', header: '', render: (a) => {
              const mine = user?.id !== undefined && (a.createdBy === user.id || a.submittedBy === user.id);
              return (
                <span className="flex justify-end gap-1" onClick={(e) => e.stopPropagation()}>
                  {canEdit && (a.status === 'DRAFT' || a.status === 'REJECTED') && <Button size="sm" variant="ghost" icon={<Pencil className="h-4 w-4" />} onClick={() => setEditing(a)}>{t('common.edit')}</Button>}
                  {canEdit && a.status === 'DRAFT' && <Button size="sm" variant="ghost" icon={<Send className="h-4 w-4" />} loading={act.isPending} onClick={() => act.mutate({ kind: 'submit', id: a.id })}>{t('salesDocs.appendix.submit')}</Button>}
                  {can(P.ContractsApprove) && a.status === 'PENDING_APPROVAL' && !mine && <>
                    <Button size="sm" variant="ghost" icon={<Check className="h-4 w-4" />} onClick={() => setDecision({ kind: 'approve', appendix: a })}>{t('salesDocs.appendix.approve')}</Button>
                    <Button size="sm" variant="ghost" icon={<X className="h-4 w-4" />} onClick={() => setDecision({ kind: 'reject', appendix: a })}>{t('salesDocs.appendix.reject')}</Button>
                  </>}
                  {canEdit && ['DRAFT', 'REJECTED', 'PENDING_APPROVAL'].includes(a.status) && <Button size="sm" variant="ghost" icon={<Ban className="h-4 w-4" />} onClick={() => setDecision({ kind: 'cancel', appendix: a })}>{t('salesDocs.appendix.cancel')}</Button>}
                </span>
              );
            } },
          ]} />
      </Card>
      {current && (
        <Card title={`${current.appendixNumber} · ${current.title}`}>
          <div className="space-y-3 text-sm">
            <p><span className="text-slate-500">{t('salesDocs.appendix.reason')}:</span> <span className="whitespace-pre-wrap">{current.reason}</span></p>
            <DataTable<ContractAppendixItem> rows={current.items ?? []} rowKey={(r, i) => r.id ?? i} columns={[
              { key: 'lineNumber', header: '#' },
              { key: 'itemDescription', header: t('salesDocs.appendix.itemDescription') },
              { key: 'oldValue', header: t('salesDocs.appendix.oldValue'), render: (i) => i.oldValue ?? '—' },
              { key: 'newValue', header: t('salesDocs.appendix.newValue') },
              { key: 'amountDelta', header: t('salesDocs.appendix.amountDelta'), align: 'right', render: (i) => formatMoney(i.amountDelta, current.currency) },
            ]} />
            <p className="text-xs text-slate-500">
              {t('salesDocs.appendix.createdBy', { name: current.createdByName ?? '—', date: formatDateTime(current.createdAt) })}
              {current.decidedAt && <> · {t('salesDocs.appendix.decidedBy', { name: current.decidedByName ?? '—', date: formatDateTime(current.decidedAt) })}{current.decisionNote ? `: ${current.decisionNote}` : ''}</>}
            </p>
          </div>
        </Card>
      )}
      {current && <FilesPanel entityType="CONTRACT_APPENDIX" entityId={current.id} canUpload={canEdit && current.status !== 'CANCELLED'} />}
      <AppendixDialog contract={contract} appendix={editing === 'new' ? null : editing} open={editing !== null} onClose={() => setEditing(null)} />
      <PromptDialog open={!!decision} onClose={() => setDecision(null)} loading={act.isPending} danger={decision?.kind !== 'approve'} required={decision?.kind !== 'approve'}
        title={decision ? t(`salesDocs.appendix.${decision.kind}`) : ''} label={t('salesDocs.appendix.note')}
        onSubmit={(note) => decision && act.mutate({ kind: decision.kind, id: decision.appendix.id, note })} />
    </div>
  );
}
