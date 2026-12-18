import { useEffect, useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { useNavigate } from 'react-router-dom';
import { CheckCheck, Mail, MailOpen } from 'lucide-react';
import clsx from 'clsx';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { formatDateTime, humanize } from '@/lib/format';
import { useApiMutation, useListParams, usePaged } from '@/lib/hooks';
import { isWarningNotification, notificationLink, notificationTypeLabel } from '@/lib/notifications';
import type { NotificationPreference, NotificationTypeCount } from '@/lib/workspace';
import { Badge } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { Card, PageHeader } from '@/components/ui/Card';
import { DataTable, Pagination } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { Input, Select, Toggle } from '@/components/ui/form';
import { Tabs } from '@/components/ui/Tabs';
import { LoadingState, ErrorState } from '@/components/ui/states';
import type { Notification } from '@/types/models';

/** Display label of a notification type: the translated label when one exists, else the humanised code. */
export const typeLabel = (type: string) => notificationTypeLabel(type) ?? humanize(type.toLowerCase());

/** Full notification history (filters, read / unread) and per-type delivery preferences. */
export default function NotificationsPage() {
  const { t } = useTranslation();
  const [tab, setTab] = useState('history');
  return (
    <div>
      <PageHeader title={t('workspace.notifications.title')} subtitle={t('workspace.notifications.subtitle')} />
      <Tabs active={tab} onChange={setTab} tabs={[
        { key: 'history', label: t('workspace.notifications.tabHistory') }, { key: 'preferences', label: t('workspace.notifications.tabPreferences') },
      ]} />
      {tab === 'history' ? <History /> : <Preferences />}
    </div>
  );
}

function History() {
  const { t } = useTranslation();
  const nav = useNavigate();
  const lp = useListParams();
  const f = lp.params.filters;
  const list = usePaged<Notification>('notifications/history', lp.query);
  const types = useQuery({ queryKey: ['notifications', 'types'], queryFn: () => api.get<NotificationTypeCount[]>('notifications/types') });
  const invalidate = [['notifications'], ['notifications/history']];
  const setRead = useApiMutation({
    fn: ({ id, read }: { id: number; read: boolean }) => api.post(`notifications/${id}/${read ? 'read' : 'unread'}`), success: false, invalidate,
  });
  const readAll = useApiMutation({
    fn: () => api.post<{ updated: number }>(`notifications/history/read-all`, undefined, { query: { type: f.type || undefined, from: f.from || undefined, to: f.to || undefined, search: lp.params.search || undefined } }),
    invalidate,
    success: (r) => t('workspace.notifications.markedRead', { count: r.updated }),
  });
  const filtered = !!(f.type || f.from || f.to || lp.params.search);
  const unreadTotal = (types.data ?? []).reduce((s, x) => s + x.unread, 0);

  const open = (n: Notification) => {
    if (!n.isRead) setRead.mutate({ id: n.id, read: true });
    const to = notificationLink(n);
    if (to) nav(to);
  };

  return (
    <Card bodyClassName="p-0">
      <FilterBar search={lp.params.search} onSearch={lp.setSearch} onReset={lp.reset}>
        <FilterItem label={t('workspace.notifications.type')} className="w-56">
          <Select value={f.type ?? ''} onChange={(e) => lp.setFilter('type', e.target.value)}>
            <option value="">{t('common.all')}</option>
            {(types.data ?? []).map((x) => <option key={x.type} value={x.type}>{typeLabel(x.type)} ({x.unread}/{x.total})</option>)}
          </Select>
        </FilterItem>
        <FilterItem label={t('workspace.notifications.readState')} className="w-36">
          <Select value={f.read ?? ''} onChange={(e) => lp.setFilter('read', e.target.value)}>
            <option value="">{t('common.all')}</option>
            <option value="false">{t('workspace.notifications.unread')}</option>
            <option value="true">{t('workspace.notifications.read')}</option>
          </Select>
        </FilterItem>
        <FilterItem label={t('common.from')} className="w-40"><Input type="date" value={f.from ?? ''} onChange={(e) => lp.setFilter('from', e.target.value)} /></FilterItem>
        <FilterItem label={t('common.to')} className="w-40"><Input type="date" value={f.to ?? ''} min={f.from || undefined} onChange={(e) => lp.setFilter('to', e.target.value)} /></FilterItem>
        <Button size="sm" variant="secondary" icon={<CheckCheck className="h-4 w-4" />} disabled={unreadTotal === 0} loading={readAll.isPending} onClick={() => readAll.mutate()}>
          {filtered ? t('workspace.notifications.markAllFiltered') : t('workspace.notifications.markAllRead')}
        </Button>
      </FilterBar>
      <DataTable<Notification> rows={list.data?.items} loading={list.isLoading} fetching={list.isFetching} error={list.error} onRetry={() => void list.refetch()}
        rowClassName={(n) => (n.isRead ? undefined : 'bg-brand-50/40')}
        empty={<div className="py-6 text-center text-sm text-slate-500">{t('workspace.notifications.empty')}</div>}
        columns={[
          { key: 'createdAt', header: t('common.createdAt'), render: (n) => <span className="whitespace-nowrap">{formatDateTime(n.createdAt)}</span> },
          { key: 'type', header: t('workspace.notifications.type'), render: (n) => <Badge tone={isWarningNotification(n.type) ? 'warning' : 'neutral'}>{typeLabel(n.type)}</Badge> },
          { key: 'title', header: t('workspace.notifications.content'), render: (n) => (
            <button type="button" className="text-left" onClick={() => open(n)}>
              <div className={clsx('text-sm', n.isRead ? 'text-slate-700' : 'font-semibold text-slate-900')}>{n.title}</div>
              {n.body && <div className="line-clamp-2 text-xs text-slate-500">{n.body}</div>}
            </button>
          ) },
          { key: 'actions', header: '', align: 'right', render: (n) => (
            <Button size="sm" variant="ghost" icon={n.isRead ? <Mail className="h-4 w-4" /> : <MailOpen className="h-4 w-4" />}
              title={n.isRead ? t('workspace.notifications.markUnread') : t('workspace.notifications.markRead')}
              aria-label={n.isRead ? t('workspace.notifications.markUnread') : t('workspace.notifications.markRead')}
              onClick={() => setRead.mutate({ id: n.id, read: !n.isRead })} />
          ) },
        ]} />
      {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
    </Card>
  );
}

function Preferences() {
  const { t } = useTranslation();
  const q = useQuery({ queryKey: ['notifications', 'preferences'], queryFn: () => api.get<NotificationPreference[]>('notifications/preferences') });
  const [rows, setRows] = useState<NotificationPreference[]>([]);
  useEffect(() => { if (q.data) setRows(q.data); }, [q.data]);
  const dirty = useMemo(() => JSON.stringify(rows) !== JSON.stringify(q.data ?? []), [rows, q.data]);
  const save = useApiMutation({
    fn: () => api.put<NotificationPreference[]>('notifications/preferences', rows.map(({ type, inApp, email }) => ({ type, inApp, email }))),
    invalidate: [['notifications', 'preferences']],
    success: t('workspace.notifications.prefsSaved'),
  });
  const set = (type: string, patch: Partial<NotificationPreference>) => setRows((r) => r.map((x) => (x.type === type ? { ...x, ...patch } : x)));
  if (q.isLoading) return <LoadingState />;
  if (q.error) return <ErrorState error={q.error} onRetry={() => void q.refetch()} />;
  const groups = [...new Set(rows.map((r) => r.group))];
  return (
    <Card title={t('workspace.notifications.tabPreferences')}
      actions={<div className="flex gap-2">
        <Button size="sm" variant="ghost" onClick={() => setRows(rows.map((r) => ({ ...r, inApp: true, email: false })))}>{t('workspace.notifications.resetDefaults')}</Button>
        <Button size="sm" disabled={!dirty} loading={save.isPending} onClick={() => save.mutate()}>{t('common.save')}</Button>
      </div>}>
      <p className="mb-3 text-sm text-slate-500">{t('workspace.notifications.prefsHint')}</p>
      <div className="divide-y divide-slate-100">
        {groups.map((g) => (
          <div key={g} className="py-2">
            <div className="pb-1 text-xs font-semibold uppercase text-slate-400">{t(`workspace.notifications.groups.${g}` as never, { defaultValue: g })}</div>
            {rows.filter((r) => r.group === g).map((r) => (
              <div key={r.type} className="flex flex-wrap items-center gap-4 py-1.5" data-testid={`pref-${r.type}`}>
                <div className="min-w-[240px] flex-1 text-sm text-slate-800">{typeLabel(r.type)}<span className="ml-2 font-mono text-[11px] text-slate-400">{r.type}</span></div>
                <Toggle checked={r.inApp} onChange={(v) => set(r.type, { inApp: v })} label={t('workspace.notifications.inApp')} />
                <Toggle checked={r.email} onChange={(v) => set(r.type, { email: v })} label={t('workspace.notifications.email')} />
              </div>
            ))}
          </div>
        ))}
      </div>
    </Card>
  );
}
