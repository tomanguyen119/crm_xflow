import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { BookOpen, ExternalLink, Pencil, Plus, Search, Trash2 } from 'lucide-react';
import { api, ApiError } from '@/lib/api';
import { AGENT_TYPES, fieldErrors } from '@/lib/ai';
import { ProductLines } from '@/lib/codes';
import { useApiMutation, useApiQuery } from '@/lib/hooks';
import { tx, useEnumLabel } from '@/lib/i18n-helpers';
import { ProjectDocumentTypes } from '@/types/projectDocuments';
import { Badge } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { Card } from '@/components/ui/Card';
import { DataTable } from '@/components/ui/DataTable';
import { Checkbox, EnumSelect, Field, Input, Select, Textarea, Toggle } from '@/components/ui/form';
import { ConfirmDialog, Modal } from '@/components/ui/Modal';

export const KNOWLEDGE_SOURCE_TYPES = ['KB_ARTICLES', 'PROJECT_DOCUMENTS', 'URL'] as const;
export type KnowledgeSourceType = (typeof KNOWLEDGE_SOURCE_TYPES)[number];

export interface KnowledgeSource {
  id: number; sourceType: KnowledgeSourceType; name: string; description: string | null; productLine: string | null; kbTag: string | null;
  publishedOnly: boolean; docType: string | null; url: string | null; keywords: string | null; agentTypes: string | null; agentTypeList: string[];
  isEnabled: boolean; createdAt: string; updatedAt: string | null; rowVersion: string;
}

interface SourceForm {
  sourceType: KnowledgeSourceType; name: string; description: string; productLine: string; kbTag: string; publishedOnly: boolean; docType: string;
  url: string; keywords: string; agentTypes: string[]; isEnabled: boolean;
}

interface SearchResult { sourceCount: number; articles: Record<string, unknown>[]; documents: Record<string, unknown>[]; links: Record<string, unknown>[] }

const emptyForm = (): SourceForm => ({
  sourceType: 'KB_ARTICLES', name: '', description: '', productLine: '', kbTag: '', publishedOnly: true, docType: 'USER_GUIDE', url: '', keywords: '', agentTypes: [], isEnabled: true,
});

/** Same rules as KnowledgeSourceService.Validate: returns i18n keys per field. */
export function validateSource(f: SourceForm): Record<string, string> {
  const e: Record<string, string> = {};
  if (!f.name.trim()) e.name = 'validation.required';
  if (f.sourceType === 'PROJECT_DOCUMENTS' && !f.docType) e.docType = 'validation.required';
  if (f.sourceType === 'URL') {
    if (!/^https?:\/\/[^\s/:@]+(:\d{1,5})?(\/\S*)?$/i.test(f.url.trim()) || /^https?:\/\/(localhost|127\.)/i.test(f.url.trim())) e.url = 'opsX.knowledge.urlInvalid';
    if (!f.keywords.trim() && !f.description.trim()) e.keywords = 'opsX.knowledge.keywordsRequired';
  }
  return e;
}

/** Request body sent to POST/PUT /ai/knowledge-sources (fields that do not apply to the type are cleared). */
export function toInput(f: SourceForm, rowVersion?: string) {
  const kb = f.sourceType === 'KB_ARTICLES';
  return {
    sourceType: f.sourceType, name: f.name.trim(), description: f.description.trim() || null,
    productLine: f.sourceType === 'URL' ? null : f.productLine || null, kbTag: kb ? f.kbTag.trim() || null : null, publishedOnly: kb && f.publishedOnly,
    docType: f.sourceType === 'PROJECT_DOCUMENTS' ? f.docType : null, url: f.sourceType === 'URL' ? f.url.trim() : null, keywords: f.keywords.trim() || null,
    agentTypes: f.agentTypes, isEnabled: f.isEnabled, rowVersion,
  };
}

const fromSource = (s: KnowledgeSource): SourceForm => ({
  sourceType: s.sourceType, name: s.name, description: s.description ?? '', productLine: s.productLine ?? '', kbTag: s.kbTag ?? '', publishedOnly: s.publishedOnly,
  docType: s.docType ?? 'USER_GUIDE', url: s.url ?? '', keywords: s.keywords ?? '', agentTypes: s.agentTypeList, isEnabled: s.isEnabled,
});

function SourceDialog({ open, source, onClose }: { open: boolean; source: KnowledgeSource | null; onClose: () => void }) {
  const { t } = useTranslation();
  const label = useEnumLabel();
  const [f, setF] = useState<SourceForm>(() => (source ? fromSource(source) : emptyForm()));
  const [touched, setTouched] = useState(false);
  const [server, setServer] = useState<Record<string, string>>({});
  const save = useApiMutation({
    fn: () => (source ? api.put(`ai/knowledge-sources/${source.id}`, toInput(f, source.rowVersion)) : api.post('ai/knowledge-sources', toInput(f))),
    invalidate: [['ai', 'knowledge-sources']],
    onSuccess: onClose,
    onError: (e) => { setServer(e instanceof ApiError && e.status === 400 ? fieldErrors(e.errors) : {}); return e instanceof ApiError && e.status === 400; },
  });
  const errs = validateSource(f);
  const err = (k: string): string | undefined => (touched && errs[k] ? tx(errs[k]) : server[k]);
  const set = (patch: Partial<SourceForm>) => { setF({ ...f, ...patch }); setServer({}); };
  return (
    <Modal open={open} onClose={onClose} size="lg" title={source ? t('opsX.knowledge.edit') : t('opsX.knowledge.add')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button>
        <Button loading={save.isPending} data-testid="ks-save" onClick={() => { setTouched(true); if (Object.keys(errs).length === 0) save.mutate(); }}>{t('common.save')}</Button></>}>
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2" data-testid="ks-dialog">
        <Field label={t('opsX.knowledge.type')} required error={server.sourceType}>
          <Select value={f.sourceType} disabled={!!source} data-testid="ks-type" onChange={(e) => set({ sourceType: e.target.value as KnowledgeSourceType })}>
            {KNOWLEDGE_SOURCE_TYPES.map((x) => <option key={x} value={x}>{t(`opsX.knowledge.types.${x}`)}</option>)}
          </Select>
        </Field>
        <Field label={t('common.name')} required error={err('name')}><Input value={f.name} maxLength={200} data-testid="ks-name" onChange={(e) => set({ name: e.target.value })} /></Field>
        {f.sourceType !== 'URL' && (
          <Field label={t('opsX.knowledge.productLine')} hint={t('opsX.knowledge.allProductLines')} error={server.productLine}>
            <EnumSelect group="productLine" codes={ProductLines} placeholder={t('common.all')} value={f.productLine} onChange={(e) => set({ productLine: e.target.value })} />
          </Field>
        )}
        {f.sourceType === 'KB_ARTICLES' && (
          <>
            <Field label={t('opsX.knowledge.kbTag')} hint={t('opsX.knowledge.kbTagHint')} error={server.kbTag}><Input value={f.kbTag} maxLength={100} onChange={(e) => set({ kbTag: e.target.value })} /></Field>
            <Checkbox label={t('opsX.knowledge.publishedOnly')} checked={f.publishedOnly} onChange={(e) => set({ publishedOnly: e.target.checked })} />
          </>
        )}
        {f.sourceType === 'PROJECT_DOCUMENTS' && (
          <Field label={t('opsX.knowledge.docType')} required error={err('docType')} hint={t('opsX.knowledge.docTypeHint')}>
            <Select value={f.docType} data-testid="ks-doctype" onChange={(e) => set({ docType: e.target.value })}>
              {ProjectDocumentTypes.map((d) => <option key={d} value={d}>{t(`projectDocuments.types.${d}`)}</option>)}
            </Select>
          </Field>
        )}
        {f.sourceType === 'URL' && (
          <Field label="URL" required error={err('url')} className="sm:col-span-2"><Input value={f.url} placeholder="https://" data-testid="ks-url" onChange={(e) => set({ url: e.target.value })} /></Field>
        )}
        <Field label={t('opsX.knowledge.keywords')} className="sm:col-span-2" hint={t('opsX.knowledge.keywordsHint')} error={err('keywords')}>
          <Input value={f.keywords} maxLength={1000} data-testid="ks-keywords" onChange={(e) => set({ keywords: e.target.value })} />
        </Field>
        <Field label={t('opsX.knowledge.description')} className="sm:col-span-2" error={server.description}><Textarea rows={2} maxLength={1000} value={f.description} onChange={(e) => set({ description: e.target.value })} /></Field>
        <Field label={t('opsX.knowledge.agents')} className="sm:col-span-2" hint={t('opsX.knowledge.agentsHint')} error={server.agentTypes}>
          <div className="flex flex-wrap gap-3">
            {AGENT_TYPES.map((a) => (
              <Checkbox key={a} label={label('aiAgent', a)} checked={f.agentTypes.includes(a)}
                onChange={(e) => set({ agentTypes: e.target.checked ? [...f.agentTypes, a] : f.agentTypes.filter((x) => x !== a) })} />
            ))}
          </div>
        </Field>
        <Toggle checked={f.isEnabled} onChange={(v) => set({ isEnabled: v })} label={t('opsX.knowledge.enabled')} />
      </div>
    </Modal>
  );
}

/** AI settings: registry of knowledge sources the search_kb tool may use for grounding (ai.settings.manage). */
export function KnowledgeSourcesCard() {
  const { t } = useTranslation();
  const label = useEnumLabel();
  const q = useApiQuery<KnowledgeSource[]>(['ai', 'knowledge-sources'], 'ai/knowledge-sources');
  const [editing, setEditing] = useState<KnowledgeSource | 'new' | null>(null);
  const [toDelete, setToDelete] = useState<KnowledgeSource | null>(null);
  const [query, setQuery] = useState('');
  const [agent, setAgent] = useState('SUPPORT');
  const [result, setResult] = useState<SearchResult | null>(null);
  const toggle = useApiMutation({
    fn: (s: KnowledgeSource) => api.put(`ai/knowledge-sources/${s.id}`, toInput({ ...fromSource(s), isEnabled: !s.isEnabled }, s.rowVersion)),
    invalidate: [['ai', 'knowledge-sources']],
  });
  const remove = useApiMutation({
    fn: (id: number) => api.del(`ai/knowledge-sources/${id}`), invalidate: [['ai', 'knowledge-sources']], success: t('common.deleted'), onSuccess: () => setToDelete(null),
  });
  const search = useApiMutation({
    fn: () => api.get<SearchResult>('ai/knowledge-sources/search', { query: query.trim(), agentType: agent }), success: false, onSuccess: setResult,
  });
  const scope = (s: KnowledgeSource) => {
    if (s.sourceType === 'URL') return <a href={s.url ?? '#'} target="_blank" rel="noreferrer noopener" className="inline-flex items-center gap-1 text-brand-700 hover:underline">{s.url}<ExternalLink className="h-3 w-3" /></a>;
    const parts = [s.productLine ? label('productLine', s.productLine) : t('opsX.knowledge.allProductLines')];
    if (s.sourceType === 'PROJECT_DOCUMENTS' && s.docType) parts.unshift(tx(`projectDocuments.types.${s.docType}`));
    if (s.kbTag) parts.push(`#${s.kbTag}`);
    if (s.sourceType === 'KB_ARTICLES') parts.push(s.publishedOnly ? t('opsX.knowledge.publishedOnlyShort') : t('opsX.knowledge.includesDrafts'));
    return parts.join(' · ');
  };
  return (
    <Card title={<span className="inline-flex items-center gap-2"><BookOpen className="h-4 w-4" />{t('opsX.knowledge.title')}</span>}
      actions={<Button size="sm" icon={<Plus className="h-4 w-4" />} onClick={() => setEditing('new')} data-testid="ks-add">{t('opsX.knowledge.add')}</Button>} bodyClassName="p-0">
      <p className="px-4 pt-3 text-sm text-slate-600">{t('opsX.knowledge.hint')}</p>
      <div data-testid="knowledge-sources">
        <DataTable<KnowledgeSource> rows={q.data} loading={q.isLoading} error={q.error} onRetry={() => void q.refetch()} empty={t('opsX.knowledge.empty')} columns={[
          { key: 'name', header: t('common.name'), render: (s) => <div><div className="font-medium">{s.name}</div>{s.description && <div className="text-xs text-slate-500">{s.description}</div>}</div> },
          { key: 'sourceType', header: t('opsX.knowledge.type'), render: (s) => <Badge tone="neutral">{t(`opsX.knowledge.types.${s.sourceType}`)}</Badge> },
          { key: 'scope', header: t('opsX.knowledge.scope'), render: scope },
          { key: 'agents', header: t('opsX.knowledge.agents'), render: (s) => (s.agentTypeList.length ? s.agentTypeList.map((a) => label('aiAgent', a)).join(', ') : t('opsX.knowledge.allAgents')) },
          { key: 'isEnabled', header: t('opsX.knowledge.enabled'), render: (s) => <Toggle checked={s.isEnabled} disabled={toggle.isPending} onChange={() => toggle.mutate(s)} label={<span className="sr-only">{s.name}</span>} /> },
          { key: 'actions', header: '', align: 'right', render: (s) => (
            <div className="flex justify-end gap-1">
              <Button size="sm" variant="ghost" icon={<Pencil className="h-4 w-4" />} aria-label={t('common.edit')} onClick={() => setEditing(s)} />
              <Button size="sm" variant="ghost" icon={<Trash2 className="h-4 w-4 text-red-500" />} aria-label={t('common.delete')} onClick={() => setToDelete(s)} />
            </div>
          ) },
        ]} />
      </div>
      <div className="space-y-2 border-t border-slate-100 p-4">
        <div className="text-sm font-medium">{t('opsX.knowledge.testTitle')}</div>
        <form className="flex flex-wrap items-end gap-2" onSubmit={(e) => { e.preventDefault(); if (query.trim()) search.mutate(); }}>
          <Input className="w-64" value={query} maxLength={200} placeholder={t('opsX.knowledge.testPlaceholder')} data-testid="ks-query" onChange={(e) => setQuery(e.target.value)} />
          <EnumSelect group="aiAgent" codes={AGENT_TYPES} placeholder={false} className="w-48" value={agent} onChange={(e) => setAgent(e.target.value)} />
          <Button type="submit" size="sm" variant="secondary" icon={<Search className="h-4 w-4" />} disabled={!query.trim()} loading={search.isPending}>{t('opsX.knowledge.test')}</Button>
        </form>
        {result && (
          <div className="text-sm text-slate-700" data-testid="ks-result">
            {result.sourceCount === 0 ? t('opsX.knowledge.noSourceForAgent') : t('opsX.knowledge.testResult', { articles: result.articles.length, documents: result.documents.length, links: result.links.length })}
            <ul className="mt-1 list-disc pl-5 text-xs text-slate-600">
              {result.articles.map((a) => <li key={`a${String(a.id)}`}>{String(a.title)}</li>)}
              {result.documents.map((d) => <li key={`d${String(d.documentId)}`}>{String(d.title)} — {String(d.projectName)}</li>)}
              {result.links.map((l) => <li key={`l${String(l.sourceId)}`}>{String(l.title)} — {String(l.url)}</li>)}
            </ul>
          </div>
        )}
      </div>
      {editing && <SourceDialog open source={editing === 'new' ? null : editing} onClose={() => setEditing(null)} />}
      <ConfirmDialog open={!!toDelete} onClose={() => setToDelete(null)} danger loading={remove.isPending} onConfirm={() => toDelete && remove.mutate(toDelete.id)} />
    </Card>
  );
}
