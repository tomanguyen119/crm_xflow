import { useState } from 'react';
import { Link } from 'react-router-dom';
import { BellRing, Pencil, Trash2 } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { useApiMutation } from '@/lib/hooks';
import { useEnumLabel } from '@/lib/i18n-helpers';
import { P } from '@/lib/permissions';
import type { Contact } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { DataTable } from '@/components/ui/DataTable';
import { ConfirmDialog } from '@/components/ui/Modal';
import { Badge } from '@/components/ui/Badge';
import { ContactFormDialog } from './ContactFormDialog';
import { ContactReminderDialog } from './ContactReminderDialog';

export function ContactsTable({ rows, loading, error, showCustomer, customerId }: { rows?: Contact[]; loading?: boolean; error?: unknown; showCustomer?: boolean; customerId?: number }) {
  const { t } = useTranslation();
  const label = useEnumLabel();
  const { can } = useAuth();
  const [editing, setEditing] = useState<Contact | null>(null);
  const [toDelete, setToDelete] = useState<Contact | null>(null);
  const [reminders, setReminders] = useState<Contact | null>(null);
  const remove = useApiMutation({ fn: (id: number) => api.del(`contacts/${id}`), invalidate: [['contacts'], ['customers']], success: t('common.deleted'), onSuccess: () => setToDelete(null) });
  return (
    <>
      <DataTable<Contact>
        rows={rows} loading={loading} error={error}
        columns={[
          { key: 'fullName', header: t('contacts.fullName'), render: (c) => <span className="font-medium text-slate-800">{c.fullName} {c.isPrimary && <Badge tone="brand" className="ml-1">{t('contacts.primary')}</Badge>}</span> },
          ...(showCustomer ? [{ key: 'customerName', header: t('contacts.customer'), render: (c: Contact) => (c.customerId ? <Link className="text-brand-700 hover:underline" to={`/customers/${c.customerId}`}>{c.customerName ?? `#${c.customerId}`}</Link> : '—') }] : []),
          { key: 'title', header: t('contacts.titleField') },
          { key: 'contactRole', header: t('contacts.role'), render: (c) => label('contactRole', c.contactRole) },
          { key: 'phone', header: t('common.phone') },
          { key: 'email', header: t('common.email') },
          { key: 'marketingConsent', header: t('contacts.marketingConsent'), render: (c) => (c.marketingConsent ? t('common.yes') : t('common.no')) },
          {
            key: 'actions', header: '', align: 'right', render: (c) => can(P.CustomersUpdate) && (
              <div className="flex justify-end gap-1">
                <Button size="sm" variant="ghost" icon={<BellRing className="h-4 w-4" />} onClick={() => setReminders(c)} aria-label={t('zaloSms.contact.open')} title={t('zaloSms.contact.open')} />
                <Button size="sm" variant="ghost" icon={<Pencil className="h-4 w-4" />} onClick={() => setEditing(c)} aria-label={t('common.edit')} />
                {can(P.CustomersDelete) && <Button size="sm" variant="ghost" icon={<Trash2 className="h-4 w-4 text-red-500" />} onClick={() => setToDelete(c)} aria-label={t('common.delete')} />}
              </div>
            ),
          },
        ]}
      />
      <ContactFormDialog open={!!editing} onClose={() => setEditing(null)} contact={editing} customerId={customerId} />
      <ContactReminderDialog contactId={reminders?.id ?? null} contactName={reminders?.fullName} canEdit={can(P.CustomersUpdate)} onClose={() => setReminders(null)} />
      <ConfirmDialog open={!!toDelete} onClose={() => setToDelete(null)} danger loading={remove.isPending} onConfirm={() => toDelete && remove.mutate(toDelete.id)} />
    </>
  );
}
