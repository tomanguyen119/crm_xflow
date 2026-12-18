import { useQuery } from '@tanstack/react-query';
import { AlertTriangle, CalendarCheck, Flag, Layers } from 'lucide-react';
import clsx from 'clsx';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { formatDate, formatDateTime } from '@/lib/format';
import { useEnumLabel } from '@/lib/i18n-helpers';
import type { PortalProjectOverview, PortalProjectProgress } from '@/types/deliveryDashboards';
import { Card } from '@/components/ui/Card';
import { EmptyState } from '@/components/ui/states';

/** Per-project progress and acceptance milestones of the portal home page (GET portal/dashboard/projects). */
export function usePortalProjectOverview() {
  return useQuery({ queryKey: ['portal', 'dashboard', 'projects'], queryFn: () => api.get<PortalProjectOverview>('portal/dashboard/projects') });
}

/** Current phase + customer-visible task counts of one project; each count opens the project's progress tab. */
export function PortalProjectProgressLine({ progress }: { progress?: PortalProjectProgress }) {
  const { t } = useTranslation();
  if (!progress) return null;
  const to = `/portal/projects/${progress.projectId}?tab=progress`;
  const items: { key: string; label: string; value: number; tone?: 'warning' | 'danger' }[] = [
    { key: 'inProgress', label: t('deliveryDash.portal.inProgress'), value: progress.tasksInProgress },
    { key: 'done', label: t('deliveryDash.portal.done'), value: progress.tasksDone },
    { key: 'waiting', label: t('deliveryDash.portal.waitingCustomer'), value: progress.tasksWaitingCustomer, tone: progress.tasksWaitingCustomer ? 'warning' : undefined },
    { key: 'overdue', label: t('deliveryDash.portal.overdue'), value: progress.tasksOverdue, tone: progress.tasksOverdue ? 'danger' : undefined },
  ];
  return (
    <div className="mt-1.5 flex flex-wrap items-center gap-x-3 gap-y-1 text-xs" data-testid={`portal-progress-${progress.projectId}`}>
      <span className="inline-flex items-center gap-1 text-slate-600">
        <Layers className="h-3.5 w-3.5" aria-hidden />{t('deliveryDash.portal.currentPhase')}: <b className="font-medium text-slate-800">{progress.currentPhaseName ?? t('deliveryDash.portal.noOpenPhase')}</b>
      </span>
      {items.map((i) => (
        <Link key={i.key} to={to} className={clsx('rounded px-1.5 py-0.5 hover:underline', i.tone === 'danger' ? 'bg-red-50 text-red-700' : i.tone === 'warning' ? 'bg-amber-50 text-amber-800' : 'bg-slate-100 text-slate-700')}>
          {i.tone === 'danger' && <AlertTriangle className="mr-0.5 inline h-3 w-3" aria-hidden />}{i.label}: <b className="tabular-nums">{i.value}</b>
        </Link>
      ))}
    </div>
  );
}

/** Upcoming acceptance milestones: pending UAT / acceptance / handover approvals first, then milestone tasks by due date. */
export function PortalMilestonesCard({ overview }: { overview?: PortalProjectOverview }) {
  const { t } = useTranslation();
  const label = useEnumLabel();
  const rows = overview?.upcomingMilestones ?? [];
  return (
    <Card title={t('deliveryDash.portal.milestones')} bodyClassName="p-0">
      {rows.length === 0 ? <EmptyState message={t('deliveryDash.portal.noMilestones')} /> : (
        <ul className="divide-y divide-slate-100" data-testid="portal-milestones">
          {rows.map((m) => {
            const approval = m.kind === 'APPROVAL';
            const Icon = approval ? CalendarCheck : Flag;
            return (
              <li key={`${m.kind}-${m.id}`} className="flex items-start gap-2 px-4 py-3">
                <Icon className={clsx('mt-0.5 h-4 w-4 shrink-0', approval ? 'text-amber-600' : 'text-brand-600')} aria-hidden />
                <div className="min-w-0">
                  <Link to={`/portal/projects/${m.projectId}?tab=${approval ? 'approvals' : 'progress'}`} className="font-medium text-slate-900 hover:text-brand-700">{m.title}</Link>
                  <div className="text-xs text-slate-500">
                    {m.projectName} · {approval
                      ? `${label('approvalType', m.approvalType ?? 'OTHER')} – ${t('deliveryDash.portal.awaitingYourApproval')} (${formatDateTime(m.date)})`
                      : <span className={clsx(m.isOverdue && 'font-semibold text-red-600')}>{t('deliveryDash.portal.milestoneDue')}: {formatDate(m.date)}</span>}
                  </div>
                </div>
              </li>
            );
          })}
        </ul>
      )}
    </Card>
  );
}
