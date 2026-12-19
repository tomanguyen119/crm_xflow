import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApiQuery, useApiMutation } from '@/lib/hooks';
import { api } from '@/lib/api';
import { formatDateTime } from '@/lib/format';
import { isVnMobile, REMINDER_CHANNELS, type ReminderPreference } from '@/lib/zaloSms';
import { Button } from '@/components/ui/Button';
import { Checkbox, Field, Select } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { ErrorState, LoadingState } from '@/components/ui/states';

/** Staff dialog: opt a contact in or out of Zalo / SMS appointment and payment-due reminders. */
export function ContactReminderDialog({ contactId, contactName, canEdit, onClose }: { contactId: number | null; contactName?: string; canEdit: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const q = useApiQuery<ReminderPreference>(['contacts', contactId, 'reminder-preferences'], contactId ? `contacts/${contactId}/reminder-preferences` : null);
  const [appointments, setAppointments] = useState(false);
  const [payments, setPayments] = useState(false);
  const [service, setService] = useState(false);
  const [channel, setChannel] = useState<string>('ZALO_THEN_SMS');
  useEffect(() => {
    if (q.data) { setAppointments(q.data.appointmentReminders); setPayments(q.data.paymentReminders); setService(!!q.data.serviceNotices); setChannel(q.data.channel || 'ZALO_THEN_SMS'); }
  }, [q.data]);
  const save = useApiMutation({
    fn: () => api.put(`contacts/${contactId}/reminder-preferences`, { appointmentReminders: appointments, paymentReminders: payments, serviceNotices: service, channel }),
    invalidate: [['contacts', contactId, 'reminder-preferences']],
    onSuccess: onClose,
  });
  if (!contactId) return null;
  const phone = q.data?.contactPhone ?? '';
  const phoneOk = !!phone && isVnMobile(phone);
  const turningOn = appointments || payments || service;
  return (
    <Modal open onClose={onClose} title={t('zaloSms.contact.title', { name: contactName ?? '' })}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button>
        {canEdit && <Button loading={save.isPending} disabled={!q.data || (turningOn && !phoneOk)} onClick={() => save.mutate()}>{t('common.save')}</Button>}</>}>
      {q.isLoading ? <LoadingState /> : q.error ? <ErrorState error={q.error} onRetry={() => void q.refetch()} /> : (
        <div className="space-y-3">
          <p className="text-xs text-slate-500">{t('zaloSms.contact.hint')}</p>
          <Checkbox label={t('zaloSms.contact.appointments')} checked={appointments} disabled={!canEdit} onChange={(e) => setAppointments(e.target.checked)} />
          <Checkbox label={t('zaloSms.contact.payments')} checked={payments} disabled={!canEdit} onChange={(e) => setPayments(e.target.checked)} />
          <Checkbox label={t('messagingX.serviceNotices')} checked={service} disabled={!canEdit} onChange={(e) => setService(e.target.checked)} />
          <Field label={t('zaloSms.contact.channel')}>
            <Select value={channel} disabled={!canEdit} onChange={(e) => setChannel(e.target.value)}>
              {REMINDER_CHANNELS.map((c) => <option key={c} value={c}>{t(`zaloSms.channel.${c}`)}</option>)}
            </Select>
          </Field>
          <div className="text-sm text-slate-600">{t('common.phone')}: {phone || '—'}</div>
          {turningOn && !phoneOk && <p className="rounded bg-amber-50 p-2 text-xs text-amber-800">{t('errors.codes.reminder_phone_missing')}</p>}
          {q.data?.optInAt && (
            <p className="text-xs text-slate-500">{t('zaloSms.contact.optIn', { at: formatDateTime(q.data.optInAt), source: t(q.data.source === 'PORTAL' ? 'zaloSms.contact.source.PORTAL' : 'zaloSms.contact.source.STAFF') })}</p>
          )}
        </div>
      )}
    </Modal>
  );
}
