import { useState, type ReactNode } from 'react';
import { useQuery } from '@tanstack/react-query';
import { AlertTriangle, ArrowRight, CheckCircle2, ClipboardCheck, FileSignature, LifeBuoy, Plus, Star, Wallet } from 'lucide-react';
import clsx from 'clsx';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { TicketStatuses } from '@/lib/codes';
import { formatDate, formatDateTime, formatMoney } from '@/lib/format';
import { useApiMutation, useListParams, usePaged } from '@/lib/hooks';
import { useEnumLabel } from '@/lib/i18n-helpers';
import { P } from '@/lib/permissions';
import type { PortalDashboard, ProjectDetail, ProjectListItem, TicketDetail, TicketListItem } from '@/types/delivery';
import { Button } from '@/components/ui/Button';
import { Card, InfoGrid, PageHeader } from '@/components/ui/Card';
import { DataTable, Pagination } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { Checkbox, EnumSelect, Field, Textarea } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { StatusBadge } from '@/components/ui/Badge';
import { Tabs } from '@/components/ui/Tabs';
import { EmptyState, ErrorState, LoadingState } from '@/components/ui/states';
import { ApprovalsPanel } from '@/components/delivery/ApprovalsPanel';
import { ProjectDiscussion, TaskCommentsButton, TaskCommentsDrawer } from '@/components/delivery/ProjectDiscussion';
import { TicketDiscussion, TicketEvidence } from '@/components/delivery/TicketDiscussion';
import { DataSubmissionsPanel } from '@/components/delivery/DataSubmissionsPanel';
import { PortalDocumentsPanel } from '@/components/delivery/PortalDocumentsPanel';
import { PortalProjectMeetings, PortalUpcomingMeetingsCard } from '@/components/delivery/PortalMeetings';
import { ProgressBar } from '@/pages/projects/ProjectsPage';
import { ProjectGanttTab } from '@/pages/projects/ProjectDetailPage';
import { orderTasks } from '@/pages/projects/ProjectTaskDialogs';
import { KbArticleView, KbList, TicketSla } from '@/pages/support/SupportPages';
import { TicketFormDialog } from '@/pages/support/TicketForm';
import { PortalAgreedDeadlineCard } from '@/pages/support/sla/SupportSlaComponents';
import { PortalMilestonesCard, PortalProjectProgressLine, usePortalProjectOverview } from '@/components/portal/PortalProjectOverview';
import { PortalPaymentProofDialog, PortalPaymentProofsCard, type ProofReceivable } from '@/components/salesDocs/PortalPaymentProof';

function Stat({ icon: Icon, label, value, tone = 'brand', to }: { icon: typeof Wallet; label: string; value: ReactNode; tone?: 'brand' | 'warning' | 'accent'; to?: string }) {
  const body = (
    <div className="flex items-center gap-3 rounded-xl border border-slate-200 bg-white p-4 shadow-sm">
      <div className={clsx('rounded-lg p-2.5', tone === 'brand' && 'bg-brand-50 text-brand-700', tone === 'warning' && 'bg-amber-50 text-amber-700', tone === 'accent' && 'bg-accent-50 text-accent-700')}><Icon className="h-5 w-5" /></div>
      <div><div className="text-2xl font-semibold tabular-nums text-slate-900">{value}</div><div className="text-xs text-slate-500">{label}</div></div>
    </div>
  );
  return to ? <Link to={to} className="block hover:opacity-90">{body}</Link> : body;
}

export function PortalDashboardPage() {
  const { t } = useTranslation();
  const q = useQuery({ queryKey: ['portal', 'dashboard'], queryFn: () => api.get<PortalDashboard>('portal/dashboard') });
  const overview = usePortalProjectOverview();
  const [proofFor, setProofFor] = useState<ProofReceivable | null>(null);
  if (q.isLoading) return <LoadingState />;
  if (q.error || !q.data) return <ErrorState error={q.error} onRetry={() => void q.refetch()} />;
  const d = q.data;
  const due = d.openReceivables.reduce((s, r) => s + (Number(r.remainingAmount) || 0), 0);
  return (
    <div className="space-y-5" data-testid="portal-dashboard">
      <PageHeader title={t('portal.welcome', { name: d.customerName })} />
      <div className="grid grid-cols-2 gap-3 lg:grid-cols-4">
        <Stat icon={ClipboardCheck} label={t('portal.pendingApprovals')} value={d.pendingApprovals.length} tone={d.pendingApprovals.length ? 'warning' : 'brand'} />
        <Stat icon={LifeBuoy} label={t('portal.openTickets')} value={d.openTickets} to="/portal/tickets" />
        <Stat icon={AlertTriangle} label={t('portal.waitingForYou')} value={d.ticketsWaitingForYou} tone={d.ticketsWaitingForYou ? 'warning' : 'brand'} to="/portal/tickets" />
        <Stat icon={Wallet} label={t('portal.openReceivables')} value={formatMoney(due)} tone="accent" />
      </div>
      <div className="grid grid-cols-1 gap-4 xl:grid-cols-3">
        <Card title={t('portal.projects')} className="xl:col-span-2" bodyClassName="p-0">
          {d.projects.length === 0 ? <EmptyState /> : (
            <ul className="divide-y divide-slate-100">
              {d.projects.map((p) => (
                <li key={p.id} className="flex flex-wrap items-center gap-3 px-4 py-3">
                  <div className="min-w-0 flex-1">
                    <Link to={`/portal/projects/${p.id}`} className="font-medium text-slate-900 hover:text-brand-700">{p.name}</Link>
                    <div className="text-xs text-slate-500">{p.code} · {p.projectManagerName ?? '—'} · {formatDate(p.startDate)} → {formatDate(p.plannedEndDate)}</div>
                    {p.customerSummary && <p className="mt-1 text-sm text-slate-600">{p.customerSummary}</p>}
                    <PortalProjectProgressLine progress={overview.data?.projects.find((x) => x.projectId === p.id)} />
                  </div>
                  <StatusBadge group="projectStatus" code={p.status} />
                  <StatusBadge group="health" code={p.healthStatus} />
                  <ProgressBar value={p.progressPercent} />
                </li>
              ))}
            </ul>
          )}
        </Card>
        <div className="space-y-4">
        <Card title={t('portal.pendingApprovals')} bodyClassName="p-0">
          {d.pendingApprovals.length === 0 ? <EmptyState message={t('portal.noPending')} /> : (
            <ul className="divide-y divide-slate-100">
              {d.pendingApprovals.map((a) => (
                <li key={a.id} className="px-4 py-3">
                  <Link to={`/portal/projects/${a.projectId}?tab=approvals`} className="flex items-center gap-2 font-medium text-slate-900 hover:text-brand-700">{a.title}<ArrowRight className="h-3.5 w-3.5" /></Link>
                  <div className="text-xs text-slate-500">{a.projectName} · {formatDateTime(a.requestedAt)}</div>
                </li>
              ))}
            </ul>
          )}
        </Card>
        <PortalMilestonesCard overview={overview.data} />
        </div>
        <PortalUpcomingMeetingsCard className="xl:col-span-3" />
        <Card title={t('portal.contracts')} bodyClassName="p-0" className="xl:col-span-2">
          <DataTable rows={d.contracts} columns={[
            { key: 'code', header: t('common.code'), render: (c) => <span className="inline-flex items-center gap-1 font-mono text-xs"><FileSignature className="h-3.5 w-3.5" />{c.contractNumber ?? c.code}</span> },
            { key: 'title', header: t('common.name') },
            { key: 'status', header: t('common.status'), render: (c) => <StatusBadge group="contractStatus" code={c.status} /> },
            { key: 'warranty', header: t('projects.warrantyEnd'), render: (c) => formatDate(c.warrantyEndDate) },
            { key: 'maintenance', header: t('projects.maintenanceEnd'), render: (c) => formatDate(c.maintenanceEndDate) },
          ]} />
        </Card>
        <Card title={t('portal.openReceivables')} bodyClassName="p-0">
          <DataTable rows={d.openReceivables} rowKey={(r) => r.paymentScheduleId} rowClassName={(r) => (r.isOverdue ? 'bg-red-50/50' : undefined)} columns={[
            { key: 'installment', header: t('portal.installment'), render: (r) => <div><div>{r.installmentName}</div><div className="text-xs text-slate-500">{r.contractCode}</div></div> },
            { key: 'dueDate', header: t('projects.due'), render: (r) => <span className={clsx(r.isOverdue && 'font-semibold text-red-600')}>{formatDate(r.dueDate)}</span> },
            { key: 'remainingAmount', header: t('portal.remaining'), align: 'right', render: (r) => formatMoney(r.remainingAmount) },
            { key: 'proof', header: '', render: (r) => <Button size="sm" variant="ghost" onClick={() => setProofFor(r)}>{t('salesDocs.proof.portalSend')}</Button> },
          ]} />
        </Card>
        <PortalPaymentProofsCard className="xl:col-span-3" />
        <PortalPaymentProofDialog receivable={proofFor} onClose={() => setProofFor(null)} />
      </div>
    </div>
  );
}

export function PortalProjectsPage() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const lp = useListParams();
  const list = usePaged<ProjectListItem>('portal/projects', lp.query);
  return (
    <div>
      <PageHeader title={t('portal.projects')} />
      <Card bodyClassName="p-0">
        <DataTable<ProjectListItem> rows={list.data?.items} loading={list.isLoading} error={list.error} onRetry={() => void list.refetch()} onRowClick={(p) => navigate(`/portal/projects/${p.id}`)} columns={[
          { key: 'code', header: t('common.code'), render: (p) => <span className="font-mono text-xs">{p.code}</span> },
          { key: 'name', header: t('projects.name'), render: (p) => <span className="font-medium">{p.name}</span> },
          { key: 'status', header: t('common.status'), render: (p) => <StatusBadge group="projectStatus" code={p.status} /> },
          { key: 'progress', header: t('projects.progress'), render: (p) => <ProgressBar value={p.progressPercent} /> },
          { key: 'pm', header: t('projects.pm'), render: (p) => p.projectManagerName ?? '—' },
          { key: 'dates', header: t('projects.plannedEndDate'), render: (p) => `${formatDate(p.startDate)} → ${formatDate(p.plannedEndDate)}` },
        ]} />
        {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} />}
      </Card>
    </div>
  );
}

export function PortalProjectDetailPage() {
  const id = Number(useParams().id);
  const { t } = useTranslation();
  const { can } = useAuth();
  const [tab, setTab] = useState(() => new URLSearchParams(window.location.search).get('tab') ?? 'progress');
  const q = useQuery({ queryKey: ['portal', 'projects', id], queryFn: () => api.get<ProjectDetail>(`portal/projects/${id}`) });
  const [discussTask, setDiscussTask] = useState<{ id: number; title: string } | null>(null);
  if (q.isLoading) return <LoadingState />;
  if (q.error || !q.data) return <ErrorState error={q.error} onRetry={() => void q.refetch()} />;
  const { project: p, phases, members, tasks, approvals } = q.data;
  const pending = approvals.filter((a) => a.status === 'PENDING').length;
  return (
    <div>
      <PageHeader backTo="/portal/projects" title={<span className="flex flex-wrap items-center gap-2">{p.name}<StatusBadge group="projectStatus" code={p.status} /></span>} subtitle={<span className="font-mono">{p.code}</span>} />
      <Tabs active={tab} onChange={setTab} tabs={[
        { key: 'progress', label: t('projects.progress') },
        { key: 'gantt', label: t('projects.tabGantt') },
        { key: 'approvals', label: t('projects.tabApprovals'), count: pending || undefined },
        { key: 'data', label: t('projects.tabData') },
        { key: 'documents', label: t('projectDocuments.tab') },
        { key: 'meetings', label: t('projectMeetings.tab') },
        { key: 'discussion', label: t('projects.tabComments') },
      ]} />
      <div className="mt-4">
        {tab === 'progress' && (
          <div className="grid grid-cols-1 gap-4 xl:grid-cols-3">
            <div className="space-y-4 xl:col-span-2">
              <Card title={t('projects.tabOverview')}>
                <InfoGrid items={[
                  { label: t('projects.progress'), value: <ProgressBar value={p.progressPercent} /> },
                  { label: t('projects.health'), value: <StatusBadge group="health" code={p.healthStatus} /> },
                  { label: t('projects.pm'), value: <span>{p.projectManagerName ?? '—'}{p.projectManagerEmail && <span className="block text-xs text-slate-500">{p.projectManagerEmail}</span>}</span> },
                  { label: t('projects.contract'), value: p.contractCode },
                  { label: t('projects.startDate'), value: formatDate(p.startDate) },
                  { label: t('projects.plannedEndDate'), value: formatDate(p.plannedEndDate) },
                  { label: t('projects.warrantyEnd'), value: formatDate(p.warrantyEndDate) },
                  { label: t('projects.maintenanceEnd'), value: formatDate(p.maintenanceEndDate) },
                  { label: t('projects.customerSummary'), value: <span className="whitespace-pre-wrap">{p.customerSummary ?? '—'}</span>, full: true },
                ]} />
              </Card>
              <Card title={t('projects.tabTasks')} bodyClassName="p-0">
                <DataTable rows={orderTasks(tasks)} rowKey={(r) => r.task.id} columns={[
                  { key: 'title', header: t('projects.taskTitle'), render: (r) => <span style={{ paddingLeft: r.depth * 16 }} className={clsx(r.depth === 0 && 'font-medium')}>{r.task.title}</span> },
                  { key: 'due', header: t('projects.due'), render: (r) => `${formatDate(r.task.startDate)} → ${formatDate(r.task.dueDate)}` },
                  { key: 'assignee', header: t('deliveryDash.portal.assignee'), render: (r) => r.task.assigneeName ?? '—' },
                  { key: 'status', header: t('common.status'), render: (r) => <StatusBadge group="projectTaskStatus" code={r.task.status} /> },
                  { key: 'progress', header: t('projects.progress'), render: (r) => <ProgressBar value={r.task.progressPercent} /> },
                  { key: 'discuss', header: '', align: 'right', render: (r) => <TaskCommentsButton onClick={() => setDiscussTask(r.task)} /> },
                ]} />
              </Card>
            </div>
            <div className="space-y-4">
              <Card title={t('projects.phases')} bodyClassName="p-0">
                <ul className="divide-y divide-slate-100">
                  {phases.map((ph) => (
                    <li key={ph.id} className="px-4 py-2.5">
                      <div className="flex items-center justify-between text-sm"><span className="flex items-center gap-1.5 font-medium">{ph.taskCount > 0 && ph.doneCount === ph.taskCount && <CheckCircle2 className="h-4 w-4 text-emerald-600" />}{ph.name}</span><span className="text-xs text-slate-500">{ph.doneCount}/{ph.taskCount}</span></div>
                      <ProgressBar value={ph.taskCount ? (ph.doneCount / ph.taskCount) * 100 : 0} tone="accent" />
                    </li>
                  ))}
                </ul>
              </Card>
              <Card title={t('projects.tabMembers')} bodyClassName="p-0">
                <ul className="divide-y divide-slate-100">{members.map((m) => <li key={m.userId} className="px-4 py-2 text-sm"><div className="font-medium">{m.fullName}</div><div className="text-xs text-slate-500"><RoleLabel code={m.projectRole} /></div></li>)}</ul>
              </Card>
            </div>
          </div>
        )}
        {tab === 'gantt' && <Card><ProjectGanttTab path={`portal/projects/${id}/gantt`} /></Card>}
        {tab === 'approvals' && <Card><ApprovalsPanel approvals={approvals} mode="portal" projectId={id} canRespond={can(P.PortalApprove)} invalidate={[['portal']]} /></Card>}
        {tab === 'data' && <Card><DataSubmissionsPanel projectId={id} basePath={`portal/projects/${id}`} canUpload canResubmit /></Card>}
        {tab === 'documents' && <Card><PortalDocumentsPanel projectId={id} phases={phases} /></Card>}
        {tab === 'discussion' && <Card><ProjectDiscussion base={`portal/projects/${id}`} queryKey={['portal', 'projects', id]} taskTitle={(tid) => tasks.find((x) => x.id === tid)?.title} /></Card>}
        {tab === 'meetings' && <PortalProjectMeetings projectId={id} />}
      </div>
      <TaskCommentsDrawer task={discussTask} onClose={() => setDiscussTask(null)} base={`portal/projects/${id}`} queryKey={['portal', 'projects', id]} />
    </div>
  );
}

function RoleLabel({ code }: { code: string }) {
  const label = useEnumLabel();
  return <>{label('projectRole', code)}</>;
}

export function PortalTicketsPage() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const lp = useListParams();
  const list = usePaged<TicketListItem>('portal/tickets', lp.query);
  const [creating, setCreating] = useState(false);
  const f = lp.params.filters;
  return (
    <div>
      <PageHeader title={t('portal.tickets')} actions={<Button icon={<Plus className="h-4 w-4" />} onClick={() => setCreating(true)}>{t('portal.newTicket')}</Button>} />
      <Card bodyClassName="p-0">
        <FilterBar onReset={lp.reset}>
          <FilterItem label={t('common.status')} className="w-48"><EnumSelect group="ticketStatus" codes={TicketStatuses} placeholder={t('common.all')} value={f.status ?? ''} onChange={(e) => lp.setFilter('status', e.target.value)} /></FilterItem>
          <FilterItem label={'\u00a0'} className="w-auto"><Checkbox label={t('tickets.openOnly')} checked={f.openOnly === 'true'} onChange={(e) => lp.setFilter('openOnly', e.target.checked ? 'true' : '')} /></FilterItem>
        </FilterBar>
        <DataTable<TicketListItem> rows={list.data?.items} loading={list.isLoading} error={list.error} onRetry={() => void list.refetch()} onRowClick={(x) => navigate(`/portal/tickets/${x.id}`)} columns={[
          { key: 'code', header: t('common.code'), render: (x) => <span className="font-mono text-xs">{x.code}</span> },
          { key: 'title', header: t('tickets.subject'), render: (x) => <span className="font-medium">{x.title}</span> },
          { key: 'type', header: t('tickets.type'), render: (x) => <StatusBadge group="ticketType" code={x.ticketType} /> },
          { key: 'status', header: t('common.status'), render: (x) => <StatusBadge group="ticketStatus" code={x.status} /> },
          { key: 'sla', header: t('tickets.sla'), render: (x) => <TicketSla t={x} compact /> },
          { key: 'createdAt', header: t('common.createdAt'), render: (x) => formatDateTime(x.createdAt) },
        ]} />
        {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} />}
      </Card>
      <TicketFormDialog portal open={creating} onClose={() => setCreating(false)} />
    </div>
  );
}

export function PortalTicketDetailPage() {
  const id = Number(useParams().id);
  const { t } = useTranslation();
  const label = useEnumLabel();
  const q = useQuery({ queryKey: ['portal', 'tickets', id], queryFn: () => api.get<TicketDetail>(`portal/tickets/${id}`) });
  const inv = [['portal']];
  const [confirm, setConfirm] = useState<boolean | null>(null);
  const [note, setNote] = useState('');
  const doConfirm = useApiMutation({ fn: () => api.post(`portal/tickets/${id}/confirm`, { resolved: confirm, note: note || null }), invalidate: inv, onSuccess: () => { setConfirm(null); setNote(''); } });
  const [score, setScore] = useState(0);
  const [rateNote, setRateNote] = useState('');
  const rate = useApiMutation({ fn: () => api.post(`portal/tickets/${id}/rating`, { score, note: rateNote || null }), invalidate: inv });
  if (q.isLoading) return <LoadingState />;
  if (q.error || !q.data) return <ErrorState error={q.error} onRetry={() => void q.refetch()} />;
  const { ticket: tk, comments, history } = q.data;
  const canConfirm = tk.status === 'RESOLVED' || tk.status === 'WAITING_CONFIRMATION';
  return (
    <div>
      <PageHeader backTo="/portal/tickets" title={<span className="flex flex-wrap items-center gap-2">{tk.title}<StatusBadge group="ticketStatus" code={tk.status} /></span>} subtitle={<span className="font-mono">{tk.code}</span>} />
      {canConfirm && (
        <div className="mb-4 flex flex-wrap items-center gap-2 rounded-lg border border-emerald-200 bg-emerald-50 p-3">
          <span className="text-sm text-emerald-800">{t('tickets.confirmTitle')}</span>
          <div className="ml-auto flex gap-2">
            <Button size="sm" onClick={() => setConfirm(true)}>{t('tickets.resolvedYes')}</Button>
            <Button size="sm" variant="secondary" onClick={() => setConfirm(false)}>{t('tickets.resolvedNo')}</Button>
          </div>
        </div>
      )}
      <div className="grid grid-cols-1 gap-4 xl:grid-cols-3">
        <div className="space-y-4 xl:col-span-2">
          <Card title={t('tickets.description')}><p className="whitespace-pre-wrap text-sm text-slate-800">{tk.description}</p></Card>
          <Card title={t('collab.evidence')}><TicketEvidence ticketId={id} canUpload={tk.status !== 'CLOSED'} /></Card>
          <Card title={t('tickets.comments')}><TicketDiscussion base={`portal/tickets/${id}`} comments={comments} invalidate={inv} /></Card>
        </div>
        <div className="space-y-4">
          <Card title={t('tickets.sla')}><TicketSla t={tk} /></Card>
          <PortalAgreedDeadlineCard ticket={tk} />
          <Card title={t('common.details')}>
            <InfoGrid cols={1} items={[
              { label: t('tickets.type'), value: label('ticketType', tk.ticketType) },
              { label: t('tickets.impact'), value: label('ticketPriority', tk.impact) },
              { label: t('tickets.priority'), value: label('ticketPriority', tk.priority) },
              { label: t('tickets.assignee'), value: tk.assigneeName ?? '—' },
              { label: t('tickets.project'), value: tk.projectCode },
              { label: t('tickets.contract'), value: tk.contractCode },
              { label: t('common.createdAt'), value: formatDateTime(tk.createdAt) },
            ]} />
          </Card>
          {tk.status === 'CLOSED' && (
            <Card title={t('tickets.satisfaction')}>
              {tk.satisfactionScore ? (
                <div className="text-sm"><span className="text-amber-500">{'★'.repeat(tk.satisfactionScore)}</span>{tk.satisfactionNote && <p className="mt-1 text-slate-600">{tk.satisfactionNote}</p>}</div>
              ) : (
                <div className="space-y-2">
                  <div className="flex gap-1" role="radiogroup" aria-label={t('tickets.score')}>
                    {[1, 2, 3, 4, 5].map((n) => (
                      <button key={n} type="button" role="radio" aria-checked={score === n} onClick={() => setScore(n)} aria-label={String(n)}>
                        <Star className={clsx('h-6 w-6', n <= score ? 'fill-amber-400 text-amber-400' : 'text-slate-300')} />
                      </button>
                    ))}
                  </div>
                  <Textarea rows={2} value={rateNote} onChange={(e) => setRateNote(e.target.value)} placeholder={t('common.note')} />
                  <Button size="sm" disabled={!score} loading={rate.isPending} onClick={() => rate.mutate()}>{t('tickets.rate')}</Button>
                </div>
              )}
            </Card>
          )}
          {history.length > 0 && (
            <Card title={t('tickets.history')}>
              <ul className="space-y-1 text-xs text-slate-600">{history.map((h, i) => <li key={i}>{formatDateTime(h.changedAt)}: {label('ticketStatus', h.oldValue)} → <b>{label('ticketStatus', h.newValue)}</b></li>)}</ul>
            </Card>
          )}
        </div>
      </div>
      <Modal open={confirm !== null} onClose={() => setConfirm(null)} size="sm" title={confirm ? t('tickets.resolvedYes') : t('tickets.resolvedNo')}
        footer={<><Button variant="secondary" onClick={() => setConfirm(null)}>{t('common.cancel')}</Button><Button loading={doConfirm.isPending} onClick={() => doConfirm.mutate()}>{t('common.confirm')}</Button></>}>
        <Field label={t('common.note')}><Textarea value={note} onChange={(e) => setNote(e.target.value)} /></Field>
      </Modal>
    </div>
  );
}

export function PortalKbPage() {
  const { t } = useTranslation();
  return (
    <div>
      <PageHeader title={t('portal.kb')} />
      <KbList base="portal/kb" linkPrefix="/portal/kb" />
    </div>
  );
}

export function PortalKbArticlePage() {
  return <KbArticleView base="portal/kb" backTo="/portal/kb" />;
}
