import { useEffect } from 'react';
import { Controller, useForm, type FieldErrors, type Resolver } from 'react-hook-form';
import { useQuery } from '@tanstack/react-query';
import { useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { ProductLines } from '@/lib/codes';
import { applyFieldErrors } from '@/lib/errors';
import { useApiMutation } from '@/lib/hooks';
import { tx } from '@/lib/i18n-helpers';
import { Button } from '@/components/ui/Button';
import { Checkbox, EnumSelect, Field, Input, Select, Textarea } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { UserSelect } from '@/components/shared/pickers';
import { CampaignCriteriaFields } from '@/pages/leadengine/CampaignCriteriaFields';
import {
  buildCampaignBody, campaignToForm, emptyCampaignForm, LIMITS, SCHEDULE_TYPES, validateCampaign,
  type CampaignDto, type CampaignField, type CampaignForm,
} from './campaignForm';

/** GET discovery/sources item (backend DiscoverySourceDto) — only the fields the form needs. */
export interface SearchSource { code: string; name?: string; role?: string; isActive?: boolean; isConfigured?: boolean; configurationIssue?: string | null }

const sourceLabel = (s: SearchSource) => tx(`discovery.sourceName.${s.code}`, { defaultValue: s.name ?? s.code });

const resolver: Resolver<CampaignForm> = async (values) => {
  const errs = validateCampaign(values);
  const keys = Object.keys(errs) as CampaignField[];
  if (keys.length === 0) return { values, errors: {} };
  const errors = Object.fromEntries(keys.map((k) => {
    const [key, vals] = errs[k]!;
    return [k, { type: 'client', message: tx(`discoveryUi.validation.${key}`, { ...vals, defaultValue: tx(`leadEngineX.validation.${key}`, vals) }) }];
  }));
  return { values: {}, errors: errors as FieldErrors<CampaignForm> };
};

export function useSearchSources(enabled: boolean) {
  return useQuery({
    queryKey: ['discovery/sources'],
    enabled,
    queryFn: () => api.get<SearchSource[] | { items: SearchSource[] }>('discovery/sources').then((d) => (Array.isArray(d) ? d : d.items ?? [])),
    select: (all) => all.filter((s) => s.role === 'SEARCH'),
  });
}

/** Create / edit a discovery campaign with the full CampaignRequest contract. */
export function CampaignDialog({ open, onClose, campaign }: { open: boolean; onClose: () => void; campaign: CampaignDto | null }) {
  const { t } = useTranslation();
  const nav = useNavigate();
  const sources = useSearchSources(open);
  const form = useForm<CampaignForm>({ resolver, defaultValues: emptyCampaignForm() });
  const ready = !!sources.data || !!sources.error;
  useEffect(() => {
    if (!open || !ready) return;
    const usable = (sources.data ?? []).filter((s) => s.isActive && s.isConfigured).map((s) => s.code);
    form.reset(campaign ? campaignToForm(campaign) : emptyCampaignForm(usable));
  }, [open, campaign, ready]); // eslint-disable-line react-hooks/exhaustive-deps

  const save = useApiMutation({
    fn: (v: CampaignForm) => {
      const body = buildCampaignBody(v, campaign?.rowVersion);
      return campaign ? api.put<CampaignDto>(`discovery/campaigns/${campaign.id}`, body) : api.post<CampaignDto>('discovery/campaigns', body);
    },
    invalidate: [['discovery/campaigns']],
    onSuccess: (r) => { onClose(); if (!campaign && r?.id) nav(`/discovery/campaigns/${r.id}`); },
    onError: (e) => applyFieldErrors(e, form.setError, Object.keys(form.getValues())),
  });
  const submit = form.handleSubmit((v) => save.mutate(v));
  const err = form.formState.errors;
  const scheduleType = form.watch('scheduleType');
  const requireReview = form.watch('requireReview');
  const known = new Set((sources.data ?? []).map((s) => s.code));
  const selected = form.watch('sourceCodes') ?? [];

  return (
    <Modal open={open} onClose={onClose} size="xl" title={campaign ? t('discovery.edit') : t('discovery.create')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={save.isPending} disabled={!ready} onClick={submit}>{t('common.save')}</Button></>}>
      <form className="space-y-5" onSubmit={submit} data-testid="campaign-form">
        <section className="grid grid-cols-1 gap-3 sm:grid-cols-2">
          <Field label={t('common.name')} required className="sm:col-span-2" error={err.name?.message}><Input {...form.register('name')} invalid={!!err.name} maxLength={LIMITS.nameMax} /></Field>
          <Field label={t('discovery.productLine')} required error={err.productLine?.message}>
            <EnumSelect group="productLine" codes={ProductLines} placeholder={t('common.select')} invalid={!!err.productLine} {...form.register('productLine')} />
          </Field>
          <Field label={t('discoveryUi.owner')} hint={t('discoveryUi.ownerHint')} error={err.defaultOwnerUserId?.message}>
            <Controller control={form.control} name="defaultOwnerUserId" render={({ field }) => <UserSelect value={field.value} onChange={field.onChange} invalid={!!err.defaultOwnerUserId} placeholder={t('discoveryUi.ownerAuto')} />} />
          </Field>
        </section>

        <section>
          <h3 className="mb-2 text-sm font-semibold text-slate-700">{t('discoveryUi.criteria')}</h3>
          <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
            <Field label={t('discoveryUi.keywords')} hint={t('discoveryUi.listHint')} className="sm:col-span-2" error={err.keywords?.message}><Textarea rows={2} {...form.register('keywords')} invalid={!!err.keywords} /></Field>
            <Field label={t('discoveryUi.industries')} hint={t('discoveryUi.listHint')} error={err.industries?.message}><Textarea rows={2} {...form.register('industries')} invalid={!!err.industries} /></Field>
            <Field label={t('discoveryUi.provinces')} hint={t('discoveryUi.listHint')} error={err.provinces?.message}><Textarea rows={2} {...form.register('provinces')} invalid={!!err.provinces} /></Field>
            <Field label={t('discoveryUi.companySizeMin')} hint={t('discoveryUi.companySizeHint')} error={err.companySizeMin?.message}><Input type="number" min={0} step={1} {...form.register('companySizeMin')} invalid={!!err.companySizeMin} /></Field>
            <Field label={t('discoveryUi.companySizeMax')} error={err.companySizeMax?.message}><Input type="number" min={0} step={1} {...form.register('companySizeMax')} invalid={!!err.companySizeMax} /></Field>
          </div>
          <div className="mt-3"><CampaignCriteriaFields control={form.control} register={form.register} errors={err} /></div>
        </section>

        <section>
          <h3 className="mb-2 text-sm font-semibold text-slate-700">{t('discoveryUi.sources')}<span className="ml-0.5 text-red-500">*</span></h3>
          <Controller control={form.control} name="sourceCodes" render={({ field }) => (
            <div className="space-y-1.5" role="group" aria-label={t('discoveryUi.sources')} data-testid="campaign-sources">
              {sources.isLoading && <p className="text-xs text-slate-500">{t('common.loading')}</p>}
              {sources.error && <p className="text-xs text-red-600">{t('discoveryUi.sourcesUnavailable')}</p>}
              {(sources.data ?? []).length === 0 && !sources.isLoading && !sources.error && <p className="text-xs text-amber-700">{t('discoveryUi.noSearchSources')}</p>}
              {(sources.data ?? []).map((s) => (
                <div key={s.code}>
                  <Checkbox label={sourceLabel(s)} checked={field.value.includes(s.code)}
                    onChange={(e) => field.onChange(e.target.checked ? [...field.value, s.code] : field.value.filter((x) => x !== s.code))} />
                  {(!s.isActive || !s.isConfigured) && <p className="ml-6 text-[11px] text-amber-700">{s.configurationIssue || t('discoveryUi.sourceNotReady')}</p>}
                </div>
              ))}
              {selected.filter((c) => !known.has(c) && ready && !sources.error).map((c) => <p key={c} className="text-[11px] text-amber-700">{t('discoveryUi.sourceUnknown', { code: c })}</p>)}
            </div>
          )} />
          {err.sourceCodes?.message && <p className="mt-1 text-xs text-red-600">{err.sourceCodes.message}</p>}
          <div className="mt-2"><Checkbox label={t('discoveryUi.enrichWebsite')} {...form.register('enrichWebsite')} /></div>
          <p className="ml-6 text-[11px] text-slate-500">{t('discoveryUi.enrichWebsiteHint')}</p>
        </section>

        <section>
          <h3 className="mb-2 text-sm font-semibold text-slate-700">{t('discoveryUi.limits')}</h3>
          <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
            <Field label={t('discoveryUi.targetCount')} required hint={t('discoveryUi.targetCountHint')} error={err.targetCount?.message}><Input type="number" min={LIMITS.targetMin} max={LIMITS.targetMax} step={1} {...form.register('targetCount')} invalid={!!err.targetCount} /></Field>
            <Field label={t('discovery.dailyLimit')} required hint={t('discoveryUi.dailyLimitHint')} error={err.dailyLimit?.message}><Input type="number" min={LIMITS.dailyMin} max={LIMITS.dailyMax} step={1} {...form.register('dailyLimit')} invalid={!!err.dailyLimit} /></Field>
            <Field label={t('discoveryUi.budget')} hint={t('discoveryUi.budgetHint')} error={err.budget?.message}><Input type="number" min={0} {...form.register('budget')} invalid={!!err.budget} /></Field>
            <Field label={t('discoveryUi.costPerRequest')} hint={t('discoveryUi.costPerRequestHint')} error={err.costPerRequest?.message}><Input type="number" min={0} step="any" {...form.register('costPerRequest')} invalid={!!err.costPerRequest} /></Field>
          </div>
        </section>

        <section>
          <h3 className="mb-2 text-sm font-semibold text-slate-700">{t('discoveryUi.schedule')}</h3>
          <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
            <Field label={t('discoveryUi.scheduleType')} error={err.scheduleType?.message}>
              <Select {...form.register('scheduleType')}>{SCHEDULE_TYPES.map((s) => <option key={s} value={s}>{t(`discoveryUi.scheduleTypes.${s}`)}</option>)}</Select>
            </Field>
            {scheduleType === 'INTERVAL' && (
              <Field label={t('discoveryUi.scheduleIntervalMinutes')} required hint={t('discoveryUi.intervalHint', { min: LIMITS.intervalMin })} error={err.scheduleIntervalMinutes?.message}>
                <Input type="number" min={LIMITS.intervalMin} step={1} {...form.register('scheduleIntervalMinutes')} invalid={!!err.scheduleIntervalMinutes} />
              </Field>
            )}
            {scheduleType === 'CRON' && (
              <Field label={t('discoveryUi.scheduleCron')} required hint={t('discoveryUi.cronHint')} error={err.scheduleCron?.message}>
                <Input className="font-mono" placeholder="0 8 * * 1-5" {...form.register('scheduleCron')} invalid={!!err.scheduleCron} />
              </Field>
            )}
            {scheduleType === 'MANUAL' && <p className="self-end pb-2 text-xs text-slate-500">{t('discoveryUi.manualHint')}</p>}
          </div>
        </section>

        <section>
          <h3 className="mb-2 text-sm font-semibold text-slate-700">{t('discoveryUi.review')}</h3>
          <Checkbox label={t('discoveryUi.requireReview')} {...form.register('requireReview')} />
          <div className="mt-2 grid grid-cols-1 gap-3 sm:grid-cols-2">
            <Field label={t('discoveryUi.autoImportMinScore')} required hint={requireReview ? t('discoveryUi.autoImportOffHint') : t('discoveryUi.autoImportHint')} error={err.autoImportMinScore?.message}>
              <Input type="number" min={LIMITS.scoreMin} max={LIMITS.scoreMax} step={1} {...form.register('autoImportMinScore')} invalid={!!err.autoImportMinScore} />
            </Field>
          </div>
        </section>
      </form>
    </Modal>
  );
}
