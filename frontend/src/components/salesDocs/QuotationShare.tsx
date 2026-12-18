import { useEffect, useMemo, useState } from 'react';
import { Copy, Eye, FileDown, Link2, Mail, Send, XCircle } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { formatDateTime } from '@/lib/format';
import { useApiMutation, useApiQuery, usePaged } from '@/lib/hooks';
import { P } from '@/lib/permissions';
import { useToast } from '@/lib/toast';
import type { Contact, Quotation } from '@/types/models';
import type { QuotationEmailTemplate, QuotationLink, QuotationLinkCreated, QuotationTracking, SendQuotationEmailResponse } from '@/types/salesDocs';
import { Button } from '@/components/ui/Button';
import { Card } from '@/components/ui/Card';
import { Badge, StatusBadge } from '@/components/ui/Badge';
import { Checkbox, Field, Input, Select, Textarea } from '@/components/ui/form';
import { ConfirmDialog, Modal } from '@/components/ui/Modal';

/** Quotation statuses that may be shared with the customer (as the backend rule). */
export const SHAREABLE_QUOTATION_STATUSES = ['APPROVED', 'SENT', 'ACCEPTED'];

/** `POST quotations/{id}/email`: recipients from the customer's contacts, template + optional message, PDF attached, one tracked link each. */
export function QuotationSendEmailDialog({ quotation, open, onClose }: { quotation: Quotation; open: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const contacts = usePaged<Contact>('contacts', { customerId: quotation.customerId, pageSize: 100 }, open);
  const templates = useApiQuery<QuotationEmailTemplate[]>(['quotations', 'email-templates'], open ? 'quotations/email-templates' : null);
  const codes = useMemo(() => [...new Set((templates.data ?? []).map((x) => x.code))], [templates.data]);
  const [selected, setSelected] = useState<number[]>([]);
  const [templateCode, setTemplateCode] = useState('');
  const [language, setLanguage] = useState<'vi' | 'en'>('vi');
  const [subject, setSubject] = useState('');
  const [message, setMessage] = useState('');
  const [attachPdf, setAttachPdf] = useState(true);
  const [days, setDays] = useState('30');
  const [result, setResult] = useState<SendQuotationEmailResponse | null>(null);
  useEffect(() => {
    if (!open) return;
    setSelected(quotation.contactId ? [quotation.contactId] : []);
    setSubject(''); setMessage(''); setAttachPdf(true); setDays('30'); setResult(null); setLanguage('vi');
  }, [open, quotation.contactId]);
  useEffect(() => { if (!templateCode && codes.length) setTemplateCode(codes.includes('QUOTATION_SEND') ? 'QUOTATION_SEND' : codes[0]); }, [codes, templateCode]);
  const send = useApiMutation({
    fn: () => api.post<SendQuotationEmailResponse>(`quotations/${quotation.id}/email`, {
      contactIds: selected, templateCode, language, subject: subject.trim() || null, message: message.trim() || null, attachPdf, linkValidDays: Number(days),
    }),
    invalidate: [['quotations'], ['quotation-tracking', quotation.id], ['opportunities']],
    success: (r) => t('salesDocs.quotation.sentCount', { sent: r.sentCount, total: r.results.length }),
    onSuccess: (r) => setResult(r),
  });
  const daysOk = Number(days) >= 1 && Number(days) <= 180;
  const rows = contacts.data?.items ?? [];
  const toggle = (id: number) => setSelected((s) => (s.includes(id) ? s.filter((x) => x !== id) : [...s, id]));
  return (
    <Modal open={open} onClose={onClose} size="lg" title={t('salesDocs.quotation.sendTitle', { code: quotation.code })}
      footer={result
        ? <Button onClick={onClose}>{t('common.close')}</Button>
        : <><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button>
          <Button icon={<Send className="h-4 w-4" />} loading={send.isPending} disabled={selected.length === 0 || !templateCode || !daysOk} onClick={() => send.mutate()}>{t('salesDocs.quotation.send')}</Button></>}>
      {result ? (
        <ul className="space-y-2 text-sm" data-testid="email-results">
          {result.results.map((r) => (
            <li key={r.recipient} className="flex items-center justify-between gap-2">
              <span>{r.recipient}</span>
              <span className="flex items-center gap-2"><StatusBadge group="messageStatus" code={r.status} />{r.blockReason && <span className="text-xs text-slate-500">{r.blockReason}</span>}</span>
            </li>
          ))}
        </ul>
      ) : (
        <div className="space-y-3">
          <Field label={t('salesDocs.quotation.recipients')} required hint={t('salesDocs.quotation.recipientsHint')}>
            <div className="max-h-48 space-y-1 overflow-y-auto rounded-md border border-slate-200 p-2">
              {contacts.isLoading && <p className="text-sm text-slate-500">{t('common.loading')}</p>}
              {!contacts.isLoading && rows.length === 0 && <p className="text-sm text-slate-500">{t('salesDocs.quotation.noContacts')}</p>}
              {rows.map((c) => (
                <Checkbox key={c.id} checked={selected.includes(c.id!)} disabled={!c.email} onChange={() => toggle(c.id!)}
                  label={<span>{c.fullName} <span className="text-slate-500">{c.email ?? t('salesDocs.quotation.noEmail')}</span></span>} />
              ))}
            </div>
          </Field>
          <div className="grid grid-cols-1 gap-3 sm:grid-cols-3">
            <Field label={t('salesDocs.quotation.template')} required>
              <Select value={templateCode} onChange={(e) => setTemplateCode(e.target.value)}>
                {codes.length === 0 && <option value="">{t('salesDocs.quotation.noTemplates')}</option>}
                {codes.map((c) => <option key={c} value={c}>{templates.data?.find((x) => x.code === c && x.language === language)?.name ?? c}</option>)}
              </Select>
            </Field>
            <Field label={t('salesDocs.quotation.language')}>
              <Select value={language} onChange={(e) => setLanguage(e.target.value as 'vi' | 'en')}>
                <option value="vi">Tiếng Việt</option><option value="en">English</option>
              </Select>
            </Field>
            <Field label={t('salesDocs.quotation.linkValidDays')} error={daysOk ? undefined : t('salesDocs.quotation.linkValidDaysError')}>
              <Input type="number" min={1} max={180} value={days} onChange={(e) => setDays(e.target.value)} />
            </Field>
          </div>
          <Field label={t('salesDocs.quotation.subject')} hint={t('salesDocs.quotation.subjectHint')}><Input value={subject} maxLength={300} onChange={(e) => setSubject(e.target.value)} /></Field>
          <Field label={t('salesDocs.quotation.message')}><Textarea rows={4} value={message} maxLength={2000} onChange={(e) => setMessage(e.target.value)} /></Field>
          <Checkbox checked={attachPdf} onChange={(e) => setAttachPdf(e.target.checked)} label={t('salesDocs.quotation.attachPdf')} />
        </div>
      )}
    </Modal>
  );
}

function CreateLinkDialog({ quotationId, open, onClose }: { quotationId: number; open: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const toast = useToast();
  const [days, setDays] = useState('30');
  const [language, setLanguage] = useState<'vi' | 'en'>('vi');
  const [created, setCreated] = useState<QuotationLinkCreated | null>(null);
  useEffect(() => { if (open) { setDays('30'); setCreated(null); } }, [open]);
  const m = useApiMutation({
    fn: () => api.post<QuotationLinkCreated>(`quotations/${quotationId}/links`, { validDays: Number(days), language }),
    invalidate: [['quotation-tracking', quotationId]], success: false, onSuccess: setCreated,
  });
  const copy = (url: string) => void navigator.clipboard?.writeText(url).then(() => toast.success(t('salesDocs.quotation.copied')));
  return (
    <Modal open={open} onClose={onClose} size="sm" title={t('salesDocs.quotation.createLink')}
      footer={created ? <Button onClick={onClose}>{t('common.close')}</Button>
        : <><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={m.isPending} disabled={!(Number(days) >= 1 && Number(days) <= 180)} onClick={() => m.mutate()}>{t('common.create')}</Button></>}>
      {created ? (
        <div className="space-y-2 text-sm">
          <p>{t('salesDocs.quotation.linkCreated', { date: formatDateTime(created.expiresAt) })}</p>
          <div className="flex gap-2"><Input readOnly value={created.url} onFocus={(e) => e.target.select()} /><Button size="sm" variant="secondary" icon={<Copy className="h-4 w-4" />} onClick={() => copy(created.url)}>{t('salesDocs.quotation.copy')}</Button></div>
        </div>
      ) : (
        <div className="space-y-3">
          <Field label={t('salesDocs.quotation.linkValidDays')}><Input type="number" min={1} max={180} value={days} onChange={(e) => setDays(e.target.value)} /></Field>
          <Field label={t('salesDocs.quotation.language')}>
            <Select value={language} onChange={(e) => setLanguage(e.target.value as 'vi' | 'en')}><option value="vi">Tiếng Việt</option><option value="en">English</option></Select>
          </Field>
        </div>
      )}
    </Modal>
  );
}

/** `GET quotations/{id}/tracking`: "viewed N times / last viewed", links (revocable) and e-mails sent. */
export function QuotationTrackingCard({ quotation }: { quotation: Quotation }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const q = useApiQuery<QuotationTracking>(['quotation-tracking', quotation.id], `quotations/${quotation.id}/tracking`);
  const [linkOpen, setLinkOpen] = useState(false);
  const [revoke, setRevoke] = useState<QuotationLink | null>(null);
  const revokeM = useApiMutation({
    fn: (id: number) => api.post(`quotations/${quotation.id}/links/${id}/revoke`),
    invalidate: [['quotation-tracking', quotation.id]], success: t('salesDocs.quotation.revoked'), onSuccess: () => setRevoke(null),
  });
  const canShare = can(P.QuotationsSend) && SHAREABLE_QUOTATION_STATUSES.includes(quotation.status);
  const d = q.data;
  return (
    <Card title={t('salesDocs.quotation.tracking')} actions={canShare && <Button size="sm" variant="secondary" icon={<Link2 className="h-4 w-4" />} onClick={() => setLinkOpen(true)}>{t('salesDocs.quotation.createLink')}</Button>}>
      {!d ? <p className="text-sm text-slate-500">{q.isLoading ? t('common.loading') : '—'}</p> : (
        <div className="space-y-3 text-sm">
          <div className="flex flex-wrap items-center gap-3" data-testid="quotation-views">
            <span className="inline-flex items-center gap-1 font-medium"><Eye className="h-4 w-4 text-brand-700" />{t('salesDocs.quotation.viewedTimes', { count: d.viewCount })}</span>
            <span className="inline-flex items-center gap-1 text-slate-600"><FileDown className="h-4 w-4" />{t('salesDocs.quotation.pdfDownloads', { count: d.pdfDownloadCount })}</span>
            <span className="text-slate-600">{d.lastViewedAt ? t('salesDocs.quotation.lastViewed', { date: formatDateTime(d.lastViewedAt) }) : t('salesDocs.quotation.notViewed')}</span>
          </div>
          {d.links.length > 0 && (
            <div>
              <div className="mb-1 font-medium text-slate-700">{t('salesDocs.quotation.links')}</div>
              <ul className="space-y-1">
                {d.links.map((l) => (
                  <li key={l.id} className="flex flex-wrap items-center justify-between gap-2">
                    <span>{l.recipientEmail ?? l.contactName ?? t('salesDocs.quotation.manualLink')} <span className="text-xs text-slate-500">· {t('salesDocs.quotation.linkViews', { count: l.viewCount })} · {t('salesDocs.quotation.expires', { date: formatDateTime(l.expiresAt) })}</span></span>
                    <span className="flex items-center gap-2">
                      {l.isActive ? <Badge tone="success">{t('salesDocs.quotation.active')}</Badge> : <Badge tone="neutral">{l.revokedAt ? t('salesDocs.quotation.revokedBadge') : t('salesDocs.quotation.expiredBadge')}</Badge>}
                      {l.isActive && can(P.QuotationsSend) && <Button size="sm" variant="ghost" icon={<XCircle className="h-4 w-4" />} onClick={() => setRevoke(l)}>{t('salesDocs.quotation.revoke')}</Button>}
                    </span>
                  </li>
                ))}
              </ul>
            </div>
          )}
          {d.emails.length > 0 && (
            <div>
              <div className="mb-1 font-medium text-slate-700">{t('salesDocs.quotation.emails')}</div>
              <ul className="space-y-1">
                {d.emails.map((e) => (
                  <li key={e.id} className="flex flex-wrap items-center justify-between gap-2">
                    <span className="inline-flex items-center gap-1"><Mail className="h-3.5 w-3.5 text-slate-400" />{e.recipient} <span className="text-xs text-slate-500">· {formatDateTime(e.sentAt)}{e.sentByName ? ` · ${e.sentByName}` : ''}</span></span>
                    <StatusBadge group="messageStatus" code={e.status} />
                  </li>
                ))}
              </ul>
            </div>
          )}
        </div>
      )}
      <CreateLinkDialog quotationId={quotation.id} open={linkOpen} onClose={() => setLinkOpen(false)} />
      <ConfirmDialog open={!!revoke} onClose={() => setRevoke(null)} danger loading={revokeM.isPending} message={t('salesDocs.quotation.revokeConfirm')} onConfirm={() => revoke && revokeM.mutate(revoke.id)} />
    </Card>
  );
}
