import { Controller, useForm, type Resolver } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { RefundMethods } from '@/lib/codes';
import { applyFieldErrors } from '@/lib/errors';
import { formatMoney, todayInput } from '@/lib/format';
import { useApiMutation, useApiQuery } from '@/lib/hooks';
import { tx } from '@/lib/i18n-helpers';
import { canRefund, isRefundExceedsError, pendingRefundAmount, refundableAmount, refundBody, refundedAmount, validateRefund, type RefundForm } from '@/lib/refunds';
import type { Payment, Refund } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { EnumSelect, Field, Input, Textarea } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { MoneyInput } from '@/components/ui/MoneyInput';
import { QueryView } from '@/components/ui/states';

/** react-hook-form resolver over `validateRefund` (same rules as the API, max = what is still refundable). */
export function refundResolver(max: number, currency?: string): Resolver<RefundForm> {
  return async (values) => {
    const keys = validateRefund(values, max);
    const entries = Object.entries(keys);
    if (!entries.length) return { values, errors: {} };
    const errors = Object.fromEntries(entries.map(([k, key]) => [k, { type: 'validate', message: tx(key as string, { max: formatMoney(max, currency) }) }]));
    return { values: {}, errors };
  };
}

const blank = (): RefundForm => ({ amount: null, method: 'BANK_TRANSFER', refundedAt: todayInput(), reference: '', reason: '' });

function RefundFormBody({ payment, onClose }: { payment: Payment; onClose: () => void }) {
  const { t } = useTranslation();
  const max = refundableAmount(payment);
  const allowed = canRefund(payment);
  const form = useForm<RefundForm>({ resolver: refundResolver(max, payment.currency), defaultValues: blank() });
  const save = useApiMutation({
    fn: (v: RefundForm) => api.post<Refund>(`payments/${payment.id}/refunds`, refundBody(v)),
    invalidate: [['payments'], ['contracts'], ['receivables']],
    success: t('refunds.requested'),
    onSuccess: onClose,
    onError: (e) => {
      if (isRefundExceedsError(e)) {
        form.setError('amount', { type: 'server', message: t('errors.codes.refund_exceeds_payment') });
        return true;
      }
      return applyFieldErrors(e, form.setError, Object.keys(form.getValues()));
    },
  });
  const err = form.formState.errors;
  const submit = form.handleSubmit((v) => save.mutate(v));
  const pending = pendingRefundAmount(payment.refunds);
  return (
    <>
      <dl className="mb-3 grid grid-cols-2 gap-x-4 gap-y-1 rounded-md bg-slate-50 p-3 text-sm sm:grid-cols-4" data-testid="refund-summary">
        <div><dt className="text-xs text-slate-500">{t('payments.amount')}</dt><dd className="tabular-nums">{formatMoney(payment.amount, payment.currency)}</dd></div>
        <div><dt className="text-xs text-slate-500">{t('refunds.refunded')}</dt><dd className="tabular-nums">{formatMoney(refundedAmount(payment), payment.currency)}</dd></div>
        <div><dt className="text-xs text-slate-500">{t('refunds.pendingAmount')}</dt><dd className="tabular-nums">{formatMoney(pending, payment.currency)}</dd></div>
        <div><dt className="text-xs text-slate-500">{t('refunds.refundable')}</dt><dd className="font-semibold tabular-nums text-brand-800">{formatMoney(max, payment.currency)}</dd></div>
      </dl>
      {!allowed ? <p className="text-sm text-amber-700">{t('refunds.nothingLeft')}</p> : (
        <form id="refund-form" onSubmit={submit} className="grid grid-cols-1 gap-3 sm:grid-cols-2">
          <Field label={t('refunds.amount')} required error={err.amount?.message} hint={t('refunds.maxHint', { max: formatMoney(max, payment.currency) })}>
            <Controller control={form.control} name="amount" render={({ field }) => (
              <MoneyInput name="amount" value={field.value} onChange={field.onChange} onBlur={field.onBlur} invalid={!!err.amount} aria-label={t('refunds.amount')} />
            )} />
          </Field>
          <Field label={t('refunds.method')} required error={err.method?.message}>
            <EnumSelect group="refundMethod" codes={RefundMethods} placeholder={false} invalid={!!err.method} {...form.register('method')} />
          </Field>
          <Field label={t('refunds.refundedAt')} required error={err.refundedAt?.message}>
            <Input type="date" invalid={!!err.refundedAt} {...form.register('refundedAt')} />
          </Field>
          <Field label={t('refunds.reference')} error={err.reference?.message}>
            <Input maxLength={100} invalid={!!err.reference} {...form.register('reference')} />
          </Field>
          <Field label={t('refunds.reason')} required className="sm:col-span-2" error={err.reason?.message}>
            <Textarea maxLength={1000} invalid={!!err.reason} {...form.register('reason')} />
          </Field>
          <p className="text-xs text-slate-500 sm:col-span-2">{t('refunds.approvalNotice')}</p>
        </form>
      )}
      <div className="mt-4 flex justify-end gap-2">
        <Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button>
        {allowed && <Button loading={save.isPending} onClick={submit} data-testid="refund-submit">{t('refunds.submit')}</Button>}
      </div>
    </>
  );
}

/** Refund request for a CONFIRMED payment. Loads `GET payments/{id}` so pending refunds count against the maximum. */
export function RefundDialog({ paymentId, onClose }: { paymentId: number | null; onClose: () => void }) {
  const { t } = useTranslation();
  const q = useApiQuery<Payment>(['payments', 'detail', paymentId], paymentId ? `payments/${paymentId}` : null);
  return (
    <Modal open={!!paymentId} onClose={onClose} size="lg" title={t('refunds.dialogTitle', { code: q.data?.code ?? '' })}>
      <QueryView query={q}>{(p) => <RefundFormBody key={`${p.id}-${p.rowVersion ?? ''}`} payment={p} onClose={onClose} />}</QueryView>
    </Modal>
  );
}
