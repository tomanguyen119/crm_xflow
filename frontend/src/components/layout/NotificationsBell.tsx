import { useEffect, useRef, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { useNavigate } from 'react-router-dom';
import { Bell } from 'lucide-react';
import clsx from 'clsx';
import { useTranslation } from 'react-i18next';
import { api, type Paged } from '@/lib/api';
import { formatDateTime } from '@/lib/format';
import { isWarningNotification, notificationLink, notificationTypeLabel } from '@/lib/notifications';
import { normalizePaged, useApiMutation } from '@/lib/hooks';
import { Spinner } from '@/components/ui/states';
import type { Notification } from '@/types/models';

export function NotificationsBell() {
  const { t } = useTranslation();
  const nav = useNavigate();
  const [open, setOpen] = useState(false);
  const [unreadOnly, setUnreadOnly] = useState(true);
  const box = useRef<HTMLDivElement>(null);
  const count = useQuery({
    queryKey: ['notifications', 'unread-count'],
    queryFn: () => api.get<number | { count: number }>('notifications/unread-count').then((d) => (typeof d === 'number' ? d : d?.count ?? 0)),
    refetchInterval: 60_000,
  });
  const list = useQuery({
    queryKey: ['notifications', 'list', unreadOnly],
    queryFn: () => api.get<Paged<Notification> | Notification[]>('notifications', { unreadOnly, page: 1, pageSize: 20 }).then((d) => normalizePaged(d).items),
    enabled: open,
  });
  const markRead = useApiMutation({ fn: (id: number) => api.post(`notifications/${id}/read`), success: false, invalidate: [['notifications']] });
  const markAll = useApiMutation({ fn: () => api.post('notifications/read-all'), success: false, invalidate: [['notifications']] });

  useEffect(() => {
    const onDoc = (e: MouseEvent) => box.current && !box.current.contains(e.target as Node) && setOpen(false);
    document.addEventListener('mousedown', onDoc);
    return () => document.removeEventListener('mousedown', onDoc);
  }, []);

  const unread = count.data ?? 0;
  return (
    <div className="relative" ref={box}>
      <button type="button" className="relative rounded-full p-2 text-slate-500 hover:bg-slate-100" onClick={() => setOpen((o) => !o)} aria-label={t('topbar.notifications')}>
        <Bell className="h-5 w-5" />
        {unread > 0 && <span className="absolute right-1 top-1 min-w-[16px] rounded-full bg-red-600 px-1 text-center text-[10px] font-semibold leading-4 text-white">{unread > 99 ? '99+' : unread}</span>}
      </button>
      {open && (
        <div className="absolute right-0 z-50 mt-2 w-80 rounded-lg border border-slate-200 bg-white shadow-xl sm:w-96">
          <div className="flex items-center justify-between border-b border-slate-100 px-3 py-2">
            <span className="text-sm font-semibold text-slate-800">{t('topbar.notifications')}</span>
            <div className="flex items-center gap-3 text-xs">
              <label className="flex items-center gap-1 text-slate-500"><input type="checkbox" checked={unreadOnly} onChange={(e) => setUnreadOnly(e.target.checked)} />{t('topbar.unreadOnly')}</label>
              <button type="button" className="text-brand-700 hover:underline disabled:opacity-50" disabled={unread === 0 || markAll.isPending} onClick={() => markAll.mutate()}>{t('topbar.markAllRead')}</button>
            </div>
          </div>
          <div className="max-h-96 overflow-y-auto">
            {list.isLoading ? <div className="flex justify-center py-6"><Spinner /></div> : (list.data ?? []).length === 0 ? (
              <div className="px-3 py-6 text-center text-sm text-slate-500">{t('topbar.noNotifications')}</div>
            ) : (
              list.data!.map((n) => (
                <button
                  key={n.id}
                  type="button"
                  className={clsx('block w-full border-b border-slate-50 px-3 py-2 text-left hover:bg-slate-50', !n.isRead && 'bg-brand-50/50')}
                  onClick={() => {
                    if (!n.isRead) markRead.mutate(n.id);
                    const to = notificationLink(n);
                    if (to) { nav(to); setOpen(false); }
                  }}
                >
                  <div className="flex items-start gap-2">
                    {!n.isRead && <span className="mt-1.5 h-2 w-2 shrink-0 rounded-full bg-brand-600" />}
                    <div className="min-w-0">
                      {notificationTypeLabel(n.type) && (
                        <div className={clsx('text-[11px] font-semibold uppercase', isWarningNotification(n.type) ? 'text-amber-700' : 'text-slate-500')}>{notificationTypeLabel(n.type)}</div>
                      )}
                      <div className="text-sm font-medium text-slate-800">{n.title}</div>
                      {n.body && <div className="line-clamp-2 text-xs text-slate-500">{n.body}</div>}
                      <div className="mt-0.5 text-[11px] text-slate-400">{formatDateTime(n.createdAt)}</div>
                    </div>
                  </div>
                </button>
              ))
            )}
          </div>
          <button type="button" className="block w-full border-t border-slate-100 px-3 py-2 text-center text-xs font-medium text-brand-700 hover:bg-slate-50"
            onClick={() => { nav('/notifications'); setOpen(false); }}>{t('workspace.notifications.viewAll')}</button>
        </div>
      )}
    </div>
  );
}
