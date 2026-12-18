import { useEffect } from 'react';
import { Controller, useForm } from 'react-hook-form';
import { z } from 'zod';
import { zodResolver } from '@hookform/resolvers/zod';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { CompanySizes, Priorities, ProductLines, RequestTypes, SourceChannels } from '@/lib/codes';
import { applyFieldErrors } from '@/lib/errors';
import { useApiMutation } from '@/lib/hooks';
import { emptyToNull, optionalEmail, optionalNumber } from '@/lib/zod';
import i18n from '@/i18n';
import type { Lead } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { Checkbox, EnumSelect, Field, Input, Select, Textarea } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { ProductSelect, UserSelect } from '@/components/shared/pickers';

const schema = z
  .object({
    fullName: z.string().trim().max(200).optional(),
    phone: z.string().trim().max(30).optional(),
    email: optionalEmail,
    jobTitle: z.string().max(150).optional(),
    companyName: z.string().max(300).optional(),
    taxCode: z.string().max(20).optional(),
    industry: z.string().max(150).optional(),
    companySize: z.string().optional(),
    employeeCount: optionalNumber(z.number().int().min(0)),
    address: z.string().max(500).optional(),
    province: z.string().max(100).optional(),
    website: z.string().max(300).optional(),
    productLine: z.string().optional(),
    productId: z.number().nullable().optional(),
    needs: z.string().max(2000).optional(),
    message: z.string().max(4000).optional(),
    budget: optionalNumber(z.number().min(0)),
    hasDecisionMaker: z.boolean().optional(),
    requestType: z.string().min(1),
    sourceChannel: z.string().min(1),
    sourceWebsite: z.string().max(100).optional(),
    utmSource: z.string().max(200).optional(),
    utmMedium: z.string().max(200).optional(),
    utmCampaign: z.string().max(200).optional(),
    marketingConsent: z.boolean().optional(),
    priority: z.string().min(1),
    ownerUserId: z.number().nullable().optional(),
  })
  .refine((v) => !!(v.phone || v.email), { path: ['phone'], message: 'phoneOrEmail' });
type FormValues = z.infer<typeof schema>;

const toForm = (l?: Lead | null): FormValues => ({
  fullName: l?.fullName ?? '', phone: l?.phone ?? '', email: l?.email ?? '', jobTitle: l?.jobTitle ?? '', companyName: l?.companyName ?? '', taxCode: l?.taxCode ?? '',
  industry: l?.industry ?? '', companySize: l?.companySize ?? '', employeeCount: l?.employeeCount ?? null, address: l?.address ?? '', province: l?.province ?? '',
  website: l?.website ?? '', productLine: l?.productLine ?? '', productId: l?.productId ?? null, needs: l?.needs ?? '', message: l?.message ?? '', budget: l?.budget ?? null,
  hasDecisionMaker: l?.hasDecisionMaker ?? false, requestType: l?.requestType ?? 'MANUAL', sourceChannel: l?.sourceChannel ?? 'MANUAL', sourceWebsite: l?.sourceWebsite ?? '',
  utmSource: l?.utmSource ?? '', utmMedium: l?.utmMedium ?? '', utmCampaign: l?.utmCampaign ?? '', marketingConsent: l?.marketingConsent ?? false,
  priority: l?.priority ?? 'MEDIUM', ownerUserId: l?.ownerUserId ?? null,
});

export function LeadFormDialog({ open, onClose, lead, onSaved }: { open: boolean; onClose: () => void; lead?: Lead | null; onSaved?: (id: number) => void }) {
  const { t } = useTranslation();
  const form = useForm<FormValues>({ resolver: zodResolver(schema), defaultValues: toForm(lead) });
  useEffect(() => {
    if (open) form.reset(toForm(lead));
  }, [open, lead, form]);
  const save = useApiMutation({
    fn: (v: FormValues) => {
      const body = { ...emptyToNull(v), rowVersion: lead?.rowVersion };
      return lead ? api.put<Lead>(`leads/${lead.id}`, body) : api.post<Lead>('leads', body);
    },
    invalidate: [['leads']],
    onSuccess: (r) => {
      onClose();
      const id = (r as Lead | undefined)?.id ?? lead?.id;
      if (id) onSaved?.(id);
    },
    onError: (e) => applyFieldErrors(e, form.setError, Object.keys(form.getValues())),
  });
  const err = form.formState.errors;
  const msg = (m?: string) => (m === 'phoneOrEmail' ? `${t('common.phone')} / ${t('common.email')}: ${i18n.t('validation.required')}` : m);
  const productLine = form.watch('productLine');
  const submit = form.handleSubmit((v) => save.mutate(v));
  return (
    <Modal open={open} onClose={onClose} size="lg" title={lead ? t('leads.edit') : t('leads.create')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={save.isPending} onClick={submit}>{t('common.save')}</Button></>}>
      <form onSubmit={submit} className="grid grid-cols-1 gap-3 sm:grid-cols-3">
        <Field label={t('leads.fullName')} error={err.fullName?.message}><Input {...form.register('fullName')} /></Field>
        <Field label={t('common.phone')} error={msg(err.phone?.message)}><Input {...form.register('phone')} invalid={!!err.phone} /></Field>
        <Field label={t('common.email')} error={err.email?.message}><Input type="email" {...form.register('email')} invalid={!!err.email} /></Field>
        <Field label={t('leads.jobTitle')} error={err.jobTitle?.message}><Input {...form.register('jobTitle')} /></Field>
        <Field label={t('leads.companyName')} className="sm:col-span-2" error={err.companyName?.message}><Input {...form.register('companyName')} /></Field>
        <Field label={t('leads.taxCode')} error={err.taxCode?.message}><Input {...form.register('taxCode')} /></Field>
        <Field label={t('leads.industry')} error={err.industry?.message}><Input {...form.register('industry')} /></Field>
        <Field label={t('leads.companySize')} error={err.companySize?.message}>
          <Select {...form.register('companySize')}><option value="">{t('common.select')}</option>{CompanySizes.map((s) => <option key={s} value={s}>{s}</option>)}</Select>
        </Field>
        <Field label={t('leads.employeeCount')} error={err.employeeCount?.message}><Input type="number" min={0} {...form.register('employeeCount')} /></Field>
        <Field label={t('leads.province')} error={err.province?.message}><Input {...form.register('province')} /></Field>
        <Field label={t('common.address')} className="sm:col-span-2" error={err.address?.message}><Input {...form.register('address')} /></Field>
        <Field label={t('leads.website')} error={err.website?.message}><Input {...form.register('website')} /></Field>
        <Field label={t('leads.productLine')} error={err.productLine?.message}><EnumSelect group="productLine" codes={ProductLines} {...form.register('productLine')} /></Field>
        <Field label={t('leads.product')} error={err.productId?.message}>
          <Controller control={form.control} name="productId" render={({ field }) => <ProductSelect value={field.value} onChange={field.onChange} productLine={productLine || null} />} />
        </Field>
        <Field label={t('leads.budget')} error={err.budget?.message}><Input type="number" min={0} step="1000" {...form.register('budget')} /></Field>
        <Field label={t('leads.requestType')} required error={err.requestType?.message}><EnumSelect group="requestType" codes={RequestTypes} placeholder={false} {...form.register('requestType')} /></Field>
        <Field label={t('leads.sourceChannel')} required error={err.sourceChannel?.message}><EnumSelect group="sourceChannel" codes={SourceChannels} placeholder={false} {...form.register('sourceChannel')} /></Field>
        <Field label={t('leads.priority')} required error={err.priority?.message}><EnumSelect group="priority" codes={Priorities} placeholder={false} {...form.register('priority')} /></Field>
        <Field label={t('leads.sourceWebsite')} error={err.sourceWebsite?.message}><Input {...form.register('sourceWebsite')} /></Field>
        <Field label="UTM source"><Input {...form.register('utmSource')} /></Field>
        <Field label="UTM medium"><Input {...form.register('utmMedium')} /></Field>
        <Field label="UTM campaign"><Input {...form.register('utmCampaign')} /></Field>
        <Field label={t('leads.owner')} error={err.ownerUserId?.message}>
          <Controller control={form.control} name="ownerUserId" render={({ field }) => <UserSelect value={field.value} onChange={field.onChange} />} />
        </Field>
        <Field label={t('leads.needs')} className="sm:col-span-3" error={err.needs?.message}><Textarea {...form.register('needs')} /></Field>
        <Field label={t('leads.message')} className="sm:col-span-3" error={err.message?.message}><Textarea {...form.register('message')} /></Field>
        <div className="flex flex-wrap gap-4 sm:col-span-3">
          <Checkbox label={t('leads.hasDecisionMaker')} {...form.register('hasDecisionMaker')} />
          <Checkbox label={t('leads.marketingConsent')} {...form.register('marketingConsent')} />
        </div>
      </form>
    </Modal>
  );
}
