import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { LogOut, Monitor } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { formatDateTime } from '@/lib/format';
import { useApiMutation } from '@/lib/hooks';
import { deviceLabel, type Session } from '@/lib/workspace';
import { Badge } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { Card } from '@/components/ui/Card';
import { DataTable } from '@/components/ui/DataTable';
import { ConfirmDialog, Modal } from '@/components/ui/Modal';

type Confirm = { kind: 'one'; session: Session } | { kind: 'others' } | { kind: 'all' };

/**
 * Sign-in sessions (one per device / refresh-token family). Without `userId` it lists the signed-in user's own sessions
 * (auth/sessions); with `userId` an administrator (users.manage) manages that user's sessions (users/{id}/sessions).
 */
function SessionsTable({ userId, userName }: { userId?: number; userName?: string }) {
  const { t } = useTranslation();
  const { logout } = useAuth();
  const base = userId ? `users/${userId}/sessions` : 'auth/sessions';
  const key = ['sessions', userId ?? 'me'];
  const q = useQuery({ queryKey: key, queryFn: () => api.get<Session[]>(base) });
  const [confirm, setConfirm] = useState<Confirm | null>(null);
  const revoke = useApiMutation({
    fn: async (c: Confirm) => {
      if (c.kind === 'one') { await api.del(`${base}/${c.session.id}`); return 1; }
      const r = await api.post<{ revoked: number }>(c.kind === 'others' ? `${base}/revoke-others` : `${base}/revoke-all`);
      return r.revoked;
    },
    invalidate: [key],
    success: (n) => t('workspace.sessions.revokedCount', { count: n }),
    onSuccess: (_, c) => {
      setConfirm(null);
      // revoking the session this browser uses signs it out right away
      if (!userId && c.kind === 'one' && c.session.isCurrent) void logout();
    },
  });
  const rows = q.data ?? [];
  const others = rows.filter((s) => !s.isCurrent).length;
  const message = !confirm ? undefined
    : confirm.kind === 'one' ? (confirm.session.isCurrent ? t('workspace.sessions.revokeCurrentConfirm') : t('workspace.sessions.revokeConfirm', { device: deviceLabel(confirm.session.userAgent) || t('workspace.sessions.unknownDevice') }))
    : confirm.kind === 'others' ? t('workspace.sessions.revokeOthersConfirm', { count: others })
    : t('workspace.sessions.revokeAllConfirm', { name: userName ?? '' });

  return (
    <div>
      <div className="mb-2 flex justify-end">
        {userId ? (
          <Button size="sm" variant="danger" disabled={!rows.length} onClick={() => setConfirm({ kind: 'all' })}>{t('workspace.sessions.revokeAll')}</Button>
        ) : (
          <Button size="sm" variant="secondary" disabled={!others} onClick={() => setConfirm({ kind: 'others' })}>{t('workspace.sessions.revokeOthers')}</Button>
        )}
      </div>
      <DataTable<Session> rows={rows} loading={q.isLoading} error={q.error} onRetry={() => void q.refetch()} rowKey={(s) => s.id}
        empty={<div className="py-4 text-center text-sm text-slate-500">{t('workspace.sessions.empty')}</div>}
        columns={[
          { key: 'device', header: t('workspace.sessions.device'), render: (s) => (
            <div className="flex items-start gap-2">
              <Monitor className="mt-0.5 h-4 w-4 shrink-0 text-slate-400" />
              <div>
                <div className="font-medium" title={s.userAgent ?? undefined}>{deviceLabel(s.userAgent) || t('workspace.sessions.unknownDevice')}</div>
                {s.isCurrent && <Badge tone="success">{t('workspace.sessions.current')}</Badge>}
              </div>
            </div>
          ) },
          { key: 'ip', header: t('workspace.sessions.ip'), render: (s) => (
            <div><div>{s.ipAddress ?? '—'}</div>{s.firstIpAddress && s.firstIpAddress !== s.ipAddress && <div className="text-xs text-slate-500">{t('workspace.sessions.firstIp')}: {s.firstIpAddress}</div>}</div>
          ) },
          { key: 'createdAt', header: t('workspace.sessions.createdAt'), render: (s) => formatDateTime(s.createdAt) },
          { key: 'lastUsedAt', header: t('workspace.sessions.lastUsed'), render: (s) => formatDateTime(s.lastUsedAt) },
          { key: 'expiresAt', header: t('workspace.sessions.expires'), render: (s) => formatDateTime(s.expiresAt) },
          { key: 'actions', header: '', align: 'right', render: (s) => (
            <Button size="sm" variant="ghost" icon={<LogOut className="h-4 w-4 text-red-500" />} aria-label={t('workspace.sessions.revoke')} title={t('workspace.sessions.revoke')}
              onClick={() => setConfirm({ kind: 'one', session: s })} />
          ) },
        ]} />
      <ConfirmDialog open={!!confirm} onClose={() => setConfirm(null)} danger loading={revoke.isPending} message={message}
        confirmLabel={t('workspace.sessions.revoke')} onConfirm={() => confirm && revoke.mutate(confirm)} />
    </div>
  );
}

/** The signed-in user's own sessions (profile page). */
export function MySessionsCard() {
  const { t } = useTranslation();
  return (
    <Card title={t('workspace.sessions.title')} className="mt-4">
      <p className="mb-2 text-sm text-slate-500">{t('workspace.sessions.subtitle')}</p>
      <SessionsTable />
    </Card>
  );
}

/** Administrator view of another user's sessions (users.manage). */
export function UserSessionsDialog({ user, onClose }: { user: { id: number; fullName: string } | null; onClose: () => void }) {
  const { t } = useTranslation();
  return (
    <Modal open={!!user} onClose={onClose} size="xl" title={t('workspace.sessions.userTitle', { name: user?.fullName ?? '' })}
      footer={<Button variant="secondary" onClick={onClose}>{t('common.close')}</Button>}>
      {user && <SessionsTable userId={user.id} userName={user.fullName} />}
    </Modal>
  );
}
