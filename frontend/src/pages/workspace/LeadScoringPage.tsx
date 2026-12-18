import { useEffect, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Calculator, RefreshCcw, RotateCcw } from 'lucide-react';
import clsx from 'clsx';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { CompanySizes, ProductLines, RequestTypes } from '@/lib/codes';
import { formatDateTime } from '@/lib/format';
import { useApiMutation } from '@/lib/hooks';
import { enumLabel } from '@/lib/i18n-helpers';
import {
  KEYWORD_LISTS, parseKeywords, SCORING_CRITERIA, validateScoring, weightsTotal,
  type KeywordList, type LeadRescoreResult, type LeadScoreResult, type LeadScoringConfig, type LeadScoringSettings,
} from '@/lib/workspace';
import { Badge, GradeBadge } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { Card, PageHeader } from '@/components/ui/Card';
import { Checkbox, EnumSelect, Field, Input, Select, Textarea } from '@/components/ui/form';
import { ConfirmDialog } from '@/components/ui/Modal';
import { ErrorState, LoadingState } from '@/components/ui/states';

interface Draft { weights: Record<string, string>; hotThreshold: string; warmThreshold: string; qualifiedThreshold: string; lists: Record<KeywordList, string> }

const toDraft = (c: LeadScoringConfig): Draft => ({
  weights: Object.fromEntries(SCORING_CRITERIA.map((k) => [k, String(c.weights[k] ?? 0)])),
  hotThreshold: String(c.hotThreshold), warmThreshold: String(c.warmThreshold), qualifiedThreshold: String(c.qualifiedThreshold),
  lists: Object.fromEntries(KEYWORD_LISTS.map((k) => [k, c[k].join('\n')])) as Record<KeywordList, string>,
});

const toConfig = (d: Draft): LeadScoringConfig => ({
  weights: Object.fromEntries(SCORING_CRITERIA.map((k) => [k, Number(d.weights[k])])),
  hotThreshold: Number(d.hotThreshold), warmThreshold: Number(d.warmThreshold), qualifiedThreshold: Number(d.qualifiedThreshold),
  needKeywords: parseKeywords(d.lists.needKeywords), decisionTitles: parseKeywords(d.lists.decisionTitles),
  conBaseIndustryKeywords: parseKeywords(d.lists.conBaseIndustryKeywords), landCoreIndustryKeywords: parseKeywords(d.lists.landCoreIndustryKeywords),
});

interface Sample {
  productLine: string; industry: string; companySize: string; employeeCount: string; requestType: string; companyName: string; email: string; phone: string;
  website: string; needs: string; message: string; budget: string; hasDecisionMaker: string; jobTitle: string; interactionCount: string; marketingConsent: boolean;
}
const emptySample: Sample = {
  productLine: '', industry: '', companySize: '', employeeCount: '', requestType: 'DEMO', companyName: '', email: '', phone: '', website: '', needs: '', message: '',
  budget: '', hasDecisionMaker: '', jobTitle: '', interactionCount: '0', marketingConsent: false,
};
const num = (s: string) => (s.trim() === '' ? null : Number(s));
const toInput = (s: Sample) => ({
  productLine: s.productLine || null, industry: s.industry || null, companySize: s.companySize || null, employeeCount: num(s.employeeCount), requestType: s.requestType,
  companyName: s.companyName || null, email: s.email || null, phone: s.phone || null, website: s.website || null, needs: s.needs || null, message: s.message || null,
  budget: num(s.budget), hasDecisionMaker: s.hasDecisionMaker === '' ? null : s.hasDecisionMaker === 'true', jobTitle: s.jobTitle || null,
  interactionCount: Number(s.interactionCount) || 0, marketingConsent: s.marketingConsent,
});

/** Lead-scoring rules (weights, grade thresholds, keyword lists) editable by administrators, with a preview and a re-score of open leads. */
export default function LeadScoringPage() {
  const { t } = useTranslation();
  const q = useQuery({ queryKey: ['settings', 'lead-scoring'], queryFn: () => api.get<LeadScoringSettings>('settings/lead-scoring') });
  const [d, setD] = useState<Draft | null>(null);
  const [touched, setTouched] = useState(false);
  const [sample, setSample] = useState<Sample>(emptySample);
  const [preview, setPreview] = useState<LeadScoreResult | null>(null);
  const [rescored, setRescored] = useState<LeadRescoreResult | null>(null);
  const [confirm, setConfirm] = useState<'reset' | 'rescore' | null>(null);
  useEffect(() => { if (q.data) setD(toDraft(q.data.config)); }, [q.data]);

  const invalidate = [['settings', 'lead-scoring']];
  const save = useApiMutation({ fn: () => api.put<LeadScoringSettings>('settings/lead-scoring', toConfig(d!)), invalidate, success: t('workspace.scoring.saved') });
  const reset = useApiMutation({ fn: () => api.post<LeadScoringSettings>('settings/lead-scoring/reset'), invalidate, success: t('workspace.scoring.resetDone'), onSuccess: () => setConfirm(null) });
  const runPreview = useApiMutation({
    fn: () => api.post<LeadScoreResult>('settings/lead-scoring/preview', { config: toConfig(d!), input: toInput(sample) }), success: false, onSuccess: setPreview,
  });
  const rescore = useApiMutation({
    fn: () => api.post<LeadRescoreResult>('settings/lead-scoring/rescore'), invalidate: [['leads']],
    success: (r) => t('workspace.scoring.rescoreDone', { scanned: r.scanned, changed: r.changed }), onSuccess: (r) => { setRescored(r); setConfirm(null); },
  });

  if (q.isLoading || (!d && !q.error)) return <LoadingState />;
  if (q.error || !q.data || !d) return <ErrorState error={q.error} onRetry={() => void q.refetch()} />;

  const config = toConfig(d);
  const errors = validateScoring(config);
  const err = (k: keyof typeof errors) => (touched && errors[k] ? t(errors[k] as never) : undefined);
  const total = weightsTotal(config.weights);
  const dirty = JSON.stringify(config) !== JSON.stringify(toConfig(toDraft(q.data.config)));
  const setS = (patch: Partial<Sample>) => setSample((s) => ({ ...s, ...patch }));
  const submit = () => { setTouched(true); if (!Object.keys(errors).length) save.mutate(); };

  return (
    <div>
      <PageHeader title={t('workspace.scoring.title')} subtitle={t('workspace.scoring.subtitle')}
        actions={<div className="flex flex-wrap gap-2">
          <Button variant="ghost" icon={<RotateCcw className="h-4 w-4" />} disabled={q.data.isDefault} onClick={() => setConfirm('reset')}>{t('workspace.scoring.reset')}</Button>
          <Button variant="secondary" icon={<RefreshCcw className="h-4 w-4" />} disabled={dirty} title={dirty ? t('workspace.scoring.saveFirst') : undefined} onClick={() => setConfirm('rescore')}>{t('workspace.scoring.rescore')}</Button>
          <Button disabled={!dirty} loading={save.isPending} onClick={submit}>{t('common.save')}</Button>
        </div>} />
      <p className="mb-4 text-sm text-slate-500">
        {q.data.isDefault ? <Badge tone="info">{t('workspace.scoring.usingDefaults')}</Badge> : t('workspace.scoring.lastUpdated', { at: formatDateTime(q.data.updatedAt) })}
      </p>
      <div className="grid grid-cols-1 gap-4 xl:grid-cols-2">
        <Card title={t('workspace.scoring.weights')} actions={<span className={clsx('text-sm font-semibold', total === 100 ? 'text-emerald-700' : 'text-red-600')} data-testid="weights-total">{t('workspace.scoring.total', { total })}</span>}>
          <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
            {SCORING_CRITERIA.map((k) => (
              <Field key={k} label={t(`workspace.scoring.criteria.${k}` as never)} hint={t('workspace.scoring.defaultValue', { value: q.data.defaults.weights[k] })}>
                <Input type="number" min={0} max={100} value={d.weights[k]} invalid={!!err('weights')} aria-label={k}
                  onChange={(e) => setD({ ...d, weights: { ...d.weights, [k]: e.target.value } })} />
              </Field>
            ))}
          </div>
          {err('weights') && <p className="mt-2 text-sm text-red-600" role="alert">{err('weights')}</p>}
        </Card>
        <Card title={t('workspace.scoring.thresholds')}>
          <div className="grid grid-cols-1 gap-3 sm:grid-cols-3">
            {(['hotThreshold', 'warmThreshold', 'qualifiedThreshold'] as const).map((k) => (
              <Field key={k} label={t(`workspace.scoring.${k}` as never)} error={err(k)} hint={t('workspace.scoring.defaultValue', { value: q.data.defaults[k] })}>
                <Input type="number" min={1} max={100} value={d[k]} invalid={!!err(k)} onChange={(e) => setD({ ...d, [k]: e.target.value })} />
              </Field>
            ))}
          </div>
          <p className="mt-3 text-xs text-slate-500">{t('workspace.scoring.thresholdsHint')}</p>
        </Card>
        <Card title={t('workspace.scoring.keywords')} className="xl:col-span-2">
          <p className="mb-3 text-xs text-slate-500">{t('workspace.scoring.keywordsHint')}</p>
          <div className="grid grid-cols-1 gap-3 md:grid-cols-2 xl:grid-cols-4">
            {KEYWORD_LISTS.map((k) => (
              <Field key={k} label={`${t(`workspace.scoring.lists.${k}` as never)} (${config[k].length})`} error={err(k)}>
                <Textarea rows={8} value={d.lists[k]} invalid={!!err(k)} onChange={(e) => setD({ ...d, lists: { ...d.lists, [k]: e.target.value } })} />
              </Field>
            ))}
          </div>
        </Card>
        <Card title={t('workspace.scoring.preview')} className="xl:col-span-2"
          actions={<Button size="sm" icon={<Calculator className="h-4 w-4" />} disabled={Object.keys(errors).length > 0} loading={runPreview.isPending} onClick={() => runPreview.mutate()}>{t('workspace.scoring.runPreview')}</Button>}>
          <p className="mb-3 text-xs text-slate-500">{t('workspace.scoring.previewHint')}</p>
          <div className="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-4">
            <Field label={t('workspace.scoring.sample.productLine')}><EnumSelect group="productLine" codes={ProductLines} placeholder={t('common.none')} value={sample.productLine} onChange={(e) => setS({ productLine: e.target.value })} /></Field>
            <Field label={t('workspace.scoring.sample.requestType')}><EnumSelect group="requestType" codes={RequestTypes} placeholder={false} value={sample.requestType} onChange={(e) => setS({ requestType: e.target.value })} /></Field>
            <Field label={t('workspace.scoring.sample.industry')}><Input value={sample.industry} onChange={(e) => setS({ industry: e.target.value })} /></Field>
            <Field label={t('workspace.scoring.sample.companySize')}>
              <Select value={sample.companySize} onChange={(e) => setS({ companySize: e.target.value })}><option value="">{t('common.none')}</option>{CompanySizes.map((c) => <option key={c} value={c}>{c}</option>)}</Select>
            </Field>
            <Field label={t('workspace.scoring.sample.employeeCount')}><Input type="number" min={0} value={sample.employeeCount} onChange={(e) => setS({ employeeCount: e.target.value })} /></Field>
            <Field label={t('workspace.scoring.sample.companyName')}><Input value={sample.companyName} onChange={(e) => setS({ companyName: e.target.value })} /></Field>
            <Field label={t('common.email')}><Input value={sample.email} onChange={(e) => setS({ email: e.target.value })} /></Field>
            <Field label={t('common.phone')}><Input value={sample.phone} onChange={(e) => setS({ phone: e.target.value })} /></Field>
            <Field label={t('workspace.scoring.sample.website')}><Input value={sample.website} onChange={(e) => setS({ website: e.target.value })} /></Field>
            <Field label={t('workspace.scoring.sample.jobTitle')}><Input value={sample.jobTitle} onChange={(e) => setS({ jobTitle: e.target.value })} /></Field>
            <Field label={t('workspace.scoring.sample.budget')}><Input type="number" min={0} value={sample.budget} onChange={(e) => setS({ budget: e.target.value })} /></Field>
            <Field label={t('workspace.scoring.sample.hasDecisionMaker')}>
              <Select value={sample.hasDecisionMaker} onChange={(e) => setS({ hasDecisionMaker: e.target.value })}>
                <option value="">{t('common.unknown')}</option><option value="true">{t('common.yes')}</option><option value="false">{t('common.no')}</option>
              </Select>
            </Field>
            <Field label={t('workspace.scoring.sample.interactionCount')}><Input type="number" min={0} value={sample.interactionCount} onChange={(e) => setS({ interactionCount: e.target.value })} /></Field>
            <Field label={t('workspace.scoring.sample.needs')} className="sm:col-span-2"><Textarea rows={2} value={sample.needs} onChange={(e) => setS({ needs: e.target.value })} /></Field>
            <Field label={t('workspace.scoring.sample.message')}><Textarea rows={2} value={sample.message} onChange={(e) => setS({ message: e.target.value })} /></Field>
            <div className="flex items-end pb-2"><Checkbox label={t('workspace.scoring.sample.marketingConsent')} checked={sample.marketingConsent} onChange={(e) => setS({ marketingConsent: e.target.checked })} /></div>
          </div>
          {preview && (
            <div className="mt-4 rounded-lg border border-slate-200 p-3" data-testid="score-preview">
              <div className="mb-2 flex flex-wrap items-center gap-3 text-sm">
                <GradeBadge grade={preview.grade} score={preview.score} />
                <Badge tone={preview.qualification === 'QUALIFIED' ? 'success' : 'neutral'}>{enumLabel('leadStatus', preview.qualification)}</Badge>
                <span className="text-slate-500">{t('workspace.scoring.priority')}: {enumLabel('priority', preview.priority)}</span>
              </div>
              <table className="w-full text-sm">
                <tbody>
                  {preview.reasons.map((r) => (
                    <tr key={r.criterion} className="border-t border-slate-100">
                      <td className="py-1 pr-3">{t(`workspace.scoring.criteria.${r.criterion}` as never, { defaultValue: r.criterion })}</td>
                      <td className="py-1 pr-3 tabular-nums">{r.points}/{r.maxPoints}</td>
                      <td className="py-1 text-slate-500">{r.explanation}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </Card>
        {rescored && (
          <Card title={t('workspace.scoring.rescoreResult')} className="xl:col-span-2">
            <p className="text-sm">{t('workspace.scoring.rescoreDone', { scanned: rescored.scanned, changed: rescored.changed })}</p>
            <div className="mt-2 flex gap-2">{Object.entries(rescored.gradeCounts).map(([g, n]) => <span key={g} className="flex items-center gap-1"><GradeBadge grade={g} />{n}</span>)}</div>
          </Card>
        )}
      </div>
      <ConfirmDialog open={confirm !== null} onClose={() => setConfirm(null)} danger={confirm === 'reset'} loading={reset.isPending || rescore.isPending}
        message={confirm === 'reset' ? t('workspace.scoring.resetConfirm') : t('workspace.scoring.rescoreConfirm')}
        onConfirm={() => (confirm === 'reset' ? reset.mutate() : rescore.mutate())} />
    </div>
  );
}
