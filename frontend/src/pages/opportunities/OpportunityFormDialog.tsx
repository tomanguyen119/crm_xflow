import { useEffect } from 'react';
import { Controller, useForm } from 'react-hook-form';
import { z } from 'zod';
import { zodResolver } from '@hookform/resolvers/zod';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { OpportunityStages, stageProbability } from '@/lib/codes';
import { isClosedStage, openStages } from '@/lib/opportunities';
import { applyFieldErrors } from '@/lib/errors';
import { toDateInput } from '@/lib/format';
import { useApiMutation } from '@/lib/hooks';
import { emptyToNull, optionalNumber, requiredNumber } from '@/lib/zod';
import type { Opportunity } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { EnumSelect, Field, Input, Textarea } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { ContactSelect, CustomerSelect, ProductSelect, UserSelect } from '@/components/shared/pickers';

const schema = z.object({
  name: z.string().trim().min(1).max(300),
  customerId: z.number({ invalid_type_error: 'required' }).nullable().refine((v): boolean => v !== null, { message: 'required' }),
  contactId: z.number().nullable().optional(),
  productId: z.number().nullable().optional(),
  stage: z.string().min(1),
  estimatedValue: requiredNumber(z.number().min(0)),
  probability: optionalNumber(z.number().int().min(0).max(100)),
  expectedCloseDate: z.string().optional(),
  ownerUserId: z.number().nullable().optional(),
  needs: z.string().max(4000).optional(),
  competitors: z.string().max(1000).optional(),
});
type FormValues = z.infer<typeof schema>;

export function OpportunityFormDialog({ open, onClose, opportunity, customerId, customerName, onSaved }: { open: boolean; onClose: () => void; opportunity?: Opportunity | null; customerId?: number; customerName?: string; onSaved?: (id: number) => void }) {
  const { t } = useTranslation();
  const form = useForm<FormValues>({ resolver: zodResolver(schema) });
  useEffect(() => {
    if (open)
      form.reset({
        name: opportunity?.name ?? '', customerId: opportunity?.customerId ?? customerId ?? null, contactId: opportunity?.contactId ?? null, productId: opportunity?.productId ?? null,
        stage: opportunity?.stage ?? 'NEW', estimatedValue: opportunity?.estimatedValue ?? 0, probability: opportunity?.probability ?? stageProbability(opportunity?.stage ?? 'NEW'),
        expectedCloseDate: toDateInput(opportunity?.expectedCloseDate), ownerUserId: opportunity?.ownerUserId ?? null, needs: opportunity?.needs ?? '', competitors: opportunity?.competitors ?? '',
      });
  }, [open, opportunity, customerId, form]);
  const save = useApiMutation({
    fn: (v: FormValues) => {
      const body = { ...emptyToNull(v), rowVersion: opportunity?.rowVersion };
      return opportunity ? api.put<Opportunity>(`opportunities/${opportunity.id}`, body) : api.post<Opportunity>('opportunities', body);
    },
    invalidate: [['opportunities'], ['customers']],
    onSuccess: (r) => { onClose(); const id = r?.id ?? opportunity?.id; if (id) onSaved?.(id); },
    onError: (e) => applyFieldErrors(e, form.setError, Object.keys(form.getValues())),
  });
  const err = form.formState.errors;
  const closed = isClosedStage(opportunity?.stage);
  const cust = form.watch('customerId');
  const submit = form.handleSubmit((v) => save.mutate(v));
  const reqMsg = (m?: string) => (m === 'required' ? t('validation.required') : m);
  return (
    <Modal open={open} onClose={onClose} size="lg" title={opportunity ? t('opportunities.edit') : t('opportunities.create')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={save.isPending} onClick={submit}>{t('common.save')}</Button></>}>
      <form onSubmit={submit} className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <Field label={t('opportunities.name')} required className="sm:col-span-2" error={err.name?.message}><Input {...form.register('name')} invalid={!!err.name} /></Field>
        <Field label={t('opportunities.customer')} required error={reqMsg(err.customerId?.message)}>
          <Controller control={form.control} name="customerId" render={({ field }) => <CustomerSelect value={field.value} onChange={(id) => field.onChange(id)} initialLabel={opportunity?.customerName ?? customerName} disabled={!!customerId} invalid={!!err.customerId} />} />
        </Field>
        <Field label={t('opportunities.contact')} error={err.contactId?.message}>
          <Controller control={form.control} name="contactId" render={({ field }) => <ContactSelect value={field.value} onChange={field.onChange} customerId={cust} disabled={!cust} />} />
        </Field>
        <Field label={t('opportunities.product')} error={err.productId?.message}><Controller control={form.control} name="productId" render={({ field }) => <ProductSelect value={field.value} onChange={field.onChange} />} /></Field>
        <Field label={t('opportunities.stage')} error={err.stage?.message}>
          <EnumSelect group="stage" codes={opportunity ? OpportunityStages : openStages()} placeholder={false} disabled={!!opportunity} invalid={!!err.stage} {...form.register('stage', { onChange: (e) => form.setValue('probability', stageProbability(e.target.value)) })} />
        </Field>
        <Field label={t('opportunities.estimatedValue')} required error={err.estimatedValue?.message}><Input type="number" min={0} step="1000" {...form.register('estimatedValue')} /></Field>
        <Field label={t('opportunities.probability')} error={err.probability?.message} hint={closed ? t('opportunities.probabilityLocked') : undefined}><Input type="number" min={0} max={100} disabled={closed} invalid={!!err.probability} {...form.register('probability')} /></Field>
        <Field label={t('opportunities.expectedCloseDate')} error={err.expectedCloseDate?.message}><Input type="date" {...form.register('expectedCloseDate')} /></Field>
        <Field label={t('common.owner')} error={err.ownerUserId?.message}><Controller control={form.control} name="ownerUserId" render={({ field }) => <UserSelect value={field.value} onChange={field.onChange} />} /></Field>
        <Field label={t('opportunities.needs')} className="sm:col-span-2" error={err.needs?.message}><Textarea {...form.register('needs')} /></Field>
        <Field label={t('opportunities.competitors')} className="sm:col-span-2" error={err.competitors?.message}><Input {...form.register('competitors')} /></Field>
      </form>
    </Modal>
  );
}
