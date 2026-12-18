import { useMemo, useState, type ReactNode } from 'react';
import { CalendarClock, CheckCircle2, Download, GraduationCap, Lock, MapPin, Pencil, Plus, Users, Video, XCircle } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { errorMessage } from '@/lib/errors';
import { formatDateTime, fromDateTimeInput, parseDate, toDateTimeInput, TIME_ZONE } from '@/lib/format';
import { useApiMutation, useApiQuery, usePaged } from '@/lib/hooks';
import { splitMeetings, validateMeeting } from '@/lib/meetings';
import { P } from '@/lib/permissions';
import { useToast } from '@/lib/toast';
import { tx } from '@/lib/i18n-helpers';
import type { Contact } from '@/types/models';
import type { ProjectMember } from '@/types/delivery';
import { MeetingStatuses, MeetingTypes, type MeetingInput, type MeetingStatus, type MeetingType, type ProjectMeeting } from '@/types/meetings';
import { Badge, type Tone } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { Card } from '@/components/ui/Card';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { Checkbox, Field, Input, Select, Textarea } from '@/components/ui/form';
import { Modal, PromptDialog } from '@/components/ui/Modal';
import { EmptyState, ErrorState, LoadingState } from '@/components/ui/states';
import { UserPicker } from '@/components/shared/pickers';

const statusTone: Record<MeetingStatus, Tone> = { SCHEDULED: 'info', DONE: 'success', CANCELLED: 'neutral' };

export function MeetingStatusBadge({ status }: { status: MeetingStatus }) {
  const { t } = useTranslation();
  return <Badge tone={statusTone[status]}>{t(`projectMeetings.statuses.${status}`)}</Badge>;
}

export function MeetingTypeBadge({ type }: { type: MeetingType }) {
  const { t } = useTranslation();
  return <Badge tone={type === 'TRAINING' ? 'brand' : 'neutral'}>{t(`projectMeetings.types.${type}`)}</Badge>;
}

const dayFmt = new Intl.DateTimeFormat('vi-VN', { timeZone: TIME_ZONE, day: '2-digit' });
const monthFmt = new Intl.DateTimeFormat('vi-VN', { timeZone: TIME_ZONE, month: '2-digit', year: 'numeric' });
const timeFmt = new Intl.DateTimeFormat('vi-VN', { timeZone: TIME_ZONE, hour: '2-digit', minute: '2-digit', hour12: false });

/** Calendar-style date block + time range, shared by staff, portal and customer views. */
export function MeetingWhen({ startAt, endAt }: { startAt: string; endAt: string }) {
  const s = parseDate(startAt);
  const e = parseDate(endAt);
  if (!s || !e) return null;
  return (
    <div className="flex w-20 shrink-0 flex-col items-center rounded-lg border border-slate-200 bg-slate-50 py-1.5 text-center">
      <span className="text-xl font-semibold leading-none text-slate-900">{dayFmt.format(s)}</span>
      <span className="text-[11px] text-slate-500">{monthFmt.format(s)}</span>
      <span className="mt-1 text-[11px] font-medium text-slate-700">{timeFmt.format(s)}–{timeFmt.format(e)}</span>
    </div>
  );
}

export function MeetingWhere({ location, onlineUrl }: { location?: string | null; onlineUrl?: string | null }) {
  const { t } = useTranslation();
  return (
    <div className="flex flex-wrap items-center gap-x-3 gap-y-1 text-xs text-slate-600">
      {location && <span className="inline-flex items-center gap-1"><MapPin className="h-3.5 w-3.5" />{location}</span>}
      {onlineUrl && (
        <a href={onlineUrl} target="_blank" rel="noopener noreferrer" className="inline-flex items-center gap-1 text-brand-700 hover:underline">
          <Video className="h-3.5 w-3.5" />{t('projectMeetings.join')}
        </a>
      )}
    </div>
  );
}

function useDownload() {
  const toast = useToast();
  return (id: number, name?: string | null) => void api.download(`files/${id}/download`, name ?? 'minutes').catch((e) => toast.error(errorMessage(e)));
}

export function ProjectMeetingsPanel({ projectId, customerId, projectManagerId, members }: {
  projectId: number; customerId: number; projectManagerId?: number | null; members: ProjectMember[];
}) {
  const { t } = useTranslation();
  const { can, user } = useAuth();
  const canManage = can(P.ProjectsManage) || (!!user && projectManagerId === user.id);
  const [filters, setFilters] = useState({ type: '', status: '', from: '', to: '' });
  const q = useApiQuery<ProjectMeeting[]>(['projects', projectId, 'meetings', filters], `projects/${projectId}/meetings`, {
    type: filters.type || undefined, status: filters.status || undefined, from: filters.from || undefined, to: filters.to || undefined,
  });
  const [editing, setEditing] = useState<ProjectMeeting | 'new' | null>(null);
  const [completing, setCompleting] = useState<ProjectMeeting | null>(null);
  const [cancelling, setCancelling] = useState<ProjectMeeting | null>(null);
  const inv = [['projects', projectId, 'meetings']];
  const cancel = useApiMutation({
    fn: (v: { m: ProjectMeeting; reason: string }) => api.post(`projects/${projectId}/meetings/${v.m.id}/cancel`, { reason: v.reason, rowVersion: v.m.rowVersion }),
    invalidate: inv, onSuccess: () => setCancelling(null),
  });
  const set = (k: keyof typeof filters) => (v: string) => setFilters((f) => ({ ...f, [k]: v }));
  const groups = useMemo(() => splitMeetings(q.data ?? []), [q.data]);

  return (
    <Card title={t('projectMeetings.title')} bodyClassName="p-0"
      actions={canManage && <Button size="sm" icon={<Plus className="h-4 w-4" />} onClick={() => setEditing('new')}>{t('projectMeetings.create')}</Button>}>
      <FilterBar onReset={() => setFilters({ type: '', status: '', from: '', to: '' })}>
        <FilterItem label={t('projectMeetings.type')} className="w-36">
          <Select value={filters.type} onChange={(e) => set('type')(e.target.value)}>
            <option value="">{t('common.all')}</option>
            {MeetingTypes.map((x) => <option key={x} value={x}>{t(`projectMeetings.types.${x}`)}</option>)}
          </Select>
        </FilterItem>
        <FilterItem label={t('projectMeetings.status')} className="w-40">
          <Select value={filters.status} onChange={(e) => set('status')(e.target.value)}>
            <option value="">{t('common.all')}</option>
            {MeetingStatuses.map((x) => <option key={x} value={x}>{t(`projectMeetings.statuses.${x}`)}</option>)}
          </Select>
        </FilterItem>
        <FilterItem label={t('projectMeetings.from')} className="w-40"><Input type="date" value={filters.from} onChange={(e) => set('from')(e.target.value)} /></FilterItem>
        <FilterItem label={t('projectMeetings.to')} className="w-40"><Input type="date" value={filters.to} onChange={(e) => set('to')(e.target.value)} /></FilterItem>
      </FilterBar>
      {q.isLoading ? <LoadingState /> : q.error ? <ErrorState error={q.error} onRetry={() => void q.refetch()} /> : !q.data?.length ? <EmptyState message={t('projectMeetings.empty')} /> : (
        <div data-testid="project-meetings">
          {([['upcoming', groups.upcoming], ['past', groups.past]] as const).map(([key, rows]) => rows.length > 0 && (
            <section key={key}>
              <h3 className="border-y border-slate-100 bg-slate-50 px-4 py-1.5 text-xs font-semibold uppercase tracking-wide text-slate-500">{t(`projectMeetings.${key}`)}</h3>
              <ul className="divide-y divide-slate-100">
                {rows.map((m) => (
                  <StaffMeetingItem key={m.id} m={m} actions={canManage && m.status === 'SCHEDULED' && (
                    <>
                      <Button size="sm" variant="ghost" icon={<Pencil className="h-4 w-4" />} title={t('projectMeetings.edit')} aria-label={t('projectMeetings.edit')} onClick={() => setEditing(m)} />
                      <Button size="sm" variant="ghost" icon={<CheckCircle2 className="h-4 w-4 text-emerald-600" />} title={t('projectMeetings.complete')} aria-label={t('projectMeetings.complete')} onClick={() => setCompleting(m)} />
                      <Button size="sm" variant="ghost" icon={<XCircle className="h-4 w-4 text-red-500" />} title={t('projectMeetings.cancel')} aria-label={t('projectMeetings.cancel')} onClick={() => setCancelling(m)} />
                    </>
                  )} />
                ))}
              </ul>
            </section>
          ))}
        </div>
      )}
      {editing && <MeetingDialog key={editing === 'new' ? 'new' : editing.id} projectId={projectId} customerId={customerId} members={members} meeting={editing === 'new' ? null : editing} onClose={() => setEditing(null)} />}
      {completing && <CompleteMeetingDialog key={completing.id} projectId={projectId} meeting={completing} onClose={() => setCompleting(null)} />}
      <PromptDialog open={!!cancelling} onClose={() => setCancelling(null)} title={t('projectMeetings.cancel')} label={t('projectMeetings.cancelReason')} required danger
        loading={cancel.isPending} onSubmit={(reason) => cancelling && cancel.mutate({ m: cancelling, reason })} />
    </Card>
  );
}

function StaffMeetingItem({ m, actions }: { m: ProjectMeeting; actions?: ReactNode }) {
  const { t } = useTranslation();
  const download = useDownload();
  return (
    <li className="flex gap-3 px-4 py-3" data-testid={`meeting-${m.id}`}>
      <MeetingWhen startAt={m.startAt} endAt={m.endAt} />
      <div className="min-w-0 flex-1 space-y-1">
        <div className="flex flex-wrap items-center gap-2">
          {m.meetingType === 'TRAINING' ? <GraduationCap className="h-4 w-4 text-brand-700" /> : <CalendarClock className="h-4 w-4 text-slate-500" />}
          <span className="font-medium text-slate-900">{m.title}</span>
          <MeetingTypeBadge type={m.meetingType} />
          <MeetingStatusBadge status={m.status} />
          {!m.isCustomerVisible && <span className="inline-flex items-center gap-1 text-xs text-slate-500"><Lock className="h-3 w-3" />{t('projectMeetings.internal')}</span>}
        </div>
        <MeetingWhere location={m.location} onlineUrl={m.onlineUrl} />
        {m.agenda && <p className="whitespace-pre-wrap text-sm text-slate-600">{m.agenda}</p>}
        {(m.staffAttendees.length > 0 || m.customerAttendees.length > 0) && (
          <div className="flex flex-wrap items-center gap-1 text-xs text-slate-600">
            <Users className="h-3.5 w-3.5" />
            {[...m.staffAttendees, ...m.customerAttendees].map((a) => (
              <Badge key={`${a.userId ?? 'c'}-${a.contactId ?? 'u'}`} tone={a.attended === false ? 'neutral' : a.contactId ? 'info' : 'brand'}
                className={a.attended === false ? 'line-through' : undefined}>{a.fullName}</Badge>
            ))}
          </div>
        )}
        {m.status === 'DONE' && (
          <details className="rounded-md bg-emerald-50/60 p-2 text-sm">
            <summary className="cursor-pointer text-xs font-medium text-emerald-800">
              {t(m.meetingType === 'TRAINING' ? 'projectMeetings.trainingContent' : 'projectMeetings.minutes')} · {t('projectMeetings.completedInfo', { at: formatDateTime(m.completedAt), by: m.completedByName ?? '—' })}
            </summary>
            <p className="mt-1 whitespace-pre-wrap text-slate-700">{m.minutes}</p>
            {m.minutesFileId && (
              <button type="button" className="mt-1 inline-flex items-center gap-1 text-xs text-brand-700 hover:underline" onClick={() => download(m.minutesFileId!, m.minutesFileName)}>
                <Download className="h-3.5 w-3.5" />{m.minutesFileName}
              </button>
            )}
          </details>
        )}
        {m.status === 'CANCELLED' && m.cancelReason && <p className="text-xs text-slate-500">{t('projectMeetings.cancelledInfo', { reason: m.cancelReason })}</p>}
      </div>
      {actions && <div className="flex shrink-0 items-start gap-1">{actions}</div>}
    </li>
  );
}

function MeetingDialog({ projectId, customerId, members, meeting, onClose }: {
  projectId: number; customerId: number; members: ProjectMember[]; meeting: ProjectMeeting | null; onClose: () => void;
}) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const [form, setForm] = useState<MeetingInput>(() => ({
    meetingType: meeting?.meetingType ?? 'MEETING', title: meeting?.title ?? '', agenda: meeting?.agenda ?? null,
    startAt: meeting ? toDateTimeInput(meeting.startAt) : '', endAt: meeting ? toDateTimeInput(meeting.endAt) : '',
    location: meeting?.location ?? null, onlineUrl: meeting?.onlineUrl ?? null, isCustomerVisible: meeting?.isCustomerVisible ?? true,
    staffUserIds: meeting?.staffAttendees.map((a) => a.userId!) ?? [], contactIds: meeting?.customerAttendees.map((a) => a.contactId!) ?? [],
    rowVersion: meeting?.rowVersion ?? null,
  }));
  const [names, setNames] = useState<Record<number, string>>(() => Object.fromEntries([
    ...members.map((m) => [m.userId, m.fullName] as const), ...(meeting?.staffAttendees ?? []).map((a) => [a.userId!, a.fullName] as const),
  ]));
  const [touched, setTouched] = useState(false);
  const contacts = usePaged<Contact>('contacts', { customerId, page: 1, pageSize: 200 }, can(P.CustomersView));
  const contactRows = contacts.data?.items ?? meeting?.customerAttendees.map((a) => ({ id: a.contactId!, fullName: a.fullName, title: a.title }) as Contact) ?? [];
  const body = { ...form, startAt: fromDateTimeInput(form.startAt), endAt: fromDateTimeInput(form.endAt), agenda: form.agenda?.trim() || null,
    location: form.location?.trim() || null, onlineUrl: form.onlineUrl?.trim() || null };
  const errors = validateMeeting(body);
  const save = useApiMutation({
    fn: () => (meeting ? api.put(`projects/${projectId}/meetings/${meeting.id}`, body) : api.post(`projects/${projectId}/meetings`, body)),
    invalidate: [['projects', projectId, 'meetings']], onSuccess: onClose,
  });
  const err = (k: keyof typeof errors) => (touched && errors[k] ? tx(errors[k]!) : undefined);
  const toggle = (key: 'staffUserIds' | 'contactIds', id: number) =>
    setForm((f) => ({ ...f, [key]: f[key].includes(id) ? f[key].filter((x) => x !== id) : [...f[key], id] }));
  const staffChoices = [...new Set([...members.map((m) => m.userId), ...form.staffUserIds])];

  return (
    <Modal open onClose={onClose} size="lg" title={meeting ? t('projectMeetings.edit') : t('projectMeetings.create')}
      footer={<>
        <Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button>
        <Button loading={save.isPending} onClick={() => { setTouched(true); if (Object.keys(errors).length === 0) save.mutate(); }}>{t('common.save')}</Button>
      </>}>
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <Field label={t('projectMeetings.type')} required>
          <Select name="meetingType" value={form.meetingType} onChange={(e) => setForm({ ...form, meetingType: e.target.value as MeetingType })}>
            {MeetingTypes.map((x) => <option key={x} value={x}>{t(`projectMeetings.types.${x}`)}</option>)}
          </Select>
        </Field>
        <Field label={t('projectMeetings.meetingTitle')} required error={err('title')}>
          <Input name="title" value={form.title} maxLength={300} onChange={(e) => setForm({ ...form, title: e.target.value })} invalid={!!err('title')} />
        </Field>
        <Field label={t('projectMeetings.startAt')} required error={err('startAt')}>
          <Input name="startAt" type="datetime-local" value={form.startAt ?? ''} onChange={(e) => setForm({ ...form, startAt: e.target.value })} invalid={!!err('startAt')} />
        </Field>
        <Field label={t('projectMeetings.endAt')} required error={err('endAt')}>
          <Input name="endAt" type="datetime-local" value={form.endAt ?? ''} onChange={(e) => setForm({ ...form, endAt: e.target.value })} invalid={!!err('endAt')} />
        </Field>
        <Field label={t('projectMeetings.location')} error={err('location')}>
          <Input name="location" value={form.location ?? ''} maxLength={300} onChange={(e) => setForm({ ...form, location: e.target.value })} invalid={!!err('location')} />
        </Field>
        <Field label={t('projectMeetings.onlineUrl')} error={err('onlineUrl')}>
          <Input name="onlineUrl" type="url" placeholder="https://" value={form.onlineUrl ?? ''} maxLength={1000} onChange={(e) => setForm({ ...form, onlineUrl: e.target.value })} invalid={!!err('onlineUrl')} />
        </Field>
        <Field label={t('projectMeetings.agenda')} className="sm:col-span-2">
          <Textarea name="agenda" rows={3} maxLength={4000} value={form.agenda ?? ''} onChange={(e) => setForm({ ...form, agenda: e.target.value })} />
        </Field>
        <div className="sm:col-span-2"><Checkbox label={t('projectMeetings.customerVisible')} checked={form.isCustomerVisible} onChange={(e) => setForm({ ...form, isCustomerVisible: e.target.checked })} /></div>
        <fieldset className="space-y-1.5">
          <legend className="text-xs font-medium text-slate-600">{t('projectMeetings.staffAttendees')}</legend>
          {staffChoices.map((id) => <Checkbox key={id} label={names[id] ?? `#${id}`} checked={form.staffUserIds.includes(id)} onChange={() => toggle('staffUserIds', id)} />)}
          {can(P.UsersView) && (
            <UserPicker value={null} placeholder={t('projectMeetings.addStaff')} onChange={(id, u) => {
              if (id && !form.staffUserIds.includes(id)) { setNames((n) => ({ ...n, [id]: u?.fullName ?? `#${id}` })); toggle('staffUserIds', id); }
            }} />
          )}
        </fieldset>
        <fieldset className="space-y-1.5">
          <legend className="text-xs font-medium text-slate-600">{t('projectMeetings.customerAttendees')}</legend>
          {contactRows.length === 0 && <p className="text-xs text-slate-500">{t('projectMeetings.noContacts')}</p>}
          {contactRows.map((c) => <Checkbox key={c.id} label={c.title ? `${c.fullName} (${c.title})` : c.fullName} checked={form.contactIds.includes(c.id)} onChange={() => toggle('contactIds', c.id)} />)}
        </fieldset>
      </div>
    </Modal>
  );
}

function CompleteMeetingDialog({ projectId, meeting, onClose }: { projectId: number; meeting: ProjectMeeting; onClose: () => void }) {
  const { t } = useTranslation();
  const [minutes, setMinutes] = useState('');
  const [file, setFile] = useState<File | null>(null);
  const [touched, setTouched] = useState(false);
  const [staff, setStaff] = useState<number[]>(() => meeting.staffAttendees.map((a) => a.userId!));
  const [contacts, setContacts] = useState<number[]>(() => meeting.customerAttendees.map((a) => a.contactId!));
  const done = useApiMutation({
    fn: async () => {
      let minutesFileId: number | null = null;
      if (file) {
        const fd = new FormData();
        fd.append('entityType', 'PROJECT_MEETING');
        fd.append('entityId', String(meeting.id));
        fd.append('category', 'MINUTES');
        fd.append('isCustomerVisible', String(meeting.isCustomerVisible));
        fd.append('file', file);
        minutesFileId = (await api.post<{ id: number }>('files', fd)).id;
      }
      return api.post(`projects/${projectId}/meetings/${meeting.id}/complete`, {
        minutes: minutes.trim(), minutesFileId, attendedUserIds: staff, attendedContactIds: contacts, rowVersion: meeting.rowVersion,
      });
    },
    invalidate: [['projects', projectId, 'meetings'], ['files']], onSuccess: onClose,
  });
  const missing = touched && !minutes.trim();
  const flip = (list: number[], set: (v: number[]) => void, id: number) => set(list.includes(id) ? list.filter((x) => x !== id) : [...list, id]);
  const attendees = [...meeting.staffAttendees, ...meeting.customerAttendees];
  return (
    <Modal open onClose={onClose} size="lg" title={`${t('projectMeetings.complete')}: ${meeting.title}`}
      footer={<>
        <Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button>
        <Button loading={done.isPending} onClick={() => { setTouched(true); if (minutes.trim()) done.mutate(); }}>{t('projectMeetings.complete')}</Button>
      </>}>
      <div className="space-y-3">
        <Field label={t(meeting.meetingType === 'TRAINING' ? 'projectMeetings.trainingContent' : 'projectMeetings.minutes')} required error={missing ? t('validation.required') : undefined}>
          <Textarea name="minutes" rows={8} value={minutes} onChange={(e) => setMinutes(e.target.value)} invalid={missing} />
        </Field>
        {attendees.length > 0 && (
          <fieldset className="space-y-1.5">
            <legend className="text-xs font-medium text-slate-600">{t('projectMeetings.attendance')}</legend>
            {meeting.staffAttendees.map((a) => <Checkbox key={`u${a.userId}`} label={a.fullName} checked={staff.includes(a.userId!)} onChange={() => flip(staff, setStaff, a.userId!)} />)}
            {meeting.customerAttendees.map((a) => <Checkbox key={`c${a.contactId}`} label={a.fullName} checked={contacts.includes(a.contactId!)} onChange={() => flip(contacts, setContacts, a.contactId!)} />)}
          </fieldset>
        )}
        <Field label={t('projectMeetings.minutesFile')}>
          <Input name="minutesFile" type="file" onChange={(e) => setFile(e.target.files?.[0] ?? null)} />
        </Field>
      </div>
    </Modal>
  );
}
