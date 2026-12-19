import { useEffect, useState } from 'react';
import { CalendarCheck, CalendarClock, Check, Link2, Pencil, Rocket, Undo2, X } from 'lucide-react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { formatDate, formatDateTime, todayInput } from '@/lib/format';
import { useApiMutation, useApiQuery } from '@/lib/hooks';
import { P } from '@/lib/permissions';
import { serverFieldErrors } from '@/lib/errors';
import { tx } from '@/lib/i18n-helpers';
import { Button } from '@/components/ui/Button';
import { Card } from '@/components/ui/Card';
import { Field, Input, Select, Textarea } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { Badge, StatusBadge } from '@/components/ui/Badge';
import { UserSelect } from '@/components/shared/pickers';
import { BugStatusBadge } from '@/pages/support/bugs/BugBadges';
import type { Ticket } from '@/types/delivery';
import {
  ClosedTicketStatuses, SupportPackages, dateOnly, isAgreedOverdue, pendingProposal, proposalErrors, proposalTone,
  type ContractSupportPackage, type DueDateProposal, type TicketConversion,
} from './supportSla';

// ------------------------------------------------------------------ support package
export function SupportPackageBadge({ code }: { code?: string | null }) {
  const { t } = useTranslation();
  if (!code) return null;
  return <Badge tone={code === 'PREMIUM' ? 'brand' : code === 'STANDARD' ? 'info' : 'neutral'}>{t(`supportSla.packages.${code}`, { defaultValue: code })}</Badge>;
}

/** Package select; empty value = "no package" (or "any package" in the SLA policy form, via `placeholder`). */
export function SupportPackageSelect({ value, onChange, placeholder, id, disabled }: { value: string; onChange: (v: string) => void; placeholder?: string; id?: string; disabled?: boolean }) {
  const { t } = useTranslation();
  return (
    <Select id={id} value={value} disabled={disabled} onChange={(e) => onChange(e.target.value)} aria-label={t('supportSla.package')}>
      <option value="">{placeholder ?? t('supportSla.noPackage')}</option>
      {SupportPackages.map((p) => <option key={p} value={p}>{t(`supportSla.packages.${p}`)}</option>)}
    </Select>
  );
}

/** Contract detail: support package (drives the SLA policy of the customer's tickets). Editing needs contracts.update. */
export function ContractSupportPackageCard({ contractId, closed }: { contractId: number; closed?: boolean }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const q = useApiQuery<ContractSupportPackage>(['contracts', contractId, 'support-package'], `contracts/${contractId}/support-package`);
  const [open, setOpen] = useState(false);
  const [v, setV] = useState({ supportPackage: '', reason: '' });
  useEffect(() => { if (open) setV({ supportPackage: q.data?.supportPackage ?? '', reason: '' }); }, [open, q.data]);
  const save = useApiMutation({
    fn: () => api.put<ContractSupportPackage>(`contracts/${contractId}/support-package`, { supportPackage: v.supportPackage || null, reason: v.reason.trim() || null }),
    invalidate: [['contracts', contractId, 'support-package']],
    onSuccess: () => setOpen(false),
  });
  if (!q.data) return null;
  const d = q.data;
  const editable = can(P.ContractsUpdate) && !closed;
  return (
    <div className="mb-4 flex flex-wrap items-center gap-3 rounded-lg border border-slate-200 bg-white px-4 py-3 text-sm" data-testid="contract-support-package">
      <span className="text-slate-500">{t('supportSla.package')}:</span>
      {d.supportPackage ? <SupportPackageBadge code={d.supportPackage} /> : <span className="text-slate-400">{t('supportSla.noPackage')}</span>}
      {d.supportPackage && (
        <span className={d.coverageActive ? 'text-xs text-slate-500' : 'text-xs text-amber-700'}>
          {d.coverageActive ? t('supportSla.policyCount', { count: d.policyCount }) : t('supportSla.coverageExpired')}
        </span>
      )}
      {editable && <Button size="sm" variant="ghost" className="ml-auto" icon={<Pencil className="h-4 w-4" />} onClick={() => setOpen(true)}>{t('common.edit')}</Button>}
      <Modal open={open} onClose={() => setOpen(false)} size="sm" title={t('supportSla.editPackage')}
        footer={<><Button variant="secondary" onClick={() => setOpen(false)}>{t('common.cancel')}</Button><Button loading={save.isPending} onClick={() => save.mutate()}>{t('common.save')}</Button></>}>
        <div className="space-y-3">
          <Field label={t('supportSla.package')} hint={t('supportSla.packageHint')} htmlFor="sp-package"><SupportPackageSelect id="sp-package" value={v.supportPackage} onChange={(p) => setV({ ...v, supportPackage: p })} /></Field>
          <Field label={t('supportSla.changeReason')}><Textarea rows={2} maxLength={500} value={v.reason} onChange={(e) => setV({ ...v, reason: e.target.value })} /></Field>
        </div>
      </Modal>
    </div>
  );
}

// ------------------------------------------------------------------ agreed deadline
function ProposalList({ list, staff, onRecord, onWithdraw }: { list: DueDateProposal[]; staff?: boolean; onRecord?: (p: DueDateProposal) => void; onWithdraw?: (p: DueDateProposal) => void }) {
  const { t } = useTranslation();
  if (list.length === 0) return <p className="text-sm text-slate-500">{t('supportSla.noProposals')}</p>;
  return (
    <ul className="space-y-2" data-testid="due-date-proposals">
      {list.map((p) => (
        <li key={p.id} className="rounded-md border border-slate-100 p-2 text-sm">
          <div className="flex flex-wrap items-center gap-2">
            <span className="font-medium">{formatDate(p.proposedDate)}</span>
            <Badge tone={proposalTone(p.status)}>{t(`supportSla.proposalStatus.${p.status}`)}</Badge>
            {staff && p.status === 'PENDING' && (
              <span className="ml-auto flex gap-1">
                {onRecord && <Button size="sm" variant="ghost" icon={<CalendarCheck className="h-4 w-4" />} onClick={() => onRecord(p)}>{t('supportSla.record')}</Button>}
                {onWithdraw && <Button size="sm" variant="ghost" icon={<Undo2 className="h-4 w-4" />} onClick={() => onWithdraw(p)}>{t('supportSla.withdraw')}</Button>}
              </span>
            )}
          </div>
          <p className="mt-1 whitespace-pre-wrap text-slate-700">{p.reason}</p>
          <div className="mt-1 text-xs text-slate-500">{t('supportSla.proposedBy', { name: p.proposedByName ?? '—', at: formatDateTime(p.proposedAt) })}</div>
          {p.respondedAt && (p.status === 'ACCEPTED' || p.status === 'DECLINED') && (
            <div className="text-xs text-slate-500">
              {p.responseChannel === 'STAFF' ? t('supportSla.recordedBy', { name: p.respondedByName ?? '—', contact: p.customerContact ?? '—', at: formatDateTime(p.respondedAt) })
                : t('supportSla.answeredBy', { name: p.respondedByName ?? '—', at: formatDateTime(p.respondedAt) })}
              {p.responseNote && <> — <span className="italic">{p.responseNote}</span></>}
            </div>
          )}
        </li>
      ))}
    </ul>
  );
}

function AgreedDate({ ticket }: { ticket: Pick<Ticket, 'status'> & { agreedDueDate?: string | null } }) {
  const { t } = useTranslation();
  const overdue = isAgreedOverdue(ticket.agreedDueDate, ticket.status, todayInput());
  return (
    <div className="mb-3 flex items-center gap-2 text-sm">
      <span className="text-slate-500">{t('supportSla.agreedDueDate')}:</span>
      {ticket.agreedDueDate ? <span className={overdue ? 'font-semibold text-red-700' : 'font-semibold'}>{formatDate(ticket.agreedDueDate)}</span> : <span className="text-slate-400">—</span>}
      {overdue && <Badge tone="danger">{t('supportSla.overdue')}</Badge>}
    </div>
  );
}

/** Staff ticket detail: agreed deadline, proposals, propose / record customer answer / withdraw. */
export function AgreedDeadlineCard({ ticket }: { ticket: Ticket & { agreedDueDate?: string | null } }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const base = `tickets/${ticket.id}/due-date-proposals`;
  const q = useApiQuery<DueDateProposal[]>(['tickets', ticket.id, 'due-date-proposals'], base);
  const inv = [['tickets', ticket.id]];
  const [proposing, setProposing] = useState(false);
  const [v, setV] = useState({ proposedDate: '', reason: '' });
  const [touched, setTouched] = useState(false);
  const [serverErrors, setServerErrors] = useState<Record<string, string>>({});
  const [recording, setRecording] = useState<DueDateProposal | null>(null);
  const [rec, setRec] = useState({ accepted: true, customerContact: '', note: '' });
  const today = todayInput();
  const errs = proposalErrors(v, today);
  const propose = useApiMutation({
    fn: () => api.post(base, { proposedDate: v.proposedDate, reason: v.reason.trim() }),
    invalidate: inv,
    success: t('supportSla.proposed'),
    onSuccess: () => setProposing(false),
    onError: (e) => { const f = serverFieldErrors(e, ['proposedDate', 'reason']); setServerErrors(f); return Object.keys(f).length > 0; },
  });
  const record = useApiMutation({
    fn: () => api.post(`${base}/${recording!.id}/record`, { accepted: rec.accepted, customerContact: rec.customerContact.trim(), note: rec.note.trim() || null }),
    invalidate: inv,
    onSuccess: () => setRecording(null),
  });
  const withdraw = useApiMutation({ fn: (p: DueDateProposal) => api.post(`${base}/${p.id}/withdraw`), invalidate: inv });
  const manage = can(P.TicketsManage);
  const open = !ClosedTicketStatuses.includes(ticket.status);
  const err = (k: 'proposedDate' | 'reason') => serverErrors[k] ?? (touched && errs[k] ? tx(errs[k]!) : undefined);
  return (
    <Card title={t('supportSla.agreedTitle')} actions={manage && open && (
      <Button size="sm" variant="secondary" icon={<CalendarClock className="h-4 w-4" />}
        onClick={() => { setV({ proposedDate: '', reason: '' }); setTouched(false); setServerErrors({}); setProposing(true); }}>{t('supportSla.propose')}</Button>
    )}>
      <AgreedDate ticket={ticket} />
      <ProposalList list={q.data ?? []} staff={manage} onRecord={(p) => { setRec({ accepted: true, customerContact: '', note: '' }); setRecording(p); }} onWithdraw={(p) => withdraw.mutate(p)} />
      <Modal open={proposing} onClose={() => setProposing(false)} size="sm" title={t('supportSla.propose')}
        footer={<><Button variant="secondary" onClick={() => setProposing(false)}>{t('common.cancel')}</Button>
          <Button loading={propose.isPending} onClick={() => { setTouched(true); if (Object.keys(errs).length === 0) propose.mutate(); }}>{t('supportSla.sendProposal')}</Button></>}>
        <div className="space-y-3">
          <p className="text-xs text-slate-500">{t('supportSla.proposeHint')}</p>
          <Field label={t('supportSla.proposedDate')} required error={err('proposedDate')} htmlFor="due-date"><Input id="due-date" type="date" min={today} value={v.proposedDate} invalid={!!err('proposedDate')} onChange={(e) => setV({ ...v, proposedDate: e.target.value })} /></Field>
          <Field label={t('supportSla.reason')} required error={err('reason')} htmlFor="due-reason"><Textarea id="due-reason" rows={3} maxLength={1000} value={v.reason} invalid={!!err('reason')} onChange={(e) => setV({ ...v, reason: e.target.value })} /></Field>
        </div>
      </Modal>
      <Modal open={!!recording} onClose={() => setRecording(null)} size="sm" title={t('supportSla.recordTitle', { date: formatDate(recording?.proposedDate) })}
        footer={<><Button variant="secondary" onClick={() => setRecording(null)}>{t('common.cancel')}</Button>
          <Button disabled={!rec.customerContact.trim()} loading={record.isPending} onClick={() => record.mutate()}>{t('common.save')}</Button></>}>
        <div className="space-y-3">
          <Field label={t('supportSla.customerAnswer')}>
            <Select value={rec.accepted ? 'yes' : 'no'} onChange={(e) => setRec({ ...rec, accepted: e.target.value === 'yes' })}>
              <option value="yes">{t('supportSla.accepted')}</option><option value="no">{t('supportSla.declined')}</option>
            </Select>
          </Field>
          <Field label={t('supportSla.customerContact')} required hint={t('supportSla.customerContactHint')}><Input maxLength={200} value={rec.customerContact} onChange={(e) => setRec({ ...rec, customerContact: e.target.value })} /></Field>
          <Field label={t('common.note')}><Textarea rows={2} maxLength={1000} value={rec.note} onChange={(e) => setRec({ ...rec, note: e.target.value })} /></Field>
        </div>
      </Modal>
    </Card>
  );
}

/** Portal ticket view: agreed deadline and the pending proposal to accept or decline (declining needs a note). */
export function PortalAgreedDeadlineCard({ ticket }: { ticket: Ticket & { agreedDueDate?: string | null } }) {
  const { t } = useTranslation();
  const base = `portal/tickets/${ticket.id}/due-date-proposals`;
  const q = useApiQuery<DueDateProposal[]>(['portal', 'tickets', ticket.id, 'due-date-proposals'], base);
  const [answer, setAnswer] = useState<boolean | null>(null);
  const [note, setNote] = useState('');
  const pending = pendingProposal(q.data);
  const respond = useApiMutation({
    fn: () => api.post(`${base}/${pending!.id}/respond`, { accepted: answer, note: note.trim() || null }),
    invalidate: [['portal']],
    success: t('supportSla.answered'),
    onSuccess: () => { setAnswer(null); setNote(''); },
  });
  if (!q.data?.length && !ticket.agreedDueDate) return null;
  return (
    <Card title={t('supportSla.agreedTitle')}>
      <AgreedDate ticket={ticket} />
      {pending && (
        <div className="mb-3 rounded-lg border border-amber-200 bg-amber-50 p-3 text-sm" data-testid="pending-proposal">
          <p className="font-medium text-amber-900">{t('supportSla.portalPending', { date: formatDate(pending.proposedDate) })}</p>
          <p className="mt-1 whitespace-pre-wrap text-amber-900">{pending.reason}</p>
          <div className="mt-2 flex gap-2">
            <Button size="sm" icon={<Check className="h-4 w-4" />} onClick={() => setAnswer(true)}>{t('supportSla.accept')}</Button>
            <Button size="sm" variant="secondary" icon={<X className="h-4 w-4" />} onClick={() => setAnswer(false)}>{t('supportSla.decline')}</Button>
          </div>
        </div>
      )}
      <ProposalList list={(q.data ?? []).filter((p) => p.status !== 'PENDING')} />
      <Modal open={answer !== null} onClose={() => setAnswer(null)} size="sm" title={answer ? t('supportSla.accept') : t('supportSla.decline')}
        footer={<><Button variant="secondary" onClick={() => setAnswer(null)}>{t('common.cancel')}</Button>
          <Button disabled={answer === false && !note.trim()} loading={respond.isPending} onClick={() => respond.mutate()}>{t('common.confirm')}</Button></>}>
        <Field label={answer ? t('common.note') : t('supportSla.declineReason')} required={answer === false}>
          <Textarea rows={3} maxLength={1000} value={note} onChange={(e) => setNote(e.target.value)} />
        </Field>
        {pending && <p className="mt-2 text-xs text-slate-500">{t('supportSla.answerHint', { date: formatDate(pending.proposedDate) })}</p>}
      </Modal>
    </Card>
  );
}

// ------------------------------------------------------------------ conversions
/** Ticket header action: turn the ticket into an upgrade sale (needs opportunities.create). */
export function ConvertToOpportunityButton({ ticket }: { ticket: Ticket }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const [open, setOpen] = useState(false);
  const [v, setV] = useState({ name: '', estimatedValue: '', expectedCloseDate: '', ownerUserId: null as number | null, note: '' });
  useEffect(() => { if (open) setV({ name: t('supportSla.defaultOppName', { title: ticket.title }).slice(0, 300), estimatedValue: '', expectedCloseDate: '', ownerUserId: null, note: '' }); }, [open, ticket.title, t]);
  const save = useApiMutation({
    fn: () => api.post<{ id: number }>(`tickets/${ticket.id}/opportunity`, { name: v.name.trim() || null, estimatedValue: v.estimatedValue ? Number(v.estimatedValue) : null,
      expectedCloseDate: v.expectedCloseDate || null, ownerUserId: v.ownerUserId, note: v.note.trim() || null }),
    invalidate: [['tickets', ticket.id], ['opportunities']],
    success: t('supportSla.converted'),
    onSuccess: () => setOpen(false),
  });
  if (!can(P.OpportunitiesCreate) || !can(P.TicketsView)) return null;
  const inScope = ticket.scopeDecision === 'IN_SCOPE';
  return (
    <>
      <Button variant="secondary" icon={<Rocket className="h-4 w-4" />} disabled={inScope} title={inScope ? t('supportSla.inScopeHint') : undefined} onClick={() => setOpen(true)}>
        {t('supportSla.toOpportunity')}
      </Button>
      <Modal open={open} onClose={() => setOpen(false)} title={t('supportSla.toOpportunity')}
        footer={<><Button variant="secondary" onClick={() => setOpen(false)}>{t('common.cancel')}</Button>
          <Button disabled={!v.name.trim() || Number(v.estimatedValue) < 0} loading={save.isPending} onClick={() => save.mutate()}>{t('common.save')}</Button></>}>
        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
          <p className="text-xs text-slate-500 sm:col-span-2">{t('supportSla.toOpportunityHint')}</p>
          <Field label={t('common.name')} required className="sm:col-span-2"><Input maxLength={300} value={v.name} onChange={(e) => setV({ ...v, name: e.target.value })} /></Field>
          <Field label={t('opportunities.estimatedValue')}><Input type="number" min={0} value={v.estimatedValue} onChange={(e) => setV({ ...v, estimatedValue: e.target.value })} /></Field>
          <Field label={t('opportunities.expectedCloseDate')}><Input type="date" min={todayInput()} value={v.expectedCloseDate} onChange={(e) => setV({ ...v, expectedCloseDate: e.target.value })} /></Field>
          <Field label={t('common.owner')} hint={t('supportSla.ownerHint')} className="sm:col-span-2"><UserSelect value={v.ownerUserId} onChange={(u) => setV({ ...v, ownerUserId: u })} /></Field>
          <Field label={t('common.note')} className="sm:col-span-2"><Textarea rows={2} maxLength={1000} value={v.note} onChange={(e) => setV({ ...v, note: e.target.value })} /></Field>
        </div>
      </Modal>
    </>
  );
}

function TargetLink({ c }: { c: TicketConversion }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const label = `${c.targetCode ?? `#${c.targetId}`} — ${c.targetTitle ?? ''}`;
  if (c.targetType === 'OPPORTUNITY' && can(P.OpportunitiesView)) return <Link className="text-brand-700 hover:underline" to={`/opportunities/${c.targetId}`}>{label}</Link>;
  if (c.targetType === 'BUG' && can(P.BugsView)) return <Link className="text-brand-700 hover:underline" to={`/bugs/${c.targetId}`}>{label}</Link>;
  if (c.targetType === 'CHANGE_REQUEST' && can(P.ChangeRequestsManage)) return <Link className="text-brand-700 hover:underline" to="/change-requests">{label}</Link>;
  return <span title={t('supportSla.noAccess')}>{label}</span>;
}

/** Ticket detail: what the ticket was converted into (opportunity, change request, upgrade project). */
export function TicketConversionsCard({ ticketId }: { ticketId: number }) {
  const { t } = useTranslation();
  const q = useApiQuery<TicketConversion[]>(['tickets', ticketId, 'conversions'], `tickets/${ticketId}/conversions`);
  if (!q.data?.length) return null;
  return (
    <Card title={t('supportSla.conversions')}>
      <ul className="space-y-2 text-sm" data-testid="ticket-conversions">
        {q.data.map((c) => (
          <li key={c.id}>
            <div className="flex flex-wrap items-center gap-2">
              <Link2 className="h-3.5 w-3.5 text-slate-400" />
              {c.targetType === 'BUG' ? <BugStatusBadge status={c.targetStatus} label={t('supportX.bug')} /> : (
                <Badge tone={c.targetType === 'OPPORTUNITY' ? 'brand' : 'info'}>
                  {c.targetType === 'OPPORTUNITY' ? t('supportSla.targetOpportunity') : t(`supportSla.kinds.${c.targetKind === 'UPGRADE_PROJECT' ? 'UPGRADE_PROJECT' : 'CHANGE'}`)}
                </Badge>
              )}
              {c.targetStatus && c.targetType !== 'BUG' && <StatusBadge group={c.targetType === 'OPPORTUNITY' ? 'stage' : 'crStatus'} code={c.targetStatus} />}
            </div>
            <div className="mt-0.5"><TargetLink c={c} /></div>
            <div className="text-xs text-slate-500">{c.createdByName ?? '—'} · {formatDateTime(c.createdAt)}</div>
          </li>
        ))}
      </ul>
    </Card>
  );
}

/** Opportunity detail: the support ticket(s) the upgrade sale came from. */
export function OpportunitySourceTickets({ opportunityId }: { opportunityId: number }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const q = useApiQuery<TicketConversion[]>(['opportunities', opportunityId, 'source-tickets'], `opportunities/${opportunityId}/source-tickets`);
  if (!q.data?.length) return null;
  return (
    <Card title={t('supportSla.sourceTickets')}>
      <ul className="space-y-2 text-sm" data-testid="opportunity-source-tickets">
        {q.data.map((c) => (
          <li key={c.id} className="flex flex-wrap items-center gap-2">
            {can(P.TicketsView) ? <Link className="font-mono text-xs text-brand-700 hover:underline" to={`/tickets/${c.ticketId}`}>{c.ticketCode}</Link> : <span className="font-mono text-xs">{c.ticketCode}</span>}
            <span>{c.ticketTitle}</span>
            <StatusBadge group="ticketStatus" code={c.ticketStatus} />
          </li>
        ))}
      </ul>
    </Card>
  );
}

/** Small "agreed due date" line for lists (staff and portal). */
export function AgreedDueInline({ date, status }: { date?: string | null; status: string }) {
  const { t } = useTranslation();
  if (!date) return null;
  const overdue = isAgreedOverdue(date, status, todayInput());
  return <span className={overdue ? 'text-xs font-medium text-red-700' : 'text-xs text-slate-500'}>{t('supportSla.agreedShort', { date: formatDate(dateOnly(date)) })}</span>;
}
