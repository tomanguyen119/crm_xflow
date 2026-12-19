import { Controller, type Control, type FieldErrors, type UseFormRegister } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { Checkbox, Field, Textarea } from '@/components/ui/form';
import { BUSINESS_TYPES, REGIONS, REGION_PROVINCE_COUNT, type CampaignForm } from '@/pages/discovery/campaignForm';

/**
 * Lead engine criteria of a discovery campaign (backend CampaignRequest: regions, businessTypes, targetWebsites, softwareNeeds, aiResearch).
 * Regions expand to their provinces when no province is listed; business types skip companies of another legal form; software needs are
 * added to web-search queries and matched on analysed websites; target websites are analysed directly.
 */
export function CampaignCriteriaFields({ control, register, errors }: {
  control: Control<CampaignForm>; register: UseFormRegister<CampaignForm>; errors: FieldErrors<CampaignForm>;
}) {
  const { t } = useTranslation();
  const toggle = (list: string[], code: string, on: boolean) => (on ? [...list, code] : list.filter((x) => x !== code));
  return (
    <div className="grid grid-cols-1 gap-3 sm:grid-cols-2" data-testid="lead-engine-criteria">
      <Field label={t('leadEngineX.criteria.regions')} hint={t('leadEngineX.criteria.regionsHint')} error={errors.regions?.message}>
        <Controller control={control} name="regions" render={({ field }) => (
          <div className="flex flex-wrap gap-3" role="group" aria-label={t('leadEngineX.criteria.regions')}>
            {REGIONS.map((r) => (
              <Checkbox key={r} label={`${t(`leadEngineX.region.${r}`)} (${t('leadEngineX.criteria.provinceCount', { count: REGION_PROVINCE_COUNT[r] })})`}
                checked={(field.value ?? []).includes(r)} onChange={(e) => field.onChange(toggle(field.value ?? [], r, e.target.checked))} />
            ))}
          </div>
        )} />
      </Field>
      <Field label={t('leadEngineX.criteria.businessTypes')} hint={t('leadEngineX.criteria.businessTypesHint')} error={errors.businessTypes?.message}>
        <Controller control={control} name="businessTypes" render={({ field }) => (
          <div className="grid grid-cols-2 gap-1" role="group" aria-label={t('leadEngineX.criteria.businessTypes')}>
            {BUSINESS_TYPES.map((b) => (
              <Checkbox key={b} label={t(`leadEngineX.businessType.${b}`)} checked={(field.value ?? []).includes(b)}
                onChange={(e) => field.onChange(toggle(field.value ?? [], b, e.target.checked))} />
            ))}
          </div>
        )} />
      </Field>
      <Field label={t('leadEngineX.criteria.softwareNeeds')} hint={t('leadEngineX.criteria.softwareNeedsHint')} error={errors.softwareNeeds?.message}>
        <Textarea rows={2} {...register('softwareNeeds')} invalid={!!errors.softwareNeeds} />
      </Field>
      <Field label={t('leadEngineX.criteria.targetWebsites')} hint={t('leadEngineX.criteria.targetWebsitesHint')} error={errors.targetWebsites?.message}>
        <Textarea rows={2} placeholder="congty.vn" {...register('targetWebsites')} invalid={!!errors.targetWebsites} />
      </Field>
      <div className="sm:col-span-2">
        <Checkbox label={t('leadEngineX.criteria.aiResearch')} {...register('aiResearch')} />
        <p className="ml-6 text-[11px] text-slate-500">{t('leadEngineX.criteria.aiResearchHint')}</p>
      </div>
    </div>
  );
}
