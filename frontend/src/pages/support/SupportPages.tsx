import { useEffect, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { ArrowRight, BookOpen, Eye, GitPullRequest, ListPlus, Pencil, Plus, Radar, Scale, Trash2, UserCheck } from 'lucide-react';
import { Link, useLocation, useNavigate, useParams } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { ChangeRequestStatuses, KbStatuses, ProductLines, ScopeDecisions, TicketPriorities, TicketStatuses, TicketTypes, nextTicketStatuses } from '@/lib/codes';
import { crEditState, crStatusOptions, isCrClosed, isCrCommitted, isCrDecisionPhase, type CrIssueKey } from '@/lib/changeRequests';
import { serverFieldErrors } from '@/lib/errors';
import { formatDate, formatDateTime, formatMoney } from '@/lib/format';
import { useApiMutation, useDebounced, useListParams, usePaged } from '@/lib/hooks';
import { useEnumLabel } from '@/lib/i18n-helpers';
import { P } from '@/lib/permissions';
import type { ChangeRequest, KbArticle, ProjectDetail, SlaPolicy, TicketDetail, TicketListItem } from '@/types/delivery';
import { Button } from '@/components/ui/Button';
import { Card, InfoGrid, PageHeader } from '@/components/ui/Card';
import { DataTable, Pagination } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { Checkbox, EnumSelect, Field, Input, Select, Textarea, Toggle } from '@/components/ui/form';
import { ConfirmDialog, Modal, PromptDialog } from '@/components/ui/Modal';
import { Badge, BoolBadge, StatusBadge } from '@/components/ui/Badge';
import { Tabs } from '@/components/ui/Tabs';
import { EmptyState, ErrorState, LoadingState } from '@/components/ui/states';
import { ContractPicker, ProductSelect, ProjectPicker, projectLabel, QuotationPicker, UserSelect } from '@/components/shared/pickers';
import { FilesPanel } from '@/components/shared/FilesPanel';
import { TicketDiscussion } from '@/components/delivery/TicketDiscussion';
import { SlaClock, useDuration } from '@/components/delivery/SlaClock';
import { TicketFormDialog } from './TicketForm';
import { filtersFromSearch } from '@/lib/drilldown';
import { TICKET_DRILL_KEYS, TicketGroupSelect } from '@/components/delivery/DrillFilters';
import { AgreedDeadlineCard, AgreedDueInline, ConvertToOpportunityButton, SupportPackageBadge, SupportPackageSelect, TicketConversionsCard } from './sla/SupportSlaComponents';
import { ChangeRequestKinds } from './sla/supportSla';
import { AskAiButton } from '@/components/ai/AskAiButton';
import { TicketBugsCard } from './bugs/TicketBugsCard';

/** First response + resolution clocks of a ticket. */
export function TicketSla({ t: tk, compact }: { t: TicketListItem; compact?: boolean }) {
  const { t } = useTranslation();
  const paused = tk.status === 'WAITING_CUSTOMER';
  return (
    <div className="flex flex-col items-start gap-1">
      <SlaClock compact={compact} label={t('tickets.firstResponse')} dueAt={tk.firstResponseDueAt} doneAt={tk.firstRespondedAt} breached={tk.responseBreached} startedAt={tk.createdAt} paused={paused} />
      <SlaClock compact={compact} label={t('tickets.resolution')} dueAt={tk.resolutionDueAt} doneAt={tk.resolvedAt ?? tk.closedAt} breached={tk.resolutionBreached} startedAt={tk.createdAt} paused={paused} />
      <AgreedDueInline date={tk.agreedDueDate} status={tk.status} />
    </div>
  );
}

// ------------------------------------------------------------------ tickets list
export function TicketsPage() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const navigate = useNavigate();
  const { search } = useLocation();
  const lp = useListParams({ filters: filtersFromSearch(search, TICKET_DRILL_KEYS, { openOnly: 'true' }) });
  const list = usePaged<TicketListItem>('tickets', lp.query);
  const [creating, setCreating] = useState(false);
  const f = lp.params.filters;
  return (
    <div>
      <PageHeader title={t('tickets.title')} actions={can(P.TicketsManage) && <Button icon={<Plus className="h-4 w-4" />} onClick={() => setCreating(true)}>{t('tickets.create')}</Button>} />
      <Card bodyClassName="p-0">
        <FilterBar search={lp.params.search} onSearch={lp.setSearch} onReset={lp.reset}>
          <FilterItem label={t('common.status')} className="w-44"><EnumSelect group="ticketStatus" codes={TicketStatuses} placeholder={t('common.all')} value={f.status ?? ''} onChange={(e) => lp.setFilter('status', e.target.value)} /></FilterItem>
          <FilterItem label={t('tickets.priority')} className="w-36"><EnumSelect group="ticketPriority" codes={TicketPriorities} placeholder={t('common.all')} value={f.priority ?? ''} onChange={(e) => lp.setFilter('priority', e.target.value)} /></FilterItem>
          <FilterItem label={t('tickets.type')} className="w-44"><EnumSelect group="ticketType" codes={TicketTypes} placeholder={t('common.all')} value={f.ticketType ?? ''} onChange={(e) => lp.setFilter('ticketType', e.target.value)} /></FilterItem>
          <FilterItem label={t('projects.productLine')} className="w-40"><EnumSelect group="productLine" codes={ProductLines} placeholder={t('common.all')} value={f.productLine ?? ''} onChange={(e) => lp.setFilter('productLine', e.target.value)} /></FilterItem>
          <FilterItem label={t('deliveryDash.ticketGroup')} className="w-44"><TicketGroupSelect value={f.statusGroup ?? ''} onChange={(v) => lp.setFilter('statusGroup', v)} /></FilterItem>
          <FilterItem label={t('tickets.assignee')} className="w-48"><UserSelect value={f.assigneeUserId ? Number(f.assigneeUserId) : null} onChange={(v) => lp.setFilter('assigneeUserId', v ? String(v) : '')} placeholder={t('common.all')} /></FilterItem>
          <FilterItem label={'\u00a0'} className="w-auto">
            <div className="flex gap-3">
              <Checkbox label={t('tickets.openOnly')} checked={f.openOnly === 'true'} onChange={(e) => lp.setFilter('openOnly', e.target.checked ? 'true' : '')} />
              <Checkbox label={t('tickets.slaRiskOnly')} checked={f.slaRiskOnly === 'true'} onChange={(e) => lp.setFilter('slaRiskOnly', e.target.checked ? 'true' : '')} />
            </div>
          </FilterItem>
        </FilterBar>
        <DataTable<TicketListItem> rows={list.data?.items} loading={list.isLoading} fetching={list.isFetching} error={list.error} onRetry={() => void list.refetch()}
          onRowClick={(x) => navigate(`/tickets/${x.id}`)} rowClassName={(x) => (x.responseBreached || x.resolutionBreached ? 'bg-red-50/50' : undefined)} columns={[
            { key: 'code', header: t('common.code'), render: (x) => <span className="font-mono text-xs">{x.code}</span> },
            { key: 'title', header: t('tickets.subject'), render: (x) => <div><div className="font-medium text-slate-900">{x.title}</div><div className="text-xs text-slate-500">{x.customerName}</div></div> },
            { key: 'type', header: t('tickets.type'), render: (x) => <StatusBadge group="ticketType" code={x.ticketType} /> },
            { key: 'priority', header: t('tickets.priority'), render: (x) => <StatusBadge group="ticketPriority" code={x.priority} /> },
            { key: 'status', header: t('common.status'), render: (x) => <StatusBadge group="ticketStatus" code={x.status} /> },
            { key: 'assignee', header: t('tickets.assignee'), render: (x) => x.assigneeName ?? <span className="text-slate-400">{t('common.unassigned')}</span> },
            { key: 'sla', header: t('tickets.sla'), render: (x) => <TicketSla t={x} compact /> },
            { key: 'createdAt', header: t('common.createdAt'), render: (x) => <span className="text-xs">{formatDateTime(x.createdAt)}</span> },
          ]} />
        {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
      </Card>
      <TicketFormDialog open={creating} onClose={() => setCreating(false)} />
    </div>
  );
}

// ------------------------------------------------------------------ ticket detail dialogs
function ScopeDialog({ open, onClose, id, current }: { open: boolean; onClose: () => void; id: number; current?: string | null }) {
  const { t } = useTranslation();
  const [v, setV] = useState({ scopeDecision: 'IN_SCOPE', scopeNote: '' });
  useEffect(() => { if (open) setV({ scopeDecision: current && current !== 'UNDECIDED' ? current : 'IN_SCOPE', scopeNote: '' }); }, [open, current]);
  const save = useApiMutation({ fn: () => api.post(`tickets/${id}/scope`, { scopeDecision: v.scopeDecision, scopeNote: v.scopeNote || null }), invalidate: [['tickets']], onSuccess: onClose });
  return (
    <Modal open={open} onClose={onClose} size="sm" title={t('tickets.decideScope')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={save.isPending} onClick={() => save.mutate()}>{t('common.save')}</Button></>}>
      <div className="space-y-3">
        <Field label={t('tickets.scope')}><EnumSelect group="scopeDecision" codes={ScopeDecisions.filter((s) => s !== 'UNDECIDED')} placeholder={false} value={v.scopeDecision} onChange={(e) => setV({ ...v, scopeDecision: e.target.value })} /></Field>
        <Field label={t('tickets.scopeNote')}><Textarea value={v.scopeNote} onChange={(e) => setV({ ...v, scopeNote: e.target.value })} /></Field>
      </div>
    </Modal>
  );
}

function ChangeRequestDialog({ open, onClose, id, scope, title }: { open: boolean; onClose: () => void; id: number; scope?: string | null; title: string }) {
  const { t } = useTranslation();
  const [v, setV] = useState({ title: '', estimatedEffortDays: '', estimatedCost: '', isBillable: true, kind: 'CHANGE' });
  useEffect(() => { if (open) setV({ title, estimatedEffortDays: '', estimatedCost: '', isBillable: scope !== 'IN_SCOPE', kind: 'CHANGE' }); }, [open, scope, title]);
  const save = useApiMutation({
    fn: () => api.post(`tickets/${id}/change-request`, { title: v.title || null, estimatedEffortDays: v.estimatedEffortDays ? Number(v.estimatedEffortDays) : null,
      estimatedCost: v.estimatedCost ? Number(v.estimatedCost) : null, isBillable: v.isBillable, kind: v.kind }),
    invalidate: [['tickets'], ['change-requests']],
    onSuccess: onClose,
  });
  const freeNotAllowed = !v.isBillable && scope !== 'IN_SCOPE';
  return (
    <Modal open={open} onClose={onClose} title={t('tickets.toChangeRequest')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button disabled={freeNotAllowed} loading={save.isPending} onClick={() => save.mutate()}>{t('common.save')}</Button></>}>
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <Field label={t('tickets.crTitle')} className="sm:col-span-2"><Input value={v.title} onChange={(e) => setV({ ...v, title: e.target.value })} /></Field>
        <Field label={t('supportSla.kind')} hint={t('supportSla.kindHint')} className="sm:col-span-2">
          <Select value={v.kind} onChange={(e) => setV({ ...v, kind: e.target.value })}>{ChangeRequestKinds.map((k) => <option key={k} value={k}>{t(`supportSla.kinds.${k}`)}</option>)}</Select>
        </Field>
        <Field label={t('tickets.effortDays')}><Input type="number" min={0} step="0.5" value={v.estimatedEffortDays} onChange={(e) => setV({ ...v, estimatedEffortDays: e.target.value })} /></Field>
        <Field label={t('tickets.estimatedCost')}><Input type="number" min={0} value={v.estimatedCost} onChange={(e) => setV({ ...v, estimatedCost: e.target.value })} /></Field>
        <div className="sm:col-span-2"><Checkbox label={t('tickets.isBillable')} checked={v.isBillable} onChange={(e) => setV({ ...v, isBillable: e.target.checked })} /></div>
        {freeNotAllowed && <p className="text-sm text-amber-700 sm:col-span-2">{t('tickets.freeNeedsScope')}</p>}
      </div>
    </Modal>
  );
}

function ProjectTaskDialog({ open, onClose, id, customerId, defaultProjectId }: { open: boolean; onClose: () => void; id: number; customerId: number; defaultProjectId?: number | null }) {
  const { t } = useTranslation();
  const [v, setV] = useState({ projectId: null as number | null, phaseId: '', assigneeUserId: null as number | null, dueDate: '' });
  useEffect(() => { if (open) setV({ projectId: defaultProjectId ?? null, phaseId: '', assigneeUserId: null, dueDate: '' }); }, [open, defaultProjectId]);
  const project = useQuery({ queryKey: ['projects', v.projectId], queryFn: () => api.get<ProjectDetail>(`projects/${v.projectId}`), enabled: open && !!v.projectId });
  const save = useApiMutation({
    fn: () => api.post(`tickets/${id}/project-task`, { projectId: v.projectId, phaseId: v.phaseId ? Number(v.phaseId) : null, assigneeUserId: v.assigneeUserId, dueDate: v.dueDate || null }),
    invalidate: [['tickets'], ['projects']],
    onSuccess: onClose,
  });
  return (
    <Modal open={open} onClose={onClose} title={t('tickets.toProjectTask')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button disabled={!v.projectId} loading={save.isPending} onClick={() => save.mutate()}>{t('common.save')}</Button></>}>
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <Field label={t('tickets.project')} required className="sm:col-span-2">
          <ProjectPicker value={v.projectId} onChange={(pid) => setV({ ...v, projectId: pid, phaseId: '' })} customerId={customerId}
            initialLabel={project.data && project.data.project.id === v.projectId ? projectLabel(project.data.project) : undefined} />
        </Field>
        <Field label={t('projects.phase')}>
          <Select value={v.phaseId} onChange={(e) => setV({ ...v, phaseId: e.target.value })} disabled={!project.data}><option value="">—</option>{(project.data?.phases ?? []).map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}</Select>
        </Field>
        <Field label={t('tickets.dueDate')}><Input type="date" value={v.dueDate} onChange={(e) => setV({ ...v, dueDate: e.target.value })} /></Field>
        <Field label={t('projects.assignee')} className="sm:col-span-2"><UserSelect value={v.assigneeUserId} onChange={(u) => setV({ ...v, assigneeUserId: u })} /></Field>
      </div>
    </Modal>
  );
}

// ------------------------------------------------------------------ ticket detail
export function TicketDetailPage() {
  const id = Number(useParams().id);
  const { t } = useTranslation();
  const { can } = useAuth();
  const label = useEnumLabel();
  const q = useQuery({ queryKey: ['tickets', id], queryFn: () => api.get<TicketDetail>(`tickets/${id}`) });
  const [tab, setTab] = useState('comments');
  const [editing, setEditing] = useState(false);
  const [assignOpen, setAssignOpen] = useState(false);
  const [assignee, setAssignee] = useState<number | null>(null);
  const [nextStatus, setNextStatus] = useState<string | null>(null);
  const [scopeOpen, setScopeOpen] = useState(false);
  const [crOpen, setCrOpen] = useState(false);
  const [taskOpen, setTaskOpen] = useState(false);
  const inv = [['tickets']];
  const assign = useApiMutation({ fn: () => api.post(`tickets/${id}/assign`, { assigneeUserId: assignee }), invalidate: inv, onSuccess: () => setAssignOpen(false) });
  const status = useApiMutation({ fn: (note: string) => api.post(`tickets/${id}/status`, { status: nextStatus, note: note || null }), invalidate: inv, onSuccess: () => setNextStatus(null) });
  if (q.isLoading) return <LoadingState />;
  if (q.error || !q.data) return <ErrorState error={q.error} onRetry={() => void q.refetch()} />;
  const { ticket: tk, comments, history, changeRequests } = q.data;
  const manage = can(P.TicketsManage);
  return (
    <div>
      <PageHeader backTo="/tickets" title={<span className="flex flex-wrap items-center gap-2">{tk.title}<StatusBadge group="ticketStatus" code={tk.status} /><StatusBadge group="ticketPriority" code={tk.priority} /></span>}
        subtitle={<span className="font-mono">{tk.code} · {tk.customerName}</span>}
        actions={
          <>
            <AskAiButton entityType="TICKET" id={tk.id} label={tk.code} />
            {manage && <Button variant="secondary" icon={<Pencil className="h-4 w-4" />} onClick={() => setEditing(true)}>{t('common.edit')}</Button>}
            {can(P.TicketsAssign) && <Button variant="secondary" icon={<UserCheck className="h-4 w-4" />} onClick={() => { setAssignee(tk.assigneeUserId ?? null); setAssignOpen(true); }}>{t('tickets.assign')}</Button>}
            {manage && <Button variant="secondary" icon={<Scale className="h-4 w-4" />} onClick={() => setScopeOpen(true)}>{t('tickets.decideScope')}</Button>}
            {can(P.ChangeRequestsManage) && <Button variant="secondary" icon={<GitPullRequest className="h-4 w-4" />} onClick={() => setCrOpen(true)}>{t('tickets.toChangeRequest')}</Button>}
            {manage && !tk.linkedProjectTaskId && <Button variant="secondary" icon={<ListPlus className="h-4 w-4" />} onClick={() => setTaskOpen(true)}>{t('tickets.toProjectTask')}</Button>}
            <ConvertToOpportunityButton ticket={tk} />
          </>
        } />
      {manage && nextTicketStatuses(tk.status).length > 0 && (
        <div className="mb-4 flex flex-wrap items-center gap-2 rounded-lg border border-slate-200 bg-white p-3" data-testid="ticket-transitions">
          <span className="text-sm text-slate-600">{t('tickets.changeStatus')}:</span>
          {nextTicketStatuses(tk.status).map((s) => (
            <Button key={s} size="sm" variant={s === 'CLOSED' || s === 'RESOLVED' ? 'primary' : 'secondary'} icon={<ArrowRight className="h-3.5 w-3.5" />} onClick={() => setNextStatus(s)}>{label('ticketStatus', s)}</Button>
          ))}
        </div>
      )}
      <div className="grid grid-cols-1 gap-4 xl:grid-cols-3">
        <div className="space-y-4 xl:col-span-2">
          <Card title={t('tickets.description')}><p className="whitespace-pre-wrap text-sm text-slate-800">{tk.description}</p></Card>
          <Tabs active={tab} onChange={setTab} tabs={[
            { key: 'comments', label: t('tickets.comments'), count: comments.length },
            { key: 'history', label: t('tickets.history'), count: history.length },
            { key: 'cr', label: t('tickets.changeRequests'), count: changeRequests.length },
            { key: 'files', label: t('files.title') },
          ]} />
          {tab === 'comments' && <TicketDiscussion base={`tickets/${id}`} comments={comments} allowInternal invalidate={inv} />}
          {tab === 'history' && (
            <DataTable rows={history} rowKey={(h, i) => h.id ?? i} columns={[
              { key: 'changedAt', header: t('common.date'), render: (h) => formatDateTime(h.changedAt) },
              { key: 'field', header: t('tickets.field') },
              { key: 'oldValue', header: t('tickets.oldValue'), render: (h) => (h.field === 'Status' ? label('ticketStatus', h.oldValue) : h.oldValue ?? '—') },
              { key: 'newValue', header: t('tickets.newValue'), render: (h) => (h.field === 'Status' ? label('ticketStatus', h.newValue) : h.newValue ?? '—') },
              { key: 'note', header: t('common.note') },
              { key: 'changedByName', header: t('tickets.changedBy') },
            ]} />
          )}
          {tab === 'cr' && (
            <DataTable<ChangeRequest> rows={changeRequests} columns={[
              { key: 'code', header: t('common.code'), render: (c) => <span className="font-mono text-xs">{c.code}</span> },
              { key: 'title', header: t('common.name'), render: (c) => <span>{c.title}{c.kind === 'UPGRADE_PROJECT' && <Badge tone="info" className="ml-2">{t('supportSla.kinds.UPGRADE_PROJECT')}</Badge>}</span> },
              { key: 'status', header: t('common.status'), render: (c) => <StatusBadge group="crStatus" code={c.status} /> },
              { key: 'effort', header: t('changeRequests.effort'), align: 'right', render: (c) => c.estimatedEffortDays ?? '—' },
              { key: 'cost', header: t('changeRequests.cost'), align: 'right', render: (c) => (c.estimatedCost != null ? formatMoney(c.estimatedCost) : '—') },
              { key: 'billable', header: t('changeRequests.billable'), render: (c) => <BoolBadge value={c.isBillable} yes={t('common.yes')} no={t('common.no')} /> },
            ]} />
          )}
          {tab === 'files' && <FilesPanel entityType="TICKET" entityId={id} />}
        </div>
        <div className="space-y-4">
          <Card title={t('tickets.sla')}>
            <div className="space-y-2 text-sm">
              <div className="flex items-center justify-between gap-2"><span className="text-slate-500">{t('tickets.firstResponseDue')}</span><span>{formatDateTime(tk.firstResponseDueAt)}</span></div>
              <SlaClock dueAt={tk.firstResponseDueAt} doneAt={tk.firstRespondedAt} breached={tk.responseBreached} startedAt={tk.createdAt} paused={tk.status === 'WAITING_CUSTOMER'} />
              <div className="flex items-center justify-between gap-2 pt-2"><span className="text-slate-500">{t('tickets.resolutionDue')}</span><span>{formatDateTime(tk.resolutionDueAt)}</span></div>
              <SlaClock dueAt={tk.resolutionDueAt} doneAt={tk.resolvedAt ?? tk.closedAt} breached={tk.resolutionBreached} startedAt={tk.createdAt} paused={tk.status === 'WAITING_CUSTOMER'} />
              <div className="pt-2 text-xs text-slate-500">{t('tickets.slaPolicy')}: {tk.slaPolicyName ?? '—'} <SupportPackageBadge code={tk.supportPackage} /></div>
            </div>
          </Card>
          <AgreedDeadlineCard ticket={tk} />
          <TicketBugsCard ticket={tk} />
          <TicketConversionsCard ticketId={id} />
          <Card title={t('common.details')}>
            <InfoGrid cols={1} items={[
              { label: t('tickets.type'), value: label('ticketType', tk.ticketType) },
              { label: t('tickets.impact'), value: label('ticketPriority', tk.impact) },
              { label: t('tickets.channel'), value: label('ticketChannel', tk.channel) },
              { label: t('tickets.assignee'), value: tk.assigneeName ?? t('common.unassigned') },
              { label: t('tickets.requester'), value: tk.requesterName },
              { label: t('tickets.customer'), value: <Link className="text-brand-700 hover:underline" to={`/customers/${tk.customerId}`}>{tk.customerName}</Link> },
              { label: t('tickets.contract'), value: tk.contractId ? <Link className="text-brand-700 hover:underline" to={`/contracts/${tk.contractId}`}>{tk.contractCode}</Link> : '—' },
              { label: t('tickets.project'), value: tk.projectId ? <Link className="text-brand-700 hover:underline" to={`/projects/${tk.projectId}`}>{tk.projectCode}</Link> : '—' },
              { label: t('tickets.product'), value: tk.productName ?? label('productLine', tk.productLine) },
              { label: t('tickets.softwareVersion'), value: tk.softwareVersion },
              { label: t('tickets.scope'), value: <div><StatusBadge group="scopeDecision" code={tk.scopeDecision ?? 'UNDECIDED'} />{tk.scopeNote && <div className="mt-1 text-xs text-slate-500">{tk.scopeNote}</div>}</div> },
              { label: t('tickets.linkedTask'), value: tk.linkedProjectTaskId ? `#${tk.linkedProjectTaskId}` : '—' },
              { label: t('tickets.reopenCount'), value: tk.reopenCount },
              { label: t('tickets.satisfaction'), value: tk.satisfactionScore ? `${'★'.repeat(tk.satisfactionScore)}${tk.satisfactionNote ? ` — ${tk.satisfactionNote}` : ''}` : '—' },
              { label: t('common.createdAt'), value: formatDateTime(tk.createdAt) },
            ]} />
          </Card>
        </div>
      </div>
      <TicketFormDialog open={editing} onClose={() => setEditing(false)} ticket={tk} />
      <Modal open={assignOpen} onClose={() => setAssignOpen(false)} size="sm" title={t('tickets.assign')}
        footer={<><Button variant="secondary" onClick={() => setAssignOpen(false)}>{t('common.cancel')}</Button><Button disabled={!assignee} loading={assign.isPending} onClick={() => assign.mutate()}>{t('common.save')}</Button></>}>
        <Field label={t('tickets.assignee')}><UserSelect value={assignee} onChange={setAssignee} /></Field>
      </Modal>
      <PromptDialog open={!!nextStatus} onClose={() => setNextStatus(null)} title={`${t('tickets.changeStatus')}: ${label('ticketStatus', nextStatus)}`} label={t('tickets.statusNote')}
        loading={status.isPending} onSubmit={(note) => status.mutate(note)} />
      <ScopeDialog open={scopeOpen} onClose={() => setScopeOpen(false)} id={id} current={tk.scopeDecision} />
      <ChangeRequestDialog open={crOpen} onClose={() => setCrOpen(false)} id={id} scope={tk.scopeDecision} title={tk.title} />
      <ProjectTaskDialog open={taskOpen} onClose={() => setTaskOpen(false)} id={id} customerId={tk.customerId} defaultProjectId={tk.projectId} />
    </div>
  );
}

// ------------------------------------------------------------------ change requests
export function ChangeRequestsPage() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const [status, setStatus] = useState('');
  const q = useQuery({ queryKey: ['change-requests', status], queryFn: () => api.get<ChangeRequest[]>('change-requests', { status: status || undefined }) });
  const [editing, setEditing] = useState<ChangeRequest | null>(null);
  return (
    <div>
      <PageHeader title={t('changeRequests.title')} />
      <Card bodyClassName="p-0">
        <FilterBar>
          <FilterItem label={t('common.status')}><EnumSelect group="crStatus" codes={ChangeRequestStatuses} placeholder={t('common.all')} value={status} onChange={(e) => setStatus(e.target.value)} /></FilterItem>
        </FilterBar>
        <DataTable<ChangeRequest> rows={q.data} loading={q.isLoading} error={q.error} onRetry={() => void q.refetch()} columns={[
          { key: 'code', header: t('common.code'), render: (c) => <span className="font-mono text-xs">{c.code}</span> },
          { key: 'title', header: t('common.name'), render: (c) => <div><div className="font-medium">{c.title}{c.kind === 'UPGRADE_PROJECT' && <Badge tone="info" className="ml-2">{t('supportSla.kinds.UPGRADE_PROJECT')}</Badge>}</div><div className="text-xs text-slate-500">{c.customerName}</div></div> },
          { key: 'ticket', header: t('changeRequests.ticket'), render: (c) => (c.ticketId ? <Link className="font-mono text-xs text-brand-700 hover:underline" to={`/tickets/${c.ticketId}`}>{c.ticketCode}</Link> : '—') },
          { key: 'status', header: t('common.status'), render: (c) => <StatusBadge group="crStatus" code={c.status} /> },
          { key: 'effort', header: t('changeRequests.effort'), align: 'right', render: (c) => c.estimatedEffortDays ?? '—' },
          { key: 'cost', header: t('changeRequests.cost'), align: 'right', render: (c) => (c.estimatedCost != null ? formatMoney(c.estimatedCost) : '—') },
          { key: 'billable', header: t('changeRequests.billable'), render: (c) => <BoolBadge value={c.isBillable} yes={t('common.yes')} no={t('common.no')} /> },
          { key: 'createdAt', header: t('common.createdAt'), render: (c) => formatDate(c.createdAt) },
          { key: 'x', header: '', align: 'right', render: (c) => can(P.ChangeRequestsManage) && !isCrClosed(c.status) && <Button size="sm" variant="ghost" icon={<Pencil className="h-4 w-4" />} aria-label={t('common.edit')} onClick={() => setEditing(c)} /> },
        ]} />
      </Card>
      {editing && <ChangeRequestEditor cr={editing} onClose={() => setEditing(null)} />}
    </div>
  );
}

function ChangeRequestEditor({ cr, onClose }: { cr: ChangeRequest; onClose: () => void }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const canApprove = can(P.ChangeRequestsApprove);
  const [v, setV] = useState({ title: cr.title, description: cr.description ?? '', estimatedEffortDays: cr.estimatedEffortDays?.toString() ?? '', estimatedCost: cr.estimatedCost?.toString() ?? '',
    isBillable: cr.isBillable, status: cr.status, quotationId: cr.quotationId ?? null as number | null, reason: '' });
  const [touched, setTouched] = useState(false);
  const [serverErrors, setServerErrors] = useState<Record<string, string>>({});
  const state = crEditState(cr, v, canApprove);
  const set = (patch: Partial<typeof v>) => { setV({ ...v, ...patch }); setServerErrors({}); };
  const err = (k: 'status' | 'isBillable' | 'quotationId' | 'reason' | 'title' | 'estimatedCost') => {
    if (serverErrors[k]) return serverErrors[k];
    const key = (state.errors as Record<string, CrIssueKey | undefined>)[k];
    // the reason and quotation hints wait for a save attempt; contradictions with the workflow show at once
    if (key && (touched || (k !== 'reason' && k !== 'quotationId'))) return t(key);
    if (k === 'title' && touched && !v.title.trim()) return t('validation.required');
    return undefined;
  };
  const save = useApiMutation({
    fn: () => api.put(`change-requests/${cr.id}`, { title: v.title.trim(), description: v.description || null, estimatedEffortDays: v.estimatedEffortDays ? Number(v.estimatedEffortDays) : null,
      estimatedCost: v.estimatedCost ? Number(v.estimatedCost) : null, isBillable: v.isBillable, status: v.status, quotationId: v.quotationId, reason: v.reason.trim() || null }),
    invalidate: [['change-requests'], ['tickets']],
    success: t('common.saved'),
    onSuccess: onClose,
    onError: (e) => {
      const fields = serverFieldErrors(e, ['title', 'status', 'quotationId', 'estimatedCost', 'reason']);
      setServerErrors(fields);
      return Object.keys(fields).length > 0;
    },
  });
  const submit = () => {
    setTouched(true);
    if (!v.title.trim() || Object.keys(state.errors).length) return;
    save.mutate();
  };
  const billingHint = !state.billingEditable
    ? t(isCrCommitted(cr.status) ? 'changeRequests.committedLocked' : !isCrDecisionPhase(cr.status) ? 'changeRequests.billingLocked' : 'changeRequests.freeForbidden')
    : cr.isBillable ? t('changeRequests.freeHint') : undefined;
  return (
    <Modal open onClose={onClose} title={`${t('changeRequests.edit')} — ${cr.code}`} size="lg"
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={save.isPending} onClick={submit}>{t('common.save')}</Button></>}>
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <Field label={t('common.name')} required className="sm:col-span-2" error={err('title')}><Input value={v.title} invalid={!!err('title')} onChange={(e) => set({ title: e.target.value })} /></Field>
        <Field label={t('common.status')} error={err('status')} hint={canApprove ? undefined : t('changeRequests.approveHint')}>
          <EnumSelect group="crStatus" codes={crStatusOptions(cr.status, canApprove)} placeholder={false} value={v.status} invalid={!!err('status')} onChange={(e) => set({ status: e.target.value })} />
        </Field>
        <Field label={t('changeRequests.quotation')} error={err('quotationId')} hint={state.quotationEditable ? undefined : t('changeRequests.committedLocked')}>
          <QuotationPicker value={v.quotationId} customerId={cr.customerId} disabled={!state.quotationEditable} invalid={!!err('quotationId')} onChange={(qid) => set({ quotationId: qid })} />
        </Field>
        <Field label={t('changeRequests.effort')}><Input type="number" min={0} step="0.5" value={v.estimatedEffortDays} onChange={(e) => set({ estimatedEffortDays: e.target.value })} /></Field>
        <Field label={t('changeRequests.cost')} error={err('estimatedCost')}><Input type="number" min={0} value={v.estimatedCost} onChange={(e) => set({ estimatedCost: e.target.value })} /></Field>
        <div className="sm:col-span-2">
          <Checkbox label={t('changeRequests.billable')} checked={v.isBillable} disabled={!state.billingEditable} onChange={(e) => set({ isBillable: e.target.checked })} />
          {err('isBillable') ? <p className="mt-1 text-xs text-red-600">{err('isBillable')}</p> : billingHint && <p className="mt-1 text-xs text-slate-500">{billingHint}</p>}
        </div>
        {state.reasonRequired && (
          <Field label={t('changeRequests.reason')} required className="sm:col-span-2" error={err('reason')}
            hint={!v.isBillable && cr.isBillable ? t('changeRequests.reasonFreeHint') : t('changeRequests.reasonStatusHint')}>
            <Textarea rows={2} maxLength={1000} value={v.reason} invalid={!!err('reason')} onChange={(e) => set({ reason: e.target.value })} />
          </Field>
        )}
        {v.status !== cr.status && (v.status === 'APPROVED' || v.status === 'IN_PROGRESS') && (
          <p className="text-xs text-amber-700 sm:col-span-2">{t(v.isBillable ? 'changeRequests.approveNeedsQuotation' : 'changeRequests.approveNeedsScope')}</p>
        )}
        <Field label={t('common.description')} className="sm:col-span-2"><Textarea rows={3} value={v.description} onChange={(e) => set({ description: e.target.value })} /></Field>
      </div>
    </Modal>
  );
}

// ------------------------------------------------------------------ SLA policies
export function SlaPoliciesPage() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const label = useEnumLabel();
  const dur = useDuration();
  const q = useQuery({ queryKey: ['sla-policies'], queryFn: () => api.get<SlaPolicy[]>('sla-policies') });
  const [editing, setEditing] = useState<SlaPolicy | null | 'new'>(null);
  const current = editing === 'new' ? null : editing;
  const blank = { name: '', contractId: '', productLine: '', ticketType: '', priority: 'MEDIUM', firstResponseMinutes: '240', resolutionMinutes: '2880', businessHoursOnly: true, warningPercent: '80', isActive: true, supportPackage: '', productId: null as number | null };
  const [v, setV] = useState(blank);
  useEffect(() => {
    if (editing === null) return;
    setV(current ? { name: current.name, contractId: current.contractId?.toString() ?? '', productLine: current.productLine ?? '', ticketType: current.ticketType ?? '', priority: current.priority,
      firstResponseMinutes: String(current.firstResponseMinutes), resolutionMinutes: String(current.resolutionMinutes), businessHoursOnly: current.businessHoursOnly,
      warningPercent: String(current.warningPercent), isActive: current.isActive, supportPackage: current.supportPackage ?? '', productId: current.productId ?? null } : blank);
  }, [editing]); // eslint-disable-line react-hooks/exhaustive-deps
  const save = useApiMutation({
    fn: () => {
      const body = { name: v.name.trim(), contractId: v.contractId ? Number(v.contractId) : null, productLine: v.productLine || null, ticketType: v.ticketType || null, priority: v.priority,
        firstResponseMinutes: Number(v.firstResponseMinutes), resolutionMinutes: Number(v.resolutionMinutes), businessHoursOnly: v.businessHoursOnly, warningPercent: Number(v.warningPercent), isActive: v.isActive,
        supportPackage: v.supportPackage || null, productId: v.productId };
      return current ? api.put(`sla-policies/${current.id}`, { ...body, rowVersion: current.rowVersion }) : api.post('sla-policies', body);
    },
    invalidate: [['sla-policies']],
    onSuccess: () => setEditing(null),
  });
  const scan = useApiMutation({ fn: () => api.post<{ events: number }>('sla-policies/scan'), success: (r) => t('sla.scanDone', { count: r?.events ?? 0 }), invalidate: [['tickets']] });
  const fr = Number(v.firstResponseMinutes);
  const rs = Number(v.resolutionMinutes);
  const wp = Number(v.warningPercent);
  const invalid = !v.name.trim() || !(fr > 0) || !(rs > 0) || rs < fr || !(wp >= 1 && wp <= 99);
  const manage = can(P.SlaManage);
  return (
    <div>
      <PageHeader title={t('sla.title')} actions={manage && (
        <>
          <Button variant="secondary" icon={<Radar className="h-4 w-4" />} loading={scan.isPending} onClick={() => scan.mutate()}>{t('sla.scan')}</Button>
          <Button icon={<Plus className="h-4 w-4" />} onClick={() => setEditing('new')}>{t('sla.create')}</Button>
        </>
      )} />
      <Card bodyClassName="p-0">
        <DataTable<SlaPolicy> rows={q.data} loading={q.isLoading} error={q.error} onRetry={() => void q.refetch()} columns={[
          { key: 'name', header: t('sla.name'), render: (s) => <span className="font-medium">{s.name}</span> },
          { key: 'appliesTo', header: t('sla.appliesTo'), render: (s) => (
            <div className="flex flex-wrap gap-1 text-xs">
              {s.contractCode && <Badge tone="brand">{s.contractCode}</Badge>}
              <SupportPackageBadge code={s.supportPackage} />
              {s.productName && <Badge tone="info">{s.productName}</Badge>}
              <Badge>{s.productLine ? label('productLine', s.productLine) : t('sla.anyValue')}</Badge>
              <Badge>{s.ticketType ? label('ticketType', s.ticketType) : t('sla.anyValue')}</Badge>
            </div>
          ) },
          { key: 'priority', header: t('tickets.priority'), render: (s) => <StatusBadge group="ticketPriority" code={s.priority} /> },
          { key: 'firstResponseMinutes', header: t('tickets.firstResponse'), align: 'right', render: (s) => dur(s.firstResponseMinutes) },
          { key: 'resolutionMinutes', header: t('tickets.resolution'), align: 'right', render: (s) => dur(s.resolutionMinutes) },
          { key: 'businessHoursOnly', header: t('sla.businessHoursOnly'), render: (s) => <BoolBadge value={s.businessHoursOnly} yes={t('common.yes')} no={t('common.no')} /> },
          { key: 'warningPercent', header: t('sla.warningPercent'), align: 'right', render: (s) => `${s.warningPercent}%` },
          { key: 'isActive', header: t('common.status'), render: (s) => <BoolBadge value={s.isActive} yes={t('common.active')} no={t('common.inactive')} /> },
          { key: 'x', header: '', align: 'right', render: (s) => manage && <Button size="sm" variant="ghost" icon={<Pencil className="h-4 w-4" />} aria-label={t('common.edit')} onClick={() => setEditing(s)} /> },
        ]} />
      </Card>
      <Modal open={editing !== null} onClose={() => setEditing(null)} size="lg" title={current ? t('sla.edit') : t('sla.create')}
        footer={<><Button variant="secondary" onClick={() => setEditing(null)}>{t('common.cancel')}</Button><Button disabled={invalid} loading={save.isPending} onClick={() => save.mutate()}>{t('common.save')}</Button></>}>
        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
          <Field label={t('sla.name')} required className="sm:col-span-2"><Input value={v.name} onChange={(e) => setV({ ...v, name: e.target.value })} /></Field>
          <Field label={t('tickets.priority')} required><EnumSelect group="ticketPriority" codes={TicketPriorities} placeholder={false} value={v.priority} onChange={(e) => setV({ ...v, priority: e.target.value })} /></Field>
          <Field label={t('sla.contract')} hint={t('sla.contractHint')}><ContractPicker value={v.contractId ? Number(v.contractId) : null} initialLabel={current && current.contractId === Number(v.contractId) ? current.contractCode : undefined}
            onChange={(cid) => setV({ ...v, contractId: cid ? String(cid) : '' })} placeholder={t('sla.anyValue')} /></Field>
          <Field label={t('supportSla.package')} hint={t('supportSla.policyPackageHint')}><SupportPackageSelect value={v.supportPackage} placeholder={t('sla.anyValue')} onChange={(p) => setV({ ...v, supportPackage: p })} /></Field>
          <Field label={t('projects.productLine')}><EnumSelect group="productLine" codes={ProductLines} placeholder={t('sla.anyValue')} value={v.productLine} onChange={(e) => setV({ ...v, productLine: e.target.value })} /></Field>
          <Field label={t('supportX.slaProduct')} hint={t('supportX.slaProductHint')}><ProductSelect value={v.productId} productLine={v.productLine || null} onChange={(pid) => setV({ ...v, productId: pid })} /></Field>
          <Field label={t('tickets.type')}><EnumSelect group="ticketType" codes={TicketTypes} placeholder={t('sla.anyValue')} value={v.ticketType} onChange={(e) => setV({ ...v, ticketType: e.target.value })} /></Field>
          <Field label={t('sla.firstResponse')} required hint={fr > 0 ? dur(fr) : undefined}><Input type="number" min={1} value={v.firstResponseMinutes} onChange={(e) => setV({ ...v, firstResponseMinutes: e.target.value })} /></Field>
          <Field label={t('sla.resolution')} required hint={rs > 0 ? dur(rs) : undefined} error={rs > 0 && fr > 0 && rs < fr ? t('validation.invalid') : undefined}><Input type="number" min={1} value={v.resolutionMinutes} onChange={(e) => setV({ ...v, resolutionMinutes: e.target.value })} /></Field>
          <Field label={t('sla.warningPercent')} error={!(wp >= 1 && wp <= 99) ? t('validation.range', { min: 1, max: 99 }) : undefined}><Input type="number" min={1} max={99} value={v.warningPercent} onChange={(e) => setV({ ...v, warningPercent: e.target.value })} /></Field>
          <div className="flex flex-col justify-end gap-2">
            <Toggle checked={v.businessHoursOnly} onChange={(b) => setV({ ...v, businessHoursOnly: b })} label={t('sla.businessHoursOnly')} />
            <Toggle checked={v.isActive} onChange={(b) => setV({ ...v, isActive: b })} label={t('common.isActive')} />
          </div>
        </div>
      </Modal>
    </div>
  );
}

// ------------------------------------------------------------------ knowledge base
export function KbArticleDialog({ open, onClose, article }: { open: boolean; onClose: () => void; article: KbArticle | null }) {
  const { t } = useTranslation();
  const [v, setV] = useState({ title: '', body: '', productLine: '', tags: '', isPublic: false, status: 'DRAFT' });
  useEffect(() => { if (open) setV({ title: article?.title ?? '', body: article?.body ?? '', productLine: article?.productLine ?? '', tags: article?.tags ?? '', isPublic: article?.isPublic ?? false, status: article?.status ?? 'DRAFT' }); }, [open, article]);
  const save = useApiMutation({
    fn: () => {
      const body = { title: v.title.trim(), body: v.body, productLine: v.productLine || null, tags: v.tags || null, isPublic: v.isPublic, status: v.status };
      return article ? api.put(`kb/${article.id}`, body) : api.post('kb', body);
    },
    invalidate: [['kb']],
    onSuccess: onClose,
  });
  return (
    <Modal open={open} onClose={onClose} size="xl" title={article ? t('kb.edit') : t('kb.create')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button disabled={!v.title.trim() || !v.body.trim()} loading={save.isPending} onClick={() => save.mutate()}>{t('common.save')}</Button></>}>
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-3">
        <Field label={t('kb.articleTitle')} required className="sm:col-span-3"><Input value={v.title} onChange={(e) => setV({ ...v, title: e.target.value })} /></Field>
        <Field label={t('projects.productLine')}><EnumSelect group="productLine" codes={ProductLines} placeholder={t('sla.anyValue')} value={v.productLine} onChange={(e) => setV({ ...v, productLine: e.target.value })} /></Field>
        <Field label={t('common.status')}><EnumSelect group="kbStatus" codes={KbStatuses} placeholder={false} value={v.status} onChange={(e) => setV({ ...v, status: e.target.value })} /></Field>
        <Field label={t('kb.tags')}><Input value={v.tags} onChange={(e) => setV({ ...v, tags: e.target.value })} /></Field>
        <div className="sm:col-span-3"><Checkbox label={t('kb.isPublic')} checked={v.isPublic} onChange={(e) => setV({ ...v, isPublic: e.target.checked })} /></div>
        <Field label={t('kb.body')} required className="sm:col-span-3"><Textarea rows={14} value={v.body} onChange={(e) => setV({ ...v, body: e.target.value })} /></Field>
      </div>
    </Modal>
  );
}

/** Article list shared by staff (`base="kb"`) and the portal (`base="portal/kb"`). */
export function KbList({ base, linkPrefix, manage, onEdit }: { base: string; linkPrefix: string; manage?: boolean; onEdit?: (a: KbArticle) => void }) {
  const { t } = useTranslation();
  const label = useEnumLabel();
  const [search, setSearch] = useState('');
  const [productLine, setProductLine] = useState('');
  const debounced = useDebounced(search);
  const q = useQuery({ queryKey: ['kb', base, debounced, productLine], queryFn: () => api.get<KbArticle[]>(base, { q: debounced || undefined, productLine: productLine || undefined }) });
  return (
    <div>
      <div className="mb-4 flex flex-wrap gap-2">
        <Input className="max-w-md" placeholder={t('kb.searchPlaceholder')} value={search} onChange={(e) => setSearch(e.target.value)} />
        <div className="w-48"><EnumSelect group="productLine" codes={ProductLines} placeholder={t('common.all')} value={productLine} onChange={(e) => setProductLine(e.target.value)} /></div>
      </div>
      {q.isLoading ? <LoadingState /> : q.error ? <ErrorState error={q.error} onRetry={() => void q.refetch()} /> : !q.data?.length ? <EmptyState message={t('kb.noArticles')} /> : (
        <ul className="grid grid-cols-1 gap-3 lg:grid-cols-2">
          {q.data.map((a) => (
            <li key={a.id} className="rounded-lg border border-slate-200 bg-white p-4 shadow-sm">
              <div className="flex items-start gap-2">
                <BookOpen className="mt-0.5 h-4 w-4 shrink-0 text-brand-600" />
                <Link to={`${linkPrefix}/${a.id}`} className="font-semibold text-slate-900 hover:text-brand-700">{a.title}</Link>
                {manage && onEdit && <button type="button" className="ml-auto text-slate-400 hover:text-brand-700" aria-label={t('common.edit')} onClick={() => onEdit(a)}><Pencil className="h-4 w-4" /></button>}
              </div>
              <p className="mt-1 line-clamp-3 text-sm text-slate-600">{a.excerpt}</p>
              <div className="mt-2 flex flex-wrap items-center gap-1.5 text-xs text-slate-500">
                {manage && <StatusBadge group="kbStatus" code={a.status} />}
                {manage && <Badge tone={a.isPublic ? 'success' : 'neutral'}>{a.isPublic ? t('kb.public') : t('kb.internal')}</Badge>}
                {a.productLine && <Badge tone="brand">{label('productLine', a.productLine)}</Badge>}
                {a.tags?.split(',').filter(Boolean).map((tag) => <Badge key={tag}>{tag.trim()}</Badge>)}
                <span className="ml-auto inline-flex items-center gap-1"><Eye className="h-3 w-3" />{t('kb.views', { count: a.viewCount })}</span>
              </div>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}

export function KbListPage() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const [editing, setEditing] = useState<KbArticle | null | 'new'>(null);
  const full = useQuery({ queryKey: ['kb', 'one', editing === 'new' ? null : editing?.id], queryFn: () => api.get<KbArticle>(`kb/${(editing as KbArticle).id}`), enabled: !!editing && editing !== 'new' });
  return (
    <div>
      <PageHeader title={t('kb.title')} actions={can(P.KbManage) && <Button icon={<Plus className="h-4 w-4" />} onClick={() => setEditing('new')}>{t('kb.create')}</Button>} />
      <KbList base="kb" linkPrefix="/kb" manage={can(P.KbManage)} onEdit={setEditing} />
      <KbArticleDialog open={editing === 'new' || (!!editing && !!full.data)} onClose={() => setEditing(null)} article={editing === 'new' ? null : full.data ?? null} />
    </div>
  );
}

export function KbArticleView({ base, backTo, manage }: { base: string; backTo: string; manage?: boolean }) {
  const id = Number(useParams().id);
  const { t } = useTranslation();
  const label = useEnumLabel();
  const navigate = useNavigate();
  const q = useQuery({ queryKey: ['kb', base, id], queryFn: () => api.get<KbArticle>(`${base}/${id}`) });
  const [editing, setEditing] = useState(false);
  const [deleting, setDeleting] = useState(false);
  const del = useApiMutation({ fn: () => api.del(`kb/${id}`), invalidate: [['kb']], success: t('common.deleted'), onSuccess: () => navigate(backTo) });
  if (q.isLoading) return <LoadingState />;
  if (q.error || !q.data) return <ErrorState error={q.error} onRetry={() => void q.refetch()} />;
  const a = q.data;
  return (
    <div>
      <PageHeader backTo={backTo} title={a.title} subtitle={<span className="flex flex-wrap items-center gap-2">{a.productLine && label('productLine', a.productLine)} · {formatDate(a.updatedAt ?? a.createdAt)} · {t('kb.views', { count: a.viewCount })}</span>}
        actions={manage && (
          <>
            <Button variant="secondary" icon={<Pencil className="h-4 w-4" />} onClick={() => setEditing(true)}>{t('common.edit')}</Button>
            <Button variant="danger" icon={<Trash2 className="h-4 w-4" />} onClick={() => setDeleting(true)}>{t('common.delete')}</Button>
          </>
        )} />
      <Card><article className="whitespace-pre-wrap text-sm leading-relaxed text-slate-800">{a.body}</article></Card>
      {manage && <KbArticleDialog open={editing} onClose={() => setEditing(false)} article={a} />}
      <ConfirmDialog open={deleting} onClose={() => setDeleting(false)} danger loading={del.isPending} onConfirm={() => del.mutate()} />
    </div>
  );
}

export function KbArticlePage() {
  const { can } = useAuth();
  return <KbArticleView base="kb" backTo="/kb" manage={can(P.KbManage)} />;
}
