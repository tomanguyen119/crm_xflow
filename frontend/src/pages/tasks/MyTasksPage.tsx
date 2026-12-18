import { useState } from 'react';
import { Link } from 'react-router-dom';
import { CheckCircle2, Plus } from 'lucide-react';
import clsx from 'clsx';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { ActivityEntityTypes, TaskStatuses } from '@/lib/codes';
import { formatDateTime } from '@/lib/format';
import { useApiMutation, useListParams, usePaged } from '@/lib/hooks';
import { useEnumLabel } from '@/lib/i18n-helpers';
import { P } from '@/lib/permissions';
import type { Task } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { Card, PageHeader } from '@/components/ui/Card';
import { DataTable, Pagination } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { Checkbox, EnumSelect, Select } from '@/components/ui/form';
import { StatusBadge } from '@/components/ui/Badge';
import { TaskFormDialog } from '@/components/shared/TaskForm';
import { isOverdue } from '@/components/shared/TasksPanel';
import { useUserName } from '@/components/shared/pickers';

const entityPath: Record<string, string> = { LEAD: 'leads', CUSTOMER: 'customers', OPPORTUNITY: 'opportunities', QUOTATION: 'quotations', CONTRACT: 'contracts' };

export default function MyTasksPage() {
  const { t } = useTranslation();
  const label = useEnumLabel();
  const { can } = useAuth();
  const userName = useUserName();
  const lp = useListParams({ sortBy: 'dueAt', sortDesc: false, filters: { assignee: 'me', status: 'OPEN' } });
  const list = usePaged<Task>('tasks', lp.query);
  const [editing, setEditing] = useState<Task | null | 'new'>(null);
  const complete = useApiMutation({ fn: (id: number) => api.post(`tasks/${id}/complete`), invalidate: [['tasks']], success: t('tasks.completed') });
  const f = lp.params.filters;
  return (
    <div>
      <PageHeader title={t('tasks.myTasks')} actions={can(P.TasksManage) && <Button icon={<Plus className="h-4 w-4" />} onClick={() => setEditing('new')}>{t('tasks.add')}</Button>} />
      <Card bodyClassName="p-0">
        <FilterBar search={lp.params.search} onSearch={lp.setSearch} onReset={() => { lp.reset(); lp.setFilter('assignee', 'me'); }}>
          <FilterItem label={t('tasks.assignee')}>
            <Select value={f.assignee ?? 'me'} onChange={(e) => lp.setFilter('assignee', e.target.value)}>
              <option value="me">{t('tasks.assignedToMe')}</option>
              <option value="">{t('tasks.allTasks')}</option>
            </Select>
          </FilterItem>
          <FilterItem label={t('tasks.status')}><EnumSelect group="taskStatus" codes={TaskStatuses} placeholder={t('common.all')} value={f.status ?? ''} onChange={(e) => lp.setFilter('status', e.target.value)} /></FilterItem>
          <FilterItem label={t('tasks.related')}><EnumSelect group="entityType" codes={ActivityEntityTypes} placeholder={t('common.all')} value={f.entityType ?? ''} onChange={(e) => lp.setFilter('entityType', e.target.value)} /></FilterItem>
          <div className="pb-1.5"><Checkbox label={t('tasks.overdueOnly')} checked={f.overdue === 'true'} onChange={(e) => lp.setFilter('overdue', e.target.checked ? 'true' : '')} /></div>
        </FilterBar>
        <DataTable<Task>
          rows={list.data?.items} loading={list.isLoading} fetching={list.isFetching} error={list.error} onRetry={() => void list.refetch()}
          sortBy={lp.params.sortBy} sortDesc={lp.params.sortDesc} onSort={lp.toggleSort}
          empty={<div className="py-10 text-center text-sm text-slate-500">{t('tasks.empty')}</div>}
          rowClassName={(task) => (isOverdue(task) ? 'bg-red-50/40' : undefined)}
          columns={[
            { key: 'title', header: t('tasks.taskTitle'), sortable: true, render: (task) => <button type="button" className="text-left font-medium text-slate-800 hover:text-brand-700" onClick={() => can(P.TasksManage) && setEditing(task)}>{task.title}</button> },
            { key: 'related', header: t('tasks.related'), render: (task) => task.entityType && task.entityId ? (entityPath[task.entityType] ? <Link className="text-brand-700 hover:underline" to={`/${entityPath[task.entityType]}/${task.entityId}`}>{label('entityType', task.entityType)} #{task.entityId}</Link> : `${label('entityType', task.entityType)} #${task.entityId}`) : '—' },
            { key: 'dueAt', header: t('tasks.dueAt'), sortable: true, render: (task) => <span className={clsx(isOverdue(task) && 'font-medium text-red-600')}>{formatDateTime(task.dueAt)}{isOverdue(task) && ` · ${t('tasks.overdue')}`}</span> },
            { key: 'priority', header: t('tasks.priority'), sortable: true, render: (task) => <StatusBadge group="priority" code={task.priority} /> },
            { key: 'status', header: t('tasks.status'), render: (task) => <StatusBadge group="taskStatus" code={task.status} /> },
            { key: 'assignee', header: t('tasks.assignee'), render: (task) => userName(task.assigneeUserId, task.assigneeName) },
            {
              key: 'actions', header: '', align: 'right', render: (task) => can(P.TasksManage) && (task.status === 'OPEN' || task.status === 'IN_PROGRESS') && (
                <Button size="sm" variant="secondary" icon={<CheckCircle2 className="h-4 w-4" />} loading={complete.isPending && complete.variables === task.id} onClick={() => complete.mutate(task.id)}>{t('tasks.complete')}</Button>
              ),
            },
          ]}
        />
        {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
      </Card>
      <TaskFormDialog open={editing !== null} onClose={() => setEditing(null)} task={editing === 'new' ? null : editing} />
    </div>
  );
}
