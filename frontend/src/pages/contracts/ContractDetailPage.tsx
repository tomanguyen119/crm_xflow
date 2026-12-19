import { useEffect, useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { AlertTriangle, Check, FilePlus2, FolderKanban, PenLine, Save, Upload, Wallet, Workflow } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { formatDate, formatDateTime, formatMoney, todayInput, toDateInput } from '@/lib/format';
import { useApiMutation, useApiQuery } from '@/lib/hooks';
import { useEnumLabel } from '@/lib/i18n-helpers';
import { P } from '@/lib/permissions';
import { splitByPercent } from '@/lib/quotation';
import { contractRefundsLink } from '@/lib/refunds';
import type { Contract, Payment, PaymentSchedule, Quotation, QuotationItem } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { Card, InfoGrid, PageHeader } from '@/components/ui/Card';
import { StatusBadge } from '@/components/ui/Badge';
import { DataTable } from '@/components/ui/DataTable';
import { EnumSelect, Field, Input, Textarea } from '@/components/ui/form';
import { ConfirmDialog, Modal } from '@/components/ui/Modal';
import { QueryView } from '@/components/ui/states';
import { Tabs } from '@/components/ui/Tabs';
import { ActivityTimeline } from '@/components/shared/ActivityTimeline';
import { ServiceTermsPanel } from '@/components/renewals/ServiceTermsPanel';
import { LicensesPanel } from '@/components/integrationX/LicensesPanel';
import { FilesPanel } from '@/components/shared/FilesPanel';
import { useUserName } from '@/components/shared/pickers';
import { RecordPaymentDialog } from '@/pages/payments/RecordPaymentDialog';
import { ContractAppendicesPanel } from '@/components/salesDocs/ContractAppendicesPanel';
import { ContractESignPanel } from '@/components/salesDocs/ContractESignPanel';
import { PaymentProofsPanel } from '@/components/salesDocs/PaymentProofsPanel';
import { InstallmentEditor, installmentsValid, type Installment } from './InstallmentEditor';
import { ContractSupportPackageCard } from '@/pages/support/sla/SupportSlaComponents';
import { PackageLineTag } from '@/components/products/PackageLine';
import { ContractAcceptanceCard } from '@/components/deliveryX/ContractAcceptanceCard';

function SignDialog({ open, onClose, id }: { open: boolean; onClose: () => void; id: number }) {
  const { t } = useTranslation();
  const [v, setV] = useState({ signedAt: todayInput(), signedByCustomer: '', signedByCompany: '' });
  const [touched, setTouched] = useState(false);
  useEffect(() => { if (open) { setV({ signedAt: todayInput(), signedByCustomer: '', signedByCompany: '' }); setTouched(false); } }, [open]);
  const m = useApiMutation({ fn: () => api.post(`contracts/${id}/sign`, v), invalidate: [['contracts']], success: t('contracts.actionDone'), onSuccess: onClose });
  const invalid = !v.signedAt || !v.signedByCustomer.trim() || !v.signedByCompany.trim();
  const req = (ok: boolean) => (touched && !ok ? t('validation.required') : undefined);
  return (
    <Modal open={open} onClose={onClose} title={t('contracts.sign')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={m.isPending} onClick={() => { setTouched(true); if (!invalid) m.mutate(); }}>{t('common.confirm')}</Button></>}>
      <div className="space-y-3">
        <Field label={t('contracts.signedAt')} required error={req(!!v.signedAt)}><Input type="date" value={v.signedAt} onChange={(e) => setV({ ...v, signedAt: e.target.value })} /></Field>
        <Field label={t('contracts.signedByCustomer')} required error={req(!!v.signedByCustomer.trim())}><Input value={v.signedByCustomer} maxLength={200} onChange={(e) => setV({ ...v, signedByCustomer: e.target.value })} /></Field>
        <Field label={t('contracts.signedByCompany')} required error={req(!!v.signedByCompany.trim())}><Input value={v.signedByCompany} maxLength={200} onChange={(e) => setV({ ...v, signedByCompany: e.target.value })} /></Field>
      </div>
    </Modal>
  );
}

const nextStatuses: Record<string, string[]> = {
  SIGNED: ['IN_PROGRESS', 'CANCELLED'], IN_PROGRESS: ['COMPLETED', 'CANCELLED'], COMPLETED: ['LIQUIDATED'],
  DRAFT: ['CANCELLED'], PENDING_APPROVAL: ['CANCELLED'], PENDING_SIGNATURE: ['CANCELLED'],
};

function StatusChangeDialog({ open, onClose, contract }: { open: boolean; onClose: () => void; contract: Contract }) {
  const { t } = useTranslation();
  const options = nextStatuses[contract.status] ?? [];
  const [status, setStatus] = useState(options[0] ?? '');
  const [reason, setReason] = useState('');
  useEffect(() => { if (open) { setStatus(options[0] ?? ''); setReason(''); } }, [open]); // eslint-disable-line react-hooks/exhaustive-deps
  const needReason = status === 'CANCELLED';
  const m = useApiMutation({ fn: () => api.post(`contracts/${contract.id}/status`, { status, reason: reason || null }), invalidate: [['contracts']], success: t('contracts.actionDone'), onSuccess: onClose });
  return (
    <Modal open={open} onClose={onClose} size="sm" title={t('contracts.changeStatus')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={m.isPending} disabled={!status || (needReason && !reason.trim())} onClick={() => m.mutate()}>{t('common.save')}</Button></>}>
      <div className="space-y-3">
        <Field label={t('common.status')}><EnumSelect group="contractStatus" codes={options} placeholder={false} value={status} onChange={(e) => setStatus(e.target.value)} /></Field>
        <Field label={needReason ? t('contracts.cancelReason') : t('common.reason')} required={needReason}><Textarea value={reason} onChange={(e) => setReason(e.target.value)} /></Field>
      </div>
    </Modal>
  );
}

function RenewalDialog({ open, onClose, id }: { open: boolean; onClose: () => void; id: number }) {
  const { t } = useTranslation();
  const nav = useNavigate();
  const [months, setMonths] = useState('12');
  const m = useApiMutation({ fn: () => api.post<Quotation>(`contracts/${id}/renewal-quotation`, { months: Number(months) }), invalidate: [['quotations']], success: t('contracts.renewalCreated'), onSuccess: (q) => { onClose(); if (q?.id) nav(`/quotations/${q.id}`); } });
  return (
    <Modal open={open} onClose={onClose} size="sm" title={t('contracts.renewal')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={m.isPending} disabled={!(Number(months) > 0)} onClick={() => m.mutate()}>{t('common.create')}</Button></>}>
      <Field label={t('contracts.renewalMonths')} required><Input type="number" min={1} value={months} onChange={(e) => setMonths(e.target.value)} /></Field>
    </Modal>
  );
}

function ScheduleTab({ contract, editable }: { contract: Contract; editable: boolean }) {
  const { t } = useTranslation();
  const toItems = (s: PaymentSchedule[]): Installment[] => s.map((x) => ({
    name: x.name, percent: x.sharePercent ?? (contract.totalAmount ? Math.round((10000 * x.amount) / contract.totalAmount) / 100 : ''),
    dueDate: toDateInput(x.dueDate), condition: x.condition ?? '', isDeploymentTrigger: x.isDeploymentTrigger,
  }));
  const [items, setItems] = useState<Installment[]>(() => toItems(contract.paymentSchedules ?? []));
  const [touched, setTouched] = useState(false);
  const [edit, setEdit] = useState(false);
  const save = useApiMutation({
    fn: () => {
      const amounts = splitByPercent(contract.totalAmount, items.map((i) => Number(i.percent)), contract.currency);
      return api.put(`contracts/${contract.id}/payment-schedule`, items.map((i, n) => ({
        installmentNo: n + 1, name: i.name.trim(), sharePercent: Number(i.percent), percent: Number(i.percent), amount: amounts[n], dueDate: i.dueDate || null, condition: i.condition || null, isDeploymentTrigger: i.isDeploymentTrigger,
      })));
    },
    invalidate: [['contracts'], ['receivables']],
    onSuccess: () => setEdit(false),
  });
  if (edit)
    return (
      <Card title={t('contracts.schedule')} actions={<><Button size="sm" variant="secondary" onClick={() => { setItems(toItems(contract.paymentSchedules ?? [])); setEdit(false); }}>{t('common.cancel')}</Button><Button size="sm" icon={<Save className="h-4 w-4" />} loading={save.isPending} onClick={() => { setTouched(true); if (installmentsValid(items)) save.mutate(); }}>{t('contracts.saveSchedule')}</Button></>}>
        <InstallmentEditor items={items} onChange={setItems} total={contract.totalAmount} currency={contract.currency} touched={touched} />
      </Card>
    );
  return (
    <Card title={t('contracts.schedule')} bodyClassName="p-0" actions={editable && <Button size="sm" variant="secondary" onClick={() => setEdit(true)}>{t('common.edit')}</Button>}>
      <DataTable<PaymentSchedule> rows={contract.paymentSchedules} rowKey={(r, i) => r.id ?? i} columns={[
        { key: 'installmentNo', header: '#' },
        { key: 'name', header: t('contracts.installmentName'), render: (s) => <span>{s.name}{s.isDeploymentTrigger && <span className="ml-1 text-xs text-accent-700">· {t('contracts.deploymentTrigger')}</span>}</span> },
        { key: 'sharePercent', header: '%', align: 'right' },
        { key: 'amount', header: t('common.amount'), align: 'right', render: (s) => formatMoney(s.amount, contract.currency) },
        { key: 'paidAmount', header: t('contracts.paidAmount'), align: 'right', render: (s) => formatMoney(s.paidAmount ?? 0, contract.currency) },
        { key: 'remaining', header: t('contracts.remaining'), align: 'right', render: (s) => formatMoney(s.amount - (s.paidAmount ?? 0), contract.currency) },
        { key: 'dueDate', header: t('contracts.dueDate'), render: (s) => formatDate(s.dueDate) },
        { key: 'condition', header: t('contracts.condition') },
        { key: 'status', header: t('common.status'), render: (s) => <StatusBadge group="scheduleStatus" code={s.status} /> },
      ]} />
    </Card>
  );
}

export default function ContractDetailPage() {
  const { id } = useParams();
  const cid = Number(id);
  const { t } = useTranslation();
  const label = useEnumLabel();
  const { can } = useAuth();
  const userName = useUserName();
  const [tab, setTab] = useState('items');
  const [dialog, setDialog] = useState<null | 'submit' | 'approve' | 'sign' | 'status' | 'renewal' | 'payment'>(null);
  const q = useApiQuery<Contract>(['contracts', cid], `contracts/${cid}`);
  const act = useApiMutation({ fn: (a: 'submit' | 'approve') => api.post(`contracts/${cid}/${a}`), invalidate: [['contracts']], success: t('contracts.actionDone'), onSuccess: () => setDialog(null) });
  const nav = useNavigate();
  // idempotent: returns the existing project; 422 deployment_not_ready (unsigned or deployment installments unpaid) shows the translated reason
  const toProject = useApiMutation({
    fn: () => api.post<{ id?: number; project?: { id: number } }>(`projects/from-contract/${cid}`),
    invalidate: [['projects'], ['contracts']],
    onSuccess: (r) => { const pid = r?.id ?? r?.project?.id; if (pid) nav(`/projects/${pid}`); },
  });
  const close = () => setDialog(null);
  return (
    <QueryView query={q}>
      {(c) => {
        const s = c.status;
        const active = ['SIGNED', 'IN_PROGRESS', 'COMPLETED'].includes(s);
        return (
          <div>
            <PageHeader backTo="/contracts" title={<span className="flex items-center gap-2">{c.title}<StatusBadge group="contractStatus" code={s} /></span>}
              subtitle={<>{c.code}{c.contractNumber ? ` · ${c.contractNumber}` : ''} · <Link className="text-brand-700 hover:underline" to={`/customers/${c.customerId}`}>{c.customerName ?? `#${c.customerId}`}</Link></>}
              actions={<>
                {s === 'DRAFT' && can(P.ContractsUpdate) && <Button icon={<Upload className="h-4 w-4" />} onClick={() => setDialog('submit')}>{t('contracts.submit')}</Button>}
                {s === 'PENDING_APPROVAL' && can(P.ContractsApprove) && <Button variant="accent" icon={<Check className="h-4 w-4" />} onClick={() => setDialog('approve')}>{t('contracts.approve')}</Button>}
                {s === 'PENDING_SIGNATURE' && can(P.ContractsSign) && <Button variant="accent" icon={<PenLine className="h-4 w-4" />} onClick={() => setDialog('sign')}>{t('contracts.sign')}</Button>}
                {active && can(P.PaymentsRecord) && <Button variant="secondary" icon={<Wallet className="h-4 w-4" />} onClick={() => setDialog('payment')}>{t('contracts.recordPayment')}</Button>}
                {(nextStatuses[s]?.length ?? 0) > 0 && can(P.ContractsUpdate) && <Button variant="secondary" icon={<Workflow className="h-4 w-4" />} onClick={() => setDialog('status')}>{t('contracts.changeStatus')}</Button>}
                {(s === 'SIGNED' || s === 'IN_PROGRESS') && can(P.ProjectsManage) && <Button variant="secondary" icon={<FolderKanban className="h-4 w-4" />} loading={toProject.isPending} title={t('contracts.openProjectHint')} onClick={() => toProject.mutate()}>{t('contracts.openProject')}</Button>}
                {active && can(P.QuotationsCreate) && <Button variant="secondary" icon={<FilePlus2 className="h-4 w-4" />} onClick={() => setDialog('renewal')}>{t('contracts.renewal')}</Button>}
              </>} />
            {c.deploymentConditionLostAt && (
              <div role="alert" data-testid="deployment-condition-lost" className="mb-4 flex gap-3 rounded-lg border border-amber-300 bg-amber-50 p-4 text-sm text-amber-900">
                <AlertTriangle className="mt-0.5 h-5 w-5 shrink-0 text-amber-600" />
                <div className="space-y-1">
                  <p className="font-semibold">{t('contracts.deploymentConditionLost', { date: formatDate(c.deploymentConditionLostAt) })}</p>
                  <p>{t('contracts.deploymentConditionLostHint')}</p>
                  <p className="flex flex-wrap gap-x-4">
                    {can(P.PaymentsView) && <Link className="font-medium text-brand-700 hover:underline" to={contractRefundsLink(c.id)}>{t('contracts.viewRefunds')}</Link>}
                    <button type="button" className="font-medium text-brand-700 hover:underline" onClick={() => setTab('payments')}>{t('contracts.viewPayments')}</button>
                  </p>
                </div>
              </div>
            )}
            <div className="mb-4 grid grid-cols-1 gap-4 xl:grid-cols-3">
              <Card className="xl:col-span-2">
                <InfoGrid cols={3} items={[
                  { label: t('contracts.type'), value: label('contractType', c.contractType) },
                  { label: t('contracts.quotation'), value: c.quotationId ? <Link className="text-brand-700 hover:underline" to={`/quotations/${c.quotationId}`}>#{c.quotationId}</Link> : null },
                  { label: t('common.owner'), value: userName(c.ownerUserId, c.ownerName) },
                  { label: t('contracts.startDate'), value: formatDate(c.startDate) },
                  { label: t('contracts.endDate'), value: formatDate(c.endDate) },
                  { label: t('contracts.warrantyEnd'), value: formatDate(c.warrantyEndDate) },
                  { label: t('contracts.maintenanceEnd'), value: formatDate(c.maintenanceEndDate) },
                  { label: t('contracts.signedAt'), value: formatDateTime(c.signedAt) },
                  { label: t('contracts.signedInfo'), value: [c.signedByCustomer, c.signedByCompany].filter(Boolean).join(' / ') },
                  ...(c.cancelReason ? [{ label: t('contracts.cancelReason'), value: c.cancelReason, full: true }] : []),
                  { label: t('contracts.scope'), value: c.scope && <span className="whitespace-pre-wrap">{c.scope}</span>, full: true },
                ]} />
              </Card>
              <Card>
                <dl className="space-y-1 text-sm">
                  <div className="flex justify-between"><dt className="text-slate-500">{t('quotations.subTotal')}</dt><dd className="tabular-nums">{formatMoney(c.subTotal, c.currency)}</dd></div>
                  <div className="flex justify-between"><dt className="text-slate-500">{t('quotations.discountAmount')}</dt><dd className="tabular-nums">− {formatMoney(c.discountAmount, c.currency)}</dd></div>
                  <div className="flex justify-between"><dt className="text-slate-500">{t('quotations.vatAmount')}</dt><dd className="tabular-nums">{formatMoney(c.vatAmount, c.currency)}</dd></div>
                  <div className="flex justify-between border-t border-slate-200 pt-1 text-base font-semibold"><dt>{t('quotations.totalAmount')}</dt><dd className="tabular-nums text-brand-800">{formatMoney(c.totalAmount, c.currency)}</dd></div>
                </dl>
              </Card>
            </div>
            <ContractSupportPackageCard contractId={c.id} closed={s === 'CANCELLED' || s === 'LIQUIDATED'} />
            <ContractAcceptanceCard contractId={c.id} customerId={c.customerId} />
            <Tabs active={tab} onChange={setTab} tabs={[
              { key: 'items', label: t('contracts.items'), count: c.items?.length },
              { key: 'schedule', label: t('contracts.schedule'), count: c.paymentSchedules?.length },
              { key: 'payments', label: t('contracts.payments'), count: c.payments?.length },
              { key: 'appendices', label: t('salesDocs.appendix.tab') },
              { key: 'esign', label: t('salesDocs.esign.tab') },
              ...(can(P.PaymentsView) ? [{ key: 'proofs', label: t('salesDocs.proof.tab') }] : []),
              { key: 'terms', label: t('renewals.terms.title') },
              { key: 'licenses', label: t('integrationX.licenses.title') },
              ...(can(P.ActivitiesManage) ? [{ key: 'activities', label: t('customers.activities') }] : []),
              { key: 'files', label: t('customers.files') },
            ]} />
            {tab === 'items' && (
              <Card bodyClassName="p-0">
                <DataTable<QuotationItem> rows={c.items} rowKey={(r, i) => r.id ?? i} columns={[
                  { key: 'lineNumber', header: '#' },
                  { key: 'description', header: t('quotations.description'), render: (r) => <div className={r.parentItemId ? 'pl-4' : undefined}><div>{r.description}</div><div className="text-xs text-slate-500">{label('itemType', r.itemType)}{r.phase ? ` · ${r.phase}` : ''}</div><PackageLineTag item={r} /></div> },
                  { key: 'quantity', header: t('quotations.quantity'), align: 'right', render: (r) => `${r.quantity} ${r.unit}` },
                  { key: 'unitPrice', header: t('quotations.unitPrice'), align: 'right', render: (r) => formatMoney(r.unitPrice, c.currency) },
                  { key: 'discountPercent', header: t('quotations.discount'), align: 'right' },
                  { key: 'vatPercent', header: t('quotations.vat'), align: 'right' },
                  { key: 'lineTotal', header: t('quotations.lineTotal'), align: 'right', render: (r) => formatMoney(r.lineTotal, c.currency) },
                ]} />
              </Card>
            )}
            {tab === 'schedule' && <ScheduleTab key={c.rowVersion ?? c.id} contract={c} editable={can(P.ContractsUpdate) && !['COMPLETED', 'LIQUIDATED', 'CANCELLED'].includes(s)} />}
            {tab === 'payments' && (
              <Card bodyClassName="p-0">
                <DataTable<Payment> rows={c.payments} columns={[
                  { key: 'code', header: t('common.code'), render: (p) => (can(P.PaymentsView)
                    ? <Link className="font-mono text-xs text-brand-700 hover:underline" to={`/payments/${p.id}`}>{p.code ?? `#${p.id}`}</Link>
                    : <span className="font-mono text-xs">{p.code}</span>) },
                  { key: 'paidAt', header: t('payments.paidAt'), render: (p) => formatDate(p.paidAt) },
                  { key: 'amount', header: t('payments.amount'), align: 'right', render: (p) => formatMoney(p.amount, p.currency) },
                  { key: 'refundedAmount', header: t('refunds.refunded'), align: 'right', render: (p) => (p.refundedAmount ? <span className="text-amber-700">− {formatMoney(p.refundedAmount, p.currency)}</span> : '—') },
                  { key: 'method', header: t('payments.method'), render: (p) => label('paymentMethod', p.method) },
                  { key: 'referenceNo', header: t('payments.referenceNo') },
                  { key: 'status', header: t('common.status'), render: (p) => <StatusBadge group="paymentStatus" code={p.status} /> },
                ]} />
              </Card>
            )}
            {tab === 'appendices' && <ContractAppendicesPanel contract={c} />}
            {tab === 'esign' && <ContractESignPanel contract={c} />}
            {tab === 'proofs' && <PaymentProofsPanel contractId={c.id} />}
            {tab === 'terms' && <ServiceTermsPanel contractId={c.id} contractActive={active} />}
            {tab === 'licenses' && <LicensesPanel contractId={c.id} items={c.items} signed={active} />}
            {tab === 'activities' && <ActivityTimeline entityType="CONTRACT" entityId={c.id} customerId={c.customerId} />}
            {tab === 'files' && <FilesPanel entityType="CONTRACT" entityId={c.id} canUpload={can(P.ContractsUpdate)} />}
            <ConfirmDialog open={dialog === 'submit' || dialog === 'approve'} onClose={close} loading={act.isPending} message={dialog === 'approve' ? `${t('contracts.approve')}?` : `${t('contracts.submit')}?`} onConfirm={() => (dialog === 'submit' || dialog === 'approve') && act.mutate(dialog)} />
            <SignDialog open={dialog === 'sign'} onClose={close} id={c.id} />
            <StatusChangeDialog open={dialog === 'status'} onClose={close} contract={c} />
            <RenewalDialog open={dialog === 'renewal'} onClose={close} id={c.id} />
            <RecordPaymentDialog open={dialog === 'payment'} onClose={close} contractId={c.id} />
          </div>
        );
      }}
    </QueryView>
  );
}
