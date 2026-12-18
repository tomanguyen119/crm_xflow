import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { X } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api, type Paged } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { formatDateTime } from '@/lib/format';
import { normalizePaged, useApiMutation, useApiQuery } from '@/lib/hooks';
import { enumLabel, tx } from '@/lib/i18n-helpers';
import { skipReasonKey, type NurtureEnrollResult, type NurtureSequenceListItem, type NurtureTimeline } from '@/lib/nurture';
import { LeadNurturePerms } from '@/lib/permissions';
import { useQuery } from '@tanstack/react-query';
import type { Lead } from '@/types/models';
import type { SegmentItem } from '@/types/marketing';
import { Badge, type Tone } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { DataTable } from '@/components/ui/DataTable';
import { Field, Select } from '@/components/ui/form';
import { Modal, PromptDialog } from '@/components/ui/Modal';
import { QueryView } from '@/components/ui/states';
import { EntityPicker } from '@/components/shared/EntityPicker';

const tones: Record<string, Tone> = {
  DRAFT: 'neutral', ACTIVE: 'success', PAUSED: 'warning', ARCHIVED: 'neutral', COMPLETED: 'brand', EXITED: 'neutral',
  PENDING: 'warning', SENT: 'success', SKIPPED: 'neutral', FAILED: 'danger',
};

/** Badge of a sequence / enrollment / step-run status (labels under leadNurture.status). */
export function NurtureBadge({ code }: { code: string | null | undefined }) {
  if (!code) return <span className="text-slate-400">—</span>;
  return <Badge tone={tones[code] ?? 'neutral'}>{tx(`leadNurture.status.${code}`, { defaultValue: code })}</Badge>;
}

export const exitReasonLabel = (r: string | null | undefined) => (r ? tx(`leadNurture.exitReason.${r}`, { defaultValue: r }) : '—');
export const eventLabel = (e: string) => tx(`leadNurture.event.${e}`, { defaultValue: e });
export const sourceLabel = (s: string) => tx(`leadNurture.source.${s}`, { defaultValue: s });
export function skipLabel(reason: string | null | undefined): string {
  if (!reason) return '';
  const { key, status } = skipReasonKey(reason);
  if (status) return tx('leadNurture.enrollSkip.LEAD_STATUS', { status: enumLabel('leadStatus', status) });
  return tx(`leadNurture.enrollSkip.${key}`, { defaultValue: enumLabel('skipReason', key) });
}

/** Timeline of one enrollment: events and the per-step runs with their open / click counts; exit and "replied" actions. */
export function EnrollmentTimelineDialog({ enrollmentId, onClose }: { enrollmentId: number | null; onClose: () => void }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const q = useApiQuery<NurtureTimeline>(['nurture', 'enrollment', enrollmentId], enrollmentId ? `marketing/nurture-enrollments/${enrollmentId}` : null);
  const [action, setAction] = useState<null | 'exit' | 'replied'>(null);
  const inv = [['nurture'], ['activities']];
  const exit = useApiMutation<string>({ fn: (note) => api.post(`marketing/nurture-enrollments/${enrollmentId}/exit`, { note: note || null }), invalidate: inv, success: t('leadNurture.exited'), onSuccess: () => setAction(null) });
  const replied = useApiMutation<string>({ fn: (note) => api.post(`marketing/nurture-enrollments/${enrollmentId}/replied`, { note: note || null }), invalidate: inv, success: t('leadNurture.markedReplied'), onSuccess: () => setAction(null) });
  return (
    <Modal open={enrollmentId !== null} onClose={onClose} size="xl" title={t('leadNurture.timelineTitle')}>
      <QueryView query={q}>
        {(d) => (
          <div className="space-y-4" data-testid="nurture-timeline">
            <div className="flex flex-wrap items-center gap-2 text-sm">
              <span className="font-semibold text-slate-800">{d.enrollment.sequenceName}</span>
              <NurtureBadge code={d.enrollment.status} />
              <span className="text-slate-500">·</span>
              <Link className="text-brand-700 hover:underline" to={`/leads/${d.enrollment.leadId}`}>{[d.enrollment.leadCode, d.enrollment.leadName].filter(Boolean).join(' · ')}</Link>
              {d.enrollment.exitReason && <Badge>{exitReasonLabel(d.enrollment.exitReason)}</Badge>}
              <span className="ml-auto flex gap-2">
                {d.enrollment.status === 'ACTIVE' && can(LeadNurturePerms.NurtureEnroll) && <>
                  <Button size="sm" variant="secondary" onClick={() => setAction('replied')}>{t('leadNurture.markReplied')}</Button>
                  <Button size="sm" variant="secondary" icon={<X className="h-4 w-4" />} onClick={() => setAction('exit')}>{t('leadNurture.exit')}</Button>
                </>}
              </span>
            </div>
            {d.enrollment.status === 'ACTIVE' && d.enrollment.nextDueAt && (
              <p className="text-sm text-slate-600">{t('leadNurture.nextStepAt', { step: d.enrollment.nextStepOrder ?? '', name: d.enrollment.nextStepName ?? enumLabel('channel', d.enrollment.nextStepChannel), date: formatDateTime(d.enrollment.nextDueAt) })}</p>
            )}
            <div>
              <h3 className="mb-1 text-xs font-semibold uppercase text-slate-500">{t('leadNurture.runs')}</h3>
              <DataTable rows={d.runs} rowKey={(r) => r.id} empty={t('leadNurture.noRuns')} columns={[
                { key: 'step', header: t('leadNurture.step'), render: (r) => `${r.stepOrder}. ${r.stepName ?? enumLabel('channel', r.channel)}` },
                { key: 'channel', header: t('leadNurture.channel'), render: (r) => enumLabel('channel', r.channel) },
                { key: 'recipient', header: t('leadNurture.recipient') },
                { key: 'status', header: t('common.status'), render: (r) => <span className="flex flex-col gap-0.5"><NurtureBadge code={r.status} />{r.skipReason && <span className="text-xs text-slate-500">{skipLabel(r.skipReason)}</span>}{r.error && <span className="text-xs text-red-600">{r.error}</span>}</span> },
                { key: 'processedAt', header: t('leadNurture.processedAt'), render: (r) => formatDateTime(r.processedAt) },
                { key: 'opens', header: t('leadNurture.opened'), align: 'right', render: (r) => r.openCount },
                { key: 'clicks', header: t('leadNurture.clicked'), align: 'right', render: (r) => r.clickCount },
              ]} />
            </div>
            <div>
              <h3 className="mb-1 text-xs font-semibold uppercase text-slate-500">{t('leadNurture.events')}</h3>
              <ol className="space-y-1.5 border-l border-slate-200 pl-4">
                {d.events.map((e) => (
                  <li key={e.id} className="text-sm">
                    <span className="mr-2 text-xs tabular-nums text-slate-500">{formatDateTime(e.occurredAt)}</span>
                    <span className="font-medium text-slate-800">{eventLabel(e.eventType)}</span>
                    {e.stepOrder != null && <span className="text-slate-600"> · {t('leadNurture.stepN', { n: e.stepOrder })}{e.stepName ? ` (${e.stepName})` : ''}</span>}
                    {e.userName && <span className="text-slate-500"> · {e.userName}</span>}
                    {e.detail && <div className="break-all text-xs text-slate-500">{e.detail}</div>}
                  </li>
                ))}
              </ol>
            </div>
          </div>
        )}
      </QueryView>
      <PromptDialog open={action === 'exit'} onClose={() => setAction(null)} title={t('leadNurture.exitTitle')} label={t('leadNurture.note')} loading={exit.isPending} danger onSubmit={(v) => exit.mutate(v)} />
      <PromptDialog open={action === 'replied'} onClose={() => setAction(null)} title={t('leadNurture.markReplied')} label={t('leadNurture.note')} loading={replied.isPending} onSubmit={(v) => replied.mutate(v)}>
        <p className="mb-2 text-sm text-slate-600">{t('leadNurture.repliedHint')}</p>
      </PromptDialog>
    </Modal>
  );
}

/** Result list of an enroll request (enrolled count + skipped leads with reasons). */
function EnrollResultView({ r }: { r: NurtureEnrollResult }) {
  const { t } = useTranslation();
  return (
    <div className="space-y-2 text-sm" data-testid="enroll-result">
      <p className="font-medium text-slate-800">{t('leadNurture.enrolledCount', { count: r.enrolled })}</p>
      {r.skipped.length > 0 && (
        <div>
          <p className="text-slate-600">{t('leadNurture.skippedCount', { count: r.skipped.length })}</p>
          <ul className="mt-1 max-h-48 list-disc overflow-y-auto pl-5 text-slate-600">
            {r.skipped.map((s) => <li key={s.leadId}><Link className="text-brand-700 hover:underline" to={`/leads/${s.leadId}`}>#{s.leadId}</Link>: {skipLabel(s.reason)}</li>)}
          </ul>
        </div>
      )}
    </div>
  );
}

/**
 * Enroll leads in a sequence. Either `sequenceId` is fixed (sequence page: pick leads or a segment) or `leadId` is fixed (lead page: pick a sequence).
 */
export function EnrollDialog({ open, onClose, sequenceId, leadId }: { open: boolean; onClose: () => void; sequenceId?: number; leadId?: number }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const [seq, setSeq] = useState<number | null>(sequenceId ?? null);
  const [mode, setMode] = useState<'leads' | 'segment'>('leads');
  const [leads, setLeads] = useState<{ id: number; label: string }[]>([]);
  const [segmentId, setSegmentId] = useState<number | null>(null);
  const [touched, setTouched] = useState(false);
  const [result, setResult] = useState<NurtureEnrollResult | null>(null);
  useEffect(() => {
    if (open) { setSeq(sequenceId ?? null); setMode('leads'); setLeads([]); setSegmentId(null); setTouched(false); setResult(null); }
  }, [open, sequenceId]);
  const sequences = useQuery({
    queryKey: ['nurture', 'sequences', 'enrollable'],
    queryFn: () => api.get<Paged<NurtureSequenceListItem>>('marketing/nurture-sequences', { page: 1, pageSize: 100 }).then((d) => normalizePaged(d).items.filter((s) => s.status === 'ACTIVE' || s.status === 'PAUSED')),
    enabled: open && sequenceId === undefined,
  });
  const enroll = useApiMutation({
    fn: () => api.post<NurtureEnrollResult>(`marketing/nurture-sequences/${seq}/enroll`,
      mode === 'segment' ? { segmentId } : { leadIds: leadId !== undefined ? [leadId] : leads.map((l) => l.id) }),
    invalidate: [['nurture'], ['marketing/nurture-sequences']],
    success: false,
    onSuccess: (r) => setResult(r),
  });
  const missing = !seq || (mode === 'segment' ? !segmentId : leadId === undefined && leads.length === 0);
  const canSegment = sequenceId !== undefined && can(LeadNurturePerms.NurtureManage);
  return (
    <Modal open={open} onClose={onClose} size="lg" title={t('leadNurture.enrollTitle')}
      footer={result ? <Button onClick={onClose}>{t('common.close')}</Button> : <>
        <Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button>
        <Button loading={enroll.isPending} onClick={() => { setTouched(true); if (!missing) enroll.mutate(); }}>{t('leadNurture.enroll')}</Button>
      </>}>
      {result ? <EnrollResultView r={result} /> : (
        <div className="space-y-3">
          {sequenceId === undefined && (
            <Field label={t('leadNurture.sequence')} required error={touched && !seq ? t('validation.required') : undefined}>
              <Select value={seq ?? ''} onChange={(e) => setSeq(e.target.value ? Number(e.target.value) : null)}>
                <option value="">{t('common.select')}</option>
                {(sequences.data ?? []).map((s) => <option key={s.id} value={s.id}>{s.name}{s.status === 'PAUSED' ? ` (${tx('leadNurture.status.PAUSED')})` : ''}</option>)}
              </Select>
            </Field>
          )}
          {sequenceId !== undefined && canSegment && (
            <div className="flex gap-4 text-sm">
              <label className="flex items-center gap-1.5"><input type="radio" checked={mode === 'leads'} onChange={() => setMode('leads')} />{t('leadNurture.byLeads')}</label>
              <label className="flex items-center gap-1.5"><input type="radio" checked={mode === 'segment'} onChange={() => setMode('segment')} />{t('leadNurture.bySegment')}</label>
            </div>
          )}
          {leadId === undefined && mode === 'leads' && (
            <Field label={t('leadNurture.leads')} required hint={t('leadNurture.leadsHint')} error={touched && leads.length === 0 ? t('validation.required') : undefined}>
              <EntityPicker<Lead> key={leads.length} path="leads" value={null} placeholder={t('leadNurture.searchLead')}
                getLabel={(l) => [l.code, l.fullName || l.companyName].filter(Boolean).join(' · ')} getDescription={(l) => [l.companyName, l.email ?? l.phone].filter(Boolean).join(' · ')}
                onChange={(id, l) => { if (id && l && !leads.some((x) => x.id === id)) setLeads([...leads, { id, label: [l.code, l.fullName || l.companyName].filter(Boolean).join(' · ') }]); }} />
              {leads.length > 0 && (
                <div className="mt-2 flex flex-wrap gap-1.5">
                  {leads.map((l) => (
                    <span key={l.id} className="inline-flex items-center gap-1 rounded-full bg-slate-100 px-2 py-0.5 text-xs">
                      {l.label}
                      <button type="button" aria-label={t('common.delete')} onClick={() => setLeads(leads.filter((x) => x.id !== l.id))}><X className="h-3 w-3" /></button>
                    </span>
                  ))}
                </div>
              )}
            </Field>
          )}
          {mode === 'segment' && (
            <Field label={t('leadNurture.segment')} required hint={t('leadNurture.segmentHint')} error={touched && !segmentId ? t('validation.required') : undefined}>
              <EntityPicker<SegmentItem> path="marketing/segments" value={segmentId} extraQuery={{ entityType: 'LEAD' }} onChange={(id) => setSegmentId(id)} getLabel={(s) => s.name} lookupById={false} />
            </Field>
          )}
          <p className="text-xs text-slate-500">{t('leadNurture.enrollHint')}</p>
        </div>
      )}
    </Modal>
  );
}
