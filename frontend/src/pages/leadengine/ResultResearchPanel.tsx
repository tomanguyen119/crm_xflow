import { useEffect, useState } from 'react';
import { Sparkles } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { formatDateTime } from '@/lib/format';
import { useApiMutation } from '@/lib/hooks';
import { tx } from '@/lib/i18n-helpers';
import { P } from '@/lib/permissions';
import { Badge } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';

/** A fact of the AI web research with the analysed page where it is stated (backend AiResearchFact). */
export interface AiResearchFact { value: string; sourceUrl: string }
/** discovery.Results.AiResearchJson (backend AiResearchData). */
export interface AiResearchData {
  products: AiResearchFact[]; industry: AiResearchFact | null; companySize: AiResearchFact | null; needs: AiResearchFact[];
  fitLevel: 'HIGH' | 'MEDIUM' | 'LOW'; fitExplanation: string; fitSourceUrl: string; pitch: string | null; sourceUrls: string[]; collectedAt: string;
}
/** Lead engine fields of a discovery result (ResultDto). */
export interface LeadEngineResultFields {
  id: number; businessType?: string | null; matchedNeeds?: string[] | null; aiResearchStatus?: string | null; aiResearch?: AiResearchData | null;
  aiResearchNote?: string | null; aiResearchModel?: string | null; aiResearchedAt?: string | null; websiteVerified?: boolean;
}

const levelTone = { HIGH: 'success', MEDIUM: 'warning', LOW: 'neutral' } as const;

function Cite({ url }: { url: string }) {
  const { t } = useTranslation();
  return <a href={url} target="_blank" rel="noreferrer noopener" className="ml-1 text-[11px] text-brand-700 hover:underline">[{t('leadEngineX.research.source')}]</a>;
}

/** Business type, matched software needs and the optional AI web research of a discovery result (every AI fact cites its page). */
export function ResultResearchPanel({ r }: { r: LeadEngineResultFields }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const [cur, setCur] = useState<LeadEngineResultFields>(r);
  useEffect(() => setCur(r), [r]);
  const run = useApiMutation({
    fn: () => api.post<LeadEngineResultFields>(`discovery/results/${r.id}/research`),
    invalidate: [['discovery/results']],
    success: (x) => tx(`leadEngineX.researchStatus.${x?.aiResearchStatus ?? ''}`, { defaultValue: t('common.done') }),
    onSuccess: (x) => x && setCur(x),
  });
  const ai = cur.aiResearch;
  const status = cur.aiResearchStatus;
  return (
    <section data-testid="ai-research">
      <div className="mb-1 flex items-center justify-between gap-2">
        <h4 className="text-xs font-semibold uppercase tracking-wide text-slate-500">{t('leadEngineX.research.title')}</h4>
        {can(P.DiscoveryManage) && cur.websiteVerified && (
          <Button size="sm" variant="secondary" icon={<Sparkles className="h-4 w-4" />} loading={run.isPending} onClick={() => run.mutate()} data-testid="run-research">
            {status ? t('leadEngineX.research.rerun') : t('leadEngineX.research.run')}
          </Button>
        )}
      </div>
      <div className="mb-2 flex flex-wrap gap-1 text-sm">
        {cur.businessType && <Badge tone="info">{t('leadEngineX.research.businessType')}: {tx(`leadEngineX.businessType.${cur.businessType}`, { defaultValue: cur.businessType })}</Badge>}
        {(cur.matchedNeeds ?? []).map((n) => <Badge key={n} tone="brand">{t('leadEngineX.research.need')}: {n}</Badge>)}
      </div>
      {!status && <p className="text-sm text-slate-500">{t('leadEngineX.research.none')}</p>}
      {status && status !== 'DONE' && (
        <p className="rounded-md bg-amber-50 px-3 py-2 text-sm text-amber-800" data-testid="ai-research-note">
          {tx(`leadEngineX.researchStatus.${status}`, { defaultValue: status })}{cur.aiResearchNote ? ` – ${cur.aiResearchNote}` : ''}
        </p>
      )}
      {status === 'DONE' && ai && (
        <div className="space-y-2 text-sm">
          <div className="flex flex-wrap items-center gap-2">
            <Badge tone={levelTone[ai.fitLevel] ?? 'neutral'}>{t('leadEngineX.research.fit')}: {t(`leadEngineX.fitLevel.${ai.fitLevel}`)}</Badge>
            <span className="text-xs text-slate-500">{t('leadEngineX.research.by', { model: cur.aiResearchModel ?? '—', at: formatDateTime(cur.aiResearchedAt) })}</span>
          </div>
          <p className="text-slate-700">{ai.fitExplanation}<Cite url={ai.fitSourceUrl} /></p>
          {ai.products.length > 0 && (
            <div><span className="text-xs font-medium text-slate-500">{t('leadEngineX.research.products')}: </span>
              {ai.products.map((p, i) => <span key={i} className="mr-2">{p.value}<Cite url={p.sourceUrl} /></span>)}</div>
          )}
          {ai.industry && <div><span className="text-xs font-medium text-slate-500">{t('leadEngineX.research.industry')}: </span>{ai.industry.value}<Cite url={ai.industry.sourceUrl} /></div>}
          <div><span className="text-xs font-medium text-slate-500">{t('leadEngineX.research.companySize')}: </span>
            {ai.companySize ? <>{ai.companySize.value}<Cite url={ai.companySize.sourceUrl} /></> : <span className="text-slate-500">{t('leadEngineX.research.notStated')}</span>}</div>
          {ai.needs.length > 0 && (
            <div><span className="text-xs font-medium text-slate-500">{t('leadEngineX.research.needs')}: </span>
              {ai.needs.map((p, i) => <span key={i} className="mr-2">{p.value}<Cite url={p.sourceUrl} /></span>)}</div>
          )}
          {ai.pitch && <blockquote className="whitespace-pre-wrap rounded-md border-l-4 border-accent-400 bg-accent-50/50 px-3 py-2 text-slate-800">{ai.pitch}</blockquote>}
          <p className="text-[11px] text-slate-500">{t('leadEngineX.research.disclaimer')}</p>
        </div>
      )}
    </section>
  );
}
