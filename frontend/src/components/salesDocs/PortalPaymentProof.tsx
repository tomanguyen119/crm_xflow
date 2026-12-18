import { useEffect, useRef, useState } from 'react';
import { Upload } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { formatDate, formatDateTime, formatMoney, todayInput } from '@/lib/format';
import { useApiMutation, useApiQuery } from '@/lib/hooks';
import type { PaymentProof } from '@/types/salesDocs';
import { Button } from '@/components/ui/Button';
import { Card } from '@/components/ui/Card';
import { DataTable } from '@/components/ui/DataTable';
import { Field, Input, Textarea } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { DocBadge } from './DocBadge';

export const MAX_PROOF_FILES = 5;

export interface ProofReceivable { paymentScheduleId: number; contractCode: string; installmentName: string; remainingAmount: number }

/** Portal: the customer sends a transfer receipt (ủy nhiệm chi) for one of their own open installments. */
export function PortalPaymentProofDialog({ receivable, onClose }: { receivable: ProofReceivable | null; onClose: () => void }) {
  const { t } = useTranslation();
  const input = useRef<HTMLInputElement>(null);
  const [v, setV] = useState({ amount: '', paidAt: todayInput(), referenceNo: '', note: '' });
  const [files, setFiles] = useState<File[]>([]);
  const [touched, setTouched] = useState(false);
  useEffect(() => {
    if (!receivable) return;
    setV({ amount: String(receivable.remainingAmount), paidAt: todayInput(), referenceNo: '', note: '' });
    setFiles([]); setTouched(false);
  }, [receivable]);
  const m = useApiMutation({
    fn: () => {
      const fd = new FormData();
      fd.append('paymentScheduleId', String(receivable!.paymentScheduleId));
      fd.append('amount', v.amount);
      fd.append('paidAt', v.paidAt);
      if (v.referenceNo.trim()) fd.append('referenceNo', v.referenceNo.trim());
      if (v.note.trim()) fd.append('note', v.note.trim());
      files.forEach((f) => fd.append('files', f));
      return api.post<PaymentProof>('portal/payment-proofs', fd);
    },
    invalidate: [['portal-payment-proofs']], success: t('salesDocs.proof.portalSent'), onSuccess: onClose,
  });
  const amount = Number(v.amount);
  const amountOk = amount > 0 && (!receivable || amount <= receivable.remainingAmount);
  const filesOk = files.length >= 1 && files.length <= MAX_PROOF_FILES;
  const valid = amountOk && filesOk && !!v.paidAt;
  return (
    <Modal open={!!receivable} onClose={onClose} title={t('salesDocs.proof.portalTitle')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button icon={<Upload className="h-4 w-4" />} loading={m.isPending} onClick={() => { setTouched(true); if (valid) m.mutate(); }}>{t('salesDocs.proof.portalSend')}</Button></>}>
      {receivable && (
        <div className="space-y-3">
          <p className="text-sm text-slate-600">{receivable.contractCode} · {receivable.installmentName} · {t('salesDocs.proof.remaining', { amount: formatMoney(receivable.remainingAmount) })}</p>
          <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
            <Field label={t('payments.amount')} required error={touched && !amountOk ? t('salesDocs.proof.amountError') : undefined}>
              <Input type="number" min={0} value={v.amount} onChange={(e) => setV({ ...v, amount: e.target.value })} />
            </Field>
            <Field label={t('payments.paidAt')} required><Input type="date" value={v.paidAt} max={todayInput()} onChange={(e) => setV({ ...v, paidAt: e.target.value })} /></Field>
          </div>
          <Field label={t('payments.referenceNo')}><Input value={v.referenceNo} maxLength={100} onChange={(e) => setV({ ...v, referenceNo: e.target.value })} /></Field>
          <Field label={t('common.note')}><Textarea rows={2} value={v.note} maxLength={1000} onChange={(e) => setV({ ...v, note: e.target.value })} /></Field>
          <Field label={t('salesDocs.proof.files')} required hint={t('salesDocs.proof.filesHint', { max: MAX_PROOF_FILES })} error={touched && !filesOk ? t('salesDocs.proof.filesError', { max: MAX_PROOF_FILES }) : undefined}>
            <div className="space-y-1">
              <input ref={input} data-testid="proof-files" type="file" multiple accept=".pdf,.png,.jpg,.jpeg" className="hidden"
                onChange={(e) => { const picked = Array.from(e.target.files ?? []); setFiles((fs) => [...fs, ...picked].slice(0, MAX_PROOF_FILES)); e.target.value = ''; }} />
              <Button size="sm" variant="secondary" icon={<Upload className="h-4 w-4" />} disabled={files.length >= MAX_PROOF_FILES} onClick={() => input.current?.click()}>{t('salesDocs.proof.chooseFiles')}</Button>
              <ul className="text-sm">{files.map((f, i) => (
                <li key={`${f.name}-${i}`} className="flex items-center justify-between">{f.name}
                  <button type="button" className="text-xs text-red-600 hover:underline" onClick={() => setFiles((fs) => fs.filter((_, n) => n !== i))}>{t('common.delete')}</button></li>
              ))}</ul>
            </div>
          </Field>
        </div>
      )}
    </Modal>
  );
}

/** Portal: receipts already sent by the customer and what happened to them. */
export function PortalPaymentProofsCard({ className }: { className?: string }) {
  const { t } = useTranslation();
  const q = useApiQuery<PaymentProof[]>(['portal-payment-proofs'], 'portal/payment-proofs');
  const rows = Array.isArray(q.data) ? q.data : [];
  if (!q.isLoading && rows.length === 0) return null;
  return (
    <Card title={t('salesDocs.proof.portalList')} bodyClassName="p-0" className={className}>
      <DataTable<PaymentProof> rows={rows} loading={q.isLoading} columns={[
        { key: 'createdAt', header: t('salesDocs.proof.submittedAt'), render: (p) => formatDateTime(p.createdAt) },
        { key: 'installment', header: t('portal.installment'), render: (p) => <div><div>{p.installmentName}</div><div className="text-xs text-slate-500">{p.contractCode}</div></div> },
        { key: 'amount', header: t('payments.amount'), align: 'right', render: (p) => formatMoney(p.amount, p.currency) },
        { key: 'paidAt', header: t('payments.paidAt'), render: (p) => formatDate(p.paidAt) },
        { key: 'status', header: t('common.status'), render: (p) => <div><DocBadge kind="proof" code={p.status} />{p.rejectReason && <div className="text-xs text-red-600">{p.rejectReason}</div>}</div> },
      ]} />
    </Card>
  );
}
