import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { formatDateTime } from '@/lib/format';
import { useApiMutation, useApiQuery } from '@/lib/hooks';
import { isVnMobile, REMINDER_CHANNELS, type OtpSendResult, type PortalPhoneState } from '@/lib/zaloSms';
import { Button } from '@/components/ui/Button';
import { Card } from '@/components/ui/Card';
import { Checkbox, Field, Input, Select } from '@/components/ui/form';
import { Badge } from '@/components/ui/Badge';
import { ErrorState, LoadingState } from '@/components/ui/states';

const KEY = ['portal/phone'];

/** Customer portal: verify a phone number by SMS OTP, then opt in to Zalo / SMS reminders for the own contact record. */
export function PortalPhoneCard() {
  const { t } = useTranslation();
  const q = useApiQuery<PortalPhoneState>(KEY, 'portal/phone');
  const [phone, setPhone] = useState('');
  const [code, setCode] = useState('');
  const [sent, setSent] = useState<OtpSendResult | null>(null);
  const [wait, setWait] = useState(0);
  const [prefs, setPrefs] = useState({ appointmentReminders: false, paymentReminders: false, serviceNotices: false, channel: 'ZALO_THEN_SMS' });

  useEffect(() => {
    const p = q.data?.preferences;
    if (p) setPrefs({ appointmentReminders: p.appointmentReminders, paymentReminders: p.paymentReminders, serviceNotices: !!p.serviceNotices, channel: p.channel || 'ZALO_THEN_SMS' });
  }, [q.data]);
  useEffect(() => {
    if (wait <= 0) return undefined;
    const id = window.setTimeout(() => setWait((w) => w - 1), 1000);
    return () => window.clearTimeout(id);
  }, [wait]);

  const send = useApiMutation({
    fn: () => api.post<OtpSendResult>('portal/phone/otp', { phone }),
    success: (r) => t('zaloSms.portal.sent', { phone: r.maskedPhone }),
    onSuccess: (r) => { setSent(r); setCode(''); setWait(r.resendAfterSeconds); },
  });
  const verify = useApiMutation({
    fn: () => api.post<PortalPhoneState>('portal/phone/verify', { code }),
    invalidate: [KEY], success: t('zaloSms.portal.verified'),
    onSuccess: () => { setSent(null); setCode(''); setPhone(''); },
  });
  const save = useApiMutation({ fn: () => api.put<PortalPhoneState>('portal/phone/reminders', prefs), invalidate: [KEY] });

  if (q.isLoading) return <Card title={t('zaloSms.portal.title')}><LoadingState /></Card>;
  if (q.error || !q.data) return <Card title={t('zaloSms.portal.title')}><ErrorState error={q.error} onRetry={() => void q.refetch()} /></Card>;
  const s = q.data;
  const phoneOk = isVnMobile(phone);
  const codeOk = /^\d{6}$/.test(code);
  const anyOn = prefs.appointmentReminders || prefs.paymentReminders || prefs.serviceNotices;

  return (
    <Card title={<span className="flex items-center gap-2">{t('zaloSms.portal.title')}{s.verifiedPhone ? <Badge tone="success">{t('zaloSms.portal.verifiedBadge')}</Badge> : <Badge tone="neutral">{t('zaloSms.portal.notVerified')}</Badge>}</span>}>
      <div className="space-y-4">
        {s.verifiedPhone && (
          <p className="text-sm text-slate-700">{t('zaloSms.portal.current', { phone: s.verifiedPhone, at: formatDateTime(s.verifiedAt) })}</p>
        )}
        <div className="space-y-2">
          <Field label={s.verifiedPhone ? t('zaloSms.portal.changePhone') : t('zaloSms.portal.phone')} error={phone && !phoneOk ? t('zaloSms.portal.phoneInvalid') : undefined}>
            <div className="flex gap-2">
              <Input inputMode="tel" autoComplete="tel" value={phone} maxLength={15} invalid={!!phone && !phoneOk} placeholder="09xxxxxxxx" onChange={(e) => setPhone(e.target.value)} />
              <Button variant="secondary" disabled={!phoneOk || wait > 0} loading={send.isPending} onClick={() => send.mutate()}>
                {wait > 0 ? t('zaloSms.portal.resendIn', { seconds: wait }) : sent ? t('zaloSms.portal.resend') : t('zaloSms.portal.sendCode')}
              </Button>
            </div>
          </Field>
          {sent && (
            <Field label={t('zaloSms.portal.code')} hint={t('zaloSms.portal.codeHint', { phone: sent.maskedPhone, at: formatDateTime(sent.expiresAt) })}>
              <div className="flex gap-2">
                <Input inputMode="numeric" autoComplete="one-time-code" maxLength={6} value={code} onChange={(e) => setCode(e.target.value.replace(/\D/g, ''))} />
                <Button disabled={!codeOk} loading={verify.isPending} onClick={() => verify.mutate()}>{t('zaloSms.portal.verify')}</Button>
              </div>
            </Field>
          )}
        </div>
        <div className="space-y-2 border-t border-slate-100 pt-3">
          <div className="text-sm font-medium text-slate-700">{t('zaloSms.portal.reminders')}</div>
          {!s.contactLinked ? (
            <p className="text-xs text-slate-500">{t('errors.codes.portal_contact_not_linked')}</p>
          ) : (
            <>
              <Checkbox label={t('zaloSms.contact.appointments')} checked={prefs.appointmentReminders} onChange={(e) => setPrefs({ ...prefs, appointmentReminders: e.target.checked })} />
              <Checkbox label={t('zaloSms.contact.payments')} checked={prefs.paymentReminders} onChange={(e) => setPrefs({ ...prefs, paymentReminders: e.target.checked })} />
              <Checkbox label={t('messagingX.serviceNotices')} checked={prefs.serviceNotices} onChange={(e) => setPrefs({ ...prefs, serviceNotices: e.target.checked })} />
              <Field label={t('zaloSms.contact.channel')}>
                <Select value={prefs.channel} onChange={(e) => setPrefs({ ...prefs, channel: e.target.value })}>
                  {REMINDER_CHANNELS.map((c) => <option key={c} value={c}>{t(`zaloSms.channel.${c}`)}</option>)}
                </Select>
              </Field>
              {anyOn && !s.verifiedPhone && <p className="text-xs text-amber-700">{t('errors.codes.phone_not_verified')}</p>}
              <Button disabled={anyOn && !s.verifiedPhone} loading={save.isPending} onClick={() => save.mutate()}>{t('common.save')}</Button>
              <p className="text-xs text-slate-500">{t('zaloSms.portal.consent')}</p>
            </>
          )}
        </div>
      </div>
    </Card>
  );
}
