import type { ReactNode } from 'react';
import { useQuery } from '@tanstack/react-query';
import { AlertTriangle } from 'lucide-react';
import clsx from 'clsx';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { drillLink } from '@/lib/drilldown';
import { formatDate, formatNumber } from '@/lib/format';
import { useEnumLabel, type EnumGroup } from '@/lib/i18n-helpers';
import type { CountByKey, DeliveryDashboard } from '@/types/deliveryDashboards';
import { Card, PageHeader } from '@/components/ui/Card';
import { DataTable } from '@/components/ui/DataTable';
import { StatusBadge } from '@/components/ui/Badge';
import { EmptyState, ErrorState, LoadingState } from '@/components/ui/states';
import { ProgressBar } from '@/pages/projects/ProjectsPage';
import { OnTimeResolutionTile, ProjectCostTiles } from './DeliveryKpiExtras';

/** Single-series bar colour (first categorical slot of the dashboard palette). */
const BAR = '#4338ca';

function useDelivery(section: 'projects' | 'support') {
  return useQuery({ queryKey: ['dashboard', 'delivery', section], queryFn: () => api.get<DeliveryDashboard>('dashboard/delivery', { section }) });
}

const fmt = (v: number | null | undefined, suffix = '') => (v === null || v === undefined ? '—' : `${formatNumber(v)}${suffix}`);

/** KPI tile; with `to` the whole tile opens the filtered list behind the figure. */
export function KpiTile({ label, value, hint, to, alert, testId }: { label: string; value: ReactNode; hint?: ReactNode; to?: string; alert?: boolean; testId?: string }) {
  const body = (
    <div className={clsx('h-full rounded-xl border bg-white p-4 shadow-sm', to ? 'border-slate-200 transition hover:border-brand-300 hover:shadow' : 'border-slate-200')}>
      <div className="text-xs leading-snug text-slate-500">{label}</div>
      <div className={clsx('mt-1 flex items-center gap-1 text-2xl font-semibold tabular-nums', alert ? 'text-red-600' : 'text-slate-900')}>
        {alert && <AlertTriangle className="h-5 w-5 shrink-0" aria-hidden />}{value}
      </div>
      {hint && <div className="mt-0.5 text-xs text-slate-500">{hint}</div>}
    </div>
  );
  return to ? <Link to={to} className="block h-full" data-testid={testId}>{body}</Link> : <div data-testid={testId}>{body}</div>;
}

/**
 * Horizontal single-series bars, one row per category: label, bar proportional to the count, value at the end.
 * Each row links to the list filtered on that category (drill-down); unknown keys read "not set".
 */
export function CountBars({ title, rows, enumGroup, linkFor }: { title: string; rows: CountByKey[]; enumGroup: EnumGroup; linkFor?: (key: string | null) => string | undefined }) {
  const { t } = useTranslation();
  const label = useEnumLabel();
  const max = Math.max(1, ...rows.map((r) => r.count));
  return (
    <Card title={title}>
      {rows.length === 0 ? <EmptyState message={t('dashboard.noData')} /> : (
        <ul className="space-y-1.5" aria-label={title}>
          {rows.map((r) => {
            const name = r.key ? label(enumGroup, r.key) : t('deliveryDash.notSet');
            const to = linkFor?.(r.key);
            const content = (
              <>
                <span className="w-40 shrink-0 truncate text-sm text-slate-700" title={name}>{name}</span>
                <span className="relative h-4 flex-1" aria-hidden>
                  <span className="absolute inset-y-0 left-0 rounded-r" style={{ width: `${(r.count / max) * 100}%`, minWidth: 2, background: BAR }} />
                </span>
                <span className="w-12 shrink-0 text-right text-sm font-medium tabular-nums text-slate-900">{formatNumber(r.count)}</span>
              </>
            );
            return (
              <li key={r.key ?? '∅'} title={`${name}: ${formatNumber(r.count)}`}>
                {to ? <Link to={to} className="flex items-center gap-3 rounded px-1 py-0.5 hover:bg-slate-50">{content}</Link> : <div className="flex items-center gap-3 px-1 py-0.5">{content}</div>}
              </li>
            );
          })}
        </ul>
      )}
    </Card>
  );
}

function Frame({ title, q, children }: { title: string; q: ReturnType<typeof useDelivery>; children: (d: DeliveryDashboard) => ReactNode }) {
  return (
    <div>
      <PageHeader title={title} />
      {q.isLoading ? <LoadingState /> : q.error || !q.data ? <ErrorState error={q.error} onRetry={() => void q.refetch()} /> : children(q.data)}
    </div>
  );
}

/** Project delivery dashboard (projects.view). Figures follow the caller's project visibility; each one opens the matching project list. */
export function ProjectDashboardPage() {
  const { t } = useTranslation();
  const q = useDelivery('projects');
  return (
    <Frame title={t('deliveryDash.projectTitle')} q={q}>
      {(d) => {
        const k = d.projects;
        if (!k) return <EmptyState />;
        return (
          <div className="space-y-4" data-testid="project-dashboard">
            <div className="grid grid-cols-2 gap-3 lg:grid-cols-3 xl:grid-cols-6">
              <KpiTile testId="kpi-inProgress" label={t('deliveryDash.inProgress')} value={fmt(k.inProgress)} to={drillLink('/projects', { bucket: 'ACTIVE' })} />
              <KpiTile testId="kpi-late" label={t('deliveryDash.late')} value={fmt(k.late)} alert={k.late > 0} to={drillLink('/projects', { bucket: 'LATE' })} />
              <KpiTile testId="kpi-avgProgress" label={t('deliveryDash.averageProgress')} value={fmt(k.averageProgress, '%')} hint={t('deliveryDash.ofInProgress')} to={drillLink('/projects', { bucket: 'ACTIVE' })} />
              <KpiTile testId="kpi-onTime" label={t('deliveryDash.completedOnTime')} value={`${formatNumber(k.completedOnTime)}/${formatNumber(k.completed)}`}
                hint={t('deliveryDash.rate', { value: fmt(k.onTimeRate, '%') })} to={drillLink('/projects', { bucket: 'COMPLETED_ON_TIME' })} />
              <KpiTile testId="kpi-acceptance" label={t('deliveryDash.acceptanceRate')} value={fmt(k.acceptanceRate, '%')}
                hint={t('deliveryDash.acceptanceHint', { approved: k.acceptanceApproved, decided: k.acceptanceDecided })} />
              <KpiTile testId="kpi-pendingAcceptance" label={t('deliveryDash.pendingAcceptance')} value={fmt(k.pendingAcceptance)}
                hint={t('deliveryDash.pendingApprovalsAll', { count: d.pendingCustomerApprovals })} />
            </div>
            {k.costs && <ProjectCostTiles costs={k.costs} />}
            <div className="grid grid-cols-1 gap-4 xl:grid-cols-2">
              <CountBars title={t('deliveryDash.byStatus')} rows={k.byStatus} enumGroup="projectStatus" linkFor={(s) => (s ? drillLink('/projects', { status: s }) : undefined)} />
              <CountBars title={t('deliveryDash.byProductLine')} rows={k.byProductLine} enumGroup="productLine" linkFor={(s) => (s ? drillLink('/projects', { productLine: s }) : undefined)} />
            </div>
            <div className="grid grid-cols-1 gap-4 xl:grid-cols-2">
              <Card title={t('deliveryDash.workload')} bodyClassName="p-0">
                <DataTable rows={k.workload} rowKey={(r) => r.userId ?? 0} empty={t('dashboard.noData')} columns={[
                  { key: 'name', header: t('deliveryDash.staff'), render: (r) => r.fullName ?? <span className="text-slate-400">{t('common.unassigned')}</span> },
                  { key: 'open', header: t('deliveryDash.openTasks'), align: 'right', render: (r) => formatNumber(r.openTasks) },
                  { key: 'overdue', header: t('deliveryDash.overdueTasks'), align: 'right', render: (r) => <span className={clsx(r.overdueTasks > 0 && 'font-semibold text-red-600')}>{formatNumber(r.overdueTasks)}</span> },
                  { key: 'projects', header: t('deliveryDash.projects'), align: 'right', render: (r) => formatNumber(r.projects) },
                ]} />
              </Card>
              <Card title={t('deliveryDash.delayed')} bodyClassName="p-0">
                <DataTable rows={d.delayedProjects} empty={t('dashboard.noData')} columns={[
                  { key: 'name', header: t('projects.name'), render: (p) => <Link to={`/projects/${p.id}`} className="font-medium text-slate-900 hover:text-brand-700"><span className="font-mono text-xs text-slate-500">{p.code}</span> {p.name}<div className="text-xs font-normal text-slate-500">{p.customerName}</div></Link> },
                  { key: 'health', header: t('projects.health'), render: (p) => <StatusBadge group="health" code={p.healthStatus} /> },
                  { key: 'progress', header: t('projects.progress'), render: (p) => <ProgressBar value={p.progressPercent} /> },
                  { key: 'end', header: t('projects.plannedEndDate'), render: (p) => formatDate(p.plannedEndDate) },
                  { key: 'overdue', header: t('deliveryDash.overdueTasks'), align: 'right', render: (p) => formatNumber(p.overdueTasks) },
                ]} />
              </Card>
            </div>
          </div>
        );
      }}
    </Frame>
  );
}

/** Support dashboard (tickets.view). A caller limited to own assignments gets the same assignee filter on every drill-down link. */
export function SupportDashboardPage() {
  const { t } = useTranslation();
  const q = useDelivery('support');
  return (
    <Frame title={t('deliveryDash.supportTitle')} q={q}>
      {(d) => {
        const k = d.support;
        if (!k) return <EmptyState />;
        const tickets = (p: Record<string, string | number | null | undefined>) => drillLink('/tickets', { ...p, assigneeUserId: k.scopeAssigneeUserId });
        return (
          <div className="space-y-4" data-testid="support-dashboard">
            {k.scopeAssigneeUserId !== null && <p className="text-xs text-slate-500">{t('deliveryDash.ownScope')}</p>}
            <div className="grid grid-cols-2 gap-3 lg:grid-cols-4">
              <KpiTile testId="kpi-new" label={t('deliveryDash.newTickets')} value={fmt(k.new)} to={tickets({ status: 'NEW' })} />
              <KpiTile testId="kpi-processing" label={t('deliveryDash.processingTickets')} value={fmt(k.processing)} to={tickets({ statusGroup: 'PROCESSING' })} />
              <KpiTile testId="kpi-slaOverdue" label={t('deliveryDash.slaOverdue')} value={fmt(k.slaOverdue)} alert={k.slaOverdue > 0} to={tickets({ statusGroup: 'SLA_OVERDUE' })} />
              <KpiTile testId="kpi-open" label={t('deliveryDash.openTickets')} value={fmt(k.open)} to={tickets({ openOnly: 'true' })} />
              <KpiTile testId="kpi-firstResponse" label={t('deliveryDash.avgFirstResponse')} value={fmt(k.averageFirstResponseHoursLast30Days, ' h')} hint={t('deliveryDash.last30Days')} />
              <KpiTile testId="kpi-resolution" label={t('deliveryDash.avgResolution')} value={fmt(k.averageResolutionHoursLast30Days, ' h')} hint={t('deliveryDash.resolvedLast30', { count: d.ticketsResolvedLast30Days })} />
              <KpiTile testId="kpi-compliance" label={t('deliveryDash.slaCompliance')} value={fmt(d.slaComplianceLast30Days, '%')} hint={t('deliveryDash.last30Days')} />
              <OnTimeResolutionTile kpis={k} />
              <KpiTile testId="kpi-csat" label={t('deliveryDash.csat')} value={k.averageCsatLast90Days === null ? '—' : `${formatNumber(k.averageCsatLast90Days)}/5`} hint={t('deliveryDash.csatHint', { count: k.csatResponsesLast90Days })} />
            </div>
            <div className="grid grid-cols-1 gap-4 xl:grid-cols-3">
              <CountBars title={t('deliveryDash.ticketsByProductLine')} rows={k.openByProductLine} enumGroup="productLine" linkFor={(s) => (s ? tickets({ productLine: s, openOnly: 'true' }) : undefined)} />
              <CountBars title={t('deliveryDash.ticketsByType')} rows={k.openByType} enumGroup="ticketType" linkFor={(s) => (s ? tickets({ ticketType: s, openOnly: 'true' }) : undefined)} />
              <CountBars title={t('deliveryDash.ticketsByPriority')} rows={k.openByPriority} enumGroup="ticketPriority" linkFor={(s) => (s ? tickets({ priority: s, openOnly: 'true' }) : undefined)} />
            </div>
          </div>
        );
      }}
    </Frame>
  );
}
