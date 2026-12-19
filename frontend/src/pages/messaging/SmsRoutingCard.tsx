import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Copy } from 'lucide-react';
import { api } from '@/lib/api';
import { formatDateTime } from '@/lib/format';
import { useApiMutation, useApiQuery } from '@/lib/hooks';
import { smsProviderChannel, type SmsRoutingState } from '@/lib/messagingX';
import { Badge, BoolBadge } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { Card } from '@/components/ui/Card';
import { Field, Input, Select } from '@/components/ui/form';
import { ErrorState, LoadingState } from '@/components/ui/states';

const KEY = ['messaging/sms/providers'];

/** Which SMS provider sends every SMS (workflows, reminders, OTP); only configured providers can be made active. */
export function SmsRoutingCard() {
  const { t } = useTranslation();
  const q = useApiQuery<SmsRoutingState>(KEY, 'messaging/sms/providers');
  const [choice, setChoice] = useState<string | null>(null);
  const save = useApiMutation({
    fn: () => api.put<SmsRoutingState>('messaging/sms/providers/active', { provider: choice }),
    invalidate: [KEY],
    success: t('messagingX.sms.activeSaved'),
    onSuccess: () => setChoice(null),
  });
  if (q.isLoading) return <Card title={t('messagingX.sms.routingTitle')}><LoadingState /></Card>;
  if (q.error || !q.data) return <Card title={t('messagingX.sms.routingTitle')}><ErrorState error={q.error} onRetry={() => void q.refetch()} /></Card>;
  const s = q.data;
  const selected = choice ?? s.active;
  const selectedConfigured = s.providers.find((p) => p.code === selected)?.configured ?? false;
  return (
    <Card title={t('messagingX.sms.routingTitle')}
      actions={<Button size="sm" disabled={selected === s.active || !selectedConfigured} loading={save.isPending} onClick={() => save.mutate()}>{t('common.save')}</Button>}>
      <p className="mb-3 text-xs text-slate-500">{t('messagingX.sms.routingHint')}</p>
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <Field label={t('messagingX.sms.activeProvider')} error={selectedConfigured ? undefined : t('errors.codes.sms_provider_not_configured')}>
          <Select value={selected} onChange={(e) => setChoice(e.target.value)} aria-label={t('messagingX.sms.activeProvider')}>
            {s.providers.map((p) => <option key={p.code} value={p.code}>{t(`messagingX.sms.provider.${p.code}`, { defaultValue: p.code })}</option>)}
          </Select>
        </Field>
        <ul className="space-y-1 text-sm">
          {s.providers.map((p) => (
            <li key={p.code} className="flex items-center gap-2" data-provider={p.code}>
              <span className="w-28 text-slate-700">{t(`messagingX.sms.provider.${p.code}`, { defaultValue: p.code })}</span>
              <BoolBadge value={p.configured} yes={t('common.configured')} no={t('common.notConfigured')} />
              {p.active && <Badge tone="brand">{t('messagingX.sms.active')}</Badge>}
              <span className="font-mono text-[10px] text-slate-400">{smsProviderChannel(p.code)}</span>
            </li>
          ))}
        </ul>
      </div>
      {s.speedSmsCallbackUrl && (
        <Field label={t('messagingX.sms.callbackUrl')} hint={t('messagingX.sms.callbackHint')} className="mt-3">
          <div className="flex gap-2">
            <Input readOnly value={s.speedSmsCallbackUrl} className="font-mono text-xs" />
            <Button variant="secondary" icon={<Copy className="h-4 w-4" />} aria-label={t('messagingX.sms.copy')}
              onClick={() => void navigator.clipboard?.writeText(s.speedSmsCallbackUrl ?? '')} />
          </div>
        </Field>
      )}
      {s.updatedAt && <p className="mt-2 text-xs text-slate-500">{t('messagingX.sms.updatedAt', { at: formatDateTime(s.updatedAt) })}</p>}
    </Card>
  );
}
