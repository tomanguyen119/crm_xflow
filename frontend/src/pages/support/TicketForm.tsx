import { useEffect, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { TicketPriorities, TicketTypes } from '@/lib/codes';
import { useApiMutation, useApiQuery } from '@/lib/hooks';
import type { PortalDashboard, ProjectListItem, Ticket } from '@/types/delivery';
import type { Contract } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { EnumSelect, Field, Input, Select, Textarea } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { RemoteSelect } from '@/components/shared/RemoteSelect';
import { CustomerSelect, ProductSelect } from '@/components/shared/pickers';

/**
 * Ticket form. Staff (`portal=false`) pick the customer and may set priority; customers (`portal=true`) post to
 * portal/tickets, where the company comes from the account and contracts/projects are limited to their own.
 */
export function TicketFormDialog({ open, onClose, ticket, portal }: { open: boolean; onClose: () => void; ticket?: Ticket | null; portal?: boolean }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const blank = { customerId: null as number | null, contractId: null as number | null, projectId: null as number | null, productId: null as number | null, softwareVersion: '',
    ticketType: 'SUPPORT', title: '', description: '', impact: 'MEDIUM', priority: '', requesterName: '' };
  const [v, setV] = useState(blank);
  const [touched, setTouched] = useState(false);
  const dash = useApiQuery<PortalDashboard>(['portal', 'dashboard'], 'portal/dashboard', undefined, open && !!portal);
  useEffect(() => {
    if (!open) return;
    setTouched(false);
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
      return api.post<{ id: number }>(base, portal ? common : { ...common, customerId: v.customerId, priority: v.priority || null, requesterName: v.requesterName || null });
    },
    invalidate: [[base], ['tickets'], ['portal']],
    onSuccess: (r) => { onClose(); const id = (r as { id?: number } | undefined)?.id; if (!ticket && id) navigate(portal ? `/portal/tickets/${id}` : `/tickets/${id}`); },
  });
  const invalid = !v.title.trim() || !v.description.trim() || (!portal && !ticket && !v.customerId);
  const customerQuery = !portal && v.customerId ? { customerId: v.customerId } : undefined;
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
              <RemoteSelect<Contract> path="contracts" value={v.contractId} onChange={(id) => setV({ ...v, contractId: id })} extraQuery={customerQuery}
                getLabel={(c) => `${c.code ?? ''} — ${c.title}`} initialLabel={ticket?.contractCode} />
            </Field>
            <Field label={t('tickets.project')}>
              <RemoteSelect<ProjectListItem> path="projects" value={v.projectId} onChange={(id) => setV({ ...v, projectId: id })} extraQuery={customerQuery}
                getLabel={(p) => `${p.code} — ${p.name}`} initialLabel={ticket?.projectCode} lookupById={false} />
            </Field>
          </>
        )}
        {!portal && <Field label={t('tickets.product')}><ProductSelect value={v.productId} onChange={(id) => setV({ ...v, productId: id })} /></Field>}
        <Field label={t('tickets.softwareVersion')}><Input value={v.softwareVersion} onChange={(e) => setV({ ...v, softwareVersion: e.target.value })} /></Field>
      </div>
    </Modal>
  );
}
