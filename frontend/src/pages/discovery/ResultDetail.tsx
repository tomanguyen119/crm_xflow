import type { ReactNode } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { formatDateTime, formatNumber } from '@/lib/format';
import { tx } from '@/lib/i18n-helpers';
import { Badge, BoolBadge, GradeBadge, StatusBadge } from '@/components/ui/Badge';
import { InfoGrid } from '@/components/ui/Card';
import { JsonView } from '@/components/shared/JsonView';
import { ResultResearchPanel, type LeadEngineResultFields } from '@/pages/leadengine/ResultResearchPanel';
import { discoverySourceName } from './SourceConnectorPanel';

export interface FitReason { criterion: string; points: number; maxPoints: number; explanation: string }

/** discovery/results item (backend ResultDto). */
export interface DiscoveryResult {
  id: number; campaignId: number; campaignCode?: string; sourceCode?: string; externalId?: string; companyName?: string; taxCode?: string | null;
  industryGuess?: string | null; industrySource?: string | null; businessStatus?: string | null; province?: string | null; address?: string | null;
  website?: string | null; phone?: string | null; phoneSourceUrl?: string | null; email?: string | null; emailSourceUrl?: string | null; sourceUrl?: string | null;
  websiteTitle?: string | null; websiteDescription?: string | null; websiteSignals?: string[]; websiteVerified?: boolean; websiteCheckNote?: string | null;
  confidence?: number; fitScore?: number; fitGrade?: string; fitReasons?: FitReason[]; suggestedPitch?: string | null;
  status: string; collectedAt?: string; duplicateEntityType?: string | null; duplicateEntityId?: number | null; duplicateReason?: string | null;
  leadId?: number | null; leadCode?: string | null; reviewedAt?: string | null; rejectReason?: string | null; importError?: string | null; raw?: unknown;
  registryVerified?: boolean | null; registryName?: string | null; registryNote?: string | null;
  businessType?: LeadEngineResultFields['businessType']; matchedNeeds?: LeadEngineResultFields['matchedNeeds']; aiResearchStatus?: string | null;
  aiResearch?: LeadEngineResultFields['aiResearch']; aiResearchNote?: string | null; aiResearchModel?: string | null; aiResearchedAt?: string | null;
}

const sourceName = (code: string | null | undefined) => discoverySourceName(code);
const criterion = (c: string) => tx(`leads.criteria.${c}`, { defaultValue: c });
const dupRoute = (r: DiscoveryResult) => (r.duplicateEntityId ? ({ LEAD: 'leads', CUSTOMER: 'customers' } as Record<string, string>)[r.duplicateEntityType ?? ''] : undefined);
const ext = (url: string | null | undefined, text?: ReactNode) =>
  url ? <a href={/^https?:\/\//i.test(url) ? url : `https://${url}`} target="_blank" rel="noreferrer noopener" className="break-all text-brand-700 hover:underline">{text ?? url}</a> : '—';

/** Confidence (0..1) as a percentage. */
export const confidencePct = (c: number | undefined) => (c === undefined ? '—' : `${formatNumber(Math.round(c * 100))}%`);

/** Why the company is worth approaching (fit reasons), the suggested pitch, data confidence and what the website check found. */
export function ResultDetail({ r, campaignName }: { r: DiscoveryResult; campaignName?: string }) {
  const { t } = useTranslation();
  const reasons = r.fitReasons ?? [];
  const scored = reasons.filter((x) => x.maxPoints > 0);
  const notes = reasons.filter((x) => x.maxPoints === 0);
  return (
    <div className="space-y-4" data-testid="discovery-result-detail">
      <div className="flex flex-wrap items-center gap-2">
        <GradeBadge score={r.fitScore} grade={r.fitGrade} />
        <Badge tone="info">{t('discoveryUi.confidence')}: {confidencePct(r.confidence)}</Badge>
        {r.industryGuess && <Badge tone="brand">{r.industryGuess}</Badge>}
        <StatusBadge group="discoveryStatus" code={r.status} />
      </div>

      <section>
        <h4 className="mb-1 text-xs font-semibold uppercase tracking-wide text-slate-500">{t('discoveryUi.suggestedPitch')}</h4>
        {r.suggestedPitch
          ? <blockquote className="whitespace-pre-wrap rounded-md border-l-4 border-brand-400 bg-brand-50/50 px-3 py-2 text-sm text-slate-800" data-testid="suggested-pitch">{r.suggestedPitch}</blockquote>
          : <p className="text-sm text-slate-500">—</p>}
      </section>

      <ResultResearchPanel r={r} />

      <section>
        <h4 className="mb-1 text-xs font-semibold uppercase tracking-wide text-slate-500">{t('discoveryUi.whyApproach')}</h4>
        {reasons.length === 0 ? <p className="text-sm text-slate-500">—</p> : (
          <ul className="space-y-2" data-testid="fit-reasons">
            {scored.map((x, i) => (
              <li key={`s${i}`} className="text-sm">
                <div className="flex justify-between gap-2"><span className="font-medium text-slate-700">{criterion(x.criterion)}</span><span className="tabular-nums text-slate-600">{x.points}/{x.maxPoints}</span></div>
                <div className="mt-0.5 h-1 rounded bg-slate-100"><div className="h-1 rounded bg-accent-500" style={{ width: `${(100 * x.points) / x.maxPoints}%` }} /></div>
                <div className="text-xs text-slate-500">{x.explanation}</div>
              </li>
            ))}
            {notes.map((x, i) => (
              <li key={`n${i}`} className="text-sm"><span className="font-medium text-slate-700">{criterion(x.criterion)}:</span> <span className="text-slate-600">{x.explanation}</span></li>
            ))}
          </ul>
        )}
      </section>

      <section>
        <h4 className="mb-1 text-xs font-semibold uppercase tracking-wide text-slate-500">{t('discoveryUi.websiteCheck')}</h4>
        {!r.website ? <p className="text-sm text-slate-500">{t('discoveryUi.noWebsite')}</p> : (
          <div className="space-y-1 text-sm" data-testid="website-signals">
            <div className="flex flex-wrap items-center gap-2">{ext(r.website)}<BoolBadge value={!!r.websiteVerified} yes={t('discoveryUi.websiteVerified')} no={t('discoveryUi.websiteNotVerified')} /></div>
            {r.websiteTitle && <div className="font-medium text-slate-700">{r.websiteTitle}</div>}
            {r.websiteDescription && <div className="text-slate-600">{r.websiteDescription}</div>}
            {(r.websiteSignals ?? []).length > 0 && (
              <div className="flex flex-wrap gap-1 pt-1"><span className="text-xs text-slate-500">{t('discoveryUi.signals')}:</span>{r.websiteSignals!.map((s) => <Badge key={s} tone="neutral">{s}</Badge>)}</div>
            )}
            {r.websiteCheckNote && <div className="text-xs text-slate-500">{r.websiteCheckNote}</div>}
          </div>
        )}
      </section>

      <InfoGrid items={[
        { label: t('discovery.campaign'), value: <Link className="text-brand-700 hover:underline" to={`/discovery/campaigns/${r.campaignId}`}>{campaignName ?? r.campaignCode ?? `#${r.campaignId}`}</Link> },
        { label: t('discovery.source'), value: sourceName(r.sourceCode) },
        { label: t('discovery.sourceUrl'), value: ext(r.sourceUrl) },
        { label: t('discovery.foundAt'), value: formatDateTime(r.collectedAt) },
        { label: t('common.address'), value: [r.address, r.province].filter(Boolean).join(', ') || '—' },
        { label: t('discoveryUi.taxCode'), value: r.taxCode || '—' },
        ...(r.registryVerified != null || r.registryNote ? [{ label: t('discoveryX.registry'), value: (
          <span data-testid="registry-check">
            {r.registryVerified != null && <BoolBadge value={r.registryVerified} yes={t('discoveryX.registryVerified')} no={t('discoveryX.registryNotFound')} />}
            {r.registryName && <span className="ml-1">{t('discoveryX.registryName')}: {r.registryName}</span>}
            {r.registryNote && <span className="block text-xs text-slate-500">{r.registryNote}</span>}
          </span>
        ) }] : []),
        { label: t('discoveryUi.industryGuess'), value: r.industryGuess ? `${r.industryGuess}${r.industrySource ? ` (${(r.industrySource === 'SOURCE_DATA' ? t('discoveryX.industrySourceData') : tx(`discoveryUi.industrySource.${r.industrySource}`, { defaultValue: r.industrySource }))})` : ''}` : '—' },
        { label: t('discoveryUi.businessStatus'), value: r.businessStatus || '—' },
        { label: t('common.phone'), value: r.phone ? <span>{r.phone}{r.phoneSourceUrl && <span className="ml-1 text-xs">({ext(r.phoneSourceUrl, t('discoveryUi.evidence'))})</span>}</span> : '—' },
        { label: t('common.email'), value: r.email ? <span>{r.email}{r.emailSourceUrl && <span className="ml-1 text-xs">({ext(r.emailSourceUrl, t('discoveryUi.evidence'))})</span>}</span> : '—' },
        ...(r.duplicateReason ? [{ label: t('discovery.duplicateOf'), value: dupRoute(r) ? <Link className="text-brand-700 hover:underline" to={`/${dupRoute(r)}/${r.duplicateEntityId}`}>{r.duplicateReason}</Link> : r.duplicateReason }] : []),
        ...(r.leadId ? [{ label: t('leads.title'), value: <Link className="text-brand-700 hover:underline" to={`/leads/${r.leadId}`}>{t('discovery.openLead', { code: r.leadCode ?? `#${r.leadId}` })}</Link> }] : []),
        ...(r.rejectReason ? [{ label: t('discovery.rejectReason'), value: r.rejectReason }] : []),
        ...(r.importError ? [{ label: t('discovery.importError'), value: r.importError }] : []),
      ]} />
      {r.raw !== undefined && r.raw !== null && <JsonView value={r.raw} />}
    </div>
  );
}
