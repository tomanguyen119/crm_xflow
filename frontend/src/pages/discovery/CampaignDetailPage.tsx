import { useState, type ReactNode } from 'react';
import { Link, useParams } from 'react-router-dom';
import { ListChecks, Pause, Pencil, Play } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { DISCOVERY_MANAGE } from '@/app/menu';
import { useAuth } from '@/lib/auth';
import { formatDateTime, formatMoney, formatNumber } from '@/lib/format';
import { useApiMutation, useApiQuery } from '@/lib/hooks';
import { tx, useEnumLabel } from '@/lib/i18n-helpers';
import { Button } from '@/components/ui/Button';
import { Card, InfoGrid, PageHeader } from '@/components/ui/Card';
import { DataTable } from '@/components/ui/DataTable';
import { StatusBadge } from '@/components/ui/Badge';
import { QueryView } from '@/components/ui/states';
import { useUserName } from '@/components/shared/pickers';
import { CampaignDialog } from './CampaignDialog';
import { FileImportButton } from './FileImportDialog';
import { discoverySourceName } from './SourceConnectorPanel';
import type { CampaignDto } from './campaignForm';

export interface GroupStat { key: string | null; found: number; valid: number; potential: number; imported: number }
export interface CampaignStats {
  found: number; valid: number; duplicates: number; verified: number; pendingReview: number; approved: number; rejected: number; imported: number;
  potential: number; averageFitScore: number; requests: number; cost: number; costPerValidCompany: number;
  leadsCreated: number; opportunitiesCreated: number; opportunitiesWon: number; wonValue: number; leadToOpportunityRate: number;
  leadsQualified?: number; leadsConverted?: number; leadConversionRate?: number;
  bySource: GroupStat[]; byIndustry: GroupStat[]; byProvince: GroupStat[];
}
export interface CampaignRun {
  id: number; campaignId: number; triggerType: string; status: string; stopReason: string | null; requestCount: number; cost: number;
  foundCount: number; newCount: number; duplicateCount: number; skippedCount: number; importedCount: number; message: string | null;
  startedAt: string; finishedAt: string | null;
}
/** GET discovery/campaigns/{id} (backend CampaignDetailDto). */
export interface CampaignDetail { campaign: CampaignDto; stats: CampaignStats; recentRuns: CampaignRun[] }

const sourceName = (code: string | null | undefined) => discoverySourceName(code);
const pct = (part: number, whole: number) => (whole > 0 ? `${formatNumber(Math.round((1000 * part) / whole) / 10)}%` : '—');

function Kpi({ label, value, sub, testId }: { label: string; value: ReactNode; sub?: ReactNode; testId?: string }) {
  return (
    <div className="rounded-xl border border-slate-200 bg-white p-4 shadow-sm" data-testid={testId}>
      <div className="text-xs font-medium uppercase tracking-wide text-slate-500">{label}</div>
      <div className="mt-1 text-2xl font-semibold tabular-nums text-slate-900">{value}</div>
      {sub && <div className="mt-0.5 text-xs text-slate-500">{sub}</div>}
    </div>
  );
}

function Breakdown({ title, rows, render }: { title: string; rows: GroupStat[]; render: (k: string | null) => ReactNode }) {
  const { t } = useTranslation();
  return (
    <Card title={title} bodyClassName="p-0">
      <DataTable<GroupStat> rows={rows} rowKey={(r) => r.key ?? '∅'} columns={[
        { key: 'key', header: t('discoveryUi.group'), render: (r) => (r.key === null ? <span className="text-slate-400">{t('discoveryUi.unknownGroup')}</span> : render(r.key)) },
        { key: 'found', header: t('discoveryUi.found'), align: 'right', render: (r) => formatNumber(r.found) },
        { key: 'valid', header: t('discoveryUi.valid'), align: 'right', render: (r) => formatNumber(r.valid) },
        { key: 'potential', header: t('discoveryUi.potential'), align: 'right', render: (r) => formatNumber(r.potential) },
        { key: 'imported', header: t('discoveryUi.imported'), align: 'right', render: (r) => formatNumber(r.imported) },
      ]} />
    </Card>
  );
}

export function CampaignDetailPage() {
  const { id } = useParams();
  const campaignId = Number(id);
  const { t } = useTranslation();
  const label = useEnumLabel();
  const userName = useUserName();
  const { can } = useAuth();
  const manage = can(DISCOVERY_MANAGE);
  const q = useApiQuery<CampaignDetail>(['discovery/campaigns', campaignId], `discovery/campaigns/${campaignId}`);
  const [editing, setEditing] = useState(false);
  const run = useApiMutation({ fn: () => api.post<CampaignRun>(`discovery/campaigns/${campaignId}/run`), invalidate: [['discovery/campaigns'], ['discovery/results']], success: t('discovery.started') });
  const pause = useApiMutation({ fn: () => api.post(`discovery/campaigns/${campaignId}/pause`), invalidate: [['discovery/campaigns']], success: t('discovery.pausedOk') });

  return (
    <QueryView query={q}>
      {({ campaign: c, stats: s, recentRuns }) => (
        <div data-testid="discovery-campaign-detail">
          <PageHeader
            backTo="/discovery/campaigns"
            title={<span className="flex flex-wrap items-center gap-2">{c.name}<StatusBadge group="discoveryStatus" code={c.status} /></span>}
            subtitle={[c.code, label('productLine', c.productLine)].filter(Boolean).join(' · ')}
            actions={<>
              <Link to={`/discovery/results?campaignId=${c.id}`}><Button variant="secondary" icon={<ListChecks className="h-4 w-4" />}>{t('discoveryUi.viewResults')}</Button></Link>
              {manage && <Button variant="secondary" icon={<Pencil className="h-4 w-4" />} onClick={() => setEditing(true)}>{t('common.edit')}</Button>}
              {manage && <FileImportButton campaign={c} />}
              {manage && (c.status === 'RUNNING'
                ? <Button variant="secondary" icon={<Pause className="h-4 w-4" />} loading={pause.isPending} onClick={() => pause.mutate()}>{t('discovery.pause')}</Button>
                : <Button icon={<Play className="h-4 w-4" />} loading={run.isPending} onClick={() => run.mutate()}>{t('discovery.run')}</Button>)}
            </>}
          />
          {c.statusReason && <p className="mb-4 rounded-md bg-amber-50 px-3 py-2 text-sm text-amber-800">{c.statusReason}</p>}

          <div className="mb-4 grid grid-cols-2 gap-3 md:grid-cols-4 xl:grid-cols-6" data-testid="campaign-kpis">
            <Kpi testId="kpi-found" label={t('discoveryUi.found')} value={formatNumber(s.found)} sub={t('discoveryUi.ofTarget', { target: formatNumber(c.targetCount) })} />
            <Kpi testId="kpi-valid" label={t('discoveryUi.valid')} value={formatNumber(s.valid)} sub={pct(s.valid, s.found)} />
            <Kpi testId="kpi-duplicates" label={t('discoveryUi.duplicates')} value={formatNumber(s.duplicates)} sub={pct(s.duplicates, s.found)} />
            <Kpi testId="kpi-verified" label={t('discoveryUi.verified')} value={formatNumber(s.verified)} sub={t('discoveryUi.verifiedHint')} />
            <Kpi testId="kpi-potential" label={t('discoveryUi.potential')} value={formatNumber(s.potential)} sub={t('discoveryUi.avgFit', { score: formatNumber(s.averageFitScore) })} />
            <Kpi label={t('discoveryUi.pendingReview')} value={formatNumber(s.pendingReview)} sub={t('discoveryUi.reviewSplit', { approved: formatNumber(s.approved), rejected: formatNumber(s.rejected), imported: formatNumber(s.imported) })} />
            <Kpi testId="kpi-cost" label={t('discoveryUi.cost')} value={formatMoney(s.cost)} sub={t('discoveryUi.requests', { n: formatNumber(s.requests) })} />
            <Kpi label={t('discoveryUi.costPerValid')} value={formatMoney(s.costPerValidCompany)} sub={c.budget ? t('discoveryUi.budgetUsed', { pct: pct(s.cost, c.budget), budget: formatMoney(c.budget) }) : t('discoveryUi.noBudget')} />
            <Kpi testId="kpi-leads" label={t('discoveryUi.leadsCreated')} value={formatNumber(s.leadsCreated)} />
            {s.leadsConverted !== undefined && <Kpi testId="kpi-leads-converted" label={t('leadEngineX.stats.leadsConverted')} value={formatNumber(s.leadsConverted)}
              sub={t('leadEngineX.stats.conversion', { rate: formatNumber(s.leadConversionRate ?? 0), qualified: formatNumber(s.leadsQualified ?? 0) })} />}
            <Kpi label={t('discoveryUi.opportunities')} value={formatNumber(s.opportunitiesCreated)} sub={t('discoveryUi.conversion', { rate: formatNumber(s.leadToOpportunityRate) })} />
            <Kpi label={t('discoveryUi.won')} value={formatNumber(s.opportunitiesWon)} sub={formatMoney(s.wonValue)} />
          </div>

          <div className="grid grid-cols-1 gap-4 xl:grid-cols-3">
            <div className="space-y-4 xl:col-span-2">
              <div className="grid grid-cols-1 gap-4 lg:grid-cols-2">
                <Breakdown title={t('discoveryUi.bySource')} rows={s.bySource} render={sourceName} />
                <Breakdown title={t('discoveryUi.byIndustry')} rows={s.byIndustry} render={(k) => k} />
                <Breakdown title={t('discoveryUi.byProvince')} rows={s.byProvince} render={(k) => k} />
              </div>
              <Card title={t('discoveryUi.recentRuns')} bodyClassName="p-0">
                <DataTable<CampaignRun> rows={recentRuns} columns={[
                  { key: 'startedAt', header: t('discoveryUi.startedAt'), render: (r) => <div><div>{formatDateTime(r.startedAt)}</div><div className="text-xs text-slate-500">{tx(`discoveryUi.trigger.${r.triggerType}`, { defaultValue: tx(`discoveryX.trigger.${r.triggerType}`, { defaultValue: r.triggerType }) })}</div></div> },
                  { key: 'status', header: t('common.status'), render: (r) => <div><StatusBadge group="discoveryStatus" code={r.status} />{r.stopReason && <div className="mt-0.5 text-xs text-slate-500">{tx(`discoveryUi.stopReason.${r.stopReason}`, { defaultValue: tx(`discoveryX.stopReason.${r.stopReason}`, { defaultValue: r.stopReason }) })}</div>}</div> },
                  { key: 'foundCount', header: t('discoveryUi.found'), align: 'right', render: (r) => formatNumber(r.foundCount) },
                  { key: 'newCount', header: t('discoveryUi.new'), align: 'right', render: (r) => formatNumber(r.newCount) },
                  { key: 'duplicateCount', header: t('discoveryUi.duplicates'), align: 'right', render: (r) => formatNumber(r.duplicateCount) },
                  { key: 'importedCount', header: t('discoveryUi.imported'), align: 'right', render: (r) => formatNumber(r.importedCount) },
                  { key: 'cost', header: t('discoveryUi.cost'), align: 'right', render: (r) => <div><div>{formatMoney(r.cost)}</div><div className="text-xs text-slate-500">{t('discoveryUi.requests', { n: formatNumber(r.requestCount) })}</div></div> },
                  { key: 'message', header: t('discoveryUi.message'), render: (r) => <span className="text-xs text-slate-600">{r.message ?? '—'}</span> },
                ]} />
              </Card>
            </div>
            <Card title={t('discoveryUi.configuration')}>
              <InfoGrid cols={1} items={[
                { label: t('discoveryUi.keywords'), value: c.keywords.join(', ') || '—' },
                { label: t('discoveryUi.industries'), value: c.industries.join(', ') || '—' },
                { label: t('discoveryUi.provinces'), value: c.provinces.join(', ') || '—' },
                { label: t('discoveryUi.companySize'), value: c.companySizeMin === null && c.companySizeMax === null ? '—' : `${c.companySizeMin ?? 0} – ${c.companySizeMax ?? '∞'}` },
                { label: t('discoveryUi.sources'), value: c.sourceCodes.map(sourceName).join(', ') + (c.enrichWebsite ? ` + ${t('discoveryUi.websiteEnrichment')}` : '') },
                { label: t('discoveryUi.targetCount'), value: `${formatNumber(c.totalFound)} / ${formatNumber(c.targetCount)}` },
                { label: t('discovery.dailyLimit'), value: formatNumber(c.dailyLimit) },
                { label: t('discoveryUi.budget'), value: c.budget === null ? t('discoveryUi.noBudget') : formatMoney(c.budget) },
                { label: t('discoveryUi.costPerRequest'), value: c.costPerRequest === null ? t('discoveryUi.costFromSource') : formatMoney(c.costPerRequest) },
                { label: t('discoveryUi.schedule'), value: c.scheduleType === 'CRON' ? <span className="font-mono">{c.scheduleCron}</span>
                  : c.scheduleType === 'INTERVAL' ? t('discoveryUi.everyMinutes', { n: c.scheduleIntervalMinutes ?? 0 }) : t('discoveryUi.scheduleTypes.MANUAL') },
                { label: t('discoveryUi.nextRunAt'), value: formatDateTime(c.nextRunAt) },
                { label: t('discovery.lastRun'), value: formatDateTime(c.lastRunAt) },
                { label: t('discoveryUi.review'), value: c.requireReview ? t('discoveryUi.requireReview') : t('discoveryUi.autoImportAt', { score: c.autoImportMinScore }) },
                { label: t('discoveryUi.owner'), value: c.defaultOwnerUserId ? userName(c.defaultOwnerUserId) : t('discoveryUi.ownerAuto') },
              ]} />
            </Card>
          </div>
          {manage && <CampaignDialog open={editing} onClose={() => setEditing(false)} campaign={c} />}
        </div>
      )}
    </QueryView>
  );
}
