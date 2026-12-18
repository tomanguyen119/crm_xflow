import { useState, type ReactNode } from 'react';
import { Link } from 'react-router-dom';
import { Check, Undo2, X } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { formatDate, formatDateTime, formatMoney } from '@/lib/format';
import { useApiMutation } from '@/lib/hooks';
import { useEnumLabel } from '@/lib/i18n-helpers';
import { P } from '@/lib/permissions';
import { canApproveRefund, isOwnRefund } from '@/lib/refunds';
import type { Refund } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { DataTable, type Column } from '@/components/ui/DataTable';
import { PromptDialog } from '@/components/ui/Modal';
import { StatusBadge } from '@/components/ui/Badge';

interface Props {
  rows: Refund[] | undefined;
  loading?: boolean;
  fetching?: boolean;
  error?: unknown;
  onRetry?: () => void;
  /** Payment/contract/customer columns (the refunds page); off on the payment detail. */
  showPayment?: boolean;
  empty?: ReactNode;
}

/** Refund rows with approve / reject (payments.confirm; the requester cannot decide — separation of duties) and withdraw (the requester). */
export function RefundsTable({ rows, loading, fetching, error, onRetry, showPayment, empty }: Props) {
  const { t } = useTranslation();
  const label = useEnumLabel();
  const { can, user } = useAuth();
  const [approving, setApproving] = useState<Refund | null>(null);
  const [rejecting, setRejecting] = useState<Refund | null>(null);
  const inv = [['payments'], ['contracts'], ['receivables']];
  const approve = useApiMutation({
    fn: ({ id, note }: { id: number; note: string }) => api.post(`payments/refunds/${id}/approve`, { note: note || null }),
    invalidate: inv, success: t('refunds.approved'), onSuccess: () => setApproving(null),
  });
  const reject = useApiMutation({
    fn: ({ id, note }: { id: number; note: string }) => api.post(`payments/refunds/${id}/reject`, { note }),
    invalidate: inv, success: t('refunds.rejected'), onSuccess: () => setRejecting(null),
  });
  const [withdrawing, setWithdrawing] = useState<Refund | null>(null);
  const withdraw = useApiMutation({
    fn: ({ id, note }: { id: number; note: string }) => api.post(`payments/refunds/${id}/cancel`, { note: note || null }),
    invalidate: inv, success: t('refunds.withdrawn'), onSuccess: () => setWithdrawing(null),
  });
  const mayDecide = can(P.PaymentsConfirm);
  const mayWithdraw = (r: Refund) => isOwnRefund(r, user?.id) && can(P.PaymentsRecord);
  const summary = (r: Refund | null) => r && (
    <p className="mb-3 text-sm text-slate-600">
      {t('refunds.decisionSummary', { payment: r.paymentCode ?? `#${r.paymentId}`, amount: formatMoney(r.amount), method: label('refundMethod', r.method) })}
      <br /><span className="text-slate-500">{t('refunds.reason')}: {r.reason}</span>
    </p>
  );
  const columns: Column<Refund>[] = [
    ...(showPayment ? [
      { key: 'payment', header: t('refunds.payment'), render: (r: Refund) => <Link className="font-mono text-xs text-brand-700 hover:underline" to={`/payments/${r.paymentId}`}>{r.paymentCode ?? `#${r.paymentId}`}</Link> },
      { key: 'contract', header: t('payments.contract'), render: (r: Refund) => <Link className="text-brand-700 hover:underline" to={`/contracts/${r.contractId}`}>{r.contractCode ?? `#${r.contractId}`}</Link> },
      { key: 'customerName', header: t('payments.customer'), render: (r: Refund) => r.customerName ?? '—' },
    ] : []),
    { key: 'refundedAt', header: t('refunds.refundedAt'), render: (r) => formatDate(r.refundedAt) },
    { key: 'amount', header: t('refunds.amount'), align: 'right', render: (r) => <span className="tabular-nums">{formatMoney(r.amount)}</span> },
    { key: 'method', header: t('refunds.method'), render: (r) => label('refundMethod', r.method) },
    { key: 'reference', header: t('refunds.reference'), render: (r) => r.reference || '—' },
    { key: 'reason', header: t('refunds.reason'), render: (r) => <span className="line-clamp-2 max-w-xs" title={r.reason}>{r.reason}</span> },
    { key: 'requested', header: t('refunds.requestedBy'), render: (r) => <div><div>{r.requestedByName ?? '—'}</div><div className="text-xs text-slate-500">{formatDateTime(r.requestedAt)}</div></div> },
    { key: 'status', header: t('common.status'), render: (r) => (
      <div className="flex flex-col items-start gap-0.5">
        <StatusBadge group="refundStatus" code={r.status} />
        {r.decidedAt && <span className="text-xs text-slate-500">{r.decidedByName ?? ''} · {formatDateTime(r.decidedAt)}</span>}
        {r.decisionNote && <span className="max-w-xs text-xs text-slate-500" title={r.decisionNote}>{r.decisionNote}</span>}
      </div>
    ) },
    { key: 'actions', header: '', align: 'right', render: (r) => r.status === 'PENDING_APPROVAL' && (mayDecide || mayWithdraw(r)) && (
      <div className="flex justify-end gap-1">
        {mayWithdraw(r) && <Button size="sm" variant="secondary" icon={<Undo2 className="h-4 w-4" />} onClick={() => setWithdrawing(r)}>{t('refunds.withdraw')}</Button>}
        {mayDecide && (canApproveRefund(r, user?.id) ? <Button size="sm" variant="accent" icon={<Check className="h-4 w-4" />} onClick={() => setApproving(r)}>{t('refunds.approve')}</Button> : (
          <span title={isOwnRefund(r, user?.id) ? t('refunds.ownRefundHint') : undefined} data-testid="approve-own-disabled">
            <Button size="sm" variant="accent" disabled icon={<Check className="h-4 w-4" />}>{t('refunds.approve')}</Button>
          </span>
        ))}
        {mayDecide && !isOwnRefund(r, user?.id) && <Button size="sm" variant="secondary" icon={<X className="h-4 w-4" />} onClick={() => setRejecting(r)}>{t('refunds.reject')}</Button>}
      </div>
    ) },
  ];
  return (
    <>
      <DataTable<Refund> rows={rows} loading={loading} fetching={fetching} error={error} onRetry={onRetry} empty={empty} columns={columns} />
      <PromptDialog open={!!approving} onClose={() => setApproving(null)} loading={approve.isPending} title={t('refunds.approveTitle')} label={t('refunds.approveNote')}
        confirmLabel={t('refunds.approve')} onSubmit={(note) => approving && approve.mutate({ id: approving.id, note })}>{summary(approving)}</PromptDialog>
      <PromptDialog open={!!rejecting} onClose={() => setRejecting(null)} required danger loading={reject.isPending} title={t('refunds.rejectTitle')} label={t('refunds.rejectNote')}
        confirmLabel={t('refunds.reject')} onSubmit={(note) => rejecting && reject.mutate({ id: rejecting.id, note })}>{summary(rejecting)}</PromptDialog>
      <PromptDialog open={!!withdrawing} onClose={() => setWithdrawing(null)} danger loading={withdraw.isPending} title={t('refunds.withdrawTitle')} label={t('refunds.withdrawNote')}
        confirmLabel={t('refunds.withdraw')} onSubmit={(note) => withdrawing && withdraw.mutate({ id: withdrawing.id, note })}>{summary(withdrawing)}</PromptDialog>
    </>
  );
}
