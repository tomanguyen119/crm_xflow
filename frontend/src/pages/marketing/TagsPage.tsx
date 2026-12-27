import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Minus, Plus, X } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { formatNumber } from '@/lib/format';
import { useApiMutation, useDebounced } from '@/lib/hooks';
import { useEnumLabel } from '@/lib/i18n-helpers';
import type { TagCount } from '@/types/marketing';
import type { Contact, Customer, Lead } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { Card, PageHeader } from '@/components/ui/Card';
import { DataTable } from '@/components/ui/DataTable';
import { EnumSelect, Field, Input } from '@/components/ui/form';
import { Badge } from '@/components/ui/Badge';
import { RemoteSelect } from '@/components/shared/RemoteSelect';
import { ChipsInput } from './SegmentRuleEditor';
import { useSegmentMeta } from './SegmentPages';

const TAG_RE = /^[\p{L}\p{N} _.-]{1,50}$/u;
type Picked = { id: number; label: string };

const PATHS: Record<string, string> = { LEAD: 'leads', CONTACT: 'contacts', CUSTOMER: 'customers' };

export function CurrentTags({ entityType, id }: { entityType: string; id: number }) {
  const q = useQuery({ queryKey: ['marketing', 'tags', entityType, id], queryFn: () => api.get<string[] | { tag: string }[]>(`marketing/tags/${entityType}/${id}`) });
  const tags = (q.data ?? []).map((x) => (typeof x === 'string' ? x : x.tag));
  return <span className="flex flex-wrap gap-1">{tags.map((t) => <Badge key={t}>{t}</Badge>)}</span>;
}

export function TagsPage() {
  const { t } = useTranslation();
  const label = useEnumLabel();
  const meta = useSegmentMeta();
  const [entityType, setEntityType] = useState('LEAD');
  const [search, setSearch] = useState('');
  const debounced = useDebounced(search);
  const counts = useQuery({ queryKey: ['marketing', 'tags', 'counts', entityType, debounced], queryFn: () => api.get<TagCount[]>('marketing/tags', { entityType, search: debounced || undefined }) });
  const [records, setRecords] = useState<Picked[]>([]);
  const [tags, setTags] = useState<string[]>([]);
  const badTags = tags.filter((x) => !TAG_RE.test(x.trim()));
  const body = () => ({ entityType, entityIds: records.map((r) => r.id), tags: tags.map((x) => x.trim().toLowerCase()) });
  const add = useApiMutation({ fn: () => api.post<{ added: number }>('marketing/tags', body()), success: (r) => t('marketing.tagsAdded', { count: r?.added ?? 0 }), invalidate: [['marketing', 'tags']] });
  const remove = useApiMutation({ fn: () => api.post<{ removed: number }>('marketing/tags/remove', body()), success: (r) => t('marketing.tagsRemoved', { count: r?.removed ?? 0 }), invalidate: [['marketing', 'tags']] });
  const disabled = records.length === 0 || tags.length === 0 || badTags.length > 0;
  const pick = (id: number | null, item: Lead | Contact | Customer | null) => {
    if (!id || records.some((r) => r.id === id)) return;
    const it = item as unknown as { fullName?: string; name?: string; companyName?: string; email?: string } | null;
    setRecords([...records, { id, label: it?.fullName ?? it?.name ?? it?.companyName ?? `#${id}` }]);
  };
  return (
    <div>
      <PageHeader title={t('marketing.tagsTitle')} />
      <div className="mb-4 w-56">
        <EnumSelect group="segmentEntity" codes={meta.data?.entityTypes ?? ['LEAD', 'CONTACT', 'CUSTOMER']} placeholder={false} value={entityType}
          onChange={(e) => { setEntityType(e.target.value); setRecords([]); }} aria-label={t('marketing.entityType')} />
      </div>
      <div className="grid grid-cols-1 gap-4 xl:grid-cols-2">
        <Card title={t('marketing.tagEntities')}>
          <div className="space-y-3">
            <Field label={t('marketing.addRecord')}>
              <RemoteSelect<Lead | Contact | Customer> key={entityType} path={PATHS[entityType]} value={null} onChange={pick} lookupById={false}
                getLabel={(x) => { const o = x as unknown as { fullName?: string; name?: string; email?: string; companyName?: string }; return [o.fullName ?? o.name, o.companyName ?? o.email].filter(Boolean).join(' — '); }} />
            </Field>
            {records.length > 0 && (
              <ul className="divide-y divide-slate-100 rounded-lg border border-slate-200" data-testid="tag-records">
                {records.map((r) => (
                  <li key={r.id} className="flex items-center gap-2 px-3 py-2 text-sm">
                    <span className="font-medium">{r.label}</span>
                    <CurrentTags entityType={entityType} id={r.id} />
                    <button type="button" className="ml-auto text-slate-400 hover:text-red-600" aria-label={t('common.delete')} onClick={() => setRecords(records.filter((x) => x.id !== r.id))}><X className="h-4 w-4" /></button>
                  </li>
                ))}
              </ul>
            )}
            <Field label={t('marketing.tagsToApply')} hint={t('marketing.tagFormat')} error={badTags.length ? `${t('validation.invalid')}: ${badTags.join(', ')}` : undefined}>
              <ChipsInput value={tags} onChange={setTags} suggestions={counts.data?.map((c) => c.tag)} invalid={badTags.length > 0} />
            </Field>
            <div className="flex gap-2">
              <Button icon={<Plus className="h-4 w-4" />} disabled={disabled} loading={add.isPending} onClick={() => add.mutate()}>{t('marketing.addTags')}</Button>
              <Button variant="secondary" icon={<Minus className="h-4 w-4" />} disabled={disabled} loading={remove.isPending} onClick={() => remove.mutate()}>{t('marketing.removeTags')}</Button>
            </div>
          </div>
        </Card>
        <Card title={`${t('marketing.currentTags')} — ${label('segmentEntity', entityType)}`} bodyClassName="p-0">
          <div className="border-b border-slate-100 p-3"><Input placeholder={t('common.searchPlaceholder')} value={search} onChange={(e) => setSearch(e.target.value)} /></div>
          <DataTable<TagCount> rows={counts.data} loading={counts.isLoading} error={counts.error} rowKey={(r) => r.tag} onRowClick={(r) => !tags.includes(r.tag) && setTags([...tags, r.tag])} columns={[
            { key: 'tag', header: t('marketing.tagsToApply'), render: (r) => <Badge tone="brand">{r.tag}</Badge> },
            { key: 'count', header: t('marketing.count'), align: 'right', render: (r) => formatNumber(r.count) },
          ]} />
        </Card>
      </div>
    </div>
  );
}
