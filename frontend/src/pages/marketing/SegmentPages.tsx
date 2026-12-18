import { useEffect, useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Eye, Plus, Save, Trash2 } from 'lucide-react';
import { useNavigate, useParams } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { CampaignChannels } from '@/lib/codes';
import { applyFieldErrors } from '@/lib/errors';
import { formatDateTime, formatNumber } from '@/lib/format';
import { useApiMutation, useDebounced, useListParams, usePaged } from '@/lib/hooks';
import { useEnumLabel } from '@/lib/i18n-helpers';
import { P } from '@/lib/permissions';
import { normalizeRule, rulesForEntity, validateRules } from '@/lib/segments';
import { useToast } from '@/lib/toast';
import type { SegmentDetail, SegmentItem, SegmentMeta, SegmentPreview, SegmentRule, TagCount } from '@/types/marketing';
import { Button } from '@/components/ui/Button';
import { Card, PageHeader } from '@/components/ui/Card';
import { DataTable, Pagination } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { EnumSelect, Field, Input, Select, Textarea } from '@/components/ui/form';
import { ConfirmDialog } from '@/components/ui/Modal';
import { Badge, BoolBadge } from '@/components/ui/Badge';
import { ErrorState, LoadingState } from '@/components/ui/states';
import { SegmentRuleEditor } from './SegmentRuleEditor';

export function useSegmentMeta() {
  return useQuery({ queryKey: ['marketing', 'segments', 'meta'], queryFn: () => api.get<SegmentMeta>('marketing/segments/meta'), staleTime: 10 * 60_000 });
}
export function useTagSuggestions(entityType: string) {
  return useQuery({ queryKey: ['marketing', 'tags', entityType], queryFn: () => api.get<TagCount[]>('marketing/tags', { entityType }).then((r) => r.map((x) => x.tag)), enabled: !!entityType });
}

// ------------------------------------------------------------------ list
export function SegmentsPage() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const navigate = useNavigate();
  const label = useEnumLabel();
  const lp = useListParams();
  const list = usePaged<SegmentItem>('marketing/segments', lp.query);
  const meta = useSegmentMeta();
  return (
    <div>
      <PageHeader title={t('marketing.segmentsTitle')} actions={can(P.SegmentsManage) && <Button icon={<Plus className="h-4 w-4" />} onClick={() => navigate('/marketing/segments/new')}>{t('marketing.createSegment')}</Button>} />
      <Card bodyClassName="p-0">
        <FilterBar search={lp.params.search} onSearch={lp.setSearch} onReset={lp.reset}>
          <FilterItem label={t('marketing.entityType')}>
            <EnumSelect group="segmentEntity" codes={meta.data?.entityTypes ?? []} placeholder={t('common.all')} value={lp.params.filters.entityType ?? ''} onChange={(e) => lp.setFilter('entityType', e.target.value)} />
          </FilterItem>
        </FilterBar>
        <DataTable<SegmentItem> rows={list.data?.items} loading={list.isLoading} fetching={list.isFetching} error={list.error} onRetry={() => void list.refetch()}
          onRowClick={(s) => navigate(`/marketing/segments/${s.id}`)} columns={[
            { key: 'name', header: t('marketing.name'), render: (s) => <div><div className="font-medium text-slate-900">{s.name}</div>{s.description && <div className="text-xs text-slate-500">{s.description}</div>}</div> },
            { key: 'entityType', header: t('marketing.entityType'), render: (s) => <Badge tone="brand">{label('segmentEntity', s.entityType)}</Badge> },
            { key: 'lastCount', header: t('marketing.lastCount'), align: 'right', render: (s) => (s.lastCount != null ? <span title={formatDateTime(s.lastCountedAt)}>{formatNumber(s.lastCount)}</span> : '—') },
            { key: 'campaignCount', header: t('marketing.campaignCount'), align: 'right' },
            { key: 'ownerName', header: t('marketing.owner') },
            { key: 'updatedAt', header: t('common.updatedAt'), render: (s) => formatDateTime(s.updatedAt ?? s.createdAt) },
          ]} />
        {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
      </Card>
    </div>
  );
}

// ------------------------------------------------------------------ preview panel
export function PreviewPanel({ preview, loading, error, invalid }: { preview?: SegmentPreview; loading?: boolean; error?: unknown; invalid?: boolean }) {
  const { t } = useTranslation();
  const label = useEnumLabel();
  if (invalid) return <p className="text-sm text-amber-700">{t('marketing.fixRules')}</p>;
  if (error) return <ErrorState error={error} />;
  if (!preview) return loading ? <LoadingState /> : null;
  return (
    <div className="space-y-3" data-testid="segment-preview">
      <div className="flex flex-wrap items-baseline gap-3">
        <span className="text-3xl font-semibold tabular-nums text-brand-800">{formatNumber(preview.count)}</span>
        <span className="text-sm text-slate-500">{t('marketing.previewCount', { count: preview.count })}</span>
        {loading && <span className="text-xs text-slate-400">{t('common.loading')}</span>}
      </div>
      {preview.channel && preview.eligible != null && (
        <div className="rounded-lg border border-accent-200 bg-accent-50 p-3">
          <div className="text-sm text-accent-800">{t('marketing.eligible', { channel: label('channel', preview.channel) })}: <b className="tabular-nums">{formatNumber(preview.eligible)}</b></div>
          {(preview.excluded ?? []).length > 0 && (
            <ul className="mt-1 flex flex-wrap gap-1.5 text-xs">
              {preview.excluded!.map((x) => <li key={x.reason}><Badge tone="warning">{label('skipReason', x.reason)}: {formatNumber(x.count)}</Badge></li>)}
            </ul>
          )}
          {preview.eligibilityTruncated && <p className="mt-1 text-xs text-amber-700">{t('marketing.truncated')}</p>}
        </div>
      )}
      {preview.sample.length > 0 && (
        <div>
          <div className="mb-1 text-xs font-semibold uppercase text-slate-500">{t('marketing.sample')}</div>
          <DataTable rows={preview.sample} rowKey={(r) => `${r.entityType}-${r.entityId}`} columns={[
            { key: 'fullName', header: t('common.name'), render: (r) => <div><div className="font-medium">{r.fullName ?? '—'}</div><div className="text-xs text-slate-500">{r.companyName}</div></div> },
            { key: 'email', header: t('common.email') },
            { key: 'phone', header: t('common.phone') },
            { key: 'marketingConsent', header: t('marketing.consent'), render: (r) => <BoolBadge value={r.marketingConsent} yes={t('common.yes')} no={t('common.no')} /> },
          ]} />
        </div>
      )}
    </div>
  );
}

// ------------------------------------------------------------------ editor
interface Draft { name: string; description: string; entityType: string; match: string; rules: SegmentRule[] }

export function SegmentEditorPage() {
  const { id: idParam } = useParams();
  const isNew = idParam === 'new';
  const id = isNew ? null : Number(idParam);
  const { t } = useTranslation();
  const { can } = useAuth();
  const toast = useToast();
  const label = useEnumLabel();
  const navigate = useNavigate();
  const manage = can(P.SegmentsManage);
  const meta = useSegmentMeta();
  const seg = useQuery({ queryKey: ['marketing', 'segments', id], queryFn: () => api.get<SegmentDetail>(`marketing/segments/${id}`), enabled: !!id });
  const [d, setD] = useState<Draft>({ name: '', description: '', entityType: 'LEAD', match: 'ALL', rules: [] });
  const [channel, setChannel] = useState('EMAIL');
  const [touched, setTouched] = useState(false);
  const [nameError, setNameError] = useState<string | undefined>();
  const [deleting, setDeleting] = useState(false);
  useEffect(() => {
    if (seg.data) setD({ name: seg.data.name, description: seg.data.description ?? '', entityType: seg.data.entityType, match: seg.data.match, rules: seg.data.rules ?? [] });
  }, [seg.data]);
  const tags = useTagSuggestions(d.entityType);
  const errors = useMemo(() => (meta.data ? validateRules(meta.data, d.rules, d.entityType) : []), [meta.data, d.rules, d.entityType]);
  const rulesValid = errors.every((e) => e === null);

  // live preview: editors preview the unsaved definition; viewers preview the saved segment
  const body = useMemo(() => ({ entityType: d.entityType, match: d.match, rules: d.rules.map(normalizeRule), channel: channel || undefined, sampleSize: 10 }), [d.entityType, d.match, d.rules, channel]);
  const debounced = useDebounced(body, 600);
  const preview = useQuery({
    queryKey: ['marketing', 'segments', 'preview', manage ? debounced : { id, channel }],
    queryFn: () => (manage ? api.post<SegmentPreview>('marketing/segments/preview', debounced) : api.post<SegmentPreview>(`marketing/segments/${id}/preview`, undefined, { query: { channel: channel || undefined, sampleSize: 10 } })),
    enabled: !!meta.data && (manage ? rulesValid : !!id),
    placeholderData: (prev) => prev,
    retry: false,
  });

  const save = useApiMutation({
    fn: () => {
      const payload = { name: d.name.trim(), description: d.description || null, entityType: d.entityType, match: d.match, rules: d.rules.map(normalizeRule) };
      return id ? api.put(`marketing/segments/${id}`, { ...payload, rowVersion: seg.data?.rowVersion }) : api.post<{ id: number }>('marketing/segments', payload);
    },
    invalidate: [['marketing/segments'], ['marketing', 'segments']],
    onSuccess: (r) => { const nid = (r as { id?: number } | undefined)?.id; if (isNew && nid) navigate(`/marketing/segments/${nid}`, { replace: true }); },
    onError: (e) => { applyFieldErrors(e, (f, m) => { if (f === 'name') setNameError(m.message); }); return false; },
  });
  const remove = useApiMutation({ fn: () => api.del(`marketing/segments/${id}`), invalidate: [['marketing/segments']], success: t('common.deleted'), onSuccess: () => navigate('/marketing/segments') });

  if (meta.isLoading || (id && seg.isLoading)) return <LoadingState />;
  if (meta.error || !meta.data) return <ErrorState error={meta.error} onRetry={() => void meta.refetch()} />;
  if (seg.error) return <ErrorState error={seg.error} onRetry={() => void seg.refetch()} />;
  const m = meta.data;

  const changeEntity = (entityType: string) => {
    const res = rulesForEntity(m, d.rules, entityType);
    if (res.removed) toast.info(t('marketing.removedRules', { count: res.removed }));
    setD({ ...d, entityType, rules: res.rules });
  };
  const submit = () => { setTouched(true); setNameError(undefined); if (d.name.trim() && rulesValid) save.mutate(); };

  return (
    <div>
      <PageHeader backTo="/marketing/segments" title={isNew ? t('marketing.createSegment') : d.name || t('marketing.editSegment')}
        actions={manage ? (
          <>
            {id && <Button variant="danger" icon={<Trash2 className="h-4 w-4" />} onClick={() => setDeleting(true)}>{t('common.delete')}</Button>}
            <Button icon={<Save className="h-4 w-4" />} loading={save.isPending} onClick={submit}>{t('common.save')}</Button>
          </>
        ) : <Badge>{t('marketing.readOnlySegment')}</Badge>} />
      <div className="grid grid-cols-1 gap-4 xl:grid-cols-5">
        <div className="space-y-4 xl:col-span-3">
          <Card>
            <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
              <Field label={t('marketing.name')} required error={nameError ?? (touched && !d.name.trim() ? t('validation.required') : undefined)}><Input value={d.name} disabled={!manage} onChange={(e) => setD({ ...d, name: e.target.value })} /></Field>
              <Field label={t('marketing.entityType')}>
                <EnumSelect group="segmentEntity" codes={m.entityTypes} placeholder={false} value={d.entityType} disabled={!manage} onChange={(e) => changeEntity(e.target.value)} />
              </Field>
              <Field label={t('common.description')} className="sm:col-span-2"><Textarea rows={2} value={d.description} disabled={!manage} onChange={(e) => setD({ ...d, description: e.target.value })} /></Field>
            </div>
          </Card>
          <Card title={t('marketing.rules')} actions={
            <div className="inline-flex overflow-hidden rounded-md border border-slate-200" role="radiogroup" aria-label={t('marketing.match')}>
              {m.matches.map((x) => (
                <button key={x} type="button" role="radio" aria-checked={d.match === x} disabled={!manage} onClick={() => setD({ ...d, match: x })}
                  className={d.match === x ? 'bg-brand-700 px-3 py-1 text-xs text-white' : 'bg-white px-3 py-1 text-xs text-slate-700 hover:bg-slate-50'}>{label('segmentMatch', x)}</button>
              ))}
            </div>
          }>
            <SegmentRuleEditor meta={m} entityType={d.entityType} rules={d.rules} onChange={(rules) => setD({ ...d, rules })} disabled={!manage} showErrors tagSuggestions={tags.data} />
          </Card>
        </div>
        <div className="xl:col-span-2">
          <Card title={<span className="flex items-center gap-2"><Eye className="h-4 w-4" />{t('marketing.preview')}</span>} actions={
            <div className="w-36">
              <Select value={channel} aria-label={t('marketing.previewChannel')} onChange={(e) => setChannel(e.target.value)}>
                <option value="">{t('common.none')}</option>
                {CampaignChannels.map((c) => <option key={c} value={c}>{label('channel', c)}</option>)}
              </Select>
            </div>
          }>
            <PreviewPanel preview={preview.data} loading={preview.isFetching} error={preview.error} invalid={manage && !rulesValid} />
          </Card>
        </div>
      </div>
      <ConfirmDialog open={deleting} onClose={() => setDeleting(false)} danger loading={remove.isPending} onConfirm={() => remove.mutate()} />
    </div>
  );
}
