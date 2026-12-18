import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { ActivityEntityTypes, ActivityTypes } from '@/lib/codes';
import { serverFieldErrors } from '@/lib/errors';
import { fromDateTimeInput, toDateTimeInput } from '@/lib/format';
import { useApiMutation } from '@/lib/hooks';
import { activityParentLink, ActivityStatuses, validateActivity, type ActivityForm, type ActivityFormErrors, type CalendarActivity } from '@/lib/workspace';
import { RecordPicker } from '@/components/shared/pickers';
import { Button } from '@/components/ui/Button';
import { EnumSelect, Field, Input, Select, Textarea } from '@/components/ui/form';
import { Modal, PromptDialog } from '@/components/ui/Modal';

const editableTypes = ActivityTypes.filter((x) => x !== 'SYSTEM');

const emptyForm = (at: string, reminder: number | null): ActivityForm => ({
  entityType: 'LEAD', entityId: null, activityType: 'MEETING', subject: '', content: '', location: '', at, durationMinutes: '60',
  status: 'PLANNED', reminderMinutes: reminder === null ? '' : String(reminder), outcome: '',
});

const fromActivity = (a: CalendarActivity): ActivityForm => ({
  entityType: a.entityType, entityId: a.entityId, activityType: a.activityType, subject: a.subject, content: a.content ?? '', location: a.location ?? '',
  at: toDateTimeInput(a.activityAt), durationMinutes: a.durationMinutes == null ? '' : String(a.durationMinutes), status: a.status,
  reminderMinutes: a.reminderMinutes == null ? '' : String(a.reminderMinutes), outcome: a.outcome ?? '',
});

/** Whether the signed-in user may change an activity (mirrors ActivityService.EnsureCanChange). */
export function useCanChangeActivity() {
  const { user } = useAuth();
  return (a: CalendarActivity) => a.activityType !== 'SYSTEM' && (a.userId === user?.id || user?.dataScope === 'ALL');
}

interface Props {
  open: boolean;
  onClose: () => void;
  /** Activity to edit; null creates a new one at `defaultAt` (datetime-local value). */
  activity: CalendarActivity | null;
  defaultAt: string;
  defaultReminder: number | null;
}

/** Create / edit / complete / cancel one activity from the calendar. */
export function ActivityDialog({ open, onClose, activity, defaultAt, defaultReminder }: Props) {
  const { t } = useTranslation();
  const canChange = useCanChangeActivity();
  const [f, setF] = useState<ActivityForm>(emptyForm(defaultAt, defaultReminder));
  const [touched, setTouched] = useState(false);
  const [serverErrors, setServerErrors] = useState<ActivityFormErrors>({});
  const [prompt, setPrompt] = useState<'complete' | 'cancel' | null>(null);
  const readOnly = !!activity && !canChange(activity);

  useEffect(() => {
    if (!open) return;
    setF(activity ? fromActivity(activity) : emptyForm(defaultAt, defaultReminder));
    setTouched(false);
    setServerErrors({});
  }, [open, activity, defaultAt, defaultReminder]);

  const clientErrors = validateActivity(f);
  const err = (k: keyof ActivityForm) => serverErrors[k] ?? (touched && clientErrors[k] ? t(clientErrors[k] as never) : undefined);
  const set = (patch: Partial<ActivityForm>) => { setF((x) => ({ ...x, ...patch })); setServerErrors({}); };

  const invalidate = [['activities'], ['workspace-calendar']];
  const save = useApiMutation({
    fn: () => {
      const body = {
        entityType: f.entityType, entityId: f.entityId, activityType: f.activityType, subject: f.subject.trim(), content: f.content.trim() || null,
        outcome: f.outcome.trim() || null, activityAt: fromDateTimeInput(f.at), durationMinutes: f.durationMinutes ? Number(f.durationMinutes) : null,
        status: f.status, location: f.location.trim() || null,
        reminderMinutes: f.status === 'PLANNED' && f.reminderMinutes ? Number(f.reminderMinutes) : null, rowVersion: activity?.rowVersion,
      };
      return activity ? api.put<CalendarActivity>(`activities/${activity.id}`, body) : api.post<CalendarActivity>('activities', body);
    },
    invalidate,
    success: t('workspace.activities.saved'),
    onSuccess: onClose,
    onError: (e) => {
      const fields = serverFieldErrors(e, ['entityType', 'entityId', 'activityType', 'subject', 'activityAt', 'durationMinutes', 'reminderMinutes', 'status', 'location']);
      if (!Object.keys(fields).length) return false;
      const { activityAt, ...rest } = fields as Record<string, string>;
      setServerErrors({ ...rest, ...(activityAt ? { at: activityAt } : {}) });
      return true;
    },
  });
  const finish = useApiMutation({
    fn: ({ kind, note }: { kind: 'complete' | 'cancel'; note: string }) =>
      api.post<CalendarActivity>(`activities/${activity!.id}/${kind}`, { outcome: note || null, rowVersion: activity!.rowVersion }),
    invalidate,
    success: (a) => t(a.status === 'DONE' ? 'workspace.activities.completed' : 'workspace.activities.cancelled'),
    onSuccess: () => { setPrompt(null); onClose(); },
  });

  const submit = () => {
    setTouched(true);
    if (Object.keys(clientErrors).length) return;
    save.mutate();
  };
  const parentLink = activity ? activityParentLink(activity) : null;
  const planned = activity?.status === 'PLANNED';

  return (
    <>
      <Modal open={open} onClose={onClose} size="lg" title={activity ? t('workspace.activities.edit') : t('workspace.activities.create')}
        footer={
          <div className="flex w-full flex-wrap items-center justify-between gap-2">
            <div className="flex gap-2">
              {activity && planned && !readOnly && (
                <>
                  <Button variant="secondary" onClick={() => setPrompt('complete')}>{t('workspace.activities.complete')}</Button>
                  <Button variant="ghost" onClick={() => setPrompt('cancel')}>{t('workspace.activities.cancelActivity')}</Button>
                </>
              )}
            </div>
            <div className="flex gap-2">
              <Button variant="secondary" onClick={onClose}>{t('common.close')}</Button>
              {!readOnly && <Button loading={save.isPending} onClick={submit}>{t('common.save')}</Button>}
            </div>
          </div>
        }>
        {readOnly && (
          <p className="mb-3 rounded border border-amber-200 bg-amber-50 p-2 text-sm text-amber-900">
            {activity?.activityType === 'SYSTEM' ? t('workspace.activities.systemReadOnly') : t('workspace.activities.notOwner')}
          </p>
        )}
        <fieldset disabled={readOnly} className="grid grid-cols-1 gap-3 sm:grid-cols-2">
          <Field label={t('workspace.activities.relatedType')} required error={err('entityType')}>
            <EnumSelect group="entityType" codes={ActivityEntityTypes} placeholder={false} value={f.entityType}
              onChange={(e) => set({ entityType: e.target.value, entityId: null })} />
          </Field>
          <Field label={t('workspace.activities.related')} required error={err('entityId')}
            hint={parentLink ? <Link className="text-brand-700 hover:underline" to={parentLink}>{t('workspace.activities.openRecord')}</Link> : undefined}>
            <RecordPicker entityType={f.entityType} value={f.entityId} initialLabel={activity && activity.entityType === f.entityType ? activity.entityName : null}
              disabled={readOnly} invalid={!!err('entityId')} onChange={(id) => set({ entityId: id })} />
          </Field>
          <Field label={t('workspace.activities.type')} required error={err('activityType')}>
            <EnumSelect group="activityType" codes={activity?.activityType === 'SYSTEM' ? ActivityTypes : editableTypes} placeholder={false} value={f.activityType}
              onChange={(e) => set({ activityType: e.target.value })} />
          </Field>
          <Field label={t('workspace.activities.status')}>
            <Select value={f.status}
              onChange={(e) => set({ status: e.target.value as ActivityForm['status'], ...(e.target.value !== 'PLANNED' ? { reminderMinutes: '' } : {}) })}>
              {ActivityStatuses.filter((s) => s !== 'CANCELLED' || activity?.status === 'CANCELLED').map((s) => (
                <option key={s} value={s}>{t(`workspace.activities.statuses.${s}` as never)}</option>
              ))}
            </Select>
          </Field>
          <Field label={t('workspace.activities.subject')} required error={err('subject')} className="sm:col-span-2">
            <Input value={f.subject} maxLength={300} invalid={!!err('subject')} onChange={(e) => set({ subject: e.target.value })} />
          </Field>
          <Field label={t('workspace.activities.at')} required error={err('at')}>
            <Input type="datetime-local" value={f.at} invalid={!!err('at')} onChange={(e) => set({ at: e.target.value })} />
          </Field>
          <Field label={t('workspace.activities.duration')} error={err('durationMinutes')}>
            <Input type="number" min={0} max={1440} value={f.durationMinutes} invalid={!!err('durationMinutes')} onChange={(e) => set({ durationMinutes: e.target.value })} />
          </Field>
          <Field label={t('workspace.activities.location')} error={err('location')}>
            <Input value={f.location} maxLength={300} onChange={(e) => set({ location: e.target.value })} />
          </Field>
          <Field label={t('workspace.activities.reminder')} error={err('reminderMinutes')} hint={t('workspace.activities.reminderHint')}>
            <Input type="number" min={0} max={10080} value={f.reminderMinutes} disabled={readOnly || f.status !== 'PLANNED'} invalid={!!err('reminderMinutes')}
              onChange={(e) => set({ reminderMinutes: e.target.value })} />
          </Field>
          <Field label={t('workspace.activities.content')} className="sm:col-span-2">
            <Textarea rows={3} value={f.content} onChange={(e) => set({ content: e.target.value })} />
          </Field>
          {f.status === 'DONE' && (
            <Field label={t('workspace.activities.outcome')} className="sm:col-span-2">
              <Textarea rows={2} maxLength={1000} value={f.outcome} onChange={(e) => set({ outcome: e.target.value })} />
            </Field>
          )}
        </fieldset>
        {activity?.userName && <p className="mt-3 text-xs text-slate-500">{t('workspace.activities.owner')}: {activity.userName}</p>}
      </Modal>
      <PromptDialog open={prompt !== null} onClose={() => setPrompt(null)} loading={finish.isPending} danger={prompt === 'cancel'}
        title={prompt === 'cancel' ? t('workspace.activities.cancelTitle') : t('workspace.activities.completeTitle')}
        label={prompt === 'cancel' ? t('workspace.activities.reasonLabel') : t('workspace.activities.outcomeLabel')}
        confirmLabel={prompt === 'cancel' ? t('workspace.activities.cancelActivity') : t('workspace.activities.complete')}
        onSubmit={(note) => prompt && finish.mutate({ kind: prompt, note })} />
    </>
  );
}
