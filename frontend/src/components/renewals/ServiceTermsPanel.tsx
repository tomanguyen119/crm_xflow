import { useEffect, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { Ban, CalendarClock, Pencil, Plus } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { formatDate, formatMoney, toDateInput } from '@/lib/format';
import { useApiMutation, useApiQuery } from '@/lib/hooks';
import { P } from '@/lib/permissions';
import { tx } from '@/lib/i18n-helpers';
import {
  BillingCycles, TermTypes, caseTone, emptyTermForm, termPayload, validateTermForm, type RenewalCase, type ServiceTerm, type TermForm,
} from '@/lib/renewals';
import { Badge, StatusBadge } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { Card } from '@/components/ui/Card';
import { DataTable } from '@/components/ui/DataTable';
import { Field, Input, Select, Textarea } from '@/components/ui/form';
import { Modal, PromptDialog } from '@/components/ui/Modal';
import { MoneyInput } from '@/components/ui/MoneyInput';
import { ProductSelect } from '@/components/shared/pickers';
import { DaysBadge } from './RenewalBadges';

export const termsKey = (contractId: number) => ['service-terms', contractId] as const;

/** Add / edit a renewable service term (licence maintenance, hosting, support, warranty) of a contract. */
export function TermFormModal({ open, onClose, contractId, term }: { open: boolean; onClose: () => void; contractId: number; term?: ServiceTerm | null }) {
  const { t } = useTranslation();
  const [f, setF] = useState<TermForm>(emptyTermForm);
  const [touched, setTouched] = useState(false);
  useEffect(() => {
    if (!open) return;
    setTouched(false);
    setF(term ? {
      termType: term.termType, name: term.name, productId: term.productId ?? null, startDate: toDateInput(term.startDate), endDate: toDateInput(term.endDate),
      renewalPrice: term.renewalPrice ?? null, vatPercent: String(term.vatPercent), billingCycle: term.billingCycle ?? '', notes: term.notes ?? '',
    } : emptyTermForm());
  }, [open, term]);
  const errors = validateTermForm(f);
  const invalid = Object.keys(errors).length > 0;
  const err = (k: keyof TermForm) => {
    if (!touched || !errors[k]) return undefined;
    return errors[k] === 'dateOrder' ? t('validation.dateOrder') : errors[k] === 'range' ? t('validation.range', { min: 0, max: 100 }) : t('validation.required');
  };
  const save = useApiMutation({
    fn: () => (term
      ? api.put<ServiceTerm>(`service-terms/${term.id}`, termPayload(f, undefined, term.rowVersion))
      : api.post<ServiceTerm>('service-terms', termPayload(f, contractId))),
    invalidate: [['service-terms'], ['renewals']],
    success: t('renewals.done.termSaved'),
    onSuccess: onClose,
  });
  const set = (patch: Partial<TermForm>) => setF((x) => ({ ...x, ...patch }));
  return (
    <Modal open={open} onClose={onClose} size="lg" title={term ? t('renewals.terms.edit') : t('renewals.terms.add')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={save.isPending} onClick={() => { setTouched(true); if (!invalid) save.mutate(); }}>{t('common.save')}</Button></>}>
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <Field label={t('renewals.type')} required>
          <Select aria-label={t('renewals.type')} value={f.termType} disabled={!!term} onChange={(e) => set({ termType: e.target.value as TermForm['termType'], billingCycle: e.target.value === 'WARRANTY' ? '' : f.billingCycle || 'ANNUAL' })}>
            {TermTypes.map((x) => <option key={x} value={x}>{tx(`renewals.termType.${x}`)}</option>)}
          </Select>
        </Field>
        <Field label={t('renewals.terms.name')} required error={err('name')}>
          <Input aria-label={t('renewals.terms.name')} value={f.name} maxLength={300} invalid={!!err('name')} onChange={(e) => set({ name: e.target.value })} />
        </Field>
        <Field label={t('renewals.terms.startDate')} required error={err('startDate')}>
          <Input aria-label={t('renewals.terms.startDate')} type="date" value={f.startDate} onChange={(e) => set({ startDate: e.target.value })} />
        </Field>
        <Field label={t('renewals.terms.endDate')} required error={err('endDate')}>
          <Input aria-label={t('renewals.terms.endDate')} type="date" value={f.endDate} invalid={!!err('endDate')} onChange={(e) => set({ endDate: e.target.value })} />
        </Field>
        <Field label={t('renewals.terms.billingCycle')} required={f.termType !== 'WARRANTY'} error={err('billingCycle')}>
          <Select aria-label={t('renewals.terms.billingCycle')} value={f.billingCycle} onChange={(e) => set({ billingCycle: e.target.value })}>
            <option value="">{t('common.select')}</option>
            {BillingCycles.map((x) => <option key={x} value={x}>{tx(`renewals.cycle.${x}`)}</option>)}
          </Select>
        </Field>
        <Field label={t('renewals.terms.product')}><ProductSelect value={f.productId} onChange={(productId) => set({ productId })} /></Field>
        <Field label={t('renewals.terms.renewalPrice')} hint={t('renewals.terms.renewalPriceHint')}>
          <MoneyInput aria-label={t('renewals.terms.renewalPrice')} value={f.renewalPrice} onChange={(renewalPrice) => set({ renewalPrice })} />
        </Field>
        <Field label={t('renewals.terms.vatPercent')} required error={err('vatPercent')}>
          <Input aria-label={t('renewals.terms.vatPercent')} type="number" min={0} max={100} value={f.vatPercent} onChange={(e) => set({ vatPercent: e.target.value })} />
        </Field>
        <Field label={t('renewals.terms.notes')} className="sm:col-span-2"><Textarea value={f.notes} maxLength={2000} onChange={(e) => set({ notes: e.target.value })} /></Field>
      </div>
    </Modal>
  );
}

/** "Service terms" section of the contract detail page: renewable services, their end dates and renewal cases. */
export function ServiceTermsPanel({ contractId, contractActive }: { contractId: number; contractActive: boolean }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const nav = useNavigate();
  const q = useApiQuery<ServiceTerm[]>(termsKey(contractId), 'service-terms', { contractId });
  const [edit, setEdit] = useState<ServiceTerm | null | undefined>(undefined);
  const [cancel, setCancel] = useState<ServiceTerm | null>(null);
  const canEdit = can(P.RenewalsTermsManage);
  const cancelM = useApiMutation({
    fn: (reason: string) => api.post(`service-terms/${cancel!.id}/cancel`, { reason }),
    invalidate: [['service-terms'], ['renewals']], success: t('renewals.done.termCancelled'), onSuccess: () => setCancel(null),
  });
  const openCase = useApiMutation({
    fn: (termId: number) => api.post<RenewalCase>(`service-terms/${termId}/renewal-case`),
    invalidate: [['service-terms'], ['renewals']], success: t('renewals.done.caseOpened'),
    onSuccess: (c) => { if (c?.id) nav(`/renewals?case=${c.id}`); },
  });
  return (
    <Card title={t('renewals.terms.title')} bodyClassName="p-0"
      actions={canEdit && <Button size="sm" icon={<Plus className="h-4 w-4" />} disabled={!contractActive} title={contractActive ? undefined : t('renewals.terms.onlyActive')} onClick={() => setEdit(null)}>{t('renewals.terms.add')}</Button>}>
      <DataTable<ServiceTerm> rows={q.data} loading={q.isLoading} error={q.error} onRetry={() => void q.refetch()} rowKey={(r) => r.id}
        empty={t('renewals.terms.empty')}
        rowClassName={(r) => (r.status === 'CANCELLED' ? 'opacity-60' : undefined)}
        columns={[
          { key: 'name', header: t('renewals.term'), render: (r) => <div><div className="font-medium">{r.name}</div><div className="text-xs text-slate-500">{tx(`renewals.termType.${r.termType}`)}{r.productName ? ` · ${r.productName}` : ''} · {tx(`renewals.source.${r.source}`)}</div></div> },
          { key: 'period', header: t('renewals.endDate'), render: (r) => <div><div>{formatDate(r.startDate)} – {formatDate(r.endDate)}</div>{r.status === 'ACTIVE' && <DaysBadge days={r.daysRemaining} />}</div> },
          { key: 'renewalPrice', header: t('renewals.renewalPrice'), align: 'right', render: (r) => (r.renewalPrice != null ? <span>{formatMoney(r.renewalPrice, r.currency)}<span className="block text-xs text-slate-500">{r.billingCycle ? tx(`renewals.cycle.${r.billingCycle}`) : ''} · VAT {r.vatPercent}%</span></span> : '—') },
          { key: 'status', header: t('renewals.terms.status'), render: (r) => (r.status === 'CANCELLED'
            ? <span title={r.cancelReason ?? undefined}><StatusBadge group="taskStatus" code="CANCELLED" /></span>
            : r.caseStatus ? <button type="button" className="hover:underline" onClick={() => nav(`/renewals?case=${r.caseId}`)}><Badge tone={caseTone[r.caseStatus]}>{r.caseCode} · {tx(`renewals.status.${r.caseStatus}`)}</Badge></button>
            : <Badge tone="success">{tx('renewals.termStatus.ACTIVE')}</Badge>) },
          { key: 'actions', header: '', align: 'right', render: (r) => r.status === 'ACTIVE' && (
            <div className="flex justify-end gap-1">
              {!r.caseId && can(P.RenewalsManage) && contractActive && <Button size="sm" variant="ghost" icon={<CalendarClock className="h-4 w-4" />} loading={openCase.isPending && openCase.variables === r.id} onClick={() => openCase.mutate(r.id)}>{t('renewals.actions.openCase')}</Button>}
              {canEdit && <Button size="sm" variant="ghost" aria-label={t('common.edit')} icon={<Pencil className="h-4 w-4" />} onClick={() => setEdit(r)} />}
              {canEdit && <Button size="sm" variant="ghost" aria-label={t('renewals.terms.cancel')} icon={<Ban className="h-4 w-4" />} onClick={() => setCancel(r)} />}
            </div>
          ) },
        ]} />
      <TermFormModal open={edit !== undefined} onClose={() => setEdit(undefined)} contractId={contractId} term={edit} />
      <PromptDialog open={!!cancel} onClose={() => setCancel(null)} title={t('renewals.terms.cancel')} label={t('renewals.terms.cancelReason')} required danger
        loading={cancelM.isPending} onSubmit={(reason) => cancelM.mutate(reason)}>
        <p className="mb-3 text-sm text-slate-600">{t('renewals.terms.cancelHint')}</p>
      </PromptDialog>
    </Card>
  );
}
