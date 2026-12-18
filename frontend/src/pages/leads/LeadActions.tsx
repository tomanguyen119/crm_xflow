import { useEffect, useRef, useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { canConvertLead, nextLeadStatuses } from '@/lib/leads';
import { formatDate } from '@/lib/format';
import { enumLabel } from '@/lib/i18n-helpers';
import { useApiMutation, useApiQuery } from '@/lib/hooks';
import type { Lead } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { Checkbox, EnumSelect, Field, Input, Textarea } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { GradeBadge, StatusBadge } from '@/components/ui/Badge';
import { EmptyState, ErrorState, LoadingState } from '@/components/ui/states';
import { CustomerSelect, ProductSelect, UserSelect } from '@/components/shared/pickers';

export function AssignDialog({ lead, open, onClose }: { lead: Lead; open: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const [owner, setOwner] = useState<number | null>(lead.ownerUserId ?? null);
  useEffect(() => { if (open) setOwner(lead.ownerUserId ?? null); }, [open, lead]);
  const m = useApiMutation({ fn: () => api.post(`leads/${lead.id}/assign`, { ownerUserId: owner }), invalidate: [['leads']], onSuccess: onClose });
  return (
    <Modal open={open} onClose={onClose} size="sm" title={t('leads.assign')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button disabled={!owner} loading={m.isPending} onClick={() => m.mutate()}>{t('common.save')}</Button></>}>
      <Field label={t('leads.assignTo')} required><UserSelect value={owner} onChange={setOwner} allowEmpty={false} /></Field>
    </Modal>
  );
}

export function StatusDialog({ lead, open, onClose }: { lead: Lead; open: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const [status, setStatus] = useState(lead.status);
  const [reason, setReason] = useState('');
  useEffect(() => { if (open) { setStatus(lead.status); setReason(''); } }, [open, lead]);
  const needReason = status === 'UNQUALIFIED';
  const m = useApiMutation({ fn: () => api.post(`leads/${lead.id}/status`, { status, reason: reason || null }), invalidate: [['leads']], onSuccess: onClose });
  return (
    <Modal open={open} onClose={onClose} size="sm" title={t('leads.changeStatus')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button disabled={status === lead.status || (needReason && !reason.trim())} loading={m.isPending} onClick={() => m.mutate()}>{t('common.save')}</Button></>}>
      <div className="space-y-3">
        <Field label={t('leads.newStatus')} required>
          <EnumSelect group="leadStatus" codes={[lead.status, ...nextLeadStatuses(lead.status)]} placeholder={false} value={status} onChange={(e) => setStatus(e.target.value)} />
        </Field>
        <Field label={needReason ? t('leads.unqualifiedReason') : t('common.reason')} required={needReason}><Textarea value={reason} onChange={(e) => setReason(e.target.value)} /></Field>
      </div>
    </Modal>
  );
}

interface ConvertResult { customerId: number; contactId?: number | null; opportunityId?: number | null }

export function ConvertDialog({ lead, open, onClose }: { lead: Lead; open: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const nav = useNavigate();
  const [customerId, setCustomerId] = useState<number | null>(null);
  const [createOpp, setCreateOpp] = useState(true);
  const [oppName, setOppName] = useState('');
  const [value, setValue] = useState('');
  const [productId, setProductId] = useState<number | null>(null);
  const [result, setResult] = useState<ConvertResult | null>(null);
  // Reset only when the dialog opens: the lead is refetched after a successful convert and must not wipe the result view.
  const leadRef = useRef(lead);
  leadRef.current = lead;
  useEffect(() => {
    if (open) {
      const lead = leadRef.current;
      setCustomerId(lead.customerId ?? null);
      setCreateOpp(true);
      setOppName([lead.companyName || lead.fullName, lead.productName].filter(Boolean).join(' - '));
      setValue(lead.budget ? String(lead.budget) : '');
      setProductId(lead.productId ?? null);
      setResult(null);
    }
  }, [open]);
  const convertible = canConvertLead(lead.status);
  const m = useApiMutation({
    fn: () => api.post<ConvertResult>(`leads/${lead.id}/convert`, {
      customerId, createOpportunity: createOpp, opportunityName: createOpp ? oppName || null : null,
      estimatedValue: createOpp && value ? Number(value) : null, productId: createOpp ? productId : null,
    }),
    invalidate: [['leads'], ['customers'], ['opportunities']],
    success: t('leads.converted'),
    onSuccess: (r) => setResult(r),
  });
  return (
    <Modal open={open} onClose={onClose} title={t('leads.convertTitle')}
      footer={result ? <Button onClick={onClose}>{t('common.close')}</Button> : <><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button disabled={!convertible || (createOpp && !oppName.trim())} loading={m.isPending} onClick={() => m.mutate()}>{t('leads.convert')}</Button></>}>
      {result ? (
        <div className="space-y-3 text-sm">
          <p className="text-accent-700">{t('leads.converted')}</p>
          <div className="flex flex-wrap gap-2">
            <Button variant="secondary" onClick={() => nav(`/customers/${result.customerId}`)}>{t('leads.openCustomer')}</Button>
            {result.opportunityId && <Button variant="secondary" onClick={() => nav(`/opportunities/${result.opportunityId}`)}>{t('leads.openOpportunity')}</Button>}
          </div>
        </div>
      ) : !convertible ? (
        <p className="rounded-md bg-amber-50 px-3 py-2 text-sm text-amber-800" role="status">{t('leads.notConvertible', { status: enumLabel('leadStatus', lead.status) })}</p>
      ) : (
        <div className="space-y-3">
          <Field label={t('leads.existingCustomer')}><CustomerSelect value={customerId} onChange={(id) => setCustomerId(id)} /></Field>
          <Checkbox label={t('leads.createOpportunity')} checked={createOpp} onChange={(e) => setCreateOpp(e.target.checked)} />
          {createOpp && (
            <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
              <Field label={t('leads.opportunityName')} required className="sm:col-span-2" error={!oppName.trim() ? t('validation.required') : undefined}><Input value={oppName} onChange={(e) => setOppName(e.target.value)} /></Field>
              <Field label={t('leads.estimatedValue')}><Input type="number" min={0} step="1000" value={value} onChange={(e) => setValue(e.target.value)} /></Field>
              <Field label={t('leads.product')}><ProductSelect value={productId} onChange={setProductId} /></Field>
            </div>
          )}
        </div>
      )}
    </Modal>
  );
}

export function DuplicatesDialog({ lead, open, onClose }: { lead: Lead; open: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const q = useApiQuery<Lead[] | { items: Lead[] }>(['leads', lead.id, 'duplicates'], `leads/${lead.id}/duplicates`, undefined, open);
  const items = Array.isArray(q.data) ? q.data : q.data?.items ?? [];
  return (
    <Modal open={open} onClose={onClose} size="lg" title={t('leads.duplicates')} footer={<Button variant="secondary" onClick={onClose}>{t('common.close')}</Button>}>
      {q.isLoading ? <LoadingState /> : q.error ? <ErrorState error={q.error} /> : items.length === 0 ? <EmptyState message={t('leads.noDuplicates')} /> : (
        <ul className="divide-y divide-slate-100">
          {items.map((d) => (
            <li key={d.id} className="flex flex-wrap items-center gap-3 py-2 text-sm">
              <Link to={`/leads/${d.id}`} onClick={onClose} className="font-medium text-brand-700 hover:underline">{d.code ?? `#${d.id}`}</Link>
              <span>{d.fullName}</span>
              <span className="text-slate-500">{[d.companyName, d.phone, d.email].filter(Boolean).join(' · ')}</span>
              <StatusBadge group="leadStatus" code={d.status} />
              <GradeBadge score={d.score} grade={d.grade} />
              <span className="ml-auto text-xs text-slate-500">{formatDate(d.registeredAt ?? d.createdAt)}</span>
            </li>
          ))}
        </ul>
      )}
    </Modal>
  );
}
