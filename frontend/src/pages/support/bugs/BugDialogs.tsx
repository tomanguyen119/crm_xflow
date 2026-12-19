import { useEffect, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { serverFieldErrors } from '@/lib/errors';
import { useApiMutation } from '@/lib/hooks';
import { tx } from '@/lib/i18n-helpers';
import type { TicketListItem } from '@/types/delivery';
import { Button } from '@/components/ui/Button';
import { EnumSelect, Field, Input, Textarea } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { ModuleSelect, ProductSelect, UserSelect } from '@/components/shared/pickers';
import { EntityPicker } from '@/components/shared/EntityPicker';
import { BugSeverities, bugTransitionBody, bugTransitionErrors, bugTransitionNeedsNote, type Bug, type BugListItem } from './bugs';

const BUG_FIELDS = ['title', 'description', 'stepsToReproduce', 'productId', 'moduleId', 'affectedVersion', 'severity', 'fixVersion', 'assigneeUserId'] as const;
const bugLabel = (b: Pick<BugListItem, 'code' | 'title'>) => `${b.code} · ${b.title}`;
const ticketLabel = (x: Pick<TicketListItem, 'code' | 'title'>) => `${x.code} · ${x.title}`;

/** Open-bug search (bugs.view); `excludeId` hides the bug being edited. */
export function BugPicker({ value, onChange, excludeId, openOnly = true }: { value: number | null; onChange: (id: number | null) => void; excludeId?: number; openOnly?: boolean }) {
  const { t } = useTranslation();
  return (
    <EntityPicker<BugListItem> path="bugs" value={value} onChange={(id) => onChange(id && id !== excludeId ? id : null)} getLabel={bugLabel}
      extraQuery={openOnly ? { openOnly: true } : undefined} placeholder={t('supportX.searchBug')}
      getDescription={(b) => [b.productName, tx(`supportX.bugStatus.${b.status}`)].filter(Boolean).join(' · ')} />
  );
}

/** Create / edit a bug. */
export function BugFormDialog({ open, onClose, bug }: { open: boolean; onClose: () => void; bug?: Bug | null }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const blank = { title: '', description: '', stepsToReproduce: '', productId: null as number | null, moduleId: null as number | null, affectedVersion: '',
    severity: 'MEDIUM', fixVersion: '', assigneeUserId: null as number | null };
  const [v, setV] = useState(blank);
  const [errors, setErrors] = useState<Record<string, string>>({});
  useEffect(() => {
    if (!open) return;
    setErrors({});
    setV(bug ? { title: bug.title, description: bug.description, stepsToReproduce: bug.stepsToReproduce ?? '', productId: bug.productId ?? null, moduleId: bug.moduleId ?? null,
      affectedVersion: bug.affectedVersion ?? '', severity: bug.severity, fixVersion: bug.fixVersion ?? '', assigneeUserId: bug.assigneeUserId ?? null } : blank);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [open, bug]);
  const body = () => ({ ...v, stepsToReproduce: v.stepsToReproduce || null, affectedVersion: v.affectedVersion || null, fixVersion: v.fixVersion || null, rowVersion: bug?.rowVersion ?? null });
  const save = useApiMutation<void, Bug>({
    fn: () => (bug ? api.put<Bug>(`bugs/${bug.id}`, body()) : api.post<Bug>('bugs', body())),
    invalidate: [['bugs'], ['tickets']],
    onSuccess: (r) => { onClose(); if (!bug) navigate(`/bugs/${r.id}`); },
    onError: (err) => { const f = serverFieldErrors(err, BUG_FIELDS); setErrors(f); return Object.keys(f).length > 0; },
  });
  const submit = () => {
    const e: Record<string, string> = {};
    if (!v.title.trim()) e.title = t('validation.required');
    if (!v.description.trim()) e.description = t('validation.required');
    setErrors(e);
    if (Object.keys(e).length === 0) save.mutate();
  };
  return (
    <Modal open={open} onClose={onClose} size="lg" title={bug ? t('supportX.editBug') : t('supportX.createBug')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={save.isPending} onClick={submit}>{t('common.save')}</Button></>}>
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <Field label={t('supportX.title')} required error={errors.title} className="sm:col-span-2"><Input value={v.title} maxLength={300} onChange={(e) => setV({ ...v, title: e.target.value })} /></Field>
        <Field label={t('supportX.description')} required error={errors.description} className="sm:col-span-2"><Textarea rows={4} value={v.description} onChange={(e) => setV({ ...v, description: e.target.value })} /></Field>
        <Field label={t('supportX.steps')} error={errors.stepsToReproduce} className="sm:col-span-2"><Textarea rows={3} value={v.stepsToReproduce} onChange={(e) => setV({ ...v, stepsToReproduce: e.target.value })} /></Field>
        <Field label={t('supportX.product')} error={errors.productId}><ProductSelect value={v.productId} onChange={(id) => setV({ ...v, productId: id, moduleId: null })} /></Field>
        <Field label={t('supportX.module')} error={errors.moduleId}><ModuleSelect productId={v.productId} value={v.moduleId} onChange={(id) => setV({ ...v, moduleId: id })} /></Field>
        <Field label={t('supportX.affectedVersion')} error={errors.affectedVersion}><Input value={v.affectedVersion} maxLength={50} onChange={(e) => setV({ ...v, affectedVersion: e.target.value })} /></Field>
        <Field label={t('supportX.severity')} error={errors.severity}><EnumSelect group="ticketPriority" codes={BugSeverities} placeholder={false} value={v.severity} onChange={(e) => setV({ ...v, severity: e.target.value })} /></Field>
        <Field label={t('supportX.fixVersion')} error={errors.fixVersion}><Input value={v.fixVersion} maxLength={50} onChange={(e) => setV({ ...v, fixVersion: e.target.value })} /></Field>
        <Field label={t('supportX.assignee')} error={errors.assigneeUserId}><UserSelect value={v.assigneeUserId} onChange={(u) => setV({ ...v, assigneeUserId: u })} /></Field>
      </div>
    </Modal>
  );
}

/** Moves a bug to `to`, asking for the note / fix version / original bug the transition needs. */
export function BugTransitionDialog({ bug, to, onClose }: { bug: Bug; to: string | null; onClose: () => void }) {
  const { t } = useTranslation();
  const [v, setV] = useState({ note: '', fixVersion: '', duplicateOfBugId: null as number | null });
  const [errors, setErrors] = useState<Record<string, string>>({});
  useEffect(() => { if (to) { setV({ note: '', fixVersion: bug.fixVersion ?? '', duplicateOfBugId: null }); setErrors({}); } }, [to, bug.fixVersion]);
  const save = useApiMutation({
    fn: () => api.post<Bug>(`bugs/${bug.id}/status`, bugTransitionBody(to!, v)),
    invalidate: [['bugs'], ['tickets']],
    onSuccess: onClose,
    onError: (err) => { const f = serverFieldErrors(err, ['note', 'fixVersion', 'duplicateOfBugId']); setErrors(f); return Object.keys(f).length > 0; },
  });
  if (!to) return null;
  const submit = () => {
    const e = Object.fromEntries(Object.entries(bugTransitionErrors(bug.status, to, v, bug.fixVersion)).map(([k, key]) => [k, tx(key)]));
    setErrors(e);
    if (Object.keys(e).length === 0) save.mutate();
  };
  const informs = to === 'FIXED' || to === 'VERIFIED';
  return (
    <Modal open onClose={onClose} title={`${t('supportX.changeStatus')}: ${tx(`supportX.bugStatus.${to}`)}`}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={save.isPending} onClick={submit}>{t('common.confirm')}</Button></>}>
      <div className="space-y-3">
        {(to === 'FIXED' || to === 'VERIFIED') && (
          <Field label={t('supportX.fixVersion')} required={to === 'FIXED'} error={errors.fixVersion}><Input value={v.fixVersion} maxLength={50} onChange={(e) => setV({ ...v, fixVersion: e.target.value })} /></Field>
        )}
        {to === 'DUPLICATE' && (
          <Field label={t('supportX.duplicateOf')} required error={errors.duplicateOfBugId}>
            <BugPicker value={v.duplicateOfBugId} excludeId={bug.id} openOnly={false} onChange={(id) => setV({ ...v, duplicateOfBugId: id })} />
          </Field>
        )}
        <Field label={t('supportX.note')} required={bugTransitionNeedsNote(bug.status, to)} error={errors.note}>
          <Textarea value={v.note} maxLength={2000} onChange={(e) => setV({ ...v, note: e.target.value })} />
        </Field>
        {informs && bug.tickets.some((x) => x.ticketStatus !== 'CLOSED') && <p className="text-sm text-slate-600">{t('supportX.informHint')}</p>}
      </div>
    </Modal>
  );
}

/** Links an open ticket (bugs.manage + tickets.view) to the bug. */
export function LinkTicketDialog({ bugId, open, onClose }: { bugId: number; open: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const [ticketId, setTicketId] = useState<number | null>(null);
  useEffect(() => { if (open) setTicketId(null); }, [open]);
  const save = useApiMutation({ fn: () => api.post(`bugs/${bugId}/tickets`, { ticketId }), invalidate: [['bugs'], ['tickets']], onSuccess: onClose });
  return (
    <Modal open={open} onClose={onClose} size="sm" title={t('supportX.linkTicket')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button disabled={!ticketId} loading={save.isPending} onClick={() => save.mutate()}>{t('common.save')}</Button></>}>
      <Field label={t('supportX.ticket')} required>
        <EntityPicker<TicketListItem> path="tickets" value={ticketId} onChange={(id) => setTicketId(id)} getLabel={ticketLabel} lookup={false}
          extraQuery={{ openOnly: true }} getDescription={(x) => x.customerName} placeholder={t('supportX.searchTicket')} />
      </Field>
    </Modal>
  );
}
