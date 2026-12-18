import { useTranslation } from 'react-i18next';
import { formatDateTime } from '@/lib/format';
import { tx } from '@/lib/i18n-helpers';
import { MAX_INACTIVE_DAYS, SCHEDULE_FREQUENCIES, TRIGGER_INACTIVE, TRIGGER_SCHEDULE, hasTriggerSettings, type TriggerSettings } from '@/lib/automationX';
import { Field, Input, Select } from '@/components/ui/form';

const intOrNull = (v: string) => (v === '' ? null : Number(v));

/** Settings of the scheduled triggers (customer.inactive, schedule.fired), shown under the trigger select of the builder. */
export function TriggerSettingsEditor({ trigger, value, onChange, disabled, nextRunAt }: {
  trigger: string; value: TriggerSettings | null; onChange: (v: TriggerSettings) => void; disabled?: boolean; nextRunAt?: string | null;
}) {
  const { t } = useTranslation();
  if (!hasTriggerSettings(trigger)) return null;
  const s = value ?? {};
  const set = (patch: Partial<TriggerSettings>) => onChange({ ...s, ...patch });
  return (
    <div className="rounded-lg border border-brand-100 bg-brand-50/40 p-3" data-testid="wf-trigger-settings">
      <div className="mb-2 text-xs font-semibold text-slate-700">{t('automationX.trigger.title')}</div>
      {trigger === TRIGGER_INACTIVE && (
        <div className="grid grid-cols-1 gap-3 md:grid-cols-3">
          <Field label={t('automationX.trigger.inactiveDays')} required hint={t('automationX.trigger.inactiveHint')}>
            <Input type="number" min={1} max={MAX_INACTIVE_DAYS} name="inactiveDays" value={s.inactiveDays ?? ''} disabled={disabled} onChange={(e) => set({ inactiveDays: intOrNull(e.target.value) })} />
          </Field>
        </div>
      )}
      {trigger === TRIGGER_SCHEDULE && (
        <div className="grid grid-cols-1 gap-3 md:grid-cols-4">
          <Field label={t('automationX.trigger.frequency')} required>
            <Select name="frequency" value={s.frequency ?? ''} disabled={disabled} onChange={(e) => set({ frequency: e.target.value })}>
              <option value="">{t('common.select')}</option>
              {SCHEDULE_FREQUENCIES.map((f) => <option key={f} value={f}>{tx(`automationX.frequency.${f}`)}</option>)}
            </Select>
          </Field>
          <Field label={t('automationX.trigger.time')} required hint={t('automationX.trigger.timeHint')}>
            <Input type="time" name="time" value={s.time ?? ''} disabled={disabled} onChange={(e) => set({ time: e.target.value })} />
          </Field>
          {s.frequency === 'WEEKLY' && (
            <Field label={t('automationX.trigger.dayOfWeek')} required>
              <Select name="dayOfWeek" value={s.dayOfWeek ?? ''} disabled={disabled} onChange={(e) => set({ dayOfWeek: intOrNull(e.target.value) })}>
                <option value="">{t('common.select')}</option>
                {[1, 2, 3, 4, 5, 6, 7].map((d) => <option key={d} value={d}>{tx(`automationX.weekday.${d}`)}</option>)}
              </Select>
            </Field>
          )}
          {s.frequency === 'MONTHLY' && (
            <Field label={t('automationX.trigger.dayOfMonth')} required hint={t('automationX.trigger.dayOfMonthHint')}>
              <Input type="number" min={1} max={31} name="dayOfMonth" value={s.dayOfMonth ?? ''} disabled={disabled} onChange={(e) => set({ dayOfMonth: intOrNull(e.target.value) })} />
            </Field>
          )}
          {nextRunAt && <p className="self-end pb-2 text-xs text-slate-600">{t('automationX.trigger.nextRun', { at: formatDateTime(nextRunAt) })}</p>}
        </div>
      )}
    </div>
  );
}
