import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Activity, PlugZap } from 'lucide-react';
import { api } from '@/lib/api';
import { formatDate, formatDateTime, formatNumber } from '@/lib/format';
import { useApiMutation, useApiQuery, usePaged } from '@/lib/hooks';
import { tx } from '@/lib/i18n-helpers';
import { Button } from '@/components/ui/Button';
import { Badge } from '@/components/ui/Badge';
import { DataTable, Pagination } from '@/components/ui/DataTable';
import { Checkbox, Field, Input, Select } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { ErrorState, LoadingState } from '@/components/ui/states';

/** Connector fields of GET discovery/sources items added by the connectors package (migration 1010). */
export interface SourceOps {
  code: string; name?: string; role?: string; rateLimitPerMinute?: number | null; dailyQuota?: number | null; usedToday?: number;
  canTest?: boolean; searchIssue?: string | null; capabilities?: string[];
}

/** POST discovery/sources/{code}/test response. */
export interface SourceTestResponse {
  sourceCode: string; success: boolean; message: string; httpStatus: number | null; durationMs: number; billableRequests: number;
  sample: { name: string; taxCode?: string | null; address?: string | null; province?: string | null; phone?: string | null; email?: string | null; website?: string | null; industry?: string | null; sourceUrl?: string | null }[];
}

interface UsageStats {
  sourceCode: string; dailyQuota: number | null; rateLimitPerMinute: number | null; usedToday: number; remainingToday: number | null; days: number;
  calls: number; requests: number; results: number; errors: number; lastSuccessAt: string | null; lastErrorAt: string | null; lastError: string | null;
  byDay: { date: string; calls: number; requests: number; results: number; errors: number }[];
}

interface RequestLog {
  id: number; sourceCode: string; operation: string; campaignId: number | null; campaignCode: string | null; runId: number | null; requestText: string | null;
  success: boolean; httpStatus: number | null; requestCount: number; resultCount: number; durationMs: number; errorMessage: string | null; createdAt: string; createdByName: string | null;
}

/** Source display name: connectors-package names first, then the original discovery names, then the server name. */
export const discoverySourceName = (code: string | null | undefined, fallback?: string) =>
  code ? tx(`discoveryX.sourceName.${code}`, { defaultValue: tx(`discovery.sourceName.${code}`, { defaultValue: tx(`leadEngineX.sourceName.${code}`, { defaultValue: fallback ?? code }) }) }) : '—';

export const discoveryConfigLabel = (k: string) =>
  tx(`discoveryX.configKey.${k}`, { defaultValue: tx(`discovery.configKey.${k}`, { defaultValue: tx(`leadEngineX.configKey.${k}`, { defaultValue: k }) }) });

/** "" / 0 → 0 (no limit) for the PUT body; otherwise the positive integer. */
export const limitValue = (v: string) => (v.trim() === '' ? 0 : Math.max(0, Math.floor(Number(v)) || 0));

export function SourceLimitsFields({ rate, quota, onRate, onQuota }: { rate: string; quota: string; onRate: (v: string) => void; onQuota: (v: string) => void }) {
  const { t } = useTranslation();
  return (
    <div className="grid grid-cols-2 gap-2">
      <Field label={t('discoveryX.rateLimit')} hint={t('discoveryX.limitHint')}>
        <Input type="number" min={0} value={rate} onChange={(e) => onRate(e.target.value)} data-testid="source-rate-limit" />
      </Field>
      <Field label={t('discoveryX.dailyQuota')} hint={t('discoveryX.quotaHint')}>
        <Input type="number" min={0} value={quota} onChange={(e) => onQuota(e.target.value)} data-testid="source-daily-quota" />
      </Field>
    </div>
  );
}

export function SourceUsageLine({ src }: { src: SourceOps }) {
  const { t } = useTranslation();
  const used = src.usedToday ?? 0;
  const over = src.dailyQuota != null && used >= src.dailyQuota;
  return (
    <p className={`text-xs ${over ? 'font-medium text-red-700' : 'text-slate-500'}`} data-testid="source-used-today">
      {src.dailyQuota != null ? t('discoveryX.usedToday', { used: formatNumber(used), quota: formatNumber(src.dailyQuota) }) : t('discoveryX.usedTodayNoQuota', { used: formatNumber(used) })}
    </p>
  );
}

/** Test connection with the settings being edited; shows the provider's answer (or its error) inline. */
export function SourceTestPanel({ src, config, secrets }: { src: SourceOps; config: Record<string, string>; secrets: Record<string, string> }) {
  const { t } = useTranslation();
  const [input, setInput] = useState('');
  const [result, setResult] = useState<SourceTestResponse | null>(null);
  const test = useApiMutation({
    fn: () => {
      const changedSecrets = Object.fromEntries(Object.entries(secrets).filter(([, v]) => v.trim()));
      return api.post<SourceTestResponse>(`discovery/sources/${src.code}/test`, {
        input: input.trim() || null, config, secrets: Object.keys(changedSecrets).length ? changedSecrets : null,
      });
    },
    success: false,
    // not ['discovery/sources']: refetching the list remounts the cards and would drop the unsaved edits being tested
    invalidate: [['discovery/source-usage', src.code], [`discovery/sources/${src.code}/logs`]],
    onSuccess: (r) => setResult(r),
  });
  if (!src.canTest) return null;
  return (
    <div className="space-y-2 rounded-md border border-slate-200 p-2" data-testid={`source-test-${src.code}`}>
      <Field label={t('discoveryX.testInput')} hint={tx(`discoveryX.testInputHint.${src.code}`, { defaultValue: t('discoveryX.testDraftHint') })}>
        <div className="flex gap-2">
          <Input value={input} onChange={(e) => setInput(e.target.value)} />
          <Button size="sm" variant="secondary" icon={<PlugZap className="h-4 w-4" />} loading={test.isPending} onClick={() => test.mutate()}>{t('discoveryX.test')}</Button>
        </div>
      </Field>
      <p className="text-[11px] text-slate-500">{t('discoveryX.testDraftHint')}</p>
      {result && (
        <div className={`rounded-md px-2 py-1.5 text-xs ${result.success ? 'bg-accent-50 text-accent-800' : 'bg-red-50 text-red-800'}`} data-testid="source-test-result">
          <div className="font-medium">
            {result.success ? t('discoveryX.testOk') : t('discoveryX.testFailed')}
            {result.httpStatus != null && <span className="ml-2 font-normal">{t('discoveryX.httpStatus', { status: result.httpStatus })}</span>}
            <span className="ml-2 font-normal">{t('discoveryX.durationMs', { ms: formatNumber(result.durationMs) })}</span>
          </div>
          <div className="mt-0.5 break-words">{result.message}</div>
          {result.sample.length > 0 && (
            <ul className="mt-1 list-disc space-y-0.5 pl-4 text-slate-700">
              {result.sample.map((c, i) => (
                <li key={i}>{[c.name, c.taxCode, c.address, c.phone, c.email, c.website].filter(Boolean).join(' · ')}</li>
              ))}
            </ul>
          )}
        </div>
      )}
    </div>
  );
}

export function SourceUsageButton({ src }: { src: SourceOps }) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  return (
    <>
      <Button size="sm" variant="ghost" icon={<Activity className="h-4 w-4" />} onClick={() => setOpen(true)}>{t('discoveryX.usage')}</Button>
      {open && <SourceUsageDialog src={src} onClose={() => setOpen(false)} />}
    </>
  );
}

/** Per-source statistics (requests, results, errors, quota used) by day and the request log. */
export function SourceUsageDialog({ src, onClose }: { src: SourceOps; onClose: () => void }) {
  const { t } = useTranslation();
  const [days, setDays] = useState(30);
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(20);
  const [errorsOnly, setErrorsOnly] = useState(false);
  const stats = useApiQuery<UsageStats>(['discovery/source-usage', src.code, days], `discovery/sources/${src.code}/stats`, { days });
  const logs = usePaged<RequestLog>(`discovery/sources/${src.code}/logs`, { page, pageSize, errorsOnly });
  const s = stats.data;
  const tile = (label: string, value: string, tone?: string) => (
    <div className="rounded-md border border-slate-200 px-3 py-2"><div className="text-xs text-slate-500">{label}</div><div className={`text-lg font-semibold ${tone ?? ''}`}>{value}</div></div>
  );
  return (
    <Modal open onClose={onClose} size="xl" title={t('discoveryX.usageTitle', { name: discoverySourceName(src.code, src.name) })}
      footer={<Button variant="secondary" onClick={onClose}>{t('common.close')}</Button>}>
      <div className="space-y-4" data-testid="source-usage-dialog">
        <div className="flex items-end gap-3">
          <Field label={t('discoveryX.days')} className="w-40">
            <Select value={days} onChange={(e) => setDays(Number(e.target.value))}>
              {[7, 30, 90].map((n) => <option key={n} value={n}>{t('discoveryX.daysOption', { n })}</option>)}
            </Select>
          </Field>
          {s && <SourceUsageLine src={{ code: src.code, usedToday: s.usedToday, dailyQuota: s.dailyQuota }} />}
        </div>
        {stats.isLoading ? <LoadingState /> : stats.error ? <ErrorState error={stats.error} onRetry={() => void stats.refetch()} /> : s && (
          <>
            <div className="grid grid-cols-2 gap-2 md:grid-cols-4">
              {tile(t('discoveryX.calls'), formatNumber(s.calls))}
              {tile(t('discoveryX.requests'), formatNumber(s.requests))}
              {tile(t('discoveryX.results'), formatNumber(s.results))}
              {tile(t('discoveryX.errors'), formatNumber(s.errors), s.errors > 0 ? 'text-red-700' : undefined)}
            </div>
            <div className="grid grid-cols-1 gap-1 text-xs text-slate-600 md:grid-cols-2">
              <div>{t('discoveryX.lastSuccess')}: {formatDateTime(s.lastSuccessAt)}</div>
              <div>{t('discoveryX.lastError')}: {formatDateTime(s.lastErrorAt)}{s.lastError && <span className="block break-words text-red-700">{s.lastError}</span>}</div>
            </div>
            <div>
              <div className="mb-1 text-xs font-semibold uppercase tracking-wide text-slate-500">{t('discoveryX.byDay')}</div>
              <DataTable rows={s.byDay} rowKey={(d) => d.date} empty={<div className="py-4 text-center text-sm text-slate-500">{t('discoveryX.noLog')}</div>} columns={[
                { key: 'date', header: t('discoveryX.date'), render: (d) => formatDate(d.date) },
                { key: 'calls', header: t('discoveryX.calls'), align: 'right', render: (d) => formatNumber(d.calls) },
                { key: 'requests', header: t('discoveryX.requests'), align: 'right', render: (d) => formatNumber(d.requests) },
                { key: 'results', header: t('discoveryX.results'), align: 'right', render: (d) => formatNumber(d.results) },
                { key: 'errors', header: t('discoveryX.errors'), align: 'right', render: (d) => formatNumber(d.errors) },
              ]} />
            </div>
          </>
        )}
        <div>
          <div className="mb-1 flex items-center justify-between">
            <span className="text-xs font-semibold uppercase tracking-wide text-slate-500">{t('discoveryX.log')}</span>
            <Checkbox label={t('discoveryX.errorsOnly')} checked={errorsOnly} onChange={(e) => { setErrorsOnly(e.target.checked); setPage(1); }} />
          </div>
          <DataTable<RequestLog> rows={logs.data?.items} loading={logs.isLoading} error={logs.error} onRetry={() => void logs.refetch()} rowKey={(l) => l.id}
            empty={<div className="py-4 text-center text-sm text-slate-500">{t('discoveryX.noLog')}</div>} columns={[
            { key: 'createdAt', header: t('discoveryX.time'), render: (l) => <div className="text-xs"><div>{formatDateTime(l.createdAt)}</div><div className="text-slate-500">{l.createdByName ?? ''}</div></div> },
            { key: 'operation', header: t('discoveryX.request'), render: (l) => <div className="text-xs"><div className="font-medium">{tx(`discoveryX.operation.${l.operation}`, { defaultValue: l.operation })}</div><div className="break-all text-slate-500">{l.requestText}</div>{l.campaignCode && <div className="text-slate-500">{l.campaignCode}</div>}</div> },
            { key: 'success', header: t('discoveryX.result'), render: (l) => (
              <div className="text-xs">
                <Badge tone={l.success ? 'success' : 'danger'}>{l.success ? t('discoveryX.ok') : t('discoveryX.failed')}{l.httpStatus != null ? ` · ${l.httpStatus}` : ''}</Badge>
                {l.errorMessage && <div className="mt-0.5 break-words text-red-700">{l.errorMessage}</div>}
              </div>
            ) },
            { key: 'resultCount', header: t('discoveryX.results'), align: 'right', render: (l) => `${formatNumber(l.resultCount)} / ${formatNumber(l.requestCount)}` },
            { key: 'durationMs', header: 'ms', align: 'right', render: (l) => formatNumber(l.durationMs) },
          ]} />
          {logs.data && <Pagination page={page} pageSize={pageSize} total={logs.data.total} onPage={setPage} onPageSize={(n) => { setPageSize(n); setPage(1); }} />}
        </div>
      </div>
    </Modal>
  );
}
