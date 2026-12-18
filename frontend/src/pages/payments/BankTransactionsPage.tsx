import { useEffect, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { Ban, FileSpreadsheet, Landmark, Link2, Upload } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { formatDate, formatDateTime, formatMoney } from '@/lib/format';
import { useApiMutation, useApiQuery, usePaged } from '@/lib/hooks';
import { tx } from '@/lib/i18n-helpers';
import { P } from '@/lib/permissions';
import type { Contract } from '@/types/models';
import {
  BANK_FIELDS, type BankField, type BankMapping, type BankMatchSuggestion, type BankStatementImport, type BankStatementImportResult,
  type BankStatementPreview, type BankTransaction,
} from '@/types/salesDocs';
import { Button } from '@/components/ui/Button';
import { Badge } from '@/components/ui/Badge';
import { Card, PageHeader } from '@/components/ui/Card';
import { DataTable, Pagination } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { Field, Input, Select, Textarea } from '@/components/ui/form';
import { Modal, PromptDialog } from '@/components/ui/Modal';
import { ContractPicker } from '@/components/shared/pickers';
import { DocBadge } from '@/components/salesDocs/DocBadge';
import { PaymentsNav } from './PaymentsNav';

const BANK_STATUSES = ['UNMATCHED', 'MATCHED', 'RESOLVED', 'IGNORED'];

/** Mapping is usable when the date and an amount (or credit) column are chosen. */
export function mappingValid(m: BankMapping): boolean {
  return m.transactionAt !== undefined && m.transactionAt !== null && ((m.amount ?? null) !== null || (m.credit ?? null) !== null);
}

function ImportDialog({ open, onClose }: { open: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const input = useRef<HTMLInputElement>(null);
  const [file, setFile] = useState<File | null>(null);
  const [preview, setPreview] = useState<BankStatementPreview | null>(null);
  const [mapping, setMapping] = useState<BankMapping>({});
  const [account, setAccount] = useState('');
  const [result, setResult] = useState<BankStatementImportResult | null>(null);
  useEffect(() => { if (open) { setFile(null); setPreview(null); setMapping({}); setAccount(''); setResult(null); } }, [open]);
  const previewM = useApiMutation({
    fn: (f: File) => { const fd = new FormData(); fd.append('file', f); return api.post<BankStatementPreview>('payments/bank-statements/preview', fd); },
    success: false,
    onSuccess: (p) => { setPreview(p); setMapping({ ...p.suggestedMapping, dateFormat: null, currency: 'VND' }); },
  });
  const importM = useApiMutation({
    fn: () => {
      const fd = new FormData();
      fd.append('file', file!);
      fd.append('mapping', JSON.stringify(mapping));
      if (account.trim()) fd.append('accountNumber', account.trim());
      return api.post<BankStatementImportResult>('payments/bank-statements/import', fd);
    },
    invalidate: [['payments/bank-transactions'], ['payments/bank-statements']],
    success: (r) => t('salesDocs.bank.importDone', { imported: r.imported, duplicates: r.duplicates }),
    onSuccess: setResult,
  });
  const setField = (f: BankField, v: string) => setMapping((m) => ({ ...m, [f]: v === '' ? null : Number(v) }));
  return (
    <Modal open={open} onClose={onClose} size="xl" title={t('salesDocs.bank.importTitle')}
      footer={result ? <Button onClick={onClose}>{t('common.close')}</Button> : <>
        <Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button>
        {preview && <Button icon={<Upload className="h-4 w-4" />} loading={importM.isPending} disabled={!mappingValid(mapping)} onClick={() => importM.mutate()}>{t('salesDocs.bank.import')}</Button>}
      </>}>
      {result ? (
        <div className="space-y-2 text-sm" data-testid="import-result">
          <p>{t('salesDocs.bank.resultSummary', { total: result.totalRows, imported: result.imported, duplicates: result.duplicates, debits: result.skippedDebits, errors: result.errors.length })}</p>
          {result.errors.length > 0 && (
            <ul className="max-h-48 overflow-y-auto rounded border border-red-200 bg-red-50 p-2 text-xs text-red-700">
              {result.errors.map((e) => <li key={`${e.row}-${e.message}`}>{t('salesDocs.bank.rowError', { row: e.row })}: {e.message}</li>)}
            </ul>
          )}
          <p className="text-slate-500">{t('salesDocs.bank.afterImportHint')}</p>
        </div>
      ) : (
        <div className="space-y-4">
          <div className="flex flex-wrap items-center gap-2">
            <input ref={input} data-testid="statement-file" type="file" accept=".csv,.xlsx,.txt" className="hidden"
              onChange={(e) => { const f = e.target.files?.[0]; e.target.value = ''; if (f) { setFile(f); setPreview(null); previewM.mutate(f); } }} />
            <Button variant="secondary" icon={<FileSpreadsheet className="h-4 w-4" />} loading={previewM.isPending} onClick={() => input.current?.click()}>{t('salesDocs.bank.chooseFile')}</Button>
            <span className="text-sm text-slate-600">{file?.name ?? t('salesDocs.bank.fileHint')}</span>
          </div>
          {preview && (
            <>
              <p className="text-sm text-slate-600">{t('salesDocs.bank.rowsFound', { count: preview.totalRows })}</p>
              <div className="grid grid-cols-2 gap-3 md:grid-cols-4">
                {BANK_FIELDS.map((f) => (
                  <Field key={f} label={tx(`salesDocs.bank.fields.${f}`)} required={f === 'transactionAt'}>
                    <Select aria-label={tx(`salesDocs.bank.fields.${f}`)} value={mapping[f] ?? ''} onChange={(e) => setField(f, e.target.value)}>
                      <option value="">{t('salesDocs.bank.notMapped')}</option>
                      {preview.headers.map((h, i) => <option key={i} value={i}>{h || `#${i + 1}`}</option>)}
                    </Select>
                  </Field>
                ))}
                <Field label={t('salesDocs.bank.dateFormat')}>
                  <Select value={mapping.dateFormat ?? ''} onChange={(e) => setMapping((m) => ({ ...m, dateFormat: e.target.value || null }))}>
                    <option value="">{t('salesDocs.bank.autoDetect')}</option>
                    {preview.dateFormats.map((d) => <option key={d} value={d}>{d}</option>)}
                  </Select>
                </Field>
                <Field label={t('salesDocs.bank.currency')}><Input value={mapping.currency ?? ''} maxLength={3} onChange={(e) => setMapping((m) => ({ ...m, currency: e.target.value.toUpperCase() || null }))} /></Field>
                <Field label={t('salesDocs.bank.account')}><Input value={account} maxLength={50} onChange={(e) => setAccount(e.target.value)} /></Field>
              </div>
              {!mappingValid(mapping) && <p className="text-xs text-red-600">{t('salesDocs.bank.mappingError')}</p>}
              <div className="max-h-64 overflow-auto rounded border border-slate-200">
                <table className="min-w-full text-xs">
                  <thead className="bg-slate-50"><tr>{preview.headers.map((h, i) => <th key={i} className="px-2 py-1 text-left font-medium">{h}</th>)}</tr></thead>
                  <tbody>{preview.sampleRows.map((r, n) => <tr key={n} className="border-t border-slate-100">{r.map((c, i) => <td key={i} className="whitespace-nowrap px-2 py-1">{c}</td>)}</tr>)}</tbody>
                </table>
              </div>
            </>
          )}
        </div>
      )}
    </Modal>
  );
}

function MatchDialog({ tx: bt, onClose }: { tx: BankTransaction | null; onClose: () => void }) {
  const { t } = useTranslation();
  const suggestions = useApiQuery<BankMatchSuggestion[]>(['bank-suggestions', bt?.id], bt ? `payments/bank-transactions/${bt.id}/suggestions` : null);
  const [contractId, setContractId] = useState<number | null>(null);
  const [scheduleId, setScheduleId] = useState<number | null>(null);
  const [note, setNote] = useState('');
  useEffect(() => { setContractId(null); setScheduleId(null); setNote(''); }, [bt]);
  const contract = useApiQuery<Contract>(['contracts', contractId], contractId ? `contracts/${contractId}` : null);
  const open = (contract.data?.paymentSchedules ?? []).filter((s) => s.status === 'PENDING' || s.status === 'PARTIAL');
  const m = useApiMutation({
    fn: () => api.post(`payments/bank-transactions/${bt!.id}/match`, { contractId, paymentScheduleId: scheduleId, note: note.trim() || null }),
    invalidate: [['payments/bank-transactions'], ['payments'], ['contracts'], ['receivables']], success: t('salesDocs.bank.matched'), onSuccess: onClose,
  });
  const pick = (s: BankMatchSuggestion) => { setContractId(s.contractId); setScheduleId(s.paymentScheduleId); };
  const rows = Array.isArray(suggestions.data) ? suggestions.data : [];
  return (
    <Modal open={!!bt} onClose={onClose} size="lg" title={t('salesDocs.bank.matchTitle')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button icon={<Link2 className="h-4 w-4" />} loading={m.isPending} disabled={!contractId} onClick={() => m.mutate()}>{t('salesDocs.bank.match')}</Button></>}>
      {bt && (
        <div className="space-y-4 text-sm">
          <div className="rounded-md bg-slate-50 p-3">
            <div className="font-semibold">{formatMoney(bt.amount, bt.currency)} · {formatDateTime(bt.transactionAt)}</div>
            <div className="text-slate-600">{bt.description}{bt.referenceNo ? ` · ${bt.referenceNo}` : ''}</div>
          </div>
          <div>
            <div className="mb-1 font-medium text-slate-700">{t('salesDocs.bank.suggestions')}</div>
            {suggestions.isLoading ? <p className="text-slate-500">{t('common.loading')}</p> : rows.length === 0 ? <p className="text-slate-500">{t('salesDocs.bank.noSuggestions')}</p> : (
              <ul className="space-y-1" data-testid="suggestions">
                {rows.map((s) => (
                  <li key={s.paymentScheduleId}>
                    <label className="flex cursor-pointer items-start gap-2 rounded-md border border-slate-200 p-2 hover:bg-slate-50">
                      <input type="radio" name="suggestion" className="mt-1" checked={scheduleId === s.paymentScheduleId} onChange={() => pick(s)} />
                      <span className="flex-1">
                        <span className="font-medium">{s.contractCode}</span> · {s.customerName} · {s.installmentName} · {t('salesDocs.bank.remaining', { amount: formatMoney(s.remaining, bt.currency) })}
                        {s.dueDate && <span className="text-slate-500"> · {formatDate(s.dueDate)}</span>}
                        <span className="mt-1 flex flex-wrap gap-1">{s.reasons.map((r) => <Badge key={r} tone="info">{tx(`salesDocs.bank.reasons.${r}`, { defaultValue: r })}</Badge>)}</span>
                      </span>
                      <Badge tone={s.score >= 70 ? 'success' : s.score >= 40 ? 'warning' : 'neutral'}>{s.score}</Badge>
                    </label>
                  </li>
                ))}
              </ul>
            )}
          </div>
          <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
            <Field label={t('payments.contract')} required><ContractPicker value={contractId} onChange={(id) => { setContractId(id); setScheduleId(null); }} /></Field>
            <Field label={t('salesDocs.proof.installment')}>
              <Select value={scheduleId ?? ''} onChange={(e) => setScheduleId(e.target.value ? Number(e.target.value) : null)} disabled={!contractId}>
                <option value="">{t('salesDocs.bank.autoInstallment')}</option>
                {open.map((s) => <option key={s.id} value={s.id}>{s.name} · {formatMoney(s.amount - (s.paidAmount ?? 0), contract.data?.currency)}</option>)}
              </Select>
            </Field>
          </div>
          <Field label={t('common.note')}><Textarea rows={2} value={note} maxLength={500} onChange={(e) => setNote(e.target.value)} /></Field>
          <p className="text-xs text-slate-500">{t('salesDocs.bank.matchHint')}</p>
        </div>
      )}
    </Modal>
  );
}

function ImportsCard() {
  const { t } = useTranslation();
  const list = usePaged<BankStatementImport>('payments/bank-statements', { pageSize: 10 });
  const rows = list.data?.items ?? [];
  if (!list.isLoading && rows.length === 0) return null;
  return (
    <Card title={t('salesDocs.bank.imports')} bodyClassName="p-0" className="mt-4">
      <DataTable<BankStatementImport> rows={rows} loading={list.isLoading} columns={[
        { key: 'createdAt', header: t('salesDocs.bank.importedAt'), render: (i) => <div>{formatDateTime(i.createdAt)}<div className="text-xs text-slate-500">{i.createdByName}</div></div> },
        { key: 'fileName', header: t('salesDocs.bank.file') },
        { key: 'importedCount', header: t('salesDocs.bank.importedCount'), align: 'right' },
        { key: 'duplicateCount', header: t('salesDocs.bank.duplicateCount'), align: 'right' },
        { key: 'skippedCount', header: t('salesDocs.bank.debitCount'), align: 'right' },
        { key: 'errorCount', header: t('salesDocs.bank.errorCount'), align: 'right' },
      ]} />
    </Card>
  );
}

/** Bank transactions (webhook + imported statements): review, match to installments (pending payment), ignore. */
export default function BankTransactionsPage() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const [status, setStatus] = useState('UNMATCHED');
  const [source, setSource] = useState('');
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(20);
  const [importing, setImporting] = useState(false);
  const [matching, setMatching] = useState<BankTransaction | null>(null);
  const [ignoring, setIgnoring] = useState<BankTransaction | null>(null);
  const list = usePaged<BankTransaction>('payments/bank-transactions', { status: status || undefined, source: source || undefined, page, pageSize });
  const ignore = useApiMutation({
    fn: (reason: string) => api.post(`payments/bank-transactions/${ignoring!.id}/ignore`, { reason }),
    invalidate: [['payments/bank-transactions']], success: t('salesDocs.bank.ignored'), onSuccess: () => setIgnoring(null),
  });
  const canRecord = can(P.PaymentsRecord);
  return (
    <div>
      <PageHeader title={t('salesDocs.bank.title')} subtitle={t('salesDocs.bank.subtitle')}
        actions={canRecord && <Button icon={<Upload className="h-4 w-4" />} onClick={() => setImporting(true)}>{t('salesDocs.bank.importTitle')}</Button>} />
      <PaymentsNav />
      <Card bodyClassName="p-0">
        <FilterBar onReset={() => { setStatus('UNMATCHED'); setSource(''); setPage(1); }}>
          <FilterItem label={t('common.status')} className="w-48">
            <Select aria-label={t('common.status')} value={status} onChange={(e) => { setStatus(e.target.value); setPage(1); }}>
              <option value="">{t('common.all')}</option>
              {BANK_STATUSES.map((s) => <option key={s} value={s}>{tx(`salesDocs.status.bank.${s}`)}</option>)}
            </Select>
          </FilterItem>
          <FilterItem label={t('salesDocs.bank.source')} className="w-48">
            <Select aria-label={t('salesDocs.bank.source')} value={source} onChange={(e) => { setSource(e.target.value); setPage(1); }}>
              <option value="">{t('common.all')}</option>
              <option value="IMPORT">{t('salesDocs.bank.sourceImport')}</option>
              <option value="WEBHOOK">{t('salesDocs.bank.sourceWebhook')}</option>
            </Select>
          </FilterItem>
        </FilterBar>
        <DataTable<BankTransaction> rows={list.data?.items} loading={list.isLoading} error={list.error} onRetry={() => void list.refetch()}
          empty={<div className="flex flex-col items-center gap-2 py-6 text-sm text-slate-500"><Landmark className="h-6 w-6" />{t('salesDocs.bank.empty')}</div>}
          columns={[
            { key: 'transactionAt', header: t('salesDocs.bank.fields.transactionAt'), render: (b) => formatDateTime(b.transactionAt) },
            { key: 'amount', header: t('payments.amount'), align: 'right', render: (b) => <span className="font-medium">{formatMoney(b.amount, b.currency)}</span> },
            { key: 'description', header: t('salesDocs.bank.fields.description'), render: (b) => <div className="max-w-md"><div className="truncate" title={b.description ?? ''}>{b.description}</div><div className="text-xs text-slate-500">{b.referenceNo}{b.accountNumber ? ` · ${b.accountNumber}` : ''}</div></div> },
            { key: 'source', header: t('salesDocs.bank.source'), render: (b) => <Badge tone={b.source === 'IMPORT' ? 'info' : 'brand'}>{b.source === 'IMPORT' ? t('salesDocs.bank.sourceImport') : t('salesDocs.bank.sourceWebhook')}</Badge> },
            { key: 'status', header: t('common.status'), render: (b) => (
              <div><DocBadge kind="bank" code={b.status} />
                {b.contractId && <div className="text-xs"><Link className="text-brand-700 hover:underline" to={`/contracts/${b.contractId}`}>{b.contractCode}</Link>{b.paymentId && <> · <Link className="text-brand-700 hover:underline" to={`/payments/${b.paymentId}`}>#{b.paymentId}</Link></>}</div>}
              </div>
            ) },
            { key: 'actions', header: '', render: (b) => b.status === 'UNMATCHED' && (
              <span className="flex justify-end gap-1">
                {canRecord && <Button size="sm" variant="ghost" icon={<Link2 className="h-4 w-4" />} onClick={() => setMatching(b)}>{t('salesDocs.bank.match')}</Button>}
                {can(P.PaymentsConfirm) && <Button size="sm" variant="ghost" icon={<Ban className="h-4 w-4" />} onClick={() => setIgnoring(b)}>{t('salesDocs.bank.ignore')}</Button>}
              </span>
            ) },
          ]} />
        {list.data && <Pagination page={page} pageSize={pageSize} total={list.data.total} onPage={setPage} onPageSize={(s) => { setPageSize(s); setPage(1); }} />}
      </Card>
      {canRecord && <ImportsCard />}
      <ImportDialog open={importing} onClose={() => setImporting(false)} />
      <MatchDialog tx={matching} onClose={() => setMatching(null)} />
      <PromptDialog open={!!ignoring} onClose={() => setIgnoring(null)} loading={ignore.isPending} danger required title={t('salesDocs.bank.ignore')} label={t('common.reason')}
        onSubmit={(reason) => ignore.mutate(reason)} />
    </div>
  );
}
