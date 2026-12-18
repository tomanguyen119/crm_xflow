import { useEffect, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link } from 'react-router-dom';
import { Check, Pause, Pencil, Play, Plus, X } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { DISCOVERY_MANAGE } from '@/app/menu';
import { useAuth } from '@/lib/auth';
import { CompanySizes, ProductLines } from '@/lib/codes';
import { formatDateTime, formatMoney } from '@/lib/format';
import { normalizePaged, useApiMutation, useListParams, usePaged } from '@/lib/hooks';
import { useEnumLabel } from '@/lib/i18n-helpers';
import { Button } from '@/components/ui/Button';
import { Card, InfoGrid, PageHeader } from '@/components/ui/Card';
import { DataTable, Pagination } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { Checkbox, EnumSelect, Field, Input, Select } from '@/components/ui/form';
import { Modal, PromptDialog } from '@/components/ui/Modal';
import { BoolBadge, StatusBadge } from '@/components/ui/Badge';
import { EmptyState, ErrorState, LoadingState } from '@/components/ui/states';
import { UserSelect } from '@/components/shared/pickers';
import { JsonView } from '@/components/shared/JsonView';

const list = (v: unknown): string[] => (Array.isArray(v) ? v.map(String) : typeof v === 'string' && v ? v.split(',').map((s) => s.trim()).filter(Boolean) : []);
const csv = (s: string) => s.split(',').map((x) => x.trim()).filter(Boolean);
const isSecret = (k: string) => /secret|password|token|apikey|api_key|key$/i.test(k);

interface Source { code: string; name?: string; isEnabled?: boolean; enabled?: boolean; isConfigured?: boolean; config?: Record<string, unknown>; description?: string }

function SourceCard({ src }: { src: Source }) {
  const { t } = useTranslation();
  const [enabled, setEnabled] = useState(src.isEnabled ?? src.enabled ?? false);
  const [vals, setVals] = useState<Record<string, string>>(() => Object.fromEntries(Object.entries(src.config ?? {}).map(([k, v]) => [k, isSecret(k) ? '' : typeof v === 'object' ? JSON.stringify(v) : String(v ?? '')])));
  const [newKey, setNewKey] = useState('');
  const save = useApiMutation({
    fn: () => {
      const config: Record<string, unknown> = {};
      for (const [k, v] of Object.entries(vals)) if (!(isSecret(k) && !v)) config[k] = v;
      return api.put(`discovery/sources/${src.code}`, { isEnabled: enabled, config });
    },
    invalidate: [['discovery/sources']],
  });
  return (
    <Card title={<span className="flex items-center gap-2">{src.name ?? src.code}<BoolBadge value={src.isConfigured ?? enabled} yes={t('common.configured')} no={t('common.notConfigured')} /></span>}
      actions={<Button size="sm" loading={save.isPending} onClick={() => save.mutate()}>{t('common.save')}</Button>}>
      {src.description && <p className="mb-2 text-xs text-slate-500">{src.description}</p>}
      <Checkbox label={t('common.enabled')} checked={enabled} onChange={(e) => setEnabled(e.target.checked)} />
      <div className="mt-3 space-y-2">
        {Object.keys(vals).map((k) => (
          <Field key={k} label={k} hint={isSecret(k) ? `${src.config?.[k] ? String(src.config[k]) + ' · ' : ''}${t('common.keepSecret')}` : undefined}>
            <Input type={isSecret(k) ? 'password' : 'text'} autoComplete="new-password" value={vals[k]} onChange={(e) => setVals({ ...vals, [k]: e.target.value })} />
          </Field>
        ))}
        <div className="flex gap-2">
          <Input placeholder={t('automation.configField')} value={newKey} onChange={(e) => setNewKey(e.target.value)} />
          <Button size="sm" variant="secondary" disabled={!newKey.trim() || newKey in vals} onClick={() => { setVals({ ...vals, [newKey.trim()]: '' }); setNewKey(''); }}>{t('automation.addField')}</Button>
        </div>
      </div>
    </Card>
  );
}

export function SourcesPage() {
  const { t } = useTranslation();
  const q = useQuery({ queryKey: ['discovery/sources'], queryFn: () => api.get<Source[] | { items: Source[] }>('discovery/sources').then((d) => (Array.isArray(d) ? d : d.items ?? [])) });
  return (
    <div>
      <PageHeader title={t('discovery.sources')} />
      {q.isLoading ? <LoadingState /> : q.error ? <ErrorState error={q.error} onRetry={() => void q.refetch()} /> : (q.data ?? []).length === 0 ? <EmptyState /> : (
        <div className="grid grid-cols-1 gap-4 lg:grid-cols-2 xl:grid-cols-3">{q.data!.map((s) => <SourceCard key={`${s.code}-${q.dataUpdatedAt}`} src={s} />)}</div>
      )}
    </div>
  );
}

interface Campaign {
  id: number; name: string; status: string; industries?: string[] | string; provinces?: string[] | string; keywords?: string[] | string; companySize?: string | null;
  productLine?: string | null; maxResults?: number | null; dailyLimit?: number | null; budget?: number | null; sources?: string[] | string; lastRunAt?: string | null;
  resultCount?: number; createdAt?: string; rowVersion?: string;
}

function CampaignDialog({ open, onClose, c }: { open: boolean; onClose: () => void; c: Campaign | null }) {
  const { t } = useTranslation();
  const blank = { name: '', industries: '', provinces: '', keywords: '', companySize: '', productLine: '', maxResults: '100', dailyLimit: '50', budget: '', sources: '' };
  const [v, setV] = useState(blank);
  const [touched, setTouched] = useState(false);
  useEffect(() => {
    if (open) {
      setTouched(false);
      setV(c ? { name: c.name, industries: list(c.industries).join(', '), provinces: list(c.provinces).join(', '), keywords: list(c.keywords).join(', '), companySize: c.companySize ?? '', productLine: c.productLine ?? '', maxResults: String(c.maxResults ?? ''), dailyLimit: String(c.dailyLimit ?? ''), budget: c.budget ? String(c.budget) : '', sources: list(c.sources).join(', ') } : blank);
    }
  }, [open, c]); // eslint-disable-line react-hooks/exhaustive-deps
  const save = useApiMutation({
    fn: () => {
      const body = {
        name: v.name.trim(), industries: csv(v.industries), provinces: csv(v.provinces), keywords: csv(v.keywords), companySize: v.companySize || null, productLine: v.productLine || null,
        maxResults: v.maxResults ? Number(v.maxResults) : null, dailyLimit: v.dailyLimit ? Number(v.dailyLimit) : null, budget: v.budget ? Number(v.budget) : null, sources: csv(v.sources), rowVersion: c?.rowVersion,
      };
      return c ? api.put(`discovery/campaigns/${c.id}`, body) : api.post('discovery/campaigns', body);
    },
    invalidate: [['discovery/campaigns']],
    onSuccess: onClose,
  });
  const invalid = !v.name.trim() || (!csv(v.keywords).length && !csv(v.industries).length);
  return (
    <Modal open={open} onClose={onClose} size="lg" title={c ? t('discovery.edit') : t('discovery.create')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={save.isPending} onClick={() => { setTouched(true); if (!invalid) save.mutate(); }}>{t('common.save')}</Button></>}>
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <Field label={t('common.name')} required className="sm:col-span-2" error={touched && !v.name.trim() ? t('validation.required') : undefined}><Input value={v.name} onChange={(e) => setV({ ...v, name: e.target.value })} /></Field>
        <Field label={t('discovery.industry')} className="sm:col-span-2" error={touched && invalid && v.name.trim() ? t('validation.required') : undefined}><Input value={v.industries} onChange={(e) => setV({ ...v, industries: e.target.value })} /></Field>
        <Field label={t('discovery.keywords')} className="sm:col-span-2"><Input value={v.keywords} onChange={(e) => setV({ ...v, keywords: e.target.value })} /></Field>
        <Field label={t('discovery.provinces')} className="sm:col-span-2"><Input value={v.provinces} onChange={(e) => setV({ ...v, provinces: e.target.value })} /></Field>
        <Field label={t('discovery.companySize')}><Select value={v.companySize} onChange={(e) => setV({ ...v, companySize: e.target.value })}><option value="">{t('common.all')}</option>{CompanySizes.map((s) => <option key={s} value={s}>{s}</option>)}</Select></Field>
        <Field label={t('discovery.productLine')}><EnumSelect group="productLine" codes={ProductLines} value={v.productLine} onChange={(e) => setV({ ...v, productLine: e.target.value })} /></Field>
        <Field label={t('discovery.maxResults')}><Input type="number" min={1} value={v.maxResults} onChange={(e) => setV({ ...v, maxResults: e.target.value })} /></Field>
        <Field label={t('discovery.dailyLimit')}><Input type="number" min={1} value={v.dailyLimit} onChange={(e) => setV({ ...v, dailyLimit: e.target.value })} /></Field>
        <Field label={t('discovery.budget')}><Input type="number" min={0} value={v.budget} onChange={(e) => setV({ ...v, budget: e.target.value })} /></Field>
        <Field label={t('discovery.sourcesUsed')}><Input value={v.sources} onChange={(e) => setV({ ...v, sources: e.target.value })} /></Field>
      </div>
    </Modal>
  );
}

export function CampaignsPage() {
  const { t } = useTranslation();
  const label = useEnumLabel();
  const { can } = useAuth();
  const lp = useListParams();
  const q = usePaged<Campaign>('discovery/campaigns', lp.query);
  const [editing, setEditing] = useState<Campaign | null | 'new'>(null);
  const manage = can(DISCOVERY_MANAGE);
  const act = useApiMutation({ fn: ({ id, a }: { id: number; a: 'run' | 'pause' }) => api.post(`discovery/campaigns/${id}/${a}`), invalidate: [['discovery/campaigns']], success: (_r) => t('common.done') });
  return (
    <div>
      <PageHeader title={t('discovery.campaigns')} actions={manage && <Button icon={<Plus className="h-4 w-4" />} onClick={() => setEditing('new')}>{t('discovery.create')}</Button>} />
      <Card bodyClassName="p-0">
        <DataTable<Campaign> rows={q.data?.items} loading={q.isLoading} error={q.error} onRetry={() => void q.refetch()} columns={[
          { key: 'name', header: t('common.name'), render: (c) => <span className="font-medium">{c.name}</span> },
          { key: 'criteria', header: t('discovery.keywords'), render: (c) => <span className="text-xs text-slate-600">{[...list(c.industries), ...list(c.keywords)].join(', ')}</span> },
          { key: 'provinces', header: t('leads.province'), render: (c) => list(c.provinces).join(', ') || '—' },
          { key: 'productLine', header: t('discovery.productLine'), render: (c) => label('productLine', c.productLine) },
          { key: 'limits', header: t('discovery.maxResults'), align: 'right', render: (c) => `${c.maxResults ?? '—'} / ${c.dailyLimit ?? '—'}` },
          { key: 'budget', header: t('discovery.budget'), align: 'right', render: (c) => (c.budget ? formatMoney(c.budget) : '—') },
          { key: 'status', header: t('common.status'), render: (c) => <StatusBadge group="discoveryStatus" code={c.status} /> },
          { key: 'resultCount', header: t('discovery.resultCount'), align: 'right', render: (c) => <Link className="text-brand-700 hover:underline" to={`/discovery/results?campaignId=${c.id}`}>{c.resultCount ?? t('common.view')}</Link> },
          { key: 'lastRunAt', header: t('discovery.lastRun'), render: (c) => formatDateTime(c.lastRunAt) },
          { key: 'actions', header: '', align: 'right', render: (c) => manage && (
            <div className="flex justify-end gap-1">
              {c.status !== 'RUNNING' ? <Button size="sm" variant="ghost" icon={<Play className="h-4 w-4 text-accent-600" />} title={t('discovery.run')} onClick={() => act.mutate({ id: c.id, a: 'run' })} />
                : <Button size="sm" variant="ghost" icon={<Pause className="h-4 w-4" />} title={t('discovery.pause')} onClick={() => act.mutate({ id: c.id, a: 'pause' })} />}
              <Button size="sm" variant="ghost" icon={<Pencil className="h-4 w-4" />} onClick={() => setEditing(c)} aria-label={t('common.edit')} />
            </div>
          ) },
        ]} />
        {q.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={q.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
      </Card>
      <CampaignDialog open={editing !== null} onClose={() => setEditing(null)} c={editing === 'new' ? null : editing} />
    </div>
  );
}

interface Result {
  id: number; campaignId: number; campaignName?: string; companyName?: string; taxCode?: string; industry?: string; province?: string; website?: string;
  phone?: string; email?: string; contactName?: string; sourceCode?: string; sourceUrl?: string; confidence?: number; score?: number; status: string; createdAt?: string; rawJson?: string; leadId?: number;
}

export function ResultsPage() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const sp = new URLSearchParams(window.location.search);
  const lp = useListParams({ filters: { status: 'PENDING', ...(sp.get('campaignId') ? { campaignId: sp.get('campaignId')! } : {}) } });
  const q = usePaged<Result>('discovery/results', lp.query);
  const camps = useQuery({ queryKey: ['discovery/campaigns', 'all'], queryFn: () => api.get<unknown>('discovery/campaigns', { pageSize: 200 }).then((d) => normalizePaged(d as Campaign[]).items) });
  const [approving, setApproving] = useState<Result | null>(null);
  const [owner, setOwner] = useState<number | null>(null);
  const [rejecting, setRejecting] = useState<Result | null>(null);
  const [sel, setSel] = useState<Result | null>(null);
  const manage = can(DISCOVERY_MANAGE);
  const approve = useApiMutation({ fn: () => api.post(`discovery/results/${approving!.id}/approve`, { ownerUserId: owner }), invalidate: [['discovery/results'], ['leads']], success: t('discovery.approved'), onSuccess: () => setApproving(null) });
  const reject = useApiMutation({ fn: (reason: string) => api.post(`discovery/results/${rejecting!.id}/reject`, { reason }), invalidate: [['discovery/results']], success: t('discovery.rejectedOk'), onSuccess: () => setRejecting(null) });
  const f = lp.params.filters;
  return (
    <div>
      <PageHeader title={t('discovery.results')} />
      <Card bodyClassName="p-0">
        <FilterBar onReset={lp.reset}>
          <FilterItem label={t('discovery.campaign')} className="w-56">
            <Select value={f.campaignId ?? ''} onChange={(e) => lp.setFilter('campaignId', e.target.value)}>
              <option value="">{t('common.all')}</option>
              {(camps.data ?? []).map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
            </Select>
          </FilterItem>
          <FilterItem label={t('common.status')}><EnumSelect group="discoveryStatus" codes={['PENDING', 'APPROVED', 'REJECTED', 'DUPLICATE']} placeholder={t('common.all')} value={f.status ?? ''} onChange={(e) => lp.setFilter('status', e.target.value)} /></FilterItem>
        </FilterBar>
        <DataTable<Result> rows={q.data?.items} loading={q.isLoading} fetching={q.isFetching} error={q.error} onRetry={() => void q.refetch()} onRowClick={setSel} columns={[
          { key: 'companyName', header: t('discovery.companyName'), render: (r) => <div><div className="font-medium">{r.companyName}</div><div className="text-xs text-slate-500">{[r.taxCode, r.industry].filter(Boolean).join(' · ')}</div></div> },
          { key: 'province', header: t('leads.province') },
          { key: 'contact', header: t('common.phone'), render: (r) => <div className="text-xs">{r.contactName}<div>{r.phone}</div><div className="text-slate-500">{r.email}</div></div> },
          { key: 'website', header: t('leads.website'), render: (r) => r.website ? <a href={r.website.startsWith('http') ? r.website : `https://${r.website}`} target="_blank" rel="noreferrer noopener" className="text-brand-700 hover:underline" onClick={(e) => e.stopPropagation()}>{r.website}</a> : '—' },
          { key: 'source', header: t('discovery.source'), render: (r) => r.sourceCode },
          { key: 'confidence', header: t('discovery.confidence'), align: 'right', render: (r) => (r.confidence ?? r.score ?? '—') },
          { key: 'status', header: t('common.status'), render: (r) => r.leadId ? <Link to={`/leads/${r.leadId}`} className="hover:underline" onClick={(e) => e.stopPropagation()}><StatusBadge group="discoveryStatus" code={r.status} /></Link> : <StatusBadge group="discoveryStatus" code={r.status} /> },
          { key: 'actions', header: '', align: 'right', render: (r) => manage && (r.status === 'PENDING' || r.status === 'NEW') && (
            <div className="flex justify-end gap-1" onClick={(e) => e.stopPropagation()}>
              <Button size="sm" variant="accent" icon={<Check className="h-4 w-4" />} onClick={() => { setOwner(null); setApproving(r); }}>{t('discovery.approve')}</Button>
              <Button size="sm" variant="secondary" icon={<X className="h-4 w-4" />} onClick={() => setRejecting(r)}>{t('discovery.reject')}</Button>
            </div>
          ) },
        ]} />
        {q.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={q.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
      </Card>
      <Modal open={!!approving} onClose={() => setApproving(null)} size="sm" title={t('discovery.approve')}
        footer={<><Button variant="secondary" onClick={() => setApproving(null)}>{t('common.cancel')}</Button><Button loading={approve.isPending} onClick={() => approve.mutate()}>{t('common.confirm')}</Button></>}>
        <p className="mb-3 text-sm font-medium">{approving?.companyName}</p>
        <Field label={t('leads.owner')}><UserSelect value={owner} onChange={setOwner} /></Field>
      </Modal>
      <PromptDialog open={!!rejecting} onClose={() => setRejecting(null)} required danger loading={reject.isPending} title={t('discovery.reject')} label={t('common.reason')} onSubmit={(r) => reject.mutate(r)} />
      <Modal open={!!sel} onClose={() => setSel(null)} size="lg" title={sel?.companyName ?? ''} footer={<Button variant="secondary" onClick={() => setSel(null)}>{t('common.close')}</Button>}>
        {sel && <div className="space-y-3"><InfoGrid items={[
          { label: t('discovery.campaign'), value: sel.campaignName ?? `#${sel.campaignId}` }, { label: t('discovery.sourceUrl'), value: sel.sourceUrl },
          { label: t('discovery.foundAt'), value: formatDateTime(sel.createdAt) }, { label: t('common.address'), value: sel.province },
        ]} /><JsonView value={sel.rawJson} /></div>}
      </Modal>
    </div>
  );
}
