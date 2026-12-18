import { useState, type ReactNode } from 'react';
import { useQuery } from '@tanstack/react-query';
import { AlertTriangle, Ban, CheckCircle2, Coins, Pause, Pencil, Play, Plus, Send, ShieldCheck, Trash2, Undo2, Users } from 'lucide-react';
import { Bar, BarChart, CartesianGrid, Legend, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts';
import { useNavigate, useParams } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import type { TFunction } from 'i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { linkClicks, parseTrackingWarning, pct, type TrackingWarning } from '@/lib/campaigns';
import { CampaignChannels, CampaignStatuses, RecipientStatuses } from '@/lib/codes';
import { formatDateTime, formatMoney, formatNumber, fromDateTimeInput } from '@/lib/format';
import { useApiMutation, useListParams, usePaged } from '@/lib/hooks';
import { enumLabel, useEnumLabel } from '@/lib/i18n-helpers';
import { P } from '@/lib/permissions';
import type { AudienceBuildResult, Campaign, CampaignListItem, CampaignRecipient, CampaignStats, ReasonCount } from '@/types/marketing';
import { Button } from '@/components/ui/Button';
import { Card, InfoGrid, PageHeader } from '@/components/ui/Card';
import { DataTable, Pagination } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { EnumSelect, Field, Input, Select, Textarea } from '@/components/ui/form';
import { ConfirmDialog, Modal, PromptDialog } from '@/components/ui/Modal';
import { Badge, StatusBadge } from '@/components/ui/Badge';
import { Tabs } from '@/components/ui/Tabs';
import { EmptyState, ErrorState, LoadingState } from '@/components/ui/states';
import { UserSelect } from '@/components/shared/pickers';
import { CHART_COLORS } from '@/pages/dashboard/DashboardRenderer';
import { CampaignFormDialog } from './CampaignForm';
import { AskAiButton } from '@/components/ai/AskAiButton';

// ------------------------------------------------------------------ list
export function CampaignsPage() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const navigate = useNavigate();
  const label = useEnumLabel();
  const lp = useListParams();
  const list = usePaged<CampaignListItem>('marketing/campaigns', lp.query);
  const [creating, setCreating] = useState(false);
  const f = lp.params.filters;
  return (
    <div>
      <PageHeader title={t('marketing.campaignsTitle')} actions={can(P.CampaignsManage) && <Button icon={<Plus className="h-4 w-4" />} onClick={() => setCreating(true)}>{t('marketing.createCampaign')}</Button>} />
      <Card bodyClassName="p-0">
        <FilterBar search={lp.params.search} onSearch={lp.setSearch} onReset={lp.reset}>
          <FilterItem label={t('common.status')}><EnumSelect group="campaignStatus" codes={CampaignStatuses} placeholder={t('common.all')} value={f.status ?? ''} onChange={(e) => lp.setFilter('status', e.target.value)} /></FilterItem>
          <FilterItem label={t('marketing.channel')} className="w-32"><EnumSelect group="channel" codes={CampaignChannels} placeholder={t('common.all')} value={f.channel ?? ''} onChange={(e) => lp.setFilter('channel', e.target.value)} /></FilterItem>
          <FilterItem label={t('marketing.owner')} className="w-48"><UserSelect value={f.ownerUserId ? Number(f.ownerUserId) : null} onChange={(v) => lp.setFilter('ownerUserId', v ? String(v) : '')} placeholder={t('common.all')} /></FilterItem>
        </FilterBar>
        <DataTable<CampaignListItem> rows={list.data?.items} loading={list.isLoading} fetching={list.isFetching} error={list.error} onRetry={() => void list.refetch()}
          onRowClick={(c) => navigate(`/marketing/campaigns/${c.id}`)} columns={[
            { key: 'code', header: t('common.code'), render: (c) => <span className="font-mono text-xs">{c.code}</span> },
            { key: 'name', header: t('marketing.name'), render: (c) => <div><div className="font-medium text-slate-900">{c.name}</div><div className="text-xs text-slate-500">{c.templateName}{c.segmentName ? ` · ${c.segmentName}` : ''}</div></div> },
            { key: 'channel', header: t('marketing.channel'), render: (c) => label('channel', c.channel) },
            { key: 'status', header: t('common.status'), render: (c) => (
              <div className="flex flex-wrap gap-1"><StatusBadge group="campaignStatus" code={c.status} />{c.approvalRequired && !c.approvedAt && c.status === 'DRAFT' && <Badge tone="warning">{t('marketing.approve')}</Badge>}</div>
            ) },
            { key: 'audience', header: t('marketing.audience'), align: 'right', render: (c) => formatNumber(c.audienceCount) },
            { key: 'sent', header: t('marketing.sent'), align: 'right', render: (c) => formatNumber(c.sentCount) },
            { key: 'scheduledAt', header: t('marketing.scheduledAt'), render: (c) => formatDateTime(c.scheduledAt) },
            { key: 'owner', header: t('marketing.owner'), render: (c) => c.ownerName ?? '—' },
          ]} />
        {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
      </Card>
      <CampaignFormDialog open={creating} onClose={() => setCreating(false)} />
    </div>
  );
}

// ------------------------------------------------------------------ helpers
function ReasonList({ items }: { items: ReasonCount[] }) {
  const label = useEnumLabel();
  if (!items.length) return <span className="text-slate-400">—</span>;
  return <div className="flex flex-wrap gap-1">{items.map((x) => <Badge key={x.reason} tone="warning">{label('skipReason', x.reason)}: {formatNumber(x.count)}</Badge>)}</div>;
}

function trackingWarningText(p: TrackingWarning, t: TFunction): string {
  switch (p.kind) {
    case 'undefinedLink': return t('marketing.warnUndefinedLink', { key: p.key, placeholder: `{{link.${p.key}}}` });
    case 'unusedLink': return t('marketing.warnUnusedLink', { key: p.key, placeholder: `{{link.${p.key}}}` });
    case 'noPixel': return t('marketing.warnNoPixel', { placeholder: '<img src="{{openPixelUrl}}">' });
    case 'untrackableHref': return t('marketing.warnUntrackableHref', { href: p.href });
    case 'untrackedLinks': return t('marketing.warnUntrackedLinks', { count: p.count });
    case 'smsUrl': return t('marketing.warnSmsUrl', { placeholder: '{{link.<key>}}' });
    default: return p.text;
  }
}

function TrackingWarnings({ warnings }: { warnings: string[] }) {
  const { t } = useTranslation();
  if (!warnings.length) return null;
  return (
    <div className="mb-4 rounded-lg border-2 border-amber-300 bg-amber-50 p-3" role="alert" data-testid="tracking-warnings">
      <div className="mb-1 flex items-center gap-2 font-semibold text-amber-900"><AlertTriangle className="h-5 w-5" />{t('marketing.trackingWarnings')}</div>
      <ul className="list-disc space-y-0.5 pl-6 text-sm text-amber-900">
        {warnings.map((w, i) => {
          return <li key={i}>{trackingWarningText(parseTrackingWarning(w), t)}</li>;
        })}
      </ul>
    </div>
  );
}

function Kpi({ label, value, sub }: { label: string; value: ReactNode; sub?: ReactNode }) {
  return (
    <div className="rounded-xl border border-slate-200 bg-white p-4 shadow-sm">
      <div className="text-xs font-medium uppercase tracking-wide text-slate-500">{label}</div>
      <div className="mt-1 text-2xl font-semibold tabular-nums text-slate-900">{value}</div>
      {sub && <div className="mt-0.5 text-xs text-slate-500">{sub}</div>}
    </div>
  );
}

function ScheduleDialog({ open, onClose, campaign }: { open: boolean; onClose: () => void; campaign: Campaign }) {
  const { t } = useTranslation();
  const [mode, setMode] = useState<'now' | 'later'>('now');
  const [at, setAt] = useState('');
  const sendAt = mode === 'later' ? fromDateTimeInput(at) : null;
  const save = useApiMutation({ fn: () => api.post(`marketing/campaigns/${campaign.id}/schedule`, { sendAt }), invalidate: [['marketing', 'campaigns']], onSuccess: onClose });
  const invalid = mode === 'later' && (!sendAt || new Date(sendAt).getTime() < Date.now());
  return (
    <Modal open={open} onClose={onClose} size="sm" title={t('marketing.schedule')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button icon={<Send className="h-4 w-4" />} disabled={invalid} loading={save.isPending} onClick={() => save.mutate()}>{t('common.confirm')}</Button></>}>
      <div className="space-y-3">
        <p className="text-sm text-slate-700">{t('marketing.scheduleConfirm', { count: campaign.audience.count })}</p>
        <label className="flex items-center gap-2 text-sm"><input type="radio" checked={mode === 'now'} onChange={() => setMode('now')} />{t('marketing.sendNow')}</label>
        <label className="flex items-center gap-2 text-sm"><input type="radio" checked={mode === 'later'} onChange={() => setMode('later')} />{t('marketing.sendAt')}</label>
        {mode === 'later' && <Input type="datetime-local" value={at} onChange={(e) => setAt(e.target.value)} />}
      </div>
    </Modal>
  );
}

function AudienceResultDialog({ result, onClose }: { result: AudienceBuildResult | null; onClose: () => void }) {
  const { t } = useTranslation();
  return (
    <Modal open={!!result} onClose={onClose} size="sm" title={t('marketing.audience')} footer={<Button onClick={onClose}>{t('common.close')}</Button>}>
      {result && (
        <div className="space-y-3" data-testid="audience-result">
          <InfoGrid cols={2} items={[
            { label: t('marketing.matched'), value: formatNumber(result.matched) },
            { label: t('marketing.audienceCount'), value: <b>{formatNumber(result.audienceCount)}</b> },
            { label: t('marketing.excluded'), value: <ReasonList items={result.excluded} />, full: true },
            ...(result.variants.length ? [{ label: t('marketing.byVariant'), value: result.variants.map((v) => `${v.key}: ${formatNumber(v.count)}`).join(' · '), full: true }] : []),
          ]} />
          {result.approvalRequired && <p className="rounded bg-amber-50 p-2 text-sm text-amber-800">{t('marketing.approvalRequired', { threshold: result.approvalThreshold })}</p>}
        </div>
      )}
    </Modal>
  );
}

// ------------------------------------------------------------------ recipients
function RecipientsTab({ campaign }: { campaign: Campaign }) {
  const { t } = useTranslation();
  const label = useEnumLabel();
  const lp = useListParams({ sortDesc: false });
  const list = usePaged<CampaignRecipient>(`marketing/campaigns/${campaign.id}/recipients`, lp.query);
  const f = lp.params.filters;
  return (
    <Card bodyClassName="p-0">
      <FilterBar search={lp.params.search} onSearch={lp.setSearch} onReset={lp.reset}>
        <FilterItem label={t('common.status')}><EnumSelect group="recipientStatus" codes={RecipientStatuses} placeholder={t('common.all')} value={f.status ?? ''} onChange={(e) => lp.setFilter('status', e.target.value)} /></FilterItem>
        {campaign.variants.length > 0 && (
          <FilterItem label={t('marketing.variant')} className="w-28">
            <Select value={f.variant ?? ''} onChange={(e) => lp.setFilter('variant', e.target.value)}><option value="">{t('common.all')}</option>{campaign.variants.map((v) => <option key={v.key} value={v.key}>{v.key}</option>)}</Select>
          </FilterItem>
        )}
      </FilterBar>
      <DataTable<CampaignRecipient> rows={list.data?.items} loading={list.isLoading} fetching={list.isFetching} error={list.error} onRetry={() => void list.refetch()} columns={[
        { key: 'recipient', header: t('marketing.recipient'), render: (r) => <div><div className="font-medium">{r.fullName ?? '—'}</div><div className="font-mono text-xs text-slate-500">{r.recipient}</div></div> },
        { key: 'entity', header: t('marketing.entityType'), render: (r) => label('segmentEntity', r.entityType) },
        { key: 'variantKey', header: t('marketing.variant'), render: (r) => r.variantKey ?? '—' },
        { key: 'status', header: t('common.status'), render: (r) => <StatusBadge group="recipientStatus" code={r.status} /> },
        { key: 'skipReason', header: t('marketing.skipReason'), render: (r) => (r.skipReason ? label('skipReason', r.skipReason) : r.error ? <span className="text-xs text-red-600">{r.error}</span> : '—') },
        { key: 'sentAt', header: t('marketing.sentAt'), render: (r) => formatDateTime(r.sentAt) },
        { key: 'opens', header: t('marketing.opens'), align: 'right', render: (r) => r.openCount },
        { key: 'clicks', header: t('marketing.clicks'), align: 'right', render: (r) => r.clickCount },
      ]} />
      {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
    </Card>
  );
}

// ------------------------------------------------------------------ stats
function StatsTab({ id, live }: { id: number; live: boolean }) {
  const { t } = useTranslation();
  const label = useEnumLabel();
  const q = useQuery({ queryKey: ['marketing', 'campaigns', id, 'stats'], queryFn: () => api.get<CampaignStats>(`marketing/campaigns/${id}/stats`), refetchInterval: live ? 15_000 : false });
  if (q.isLoading) return <LoadingState />;
  if (q.error || !q.data) return <ErrorState error={q.error} onRetry={() => void q.refetch()} />;
  const s = q.data;
  const money = (v: number | null | undefined) => (v == null ? '—' : formatMoney(v, s.currency ?? 'VND'));
  const funnel = [
    { name: t('marketing.audience'), value: s.audience }, { name: t('marketing.sent'), value: s.sent }, { name: t('marketing.uniqueOpens'), value: s.uniqueOpens },
    { name: t('marketing.uniqueClicks'), value: s.uniqueClicks }, { name: t('marketing.leadsCreated'), value: s.leadsCreated }, { name: t('marketing.leadsConverted'), value: s.leadsConverted },
  ];
  const skipped = s.skippedByReason.map((x) => ({ name: label('skipReason', x.reason), value: x.count }));
  const variants = s.variants.map((v) => ({ key: v.key, [t('marketing.openRate')]: v.sent ? Math.round((v.uniqueOpens / v.sent) * 1000) / 10 : 0, [t('marketing.ctr')]: v.sent ? Math.round((v.uniqueClicks / v.sent) * 1000) / 10 : 0 }));
  return (
    <div className="space-y-4" data-testid="campaign-stats">
      <div className="grid grid-cols-2 gap-3 md:grid-cols-4 xl:grid-cols-6">
        <Kpi label={t('marketing.audience')} value={formatNumber(s.audience)} sub={`${t('marketing.queued')}: ${formatNumber(s.queued)}`} />
        <Kpi label={t('marketing.sent')} value={formatNumber(s.sent)} sub={`${t('marketing.skipped')}: ${formatNumber(s.skipped)} · ${t('marketing.failed')}: ${formatNumber(s.failed)}`} />
        <Kpi label={t('marketing.openRate')} value={pct(s.openRate)} sub={`${formatNumber(s.uniqueOpens)} / ${formatNumber(s.totalOpens)}`} />
        <Kpi label={t('marketing.ctr')} value={pct(s.ctr)} sub={`${t('marketing.clickToOpen')}: ${pct(s.clickToOpenRate)}`} />
        <Kpi label={t('marketing.unsubscribes')} value={formatNumber(s.unsubscribes)} sub={pct(s.unsubscribeRate)} />
        <Kpi label={t('marketing.leadsCreated')} value={formatNumber(s.leadsCreated)} sub={`${t('marketing.leadsConverted')}: ${formatNumber(s.leadsConverted)} (${pct(s.conversionRate)}) · ${t('marketing.returningLeads')}: ${formatNumber(s.returningLeads)}`} />
        <Kpi label={t('marketing.totalCost')} value={money(s.totalCost)} sub={`${t('marketing.actualCost')}: ${money(s.actualCost)} · ${t('marketing.messageCost')}: ${money(s.messageCost)}`} />
        <Kpi label={t('marketing.costPerLead')} value={money(s.costPerLead)} />
        <Kpi label={t('marketing.budgetUsed')} value={s.budgetUsedPercent == null ? '—' : `${formatNumber(Math.round(s.budgetUsedPercent * 10) / 10)}%`} sub={`${t('marketing.budget')}: ${money(s.budget)}`} />
      </div>
      <div className="grid grid-cols-1 gap-4 xl:grid-cols-2">
        <Card title={t('marketing.funnel')}>
          <div className="h-64">
            <ResponsiveContainer width="100%" height="100%">
              <BarChart data={funnel}>
                <CartesianGrid strokeDasharray="3 3" stroke="#e2e8f0" />
                <XAxis dataKey="name" tick={{ fontSize: 11 }} interval={0} />
                <YAxis allowDecimals={false} tick={{ fontSize: 11 }} />
                <Tooltip formatter={(v: number) => formatNumber(v)} />
                <Bar dataKey="value" fill={CHART_COLORS[0]} radius={[4, 4, 0, 0]} />
              </BarChart>
            </ResponsiveContainer>
          </div>
        </Card>
        <Card title={t('marketing.skippedByReason')}>
          {skipped.length === 0 ? <EmptyState /> : (
            <div className="h-64">
              <ResponsiveContainer width="100%" height="100%">
                <BarChart data={skipped} layout="vertical" margin={{ left: 20 }}>
                  <CartesianGrid strokeDasharray="3 3" stroke="#e2e8f0" />
                  <XAxis type="number" allowDecimals={false} tick={{ fontSize: 11 }} />
                  <YAxis type="category" dataKey="name" width={150} tick={{ fontSize: 11 }} />
                  <Tooltip formatter={(v: number) => formatNumber(v)} />
                  <Bar dataKey="value" fill={CHART_COLORS[1]} radius={[0, 4, 4, 0]} />
                </BarChart>
              </ResponsiveContainer>
            </div>
          )}
          <div className="mt-2 text-xs text-slate-500">{t('marketing.excludedFromAudience')}: <ReasonList items={s.excludedFromAudience} /></div>
        </Card>
        {s.variants.length > 0 && (
          <Card title={t('marketing.byVariant')}>
            <div className="h-56">
              <ResponsiveContainer width="100%" height="100%">
                <BarChart data={variants}>
                  <CartesianGrid strokeDasharray="3 3" stroke="#e2e8f0" />
                  <XAxis dataKey="key" />
                  <YAxis unit="%" tick={{ fontSize: 11 }} />
                  <Tooltip formatter={(v: number) => `${formatNumber(v)}%`} />
                  <Legend />
                  <Bar dataKey={t('marketing.openRate')} fill={CHART_COLORS[0]} />
                  <Bar dataKey={t('marketing.ctr')} fill={CHART_COLORS[1]} />
                </BarChart>
              </ResponsiveContainer>
            </div>
            <DataTable rows={s.variants} rowKey={(v) => v.key} columns={[
              { key: 'key', header: t('marketing.variant') },
              { key: 'subject', header: t('marketing.subject') },
              { key: 'splitPercent', header: t('marketing.split'), align: 'right', render: (v) => `${v.splitPercent}%` },
              { key: 'audience', header: t('marketing.audience'), align: 'right', render: (v) => formatNumber(v.audience) },
              { key: 'sent', header: t('marketing.sent'), align: 'right', render: (v) => formatNumber(v.sent) },
              { key: 'uniqueOpens', header: t('marketing.uniqueOpens'), align: 'right', render: (v) => `${formatNumber(v.uniqueOpens)} (${pct(v.sent ? v.uniqueOpens / v.sent : null)})` },
              { key: 'uniqueClicks', header: t('marketing.uniqueClicks'), align: 'right', render: (v) => `${formatNumber(v.uniqueClicks)} (${pct(v.sent ? v.uniqueClicks / v.sent : null)})` },
            ]} />
          </Card>
        )}
        <Card title={t('marketing.byLink')} bodyClassName="p-0">
          <DataTable rows={s.links} rowKey={(l) => l.key} columns={[
            { key: 'key', header: t('marketing.linkKey'), render: (l) => (l.isAuto
              ? <span data-testid="link-auto"><Badge tone="info">{t('marketing.autoBadge')}</Badge></span>
              : <span className="font-mono text-xs">{l.key}</span>) },
            { key: 'url', header: t('marketing.url'), render: (l) => <span className="break-all text-xs">{l.url}</span> },
            { key: 'uniqueClicks', header: t('marketing.uniqueClicks'), align: 'right', render: (l) => formatNumber(l.uniqueClicks) },
            { key: 'totalClicks', header: t('marketing.totalClicks'), align: 'right', render: (l) => formatNumber(l.totalClicks) },
          ]} />
        </Card>
      </div>
    </div>
  );
}

/** Links registered by automatic tracking, with clicks from the stats when the campaign has any. */
function AutoLinks({ campaign }: { campaign: Campaign }) {
  const { t } = useTranslation();
  const links = campaign.autoLinks ?? [];
  const stats = useQuery({
    queryKey: ['marketing', 'campaigns', campaign.id, 'stats'], queryFn: () => api.get<CampaignStats>(`marketing/campaigns/${campaign.id}/stats`),
    enabled: links.length > 0,
  });
  return (
    <div className="mt-4" data-testid="auto-links">
      <h3 className="mb-0.5 flex items-center gap-2 text-sm font-semibold">{t('marketing.autoLinks')}<Badge tone="info">{t('marketing.autoBadge')}</Badge></h3>
      <p className="mb-1 text-xs text-slate-500">{t('marketing.autoLinksHint')}</p>
      {links.length === 0 ? <p className="text-sm text-slate-500">{t('marketing.noAutoLinks')}</p> : (
        <>
          {stats.error && <ErrorState error={stats.error} onRetry={() => void stats.refetch()} />}
          <DataTable rows={links} rowKey={(l) => l.key} columns={[
            { key: 'url', header: t('marketing.url'), render: (l) => <span className="break-all text-xs">{l.url}</span> },
            { key: 'targetUrl', header: t('marketing.targetUrl'), render: (l) => <span className="break-all text-xs text-slate-500">{l.targetUrl && l.targetUrl !== l.url ? l.targetUrl : '—'}</span> },
            { key: 'uniqueClicks', header: t('marketing.uniqueClicks'), align: 'right', render: (l) => (stats.isLoading ? '…' : formatNumber(linkClicks(stats.data, l.key)?.uniqueClicks ?? 0)) },
            { key: 'totalClicks', header: t('marketing.totalClicks'), align: 'right', render: (l) => (stats.isLoading ? '…' : formatNumber(linkClicks(stats.data, l.key)?.totalClicks ?? 0)) },
          ]} />
        </>
      )}
    </div>
  );
}

// ------------------------------------------------------------------ detail
export function CampaignDetailPage() {
  const id = Number(useParams().id);
  const { t } = useTranslation();
  const { can } = useAuth();
  const label = useEnumLabel();
  const navigate = useNavigate();
  const q = useQuery({
    queryKey: ['marketing', 'campaigns', id], queryFn: () => api.get<Campaign>(`marketing/campaigns/${id}`),
    refetchInterval: (query) => (query.state.data?.status === 'SENDING' ? 15_000 : false),
  });
  const [tab, setTab] = useState('overview');
  const [editing, setEditing] = useState(false);
  const [audience, setAudience] = useState<AudienceBuildResult | null>(null);
  const [approveOpen, setApproveOpen] = useState(false);
  const [approveNote, setApproveNote] = useState('');
  const [scheduleOpen, setScheduleOpen] = useState(false);
  const [pauseOpen, setPauseOpen] = useState(false);
  const [cancelOpen, setCancelOpen] = useState(false);
  const [costOpen, setCostOpen] = useState(false);
  const [deleteOpen, setDeleteOpen] = useState(false);
  const inv = [['marketing', 'campaigns'], ['marketing/campaigns']];
  const base = `marketing/campaigns/${id}`;
  const build = useApiMutation({ fn: () => api.post<AudienceBuildResult>(`${base}/audience`), invalidate: inv, success: false, onSuccess: setAudience });
  const approve = useApiMutation({ fn: () => api.post(`${base}/approve`, { note: approveNote || null }), invalidate: inv, onSuccess: () => setApproveOpen(false) });
  const simple = useApiMutation({ fn: (action: 'unschedule' | 'resume') => api.post(`${base}/${action}`), invalidate: inv });
  const pause = useApiMutation({ fn: (reason: string) => api.post(`${base}/pause`, { reason: reason || null }), invalidate: inv, onSuccess: () => setPauseOpen(false) });
  const cancel = useApiMutation({ fn: (reason: string) => api.post(`${base}/cancel`, { reason }), invalidate: inv, onSuccess: () => setCancelOpen(false) });
  const cost = useApiMutation({ fn: (v: string) => api.put(`${base}/cost`, { actualCost: Number(v) }), invalidate: inv, onSuccess: () => setCostOpen(false) });
  const del = useApiMutation({ fn: () => api.del(base), invalidate: inv, success: t('common.deleted'), onSuccess: () => navigate('/marketing/campaigns') });

  if (q.isLoading) return <LoadingState />;
  if (q.error || !q.data) return <ErrorState error={q.error} onRetry={() => void q.refetch()} />;
  const c = q.data;
  const manage = can(P.CampaignsManage);
  const has = (a: string) => c.allowedActions.includes(a);
  const awaitingApproval = c.status === 'DRAFT' && c.approval.required && !c.approval.approvedAt && c.audience.builtAt;
  const total = c.audience.count || 0;
  const done = c.audience.byStatus.sent + c.audience.byStatus.skipped + c.audience.byStatus.failed;

  return (
    <div>
      <PageHeader backTo="/marketing/campaigns"
        title={<span className="flex flex-wrap items-center gap-2">{c.name}<StatusBadge group="campaignStatus" code={c.status} /><Badge tone="brand">{label('channel', c.channel)}</Badge></span>}
        subtitle={<span className="font-mono">{c.code}</span>}
        actions={
          <>
            <AskAiButton entityType="CAMPAIGN" id={c.id} label={c.code} />
            {manage && has('update') && <Button variant="secondary" icon={<Pencil className="h-4 w-4" />} onClick={() => setEditing(true)}>{t('common.edit')}</Button>}
            {manage && has('build_audience') && <Button variant="secondary" icon={<Users className="h-4 w-4" />} loading={build.isPending} onClick={() => build.mutate()}>{c.audience.builtAt ? t('marketing.rebuildAudience') : t('marketing.buildAudience')}</Button>}
            {has('approve') && can(P.CampaignsApprove) && <Button icon={<ShieldCheck className="h-4 w-4" />} onClick={() => { setApproveNote(''); setApproveOpen(true); }}>{t('marketing.approve')}</Button>}
            {manage && has('schedule') && <Button icon={<Send className="h-4 w-4" />} onClick={() => setScheduleOpen(true)}>{t('marketing.schedule')}</Button>}
            {manage && has('unschedule') && <Button variant="secondary" icon={<Undo2 className="h-4 w-4" />} loading={simple.isPending} onClick={() => simple.mutate('unschedule')}>{t('marketing.unschedule')}</Button>}
            {manage && has('pause') && <Button variant="secondary" icon={<Pause className="h-4 w-4" />} onClick={() => setPauseOpen(true)}>{t('marketing.pause')}</Button>}
            {manage && has('resume') && <Button icon={<Play className="h-4 w-4" />} loading={simple.isPending} onClick={() => simple.mutate('resume')}>{t('marketing.resume')}</Button>}
            {manage && has('update_cost') && <Button variant="secondary" icon={<Coins className="h-4 w-4" />} onClick={() => setCostOpen(true)}>{t('marketing.updateCost')}</Button>}
            {manage && has('cancel') && <Button variant="danger" icon={<Ban className="h-4 w-4" />} onClick={() => setCancelOpen(true)}>{t('marketing.cancel')}</Button>}
            {manage && has('delete') && <Button variant="ghost" icon={<Trash2 className="h-4 w-4 text-red-500" />} aria-label={t('common.delete')} onClick={() => setDeleteOpen(true)} />}
          </>
        } />

      <TrackingWarnings warnings={c.trackingWarnings} />
      {!c.template.isUsable && <div className="mb-4 rounded-lg border border-red-200 bg-red-50 p-3 text-sm text-red-700" role="alert">{t('marketing.templateUnusable')}</div>}
      {c.approval.required && (
        <div className={`mb-4 flex flex-wrap items-center gap-2 rounded-lg border p-3 text-sm ${c.approval.approvedAt ? 'border-emerald-200 bg-emerald-50 text-emerald-800' : 'border-amber-200 bg-amber-50 text-amber-900'}`} data-testid="approval-banner">
          {c.approval.approvedAt ? <CheckCircle2 className="h-4 w-4" /> : <ShieldCheck className="h-4 w-4" />}
          <span>{t('marketing.approvalRequired', { threshold: c.approval.threshold })}</span>
          {c.approval.approvedAt ? <b>{t('marketing.approvedBy', { name: c.approval.approvedByName ?? '—', at: formatDateTime(c.approval.approvedAt) })}</b>
            : awaitingApproval && <b>{can(P.CampaignsApprove) ? t('marketing.awaitingApproval') : t('marketing.noApprovePermission')}</b>}
          {c.approval.note && <span className="italic">“{c.approval.note}”</span>}
        </div>
      )}
      {c.status === 'PAUSED' && c.pauseReason && <div className="mb-4 rounded-lg bg-amber-50 p-3 text-sm text-amber-900">{t('marketing.pausedReason', { reason: label('skipReason', c.pauseReason) })}</div>}
      {c.status === 'CANCELLED' && c.cancelReason && <div className="mb-4 rounded-lg bg-slate-100 p-3 text-sm text-slate-700">{t('marketing.cancelReason')}: {c.cancelReason}</div>}

      <Tabs active={tab} onChange={setTab} tabs={[
        { key: 'overview', label: t('marketing.tabOverview') },
        { key: 'recipients', label: t('marketing.tabAudience'), count: c.audience.count || undefined },
        { key: 'stats', label: t('marketing.tabStats') },
      ]} />
      <div className="mt-4">
        {tab === 'overview' && (
          <div className="grid grid-cols-1 gap-4 xl:grid-cols-3">
            <Card title={t('marketing.tabOverview')} className="xl:col-span-2">
              <InfoGrid items={[
                { label: t('marketing.template'), value: `${c.template.name} (${c.template.code} · ${enumLabel('language', c.template.language)})` },
                { label: t('marketing.segment'), value: c.segment ? <a className="text-brand-700 hover:underline" href={`/marketing/segments/${c.segment.id}`} onClick={(e) => { e.preventDefault(); navigate(`/marketing/segments/${c.segment!.id}`); }}>{c.segment.name}</a> : '—' },
                { label: t('marketing.language'), value: enumLabel('language', c.language) },
                { label: t('marketing.throttle'), value: formatNumber(c.throttlePerMinute) },
                ...(c.channel === 'EMAIL' ? [{ label: t('marketing.autoTracking'), value: c.autoTracking ? t('common.enabled') : t('common.disabled') }] : []),
                { label: t('marketing.budget'), value: c.budget != null ? formatMoney(c.budget, c.currency ?? 'VND') : '—' },
                { label: t('marketing.actualCost'), value: c.actualCost != null ? formatMoney(c.actualCost, c.currency ?? 'VND') : '—' },
                { label: t('marketing.owner'), value: c.ownerName },
                { label: t('marketing.scheduledAt'), value: formatDateTime(c.scheduledAt) },
                { label: t('marketing.startedAt'), value: formatDateTime(c.startedAt) },
                { label: t('marketing.completedAt'), value: formatDateTime(c.completedAt) },
                { label: t('marketing.objective'), value: <span className="whitespace-pre-wrap">{c.objective ?? '—'}</span>, full: true },
              ]} />
              {c.variants.length > 0 && (
                <div className="mt-4">
                  <h3 className="mb-1 text-sm font-semibold">{t('marketing.variants')}</h3>
                  <DataTable rows={c.variants} rowKey={(v) => v.key} columns={[{ key: 'key', header: t('marketing.variantKey') }, { key: 'subject', header: t('marketing.subject') }, { key: 'splitPercent', header: t('marketing.split'), align: 'right', render: (v) => `${v.splitPercent}%` }]} />
                </div>
              )}
              {c.links.length > 0 && (
                <div className="mt-4">
                  <h3 className="mb-1 text-sm font-semibold">{t('marketing.links')}</h3>
                  <DataTable rows={c.links} rowKey={(l) => l.key} columns={[
                    { key: 'key', header: t('marketing.linkKey'), render: (l) => <span className="font-mono text-xs">{`{{link.${l.key}}}`}</span> },
                    { key: 'targetUrl', header: t('marketing.url'), render: (l) => <span className="break-all text-xs">{l.targetUrl ?? l.url}</span> },
                    { key: 'appendUtm', header: t('marketing.appendUtm'), render: (l) => (l.appendUtm ? t('common.yes') : t('common.no')) },
                  ]} />
                </div>
              )}
              {c.channel === 'EMAIL' && (c.autoTracking || (c.autoLinks ?? []).length > 0) && <AutoLinks campaign={c} />}
            </Card>
            <Card title={t('marketing.audience')}>
              {!c.audience.builtAt ? <EmptyState message={t('marketing.notBuilt')} /> : (
                <div className="space-y-3">
                  <InfoGrid cols={2} items={[
                    { label: t('marketing.matched'), value: formatNumber(c.audience.matched ?? 0) },
                    { label: t('marketing.audienceCount'), value: <b>{formatNumber(c.audience.count)}</b> },
                    { label: t('marketing.builtAt'), value: formatDateTime(c.audience.builtAt), full: true },
                    { label: t('marketing.excluded'), value: <ReasonList items={c.audience.excluded} />, full: true },
                  ]} />
                  <div>
                    <div className="mb-1 flex justify-between text-xs text-slate-500"><span>{t('marketing.progress')}</span><span>{formatNumber(done)} / {formatNumber(total)}</span></div>
                    <div className="h-2 overflow-hidden rounded-full bg-slate-200"><div className="h-full bg-brand-600" style={{ width: `${total ? (done / total) * 100 : 0}%` }} /></div>
                    <div className="mt-2 flex flex-wrap gap-1 text-xs">
                      <Badge tone="neutral">{t('marketing.queued')}: {formatNumber(c.audience.byStatus.queued)}</Badge>
                      <Badge tone="success">{t('marketing.sent')}: {formatNumber(c.audience.byStatus.sent)}</Badge>
                      <Badge tone="warning">{t('marketing.skipped')}: {formatNumber(c.audience.byStatus.skipped)}</Badge>
                      <Badge tone="danger">{t('marketing.failed')}: {formatNumber(c.audience.byStatus.failed)}</Badge>
                    </div>
                  </div>
                </div>
              )}
            </Card>
          </div>
        )}
        {tab === 'recipients' && <RecipientsTab campaign={c} />}
        {tab === 'stats' && <StatsTab id={id} live={c.status === 'SENDING'} />}
      </div>

      <CampaignFormDialog open={editing} onClose={() => setEditing(false)} campaign={c} />
      <AudienceResultDialog result={audience} onClose={() => setAudience(null)} />
      <Modal open={approveOpen} onClose={() => setApproveOpen(false)} size="sm" title={t('marketing.approve')}
        footer={<><Button variant="secondary" onClick={() => setApproveOpen(false)}>{t('common.cancel')}</Button><Button loading={approve.isPending} onClick={() => approve.mutate()}>{t('marketing.approve')}</Button></>}>
        <p className="mb-2 text-sm text-slate-700">{t('marketing.scheduleConfirm', { count: c.audience.count })}</p>
        <Field label={t('marketing.approvalNote')}><Textarea value={approveNote} onChange={(e) => setApproveNote(e.target.value)} /></Field>
      </Modal>
      <ScheduleDialog open={scheduleOpen} onClose={() => setScheduleOpen(false)} campaign={c} />
      <PromptDialog open={pauseOpen} onClose={() => setPauseOpen(false)} title={t('marketing.pause')} label={t('common.reason')} loading={pause.isPending} onSubmit={(r) => pause.mutate(r)} />
      <PromptDialog open={cancelOpen} onClose={() => setCancelOpen(false)} title={t('marketing.cancel')} label={t('marketing.cancelReason')} required danger loading={cancel.isPending} onSubmit={(r) => cancel.mutate(r)} />
      <PromptDialog open={costOpen} onClose={() => setCostOpen(false)} title={t('marketing.updateCost')} label={`${t('marketing.actualCost')} (${c.currency ?? 'VND'})`} required loading={cost.isPending}
        onSubmit={(v) => { if (Number(v) >= 0) cost.mutate(v); }} />
      <ConfirmDialog open={deleteOpen} onClose={() => setDeleteOpen(false)} danger loading={del.isPending} onConfirm={() => del.mutate()} />
    </div>
  );
}
