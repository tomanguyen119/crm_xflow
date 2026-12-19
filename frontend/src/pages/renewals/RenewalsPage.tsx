import { useEffect, useState } from 'react';
import { Link, useNavigate, useSearchParams } from 'react-router-dom';
import { CalendarClock, FilePlus2, MessageSquare, PhoneCall, RefreshCcw, Save, UserCog, Workflow } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { ProductLines } from '@/lib/codes';
import { formatDate, formatDateTime, formatMoney, todayInput } from '@/lib/format';
import { useApiMutation, useApiQuery, usePaged } from '@/lib/hooks';
import { enumLabel, tx } from '@/lib/i18n-helpers';
import { P } from '@/lib/permissions';
import {
  NO_CASE, RenewalChannels, RenewalResponses, RenewalStatuses, RenewalWindows, TermTypes, canCreateQuotation, isActiveCase, manualStatusOptions, parseDayList,
  type RenewalCase, type RenewalSettings, type ServiceTerm,
} from '@/lib/renewals';
import { Badge } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { Card, InfoGrid, PageHeader } from '@/components/ui/Card';
import { DataTable, Pagination } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { Checkbox, Field, Input, Select, Textarea } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { QueryView } from '@/components/ui/states';
import { RenewalExtensionSetting, RenewalPaymentCard } from '@/components/renewals/RenewalPayment';
import { Tabs } from '@/components/ui/Tabs';
import { UserSelect } from '@/components/shared/pickers';
import { CaseStatusBadge, DaysBadge } from '@/components/renewals/RenewalBadges';

const invalidate = [['renewals'], ['service-terms'], ['quotations']];

// ------------------------------ shared filters ------------------------------
function Opt({ codes, prefix }: { codes: readonly string[]; prefix: string }) {
  return <>{codes.map((c) => <option key={c} value={c}>{tx(`${prefix}.${c}`)}</option>)}</>;
}

function WindowSelect({ value, onChange, allowAll }: { value: string; onChange: (v: string) => void; allowAll?: boolean }) {
  const { t } = useTranslation();
  return (
    <Select aria-label={t('renewals.endDate')} value={value} onChange={(e) => onChange(e.target.value)}>
      {allowAll && <option value="">{t('renewals.allWindows')}</option>}
      {RenewalWindows.map((d) => <option key={d} value={d}>{t('renewals.window', { days: d })}</option>)}
    </Select>
  );
}

// ------------------------------ case actions ------------------------------
type Dialog = null | 'contact' | 'response' | 'status' | 'owner' | 'quotation';

function InteractionDialog({ kase, kind, onClose }: { kase: RenewalCase; kind: 'CONTACT' | 'RESPONSE' | null; onClose: () => void }) {
  const { t } = useTranslation();
  const [v, setV] = useState({ channel: 'CALL', response: '', note: '', nextFollowUpDate: '' });
  const [touched, setTouched] = useState(false);
  useEffect(() => { if (kind) { setV({ channel: 'CALL', response: kind === 'RESPONSE' ? 'INTERESTED' : '', note: '', nextFollowUpDate: '' }); setTouched(false); } }, [kind]);
  const m = useApiMutation({
    fn: () => api.post<RenewalCase>(`renewals/${kase.id}/interactions`, {
      kind, channel: v.channel || null, response: v.response || null, note: v.note.trim() || null, nextFollowUpDate: v.nextFollowUpDate || null,
    }),
    invalidate, success: kind === 'CONTACT' ? t('renewals.done.contact') : t('renewals.done.response'), onSuccess: onClose,
  });
  const invalid = (kind === 'CONTACT' && !v.channel) || (kind === 'RESPONSE' && !v.response);
  return (
    <Modal open={!!kind} onClose={onClose} title={kind === 'CONTACT' ? t('renewals.actions.logContact') : t('renewals.actions.logResponse')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={m.isPending} onClick={() => { setTouched(true); if (!invalid) m.mutate(); }}>{t('common.save')}</Button></>}>
      <div className="space-y-3">
        <Field label={t('renewals.form.channel')} required={kind === 'CONTACT'} error={touched && kind === 'CONTACT' && !v.channel ? t('validation.required') : undefined}>
          <Select aria-label={t('renewals.form.channel')} value={v.channel} onChange={(e) => setV({ ...v, channel: e.target.value })}>
            {kind === 'RESPONSE' && <option value="">—</option>}
            <Opt codes={RenewalChannels} prefix="renewals.channel" />
          </Select>
        </Field>
        <Field label={t('renewals.form.response')} required={kind === 'RESPONSE'} error={touched && kind === 'RESPONSE' && !v.response ? t('validation.required') : undefined}>
          <Select aria-label={t('renewals.form.response')} value={v.response} onChange={(e) => setV({ ...v, response: e.target.value })}>
            {kind === 'CONTACT' && <option value="">—</option>}
            <Opt codes={RenewalResponses} prefix="renewals.response" />
          </Select>
        </Field>
        <Field label={t('renewals.form.note')}><Textarea aria-label={t('renewals.form.note')} value={v.note} maxLength={2000} onChange={(e) => setV({ ...v, note: e.target.value })} /></Field>
        <Field label={t('renewals.form.nextFollowUp')}><Input type="date" min={todayInput()} value={v.nextFollowUpDate} onChange={(e) => setV({ ...v, nextFollowUpDate: e.target.value })} /></Field>
      </div>
    </Modal>
  );
}

function StatusDialog({ kase, open, onClose }: { kase: RenewalCase; open: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const options = manualStatusOptions(kase.status);
  const [status, setStatus] = useState(options[0]);
  const [reason, setReason] = useState('');
  const [touched, setTouched] = useState(false);
  useEffect(() => { if (open) { setStatus(options[0]); setReason(''); setTouched(false); } }, [open]); // eslint-disable-line react-hooks/exhaustive-deps
  const needReason = status === 'LOST';
  const m = useApiMutation({ fn: () => api.post<RenewalCase>(`renewals/${kase.id}/status`, { status, reason: reason.trim() || null }), invalidate, success: t('renewals.done.status'), onSuccess: onClose });
  return (
    <Modal open={open} onClose={onClose} size="sm" title={t('renewals.actions.changeStatus')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={m.isPending} onClick={() => { setTouched(true); if (!(needReason && !reason.trim())) m.mutate(); }}>{t('common.save')}</Button></>}>
      <div className="space-y-3">
        <Field label={t('renewals.form.status')}>
          <Select aria-label={t('renewals.form.status')} value={status} onChange={(e) => setStatus(e.target.value)}><Opt codes={options} prefix="renewals.status" /></Select>
        </Field>
        <Field label={needReason ? t('renewals.lostReason') : t('renewals.form.reason')} required={needReason} error={touched && needReason && !reason.trim() ? t('validation.required') : undefined}>
          <Textarea aria-label={t('renewals.form.reason')} value={reason} maxLength={1000} onChange={(e) => setReason(e.target.value)} />
        </Field>
      </div>
    </Modal>
  );
}

function OwnerDialog({ kase, open, onClose }: { kase: RenewalCase; open: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const [owner, setOwner] = useState<number | null>(kase.ownerUserId ?? null);
  useEffect(() => { if (open) setOwner(kase.ownerUserId ?? null); }, [open, kase.ownerUserId]);
  const m = useApiMutation({ fn: () => api.put<RenewalCase>(`renewals/${kase.id}/owner`, { ownerUserId: owner }), invalidate, success: t('renewals.done.owner'), onSuccess: onClose });
  return (
    <Modal open={open} onClose={onClose} size="sm" title={t('renewals.actions.assign')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={m.isPending} disabled={!owner} onClick={() => m.mutate()}>{t('common.save')}</Button></>}>
      <Field label={t('renewals.form.owner')} required><UserSelect value={owner} onChange={setOwner} allowEmpty={false} /></Field>
    </Modal>
  );
}

function QuotationDialog({ kase, open, onClose }: { kase: RenewalCase; open: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const nav = useNavigate();
  const [periods, setPeriods] = useState('1');
  const [validUntil, setValidUntil] = useState('');
  const [note, setNote] = useState('');
  useEffect(() => { if (open) { setPeriods('1'); setValidUntil(''); setNote(''); } }, [open]);
  const n = Number(periods);
  const valid = Number.isInteger(n) && n >= 1 && n <= 10;
  const m = useApiMutation({
    fn: () => api.post<RenewalCase>(`renewals/${kase.id}/quotation`, { periods: n, validUntil: validUntil || null, note: note.trim() || null }),
    invalidate, success: t('renewals.done.quotation'),
    onSuccess: (c) => { onClose(); if (c?.quotationId) nav(`/quotations/${c.quotationId}`); },
  });
  const cycle = kase.caseType === 'WARRANTY' ? 'ANNUAL' : kase.billingCycle ?? 'ANNUAL';
  return (
    <Modal open={open} onClose={onClose} title={t('renewals.actions.createQuotation')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={m.isPending} disabled={!valid} onClick={() => m.mutate()}>{t('common.create')}</Button></>}>
      <div className="space-y-3">
        {kase.caseType === 'WARRANTY' && <p className="rounded-md bg-amber-50 p-2 text-sm text-amber-800">{t('renewals.warrantyHint')}</p>}
        <Field label={t('renewals.form.periods')} required hint={t('renewals.form.periodsHint', { unit: tx(`renewals.unit.${cycle}`) })}
          error={!valid ? t('validation.range', { min: 1, max: 10 }) : undefined}>
          <Input aria-label={t('renewals.form.periods')} type="number" min={1} max={10} value={periods} onChange={(e) => setPeriods(e.target.value)} />
        </Field>
        {kase.renewalPrice != null && <p className="text-sm text-slate-600">{t('renewals.renewalPrice')}: <b>{formatMoney(kase.renewalPrice, kase.currency)}</b></p>}
        <Field label={t('renewals.form.validUntil')}><Input type="date" min={todayInput()} value={validUntil} onChange={(e) => setValidUntil(e.target.value)} /></Field>
        <Field label={t('renewals.form.note')}><Textarea value={note} maxLength={2000} onChange={(e) => setNote(e.target.value)} /></Field>
      </div>
    </Modal>
  );
}

/** Detail drawer of a renewal case: term, proposal, actions and the history of contacts / customer responses. */
export function RenewalCaseDrawer({ id, onClose }: { id: number | null; onClose: () => void }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const q = useApiQuery<RenewalCase>(['renewals', 'case', id], id ? `renewals/${id}` : null);
  const [dialog, setDialog] = useState<Dialog>(null);
  const close = () => setDialog(null);
  const canManage = can(P.RenewalsManage);
  return (
    <Modal open={id !== null} onClose={onClose} size="xl" title={q.data ? t('renewals.detail.title', { code: q.data.code }) : t('renewals.tabs.cases')}>
      <QueryView query={q}>
        {(c) => {
          const active = isActiveCase(c.status);
          return (
            <div className="space-y-4" data-testid="renewal-case">
              <div className="flex flex-wrap items-center gap-2">
                <CaseStatusBadge status={c.status} />
                <Badge tone="neutral">{tx(`renewals.termType.${c.caseType}`)}</Badge>
                {active && <DaysBadge days={c.daysRemaining} />}
                {c.lastResponse && <Badge tone="info">{tx(`renewals.response.${c.lastResponse}`)}</Badge>}
              </div>
              {c.caseType === 'WARRANTY' && active && <p className="rounded-md bg-amber-50 p-2 text-sm text-amber-800">{t('renewals.warrantyHint')}</p>}
              {canManage && active && (
                <div className="flex flex-wrap gap-2">
                  <Button size="sm" icon={<PhoneCall className="h-4 w-4" />} onClick={() => setDialog('contact')}>{t('renewals.actions.logContact')}</Button>
                  <Button size="sm" variant="secondary" icon={<MessageSquare className="h-4 w-4" />} onClick={() => setDialog('response')}>{t('renewals.actions.logResponse')}</Button>
                  {canCreateQuotation(c) && can(P.QuotationsCreate) && <Button size="sm" variant="accent" icon={<FilePlus2 className="h-4 w-4" />} onClick={() => setDialog('quotation')}>{t('renewals.actions.createQuotation')}</Button>}
                  <Button size="sm" variant="secondary" icon={<Workflow className="h-4 w-4" />} onClick={() => setDialog('status')}>{t('renewals.actions.changeStatus')}</Button>
                  {can(P.UsersView) && <Button size="sm" variant="secondary" icon={<UserCog className="h-4 w-4" />} onClick={() => setDialog('owner')}>{t('renewals.actions.assign')}</Button>}
                </div>
              )}
              {canManage && c.status === 'LOST' && c.termStatus === 'ACTIVE' && (
                <Button size="sm" variant="secondary" icon={<Workflow className="h-4 w-4" />} onClick={() => setDialog('status')}>{t('renewals.actions.changeStatus')}</Button>
              )}
              <Card>
                <InfoGrid cols={3} items={[
                  { label: t('renewals.customer'), value: c.customerName },
                  { label: t('renewals.contract'), value: can(P.ContractsView) ? <Link className="text-brand-700 hover:underline" to={`/contracts/${c.contractId}`}>{c.contractCode} · {c.contractTitle}</Link> : c.contractCode },
                  { label: t('renewals.owner'), value: c.ownerName ?? '—' },
                  { label: t('renewals.term'), value: <span>{c.termName}{c.productName ? ` · ${c.productName}` : ''}</span> },
                  { label: t('renewals.endDate'), value: formatDate(c.termEndDate) },
                  { label: t('renewals.renewalPrice'), value: c.renewalPrice != null ? `${formatMoney(c.renewalPrice, c.currency)}${c.billingCycle ? ` / ${tx(`renewals.unit.${c.billingCycle}`)}` : ''}` : '—' },
                  { label: t('renewals.lastContact'), value: formatDateTime(c.lastContactAt) },
                  { label: t('renewals.nextFollowUp'), value: formatDate(c.nextFollowUpDate) },
                  { label: t('renewals.quotation'), value: c.quotationId ? <Link className="text-brand-700 hover:underline" to={`/quotations/${c.quotationId}`}>{c.quotationCode}{c.quotationStatus ? ` · ${enumLabel('quotationStatus', c.quotationStatus)}` : ''}{c.quotationTotal != null ? ` · ${formatMoney(c.quotationTotal, c.currency)}` : ''}</Link> : '—' },
                  ...(c.proposedMonths ? [{ label: t('renewals.proposed'), value: t('renewals.proposedValue', { periods: c.proposedPeriods ?? 1, unit: tx(`renewals.unit.${c.caseType === 'WARRANTY' ? 'ANNUAL' : c.billingCycle ?? 'ANNUAL'}`), months: c.proposedMonths }) }] : []),
                  ...(c.newEndDate ? [{ label: t('renewals.newEndDate'), value: formatDate(c.newEndDate) }] : []),
                  ...(c.renewalContractId ? [{ label: t('renewals.renewalContract'), value: <Link className="text-brand-700 hover:underline" to={`/contracts/${c.renewalContractId}`}>{c.renewalContractCode}</Link> }] : []),
                  ...(c.expiredAt ? [{ label: t('renewals.expiredAt'), value: formatDateTime(c.expiredAt) }] : []),
                  ...(c.lostReason ? [{ label: t('renewals.lostReason'), value: c.lostReason, full: true }] : []),
                ]} />
                {active && <p className="mt-3 text-xs text-slate-500">{t('renewals.wonHint')}</p>}
              </Card>
              <RenewalPaymentCard c={c} />
              <Card title={t('renewals.detail.history')}>
                {(c.logs?.length ?? 0) === 0 ? <p className="text-sm text-slate-500">{t('renewals.detail.noLogs')}</p> : (
                  <ol className="space-y-3" data-testid="renewal-logs">
                    {c.logs!.map((l) => (
                      <li key={l.id} className="border-l-2 border-slate-200 pl-3">
                        <div className="text-sm font-medium text-slate-800">
                          {tx(`renewals.logType.${l.logType}`)}
                          {l.channel && <span className="font-normal text-slate-600"> · {tx(`renewals.channel.${l.channel}`)}</span>}
                          {l.response && <span className="font-normal text-slate-600"> · {tx(`renewals.response.${l.response}`)}</span>}
                          {l.toStatus && <span className="font-normal text-slate-600"> · {l.fromStatus ? `${tx(`renewals.status.${l.fromStatus}`)} → ` : ''}{tx(`renewals.status.${l.toStatus}`)}</span>}
                        </div>
                        {l.note && <p className="whitespace-pre-wrap text-sm text-slate-600">{l.note}</p>}
                        <p className="text-xs text-slate-400">{formatDateTime(l.occurredAt)}{l.createdByName ? ` · ${l.createdByName}` : ''}</p>
                      </li>
                    ))}
                  </ol>
                )}
              </Card>
              <InteractionDialog kase={c} kind={dialog === 'contact' ? 'CONTACT' : dialog === 'response' ? 'RESPONSE' : null} onClose={close} />
              <StatusDialog kase={c} open={dialog === 'status'} onClose={close} />
              <OwnerDialog kase={c} open={dialog === 'owner'} onClose={close} />
              <QuotationDialog kase={c} open={dialog === 'quotation'} onClose={close} />
            </div>
          );
        }}
      </QueryView>
    </Modal>
  );
}

// ------------------------------ tabs ------------------------------
function CasesTab({ onOpen }: { onOpen: (id: number) => void }) {
  const { t } = useTranslation();
  const [f, setF] = useState({ windowDays: '', status: '', caseType: '', ownerUserId: null as number | null, productLine: '', activeOnly: true, search: '' });
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(20);
  const list = usePaged<RenewalCase>('renewals', {
    windowDays: f.windowDays || undefined, status: f.status || undefined, caseType: f.caseType || undefined, ownerUserId: f.ownerUserId ?? undefined,
    productLine: f.productLine || undefined, activeOnly: f.activeOnly && !f.status ? true : undefined, search: f.search || undefined, page, pageSize,
  });
  const set = (patch: Partial<typeof f>) => { setF((x) => ({ ...x, ...patch })); setPage(1); };
  return (
    <Card bodyClassName="p-0">
      <FilterBar search={f.search} onSearch={(search) => set({ search })} onReset={() => set({ windowDays: '', status: '', caseType: '', ownerUserId: null, productLine: '', activeOnly: true, search: '' })}>
        <FilterItem label={t('renewals.endDate')}><WindowSelect value={f.windowDays} onChange={(windowDays) => set({ windowDays })} allowAll /></FilterItem>
        <FilterItem label={t('common.status')}>
          <Select aria-label={t('common.status')} value={f.status} onChange={(e) => set({ status: e.target.value })}><option value="">{t('common.all')}</option><Opt codes={RenewalStatuses} prefix="renewals.status" /></Select>
        </FilterItem>
        <FilterItem label={t('renewals.type')} className="w-44">
          <Select aria-label={t('renewals.type')} value={f.caseType} onChange={(e) => set({ caseType: e.target.value })}><option value="">{t('common.all')}</option><Opt codes={TermTypes} prefix="renewals.termType" /></Select>
        </FilterItem>
        <FilterItem label={t('renewals.owner')} className="w-44"><UserSelect value={f.ownerUserId} onChange={(ownerUserId) => set({ ownerUserId })} placeholder={t('common.all')} /></FilterItem>
        <FilterItem label={t('renewals.productLine')}>
          <Select aria-label={t('renewals.productLine')} value={f.productLine} onChange={(e) => set({ productLine: e.target.value })}>
            <option value="">{t('common.all')}</option>{ProductLines.map((p) => <option key={p} value={p}>{enumLabel('productLine', p)}</option>)}
          </Select>
        </FilterItem>
        <div className="pb-1.5"><Checkbox label={t('renewals.activeOnly')} checked={f.activeOnly} disabled={!!f.status} onChange={(e) => set({ activeOnly: e.target.checked })} /></div>
      </FilterBar>
      <DataTable<RenewalCase> rows={list.data?.items} loading={list.isLoading} fetching={list.isFetching} error={list.error} onRetry={() => void list.refetch()}
        rowKey={(r) => r.id} onRowClick={(r) => onOpen(r.id)} empty={t('renewals.emptyCases')}
        columns={[
          { key: 'code', header: t('renewals.code'), render: (r) => <span className="font-mono text-xs">{r.code}</span> },
          { key: 'customer', header: t('renewals.customer'), render: (r) => <div><div className="font-medium">{r.customerName}</div><div className="text-xs text-slate-500">{r.contractCode}</div></div> },
          { key: 'term', header: t('renewals.term'), render: (r) => <div><div>{r.termName}</div><div className="text-xs text-slate-500">{tx(`renewals.termType.${r.caseType}`)}{r.productLine ? ` · ${enumLabel('productLine', r.productLine)}` : ''}</div></div> },
          { key: 'termEndDate', header: t('renewals.endDate'), render: (r) => <div><div>{formatDate(r.termEndDate)}</div>{isActiveCase(r.status) && <DaysBadge days={r.daysRemaining} />}</div> },
          { key: 'status', header: t('common.status'), render: (r) => <CaseStatusBadge status={r.status} /> },
          { key: 'owner', header: t('renewals.owner'), render: (r) => r.ownerName ?? '—' },
          { key: 'lastResponse', header: t('renewals.lastResponse'), render: (r) => (r.lastResponse ? tx(`renewals.response.${r.lastResponse}`) : '—') },
          { key: 'quotation', header: t('renewals.quotation'), render: (r) => (r.quotationCode ? `${r.quotationCode}${r.quotationStatus ? ` · ${enumLabel('quotationStatus', r.quotationStatus)}` : ''}` : '—') },
        ]} />
      {list.data && <Pagination page={page} pageSize={pageSize} total={list.data.total} onPage={setPage} onPageSize={(s) => { setPageSize(s); setPage(1); }} />}
    </Card>
  );
}

function ExpiringTab({ onOpen }: { onOpen: (id: number) => void }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const [f, setF] = useState({ windowDays: '90', termType: '', ownerUserId: null as number | null, productLine: '', caseStatus: '', includeExpired: true, search: '' });
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(20);
  const list = usePaged<ServiceTerm>('renewals/expiring', {
    windowDays: f.windowDays, termType: f.termType || undefined, ownerUserId: f.ownerUserId ?? undefined, productLine: f.productLine || undefined,
    caseStatus: f.caseStatus || undefined, includeExpired: f.includeExpired, search: f.search || undefined, page, pageSize,
  });
  const set = (patch: Partial<typeof f>) => { setF((x) => ({ ...x, ...patch })); setPage(1); };
  const openCase = useApiMutation({
    fn: (termId: number) => api.post<RenewalCase>(`service-terms/${termId}/renewal-case`),
    invalidate, success: t('renewals.done.caseOpened'), onSuccess: (c) => { if (c?.id) onOpen(c.id); },
  });
  return (
    <Card bodyClassName="p-0">
      <FilterBar search={f.search} onSearch={(search) => set({ search })} onReset={() => set({ windowDays: '90', termType: '', ownerUserId: null, productLine: '', caseStatus: '', includeExpired: true, search: '' })}>
        <FilterItem label={t('renewals.endDate')}><WindowSelect value={f.windowDays} onChange={(windowDays) => set({ windowDays })} /></FilterItem>
        <FilterItem label={t('renewals.type')} className="w-44">
          <Select aria-label={t('renewals.type')} value={f.termType} onChange={(e) => set({ termType: e.target.value })}><option value="">{t('common.all')}</option><Opt codes={TermTypes} prefix="renewals.termType" /></Select>
        </FilterItem>
        <FilterItem label={t('renewals.owner')} className="w-44"><UserSelect value={f.ownerUserId} onChange={(ownerUserId) => set({ ownerUserId })} placeholder={t('common.all')} /></FilterItem>
        <FilterItem label={t('renewals.productLine')}>
          <Select aria-label={t('renewals.productLine')} value={f.productLine} onChange={(e) => set({ productLine: e.target.value })}>
            <option value="">{t('common.all')}</option>{ProductLines.map((p) => <option key={p} value={p}>{enumLabel('productLine', p)}</option>)}
          </Select>
        </FilterItem>
        <FilterItem label={t('renewals.caseStatus')}>
          <Select aria-label={t('renewals.caseStatus')} value={f.caseStatus} onChange={(e) => set({ caseStatus: e.target.value })}>
            <option value="">{t('common.all')}</option><option value={NO_CASE}>{t('renewals.noCase')}</option><Opt codes={RenewalStatuses} prefix="renewals.status" />
          </Select>
        </FilterItem>
        <div className="pb-1.5"><Checkbox label={t('renewals.includeExpired')} checked={f.includeExpired} onChange={(e) => set({ includeExpired: e.target.checked })} /></div>
      </FilterBar>
      <DataTable<ServiceTerm> rows={list.data?.items} loading={list.isLoading} fetching={list.isFetching} error={list.error} onRetry={() => void list.refetch()}
        rowKey={(r) => r.id} empty={t('renewals.emptyExpiring')}
        columns={[
          { key: 'customer', header: t('renewals.customer'), render: (r) => <div><div className="font-medium">{r.customerName}</div>{can(P.ContractsView) ? <Link className="text-xs text-brand-700 hover:underline" to={`/contracts/${r.contractId}`}>{r.contractCode}</Link> : <span className="text-xs text-slate-500">{r.contractCode}</span>}</div> },
          { key: 'term', header: t('renewals.term'), render: (r) => <div><div>{r.name}</div><div className="text-xs text-slate-500">{tx(`renewals.termType.${r.termType}`)}{r.productLine ? ` · ${enumLabel('productLine', r.productLine)}` : ''}</div></div> },
          { key: 'endDate', header: t('renewals.endDate'), render: (r) => formatDate(r.endDate) },
          { key: 'remaining', header: t('renewals.remaining'), render: (r) => <DaysBadge days={r.daysRemaining} /> },
          { key: 'renewalPrice', header: t('renewals.renewalPrice'), align: 'right', render: (r) => (r.renewalPrice != null ? formatMoney(r.renewalPrice, r.currency) : '—') },
          { key: 'case', header: t('renewals.caseStatus'), render: (r) => <CaseStatusBadge status={r.caseStatus} /> },
          { key: 'owner', header: t('renewals.owner'), render: (r) => r.caseOwnerName ?? '—' },
          { key: 'actions', header: '', align: 'right', render: (r) => (r.caseId
            ? <Button size="sm" variant="ghost" onClick={() => onOpen(r.caseId!)}>{t('renewals.actions.viewCase')}</Button>
            : can(P.RenewalsManage) && <Button size="sm" variant="ghost" icon={<CalendarClock className="h-4 w-4" />} loading={openCase.isPending && openCase.variables === r.id} onClick={() => openCase.mutate(r.id)}>{t('renewals.actions.openCase')}</Button>) },
        ]} />
      {list.data && <Pagination page={page} pageSize={pageSize} total={list.data.total} onPage={setPage} onPageSize={(s) => { setPageSize(s); setPage(1); }} />}
    </Card>
  );
}

/** Reminder cycle (core.Settings renewals.reminders): days before / after the end date. Editable with settings.manage. */
export function RenewalSettingsTab() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const q = useApiQuery<RenewalSettings>(['renewals', 'settings'], 'renewals/settings');
  const [before, setBefore] = useState('');
  const [after, setAfter] = useState('');
  const [touched, setTouched] = useState(false);
  useEffect(() => { if (q.data) { setBefore(q.data.daysBefore.join(', ')); setAfter(q.data.daysAfter.join(', ')); } }, [q.data]);
  const b = parseDayList(before, 'before');
  const a = parseDayList(after, 'after');
  const editable = can(P.SettingsManage);
  const save = useApiMutation({
    fn: () => api.put<RenewalSettings>('renewals/settings', { daysBefore: b.values, daysAfter: a.values }),
    invalidate: [['renewals', 'settings']], success: t('renewals.done.settingsSaved'),
  });
  return (
    <Card title={t('renewals.settings.title')}>
      <QueryView query={q}>
        {(s) => (
          <div className="max-w-xl space-y-3">
            <p className="text-sm text-slate-600">{t('renewals.settings.hint')}</p>
            <Field label={t('renewals.settings.daysBefore')} required hint={t('renewals.settings.daysBeforeHint')} error={touched && b.error ? tx(`renewals.settings.errors.${b.error}`) : undefined}>
              <Input aria-label={t('renewals.settings.daysBefore')} value={before} disabled={!editable} invalid={touched && !!b.error} onChange={(e) => setBefore(e.target.value)} />
            </Field>
            <Field label={t('renewals.settings.daysAfter')} hint={t('renewals.settings.daysAfterHint')} error={touched && a.error ? tx(`renewals.settings.errors.${a.error}`) : undefined}>
              <Input aria-label={t('renewals.settings.daysAfter')} value={after} disabled={!editable} invalid={touched && !!a.error} onChange={(e) => setAfter(e.target.value)} />
            </Field>
            <ul className="list-disc pl-5 text-sm text-slate-600">
              <li>{t('renewals.settings.window', { days: s.windowDays })}</li>
              <li>{t('renewals.settings.lookback', { days: s.lookbackDays })}</li>
            </ul>
            {editable
              ? <Button icon={<Save className="h-4 w-4" />} loading={save.isPending} onClick={() => { setTouched(true); if (!b.error && !a.error) save.mutate(); }}>{t('common.save')}</Button>
              : <p className="text-xs text-slate-500">{t('renewals.settings.readonly')}</p>}
          </div>
        )}
      </QueryView>
    </Card>
  );
}

export default function RenewalsPage() {
  const { t } = useTranslation();
  const [sp, setSp] = useSearchParams();
  const tab = sp.get('tab') ?? 'cases';
  const caseId = Number(sp.get('case')) || null;
  const update = (patch: Record<string, string | null>) => {
    const next = new URLSearchParams(sp);
    for (const [k, v] of Object.entries(patch)) if (v === null) next.delete(k); else next.set(k, v);
    setSp(next, { replace: true });
  };
  const open = (id: number) => update({ case: String(id) });
  return (
    <div>
      <PageHeader title={<span className="flex items-center gap-2"><RefreshCcw className="h-5 w-5 text-brand-700" />{t('renewals.title')}</span>} subtitle={t('renewals.subtitle')} />
      <Tabs active={tab} onChange={(k) => update({ tab: k === 'cases' ? null : k })} tabs={[
        { key: 'cases', label: t('renewals.tabs.cases') },
        { key: 'expiring', label: t('renewals.tabs.expiring') },
        { key: 'settings', label: t('renewals.tabs.settings') },
      ]} />
      {tab === 'cases' && <CasesTab onOpen={open} />}
      {tab === 'expiring' && <ExpiringTab onOpen={open} />}
      {tab === 'settings' && <><RenewalSettingsTab /><RenewalExtensionSetting /></>}
      <RenewalCaseDrawer id={caseId} onClose={() => update({ case: null })} />
    </div>
  );
}
