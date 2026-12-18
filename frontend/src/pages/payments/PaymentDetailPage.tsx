import { useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import { Undo2 } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { useAuth } from '@/lib/auth';
import { formatDate, formatDateTime, formatMoney } from '@/lib/format';
import { useApiQuery } from '@/lib/hooks';
import { useEnumLabel } from '@/lib/i18n-helpers';
import { P } from '@/lib/permissions';
import { canRefund, pendingRefundAmount, refundableAmount, refundedAmount } from '@/lib/refunds';
import type { Payment } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { Card, InfoGrid, PageHeader } from '@/components/ui/Card';
import { StatusBadge } from '@/components/ui/Badge';
import { QueryView } from '@/components/ui/states';
import { FilesPanel } from '@/components/shared/FilesPanel';
import { PaymentProofsPanel } from '@/components/salesDocs/PaymentProofsPanel';
import { RefundDialog } from './RefundDialog';
import { RefundsTable } from './RefundsTable';

/** `GET payments/{id}`: the payment, its refunds and the refund action. */
export default function PaymentDetailPage() {
  const { id } = useParams();
  const pid = Number(id);
  const { t } = useTranslation();
  const label = useEnumLabel();
  const { can } = useAuth();
  const [refunding, setRefunding] = useState(false);
  const q = useApiQuery<Payment>(['payments', 'detail', pid], `payments/${pid}`);
  return (
    <QueryView query={q}>
      {(p) => (
        <div>
          <PageHeader backTo="/payments" title={<span className="flex items-center gap-2">{p.code ?? `#${p.id}`}<StatusBadge group="paymentStatus" code={p.status} /></span>}
            subtitle={<><Link className="text-brand-700 hover:underline" to={`/contracts/${p.contractId}`}>{p.contractCode ?? `#${p.contractId}`}</Link>{p.customerName ? ` · ${p.customerName}` : ''}</>}
            actions={can(P.PaymentsRecord) && canRefund(p) && <Button variant="secondary" icon={<Undo2 className="h-4 w-4" />} onClick={() => setRefunding(true)}>{t('refunds.action')}</Button>} />
          <div className="mb-4 grid grid-cols-1 gap-4 xl:grid-cols-3">
            <Card className="xl:col-span-2">
              <InfoGrid cols={3} items={[
                { label: t('payments.paidAt'), value: formatDate(p.paidAt) },
                { label: t('payments.method'), value: label('paymentMethod', p.method) },
                { label: t('payments.source'), value: label('paymentSource', p.source) },
                { label: t('payments.referenceNo'), value: p.referenceNo },
                { label: t('payments.recordedBy'), value: p.createdByName },
                { label: t('payments.confirmedAt'), value: p.confirmedAt ? `${formatDateTime(p.confirmedAt)}${p.confirmedByName ? ` · ${p.confirmedByName}` : ''}` : null },
                ...(p.rejectReason ? [{ label: t('payments.rejectReason'), value: p.rejectReason, full: true }] : []),
                ...(p.note ? [{ label: t('common.note'), value: <span className="whitespace-pre-wrap">{p.note}</span>, full: true }] : []),
              ]} />
            </Card>
            <Card>
              <dl className="space-y-1 text-sm" data-testid="payment-amounts">
                <div className="flex justify-between"><dt className="text-slate-500">{t('payments.amount')}</dt><dd className="tabular-nums">{formatMoney(p.amount, p.currency)}</dd></div>
                <div className="flex justify-between"><dt className="text-slate-500">{t('refunds.refunded')}</dt><dd className="tabular-nums">− {formatMoney(refundedAmount(p), p.currency)}</dd></div>
                <div className="flex justify-between"><dt className="text-slate-500">{t('refunds.pendingAmount')}</dt><dd className="tabular-nums">{formatMoney(pendingRefundAmount(p.refunds), p.currency)}</dd></div>
                <div className="flex justify-between border-t border-slate-200 pt-1 font-semibold"><dt>{t('refunds.refundable')}</dt><dd className="tabular-nums text-brand-800">{p.status === 'CONFIRMED' ? formatMoney(refundableAmount(p), p.currency) : '—'}</dd></div>
              </dl>
            </Card>
          </div>
          <Card title={t('refunds.title')} bodyClassName="p-0">
            <RefundsTable rows={p.refunds ?? []} empty={<div className="py-6 text-center text-sm text-slate-500">{t('refunds.noneForPayment')}</div>} />
          </Card>
          <div className="mt-4 space-y-4">
            <PaymentProofsPanel paymentId={p.id} />
            <FilesPanel entityType="PAYMENT" entityId={p.id} canUpload={can(P.PaymentsRecord)} />
          </div>
          {refunding && <RefundDialog paymentId={p.id} onClose={() => setRefunding(false)} />}
        </div>
      )}
    </QueryView>
  );
}
