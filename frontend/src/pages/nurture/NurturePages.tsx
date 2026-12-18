import { useEffect, useMemo, useState } from 'react';
import { useNavigate, useParams } from 'react-router-dom';
import { ArrowDown, ArrowUp, Archive, Pause, Play, Plus, Save, Trash2, UserPlus } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { pct } from '@/lib/campaigns';
import { LeadGrades, Languages, ProductLines } from '@/lib/codes';
import { formatDateTime, formatNumber } from '@/lib/format';
import { useApiMutation, useApiQuery, useListParams, usePaged } from '@/lib/hooks';
import { enumLabel, tx, useEnumLabel } from '@/lib/i18n-helpers';
import {
  NURTURE_MAX_STEPS, NurtureChannels, NurtureEnrollableStatuses, NurtureEnrollmentStatuses, NurtureSequenceStatuses, WEEKDAYS,
  cumulativeOffsets, emptySequence, moveItem, offsetLabel, rate, sequenceBody, toSequenceForm, toggleDay, validateSequence,
  type NurtureEnrollment, type NurtureSequence, type NurtureSequenceForm, type NurtureSequenceListItem, type NurtureStats, type NurtureStep,
} from '@/lib/nurture';
import { LeadNurturePerms } from '@/lib/permissions';
import { Badge } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { Card, PageHeader } from '@/components/ui/Card';
import { DataTable, Pagination } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { Checkbox, EnumSelect, Field, Input, Select, Textarea, Toggle } from '@/components/ui/form';
import { ConfirmDialog, PromptDialog } from '@/components/ui/Modal';
import { Tabs } from '@/components/ui/Tabs';
import { QueryView } from '@/components/ui/states';
import { EntityPicker } from '@/components/shared/EntityPicker';
import { EnrollDialog, EnrollmentTimelineDialog, NurtureBadge, exitReasonLabel, sourceLabel } from './NurtureShared';

interface TemplateItem { id: number; code: string; name: string; channel: string; purpose: string; language: string; isActive: boolean }

// ------------------------------------------------------------------ list
export function NurtureSequencesPage() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const navigate = useNavigate();
  const lp = useListParams();
  const list = usePaged<NurtureSequenceListItem>('marketing/nurture-sequences', lp.query);
  return (
    <div>
      <PageHeader title={t('leadNurture.sequencesTitle')} subtitle={t('leadNurture.sequencesSubtitle')}
        actions={can(LeadNurturePerms.NurtureManage) && <Button icon={<Plus className="h-4 w-4" />} onClick={() => navigate('/marketing/nurture/new')}>{t('leadNurture.createSequence')}</Button>} />
      <Card bodyClassName="p-0">
        <FilterBar search={lp.params.search} onSearch={lp.setSearch} onReset={lp.reset}>
          <FilterItem label={t('common.status')}>
            <Select value={lp.params.filters.status ?? ''} onChange={(e) => lp.setFilter('status', e.target.value)}>
              <option value="">{t('common.all')}</option>
              {NurtureSequenceStatuses.map((s) => <option key={s} value={s}>{tx(`leadNurture.status.${s}`)}</option>)}
            </Select>
          </FilterItem>
        </FilterBar>
        <DataTable<NurtureSequenceListItem> rows={list.data?.items} loading={list.isLoading} fetching={list.isFetching} error={list.error} onRetry={() => void list.refetch()}
          onRowClick={(s) => navigate(`/marketing/nurture/${s.id}`)} empty={t('leadNurture.noSequences')} columns={[
            { key: 'name', header: t('common.name'), render: (s) => <div><div className="font-medium text-slate-900">{s.name}</div>{s.description && <div className="text-xs text-slate-500">{s.description}</div>}</div> },
            { key: 'status', header: t('common.status'), render: (s) => <span className="flex gap-1"><NurtureBadge code={s.status} />{s.autoEnroll && <Badge tone="info">{t('leadNurture.auto')}</Badge>}</span> },
            { key: 'stepCount', header: t('leadNurture.steps'), align: 'right' },
            { key: 'activeCount', header: t('leadNurture.activeEnrollments'), align: 'right', render: (s) => formatNumber(s.activeCount) },
            { key: 'completedCount', header: t('leadNurture.completed'), align: 'right', render: (s) => formatNumber(s.completedCount) },
            { key: 'exitedCount', header: t('leadNurture.exitedCol'), align: 'right', render: (s) => formatNumber(s.exitedCount) },
            { key: 'sentCount', header: t('leadNurture.sent'), align: 'right', render: (s) => formatNumber(s.sentCount) },
            { key: 'ownerName', header: t('leadNurture.owner') },
            { key: 'activatedAt', header: t('leadNurture.activatedAt'), render: (s) => formatDateTime(s.activatedAt) },
          ]} />
        {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
      </Card>
    </div>
  );
}

// ------------------------------------------------------------------ editor
function MultiCheck({ codes, value, onChange, label, disabled }: { codes: readonly string[]; value: string[]; onChange: (v: string[]) => void; label: (c: string) => string; disabled?: boolean }) {
  return (
    <div className="flex flex-wrap gap-x-4 gap-y-1">
      {codes.map((c) => (
        <Checkbox key={c} label={label(c)} checked={value.includes(c)} disabled={disabled}
          onChange={(e) => onChange(e.target.checked ? [...value, c] : value.filter((x) => x !== c))} />
      ))}
    </div>
  );
}

const numOrNull = (s: string) => (s.trim() === '' ? null : Number(s));

export function StepsEditor({ steps, onChange, readOnly, errors }: { steps: NurtureStep[]; onChange: (s: NurtureStep[]) => void; readOnly?: boolean; errors: Record<string, string> }) {
  const { t } = useTranslation();
  const offsets = cumulativeOffsets(steps);
  const set = (i: number, patch: Partial<NurtureStep>) => onChange(steps.map((s, j) => (j === i ? { ...s, ...patch } : s)));
  return (
    <div className="space-y-2" data-testid="nurture-steps">
      {steps.length === 0 && <p className="text-sm text-slate-500">{t('leadNurture.noSteps')}</p>}
      {steps.map((s, i) => (
        <div key={s.id ?? `new-${i}`} className="grid grid-cols-1 items-start gap-2 rounded-lg border border-slate-200 p-3 md:grid-cols-12">
          <div className="flex items-center gap-2 md:col-span-12">
            <span className="flex h-6 w-6 items-center justify-center rounded-full bg-brand-50 text-xs font-semibold text-brand-800">{i + 1}</span>
            <Badge tone="info">{offsetLabel(offsets[i])}</Badge>
            <span className="text-xs text-slate-500">{t('leadNurture.afterPrevious', { days: s.delayDays, hours: s.delayHours })}</span>
            {!readOnly && (
              <span className="ml-auto flex gap-1">
                <Button size="sm" variant="ghost" aria-label={t('leadNurture.moveUp')} icon={<ArrowUp className="h-4 w-4" />} disabled={i === 0} onClick={() => onChange(moveItem(steps, i, i - 1))} />
                <Button size="sm" variant="ghost" aria-label={t('leadNurture.moveDown')} icon={<ArrowDown className="h-4 w-4" />} disabled={i === steps.length - 1} onClick={() => onChange(moveItem(steps, i, i + 1))} />
                <Button size="sm" variant="ghost" aria-label={t('common.delete')} icon={<Trash2 className="h-4 w-4 text-red-500" />} onClick={() => onChange(steps.filter((_, j) => j !== i))} />
              </span>
            )}
          </div>
          <Field label={t('leadNurture.stepName')} className="md:col-span-3" error={errors[`steps.${i}.name`]}>
            <Input value={s.name ?? ''} disabled={readOnly} maxLength={200} onChange={(e) => set(i, { name: e.target.value })} />
          </Field>
          <Field label={t('leadNurture.channel')} className="md:col-span-2">
            <EnumSelect group="channel" codes={NurtureChannels} placeholder={false} disabled={readOnly} value={s.channel} onChange={(e) => set(i, { channel: e.target.value, templateId: null, templateName: null, templateCode: null })} />
          </Field>
          <Field label={t('leadNurture.template')} required className="md:col-span-4" error={errors[`steps.${i}.templateId`]}>
            <EntityPicker<TemplateItem> key={s.channel} path="message-templates" value={s.templateId} extraQuery={{ channel: s.channel }} disabled={readOnly}
              initialLabel={s.templateName ? `${s.templateName} (${s.templateCode})` : undefined}
              getLabel={(x) => `${x.name} (${x.code})`} getDescription={(x) => `${enumLabel('purpose', x.purpose)} · ${enumLabel('language', x.language)}${x.isActive ? '' : ` · ${tx('leadNurture.inactive')}`}`}
              onChange={(id, x) => set(i, { templateId: id, templateName: x?.name ?? null, templateCode: x?.code ?? null, templatePurpose: x?.purpose ?? null })} />
          </Field>
          <Field label={t('leadNurture.delayDays')} className="md:col-span-1" error={errors[`steps.${i}.delayDays`]}>
            <Input type="number" min={0} max={365} disabled={readOnly} value={s.delayDays} onChange={(e) => set(i, { delayDays: Number(e.target.value) })} />
          </Field>
          <Field label={t('leadNurture.delayHours')} className="md:col-span-2" error={errors[`steps.${i}.delayHours`]}>
            <Input type="number" min={0} max={23} disabled={readOnly} value={s.delayHours} onChange={(e) => set(i, { delayHours: Number(e.target.value) })} />
          </Field>
          {s.channel === 'ZALO' && <p className="text-xs text-amber-700 md:col-span-12">{t('leadNurture.zaloNote')}</p>}
          {s.templatePurpose === 'TRANSACTIONAL' && <p className="text-xs text-amber-700 md:col-span-12">{t('leadNurture.transactionalNote')}</p>}
        </div>
      ))}
      {!readOnly && steps.length < NURTURE_MAX_STEPS && (
        <Button size="sm" variant="secondary" icon={<Plus className="h-4 w-4" />}
          onClick={() => onChange([...steps, { id: null, name: '', channel: 'EMAIL', templateId: null, delayDays: steps.length === 0 ? 0 : 2, delayHours: 0 }])}>
          {t('leadNurture.addStep')}
        </Button>
      )}
    </div>
  );
}

export function SequenceEditor({ value, onChange, readOnly, errors }: { value: NurtureSequenceForm; onChange: (v: NurtureSequenceForm) => void; readOnly?: boolean; errors: Record<string, string> }) {
  const { t } = useTranslation();
  const label = useEnumLabel();
  const v = value;
  const set = (patch: Partial<NurtureSequenceForm>) => onChange({ ...v, ...patch });
  return (
    <div className="space-y-4">
      <Card title={t('leadNurture.general')}>
        <div className="grid grid-cols-1 gap-3 md:grid-cols-3">
          <Field label={t('common.name')} required className="md:col-span-2" error={errors.name}><Input value={v.name} disabled={readOnly} maxLength={200} onChange={(e) => set({ name: e.target.value })} /></Field>
          <Field label={t('leadNurture.language')}><EnumSelect group="language" codes={Languages} placeholder={false} disabled={readOnly} value={v.language} onChange={(e) => set({ language: e.target.value })} /></Field>
          <Field label={t('common.description')} className="md:col-span-3"><Textarea rows={2} value={v.description ?? ''} disabled={readOnly} maxLength={1000} onChange={(e) => set({ description: e.target.value })} /></Field>
        </div>
      </Card>
      <Card title={t('leadNurture.stepsTitle')}>
        <StepsEditor steps={v.steps} readOnly={readOnly} errors={errors} onChange={(steps) => set({ steps })} />
        {errors.steps && <p className="mt-2 text-xs text-red-600">{errors.steps}</p>}
      </Card>
      <div className="grid grid-cols-1 gap-4 xl:grid-cols-2">
        <Card title={t('leadNurture.windowTitle')}>
          <div className="space-y-3">
            <div className="grid grid-cols-2 gap-3">
              <Field label={t('leadNurture.windowStart')} error={errors.sendWindow}>
                <Input type="number" min={0} max={23} disabled={readOnly} value={v.sendWindowStartHour} onChange={(e) => set({ sendWindowStartHour: Number(e.target.value) })} />
              </Field>
              <Field label={t('leadNurture.windowEnd')}>
                <Input type="number" min={1} max={24} disabled={readOnly} value={v.sendWindowEndHour} onChange={(e) => set({ sendWindowEndHour: Number(e.target.value) })} />
              </Field>
            </div>
            <Field label={t('leadNurture.sendDays')} error={errors.sendDays}>
              <div className="flex flex-wrap gap-1" role="group">
                {WEEKDAYS.map((d, i) => (
                  <button key={d} type="button" disabled={readOnly} aria-pressed={v.sendDays[i] === '1'} onClick={() => set({ sendDays: toggleDay(v.sendDays, i) })}
                    className={`rounded-md px-2.5 py-1 text-xs font-medium ring-1 ring-inset ${v.sendDays[i] === '1' ? 'bg-brand-600 text-white ring-brand-600' : 'bg-white text-slate-600 ring-slate-300'}`}>
                    {t(`leadNurture.weekday.${d}`)}
                  </button>
                ))}
              </div>
            </Field>
            <Toggle checked={v.skipHolidays} disabled={readOnly} onChange={(x) => set({ skipHolidays: x })} label={t('leadNurture.skipHolidays')} />
            <p className="text-xs text-slate-500">{t('leadNurture.windowHint')}</p>
          </div>
        </Card>
        <Card title={t('leadNurture.exitTitleCard')}>
          <div className="space-y-2">
            <Toggle checked={v.exitOnReply} disabled={readOnly} onChange={(x) => set({ exitOnReply: x })} label={t('leadNurture.exitOn.reply')} />
            <Toggle checked={v.exitOnConverted} disabled={readOnly} onChange={(x) => set({ exitOnConverted: x })} label={t('leadNurture.exitOn.converted')} />
            <Toggle checked={v.exitOnOpportunity} disabled={readOnly} onChange={(x) => set({ exitOnOpportunity: x })} label={t('leadNurture.exitOn.opportunity')} />
            <Toggle checked={v.exitOnUnsubscribe} disabled={readOnly} onChange={(x) => set({ exitOnUnsubscribe: x })} label={t('leadNurture.exitOn.unsubscribe')} />
            <Toggle checked={v.exitOnDisqualified} disabled={readOnly} onChange={(x) => set({ exitOnDisqualified: x })} label={t('leadNurture.exitOn.disqualified')} />
            <p className="text-xs text-slate-500">{t('leadNurture.consentNote')}</p>
          </div>
        </Card>
      </div>
      <Card title={t('leadNurture.autoTitle')}>
        <div className="space-y-3">
          <Toggle checked={v.autoEnroll} disabled={readOnly} onChange={(x) => set({ autoEnroll: x })} label={t('leadNurture.autoEnroll')} />
          <p className="text-xs text-slate-500">{t('leadNurture.autoHint')}</p>
          {v.autoEnroll && (
            <div className="grid grid-cols-1 gap-3 md:grid-cols-2">
              <Field label={t('leadNurture.autoStatuses')} hint={t('leadNurture.anyIfEmpty')}>
                <MultiCheck codes={NurtureEnrollableStatuses} value={v.autoStatuses} disabled={readOnly} onChange={(x) => set({ autoStatuses: x })} label={(c) => label('leadStatus', c)} />
              </Field>
              <Field label={t('leadNurture.autoGrades')} hint={t('leadNurture.anyIfEmpty')}>
                <MultiCheck codes={LeadGrades} value={v.autoGrades} disabled={readOnly} onChange={(x) => set({ autoGrades: x })} label={(c) => label('grade', c)} />
              </Field>
              <Field label={t('leadNurture.autoProductLines')} hint={t('leadNurture.anyIfEmpty')}>
                <MultiCheck codes={ProductLines} value={v.autoProductLines} disabled={readOnly} onChange={(x) => set({ autoProductLines: x })} label={(c) => label('productLine', c)} />
              </Field>
              <div className="grid grid-cols-2 gap-3">
                <Field label={t('leadNurture.autoMinScore')} error={errors.autoScore}>
                  <Input type="number" min={0} max={100} disabled={readOnly} value={v.autoMinScore ?? ''} onChange={(e) => set({ autoMinScore: numOrNull(e.target.value) })} />
                </Field>
                <Field label={t('leadNurture.autoMaxScore')}>
                  <Input type="number" min={0} max={100} disabled={readOnly} value={v.autoMaxScore ?? ''} onChange={(e) => set({ autoMaxScore: numOrNull(e.target.value) })} />
                </Field>
              </div>
            </div>
          )}
        </div>
      </Card>
    </div>
  );
}

function issuesToErrors(form: NurtureSequenceForm): Record<string, string> {
  const out: Record<string, string> = {};
  for (const i of validateSequence(form)) if (!out[i.path]) out[i.path] = tx(i.key, i.params);
  return out;
}

function StatsTab({ id }: { id: number }) {
  const { t } = useTranslation();
  const q = useApiQuery<NurtureStats>(['nurture', 'stats', id], `marketing/nurture-sequences/${id}/stats`);
  return (
    <QueryView query={q}>
      {(s) => (
        <div className="space-y-4" data-testid="nurture-stats">
          <div className="grid grid-cols-3 gap-3">
            {([['activeEnrollments', s.active], ['completed', s.completed], ['exitedCol', s.exited]] as const).map(([k, n]) => (
              <Card key={k}><div className="text-xs text-slate-500">{t(`leadNurture.${k}`)}</div><div className="text-2xl font-semibold tabular-nums text-slate-800">{formatNumber(n)}</div></Card>
            ))}
          </div>
          <Card title={t('leadNurture.stepStats')} bodyClassName="p-0">
            <DataTable rows={s.steps} rowKey={(r) => r.stepId} columns={[
              { key: 'name', header: t('leadNurture.step'), render: (r) => <span className={r.isDeleted ? 'text-slate-400 line-through' : ''}>{r.sortOrder}. {r.name ?? enumLabel('channel', r.channel)}</span> },
              { key: 'channel', header: t('leadNurture.channel'), render: (r) => enumLabel('channel', r.channel) },
              { key: 'sent', header: t('leadNurture.sent'), align: 'right' },
              { key: 'opened', header: t('leadNurture.opened'), align: 'right', render: (r) => <span title={pct(rate(r.opened, r.sent))}>{r.opened}</span> },
              { key: 'clicked', header: t('leadNurture.clicked'), align: 'right', render: (r) => <span title={pct(rate(r.clicked, r.sent))}>{r.clicked}</span> },
              { key: 'replied', header: t('leadNurture.replied'), align: 'right' },
              { key: 'openRate', header: t('leadNurture.openRate'), align: 'right', render: (r) => pct(rate(r.opened, r.sent)) },
              { key: 'clickRate', header: t('leadNurture.clickRate'), align: 'right', render: (r) => pct(rate(r.clicked, r.sent)) },
              { key: 'skipped', header: t('leadNurture.skipped'), align: 'right' },
              { key: 'failed', header: t('leadNurture.failed'), align: 'right' },
              { key: 'pending', header: t('leadNurture.pending'), align: 'right' },
            ]} />
          </Card>
          {s.exitReasons.length > 0 && (
            <Card title={t('leadNurture.exitReasons')}>
              <ul className="space-y-1 text-sm">{s.exitReasons.map((r) => <li key={r.reason} className="flex justify-between"><span>{exitReasonLabel(r.reason)}</span><span className="tabular-nums">{r.count}</span></li>)}</ul>
            </Card>
          )}
        </div>
      )}
    </QueryView>
  );
}

function EnrollmentsTab({ id, canEnroll }: { id: number; canEnroll: boolean }) {
  const { t } = useTranslation();
  const lp = useListParams();
  const list = usePaged<NurtureEnrollment>(`marketing/nurture-sequences/${id}/enrollments`, lp.query);
  const [open, setOpen] = useState<number | null>(null);
  const [enroll, setEnroll] = useState(false);
  return (
    <Card bodyClassName="p-0">
      <FilterBar search={lp.params.search} onSearch={lp.setSearch} onReset={lp.reset}>
        <FilterItem label={t('common.status')}>
          <Select value={lp.params.filters.status ?? ''} onChange={(e) => lp.setFilter('status', e.target.value)}>
            <option value="">{t('common.all')}</option>
            {NurtureEnrollmentStatuses.map((s) => <option key={s} value={s}>{tx(`leadNurture.status.${s}`)}</option>)}
          </Select>
        </FilterItem>
        {canEnroll && <Button size="sm" icon={<UserPlus className="h-4 w-4" />} onClick={() => setEnroll(true)}>{t('leadNurture.enroll')}</Button>}
      </FilterBar>
      <DataTable<NurtureEnrollment> rows={list.data?.items} loading={list.isLoading} fetching={list.isFetching} error={list.error} onRowClick={(e) => setOpen(e.id)}
        empty={t('leadNurture.noEnrollments')} columns={[
          { key: 'lead', header: t('leadNurture.lead'), render: (e) => <div><div className="font-medium">{e.leadName ?? e.leadCode}</div><div className="text-xs text-slate-500">{[e.leadCode, e.companyName].filter(Boolean).join(' · ')}</div></div> },
          { key: 'status', header: t('common.status'), render: (e) => <span className="flex flex-col gap-0.5"><NurtureBadge code={e.status} />{e.exitReason && <span className="text-xs text-slate-500">{exitReasonLabel(e.exitReason)}</span>}</span> },
          { key: 'source', header: t('leadNurture.sourceCol'), render: (e) => sourceLabel(e.source) },
          { key: 'progress', header: t('leadNurture.progress'), align: 'right', render: (e) => `${e.stepsSent}/${e.stepCount}` },
          { key: 'nextDueAt', header: t('leadNurture.nextDue'), render: (e) => (e.status === 'ACTIVE' ? formatDateTime(e.nextDueAt) : '—') },
          { key: 'lastSentAt', header: t('leadNurture.lastSent'), render: (e) => formatDateTime(e.lastSentAt) },
          { key: 'enrolledAt', header: t('leadNurture.enrolledAt'), render: (e) => formatDateTime(e.enrolledAt) },
        ]} />
      {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
      <EnrollmentTimelineDialog enrollmentId={open} onClose={() => setOpen(null)} />
      <EnrollDialog open={enroll} onClose={() => setEnroll(false)} sequenceId={id} />
    </Card>
  );
}

function SequenceDetail({ seq }: { seq: NurtureSequence | null }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const navigate = useNavigate();
  const isNew = seq === null;
  const [form, setForm] = useState<NurtureSequenceForm>(() => (seq ? toSequenceForm(seq) : emptySequence()));
  const [touched, setTouched] = useState(false);
  const [tab, setTab] = useState('definition');
  const [confirm, setConfirm] = useState<null | 'delete' | 'activate'>(null);
  const [archiveOpen, setArchiveOpen] = useState(false);
  useEffect(() => { if (seq) setForm(toSequenceForm(seq)); }, [seq]);
  const allowed = new Set(seq?.allowedActions ?? []);
  const manage = can(LeadNurturePerms.NurtureManage);
  const editable = manage && (isNew || allowed.has('edit'));
  const errors = useMemo(() => (touched ? issuesToErrors(form) : {}), [form, touched]);
  const inv = [['nurture'], ['marketing/nurture-sequences']];
  const save = useApiMutation({
    fn: () => (isNew ? api.post<NurtureSequence>('marketing/nurture-sequences', sequenceBody(form)) : api.put<NurtureSequence>(`marketing/nurture-sequences/${seq.id}`, sequenceBody(form, seq.rowVersion))),
    invalidate: inv,
    onSuccess: (r) => { setTouched(false); if (isNew) navigate(`/marketing/nurture/${r.id}`, { replace: true }); },
  });
  const transition = useApiMutation<{ action: string; note?: string }, NurtureSequence>({
    fn: ({ action, note }) => api.post<NurtureSequence>(`marketing/nurture-sequences/${seq!.id}/${action}`, { note: note ?? null }),
    invalidate: inv, success: (r) => tx(`leadNurture.transitioned`, { status: tx(`leadNurture.status.${r.status}`) }),
    onSuccess: () => { setConfirm(null); setArchiveOpen(false); },
  });
  const remove = useApiMutation({ fn: () => api.del(`marketing/nurture-sequences/${seq!.id}`), invalidate: inv, success: t('common.deleted'), onSuccess: () => navigate('/marketing/nurture') });
  const submit = () => { setTouched(true); if (Object.keys(issuesToErrors(form)).length === 0) save.mutate(); };
  const definition = (
    <div className="space-y-4">
      {!isNew && !editable && manage && seq.status !== 'ARCHIVED' && <p className="rounded-md bg-amber-50 p-3 text-sm text-amber-800">{t('leadNurture.pauseToEdit')}</p>}
      <SequenceEditor value={form} onChange={setForm} readOnly={!editable} errors={errors} />
      {editable && <div className="flex justify-end"><Button icon={<Save className="h-4 w-4" />} loading={save.isPending} onClick={submit}>{t('common.save')}</Button></div>}
    </div>
  );
  return (
    <div>
      <PageHeader backTo="/marketing/nurture"
        title={isNew ? t('leadNurture.createSequence') : <span className="flex items-center gap-2">{seq.name}<NurtureBadge code={seq.status} />{seq.autoEnroll && <Badge tone="info">{t('leadNurture.auto')}</Badge>}</span>}
        subtitle={!isNew ? [seq.ownerName, seq.activatedAt ? t('leadNurture.activatedOn', { date: formatDateTime(seq.activatedAt) }) : null].filter(Boolean).join(' · ') : undefined}
        actions={!isNew && manage && <>
          {allowed.has('activate') && <Button icon={<Play className="h-4 w-4" />} onClick={() => setConfirm('activate')}>{t('leadNurture.activate')}</Button>}
          {allowed.has('pause') && <Button variant="secondary" icon={<Pause className="h-4 w-4" />} loading={transition.isPending} onClick={() => transition.mutate({ action: 'pause' })}>{t('leadNurture.pause')}</Button>}
          {allowed.has('archive') && <Button variant="secondary" icon={<Archive className="h-4 w-4" />} onClick={() => setArchiveOpen(true)}>{t('leadNurture.archive')}</Button>}
          {allowed.has('delete') && <Button variant="ghost" aria-label={t('common.delete')} icon={<Trash2 className="h-4 w-4 text-red-500" />} onClick={() => setConfirm('delete')} />}
        </>} />
      {isNew ? definition : (
        <>
          <Tabs active={tab} onChange={setTab} tabs={[
            { key: 'definition', label: t('leadNurture.definition') },
            { key: 'stats', label: t('leadNurture.stats') },
            { key: 'enrollments', label: t('leadNurture.enrollments') },
          ]} />
          <div className="mt-4">
            {tab === 'definition' && definition}
            {tab === 'stats' && <StatsTab id={seq.id} />}
            {tab === 'enrollments' && <EnrollmentsTab id={seq.id} canEnroll={can(LeadNurturePerms.NurtureEnroll) && allowed.has('enroll')} />}
          </div>
          <ConfirmDialog open={confirm === 'activate'} onClose={() => setConfirm(null)} loading={transition.isPending} title={t('leadNurture.activate')}
            message={t('leadNurture.activateConfirm')} onConfirm={() => transition.mutate({ action: 'activate' })} />
          <ConfirmDialog open={confirm === 'delete'} onClose={() => setConfirm(null)} danger loading={remove.isPending} onConfirm={() => remove.mutate()} />
          <PromptDialog open={archiveOpen} onClose={() => setArchiveOpen(false)} danger title={t('leadNurture.archive')} label={t('leadNurture.note')} loading={transition.isPending}
            onSubmit={(note) => transition.mutate({ action: 'archive', note })}>
            <p className="mb-2 text-sm text-slate-600">{t('leadNurture.archiveConfirm')}</p>
          </PromptDialog>
        </>
      )}
    </div>
  );
}

export function NurtureSequencePage() {
  const { id } = useParams();
  const isNew = id === 'new';
  const q = useApiQuery<NurtureSequence>(['nurture', 'sequence', Number(id)], isNew ? null : `marketing/nurture-sequences/${id}`);
  if (isNew) return <SequenceDetail key="new" seq={null} />;
  return <QueryView query={q}>{(s) => <SequenceDetail key={s.id} seq={s} />}</QueryView>;
}

