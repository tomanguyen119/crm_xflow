import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { Check, Paperclip, X } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { PaymentMethods } from '@/lib/codes';
import { formatDate, formatDateTime, formatMoney } from '@/lib/format';
import { useApiMutation, usePaged } from '@/lib/hooks';
import { P } from '@/lib/permissions';
import type { PaymentProof } from '@/types/salesDocs';
import { Button } from '@/components/ui/Button';
import { Card } from '@/components/ui/Card';
import { DataTable } from '@/components/ui/DataTable';
import { EnumSelect, Field, Input, Textarea } from '@/components/ui/form';
import { Modal, PromptDialog } from '@/components/ui/Modal';
import { FilesPanel } from '@/components/shared/FilesPanel';
import { DocBadge } from './DocBadge';

function RecordDialog({ proof, onClose }: { proof: PaymentProof | null; onClose: () => void }) {
  const { t } = useTranslation();
  const [v, setV] = useState({ amount: '', method: 'BANK_TRANSFER', note: '' });
  useEffect(() => { if (proof) setV({ amount: String(proof.amount), method: 'BANK_TRANSFER', note: '' }); }, [proof]);
  const m = useApiMutation({
    fn: () => api.post<PaymentProof>(`payment-proofs/${proof!.id}/record`, { amount: Number(v.amount), method: v.method, note: v.note.trim() || null }),
    invalidate: [['payment-proofs'], ['contracts'], ['payments'], ['receivables']], success: t('salesDocs.proof.recorded'), onSuccess: onClose,
  });
  const ok = Number(v.amount) > 0;
  return (
    <Modal open={!!proof} onClose={onClose} size="sm" title={t('salesDocs.proof.record')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={m.isPending} disabled={!ok} onClick={() => m.mutate()}>{t('salesDocs.proof.record')}</Button></>}>
      <div className="space-y-3">
        <p className="text-sm text-slate-600">{t('salesDocs.proof.recordHint')}</p>
        <Field label={t('payments.amount')} required><Input type="number" min={0} value={v.amount} onChange={(e) => setV({ ...v, amount: e.target.value })} /></Field>
        <Field label={t('payments.method')}><EnumSelect group="paymentMethod" codes={PaymentMethods} placeholder={false} value={v.method} onChange={(e) => setV({ ...v, method: e.target.value })} /></Field>
        <Field label={t('common.note')}><Textarea rows={2} value={v.note} maxLength={1000} onChange={(e) => setV({ ...v, note: e.target.value })} /></Field>
      </div>
    </Modal>
  );
}

/** Transfer receipts sent by the customer (portal) for a contract or a payment: review files, record a pending payment or reject. */
export function PaymentProofsPanel({ contractId, paymentId }: { contractId?: number; paymentId?: number }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const list = usePaged<PaymentProof>('payment-proofs', { contractId: contractId ?? undefined, paymentId: paymentId ?? undefined, pageSize: 50 });
  const [recording, setRecording] = useState<PaymentProof | null>(null);
  const [rejecting, setRejecting] = useState<PaymentProof | null>(null);
  const [open, setOpen] = useState<number | null>(null);
  const reject = useApiMutation({
    fn: (note: string) => api.post(`payment-proofs/${rejecting!.id}/reject`, { note }),
    invalidate: [['payment-proofs']], success: t('salesDocs.proof.rejected'), onSuccess: () => setRejecting(null),
  });
  const rows = list.data?.items ?? [];
  const canRecord = can(P.PaymentsRecord);
  return (
    <div className="space-y-4">
      <Card title={t('salesDocs.proof.title')} bodyClassName="p-0">
        <DataTable<PaymentProof> rows={rows} loading={list.isLoading} error={list.error} onRowClick={(p) => setOpen(open === p.id ? null : p.id)}
          empty={<div className="py-6 text-center text-sm text-slate-500">{t('salesDocs.proof.empty')}</div>}
          columns={[
            { key: 'createdAt', header: t('salesDocs.proof.submittedAt'), render: (p) => <div>{formatDateTime(p.createdAt)}<div className="text-xs text-slate-500">{p.submittedByName}</div></div> },
            ...(contractId ? [] : [{ key: 'contractCode', header: t('payments.contract'), render: (p: PaymentProof) => <Link className="text-brand-700 hover:underline" to={`/contracts/${p.contractId}`}>{p.contractCode}</Link> }]),
            { key: 'installment', header: t('salesDocs.proof.installment'), render: (p) => p.installmentName ?? `#${p.installmentNo}` },
            { key: 'amount', header: t('payments.amount'), align: 'right', render: (p) => formatMoney(p.amount, p.currency) },
            { key: 'paidAt', header: t('payments.paidAt'), render: (p) => formatDate(p.paidAt) },
            { key: 'referenceNo', header: t('payments.referenceNo') },
            { key: 'fileCount', header: t('salesDocs.proof.files'), render: (p) => <span className="inline-flex items-center gap-1"><Paperclip className="h-3.5 w-3.5" />{p.fileCount}</span> },
            { key: 'status', header: t('common.status'), render: (p) => (
              <div><DocBadge kind="proof" code={p.status} />
                {p.paymentId && <div className="text-xs"><Link className="text-brand-700 hover:underline" to={`/payments/${p.paymentId}`}>{p.paymentCode ?? `#${p.paymentId}`}</Link></div>}
                {p.rejectReason && <div className="text-xs text-red-600">{p.rejectReason}</div>}</div>
            ) },
            { key: 'actions', header: '', render: (p) => p.status === 'SUBMITTED' && canRecord && (
              <span className="flex justify-end gap-1" onClick={(e) => e.stopPropagation()}>
                <Button size="sm" variant="ghost" icon={<Check className="h-4 w-4" />} onClick={() => setRecording(p)}>{t('salesDocs.proof.record')}</Button>
                <Button size="sm" variant="ghost" icon={<X className="h-4 w-4" />} onClick={() => setRejecting(p)}>{t('salesDocs.proof.reject')}</Button>
              </span>
            ) },
          ]} />
      </Card>
      {open && rows.some((r) => r.id === open) && <FilesPanel entityType="PAYMENT_PROOF" entityId={open} canUpload={false} />}
      <RecordDialog proof={recording} onClose={() => setRecording(null)} />
      <PromptDialog open={!!rejecting} onClose={() => setRejecting(null)} loading={reject.isPending} danger required title={t('salesDocs.proof.reject')} label={t('salesDocs.proof.rejectReason')}
        onSubmit={(note) => reject.mutate(note)} />
    </div>
  );
}
