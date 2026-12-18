import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { PaymentMethods } from '@/lib/codes';
import { formatMoney, fromDateTimeInput, toDateTimeInput } from '@/lib/format';
import { useApiMutation, useApiQuery } from '@/lib/hooks';
import { enumLabel } from '@/lib/i18n-helpers';
import type { Contract } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { EnumSelect, Field, Input, Select, Textarea } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { RemoteSelect } from '@/components/shared/RemoteSelect';

export function RecordPaymentDialog({ open, onClose, contractId }: { open: boolean; onClose: () => void; contractId?: number }) {
  const { t } = useTranslation();
  const [cid, setCid] = useState<number | null>(contractId ?? null);
  const [v, setV] = useState({ paymentScheduleId: '', amount: '', paidAt: toDateTimeInput(new Date()), method: 'BANK_TRANSFER', referenceNo: '', note: '' });
  const [touched, setTouched] = useState(false);
  useEffect(() => {
    if (open) { setCid(contractId ?? null); setTouched(false); setV({ paymentScheduleId: '', amount: '', paidAt: toDateTimeInput(new Date()), method: 'BANK_TRANSFER', referenceNo: '', note: '' }); }
  }, [open, contractId]);
  const contract = useApiQuery<Contract>(['contracts', cid], cid ? `contracts/${cid}` : null, undefined, open);
  const schedules = (contract.data?.paymentSchedules ?? []).filter((s) => s.status !== 'PAID' && s.status !== 'CANCELLED');
  const save = useApiMutation({
    fn: () => api.post('payments', {
      contractId: cid, paymentScheduleId: v.paymentScheduleId ? Number(v.paymentScheduleId) : null, amount: Number(v.amount), paidAt: fromDateTimeInput(v.paidAt),
      method: v.method, referenceNo: v.referenceNo || null, note: v.note || null,
    }),
    invalidate: [['payments'], ['contracts'], ['receivables']],
    success: t('payments.recorded'),
    onSuccess: onClose,
  });
  const amountOk = Number(v.amount) > 0;
  const invalid = !cid || !amountOk || !v.paidAt;
  return (
    <Modal open={open} onClose={onClose} title={t('payments.record')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={save.isPending} onClick={() => { setTouched(true); if (!invalid) save.mutate(); }}>{t('common.save')}</Button></>}>
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        {!contractId && (
          <Field label={t('payments.contract')} required className="sm:col-span-2" error={touched && !cid ? t('validation.required') : undefined}>
            <RemoteSelect<Contract> path="contracts" value={cid} onChange={(id) => setCid(id)} getLabel={(c) => `${c.code ?? ''} · ${c.title}${c.customerName ? ` (${c.customerName})` : ''}`} />
          </Field>
        )}
        <Field label={t('payments.installment')} className="sm:col-span-2">
          <Select value={v.paymentScheduleId} onChange={(e) => {
            const s = schedules.find((x) => String(x.id) === e.target.value);
            setV({ ...v, paymentScheduleId: e.target.value, amount: s && !v.amount ? String(s.amount - (s.paidAmount ?? 0)) : v.amount });
          }} disabled={!cid}>
            <option value="">{t('common.select')}</option>
            {schedules.map((s) => <option key={s.id} value={s.id}>{s.installmentNo}. {s.name} — {formatMoney(s.amount - (s.paidAmount ?? 0))} ({enumLabel('scheduleStatus', s.status)})</option>)}
          </Select>
        </Field>
        <Field label={t('payments.amount')} required error={touched && !amountOk ? t('validation.min', { min: 1 }) : undefined}><Input type="number" min={1} value={v.amount} onChange={(e) => setV({ ...v, amount: e.target.value })} /></Field>
        <Field label={t('payments.paidAt')} required><Input type="datetime-local" value={v.paidAt} onChange={(e) => setV({ ...v, paidAt: e.target.value })} /></Field>
        <Field label={t('payments.method')}><EnumSelect group="paymentMethod" codes={PaymentMethods} placeholder={false} value={v.method} onChange={(e) => setV({ ...v, method: e.target.value })} /></Field>
        <Field label={t('payments.referenceNo')}><Input value={v.referenceNo} maxLength={100} onChange={(e) => setV({ ...v, referenceNo: e.target.value })} /></Field>
        <Field label={t('common.note')} className="sm:col-span-2"><Textarea value={v.note} onChange={(e) => setV({ ...v, note: e.target.value })} /></Field>
      </div>
    </Modal>
  );
}
