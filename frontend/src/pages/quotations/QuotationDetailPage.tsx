import { useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { Check, Copy, FileDown, FileSignature, Mail, Pencil, Send, ThumbsDown, ThumbsUp, Upload, X } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { errorMessage } from '@/lib/errors';
import { formatDate, formatDateTime, formatMoney } from '@/lib/format';
import { useApiMutation, useApiQuery } from '@/lib/hooks';
import { useEnumLabel } from '@/lib/i18n-helpers';
import { P } from '@/lib/permissions';
import { useToast } from '@/lib/toast';
import type { Quotation, QuotationItem } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { Card, InfoGrid, PageHeader } from '@/components/ui/Card';
import { StatusBadge } from '@/components/ui/Badge';
import { DataTable } from '@/components/ui/DataTable';
import { ConfirmDialog, PromptDialog } from '@/components/ui/Modal';
import { QueryView } from '@/components/ui/states';
import { ActivityTimeline } from '@/components/shared/ActivityTimeline';
import { FilesPanel } from '@/components/shared/FilesPanel';
import { useUserName } from '@/components/shared/pickers';
import { QuotationSendEmailDialog, QuotationTrackingCard, SHAREABLE_QUOTATION_STATUSES } from '@/components/salesDocs/QuotationShare';
import { PackageLineTag } from '@/components/products/PackageLine';

type Action = 'submit' | 'approve' | 'reject' | 'send' | 'accept' | 'decline' | 'new-version';

export default function QuotationDetailPage() {
  const { id } = useParams();
  const qid = Number(id);
  const { t } = useTranslation();
  const label = useEnumLabel();
  const { can } = useAuth();
  const toast = useToast();
  const nav = useNavigate();
  const userName = useUserName();
  const q = useApiQuery<Quotation>(['quotations', qid], `quotations/${qid}`);
  const [confirm, setConfirm] = useState<Action | null>(null);
  const [prompt, setPrompt] = useState<'approve' | 'reject' | null>(null);
  const [emailOpen, setEmailOpen] = useState(false);
  const act = useApiMutation({
    fn: ({ action, note }: { action: Action; note?: string }) => api.post<Quotation>(`quotations/${qid}/${action}`, action === 'approve' || action === 'reject' ? { note: note || null } : undefined),
    invalidate: [['quotations'], ['opportunities']],
    success: t('quotations.actionDone'),
    onSuccess: (r, v) => {
      setConfirm(null);
      setPrompt(null);
      if (v.action === 'new-version' && r?.id && r.id !== qid) nav(`/quotations/${r.id}/edit`);
    },
  });
  const pdf = (code?: string) => api.download(`quotations/${qid}/pdf`, `${code ?? 'quotation'}.pdf`).catch((e) => toast.error(errorMessage(e)));
  return (
    <QueryView query={q}>
      {(x) => {
        const s = x.status;
        const editable = s === 'DRAFT' || s === 'REJECTED';
        const buttons = [
          editable && can(P.QuotationsUpdate) && <Button key="edit" variant="secondary" icon={<Pencil className="h-4 w-4" />} onClick={() => nav(`/quotations/${qid}/edit`)}>{t('common.edit')}</Button>,
          editable && can({ anyOf: [P.QuotationsUpdate, P.QuotationsCreate] }) && <Button key="submit" icon={<Upload className="h-4 w-4" />} onClick={() => setConfirm('submit')}>{t('quotations.submit')}</Button>,
          s === 'PENDING_APPROVAL' && can(P.QuotationsApprove) && <Button key="approve" variant="accent" icon={<Check className="h-4 w-4" />} onClick={() => setPrompt('approve')}>{t('quotations.approve')}</Button>,
          s === 'PENDING_APPROVAL' && can(P.QuotationsApprove) && <Button key="reject" variant="danger" icon={<X className="h-4 w-4" />} onClick={() => setPrompt('reject')}>{t('quotations.reject')}</Button>,
          SHAREABLE_QUOTATION_STATUSES.includes(s) && can(P.QuotationsSend) && <Button key="email" icon={<Mail className="h-4 w-4" />} onClick={() => setEmailOpen(true)}>{t('salesDocs.quotation.sendEmail')}</Button>,
          s === 'APPROVED' && can(P.QuotationsSend) && <Button key="send" variant="secondary" icon={<Send className="h-4 w-4" />} onClick={() => setConfirm('send')}>{t('quotations.send')}</Button>,
          s === 'SENT' && can({ anyOf: [P.QuotationsSend, P.QuotationsUpdate] }) && <Button key="accept" variant="accent" icon={<ThumbsUp className="h-4 w-4" />} onClick={() => setConfirm('accept')}>{t('quotations.accept')}</Button>,
          s === 'SENT' && can({ anyOf: [P.QuotationsSend, P.QuotationsUpdate] }) && <Button key="decline" variant="secondary" icon={<ThumbsDown className="h-4 w-4" />} onClick={() => setConfirm('decline')}>{t('quotations.decline')}</Button>,
          ['APPROVED', 'SENT', 'REJECTED', 'DECLINED', 'EXPIRED'].includes(s) && can(P.QuotationsCreate) && <Button key="nv" variant="secondary" icon={<Copy className="h-4 w-4" />} onClick={() => setConfirm('new-version')}>{t('quotations.newVersion')}</Button>,
          s === 'ACCEPTED' && can(P.ContractsCreate) && <Button key="contract" icon={<FileSignature className="h-4 w-4" />} onClick={() => nav(`/contracts/new?quotationId=${qid}`)}>{t('quotations.createContract')}</Button>,
          <Button key="pdf" variant="secondary" icon={<FileDown className="h-4 w-4" />} onClick={() => void pdf(x.code)}>{t('quotations.pdf')}</Button>,
        ].filter(Boolean);
        return (
          <div>
            <PageHeader backTo="/quotations" title={<span className="flex items-center gap-2">{x.title}<StatusBadge group="quotationStatus" code={s} /></span>}
              subtitle={<>{x.code} · {t('quotations.version')} {x.versionNo} · <Link className="text-brand-700 hover:underline" to={`/customers/${x.customerId}`}>{x.customerName ?? `#${x.customerId}`}</Link></>}
              actions={buttons} />
            <div className="grid grid-cols-1 gap-4 xl:grid-cols-3">
              <div className="space-y-4 xl:col-span-2">
                <Card title={t('quotations.items')} bodyClassName="p-0">
                  <DataTable<QuotationItem> rows={x.items} rowKey={(r, i) => r.id ?? i} columns={[
                    { key: 'lineNumber', header: '#', render: (r) => r.lineNumber },
                    { key: 'description', header: t('quotations.description'), render: (r) => <div><div className="font-medium">{r.description}</div><div className="text-xs text-slate-500">{label('itemType', r.itemType)}{r.phase ? ` · ${r.phase}` : ''}</div><PackageLineTag item={r} /></div> },
                    { key: 'quantity', header: t('quotations.quantity'), align: 'right', render: (r) => `${r.quantity} ${r.unit}` },
                    { key: 'unitPrice', header: t('quotations.unitPrice'), align: 'right', render: (r) => formatMoney(r.unitPrice, x.currency) },
                    { key: 'discountPercent', header: t('quotations.discount'), align: 'right' },
                    { key: 'vatPercent', header: t('quotations.vat'), align: 'right' },
                    { key: 'lineTotal', header: t('quotations.lineTotal'), align: 'right', render: (r) => <span className="font-medium">{formatMoney(r.lineTotal, x.currency)}</span> },
                  ]} />
                  <div className="flex justify-end border-t border-slate-100 p-4">
                    <dl className="w-full max-w-sm space-y-1 text-sm">
                      <div className="flex justify-between"><dt className="text-slate-500">{t('quotations.subTotal')}</dt><dd className="tabular-nums">{formatMoney(x.subTotal, x.currency)}</dd></div>
                      <div className="flex justify-between"><dt className="text-slate-500">{t('quotations.discountAmount')} {x.headerDiscountPercent ? `(${t('quotations.headerDiscount')}: ${x.headerDiscountPercent}%)` : ''}</dt><dd className="tabular-nums">− {formatMoney(x.discountAmount, x.currency)}</dd></div>
                      <div className="flex justify-between"><dt className="text-slate-500">{t('quotations.vatAmount')}</dt><dd className="tabular-nums">{formatMoney(x.vatAmount, x.currency)}</dd></div>
                      <div className="flex justify-between border-t border-slate-200 pt-1 text-base font-semibold"><dt>{t('quotations.totalAmount')}</dt><dd className="tabular-nums text-brand-800">{formatMoney(x.totalAmount, x.currency)}</dd></div>
                    </dl>
                  </div>
                </Card>
                <Card title={t('common.details')}>
                  <InfoGrid items={[
                    { label: t('quotations.paymentTerms'), value: x.paymentTerms && <span className="whitespace-pre-wrap">{x.paymentTerms}</span>, full: true },
                    { label: t('quotations.notes'), value: x.notes && <span className="whitespace-pre-wrap">{x.notes}</span>, full: true },
                    ...(x.approvalNote ? [{ label: t('quotations.approvalNote'), value: x.approvalNote, full: true }] : []),
                  ]} />
                </Card>
                <ActivityTimeline entityType="QUOTATION" entityId={x.id} customerId={x.customerId} />
                <FilesPanel entityType="QUOTATION" entityId={x.id} canUpload={can(P.QuotationsUpdate)} />
              </div>
              <div className="space-y-4">
                <Card title={t('common.details')}>
                  <InfoGrid cols={1} items={[
                    { label: t('quotations.type'), value: label('quotationType', x.quotationType) },
                    { label: t('quotations.issueDate'), value: formatDate(x.issueDate) },
                    { label: t('quotations.validUntil'), value: formatDate(x.validUntil) },
                    { label: t('quotations.opportunity'), value: x.opportunityId ? <Link className="text-brand-700 hover:underline" to={`/opportunities/${x.opportunityId}`}>{x.opportunityName ?? `#${x.opportunityId}`}</Link> : null },
                    { label: t('quotations.owner'), value: userName(x.ownerUserId, x.ownerName) },
                    { label: t('quotations.approvedAt'), value: formatDateTime(x.approvedAt) },
                    { label: t('quotations.sentAt'), value: formatDateTime(x.sentAt) },
                  ]} />
                </Card>
                <QuotationTrackingCard quotation={x} />
                <Card title={t('quotations.versions')}>
                  {(x.versions ?? []).length === 0 ? <p className="text-sm text-slate-500">—</p> : (
                    <ul className="space-y-2">
                      {[...(x.versions ?? [])].sort((a, b) => b.versionNo - a.versionNo).map((v) => (
                        <li key={v.id} className="flex items-center justify-between gap-2 text-sm">
                          {v.id === x.id ? <span className="font-semibold">v{v.versionNo}</span> : <Link className="text-brand-700 hover:underline" to={`/quotations/${v.id}`}>v{v.versionNo}</Link>}
                          <StatusBadge group="quotationStatus" code={v.status} />
                          <span className="tabular-nums text-slate-600">{v.totalAmount !== undefined ? formatMoney(v.totalAmount, x.currency) : ''}</span>
                        </li>
                      ))}
                    </ul>
                  )}
                </Card>
              </div>
            </div>
            <ConfirmDialog open={!!confirm} onClose={() => setConfirm(null)} loading={act.isPending} message={confirm ? t(({ submit: 'quotations.submit', send: 'quotations.send', accept: 'quotations.accept', decline: 'quotations.decline', 'new-version': 'quotations.newVersion', approve: 'quotations.approve', reject: 'quotations.reject' } as const)[confirm]) + '?' : ''} onConfirm={() => confirm && act.mutate({ action: confirm })} />
            <QuotationSendEmailDialog quotation={x} open={emailOpen} onClose={() => setEmailOpen(false)} />
            <PromptDialog open={!!prompt} onClose={() => setPrompt(null)} loading={act.isPending} danger={prompt === 'reject'} required={prompt === 'reject'}
              title={prompt === 'reject' ? t('quotations.reject') : t('quotations.approve')} label={t('quotations.approvalNote')} onSubmit={(note) => prompt && act.mutate({ action: prompt, note })} />
          </div>
        );
      }}
    </QueryView>
  );
}
