import { useEffect, useState } from 'react';
import { Bug as BugIcon, Link2 } from 'lucide-react';
import { Link, useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { serverFieldErrors } from '@/lib/errors';
import { formatDateTime } from '@/lib/format';
import { useApiMutation, useApiQuery } from '@/lib/hooks';
import { P } from '@/lib/permissions';
import type { Ticket } from '@/types/delivery';
import { Button } from '@/components/ui/Button';
import { Card } from '@/components/ui/Card';
import { EnumSelect, Field, Input, Textarea } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { ModuleSelect, UserSelect } from '@/components/shared/pickers';
import { BugStatusBadge } from './BugBadges';
import { BugPicker } from './BugDialogs';
import { BugSeverities, isDefectTicket, isTerminalBug, type BugTicketLink } from './bugs';

function ConvertDialog({ ticket, open, onClose }: { ticket: Ticket; open: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const blank = { title: '', stepsToReproduce: '', severity: '', assigneeUserId: null as number | null, moduleId: null as number | null, note: '' };
  const [v, setV] = useState(blank);
  const [errors, setErrors] = useState<Record<string, string>>({});
  useEffect(() => {
    if (open) { setV({ ...blank, title: ticket.title, severity: ticket.impact }); setErrors({}); }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [open, ticket.title, ticket.impact]);
  const save = useApiMutation<void, { id: number }>({
    fn: () => api.post<{ id: number }>(`tickets/${ticket.id}/bug`, { title: v.title || null, stepsToReproduce: v.stepsToReproduce || null, severity: v.severity || null,
      assigneeUserId: v.assigneeUserId, moduleId: v.moduleId, note: v.note || null }),
    invalidate: [['tickets'], ['bugs']],
    success: t('supportX.converted'),
    onSuccess: (r) => { onClose(); navigate(`/bugs/${r.id}`); },
    onError: (err) => { const f = serverFieldErrors(err, ['title', 'stepsToReproduce', 'severity', 'assigneeUserId', 'moduleId', 'note']); setErrors(f); return Object.keys(f).length > 0; },
  });
  return (
    <Modal open={open} onClose={onClose} title={t('supportX.convertToBug')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={save.isPending} onClick={() => save.mutate()}>{t('common.save')}</Button></>}>
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <p className="text-sm text-slate-600 sm:col-span-2">{t('supportX.convertHint')}</p>
        <Field label={t('supportX.title')} error={errors.title} className="sm:col-span-2"><Input value={v.title} maxLength={300} onChange={(e) => setV({ ...v, title: e.target.value })} /></Field>
        <Field label={t('supportX.steps')} error={errors.stepsToReproduce} className="sm:col-span-2"><Textarea rows={3} value={v.stepsToReproduce} onChange={(e) => setV({ ...v, stepsToReproduce: e.target.value })} /></Field>
        <Field label={t('supportX.severity')} error={errors.severity}><EnumSelect group="ticketPriority" codes={BugSeverities} placeholder={false} value={v.severity} onChange={(e) => setV({ ...v, severity: e.target.value })} /></Field>
        <Field label={t('supportX.module')} error={errors.moduleId}><ModuleSelect productId={ticket.productId} value={v.moduleId} onChange={(id) => setV({ ...v, moduleId: id })} /></Field>
        <Field label={t('supportX.assignee')} error={errors.assigneeUserId} className="sm:col-span-2"><UserSelect value={v.assigneeUserId} onChange={(u) => setV({ ...v, assigneeUserId: u })} /></Field>
        <Field label={t('supportX.note')} error={errors.note} className="sm:col-span-2"><Textarea value={v.note} maxLength={1000} onChange={(e) => setV({ ...v, note: e.target.value })} /></Field>
      </div>
    </Modal>
  );
}

function LinkBugDialog({ ticketId, open, onClose }: { ticketId: number; open: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const [bugId, setBugId] = useState<number | null>(null);
  useEffect(() => { if (open) setBugId(null); }, [open]);
  const save = useApiMutation({ fn: () => api.post(`bugs/${bugId}/tickets`, { ticketId }), invalidate: [['tickets'], ['bugs']], onSuccess: onClose });
  return (
    <Modal open={open} onClose={onClose} size="sm" title={t('supportX.linkToBug')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button disabled={!bugId} loading={save.isPending} onClick={() => save.mutate()}>{t('common.save')}</Button></>}>
      <Field label={t('supportX.bug')} required><BugPicker value={bugId} onChange={setBugId} /></Field>
    </Modal>
  );
}

/**
 * Ticket detail: the development bug(s) the ticket is linked to, with their status, and (bugs.manage) the actions to convert the
 * ticket into a new bug or link it to an existing open bug. Only defect tickets (not change / feature / upgrade requests) qualify.
 */
export function TicketBugsCard({ ticket }: { ticket: Ticket }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const q = useApiQuery<BugTicketLink[]>(['tickets', ticket.id, 'bugs'], `tickets/${ticket.id}/bugs`);
  const [converting, setConverting] = useState(false);
  const [linking, setLinking] = useState(false);
  const links = q.data ?? [];
  const hasOpenBug = links.some((x) => !isTerminalBug(x.bugStatus));
  const canAct = can(P.BugsManage) && isDefectTicket(ticket.ticketType) && ticket.status !== 'CLOSED' && !hasOpenBug && !q.isLoading;
  if (links.length === 0 && !canAct) return null;
  return (
    <Card title={t('supportX.ticketBugs')} actions={canAct && (
      <div className="flex gap-1">
        {can(P.TicketsManage) && <Button size="sm" variant="secondary" icon={<BugIcon className="h-3.5 w-3.5" />} onClick={() => setConverting(true)}>{t('supportX.convertToBug')}</Button>}
        <Button size="sm" variant="ghost" icon={<Link2 className="h-3.5 w-3.5" />} onClick={() => setLinking(true)}>{t('supportX.linkToBug')}</Button>
      </div>
    )}>
      {links.length === 0 ? <p className="text-sm text-slate-500">{t('supportX.noTicketBugs')}</p> : (
        <ul className="space-y-2 text-sm" data-testid="ticket-bugs">
          {links.map((x) => (
            <li key={x.bugId}>
              <div className="flex flex-wrap items-center gap-2">
                {can(P.BugsView) ? <Link className="font-mono text-xs text-brand-700 hover:underline" to={`/bugs/${x.bugId}`}>{x.bugCode}</Link> : <span className="font-mono text-xs">{x.bugCode}</span>}
                <BugStatusBadge status={x.bugStatus} />
              </div>
              <div className="mt-0.5">{x.bugTitle}</div>
              <div className="text-xs text-slate-500">
                {x.fixVersion ? `${t('supportX.fixVersion')}: ${x.fixVersion} · ` : ''}{t('supportX.linkedAt')}: {formatDateTime(x.linkedAt)}
              </div>
            </li>
          ))}
        </ul>
      )}
      <ConvertDialog ticket={ticket} open={converting} onClose={() => setConverting(false)} />
      <LinkBugDialog ticketId={ticket.id} open={linking} onClose={() => setLinking(false)} />
    </Card>
  );
}
