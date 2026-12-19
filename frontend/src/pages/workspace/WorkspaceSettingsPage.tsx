import { useEffect, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Eraser, Eye } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { formatDate, formatDateTime, formatNumber } from '@/lib/format';
import { useApiMutation } from '@/lib/hooks';
import {
  parseDueDays, RETENTION_FIELDS, RETENTION_MAX, RETENTION_MIN, retentionErrors,
  type ReminderSettings, type RetentionField, type RetentionRunResult, type RetentionSettings, type SettingsEnvelope,
} from '@/lib/workspace';
import { Button } from '@/components/ui/Button';
import { Card, PageHeader } from '@/components/ui/Card';
import { DataTable } from '@/components/ui/DataTable';
import { Field, Input, Toggle } from '@/components/ui/form';
import { ConfirmDialog } from '@/components/ui/Modal';
import { ErrorState, LoadingState } from '@/components/ui/states';

/** Workspace administration: reminder schedule (appointments, payment due dates) and data retention of operational logs. */
export default function WorkspaceSettingsPage() {
  const { t } = useTranslation();
  return (
    <div>
      <PageHeader title={t('workspace.settings.title')} subtitle={t('workspace.settings.subtitle')} />
      <div className="grid grid-cols-1 gap-4 xl:grid-cols-2">
        <RemindersCard />
        <RetentionCard />
      </div>
    </div>
  );
}

export function RemindersCard() {
  const { t } = useTranslation();
  const q = useQuery({ queryKey: ['settings', 'reminders'], queryFn: () => api.get<SettingsEnvelope<ReminderSettings>>('settings/reminders') });
  const [days, setDays] = useState('');
  const [accountants, setAccountants] = useState(true);
  const [minutes, setMinutes] = useState('');
  const [touched, setTouched] = useState(false);
  useEffect(() => {
    if (!q.data) return;
    setDays(q.data.value.paymentDueDays.join(', '));
    setAccountants(q.data.value.notifyAccountants);
    setMinutes(q.data.value.defaultActivityReminderMinutes == null ? '' : String(q.data.value.defaultActivityReminderMinutes));
  }, [q.data]);
  const parsed = parseDueDays(days);
  const minutesNum = minutes.trim() === '' ? null : Number(minutes);
  const minutesOk = minutesNum === null || (Number.isInteger(minutesNum) && minutesNum >= 0 && minutesNum <= 10080);
  const save = useApiMutation({
    fn: () => api.put<SettingsEnvelope<ReminderSettings>>('settings/reminders', { paymentDueDays: parsed, notifyAccountants: accountants, defaultActivityReminderMinutes: minutesNum }),
    invalidate: [['settings', 'reminders']],
  });
  if (q.isLoading) return <Card title={t('workspace.settings.reminders')}><LoadingState /></Card>;
  if (q.error) return <Card title={t('workspace.settings.reminders')}><ErrorState error={q.error} onRetry={() => void q.refetch()} /></Card>;
  return (
    <Card title={t('workspace.settings.reminders')}>
      <form className="space-y-3" noValidate onSubmit={(e) => { e.preventDefault(); setTouched(true); if (parsed && minutesOk) save.mutate(); }}>
        <Field label={t('workspace.settings.paymentDueDays')} hint={t('workspace.settings.paymentDueDaysHint')} error={touched && !parsed ? t('workspace.settings.paymentDueDaysInvalid') : undefined}>
          <Input value={days} placeholder="7, 3, 1" invalid={touched && !parsed} onChange={(e) => setDays(e.target.value)} />
        </Field>
        <Toggle checked={accountants} onChange={setAccountants} label={t('workspace.settings.notifyAccountants')} />
        <Field label={t('workspace.settings.defaultReminder')} hint={t('workspace.settings.defaultReminderHint')} error={touched && !minutesOk ? t('workspace.activities.reminderRange') : undefined}>
          <Input type="number" min={0} max={10080} value={minutes} invalid={touched && !minutesOk} onChange={(e) => setMinutes(e.target.value)} />
        </Field>
        {q.data?.updatedAt && <p className="text-xs text-slate-500">{t('workspace.settings.updatedAt', { at: formatDateTime(q.data.updatedAt) })}</p>}
        <Button type="submit" loading={save.isPending}>{t('common.save')}</Button>
      </form>
    </Card>
  );
}

function RetentionCard() {
  const { t } = useTranslation();
  const q = useQuery({ queryKey: ['settings', 'retention'], queryFn: () => api.get<SettingsEnvelope<RetentionSettings>>('settings/retention') });
  const [v, setV] = useState<Record<RetentionField, string>>({ auditLogDays: '', integrationLogDays: '', messageLogDays: '', notificationDays: '' });
  const [auto, setAuto] = useState(false);
  const [touched, setTouched] = useState(false);
  const [result, setResult] = useState<RetentionRunResult | null>(null);
  const [confirm, setConfirm] = useState(false);
  useEffect(() => {
    if (!q.data) return;
    const s = q.data.value;
    setV(Object.fromEntries(RETENTION_FIELDS.map((f) => [f, s[f] == null ? '' : String(s[f])])) as Record<RetentionField, string>);
    setAuto(s.autoPurgeEnabled);
  }, [q.data]);
  const errors = retentionErrors(v);
  const saved = q.data?.value;
  const dirty = !!saved && (auto !== saved.autoPurgeEnabled || RETENTION_FIELDS.some((f) => v[f].trim() !== (saved[f] == null ? '' : String(saved[f]))));
  const save = useApiMutation({
    fn: () => api.put<SettingsEnvelope<RetentionSettings>>('settings/retention', {
      ...Object.fromEntries(RETENTION_FIELDS.map((f) => [f, v[f].trim() === '' ? null : Number(v[f])])), autoPurgeEnabled: auto,
    }),
    invalidate: [['settings', 'retention']],
    onSuccess: () => setResult(null),
  });
  const preview = useApiMutation({ fn: () => api.post<RetentionRunResult>('settings/retention/preview'), success: false, onSuccess: setResult });
  const purge = useApiMutation({
    fn: () => api.post<RetentionRunResult>('settings/retention/purge'),
    success: (r) => t('workspace.settings.purged', { count: r.total }),
    onSuccess: (r) => { setResult(r); setConfirm(false); },
  });
  if (q.isLoading) return <Card title={t('workspace.settings.retention')}><LoadingState /></Card>;
  if (q.error) return <Card title={t('workspace.settings.retention')}><ErrorState error={q.error} onRetry={() => void q.refetch()} /></Card>;
  const total = result?.targets.reduce((s, x) => s + x.rows, 0) ?? 0;
  return (
    <Card title={t('workspace.settings.retention')}>
      <p className="mb-3 text-sm text-slate-500">{t('workspace.settings.retentionHint')}</p>
      <form className="space-y-3" noValidate onSubmit={(e) => { e.preventDefault(); setTouched(true); if (!Object.keys(errors).length) save.mutate(); }}>
        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
          {RETENTION_FIELDS.map((f) => (
            <Field key={f} label={t(`workspace.settings.fields.${f}` as never)}
              hint={t('workspace.settings.daysHint', { min: RETENTION_MIN[f], max: RETENTION_MAX })}
              error={touched && errors[f] ? t('workspace.settings.daysRange', { min: RETENTION_MIN[f], max: RETENTION_MAX }) : undefined}>
              <Input type="number" min={RETENTION_MIN[f]} max={RETENTION_MAX} placeholder={t('workspace.settings.keepForever')} value={v[f]} invalid={touched && !!errors[f]}
                onChange={(e) => setV({ ...v, [f]: e.target.value })} />
            </Field>
          ))}
        </div>
        <Toggle checked={auto} onChange={setAuto} label={t('workspace.settings.autoPurge')} />
        {q.data?.updatedAt && <p className="text-xs text-slate-500">{t('workspace.settings.updatedAt', { at: formatDateTime(q.data.updatedAt) })}</p>}
        <div className="flex flex-wrap gap-2">
          <Button type="submit" disabled={!dirty} loading={save.isPending}>{t('common.save')}</Button>
          <Button type="button" variant="secondary" icon={<Eye className="h-4 w-4" />} disabled={dirty} title={dirty ? t('workspace.settings.saveFirst') : undefined}
            loading={preview.isPending} onClick={() => preview.mutate()}>{t('workspace.settings.previewPurge')}</Button>
          <Button type="button" variant="danger" icon={<Eraser className="h-4 w-4" />} disabled={dirty} title={dirty ? t('workspace.settings.saveFirst') : undefined}
            onClick={() => setConfirm(true)}>{t('workspace.settings.purgeNow')}</Button>
        </div>
      </form>
      {result && (
        <div className="mt-4" data-testid="retention-result">
          <p className="mb-2 text-sm font-medium">
            {result.dryRun ? t('workspace.settings.previewTotal', { count: total }) : t('workspace.settings.purged', { count: total })}
          </p>
          <DataTable rows={result.targets} rowKey={(r) => r.table}
            empty={<div className="py-3 text-center text-sm text-slate-500">{t('workspace.settings.nothingConfigured')}</div>}
            columns={[
              { key: 'category', header: t('workspace.settings.category'), render: (r) => t(`workspace.settings.categories.${r.category}` as never, { defaultValue: r.category }) },
              { key: 'table', header: t('workspace.settings.table'), render: (r) => <code className="text-xs">{r.table}</code> },
              { key: 'cutoff', header: t('workspace.settings.cutoff'), render: (r) => formatDate(r.cutoff) },
              { key: 'rows', header: t('workspace.settings.rows'), align: 'right', render: (r) => formatNumber(r.rows) },
            ]} />
        </div>
      )}
      <ConfirmDialog open={confirm} onClose={() => setConfirm(false)} danger loading={purge.isPending} message={t('workspace.settings.purgeConfirm')}
        confirmLabel={t('workspace.settings.purgeNow')} onConfirm={() => purge.mutate()} />
    </Card>
  );
}
