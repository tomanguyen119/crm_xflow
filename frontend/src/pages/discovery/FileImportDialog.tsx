import { useRef, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { FileUp } from 'lucide-react';
import { api } from '@/lib/api';
import { formatDateTime, formatNumber } from '@/lib/format';
import { useApiMutation, usePaged } from '@/lib/hooks';
import { tx } from '@/lib/i18n-helpers';
import { Button } from '@/components/ui/Button';
import { Badge } from '@/components/ui/Badge';
import { DataTable } from '@/components/ui/DataTable';
import { Checkbox, Field, Select } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';

/** POST discovery/imports/preview response (backend ImportPreviewDto). */
export interface ImportPreview {
  fileName: string; headers: string[]; fields: string[]; mapping: Record<string, number>; suggestedMapping: Record<string, number>; mappingErrors: string[];
  totalRows: number; validRows: number; invalidRows: number; duplicatesInFile: number; maxRows: number;
  rows: { row: number; values: Record<string, string | null>; errors: { field: string; code: string }[]; valid: boolean; duplicateInFile: boolean; duplicate: { entityType: string; entityId: number; reason: string } | null }[];
}

/** discovery/imports item (backend ImportBatchDto). */
export interface ImportBatch {
  id: number; campaignId: number; campaignCode: string; runId: number | null; fileName: string; totalRows: number; validRows: number; invalidRows: number;
  newCount: number; duplicateCount: number; skippedCount: number; importedCount: number; enrichWebsite: boolean; runStatus: string | null; runMessage: string | null;
  createdAt: string; createdByName: string | null; errors: { row: number; field: string; code: string }[];
}

interface SourceConfig { code: string; config?: Record<string, string | null> }

const fieldLabel = (f: string) => tx(`discoveryX.import.field.${f}`, { defaultValue: f });
const rowError = (e: { field: string; code: string }) => `${fieldLabel(e.field)}: ${tx(`discoveryX.rowError.${e.code}`, { defaultValue: e.code })}`;

export function FileImportButton({ campaign }: { campaign: { id: number; name: string } }) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  return (
    <>
      <Button variant="secondary" icon={<FileUp className="h-4 w-4" />} onClick={() => setOpen(true)}>{t('discoveryX.import.button')}</Button>
      {open && <FileImportDialog campaign={campaign} onClose={() => setOpen(false)} />}
    </>
  );
}

/**
 * FILE_IMPORT source: upload a CSV / XLSX company list, map its columns, preview validation and duplicates, then import the valid
 * rows into the campaign (results are reviewed like any other discovery result).
 */
export function FileImportDialog({ campaign, onClose }: { campaign: { id: number; name: string }; onClose: () => void }) {
  const { t } = useTranslation();
  const input = useRef<HTMLInputElement>(null);
  const [file, setFile] = useState<File | null>(null);
  const [mapping, setMapping] = useState<Record<string, number> | null>(null);
  const [preview, setPreview] = useState<ImportPreview | null>(null);
  const [enrich, setEnrich] = useState(false);
  const [result, setResult] = useState<ImportBatch | null>(null);
  const sources = useQuery({ queryKey: ['discovery/sources'], queryFn: () => api.get<SourceConfig[]>('discovery/sources') });
  const fileSource = (sources.data ?? []).find((s) => s.code === 'FILE_IMPORT');
  const enrichMax = Number(fileSource?.config?.maxRowsWithWebsiteCheck ?? '') || 200;
  const history = usePaged<ImportBatch>('discovery/imports', { campaignId: campaign.id, pageSize: 10 });

  const form = (f: File, m: Record<string, number> | null) => {
    const fd = new FormData();
    fd.append('file', f);
    if (m) fd.append('mapping', JSON.stringify(m));
    return fd;
  };
  const doPreview = useApiMutation({
    fn: ({ f, m }: { f: File; m: Record<string, number> | null }) => api.post<ImportPreview>('discovery/imports/preview', form(f, m)),
    success: false,
    onSuccess: (p) => { setPreview(p); setMapping(p.mapping); setResult(null); },
  });
  const doImport = useApiMutation({
    fn: () => {
      const fd = form(file!, mapping);
      fd.append('campaignId', String(campaign.id));
      fd.append('enrichWebsite', String(enrich));
      return api.post<ImportBatch>('discovery/imports', fd);
    },
    success: t('discoveryX.import.done'),
    invalidate: [['discovery/campaigns'], ['discovery/results'], ['discovery/imports'], ['discovery/sources']],
    onSuccess: (b) => setResult(b),
  });

  const pick = (f: File) => { setFile(f); setPreview(null); setMapping(null); doPreview.mutate({ f, m: null }); };
  const remap = (field: string, col: string) => {
    if (!file) return;
    const next = { ...(mapping ?? {}) };
    if (col === '') delete next[field]; else next[field] = Number(col);
    setMapping(next);
    doPreview.mutate({ f: file, m: next });
  };
  const tooMany = !!preview && preview.totalRows > preview.maxRows;
  const enrichTooMany = enrich && !!preview && preview.validRows > enrichMax;
  const canImport = !!preview && preview.mappingErrors.length === 0 && preview.validRows > 0 && !tooMany && !enrichTooMany;

  return (
    <Modal open onClose={onClose} size="xl" title={t('discoveryX.import.title', { campaign: campaign.name })}
      footer={<>
        <Button variant="secondary" onClick={onClose}>{t('common.close')}</Button>
        <Button disabled={!canImport} loading={doImport.isPending} onClick={() => doImport.mutate()}>{t('discoveryX.import.submit', { n: formatNumber(preview?.validRows ?? 0) })}</Button>
      </>}>
      <div className="space-y-4" data-testid="discovery-file-import">
        <Field label={t('discoveryX.import.file')} hint={t('discoveryX.import.fileHint')}>
          <div className="flex items-center gap-2">
            <Button variant="secondary" icon={<FileUp className="h-4 w-4" />} loading={doPreview.isPending} onClick={() => input.current?.click()}>{t('discoveryX.import.preview')}</Button>
            <span className="text-sm text-slate-600">{file?.name}</span>
          </div>
          <input ref={input} type="file" accept=".csv,.xlsx,.txt" className="hidden" data-testid="import-file"
            onChange={(e) => { const f = e.target.files?.[0]; if (f) pick(f); e.target.value = ''; }} />
        </Field>

        {preview && (
          <>
            <section>
              <h4 className="mb-1 text-xs font-semibold uppercase tracking-wide text-slate-500">{t('discoveryX.import.mapping')}</h4>
              <div className="grid grid-cols-2 gap-2 md:grid-cols-5">
                {preview.fields.map((f) => (
                  <Field key={f} label={fieldLabel(f)} required={f === 'companyName'}>
                    <Select value={mapping?.[f] ?? ''} onChange={(e) => remap(f, e.target.value)} data-testid={`map-${f}`}>
                      <option value="">{t('discoveryX.import.notMapped')}</option>
                      {preview.headers.map((h, i) => <option key={i} value={i}>{h || `#${i + 1}`}</option>)}
                    </Select>
                  </Field>
                ))}
              </div>
              {preview.mappingErrors.length > 0 && (
                <div className="mt-2 rounded-md bg-red-50 px-2 py-1.5 text-xs text-red-800" data-testid="mapping-errors">
                  <div className="font-medium">{t('discoveryX.import.mappingErrors')}</div>
                  <ul className="list-disc pl-4">{preview.mappingErrors.map((m) => <li key={m}>{m}</li>)}</ul>
                </div>
              )}
            </section>

            <p className="text-sm text-slate-700" data-testid="import-totals">
              {t('discoveryX.import.totals', { total: formatNumber(preview.totalRows), valid: formatNumber(preview.validRows), invalid: formatNumber(preview.invalidRows), dup: formatNumber(preview.duplicatesInFile) })}
            </p>
            {tooMany && <p className="rounded-md bg-amber-50 px-2 py-1.5 text-xs text-amber-800">{t('discoveryX.import.tooMany', { total: formatNumber(preview.totalRows), max: formatNumber(preview.maxRows) })}</p>}

            {preview.mappingErrors.length === 0 && (
              <section>
                <h4 className="mb-1 text-xs font-semibold uppercase tracking-wide text-slate-500">{t('discoveryX.import.previewRows', { n: preview.rows.length })}</h4>
                <DataTable rows={preview.rows} rowKey={(r) => r.row} columns={[
                  { key: 'row', header: t('discoveryX.import.row'), align: 'right' },
                  { key: 'companyName', header: fieldLabel('companyName'), render: (r) => <div><div className="font-medium">{r.values.companyName ?? '—'}</div><div className="text-xs text-slate-500">{[r.values.taxCode, r.values.province].filter(Boolean).join(' · ')}</div></div> },
                  { key: 'contact', header: fieldLabel('phone'), render: (r) => <div className="text-xs"><div>{r.values.phone}</div><div className="text-slate-500">{r.values.email ?? r.values.website}</div></div> },
                  { key: 'check', header: t('discoveryX.import.check'), render: (r) => (
                    <div className="space-y-0.5 text-xs">
                      {r.valid && !r.duplicateInFile && !r.duplicate && <Badge tone="success">{t('discoveryX.import.valid')}</Badge>}
                      {r.errors.map((e, i) => <div key={i} className="text-red-700">{rowError(e)}</div>)}
                      {r.duplicateInFile && <div className="text-amber-700">{t('discoveryX.import.duplicateInFile')}</div>}
                      {r.duplicate && <div className="text-amber-700">{t('discoveryX.import.duplicateOf', { reason: r.duplicate.reason })}</div>}
                    </div>
                  ) },
                ]} />
              </section>
            )}

            <Checkbox label={t('discoveryX.import.enrichWebsite', { max: formatNumber(enrichMax) })} checked={enrich} onChange={(e) => setEnrich(e.target.checked)} />
          </>
        )}

        {result && (
          <section className="rounded-md bg-accent-50 px-3 py-2 text-sm text-accent-800" data-testid="import-result">
            <div className="font-medium">{t('discoveryX.import.done')}: {result.fileName}</div>
            <div>{t('discoveryX.import.summary', { new: formatNumber(result.newCount), dup: formatNumber(result.duplicateCount), skipped: formatNumber(result.skippedCount), invalid: formatNumber(result.invalidRows) })}</div>
            {result.errors.length > 0 && (
              <details className="mt-1 text-xs text-slate-700">
                <summary>{t('discoveryX.import.rowErrors')} ({formatNumber(result.errors.length)})</summary>
                <ul className="mt-1 max-h-40 list-disc overflow-y-auto pl-4">{result.errors.map((e, i) => <li key={i}>{t('discoveryX.import.row')} {e.row}: {rowError(e)}</li>)}</ul>
              </details>
            )}
          </section>
        )}

        <section>
          <h4 className="mb-1 text-xs font-semibold uppercase tracking-wide text-slate-500">{t('discoveryX.import.history')}</h4>
          <DataTable<ImportBatch> rows={history.data?.items} loading={history.isLoading} error={history.error} onRetry={() => void history.refetch()}
            empty={<div className="py-4 text-center text-sm text-slate-500">{t('discoveryX.import.noHistory')}</div>} columns={[
            { key: 'createdAt', header: t('discoveryX.import.at'), render: (b) => <div className="text-xs"><div>{formatDateTime(b.createdAt)}</div><div className="text-slate-500">{b.createdByName}</div></div> },
            { key: 'fileName', header: t('discoveryX.import.fileName') },
            { key: 'totals', header: t('discoveryX.results'), render: (b) => <span className="text-xs">{t('discoveryX.import.summary', { new: formatNumber(b.newCount), dup: formatNumber(b.duplicateCount), skipped: formatNumber(b.skippedCount), invalid: formatNumber(b.invalidRows) })}</span> },
          ]} />
        </section>
      </div>
    </Modal>
  );
}
