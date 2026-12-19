import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { ArrowRight, Link2, Pencil, Plus, Unlink, UserCheck } from 'lucide-react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { formatDateTime } from '@/lib/format';
import { useApiMutation, useListParams, usePaged } from '@/lib/hooks';
import { tx, useEnumLabel } from '@/lib/i18n-helpers';
import { P } from '@/lib/permissions';
import { Button } from '@/components/ui/Button';
import { Card, InfoGrid, PageHeader } from '@/components/ui/Card';
import { DataTable, Pagination } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { Checkbox, EnumSelect, Field, Select } from '@/components/ui/form';
import { ConfirmDialog, Modal } from '@/components/ui/Modal';
import { StatusBadge } from '@/components/ui/Badge';
import { Tabs } from '@/components/ui/Tabs';
import { ErrorState, LoadingState } from '@/components/ui/states';
import { ProductSelect, UserSelect } from '@/components/shared/pickers';
import { BugStatusBadge } from './BugBadges';
import { BugFormDialog, BugTransitionDialog, LinkTicketDialog } from './BugDialogs';
import { BugSeverities, BugStatuses, isTerminalBug, type Bug, type BugHistoryEntry, type BugListItem, type BugTicketLink } from './bugs';

// ------------------------------------------------------------------ list
export function BugsPage() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const navigate = useNavigate();
  const lp = useListParams({ filters: { openOnly: 'true' } });
  const list = usePaged<BugListItem>('bugs', lp.query);
  const [creating, setCreating] = useState(false);
  const f = lp.params.filters;
  return (
    <div>
      <PageHeader title={t('supportX.bugsTitle')} subtitle={t('supportX.bugsSubtitle')}
        actions={can(P.BugsManage) && <Button icon={<Plus className="h-4 w-4" />} onClick={() => setCreating(true)}>{t('supportX.createBug')}</Button>} />
      <Card bodyClassName="p-0">
        <FilterBar search={lp.params.search} onSearch={lp.setSearch} onReset={lp.reset}>
          <FilterItem label={t('common.status')} className="w-44">
            <Select value={f.status ?? ''} onChange={(e) => lp.setFilter('status', e.target.value)} aria-label={t('common.status')}>
              <option value="">{t('common.all')}</option>
              {BugStatuses.map((s) => <option key={s} value={s}>{tx(`supportX.bugStatus.${s}`)}</option>)}
            </Select>
          </FilterItem>
          <FilterItem label={t('supportX.severity')} className="w-36"><EnumSelect group="ticketPriority" codes={BugSeverities} placeholder={t('common.all')} value={f.severity ?? ''} onChange={(e) => lp.setFilter('severity', e.target.value)} /></FilterItem>
          <FilterItem label={t('supportX.product')} className="w-52"><ProductSelect value={f.productId ? Number(f.productId) : null} onChange={(v) => lp.setFilter('productId', v ? String(v) : '')} /></FilterItem>
          <FilterItem label={t('supportX.assignee')} className="w-48"><UserSelect value={f.assigneeUserId ? Number(f.assigneeUserId) : null} onChange={(v) => lp.setFilter('assigneeUserId', v ? String(v) : '')} placeholder={t('common.all')} /></FilterItem>
          <FilterItem label={'\u00a0'} className="w-auto">
            <Checkbox label={t('supportX.openOnly')} checked={f.openOnly === 'true'} onChange={(e) => lp.setFilter('openOnly', e.target.checked ? 'true' : '')} />
          </FilterItem>
        </FilterBar>
        <DataTable<BugListItem> rows={list.data?.items} loading={list.isLoading} fetching={list.isFetching} error={list.error} onRetry={() => void list.refetch()}
          onRowClick={(x) => navigate(`/bugs/${x.id}`)} empty={t('supportX.noBugs')} columns={[
            { key: 'code', header: t('common.code'), render: (x) => <span className="font-mono text-xs">{x.code}</span> },
            { key: 'title', header: t('supportX.title'), render: (x) => <div><div className="font-medium text-slate-900">{x.title}</div><div className="text-xs text-slate-500">{[x.productName, x.moduleName].filter(Boolean).join(' / ') || '—'}</div></div> },
            { key: 'severity', header: t('supportX.severity'), render: (x) => <StatusBadge group="ticketPriority" code={x.severity} /> },
            { key: 'status', header: t('common.status'), render: (x) => <BugStatusBadge status={x.status} /> },
            { key: 'version', header: t('supportX.versions'), render: (x) => <span className="text-xs">{x.affectedVersion ?? '—'} → {x.fixVersion ?? '—'}</span> },
            { key: 'assignee', header: t('supportX.assignee'), render: (x) => x.assigneeName ?? <span className="text-slate-400">{t('common.unassigned')}</span> },
            { key: 'tickets', header: t('supportX.tickets'), align: 'right', render: (x) => t('supportX.ticketCount', { open: x.openTicketCount, total: x.ticketCount }) },
            { key: 'createdAt', header: t('common.createdAt'), render: (x) => <span className="text-xs">{formatDateTime(x.createdAt)}</span> },
          ]} />
        {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
      </Card>
      <BugFormDialog open={creating} onClose={() => setCreating(false)} />
    </div>
  );
}

function historyValue(h: BugHistoryEntry, value: string | null | undefined, label: ReturnType<typeof useEnumLabel>) {
  if (!value) return '—';
  if (h.field === 'Status') return tx(`supportX.bugStatus.${value}`);
  if (h.field === 'Severity') return label('ticketPriority', value);
  return value;
}

// ------------------------------------------------------------------ detail
export function BugDetailPage() {
  const id = Number(useParams().id);
  const { t } = useTranslation();
  const { can } = useAuth();
  const label = useEnumLabel();
  const q = useQuery({ queryKey: ['bugs', id], queryFn: () => api.get<Bug>(`bugs/${id}`) });
  const [tab, setTab] = useState('tickets');
  const [editing, setEditing] = useState(false);
  const [nextStatus, setNextStatus] = useState<string | null>(null);
  const [assignOpen, setAssignOpen] = useState(false);
  const [assignee, setAssignee] = useState<number | null>(null);
  const [linkOpen, setLinkOpen] = useState(false);
  const [unlinking, setUnlinking] = useState<BugTicketLink | null>(null);
  const inv = [['bugs'], ['tickets']];
  const assign = useApiMutation({ fn: () => api.post(`bugs/${id}/assign`, { assigneeUserId: assignee }), invalidate: inv, onSuccess: () => setAssignOpen(false) });
  const unlink = useApiMutation({ fn: (ticketId: number) => api.del(`bugs/${id}/tickets/${ticketId}`), invalidate: inv, onSuccess: () => setUnlinking(null) });
  if (q.isLoading) return <LoadingState />;
  if (q.error || !q.data) return <ErrorState error={q.error} onRetry={() => void q.refetch()} />;
  const b = q.data;
  const manage = can(P.BugsManage);
  const ticketLinks = can(P.TicketsView);
  return (
    <div>
      <PageHeader backTo="/bugs" title={<span className="flex flex-wrap items-center gap-2">{b.title}<BugStatusBadge status={b.status} /><StatusBadge group="ticketPriority" code={b.severity} /></span>}
        subtitle={<span className="font-mono">{b.code}{b.productName ? ` · ${b.productName}` : ''}</span>}
        actions={manage && (
          <>
            <Button variant="secondary" icon={<Pencil className="h-4 w-4" />} onClick={() => setEditing(true)}>{t('common.edit')}</Button>
            <Button variant="secondary" icon={<UserCheck className="h-4 w-4" />} onClick={() => { setAssignee(b.assigneeUserId ?? null); setAssignOpen(true); }}>{t('supportX.assign')}</Button>
            {!isTerminalBug(b.status) && <Button variant="secondary" icon={<Link2 className="h-4 w-4" />} onClick={() => setLinkOpen(true)}>{t('supportX.linkTicket')}</Button>}
          </>
        )} />
      {manage && b.nextStatuses.length > 0 && (
        <div className="mb-4 flex flex-wrap items-center gap-2 rounded-lg border border-slate-200 bg-white p-3" data-testid="bug-transitions">
          <span className="text-sm text-slate-600">{t('supportX.changeStatus')}:</span>
          {b.nextStatuses.map((s) => (
            <Button key={s} size="sm" variant={s === 'FIXED' || s === 'VERIFIED' || s === 'CLOSED' ? 'primary' : 'secondary'} icon={<ArrowRight className="h-3.5 w-3.5" />}
              onClick={() => setNextStatus(s)}>{tx(`supportX.bugStatus.${s}`)}</Button>
          ))}
        </div>
      )}
      <div className="grid grid-cols-1 gap-4 xl:grid-cols-3">
        <div className="space-y-4 xl:col-span-2">
          <Card title={t('supportX.description')}><p className="whitespace-pre-wrap text-sm text-slate-800">{b.description}</p></Card>
          {b.stepsToReproduce && <Card title={t('supportX.steps')}><p className="whitespace-pre-wrap text-sm text-slate-800">{b.stepsToReproduce}</p></Card>}
          <Tabs active={tab} onChange={setTab} tabs={[
            { key: 'tickets', label: t('supportX.linkedTickets'), count: b.tickets.length },
            { key: 'history', label: t('supportX.history'), count: b.history.length },
          ]} />
          {tab === 'tickets' && (
            <DataTable<BugTicketLink> rows={b.tickets} rowKey={(x) => x.ticketId} empty={t('supportX.noLinkedTickets')} columns={[
              { key: 'code', header: t('common.code'), render: (x) => (ticketLinks ? <Link className="font-mono text-xs text-brand-700 hover:underline" to={`/tickets/${x.ticketId}`}>{x.ticketCode}</Link> : <span className="font-mono text-xs">{x.ticketCode}</span>) },
              { key: 'title', header: t('supportX.ticket'), render: (x) => <div><div>{x.ticketTitle}</div><div className="text-xs text-slate-500">{x.customerName}</div></div> },
              { key: 'status', header: t('common.status'), render: (x) => <StatusBadge group="ticketStatus" code={x.ticketStatus} /> },
              { key: 'priority', header: t('supportX.priority'), render: (x) => <StatusBadge group="ticketPriority" code={x.ticketPriority} /> },
              { key: 'assignee', header: t('supportX.assignee'), render: (x) => x.ticketAssigneeName ?? '—' },
              { key: 'linked', header: t('supportX.linkedAt'), render: (x) => <span className="text-xs">{formatDateTime(x.linkedAt)}{x.linkedByName ? ` · ${x.linkedByName}` : ''}</span> },
              ...(manage ? [{ key: 'actions', header: '', align: 'right' as const, render: (x: BugTicketLink) => (
                <Button size="sm" variant="ghost" icon={<Unlink className="h-3.5 w-3.5" />} onClick={(e) => { e.stopPropagation(); setUnlinking(x); }}>{t('supportX.unlink')}</Button>
              ) }] : []),
            ]} />
          )}
          {tab === 'history' && (
            <DataTable<BugHistoryEntry> rows={b.history} columns={[
              { key: 'changedAt', header: t('common.date'), render: (h) => formatDateTime(h.changedAt) },
              { key: 'field', header: t('supportX.field'), render: (h) => tx(`supportX.historyField.${h.field}`, { defaultValue: h.field }) },
              { key: 'oldValue', header: t('supportX.oldValue'), render: (h) => historyValue(h, h.oldValue, label) },
              { key: 'newValue', header: t('supportX.newValue'), render: (h) => historyValue(h, h.newValue, label) },
              { key: 'note', header: t('supportX.note'), render: (h) => h.note ?? '' },
              { key: 'changedByName', header: t('supportX.changedBy'), render: (h) => h.changedByName ?? '—' },
            ]} />
          )}
        </div>
        <div className="space-y-4">
          <Card title={t('common.details')}>
            <InfoGrid cols={1} items={[
              { label: t('supportX.product'), value: [b.productName, b.moduleName].filter(Boolean).join(' / ') || '—' },
              { label: t('supportX.affectedVersion'), value: b.affectedVersion ?? '—' },
              { label: t('supportX.fixVersion'), value: b.fixVersion ?? '—' },
              { label: t('supportX.assignee'), value: b.assigneeName ?? t('common.unassigned') },
              { label: t('supportX.duplicateOf'), value: b.duplicateOfBugId ? <Link className="text-brand-700 hover:underline" to={`/bugs/${b.duplicateOfBugId}`}>{b.duplicateOfCode}</Link> : '—' },
              { label: t('supportX.resolutionNote'), value: b.resolutionNote ?? '—' },
              { label: t('supportX.fixedAt'), value: formatDateTime(b.fixedAt) },
              { label: t('supportX.verifiedAt'), value: formatDateTime(b.verifiedAt) },
              { label: t('supportX.closedAt'), value: formatDateTime(b.closedAt) },
              { label: t('supportX.createdBy'), value: `${b.createdByName ?? '—'} · ${formatDateTime(b.createdAt)}` },
            ]} />
          </Card>
        </div>
      </div>
      <BugFormDialog open={editing} onClose={() => setEditing(false)} bug={b} />
      <BugTransitionDialog bug={b} to={nextStatus} onClose={() => setNextStatus(null)} />
      <LinkTicketDialog bugId={b.id} open={linkOpen} onClose={() => setLinkOpen(false)} />
      <Modal open={assignOpen} onClose={() => setAssignOpen(false)} size="sm" title={t('supportX.assign')}
        footer={<><Button variant="secondary" onClick={() => setAssignOpen(false)}>{t('common.cancel')}</Button><Button disabled={!assignee} loading={assign.isPending} onClick={() => assign.mutate()}>{t('common.save')}</Button></>}>
        <Field label={t('supportX.assignee')}><UserSelect value={assignee} onChange={setAssignee} /></Field>
      </Modal>
      <ConfirmDialog open={!!unlinking} onClose={() => setUnlinking(null)} danger loading={unlink.isPending} title={t('supportX.unlink')}
        message={t('supportX.unlinkConfirm', { ticket: unlinking?.ticketCode ?? '' })} onConfirm={() => unlinking && unlink.mutate(unlinking.ticketId)} />
    </div>
  );
}
