import { useEffect } from 'react';
import { useForm, Controller } from 'react-hook-form';
import { z } from 'zod';
import { zodResolver } from '@hookform/resolvers/zod';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { Priorities, TaskStatuses } from '@/lib/codes';
import { fromDateTimeInput, toDateTimeInput } from '@/lib/format';
import { useApiMutation } from '@/lib/hooks';
import { applyFieldErrors } from '@/lib/errors';
import { useAuth } from '@/lib/auth';
import type { Task } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { EnumSelect, Field, Input, Textarea } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { UserSelect } from './pickers';

const schema = z.object({
  title: z.string().trim().min(1).max(300),
  description: z.string().max(4000).optional(),
  taskType: z.string().max(30).optional(),
  assigneeUserId: z.number().nullable(),
  dueAt: z.string().optional(),
  priority: z.string().min(1),
  status: z.string().min(1),
});
type FormValues = z.infer<typeof schema>;

export function TaskFormDialog({ open, onClose, task, entityType, entityId }: { open: boolean; onClose: () => void; task?: Task | null; entityType?: string; entityId?: number }) {
  const { t } = useTranslation();
  const { user } = useAuth();
  const form = useForm<FormValues>({ resolver: zodResolver(schema) });
  useEffect(() => {
    if (open)
      form.reset({
        title: task?.title ?? '', description: task?.description ?? '', taskType: task?.taskType ?? 'GENERAL', assigneeUserId: task?.assigneeUserId ?? user?.id ?? null,
        dueAt: toDateTimeInput(task?.dueAt), priority: task?.priority ?? 'MEDIUM', status: task?.status ?? 'OPEN',
      });
  }, [open, task, user, form]);
  const save = useApiMutation({
    fn: (v: FormValues) => {
      const body = {
        ...v, description: v.description || null, dueAt: fromDateTimeInput(v.dueAt), entityType: task?.entityType ?? entityType ?? null,
        entityId: task?.entityId ?? entityId ?? null, rowVersion: task?.rowVersion,
      };
      return task ? api.put(`tasks/${task.id}`, body) : api.post('tasks', body);
    },
    invalidate: [['tasks']],
    onSuccess: onClose,
    onError: (e) => applyFieldErrors(e, form.setError, Object.keys(form.getValues())),
  });
  const submit = form.handleSubmit((v) => save.mutate(v));
  const err = form.formState.errors;
  return (
    <Modal open={open} onClose={onClose} title={task ? t('tasks.edit') : t('tasks.add')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={save.isPending} onClick={submit}>{t('common.save')}</Button></>}>
      <form className="grid grid-cols-1 gap-3 sm:grid-cols-2" onSubmit={submit}>
        <Field label={t('tasks.taskTitle')} required className="sm:col-span-2" error={err.title?.message}><Input {...form.register('title')} invalid={!!err.title} /></Field>
        <Field label={t('tasks.assignee')} error={err.assigneeUserId?.message}>
          <Controller control={form.control} name="assigneeUserId" render={({ field }) => <UserSelect value={field.value} onChange={field.onChange} />} />
        </Field>
        <Field label={t('tasks.dueAt')} error={err.dueAt?.message}><Input type="datetime-local" {...form.register('dueAt')} /></Field>
        <Field label={t('tasks.priority')} error={err.priority?.message}><EnumSelect group="priority" codes={Priorities} placeholder={false} {...form.register('priority')} /></Field>
        <Field label={t('tasks.status')} error={err.status?.message}><EnumSelect group="taskStatus" codes={TaskStatuses} placeholder={false} {...form.register('status')} /></Field>
        <Field label={t('tasks.taskType')} error={err.taskType?.message}><Input {...form.register('taskType')} /></Field>
        <Field label={t('tasks.description')} className="sm:col-span-2" error={err.description?.message}><Textarea {...form.register('description')} /></Field>
      </form>
    </Modal>
  );
}
