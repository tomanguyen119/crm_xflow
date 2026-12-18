import { useState } from 'react';
import { Link } from 'react-router-dom';
import { Check, Plus, Undo2, X } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { PaymentStatuses } from '@/lib/codes';
import { formatDate, formatMoney } from '@/lib/format';
import { useApiMutation, useListParams, usePaged } from '@/lib/hooks';
import { useEnumLabel } from '@/lib/i18n-helpers';
import { P } from '@/lib/permissions';
import { canConfirmPayment } from '@/lib/payments';
import { canRefund } from '@/lib/refunds';
import type { Payment } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { Card, PageHeader } from '@/components/ui/Card';
import { DataTable, Pagination } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { EnumSelect } from '@/components/ui/form';
import { ConfirmDialog, PromptDialog } from '@/components/ui/Modal';
import { StatusBadge } from '@/components/ui/Badge';
import { CustomerSelect } from '@/components/shared/pickers';
import { PaymentsNav } from './PaymentsNav';
import { RecordPaymentDialog } from './RecordPaymentDialog';
import { RefundDialog } from './RefundDialog';

export default function PaymentsPage() {
  const { t } = useTranslation();
  const label = useEnumLabel();
  const { can, user } = useAuth();
  const lp = useListParams({ sortBy: 'paidAt' });
  const list = usePaged<Payment>('payments', lp.query);
  const [recording, setRecording] = useState(false);
  const [confirming, setConfirming] = useState<Payment | null>(null);
  const [rejecting, setRejecting] = useState<Payment | null>(null);
  const [refunding, setRefunding] = useState<number | null>(null);
  const inv = [['payments'], ['contracts'], ['receivables']];
  const confirm = useApiMutation({ fn: (id: number) => api.post(`payments/${id}/confirm`), invalidate: inv, success: t('payments.confirmed'), onSuccess: () => setConfirming(null) });
  const reject = useApiMutation({ fn: ({ id, reason }: { id: number; reason: string }) => api.post(`payments/${id}/reject`, { reason }), invalidate: inv, success: t('payments.rejected'), onSuccess: () => setRejecting(null) });
  const f = lp.params.filters;
  return (
    <div>
      <PageHeader title={t('payments.title')} actions={can(P.PaymentsRecord) && <Button icon={<Plus className="h-4 w-4" />} onClick={() => setRecording(true)}>{t('payments.record')}</Button>} />
      <PaymentsNav />
      <Card bodyClassName="p-0">
        <FilterBar search={lp.params.search} onSearch={lp.setSearch} onReset={lp.reset}>
          <FilterItem label={t('common.status')} className="w-48"><EnumSelect group="paymentStatus" codes={PaymentStatuses} placeholder={t('common.all')} value={f.status ?? ''} onChange={(e) => lp.setFilter('status', e.target.value)} /></FilterItem>
          <FilterItem label={t('payments.customer')} className="w-60"><CustomerSelect value={f.customerId ? Number(f.customerId) : null} onChange={(v) => lp.setFilter('customerId', v ? String(v) : '')} /></FilterItem>
        </FilterBar>
        <DataTable<Payment>
          rows={list.data?.items} loading={list.isLoading} fetching={list.isFetching} error={list.error} onRetry={() => void list.refetch()}
          sortBy={lp.params.sortBy} sortDesc={lp.params.sortDesc} onSort={lp.toggleSort}
          columns={[
            { key: 'code', header: t('common.code'), render: (p) => <Link className="font-mono text-xs text-brand-700 hover:underline" to={`/payments/${p.id}`}>{p.code ?? `#${p.id}`}</Link> },
            { key: 'contract', header: t('payments.contract'), render: (p) => <Link className="text-brand-700 hover:underline" to={`/contracts/${p.contractId}`}>{p.contractCode ?? `#${p.contractId}`}</Link> },
            { key: 'customerName', header: t('payments.customer'), render: (p) => p.customerName ?? (p.customerId ? `#${p.customerId}` : '—') },
            { key: 'paidAt', header: t('payments.paidAt'), sortable: true, render: (p) => formatDate(p.paidAt) },
            { key: 'amount', header: t('payments.amount'), sortable: true, align: 'right', render: (p) => formatMoney(p.amount, p.currency) },
            { key: 'refundedAmount', header: t('refunds.refunded'), align: 'right', render: (p) => (p.refundedAmount ? <span className="tabular-nums text-amber-700">− {formatMoney(p.refundedAmount, p.currency)}</span> : '—') },
            { key: 'method', header: t('payments.method'), render: (p) => label('paymentMethod', p.method) },
            { key: 'source', header: t('payments.source'), render: (p) => label('paymentSource', p.source) },
            { key: 'referenceNo', header: t('payments.referenceNo') },
            { key: 'createdByName', header: t('payments.recordedBy'), render: (p) => p.createdByName ?? '—' },
            { key: 'status', header: t('common.status'), render: (p) => <span title={p.rejectReason ?? undefined}><StatusBadge group="paymentStatus" code={p.status} /></span> },
            {
              key: 'actions', header: '', align: 'right', render: (p) => (
                <div className="flex justify-end gap-1">
                  {p.status === 'PENDING_CONFIRMATION' && can(P.PaymentsConfirm) && <>
                    {canConfirmPayment(p, user?.id) ? <Button size="sm" variant="accent" icon={<Check className="h-4 w-4" />} onClick={() => setConfirming(p)}>{t('payments.confirm')}</Button> : (
                      <span title={t('payments.ownPaymentHint')} data-testid="confirm-own-disabled"><Button size="sm" variant="accent" disabled icon={<Check className="h-4 w-4" />}>{t('payments.confirm')}</Button></span>
                    )}
                    <Button size="sm" variant="secondary" icon={<X className="h-4 w-4" />} onClick={() => setRejecting(p)}>{t('payments.reject')}</Button>
                  </>}
                  {can(P.PaymentsRecord) && canRefund(p) && <Button size="sm" variant="secondary" icon={<Undo2 className="h-4 w-4" />} onClick={() => setRefunding(p.id)}>{t('refunds.action')}</Button>}
                </div>
              ),
            },
          ]}
        />
        {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
      </Card>
      <RecordPaymentDialog open={recording} onClose={() => setRecording(false)} />
      {refunding && <RefundDialog paymentId={refunding} onClose={() => setRefunding(null)} />}
      <ConfirmDialog open={!!confirming} onClose={() => setConfirming(null)} loading={confirm.isPending} message={confirming ? `${t('payments.confirm')} ${confirming.code ?? ''} — ${formatMoney(confirming.amount)}?` : ''} onConfirm={() => confirming && confirm.mutate(confirming.id)} />
      <PromptDialog open={!!rejecting} onClose={() => setRejecting(null)} required danger loading={reject.isPending} title={t('payments.reject')} label={t('payments.rejectReason')} onSubmit={(reason) => rejecting && reject.mutate({ id: rejecting.id, reason })} />
    </div>
  );
}
