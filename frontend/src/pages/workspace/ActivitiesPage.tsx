import { useEffect, useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link, useSearchParams } from 'react-router-dom';
import { CalendarCheck2, CheckSquare, ChevronLeft, ChevronRight, Plus } from 'lucide-react';
import clsx from 'clsx';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { ActivityTypes } from '@/lib/codes';
import { formatDate, formatDateTime, toDateTimeInput, todayInput } from '@/lib/format';
import { useApiMutation } from '@/lib/hooks';
import { enumLabel } from '@/lib/i18n-helpers';
import { P } from '@/lib/permissions';
import {
  activityItem, activityParentLink, ActivityStatuses, addDays, dayStartUtc, fetchAllPages, groupByDay, isDay, monthGrid, shiftAnchor, taskItem, visibleRange,
  weekDays, type CalendarActivity, type CalendarItem, type CalendarView, type ReminderSettings, type SettingsEnvelope,
} from '@/lib/workspace';
import { Badge, StatusBadge, type Tone } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { Card, PageHeader } from '@/components/ui/Card';
import { DataTable } from '@/components/ui/DataTable';
import { FilterItem } from '@/components/ui/FilterBar';
import { EnumSelect, Select, Toggle } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { Tabs } from '@/components/ui/Tabs';
import { ErrorState, Spinner } from '@/components/ui/states';
import type { Task } from '@/types/models';
import { ActivityDialog } from './ActivityDialog';

const MAX_PER_CELL = 3;

const statusTone = (it: CalendarItem): Tone =>
  it.overdue ? 'danger' : it.status === 'PLANNED' || it.status === 'OPEN' || it.status === 'IN_PROGRESS' ? 'brand' : it.status === 'CANCELLED' ? 'neutral' : 'success';

const timeOf = (at: string) => toDateTimeInput(at).slice(11, 16);

/** Calendar (month / week) and list of the signed-in user's activities and tasks; create, edit, complete and cancel from the calendar. */
export default function ActivitiesPage() {
  const { t, i18n } = useTranslation();
  const { can } = useAuth();
  const [params, setParams] = useSearchParams();
  const canActivities = can(P.ActivitiesManage);
  const canTasks = can(P.TasksView);
  const initialDay = params.get('date');
  const [view, setView] = useState<CalendarView>('month');
  const [anchor, setAnchor] = useState(isDay(initialDay) ? initialDay : todayInput());
  const [mine, setMine] = useState(true);
  const [showTasks, setShowTasks] = useState(canTasks);
  const [status, setStatus] = useState('');
  // deep link from the menu: /activities?type=CONSULT (consultation calendar) or ?type=DEMO
  const typeParam = params.get('type');
  const linkedType = typeParam && (ActivityTypes as readonly string[]).includes(typeParam) ? typeParam : '';
  const [activityType, setActivityType] = useState(linkedType);
  useEffect(() => { setActivityType(linkedType); }, [linkedType]);
  const [editing, setEditing] = useState<CalendarActivity | null | 'new'>(null);
  const [newAt, setNewAt] = useState('');
  const [task, setTask] = useState<Task | null>(null);
  const range = visibleRange(view, anchor);
  const lang = i18n.language === 'en' ? 'en-GB' : 'vi-VN';

  const reminders = useQuery({ queryKey: ['settings', 'reminders'], queryFn: () => api.get<SettingsEnvelope<ReminderSettings>>('settings/reminders'), enabled: canActivities });
  const activities = useQuery({
    queryKey: ['workspace-calendar', 'activities', range.from, range.to, mine, status, activityType],
    enabled: canActivities,
    queryFn: ({ signal }) => fetchAllPages<CalendarActivity>('activities', {
      from: dayStartUtc(range.from), to: dayStartUtc(range.to), mine: mine || undefined, status: status || undefined, activityType: activityType || undefined, sortDesc: false,
    }, signal),
  });
  const tasks = useQuery({
    queryKey: ['workspace-calendar', 'tasks', range.from, range.to],
    enabled: canTasks && showTasks,
    queryFn: ({ signal }) => fetchAllPages<Task>('tasks', { assignee: 'me', dueFrom: dayStartUtc(range.from), dueTo: dayStartUtc(range.to), sortDesc: false }, signal),
  });

  // deep link from a reminder notification: /activities?date=yyyy-MM-dd&activity=<id>
  const linkedId = Number(params.get('activity')) || null;
  const linked = useQuery({ queryKey: ['activities', 'one', linkedId], queryFn: () => api.get<CalendarActivity>(`activities/${linkedId}`), enabled: canActivities && !!linkedId });
  useEffect(() => {
    if (linked.data) {
      setEditing(linked.data);
      params.delete('activity');
      setParams(params, { replace: true });
    }
  }, [linked.data]); // eslint-disable-line react-hooks/exhaustive-deps

  const completeTask = useApiMutation({
    fn: (id: number) => api.post(`tasks/${id}/complete`), invalidate: [['workspace-calendar'], ['tasks']], success: t('workspace.activities.taskCompleted'),
    onSuccess: () => setTask(null),
  });

  const items = useMemo(() => {
    const now = Date.now();
    const a = (activities.data?.items ?? []).map((x) => activityItem(x, now));
    const tk = showTasks ? (tasks.data?.items ?? []).filter((x) => !!x.dueAt).map(taskItem) : [];
    return [...a, ...tk].sort((x, y) => x.at.localeCompare(y.at));
  }, [activities.data, tasks.data, showTasks]);
  const byDay = useMemo(() => groupByDay(items), [items]);
  const truncated = !!activities.data?.truncated || !!tasks.data?.truncated;
  const today = todayInput();

  const openNew = (day: string) => {
    const now = new Date();
    const at = day === today ? toDateTimeInput(new Date(Math.ceil(now.getTime() / 3_600_000) * 3_600_000)) : `${day}T09:00`;
    setNewAt(at);
    setEditing('new');
  };
  const openItem = (it: CalendarItem) => {
    if (it.activity) setEditing(it.activity);
    else if (it.task) setTask(it.task);
  };

  const weekdayNames = Array.from({ length: 7 }, (_, i) => new Intl.DateTimeFormat(lang, { weekday: 'short', timeZone: 'UTC' }).format(new Date(Date.UTC(2024, 0, 1 + i))));
  const periodLabel = view === 'week'
    ? `${formatDate(range.from)} – ${formatDate(addDays(range.to, -1))}`
    : new Intl.DateTimeFormat(lang, { month: 'long', year: 'numeric', timeZone: 'UTC' }).format(new Date(`${anchor.slice(0, 7)}-01T00:00:00Z`));
  const loading = activities.isLoading || (showTasks && tasks.isLoading);
  const error = activities.error ?? tasks.error;

  const chip = (it: CalendarItem, compact: boolean) => (
    <button key={it.key} type="button" onClick={(e) => { e.stopPropagation(); openItem(it); }} data-testid={`cal-item-${it.key}`}
      className={clsx('flex w-full items-center gap-1 truncate rounded px-1 py-0.5 text-left text-xs hover:ring-1 hover:ring-brand-300',
        it.kind === 'task' ? 'bg-amber-50 text-amber-900' : it.status === 'PLANNED' ? 'bg-brand-50 text-brand-900' : 'bg-slate-100 text-slate-600',
        it.status === 'CANCELLED' && 'line-through', it.overdue && 'ring-1 ring-red-300')}>
      {it.kind === 'task' ? <CheckSquare className="h-3 w-3 shrink-0" /> : it.status === 'DONE' ? <CalendarCheck2 className="h-3 w-3 shrink-0" /> : null}
      <span className="shrink-0 tabular-nums">{timeOf(it.at)}</span>
      <span className="truncate">{it.title}</span>
      {!compact && <span className="ml-auto shrink-0 text-[10px] opacity-70">{it.kind === 'task' ? t('workspace.activities.task') : enumLabel('activityType', it.type)}</span>}
    </button>
  );

  const dayCell = (day: string, inMonth: boolean, compact: boolean) => {
    const list = byDay.get(day) ?? [];
    const shown = compact ? list.slice(0, MAX_PER_CELL) : list;
    return (
      <div key={day} role="gridcell" aria-label={formatDate(day)} onClick={() => canActivities && openNew(day)}
        className={clsx('min-h-[96px] cursor-pointer border-b border-r border-slate-100 p-1 hover:bg-slate-50', !inMonth && 'bg-slate-50/60 text-slate-400', !compact && 'min-h-[360px]')}>
        <div className={clsx('mb-1 flex h-6 w-6 items-center justify-center rounded-full text-xs', day === today ? 'bg-brand-700 font-semibold text-white' : '')}>{Number(day.slice(8))}</div>
        <div className="space-y-0.5">
          {shown.map((it) => chip(it, compact))}
          {compact && list.length > shown.length && (
            <button type="button" className="text-xs text-brand-700 hover:underline" onClick={(e) => { e.stopPropagation(); setAnchor(day); setView('week'); }}>
              {t('workspace.activities.more', { count: list.length - shown.length })}
            </button>
          )}
        </div>
      </div>
    );
  };

  return (
    <div>
      <PageHeader title={t('workspace.activities.title')} subtitle={t('workspace.activities.subtitle')}
        actions={canActivities && <Button icon={<Plus className="h-4 w-4" />} onClick={() => openNew(anchor >= range.from && anchor < range.to ? anchor : range.from)}>{t('workspace.activities.create')}</Button>} />
      <Tabs active={view} onChange={(k) => setView(k as CalendarView)} tabs={[
        { key: 'month', label: t('workspace.activities.viewMonth') }, { key: 'week', label: t('workspace.activities.viewWeek') }, { key: 'list', label: t('workspace.activities.viewList') },
      ]} />
      <Card bodyClassName="p-0">
        <div className="flex flex-wrap items-end gap-3 border-b border-slate-100 p-3">
          <div className="flex items-center gap-1">
            <Button size="sm" variant="ghost" icon={<ChevronLeft className="h-4 w-4" />} aria-label={t('workspace.activities.prev')} onClick={() => setAnchor(shiftAnchor(view, anchor, -1))} />
            <Button size="sm" variant="secondary" onClick={() => setAnchor(today)}>{t('workspace.activities.today')}</Button>
            <Button size="sm" variant="ghost" icon={<ChevronRight className="h-4 w-4" />} aria-label={t('workspace.activities.next')} onClick={() => setAnchor(shiftAnchor(view, anchor, 1))} />
            <span className="ml-2 text-sm font-semibold capitalize text-slate-800" data-testid="period-label">{periodLabel}</span>
            {(activities.isFetching || tasks.isFetching) && <Spinner className="ml-2 h-4 w-4" />}
          </div>
          <div className="ml-auto flex flex-wrap items-end gap-3">
            <FilterItem label={t('workspace.activities.type')}>
              <EnumSelect group="activityType" codes={ActivityTypes} placeholder={t('common.all')} value={activityType} onChange={(e) => setActivityType(e.target.value)} />
            </FilterItem>
            <FilterItem label={t('workspace.activities.status')}>
              <Select value={status} onChange={(e) => setStatus(e.target.value)}>
                <option value="">{t('common.all')}</option>
                {ActivityStatuses.map((s) => <option key={s} value={s}>{t(`workspace.activities.statuses.${s}` as never)}</option>)}
              </Select>
            </FilterItem>
            <Toggle checked={mine} onChange={setMine} label={t('workspace.activities.mineOnly')} />
            {canTasks && <Toggle checked={showTasks} onChange={setShowTasks} label={t('workspace.activities.showTasks')} />}
          </div>
        </div>
        {truncated && <p className="border-b border-amber-100 bg-amber-50 px-3 py-2 text-xs text-amber-900">{t('workspace.activities.truncated', { count: items.length })}</p>}
        {error ? <ErrorState error={error} onRetry={() => { void activities.refetch(); void tasks.refetch(); }} /> : view === 'list' ? (
          <DataTable<CalendarItem> rows={items} loading={loading} rowKey={(r) => r.key} onRowClick={openItem}
            empty={<div className="py-6 text-center text-sm text-slate-500">{t('workspace.activities.empty')}</div>}
            columns={[
              { key: 'at', header: t('workspace.activities.at'), render: (r) => <span className={clsx('whitespace-nowrap', r.overdue && 'text-red-600')}>{formatDateTime(r.at)}</span> },
              { key: 'type', header: t('workspace.activities.type'), render: (r) => r.kind === 'task' ? <Badge tone="warning">{t('workspace.activities.task')}</Badge> : enumLabel('activityType', r.type) },
              { key: 'title', header: t('workspace.activities.subject'), render: (r) => <div><div className="font-medium">{r.title}</div>{r.activity?.location && <div className="text-xs text-slate-500">{r.activity.location}</div>}</div> },
              { key: 'related', header: t('workspace.activities.related'), render: (r) => {
                if (!r.activity) return r.task?.entityType ? enumLabel('entityType', r.task.entityType) : '—';
                const to = activityParentLink(r.activity);
                const label = `${enumLabel('entityType', r.activity.entityType)}${r.activity.entityName ? ` · ${r.activity.entityName}` : ''}`;
                return to ? <Link className="text-brand-700 hover:underline" to={to} onClick={(e) => e.stopPropagation()}>{label}</Link> : label;
              } },
              { key: 'owner', header: t('workspace.activities.owner'), render: (r) => r.activity?.userName ?? r.task?.assigneeName ?? '—' },
              { key: 'status', header: t('workspace.activities.status'), render: (r) => (
                <span className="flex items-center gap-1">
                  {r.kind === 'task' ? <StatusBadge group="taskStatus" code={r.status} /> : <Badge tone={statusTone(r)}>{t(`workspace.activities.statuses.${r.status}` as never)}</Badge>}
                  {r.overdue && <Badge tone="danger">{t('workspace.activities.overdue')}</Badge>}
                </span>
              ) },
            ]} />
        ) : loading ? <div className="flex justify-center py-10"><Spinner /></div> : (
          <div role="grid" aria-label={periodLabel}>
            <div className="grid grid-cols-7 border-b border-slate-200 bg-slate-50 text-center text-xs font-semibold uppercase text-slate-500">
              {(view === 'week' ? weekDays(anchor) : weekdayNames).map((d, i) => (
                <div key={i} className="px-1 py-2">{view === 'week' ? `${weekdayNames[i]} ${formatDate(d).slice(0, 5)}` : d}</div>
              ))}
            </div>
            {view === 'week' ? (
              <div className="grid grid-cols-7">{weekDays(anchor).map((d) => dayCell(d, true, false))}</div>
            ) : monthGrid(anchor).map((week) => (
              <div key={week[0]} className="grid grid-cols-7">{week.map((d) => dayCell(d, d.slice(0, 7) === anchor.slice(0, 7), true))}</div>
            ))}
            {!items.length && <p className="p-3 text-center text-sm text-slate-500">{t('workspace.activities.empty')}</p>}
          </div>
        )}
      </Card>
      {canActivities && (
        <ActivityDialog open={editing !== null} onClose={() => setEditing(null)} activity={editing === 'new' ? null : editing} defaultAt={newAt}
          defaultReminder={reminders.data?.value.defaultActivityReminderMinutes ?? null} />
      )}
      <Modal open={!!task} onClose={() => setTask(null)} title={task?.title ?? ''}
        footer={<>
          <Link to="/tasks" className="mr-auto self-center text-sm text-brand-700 hover:underline">{t('workspace.activities.openTask')}</Link>
          <Button variant="secondary" onClick={() => setTask(null)}>{t('common.close')}</Button>
          {can(P.TasksManage) && task && task.status !== 'DONE' && task.status !== 'CANCELLED' && (
            <Button loading={completeTask.isPending} onClick={() => completeTask.mutate(task.id)}>{t('workspace.activities.completeTask')}</Button>
          )}
        </>}>
        {task && (
          <div className="space-y-2 text-sm">
            <div className="flex items-center gap-2"><StatusBadge group="taskStatus" code={task.status} />{task.isOverdue && <Badge tone="danger">{t('workspace.activities.overdue')}</Badge>}</div>
            <div><span className="text-slate-500">{t('workspace.activities.at')}: </span>{formatDateTime(task.dueAt)}</div>
            {task.description && <p className="whitespace-pre-wrap text-slate-700">{task.description}</p>}
          </div>
        )}
      </Modal>
    </div>
  );
}
