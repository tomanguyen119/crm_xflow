import { useEffect } from 'react';
import { Controller, useForm } from 'react-hook-form';
import { z } from 'zod';
import { zodResolver } from '@hookform/resolvers/zod';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { CompanySizes, CustomerStatuses } from '@/lib/codes';
import { applyFieldErrors } from '@/lib/errors';
import { useApiMutation } from '@/lib/hooks';
import { emptyToNull, optionalEmail, optionalNumber } from '@/lib/zod';
import type { Customer } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { EnumSelect, Field, Input, Select, Textarea } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { UserSelect } from '@/components/shared/pickers';

const schema = z.object({
  name: z.string().trim().min(1).max(300),
  taxCode: z.string().max(20).optional(),
  industry: z.string().max(150).optional(),
  companySize: z.string().optional(),
  employeeCount: optionalNumber(z.number().int().min(0)),
  website: z.string().max(300).optional(),
  phone: z.string().max(30).optional(),
  email: optionalEmail,
  address: z.string().max(500).optional(),
  province: z.string().max(100).optional(),
  country: z.string().length(2),
  legalRepresentative: z.string().max(200).optional(),
  status: z.string().min(1),
  ownerUserId: z.number().nullable().optional(),
  notes: z.string().optional(),
});
type FormValues = z.infer<typeof schema>;

const toForm = (c?: Customer | null): FormValues => ({
  name: c?.name ?? '', taxCode: c?.taxCode ?? '', industry: c?.industry ?? '', companySize: c?.companySize ?? '', employeeCount: c?.employeeCount ?? null,
  website: c?.website ?? '', phone: c?.phone ?? '', email: c?.email ?? '', address: c?.address ?? '', province: c?.province ?? '', country: c?.country ?? 'VN',
  legalRepresentative: c?.legalRepresentative ?? '', status: c?.status ?? 'PROSPECT', ownerUserId: c?.ownerUserId ?? null, notes: c?.notes ?? '',
});

export function CustomerFormDialog({ open, onClose, customer, onSaved }: { open: boolean; onClose: () => void; customer?: Customer | null; onSaved?: (id: number) => void }) {
  const { t } = useTranslation();
  const form = useForm<FormValues>({ resolver: zodResolver(schema), defaultValues: toForm(customer) });
  useEffect(() => { if (open) form.reset(toForm(customer)); }, [open, customer, form]);
  const save = useApiMutation({
    fn: (v: FormValues) => {
      const body = { ...emptyToNull(v), rowVersion: customer?.rowVersion };
      return customer ? api.put<Customer>(`customers/${customer.id}`, body) : api.post<Customer>('customers', body);
    },
    invalidate: [['customers']],
    onSuccess: (r) => { onClose(); const id = r?.id ?? customer?.id; if (id) onSaved?.(id); },
    onError: (e) => applyFieldErrors(e, form.setError, Object.keys(form.getValues())),
  });
  const err = form.formState.errors;
  const submit = form.handleSubmit((v) => save.mutate(v));
  return (
    <Modal open={open} onClose={onClose} size="lg" title={customer ? t('customers.edit') : t('customers.create')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={save.isPending} onClick={submit}>{t('common.save')}</Button></>}>
      <form onSubmit={submit} className="grid grid-cols-1 gap-3 sm:grid-cols-3">
        <Field label={t('customers.name')} required className="sm:col-span-2" error={err.name?.message}><Input {...form.register('name')} invalid={!!err.name} /></Field>
        <Field label={t('customers.taxCode')} error={err.taxCode?.message}><Input {...form.register('taxCode')} /></Field>
        <Field label={t('customers.industry')} error={err.industry?.message}><Input {...form.register('industry')} /></Field>
        <Field label={t('customers.companySize')} error={err.companySize?.message}><Select {...form.register('companySize')}><option value="">{t('common.select')}</option>{CompanySizes.map((s) => <option key={s} value={s}>{s}</option>)}</Select></Field>
        <Field label={t('customers.employeeCount')} error={err.employeeCount?.message}><Input type="number" min={0} {...form.register('employeeCount')} /></Field>
        <Field label={t('common.phone')} error={err.phone?.message}><Input {...form.register('phone')} /></Field>
        <Field label={t('common.email')} error={err.email?.message}><Input {...form.register('email')} /></Field>
        <Field label={t('customers.website')} error={err.website?.message}><Input {...form.register('website')} /></Field>
        <Field label={t('common.address')} className="sm:col-span-2" error={err.address?.message}><Input {...form.register('address')} /></Field>
        <Field label={t('customers.province')} error={err.province?.message}><Input {...form.register('province')} /></Field>
        <Field label={t('customers.country')} error={err.country?.message}><Input maxLength={2} {...form.register('country')} /></Field>
        <Field label={t('customers.legalRepresentative')} error={err.legalRepresentative?.message}><Input {...form.register('legalRepresentative')} /></Field>
        <Field label={t('common.status')} required error={err.status?.message}><EnumSelect group="customerStatus" codes={CustomerStatuses} placeholder={false} {...form.register('status')} /></Field>
        <Field label={t('common.owner')} error={err.ownerUserId?.message}><Controller control={form.control} name="ownerUserId" render={({ field }) => <UserSelect value={field.value} onChange={field.onChange} />} /></Field>
        <Field label={t('customers.notes')} className="sm:col-span-3" error={err.notes?.message}><Textarea {...form.register('notes')} /></Field>
      </form>
    </Modal>
  );
}
