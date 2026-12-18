import { useEffect } from 'react';
import { Controller, useForm } from 'react-hook-form';
import { z } from 'zod';
import { zodResolver } from '@hookform/resolvers/zod';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { ContactRoles } from '@/lib/codes';
import { applyFieldErrors } from '@/lib/errors';
import { useApiMutation } from '@/lib/hooks';
import { emptyToNull, optionalEmail } from '@/lib/zod';
import type { Contact } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { Checkbox, EnumSelect, Field, Input, Textarea } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { CustomerSelect } from '@/components/shared/pickers';

const schema = z.object({
  customerId: z.number().nullable(),
  fullName: z.string().trim().min(1).max(200),
  title: z.string().max(150).optional(),
  contactRole: z.string().min(1),
  phone: z.string().max(30).optional(),
  email: optionalEmail,
  isPrimary: z.boolean(),
  marketingConsent: z.boolean(),
  notes: z.string().max(2000).optional(),
});
type FormValues = z.infer<typeof schema>;

export function ContactFormDialog({ open, onClose, contact, customerId }: { open: boolean; onClose: () => void; contact?: Contact | null; customerId?: number | null }) {
  const { t } = useTranslation();
  const form = useForm<FormValues>({ resolver: zodResolver(schema) });
  useEffect(() => {
    if (open)
      form.reset({
        customerId: contact?.customerId ?? customerId ?? null, fullName: contact?.fullName ?? '', title: contact?.title ?? '', contactRole: contact?.contactRole ?? 'OTHER',
        phone: contact?.phone ?? '', email: contact?.email ?? '', isPrimary: contact?.isPrimary ?? false, marketingConsent: contact?.marketingConsent ?? false, notes: contact?.notes ?? '',
      });
  }, [open, contact, customerId, form]);
  const save = useApiMutation({
    fn: (v: FormValues) => {
      const body = { ...emptyToNull(v), rowVersion: contact?.rowVersion };
      return contact ? api.put(`contacts/${contact.id}`, body) : api.post('contacts', body);
    },
    invalidate: [['contacts'], ['customers']],
    onSuccess: onClose,
    onError: (e) => applyFieldErrors(e, form.setError, Object.keys(form.getValues())),
  });
  const err = form.formState.errors;
  const submit = form.handleSubmit((v) => save.mutate(v));
  return (
    <Modal open={open} onClose={onClose} title={contact ? t('contacts.edit') : t('contacts.create')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={save.isPending} onClick={submit}>{t('common.save')}</Button></>}>
      <form onSubmit={submit} className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        {!customerId && (
          <Field label={t('contacts.customer')} className="sm:col-span-2" error={err.customerId?.message}>
            <Controller control={form.control} name="customerId" render={({ field }) => <CustomerSelect value={field.value} onChange={(id) => field.onChange(id)} initialLabel={contact?.customerName} />} />
          </Field>
        )}
        <Field label={t('contacts.fullName')} required error={err.fullName?.message}><Input {...form.register('fullName')} invalid={!!err.fullName} /></Field>
        <Field label={t('contacts.titleField')} error={err.title?.message}><Input {...form.register('title')} /></Field>
        <Field label={t('contacts.role')} error={err.contactRole?.message}><EnumSelect group="contactRole" codes={ContactRoles} placeholder={false} {...form.register('contactRole')} /></Field>
        <Field label={t('common.phone')} error={err.phone?.message}><Input {...form.register('phone')} /></Field>
        <Field label={t('common.email')} className="sm:col-span-2" error={err.email?.message}><Input {...form.register('email')} /></Field>
        <div className="flex gap-4 sm:col-span-2">
          <Checkbox label={t('contacts.isPrimary')} {...form.register('isPrimary')} />
          <Checkbox label={t('contacts.marketingConsent')} {...form.register('marketingConsent')} />
        </div>
        <Field label={t('contacts.notes')} className="sm:col-span-2" error={err.notes?.message}><Textarea {...form.register('notes')} /></Field>
      </form>
    </Modal>
  );
}
