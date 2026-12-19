import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link, useLocation, useNavigate } from 'react-router-dom';
import { Check, Pause, Pencil, Play, Plus, X } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { DISCOVERY_MANAGE } from '@/app/menu';
import { useAuth } from '@/lib/auth';
import { formatDateTime, formatMoney, formatNumber } from '@/lib/format';
import { normalizePaged, useApiMutation, useListParams, usePaged } from '@/lib/hooks';
import { tx, useEnumLabel } from '@/lib/i18n-helpers';
import { Button } from '@/components/ui/Button';
import { Card, PageHeader } from '@/components/ui/Card';
import { DataTable, Pagination } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { Checkbox, EnumSelect, Field, Input, Select } from '@/components/ui/form';
import { Modal, PromptDialog } from '@/components/ui/Modal';
import { BoolBadge, GradeBadge, StatusBadge } from '@/components/ui/Badge';
import { EmptyState, ErrorState, LoadingState } from '@/components/ui/states';
import { UserSelect } from '@/components/shared/pickers';
import { CampaignDialog } from './CampaignDialog';
import type { CampaignDto } from './campaignForm';
import { FEED_SECRETS } from '@/pages/leadengine/feedSources';
import { confidencePct, ResultDetail, type DiscoveryResult } from './ResultDetail';
import { discoveryConfigLabel, discoverySourceName, limitValue, SourceLimitsFields, SourceTestPanel, SourceUsageButton, SourceUsageLine, type SourceOps } from './SourceConnectorPanel';

export { CampaignDetailPage } from './CampaignDetailPage';

const CAMPAIGN_STATUSES = ['DRAFT', 'RUNNING', 'PAUSED', 'COMPLETED'];

/** GET discovery/sources item (backend DiscoverySourceDto); secrets come back masked. */
interface Source extends SourceOps {
  code: string; name?: string; sourceType?: string; role?: string; isActive?: boolean; config?: Record<string, string | null>; secrets?: Record<string, string>;
  hasConnector?: boolean; isConfigured?: boolean; configurationIssue?: string | null; termsNote?: string | null; updatedAt?: string | null;
}

/** Secrets each connector reads (GooglePlacesConnector: apiKey); keys already stored are listed too. */
const KNOWN_SECRETS: Record<string, string[]> = { GOOGLE_PLACES: ['apiKey'], SEARCH_ENGINE: ['apiKey'], BUSINESS_REGISTRY: ['apiKey', 'clientId'], ...FEED_SECRETS };

const sourceName = discoverySourceName;
const configLabel = discoveryConfigLabel;

function SourceCard({ src }: { src: Source }) {
  const { t } = useTranslation();
  const [active, setActive] = useState(src.isActive ?? false);
  const [vals, setVals] = useState<Record<string, string>>(() => Object.fromEntries(Object.entries(src.config ?? {}).map(([k, v]) => [k, v ?? ''])));
  const secretKeys = [...new Set([...(KNOWN_SECRETS[src.code] ?? []), ...Object.keys(src.secrets ?? {})])];
  const [secrets, setSecrets] = useState<Record<string, string>>({});
  const [newKey, setNewKey] = useState('');
  const [rate, setRate] = useState(src.rateLimitPerMinute != null ? String(src.rateLimitPerMinute) : '');
  const [quota, setQuota] = useState(src.dailyQuota != null ? String(src.dailyQuota) : '');
  const save = useApiMutation({
    fn: () => {
      const changedSecrets = Object.fromEntries(Object.entries(secrets).filter(([, v]) => v.trim()));
      return api.put(`discovery/sources/${src.code}`, {
        isActive: active, config: vals, secrets: Object.keys(changedSecrets).length ? changedSecrets : null,
        rateLimitPerMinute: limitValue(rate), dailyQuota: limitValue(quota),
      });
    },
    invalidate: [['discovery/sources']],
  });
  return (
    <Card title={<span className="flex flex-wrap items-center gap-2">{sourceName(src.code, src.name)}<BoolBadge value={!!src.isConfigured} yes={t('common.configured')} no={t('common.notConfigured')} /></span>}
      actions={<Button size="sm" loading={save.isPending} onClick={() => save.mutate()}>{t('common.save')}</Button>}>
      <p className="mb-2 text-xs text-slate-500">{[src.name, src.role ? tx(`discovery.sourceRole.${src.role}`, { defaultValue: tx(`discoveryX.sourceRole.${src.role}`, { defaultValue: src.role }) }) : null].filter(Boolean).join(' · ')}</p>
      {src.configurationIssue && <p className="mb-2 rounded-md bg-amber-50 px-2 py-1.5 text-xs text-amber-800">{src.configurationIssue}</p>}
      {src.hasConnector === false && <p className="mb-2 rounded-md bg-amber-50 px-2 py-1.5 text-xs text-amber-800">{t('discovery.noConnector')}</p>}
      {src.searchIssue && !src.configurationIssue && <p className="mb-2 rounded-md bg-slate-50 px-2 py-1.5 text-xs text-slate-600">{t('discoveryX.searchIssue', { issue: src.searchIssue })}</p>}
      <div className="mb-2 flex items-center justify-between gap-2"><SourceUsageLine src={src} /><SourceUsageButton src={src} /></div>
      <Checkbox label={t('common.enabled')} checked={active} onChange={(e) => setActive(e.target.checked)} />
      <div className="mt-3 space-y-2">
        {Object.keys(vals).map((k) => (
          <Field key={k} label={configLabel(k)} hint={configLabel(k) !== k ? k : undefined}>
            <Input value={vals[k]} onChange={(e) => setVals({ ...vals, [k]: e.target.value })} />
          </Field>
        ))}
        <div className="flex gap-2">
          <Input placeholder={t('automation.configField')} value={newKey} onChange={(e) => setNewKey(e.target.value)} />
          <Button size="sm" variant="secondary" disabled={!newKey.trim() || newKey in vals} onClick={() => { setVals({ ...vals, [newKey.trim()]: '' }); setNewKey(''); }}>{t('automation.addField')}</Button>
        </div>
        {secretKeys.length > 0 && <div className="pt-2 text-xs font-semibold uppercase tracking-wide text-slate-500">{t('discovery.secrets')}</div>}
        {secretKeys.map((k) => (
          <Field key={k} label={configLabel(k)} hint={`${src.secrets?.[k] ? t('discovery.secretSaved', { masked: src.secrets[k] }) : t('discovery.secretMissing')} · ${t('common.keepSecret')}`}>
            <Input type="password" autoComplete="new-password" value={secrets[k] ?? ''} onChange={(e) => setSecrets({ ...secrets, [k]: e.target.value })} />
          </Field>
        ))}
        <div className="pt-2 text-xs font-semibold uppercase tracking-wide text-slate-500">{t('discoveryX.limits')}</div>
        <SourceLimitsFields rate={rate} quota={quota} onRate={setRate} onQuota={setQuota} />
        <SourceTestPanel src={src} config={vals} secrets={secrets} />
        {src.termsNote && <p className="pt-1 text-[11px] text-slate-500"><span className="font-medium">{t('discovery.terms')}:</span> {src.termsNote}</p>}
      </div>
    </Card>
  );
}

export function SourcesPage() {
  const { t } = useTranslation();
  const q = useQuery({ queryKey: ['discovery/sources'], queryFn: () => api.get<Source[] | { items: Source[] }>('discovery/sources').then((d) => (Array.isArray(d) ? d : d.items ?? [])) });
  return (
    <div>
      <PageHeader title={t('discovery.sources')} />
      {q.isLoading ? <LoadingState /> : q.error ? <ErrorState error={q.error} onRetry={() => void q.refetch()} /> : (q.data ?? []).length === 0 ? <EmptyState /> : (
        <div className="grid grid-cols-1 gap-4 lg:grid-cols-2 xl:grid-cols-3">{q.data!.map((s) => <SourceCard key={`${s.code}-${q.dataUpdatedAt}`} src={s} />)}</div>
      )}
    </div>
  );
}

export function CampaignsPage() {
  const { t } = useTranslation();
  const label = useEnumLabel();
  const { can } = useAuth();
  const nav = useNavigate();
  const lp = useListParams();
  const q = usePaged<CampaignDto>('discovery/campaigns', lp.query);
  const [editing, setEditing] = useState<CampaignDto | null | 'new'>(null);
  const manage = can(DISCOVERY_MANAGE);
  const act = useApiMutation({ fn: ({ id, a }: { id: number; a: 'run' | 'pause' }) => api.post(`discovery/campaigns/${id}/${a}`), invalidate: [['discovery/campaigns'], ['discovery/results']], success: (_r) => t('common.done') });
  const f = lp.params.filters;
  return (
    <div>
      <PageHeader title={t('discovery.campaigns')} actions={manage && <Button icon={<Plus className="h-4 w-4" />} onClick={() => setEditing('new')}>{t('discovery.create')}</Button>} />
      <Card bodyClassName="p-0">
        <FilterBar search={lp.params.search} onSearch={lp.setSearch} onReset={lp.reset}>
          <FilterItem label={t('common.status')}><EnumSelect group="discoveryStatus" codes={CAMPAIGN_STATUSES} placeholder={t('common.all')} value={f.status ?? ''} onChange={(e) => lp.setFilter('status', e.target.value)} /></FilterItem>
        </FilterBar>
        <DataTable<CampaignDto> rows={q.data?.items} loading={q.isLoading} fetching={q.isFetching} error={q.error} onRetry={() => void q.refetch()}
          sortBy={lp.params.sortBy} sortDesc={lp.params.sortDesc} onSort={lp.toggleSort} onRowClick={(c) => nav(`/discovery/campaigns/${c.id}`)} columns={[
          { key: 'name', header: t('common.name'), sortable: true, render: (c) => <div><Link className="font-medium text-brand-700 hover:underline" to={`/discovery/campaigns/${c.id}`} onClick={(e) => e.stopPropagation()}>{c.name}</Link><div className="font-mono text-xs text-slate-500">{c.code}</div></div> },
          { key: 'criteria', header: t('discoveryUi.keywords'), render: (c) => <span className="text-xs text-slate-600">{[...c.keywords, ...c.industries].join(', ')}</span> },
          { key: 'provinces', header: t('leads.province'), render: (c) => c.provinces.join(', ') || '—' },
          { key: 'productLine', header: t('discovery.productLine'), render: (c) => label('productLine', c.productLine) },
          { key: 'sources', header: t('discoveryUi.sources'), render: (c) => <span className="text-xs">{c.sourceCodes.map((x) => sourceName(x)).join(', ')}</span> },
          { key: 'totalFound', header: t('discoveryUi.foundOfTarget'), align: 'right', sortable: true, render: (c) => <Link className="text-brand-700 hover:underline" to={`/discovery/results?campaignId=${c.id}`} onClick={(e) => e.stopPropagation()}>{formatNumber(c.totalFound)} / {formatNumber(c.targetCount)}</Link> },
          { key: 'totalImported', header: t('discoveryUi.duplicatesImported'), align: 'right', render: (c) => `${formatNumber(c.totalDuplicates)} / ${formatNumber(c.totalImported)}` },
          { key: 'costSpent', header: t('discoveryUi.cost'), align: 'right', render: (c) => <div><div>{formatMoney(c.costSpent)}</div>{c.budget !== null && <div className="text-xs text-slate-500">/ {formatMoney(c.budget)}</div>}</div> },
          { key: 'scheduleType', header: t('discoveryUi.schedule'), render: (c) => <div className="text-xs"><div>{t(`discoveryUi.scheduleTypes.${c.scheduleType}`, { defaultValue: c.scheduleType })}</div>{c.nextRunAt && <div className="text-slate-500">{formatDateTime(c.nextRunAt)}</div>}</div> },
          { key: 'status', header: t('common.status'), sortable: true, render: (c) => <StatusBadge group="discoveryStatus" code={c.status} /> },
          { key: 'lastRunAt', header: t('discovery.lastRun'), sortable: true, render: (c) => formatDateTime(c.lastRunAt) },
          { key: 'actions', header: '', align: 'right', render: (c) => manage && (
            <div className="flex justify-end gap-1" onClick={(e) => e.stopPropagation()}>
              {c.status !== 'RUNNING' ? <Button size="sm" variant="ghost" icon={<Play className="h-4 w-4 text-accent-600" />} title={t('discovery.run')} aria-label={t('discovery.run')} onClick={() => act.mutate({ id: c.id, a: 'run' })} />
                : <Button size="sm" variant="ghost" icon={<Pause className="h-4 w-4" />} title={t('discovery.pause')} aria-label={t('discovery.pause')} onClick={() => act.mutate({ id: c.id, a: 'pause' })} />}
              <Button size="sm" variant="ghost" icon={<Pencil className="h-4 w-4" />} onClick={() => setEditing(c)} aria-label={t('common.edit')} />
            </div>
          ) },
        ]} />
        {q.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={q.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
      </Card>
      {manage && <CampaignDialog open={editing !== null} onClose={() => setEditing(null)} campaign={editing === 'new' ? null : editing} />}
    </div>
  );
}

type Result = DiscoveryResult;

/** Result statuses (backend DiscoveryResultStatuses). Approve: NEW (or APPROVED whose lead creation failed); reject: NEW, DUPLICATE. */
const RESULT_STATUSES = ['NEW', 'DUPLICATE', 'APPROVED', 'REJECTED', 'IMPORTED'];
const canApprove = (r: Result) => r.status === 'NEW' || (r.status === 'APPROVED' && !r.leadId && !!r.importError);
const canReject = (r: Result) => r.status === 'NEW' || r.status === 'DUPLICATE';

export function ResultsPage() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const sp = new URLSearchParams(useLocation().search);
  // ?status=all (menu "Discovered companies") lists every status; ?status=<code> or, by default, NEW = leads pending verification
  const statusParam = sp.get('status');
  const status = statusParam === 'all' ? '' : statusParam && RESULT_STATUSES.includes(statusParam) ? statusParam : 'NEW';
  const lp = useListParams({ filters: { ...(status ? { status } : {}), ...(sp.get('campaignId') ? { campaignId: sp.get('campaignId')! } : {}) } });
  const q = usePaged<Result>('discovery/results', lp.query);
  const camps = useQuery({ queryKey: ['discovery/campaigns', 'all'], queryFn: () => api.get<unknown>('discovery/campaigns', { pageSize: 200 }).then((d) => normalizePaged(d as CampaignDto[]).items) });
  const [approving, setApproving] = useState<Result | null>(null);
  const [owner, setOwner] = useState<number | null>(null);
  const [rejecting, setRejecting] = useState<Result | null>(null);
  const [sel, setSel] = useState<Result | null>(null);
  const manage = can(DISCOVERY_MANAGE);
  const approve = useApiMutation({ fn: () => api.post(`discovery/results/${approving!.id}/approve`, { ownerUserId: owner }), invalidate: [['discovery/results'], ['leads']], success: t('discovery.approved'), onSuccess: () => setApproving(null) });
  const reject = useApiMutation({ fn: (reason: string) => api.post(`discovery/results/${rejecting!.id}/reject`, { reason }), invalidate: [['discovery/results']], success: t('discovery.rejectedOk'), onSuccess: () => setRejecting(null) });
  const f = lp.params.filters;
  return (
    <div>
      <PageHeader title={t('discovery.results')} />
      <Card bodyClassName="p-0">
        <FilterBar onReset={lp.reset}>
          <FilterItem label={t('discovery.campaign')} className="w-56">
            <Select value={f.campaignId ?? ''} onChange={(e) => lp.setFilter('campaignId', e.target.value)}>
              <option value="">{t('common.all')}</option>
              {(camps.data ?? []).map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
            </Select>
          </FilterItem>
          <FilterItem label={t('common.status')}><EnumSelect group="discoveryStatus" codes={RESULT_STATUSES} placeholder={t('common.all')} value={f.status ?? ''} onChange={(e) => lp.setFilter('status', e.target.value)} /></FilterItem>
        </FilterBar>
        <DataTable<Result> rows={q.data?.items} loading={q.isLoading} fetching={q.isFetching} error={q.error} onRetry={() => void q.refetch()} onRowClick={setSel} columns={[
          { key: 'companyName', header: t('discovery.companyName'), render: (r) => <div><div className="font-medium">{r.companyName}</div><div className="text-xs text-slate-500">{[r.taxCode, r.industryGuess].filter(Boolean).join(' · ')}</div></div> },
          { key: 'province', header: t('leads.province') },
          { key: 'contact', header: t('common.phone'), render: (r) => <div className="text-xs"><div>{r.phone}</div><div className="text-slate-500">{r.email}</div></div> },
          { key: 'website', header: t('leads.website'), render: (r) => r.website ? <a href={r.website.startsWith('http') ? r.website : `https://${r.website}`} target="_blank" rel="noreferrer noopener" className="text-brand-700 hover:underline" onClick={(e) => e.stopPropagation()}>{r.website}</a> : '—' },
          { key: 'source', header: t('discovery.source'), render: (r) => sourceName(r.sourceCode) },
          { key: 'fitScore', header: t('discovery.fitScore'), align: 'right', render: (r) => <div><GradeBadge score={r.fitScore} grade={r.fitGrade} /><div className="mt-0.5 text-xs text-slate-500">{t('discoveryUi.confidence')}: {confidencePct(r.confidence)}</div></div> },
          { key: 'status', header: t('common.status'), render: (r) => r.leadId ? <Link to={`/leads/${r.leadId}`} className="hover:underline" onClick={(e) => e.stopPropagation()}><StatusBadge group="discoveryStatus" code={r.status} /></Link> : <StatusBadge group="discoveryStatus" code={r.status} /> },
          { key: 'actions', header: '', align: 'right', render: (r) => manage && (canApprove(r) || canReject(r)) && (
            <div className="flex justify-end gap-1" onClick={(e) => e.stopPropagation()}>
              {canApprove(r) && <Button size="sm" variant="accent" icon={<Check className="h-4 w-4" />} onClick={() => { setOwner(null); setApproving(r); }}>{t('discovery.approve')}</Button>}
              {canReject(r) && <Button size="sm" variant="secondary" icon={<X className="h-4 w-4" />} onClick={() => setRejecting(r)}>{t('discovery.reject')}</Button>}
            </div>
          ) },
        ]} />
        {q.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={q.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
      </Card>
      <Modal open={!!approving} onClose={() => setApproving(null)} size="sm" title={t('discovery.approve')}
        footer={<><Button variant="secondary" onClick={() => setApproving(null)}>{t('common.cancel')}</Button><Button loading={approve.isPending} onClick={() => approve.mutate()}>{t('common.confirm')}</Button></>}>
        <p className="mb-3 text-sm font-medium">{approving?.companyName}</p>
        <Field label={t('leads.owner')}><UserSelect value={owner} onChange={setOwner} /></Field>
      </Modal>
      <PromptDialog open={!!rejecting} onClose={() => setRejecting(null)} required danger loading={reject.isPending} title={t('discovery.reject')} label={t('common.reason')} onSubmit={(r) => reject.mutate(r)} />
      <Modal open={!!sel} onClose={() => setSel(null)} size="lg" title={sel?.companyName ?? ''} footer={<Button variant="secondary" onClick={() => setSel(null)}>{t('common.close')}</Button>}>
        {sel && <ResultDetail r={sel} campaignName={camps.data?.find((c) => c.id === sel.campaignId)?.name} />}
      </Modal>
    </div>
  );
}
