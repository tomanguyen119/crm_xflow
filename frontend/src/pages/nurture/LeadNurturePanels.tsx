import { useEffect, useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { GitMerge, UserPlus } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { formatDateTime } from '@/lib/format';
import { useApiMutation, useApiQuery } from '@/lib/hooks';
import { enumLabel, tx } from '@/lib/i18n-helpers';
import {
  MERGE_FIELDS, conflictingFields, fieldText, fillableFields,
  type EnrichmentLog, type LeadMergeResult, type MergeCandidate, type NurtureEnrollment,
} from '@/lib/nurture';
import { LeadNurturePerms, P } from '@/lib/permissions';
import type { Lead } from '@/types/models';
import { Badge } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { Card } from '@/components/ui/Card';
import { Modal } from '@/components/ui/Modal';
import { EmptyState, QueryView } from '@/components/ui/states';
import { COMPANY_CHECK_STEPS, CompanyCheckButton, CompanyCheckLine, enrichStepLabel } from '@/pages/leadengine/LeadEngineEnrichment';
import { EnrollDialog, EnrollmentTimelineDialog, NurtureBadge, exitReasonLabel, sourceLabel } from './NurtureShared';

const fieldLabel = (f: string) => tx(`leadNurture.mergeField.${f}`, { defaultValue: f });

/** Nurture enrollments of a lead (lead detail page): progress, next step, timeline, enroll / exit / replied. */
export function LeadNurturePanel({ leadId }: { leadId: number }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const q = useApiQuery<NurtureEnrollment[]>(['nurture', 'lead', leadId], `leads/${leadId}/nurture`);
  const [open, setOpen] = useState<number | null>(null);
  const [enroll, setEnroll] = useState(false);
  return (
    <Card title={t('leadNurture.panelTitle')} actions={can(LeadNurturePerms.NurtureEnroll) && <Button size="sm" variant="secondary" icon={<UserPlus className="h-4 w-4" />} onClick={() => setEnroll(true)}>{t('leadNurture.enroll')}</Button>}>
      <QueryView query={q} empty={(d) => d.length === 0}>
        {(list) => (
          <ul className="divide-y divide-slate-100" data-testid="lead-nurture">
            {list.map((e) => (
              <li key={e.id} className="py-2">
                <button type="button" className="w-full text-left" onClick={() => setOpen(e.id)}>
                  <div className="flex items-center justify-between gap-2">
                    <span className="font-medium text-slate-800 hover:underline">{e.sequenceName}</span>
                    <NurtureBadge code={e.status} />
                  </div>
                  <div className="mt-0.5 text-xs text-slate-500">
                    {t('leadNurture.progressOf', { sent: e.stepsSent, total: e.stepCount })} · {sourceLabel(e.source)}
                    {e.status === 'ACTIVE' && e.nextDueAt && <> · {t('leadNurture.nextShort', { date: formatDateTime(e.nextDueAt) })}</>}
                    {e.exitReason && <> · {exitReasonLabel(e.exitReason)}</>}
                  </div>
                </button>
              </li>
            ))}
          </ul>
        )}
      </QueryView>
      <EnrollmentTimelineDialog enrollmentId={open} onClose={() => setOpen(null)} />
      <EnrollDialog open={enroll} onClose={() => setEnroll(false)} leadId={leadId} />
    </Card>
  );
}

function RefLink({ e }: { e: EnrichmentLog }) {
  if (!e.refEntityType || !e.refEntityId) return null;
  const label = e.refLabel ?? `#${e.refEntityId}`;
  const to = e.refEntityType === 'LEAD' ? `/leads/${e.refEntityId}` : e.refEntityType === 'CUSTOMER' ? `/customers/${e.refEntityId}` : null;
  return to ? <Link className="text-brand-700 hover:underline" to={to}>{label}</Link> : <span className="text-slate-700">{label}</span>;
}

/** Intake enrichment log: normalisation, derived company domain, matches, assignment decision, merges. */
export function LeadEnrichmentCard({ leadId }: { leadId: number }) {
  const { t } = useTranslation();
  const q = useApiQuery<EnrichmentLog[]>(['leads', leadId, 'enrichment'], `leads/${leadId}/enrichment`);
  return (
    <Card title={t('leadNurture.enrichmentTitle')} actions={<CompanyCheckButton leadId={leadId} />}>
      <QueryView query={q} empty={(d) => d.length === 0}>
        {(list) => (
          <ul className="space-y-2 text-sm" data-testid="lead-enrichment">
            {list.map((e) => (
              <li key={e.id}>
                <div className="flex items-start justify-between gap-2">
                  <span className="font-medium text-slate-700">{enrichStepLabel(e.step)}</span>
                  <span className="shrink-0 text-xs text-slate-400">{formatDateTime(e.createdAt)}</span>
                </div>
                {(COMPANY_CHECK_STEPS as readonly string[]).includes(e.step) ? <CompanyCheckLine e={e} /> : (e.oldValue || e.newValue) && (
                  <div className="text-xs text-slate-600">
                    {e.step === 'ASSIGNMENT'
                      ? <>{tx(`leadNurture.assignMethod.${e.oldValue}`, { defaultValue: e.oldValue ?? '' })}{e.newValue ? ` → ${e.newValue}` : ''}</>
                      : <>{e.field && <span className="text-slate-500">{fieldLabel(e.field)}: </span>}{e.oldValue && <span className="line-through">{e.oldValue}</span>}{e.oldValue && e.newValue ? ' → ' : ''}{e.newValue}</>}
                  </div>
                )}
                {e.refEntityType && e.step !== 'ASSIGNMENT' && <div className="text-xs"><RefLink e={e} /></div>}
                {e.detail && <div className="text-xs text-slate-500">{e.detail}</div>}
              </li>
            ))}
          </ul>
        )}
      </QueryView>
    </Card>
  );
}

/** Duplicate suggestions with a side-by-side comparison; merging moves activities, tasks, files and opportunities to the lead that is kept. */
export function LeadMergeDialog({ open, onClose, lead }: { open: boolean; onClose: () => void; lead: Lead }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const navigate = useNavigate();
  const q = useApiQuery<MergeCandidate[]>(['leads', lead.id, 'merge-candidates'], open ? `leads/${lead.id}/merge-candidates` : null);
  const [selected, setSelected] = useState<MergeCandidate | null>(null);
  const [keepCurrent, setKeepCurrent] = useState(true);
  const [choice, setChoice] = useState<Record<string, 'keep' | 'other'>>({});
  const [result, setResult] = useState<LeadMergeResult | null>(null);
  useEffect(() => { if (open) { setSelected(null); setKeepCurrent(true); setChoice({}); setResult(null); } }, [open]);
  const current = lead as unknown as Record<string, unknown>;
  const kept = keepCurrent ? current : selected?.fields ?? {};
  const merged = keepCurrent ? selected?.fields ?? {} : current;
  const conflicts = selected ? conflictingFields(kept, merged) : [];
  const fills = selected ? fillableFields(kept, merged) : [];
  const merge = useApiMutation({
    fn: () => {
      const target = keepCurrent ? lead.id : selected!.id;
      const source = keepCurrent ? selected!.id : lead.id;
      return api.post<LeadMergeResult>(`leads/${target}/merge`, { sourceLeadId: source, takeFromSource: conflicts.filter((f) => choice[f] === 'other') });
    },
    invalidate: [['leads'], ['activities'], ['tasks'], ['nurture']],
    success: t('leadNurture.merged'),
    onSuccess: (r) => setResult(r),
  });
  const canMerge = can(LeadNurturePerms.LeadsMerge) && can(P.LeadsUpdate);
  return (
    <Modal open={open} onClose={onClose} size="xl" title={t('leadNurture.mergeTitle')}
      footer={result
        ? <><Button variant="secondary" onClick={onClose}>{t('common.close')}</Button>{result.targetLeadId !== lead.id && <Button onClick={() => { onClose(); navigate(`/leads/${result.targetLeadId}`); }}>{t('leadNurture.openKept')}</Button>}</>
        : <><Button variant="secondary" onClick={selected ? () => setSelected(null) : onClose}>{selected ? t('common.back') : t('common.close')}</Button>
          {selected && canMerge && <Button icon={<GitMerge className="h-4 w-4" />} loading={merge.isPending} disabled={!selected.mergeable} onClick={() => merge.mutate()}>{t('leadNurture.mergeNow')}</Button>}</>}>
      {result ? (
        <div className="space-y-1 text-sm" data-testid="merge-result">
          <p className="font-medium text-slate-800">{t('leadNurture.mergeDone')}</p>
          <p>{t('leadNurture.mergeMoved', { activities: result.activitiesMoved, tasks: result.tasksMoved, files: result.filesMoved, opportunities: result.opportunitiesMoved })}</p>
          {result.fieldsUpdated.length > 0 && <p>{t('leadNurture.mergeFields', { fields: result.fieldsUpdated.map(fieldLabel).join(', ') })}</p>}
        </div>
      ) : !selected ? (
        <QueryView query={q}>
          {(list) => list.length === 0 ? <EmptyState message={t('leadNurture.noCandidates')} /> : (
            <ul className="divide-y divide-slate-100" data-testid="merge-candidates">
              {list.map((c) => (
                <li key={c.id} className="flex items-center gap-3 py-2">
                  <div className="min-w-0 flex-1">
                    <div className="flex flex-wrap items-center gap-2">
                      <Link className="font-medium text-brand-700 hover:underline" to={`/leads/${c.id}`}>{c.code}</Link>
                      <span className="text-slate-800">{c.fullName}</span>
                      {c.status && <Badge>{enumLabel('leadStatus', c.status)}</Badge>}
                      <Badge tone={c.confidence >= 70 ? 'danger' : c.confidence >= 40 ? 'warning' : 'neutral'}>{t('leadNurture.confidence', { n: c.confidence })}</Badge>
                    </div>
                    <div className="text-xs text-slate-500">{[c.companyName, c.email, c.phone, c.ownerName].filter(Boolean).join(' · ')}</div>
                    <div className="mt-0.5 flex flex-wrap gap-1">{c.reasons.map((r) => <Badge key={r} tone="info">{tx(`leadNurture.matchReason.${r}`, { defaultValue: r })}</Badge>)}</div>
                  </div>
                  <Button size="sm" variant="secondary" onClick={() => setSelected(c)}>{t('leadNurture.compare')}</Button>
                </li>
              ))}
            </ul>
          )}
        </QueryView>
      ) : (
        <div className="space-y-3" data-testid="merge-compare">
          {!selected.mergeable && <p className="rounded-md bg-amber-50 p-2 text-sm text-amber-800">{t('leadNurture.notMergeable')}</p>}
          {!canMerge && <p className="rounded-md bg-slate-50 p-2 text-sm text-slate-600">{t('leadNurture.mergeNoPermission')}</p>}
          <div className="flex flex-wrap gap-4 text-sm">
            <span className="font-medium text-slate-700">{t('leadNurture.keepWhich')}</span>
            <label className="flex items-center gap-1.5"><input type="radio" checked={keepCurrent} onChange={() => { setKeepCurrent(true); setChoice({}); }} />{t('leadNurture.keepThis', { code: lead.code })}</label>
            <label className="flex items-center gap-1.5"><input type="radio" checked={!keepCurrent} disabled={lead.status === 'CONVERTED'} onChange={() => { setKeepCurrent(false); setChoice({}); }} />{t('leadNurture.keepThis', { code: selected.code })}</label>
          </div>
          <div className="overflow-x-auto">
            <table className="min-w-full text-sm">
              <thead className="bg-slate-50 text-xs text-slate-500">
                <tr><th className="px-2 py-1 text-left">{t('leadNurture.field')}</th><th className="px-2 py-1 text-left">{t('leadNurture.keptValue')}</th><th className="px-2 py-1 text-left">{t('leadNurture.mergedValue')}</th></tr>
              </thead>
              <tbody className="divide-y divide-slate-100">
                {MERGE_FIELDS.filter((f) => fieldText(kept[f]) !== '' || fieldText(merged[f]) !== '').map((f) => {
                  const conflict = conflicts.includes(f);
                  const fill = fills.includes(f);
                  const useOther = choice[f] === 'other';
                  return (
                    <tr key={f} className={conflict ? 'bg-amber-50/50' : undefined}>
                      <td className="px-2 py-1 font-medium text-slate-600">{fieldLabel(f)}</td>
                      <td className="px-2 py-1">
                        {conflict ? <label className="flex items-center gap-1.5"><input type="radio" name={`f-${f}`} checked={!useOther} onChange={() => setChoice({ ...choice, [f]: 'keep' })} />{fieldText(kept[f])}</label> : fieldText(kept[f]) || '—'}
                      </td>
                      <td className="px-2 py-1">
                        {conflict ? <label className="flex items-center gap-1.5"><input type="radio" name={`f-${f}`} checked={useOther} onChange={() => setChoice({ ...choice, [f]: 'other' })} />{fieldText(merged[f])}</label>
                          : <span className={fill ? 'text-accent-700' : 'text-slate-500'}>{fieldText(merged[f]) || '—'}{fill && ` (${t('leadNurture.willFill')})`}</span>}
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
          <p className="text-xs text-slate-500">{t('leadNurture.mergeHint')}</p>
        </div>
      )}
    </Modal>
  );
}
