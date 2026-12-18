import { useEffect, useRef, useState } from 'react';
import { Paperclip, X } from 'lucide-react';
import { useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { formatBytes } from '@/lib/format';
import { useToast } from '@/lib/toast';
import { TicketPriorities, TicketTypes } from '@/lib/codes';
import { useApiMutation, useApiQuery } from '@/lib/hooks';
import type { PortalDashboard, Ticket, TicketDetail } from '@/types/delivery';
import { Button } from '@/components/ui/Button';
import { EnumSelect, Field, Input, Select, Textarea } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { ContractPicker, CustomerSelect, ProductSelect, ProjectPicker } from '@/components/shared/pickers';
import { ATTACHMENT_ACCEPT, uploadFiles } from '@/components/delivery/collaboration';
import { FileIcon } from '@/components/delivery/CommentsPanel';

/**
 * Ticket form. Staff (`portal=false`) pick the customer and may set priority; customers (`portal=true`) post to
 * portal/tickets, where the company comes from the account and contracts/projects are limited to their own.
 * A new ticket can carry evidence (screenshots, screen recordings, logs): the files are uploaded to the created ticket
 * (virus-scanned); a refused file is reported without losing the ticket.
 */
export function TicketFormDialog({ open, onClose, ticket, portal }: { open: boolean; onClose: () => void; ticket?: Ticket | null; portal?: boolean }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const blank = { customerId: null as number | null, contractId: null as number | null, projectId: null as number | null, productId: null as number | null, softwareVersion: '',
    ticketType: 'SUPPORT', title: '', description: '', impact: 'MEDIUM', priority: '', requesterName: '' };
  const [v, setV] = useState(blank);
  const [touched, setTouched] = useState(false);
  const [files, setFiles] = useState<File[]>([]);
  const fileInput = useRef<HTMLInputElement>(null);
  const toast = useToast();
  const dash = useApiQuery<PortalDashboard>(['portal', 'dashboard'], 'portal/dashboard', undefined, open && !!portal);
  useEffect(() => {
    if (!open) return;
    setTouched(false);
    setFiles([]);
    setV(ticket ? { ...blank, customerId: ticket.customerId, contractId: ticket.contractId ?? null, projectId: ticket.projectId ?? null, productId: ticket.productId ?? null,
      softwareVersion: ticket.softwareVersion ?? '', ticketType: ticket.ticketType, title: ticket.title, description: ticket.description, impact: ticket.impact, priority: ticket.priority } : blank);
  }, [open, ticket]); // eslint-disable-line react-hooks/exhaustive-deps
  const base = portal ? 'portal/tickets' : 'tickets';
  const save = useApiMutation({
    fn: () => {
      if (ticket) {
        return api.put(`tickets/${ticket.id}`, { title: v.title.trim(), description: v.description.trim(), ticketType: v.ticketType, impact: v.impact, priority: v.priority || ticket.priority,
          productId: v.productId, softwareVersion: v.softwareVersion || null, contractId: v.contractId, projectId: v.projectId, rowVersion: ticket.rowVersion });
      }
      const common = { ticketType: v.ticketType, title: v.title.trim(), description: v.description.trim(), impact: v.impact, contractId: v.contractId, projectId: v.projectId,
        productId: v.productId, softwareVersion: v.softwareVersion || null };
      return api.post<TicketDetail>(base, portal ? common : { ...common, customerId: v.customerId, priority: v.priority || null, requesterName: v.requesterName || null })
        .then(async (created) => {
          const failed = files.length ? await uploadFiles('TICKET', created.ticket.id, files) : [];
          failed.forEach((f) => toast.error(t('collab.uploadFailed', { name: f.file.name, error: f.error })));
          return { id: created.ticket.id };
        });
    },
    invalidate: [[base], ['tickets'], ['portal']],
    onSuccess: (r) => { onClose(); const id = (r as { id?: number } | undefined)?.id; if (!ticket && id) navigate(portal ? `/portal/tickets/${id}` : `/tickets/${id}`); },
  });
  const invalid = !v.title.trim() || !v.description.trim() || (!portal && !ticket && !v.customerId);
  return (
    <Modal open={open} onClose={onClose} size="lg" title={ticket ? t('tickets.edit') : t('tickets.create')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={save.isPending} onClick={() => { setTouched(true); if (!invalid) save.mutate(); }}>{ticket ? t('common.save') : t('common.submit')}</Button></>}>
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        {!portal && !ticket && (
          <Field label={t('tickets.customer')} required error={touched && !v.customerId ? t('validation.required') : undefined}><CustomerSelect value={v.customerId} onChange={(id) => setV({ ...v, customerId: id, contractId: null, projectId: null })} /></Field>
        )}
        {!portal && !ticket && <Field label={t('tickets.requester')}><Input value={v.requesterName} onChange={(e) => setV({ ...v, requesterName: e.target.value })} /></Field>}
        <Field label={t('tickets.type')} required><EnumSelect group="ticketType" codes={TicketTypes} placeholder={false} value={v.ticketType} onChange={(e) => setV({ ...v, ticketType: e.target.value })} /></Field>
        <Field label={t('tickets.impact')}><EnumSelect group="ticketPriority" codes={TicketPriorities} placeholder={false} value={v.impact} onChange={(e) => setV({ ...v, impact: e.target.value })} /></Field>
        {!portal && <Field label={t('tickets.priority')}><EnumSelect group="ticketPriority" codes={TicketPriorities} placeholder={ticket ? false : t('common.select')} value={v.priority} onChange={(e) => setV({ ...v, priority: e.target.value })} /></Field>}
        <Field label={t('tickets.subject')} required className="sm:col-span-2" error={touched && !v.title.trim() ? t('validation.required') : undefined}><Input value={v.title} onChange={(e) => setV({ ...v, title: e.target.value })} /></Field>
        <Field label={t('tickets.description')} required className="sm:col-span-2" error={touched && !v.description.trim() ? t('validation.required') : undefined}><Textarea rows={5} value={v.description} onChange={(e) => setV({ ...v, description: e.target.value })} /></Field>
        {portal && (
          <>
            <Field label={t('tickets.contract')}>
              <Select value={v.contractId ?? ''} onChange={(e) => setV({ ...v, contractId: e.target.value ? Number(e.target.value) : null })}>
                <option value="">—</option>{(dash.data?.contracts ?? []).map((c) => <option key={c.id} value={c.id}>{c.contractNumber ?? c.code} — {c.title}</option>)}
              </Select>
            </Field>
            <Field label={t('tickets.project')}>
              <Select value={v.projectId ?? ''} onChange={(e) => setV({ ...v, projectId: e.target.value ? Number(e.target.value) : null })}>
                <option value="">—</option>{(dash.data?.projects ?? []).map((p) => <option key={p.id} value={p.id}>{p.code} — {p.name}</option>)}
              </Select>
            </Field>
          </>
        )}
        {!portal && v.customerId && (
          <>
            <Field label={t('tickets.contract')}>
              <ContractPicker value={v.contractId} onChange={(id) => setV({ ...v, contractId: id })} customerId={v.customerId}
                initialLabel={ticket && ticket.contractId === v.contractId ? ticket.contractCode : undefined} />
            </Field>
            <Field label={t('tickets.project')}>
              <ProjectPicker value={v.projectId} onChange={(id) => setV({ ...v, projectId: id })} customerId={v.customerId}
                initialLabel={ticket && ticket.projectId === v.projectId ? ticket.projectCode : undefined} />
            </Field>
          </>
        )}
        {!portal && <Field label={t('tickets.product')}><ProductSelect value={v.productId} onChange={(id) => setV({ ...v, productId: id })} /></Field>}
        <Field label={t('tickets.softwareVersion')}><Input value={v.softwareVersion} onChange={(e) => setV({ ...v, softwareVersion: e.target.value })} /></Field>
        {!ticket && (
          <Field label={t('collab.evidence')} hint={t('collab.evidenceHint')} className="sm:col-span-2">
            <div>
              <input ref={fileInput} type="file" multiple accept={ATTACHMENT_ACCEPT} className="hidden" data-testid="ticket-evidence-input"
                onChange={(e) => { const list = Array.from(e.target.files ?? []); if (list.length) setFiles((x) => [...x, ...list]); e.target.value = ''; }} />
              <Button size="sm" variant="secondary" icon={<Paperclip className="h-4 w-4" />} onClick={() => fileInput.current?.click()}>{t('collab.addEvidence')}</Button>
              {files.length > 0 && (
                <ul className="mt-2 flex flex-wrap gap-2">
                  {files.map((f, i) => (
                    <li key={`${f.name}-${i}`} className="inline-flex items-center gap-1 rounded bg-slate-50 px-2 py-0.5 text-xs text-slate-700 ring-1 ring-slate-200">
                      <FileIcon type={f.type} />{f.name}<span className="text-slate-400">({formatBytes(f.size)})</span>
                      <button type="button" className="text-slate-400 hover:text-red-600" aria-label={t('collab.removeFile')} onClick={() => setFiles((x) => x.filter((_, j) => j !== i))}><X className="h-3 w-3" /></button>
                    </li>
                  ))}
                </ul>
              )}
            </div>
          </Field>
        )}
      </div>
    </Modal>
  );
}
