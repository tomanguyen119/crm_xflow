import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { CalendarPlus, CheckCircle2, Handshake, Plus, XCircle } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { formatDate, todayInput, toDateInput } from '@/lib/format';
import { useApiMutation, usePaged } from '@/lib/hooks';
import { tx } from '@/lib/i18n-helpers';
import { TRIAL_MAX_DAYS, trialActions, trialTone, validateTrialForm, type Trial, type TrialAction, type TrialForm } from '@/lib/integrationX';
import { P } from '@/lib/permissions';
import { Badge } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { Card } from '@/components/ui/Card';
import { DataTable } from '@/components/ui/DataTable';
import { Field, Input, Textarea } from '@/components/ui/form';
import { Modal, PromptDialog } from '@/components/ui/Modal';
import { ContractPicker, ProductSelect } from '@/components/shared/pickers';

const emptyForm = (): TrialForm => ({ productId: null, durationDays: '14', trialPlan: '', notes: '' });

function CreateTrialModal({ open, onClose, customerId, leadId }: { open: boolean; onClose: () => void; customerId?: number; leadId?: number }) {
  const { t } = useTranslation();
  const [f, setF] = useState<TrialForm>(emptyForm);
  const [touched, setTouched] = useState(false);
  useEffect(() => { if (open) { setF(emptyForm()); setTouched(false); } }, [open]);
  const errors = validateTrialForm(f);
  const err = (k: keyof TrialForm) => (touched && errors[k] ? (errors[k] === 'range' ? t('validation.range', { min: 1, max: k === 'trialPlan' ? 50 : TRIAL_MAX_DAYS }) : t('validation.required')) : undefined);
  const save = useApiMutation({
    fn: () => api.post<Trial>('trials', {
      customerId: customerId ?? null, leadId: leadId ?? null, productId: f.productId, durationDays: Number(f.durationDays),
      trialPlan: f.trialPlan.trim() || null, notes: f.notes.trim() || null,
    }),
    invalidate: [['trials']], success: t('integrationX.trials.created'), onSuccess: onClose,
  });
  return (
    <Modal open={open} onClose={onClose} title={t('integrationX.trials.add')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button>
        <Button loading={save.isPending} onClick={() => { setTouched(true); if (Object.keys(errors).length === 0) save.mutate(); }}>{t('common.save')}</Button></>}>
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <Field label={t('integrationX.trials.product')} required className="sm:col-span-2" error={err('productId')}><ProductSelect value={f.productId} onChange={(productId) => setF({ ...f, productId })} /></Field>
        <Field label={t('integrationX.trials.durationDays')} required error={err('durationDays')}>
          <Input aria-label={t('integrationX.trials.durationDays')} type="number" min={1} max={TRIAL_MAX_DAYS} value={f.durationDays} onChange={(e) => setF({ ...f, durationDays: e.target.value })} />
        </Field>
        <Field label={t('integrationX.trials.plan')} error={err('trialPlan')}><Input aria-label={t('integrationX.trials.plan')} value={f.trialPlan} maxLength={50} onChange={(e) => setF({ ...f, trialPlan: e.target.value })} /></Field>
        <Field label={t('integrationX.notes')} className="sm:col-span-2"><Textarea value={f.notes} maxLength={1000} onChange={(e) => setF({ ...f, notes: e.target.value })} /></Field>
      </div>
    </Modal>
  );
}

function TrialActionModal({ trial, action, onClose, customerId }: { trial: Trial | null; action: Exclude<TrialAction, 'cancel'> | null; onClose: () => void; customerId?: number | null }) {
  const { t } = useTranslation();
  const [start, setStart] = useState('');
  const [end, setEnd] = useState('');
  const [instanceRef, setInstanceRef] = useState('');
  const [contractId, setContractId] = useState<number | null>(null);
  const [reason, setReason] = useState('');
  const [touched, setTouched] = useState(false);
  useEffect(() => {
    if (!trial || !action) return;
    setTouched(false); setReason(''); setContractId(null); setInstanceRef(trial.instanceRef ?? '');
    setStart(todayInput()); setEnd(action === 'extend' ? toDateInput(trial.endDate) : '');
  }, [trial, action]);
  const endInvalid = action === 'extend' && (!end || end < todayInput() || (!!trial?.endDate && end <= toDateInput(trial.endDate)));
  const orderInvalid = action === 'activate' && !!end && !!start && end < start;
  const invalid = endInvalid || orderInvalid;
  const m = useApiMutation({
    fn: () => {
      const body = action === 'activate' ? { startDate: start || null, endDate: end || null, instanceRef: instanceRef.trim() || null }
        : action === 'extend' ? { endDate: end, reason: reason.trim() || null }
          : { contractId, reason: reason.trim() || null };
      return api.post<Trial>(`trials/${trial!.id}/${action}`, body);
    },
    invalidate: [['trials']], success: t(`integrationX.trials.done.${action ?? 'activate'}`), onSuccess: onClose,
  });
  return (
    <Modal open={!!trial && !!action} onClose={onClose} title={action ? `${t(`integrationX.trials.actions.${action}`)} · ${trial?.code ?? ''}` : ''}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button>
        <Button loading={m.isPending} onClick={() => { setTouched(true); if (!invalid) m.mutate(); }}>{t('common.confirm')}</Button></>}>
      <div className="space-y-3">
        {action === 'activate' && <>
          <div className="grid grid-cols-2 gap-3">
            <Field label={t('integrationX.trials.startDate')}><Input aria-label={t('integrationX.trials.startDate')} type="date" value={start} onChange={(e) => setStart(e.target.value)} /></Field>
            <Field label={t('integrationX.trials.endDate')} hint={t('integrationX.trials.endDateHint', { days: trial?.durationDays ?? 0 })} error={touched && orderInvalid ? t('validation.dateOrder') : undefined}>
              <Input aria-label={t('integrationX.trials.endDate')} type="date" value={end} onChange={(e) => setEnd(e.target.value)} />
            </Field>
          </div>
          <Field label={t('integrationX.trials.instance')}><Input aria-label={t('integrationX.trials.instance')} value={instanceRef} maxLength={300} placeholder="https://" onChange={(e) => setInstanceRef(e.target.value)} /></Field>
        </>}
        {action === 'extend' && (
          <Field label={t('integrationX.trials.newEndDate')} required error={touched && endInvalid ? t('integrationX.trials.endDateLater') : undefined}>
            <Input aria-label={t('integrationX.trials.newEndDate')} type="date" min={todayInput()} value={end} onChange={(e) => setEnd(e.target.value)} />
          </Field>
        )}
        {action === 'convert' && (
          <Field label={t('integrationX.trials.contract')} hint={t('integrationX.trials.contractHint')}>
            <ContractPicker value={contractId} customerId={customerId ?? undefined} onChange={(id) => setContractId(id)} />
          </Field>
        )}
        {action !== 'activate' && <Field label={t('integrationX.reason')}><Textarea value={reason} maxLength={1000} onChange={(e) => setReason(e.target.value)} /></Field>}
      </div>
    </Modal>
  );
}

const actionIcon: Record<TrialAction, typeof Plus> = { activate: CheckCircle2, extend: CalendarPlus, convert: Handshake, cancel: XCircle };

/** Product trials of a customer or a lead (website trial requests and trials created by staff). */
export function TrialsPanel({ customerId, leadId }: { customerId?: number; leadId?: number }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const list = usePaged<Trial>('trials', { customerId, leadId, page: 1, pageSize: 50 });
  const [adding, setAdding] = useState(false);
  const [act, setAct] = useState<{ trial: Trial; action: TrialAction } | null>(null);
  const cancel = useApiMutation({
    fn: (reason: string) => api.post(`trials/${act!.trial.id}/cancel`, { reason }),
    invalidate: [['trials']], success: t('integrationX.trials.done.cancel'), onSuccess: () => setAct(null),
  });
  const manage = can(P.TrialsManage);
  return (
    <Card title={t('integrationX.trials.title')} bodyClassName="p-0"
      actions={manage && <Button size="sm" icon={<Plus className="h-4 w-4" />} onClick={() => setAdding(true)}>{t('integrationX.trials.add')}</Button>}>
      <DataTable<Trial> rows={list.data?.items} loading={list.isLoading} error={list.error} onRetry={() => void list.refetch()} empty={t('integrationX.trials.empty')}
        columns={[
          { key: 'code', header: t('common.code'), render: (r) => <div><span className="font-mono text-xs">{r.code}</span>{r.applicationCode && <div className="text-xs text-slate-500">{t('integrationX.trials.fromWebsite', { app: r.applicationCode })}</div>}</div> },
          { key: 'product', header: t('integrationX.trials.product'), render: (r) => <div><div>{r.productName ?? r.productLine}</div>{r.trialPlan && <div className="text-xs text-slate-500">{r.trialPlan}</div>}</div> },
          ...(leadId ? [] : [{ key: 'lead', header: 'Lead', render: (r: Trial) => (r.leadId ? <Link className="text-brand-700 hover:underline" to={`/leads/${r.leadId}`}>{r.leadCode ?? `#${r.leadId}`}</Link> : '—') }]),
          { key: 'period', header: t('integrationX.trials.period'), render: (r) => (r.startDate
            ? <div><div>{formatDate(r.startDate)} – {formatDate(r.endDate)}</div>{r.status === 'ACTIVE' && r.daysRemaining != null && <div className="text-xs text-slate-500">{t('integrationX.trials.daysLeft', { count: r.daysRemaining })}</div>}</div>
            : <span className="text-slate-500">{t('integrationX.trials.days', { count: r.durationDays })}</span>) },
          { key: 'instanceRef', header: t('integrationX.trials.instance'), render: (r) => r.instanceRef ?? '—' },
          { key: 'status', header: t('common.status'), render: (r) => (
            <div title={r.statusReason ?? undefined}><Badge tone={trialTone[r.status] ?? 'neutral'}>{tx(`integrationX.trialStatus.${r.status}`)}</Badge>
              {r.convertedContractId && <Link className="block text-xs text-brand-700 hover:underline" to={`/contracts/${r.convertedContractId}`}>{r.convertedContractCode}</Link>}</div>
          ) },
          { key: 'actions', header: '', align: 'right', render: (r) => manage && (
            <div className="flex justify-end gap-1">
              {trialActions(r.status).map((a) => {
                const Icon = actionIcon[a];
                return <Button key={a} size="sm" variant="ghost" icon={<Icon className={a === 'cancel' ? 'h-4 w-4 text-red-600' : 'h-4 w-4'} />} onClick={() => setAct({ trial: r, action: a })}>{t(`integrationX.trials.actions.${a}`)}</Button>;
              })}
            </div>
          ) },
        ]} />
      <CreateTrialModal open={adding} onClose={() => setAdding(false)} customerId={customerId} leadId={leadId} />
      <TrialActionModal trial={act && act.action !== 'cancel' ? act.trial : null} action={act && act.action !== 'cancel' ? act.action : null}
        customerId={act?.trial.customerId ?? customerId} onClose={() => setAct(null)} />
      <PromptDialog open={act?.action === 'cancel'} onClose={() => setAct(null)} title={`${t('integrationX.trials.actions.cancel')} · ${act?.trial.code ?? ''}`}
        label={t('integrationX.reason')} required danger loading={cancel.isPending} onSubmit={(reason) => cancel.mutate(reason)} />
    </Card>
  );
}
