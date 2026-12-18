import { useEffect, useState } from 'react';
import { useNavigate, useSearchParams } from 'react-router-dom';
import clsx from 'clsx';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { formatMoney, todayInput } from '@/lib/format';
import { useApiMutation, useApiQuery } from '@/lib/hooks';
import type { Contract, Quotation } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { Card, InfoGrid, PageHeader } from '@/components/ui/Card';
import { Field, Input } from '@/components/ui/form';
import { RemoteSelect } from '@/components/shared/RemoteSelect';
import { InstallmentEditor, installmentsValid, newInstallment, type Installment } from './InstallmentEditor';

export default function ContractWizardPage() {
  const { t } = useTranslation();
  const nav = useNavigate();
  const [sp] = useSearchParams();
  const [step, setStep] = useState(sp.get('quotationId') ? 2 : 1);
  const [quotationId, setQuotationId] = useState<number | null>(sp.get('quotationId') ? Number(sp.get('quotationId')) : null);
  const q = useApiQuery<Quotation>(['quotations', quotationId], quotationId ? `quotations/${quotationId}` : null);
  const [info, setInfo] = useState({ title: '', contractNumber: '', startDate: todayInput(), endDate: '', warrantyMonths: '12', maintenanceMonths: '12' });
  const [items, setItems] = useState<Installment[]>([newInstallment('', 50), newInstallment('', 50)]);
  const [touched, setTouched] = useState(false);
  useEffect(() => {
    if (q.data) setInfo((i) => ({ ...i, title: i.title || q.data!.title }));
  }, [q.data]);
  useEffect(() => {
    setItems((it) => it.map((x, i) => (x.name ? x : { ...x, name: `${t('contracts.installment')} ${i + 1}`, isDeploymentTrigger: i === 0 })));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);
  const create = useApiMutation({
    fn: () => api.post<Contract>('contracts/from-quotation', {
      quotationId, title: info.title || null, contractNumber: info.contractNumber || null, startDate: info.startDate, endDate: info.endDate || null,
      warrantyMonths: info.warrantyMonths ? Number(info.warrantyMonths) : null, maintenanceMonths: info.maintenanceMonths ? Number(info.maintenanceMonths) : null,
      installments: items.map((i) => ({ name: i.name.trim(), percent: Number(i.percent), dueDate: i.dueDate || null, condition: i.condition || null, isDeploymentTrigger: i.isDeploymentTrigger })),
    }),
    invalidate: [['contracts'], ['quotations']],
    success: t('contracts.createdOk'),
    onSuccess: (r) => r?.id && nav(`/contracts/${r.id}`),
  });
  const infoValid = !!info.startDate && (!info.endDate || info.endDate >= info.startDate);
  const steps = [t('contracts.step1'), t('contracts.step2'), t('contracts.step3')];
  return (
    <div>
      <PageHeader backTo="/contracts" title={t('contracts.fromQuotation')} />
      <ol className="mb-4 flex gap-2">
        {steps.map((s, i) => (
          <li key={s} className={clsx('flex-1 rounded-lg border px-3 py-2 text-sm', step === i + 1 ? 'border-brand-600 bg-brand-50 font-medium text-brand-800' : step > i + 1 ? 'border-accent-500/40 text-accent-700' : 'border-slate-200 text-slate-500')}>
            {i + 1}. {s}
          </li>
        ))}
      </ol>
      {step === 1 && (
        <Card>
          <Field label={t('contracts.acceptedQuotations')} required>
            <RemoteSelect<Quotation> path="quotations" extraQuery={{ status: 'ACCEPTED' }} value={quotationId} onChange={(id) => setQuotationId(id)}
              getLabel={(x) => `${x.code ?? ''} v${x.versionNo} · ${x.title} · ${x.customerName ?? ''} · ${formatMoney(x.totalAmount, x.currency)}`} />
          </Field>
          <div className="mt-4 flex justify-end"><Button disabled={!quotationId} onClick={() => setStep(2)}>{t('contracts.next')}</Button></div>
        </Card>
      )}
      {step >= 2 && q.data && (
        <Card className="mb-4" title={`${q.data.code} · ${q.data.title}`}>
          <InfoGrid cols={3} items={[
            { label: t('quotations.customer'), value: q.data.customerName ?? `#${q.data.customerId}` },
            { label: t('quotations.totalAmount'), value: formatMoney(q.data.totalAmount, q.data.currency) },
            { label: t('common.status'), value: q.data.status },
          ]} />
        </Card>
      )}
      {step === 2 && (
        <Card>
          <div className="grid grid-cols-1 gap-3 sm:grid-cols-3">
            <Field label={t('contracts.titleField')} className="sm:col-span-2"><Input value={info.title} maxLength={300} onChange={(e) => setInfo({ ...info, title: e.target.value })} /></Field>
            <Field label={t('contracts.contractNumber')}><Input value={info.contractNumber} maxLength={100} onChange={(e) => setInfo({ ...info, contractNumber: e.target.value })} /></Field>
            <Field label={t('contracts.startDate')} required error={touched && !info.startDate ? t('validation.required') : undefined}><Input type="date" value={info.startDate} onChange={(e) => setInfo({ ...info, startDate: e.target.value })} /></Field>
            <Field label={t('contracts.endDate')} error={touched && info.endDate && info.endDate < info.startDate ? t('validation.invalid') : undefined}><Input type="date" value={info.endDate} onChange={(e) => setInfo({ ...info, endDate: e.target.value })} /></Field>
            <div />
            <Field label={t('contracts.warrantyMonths')}><Input type="number" min={0} value={info.warrantyMonths} onChange={(e) => setInfo({ ...info, warrantyMonths: e.target.value })} /></Field>
            <Field label={t('contracts.maintenanceMonths')}><Input type="number" min={0} value={info.maintenanceMonths} onChange={(e) => setInfo({ ...info, maintenanceMonths: e.target.value })} /></Field>
          </div>
          <div className="mt-4 flex justify-between">
            <Button variant="secondary" onClick={() => setStep(1)}>{t('contracts.prev')}</Button>
            <Button onClick={() => { setTouched(true); if (infoValid) { setTouched(false); setStep(3); } }}>{t('contracts.next')}</Button>
          </div>
        </Card>
      )}
      {step === 3 && (
        <Card title={t('contracts.installments')}>
          <InstallmentEditor items={items} onChange={setItems} total={q.data?.totalAmount ?? 0} currency={q.data?.currency} touched={touched} />
          <div className="mt-4 flex justify-between">
            <Button variant="secondary" onClick={() => setStep(2)}>{t('contracts.prev')}</Button>
            <Button loading={create.isPending} onClick={() => { setTouched(true); if (installmentsValid(items)) create.mutate(); }}>{t('common.create')}</Button>
          </div>
        </Card>
      )}
    </div>
  );
}
