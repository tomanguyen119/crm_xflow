import { useState } from 'react';
import { CheckCircle2, Plus } from 'lucide-react';
import clsx from 'clsx';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { formatDateTime, parseDate } from '@/lib/format';
import { useApiMutation, usePaged } from '@/lib/hooks';
import { P } from '@/lib/permissions';
import type { Task } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { Card } from '@/components/ui/Card';
import { StatusBadge } from '@/components/ui/Badge';
import { EmptyState, ErrorState, LoadingState } from '@/components/ui/states';
import { TaskFormDialog } from './TaskForm';
import { useUserName } from './pickers';

export function isOverdue(task: Task): boolean {
  if (task.isOverdue !== undefined) return task.isOverdue;
  const d = parseDate(task.dueAt);
  return !!d && d.getTime() < Date.now() && (task.status === 'OPEN' || task.status === 'IN_PROGRESS');
}

export function TasksPanel({ entityType, entityId }: { entityType: string; entityId: number }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const userName = useUserName();
  const [editing, setEditing] = useState<Task | null | 'new'>(null);
  const list = usePaged<Task>('tasks', { entityType, entityId, page: 1, pageSize: 100 }, can(P.TasksView));
  const complete = useApiMutation({ fn: (id: number) => api.post(`tasks/${id}/complete`), invalidate: [['tasks']], success: t('tasks.completed') });
  if (!can(P.TasksView)) return null;
  return (
    <Card title={t('tasks.title')} actions={can(P.TasksManage) && <Button size="sm" icon={<Plus className="h-4 w-4" />} onClick={() => setEditing('new')}>{t('tasks.add')}</Button>}>
      {list.isLoading ? <LoadingState /> : list.error ? <ErrorState error={list.error} /> : (list.data?.items.length ?? 0) === 0 ? <EmptyState message={t('tasks.empty')} /> : (
        <ul className="divide-y divide-slate-100">
          {list.data!.items.map((task) => (
            <li key={task.id} className="flex flex-wrap items-center gap-2 py-2">
              <button type="button" className="flex-1 text-left text-sm text-slate-800 hover:text-brand-700" onClick={() => can(P.TasksManage) && setEditing(task)}>
                {task.title}
              </button>
              <span className={clsx('text-xs', isOverdue(task) ? 'font-medium text-red-600' : 'text-slate-500')}>{formatDateTime(task.dueAt)}</span>
              <span className="text-xs text-slate-500">{userName(task.assigneeUserId, task.assigneeName)}</span>
              <StatusBadge group="priority" code={task.priority} />
              <StatusBadge group="taskStatus" code={task.status} />
              {can(P.TasksManage) && (task.status === 'OPEN' || task.status === 'IN_PROGRESS') && (
                <Button size="sm" variant="ghost" icon={<CheckCircle2 className="h-4 w-4" />} loading={complete.isPending && complete.variables === task.id} onClick={() => complete.mutate(task.id)}>
                  {t('tasks.complete')}
                </Button>
              )}
            </li>
          ))}
        </ul>
      )}
      <TaskFormDialog open={editing !== null} onClose={() => setEditing(null)} task={editing === 'new' ? null : editing} entityType={entityType} entityId={entityId} />
    </Card>
  );
}
