import { useState } from 'react';
import { useForm } from 'react-hook-form';
import { z } from 'zod';
import { zodResolver } from '@hookform/resolvers/zod';
import { Plus, Trash2 } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { ActivityTypes } from '@/lib/codes';
import { formatDateTime, fromDateTimeInput, toDateTimeInput } from '@/lib/format';
import { useApiMutation, usePaged } from '@/lib/hooks';
import { useEnumLabel } from '@/lib/i18n-helpers';
import { P } from '@/lib/permissions';
import { applyFieldErrors } from '@/lib/errors';
import { optionalNumber } from '@/lib/zod';
import type { Activity } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { Card } from '@/components/ui/Card';
import { EnumSelect, Field, Input, Textarea } from '@/components/ui/form';
import { ConfirmDialog, Modal } from '@/components/ui/Modal';
import { EmptyState, ErrorState, LoadingState } from '@/components/ui/states';
import { Badge } from '@/components/ui/Badge';

const schema = z.object({
  activityType: z.string().min(1),
  subject: z.string().trim().min(1).max(300),
  content: z.string().optional(),
  outcome: z.string().max(1000).optional(),
  activityAt: z.string().min(1),
  durationMinutes: optionalNumber(z.number().int().min(0)),
});
type FormValues = z.infer<typeof schema>;

interface Props { entityType: string; entityId: number; customerId?: number | null; title?: string; byCustomer?: boolean }

/** Activities of a record. GET activities needs activities.manage, so nothing renders without it. */
export function ActivityTimeline(props: Props) {
  const { can } = useAuth();
  if (!can(P.ActivitiesManage)) return null;
  return <ActivityTimelineInner {...props} />;
}

function ActivityTimelineInner({ entityType, entityId, customerId, title, byCustomer }: Props) {
  const { t } = useTranslation();
  const label = useEnumLabel();
  const { can } = useAuth();
  const [open, setOpen] = useState(false);
  const [toDelete, setToDelete] = useState<Activity | null>(null);
  const query = byCustomer ? { customerId: customerId ?? entityId, page: 1, pageSize: 100 } : { entityType, entityId, page: 1, pageSize: 100 };
  const list = usePaged<Activity>('activities', query);
  const form = useForm<FormValues>({ resolver: zodResolver(schema), defaultValues: { activityType: 'CALL', subject: '', activityAt: toDateTimeInput(new Date()) } });

  const create = useApiMutation({
    fn: (v: FormValues) =>
      api.post('activities', {
        entityType, entityId, customerId: customerId ?? undefined, activityType: v.activityType, subject: v.subject, content: v.content || null,
        outcome: v.outcome || null, activityAt: fromDateTimeInput(v.activityAt), durationMinutes: v.durationMinutes ?? null,
      }),
    invalidate: [['activities']],
    onSuccess: () => {
      setOpen(false);
      form.reset({ activityType: 'CALL', subject: '', activityAt: toDateTimeInput(new Date()) });
    },
    onError: (e) => applyFieldErrors(e, form.setError, Object.keys(form.getValues())),
  });
  const remove = useApiMutation({ fn: (id: number) => api.del(`activities/${id}`), invalidate: [['activities']], success: t('common.deleted'), onSuccess: () => setToDelete(null) });

  const items = [...(list.data?.items ?? [])].sort((a, b) => (b.activityAt ?? '').localeCompare(a.activityAt ?? ''));
  return (
    <Card
      title={title ?? t('activities.title')}
      actions={can(P.ActivitiesManage) && <Button size="sm" icon={<Plus className="h-4 w-4" />} onClick={() => setOpen(true)}>{t('activities.add')}</Button>}
    >
      {list.isLoading ? <LoadingState /> : list.error ? <ErrorState error={list.error} onRetry={() => void list.refetch()} /> : items.length === 0 ? <EmptyState message={t('activities.empty')} /> : (
        <ol className="relative ml-2 border-l border-slate-200">
          {items.map((a) => (
            <li key={a.id} className="mb-4 ml-4">
              <span className="absolute -left-1.5 mt-1.5 h-3 w-3 rounded-full border-2 border-white bg-brand-600" />
              <div className="flex flex-wrap items-center gap-2">
                <Badge tone="brand">{label('activityType', a.activityType)}</Badge>
                <span className="text-sm font-medium text-slate-800">{a.subject}</span>
                <span className="text-xs text-slate-500">{formatDateTime(a.activityAt)}</span>
                {a.userName && <span className="text-xs text-slate-500">{t('activities.by', { name: a.userName })}</span>}
                {can(P.ActivitiesManage) && a.activityType !== 'SYSTEM' && (
                  <button type="button" className="ml-auto text-slate-400 hover:text-red-600" onClick={() => setToDelete(a)} aria-label={t('common.delete')}>
                    <Trash2 className="h-3.5 w-3.5" />
                  </button>
                )}
              </div>
              {a.content && <p className="mt-1 whitespace-pre-wrap text-sm text-slate-600">{a.content}</p>}
              {a.outcome && <p className="mt-1 text-xs text-slate-500"><span className="font-medium">{t('activities.outcome')}:</span> {a.outcome}</p>}
            </li>
          ))}
        </ol>
      )}
      <Modal
        open={open}
        onClose={() => setOpen(false)}
        title={t('activities.add')}
        footer={<><Button variant="secondary" onClick={() => setOpen(false)}>{t('common.cancel')}</Button><Button loading={create.isPending} onClick={form.handleSubmit((v) => create.mutate(v))}>{t('common.save')}</Button></>}
      >
        <form className="grid grid-cols-1 gap-3 sm:grid-cols-2" onSubmit={form.handleSubmit((v) => create.mutate(v))}>
          <Field label={t('activities.type')} required error={form.formState.errors.activityType?.message}>
            <EnumSelect group="activityType" codes={ActivityTypes.filter((x) => x !== 'SYSTEM')} placeholder={false} {...form.register('activityType')} />
          </Field>
          <Field label={t('activities.activityAt')} required error={form.formState.errors.activityAt?.message}>
            <Input type="datetime-local" {...form.register('activityAt')} />
          </Field>
          <Field label={t('activities.subject')} required className="sm:col-span-2" error={form.formState.errors.subject?.message}>
            <Input {...form.register('subject')} invalid={!!form.formState.errors.subject} />
          </Field>
          <Field label={t('activities.content')} className="sm:col-span-2" error={form.formState.errors.content?.message}><Textarea rows={4} {...form.register('content')} /></Field>
          <Field label={t('activities.outcome')} error={form.formState.errors.outcome?.message}><Input {...form.register('outcome')} /></Field>
          <Field label={t('activities.duration')} error={form.formState.errors.durationMinutes?.message}><Input type="number" min={0} {...form.register('durationMinutes')} /></Field>
        </form>
      </Modal>
      <ConfirmDialog open={!!toDelete} onClose={() => setToDelete(null)} danger loading={remove.isPending} onConfirm={() => toDelete && remove.mutate(toDelete.id)} />
    </Card>
  );
}
