import { useEffect, useMemo, useRef, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { ArrowDown, ArrowUp, Bot, Monitor, Plus, Save, Send, Smartphone, Trash2 } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { useNavigate, useParams } from 'react-router-dom';
import { api, ApiError } from '@/lib/api';
import { Languages, MessagePurposes, ProductLines } from '@/lib/codes';
import { errorMessage } from '@/lib/errors';
import { useApiMutation, useApiQuery, useDebounced } from '@/lib/hooks';
import { tx } from '@/lib/i18n-helpers';
import {
  addBlock, applyTexts, BlockTypes, collectTexts, ColumnBlockTypes, designFields, emptyDesign, insertMergeField, moveBlock, newBlock, parseDesign, removeBlock,
  sampleContext, updateBlock,
  type AiAction, type AiResult, type AiStatus, type Align, type Block, type BlockType, type Design, type EmailTemplate, type MergeField, type TestResult,
} from '@/lib/emailX';
import { Badge } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { Card, PageHeader } from '@/components/ui/Card';
import { Checkbox, EnumSelect, Field, Input, Select, Textarea } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { ErrorState, LoadingState } from '@/components/ui/states';

interface Meta { code: string; name: string; language: string; purpose: string; productLine: string; subject: string; isActive: boolean }

/** Text input / textarea with a merge-field picker that inserts {{field}} at the caret. */
export function MergeText({ value, onChange, fields, multiline, rows = 4, placeholder, invalid }: {
  value: string; onChange: (v: string) => void; fields: MergeField[]; multiline?: boolean; rows?: number; placeholder?: string; invalid?: boolean;
}) {
  const { t, i18n } = useTranslation();
  const ref = useRef<HTMLInputElement & HTMLTextAreaElement>(null);
  const pick = (key: string) => {
    if (!key) return;
    const r = insertMergeField(value, key, ref.current?.selectionStart);
    onChange(r.value);
    requestAnimationFrame(() => { ref.current?.focus(); ref.current?.setSelectionRange(r.caret, r.caret); });
  };
  const groups = [...new Set(fields.map((f) => f.group))];
  return (
    <div className="space-y-1">
      {multiline
        ? <Textarea ref={ref} rows={rows} value={value} placeholder={placeholder} invalid={invalid} onChange={(e) => onChange(e.target.value)} />
        : <Input ref={ref} value={value} placeholder={placeholder} invalid={invalid} onChange={(e) => onChange(e.target.value)} />}
      {fields.length > 0 && (
        <select aria-label={t('emailX.designer.insertField')} className="w-full rounded border border-slate-200 bg-white px-2 py-1 text-xs text-slate-600" value=""
          onChange={(e) => pick(e.target.value)}>
          <option value="">{t('emailX.designer.insertField')}</option>
          {groups.map((g) => (
            <optgroup key={g} label={tx(`emailX.fieldGroup.${g}`, { defaultValue: g })}>
              {fields.filter((f) => f.group === g).map((f) => <option key={f.key} value={f.key}>{`${i18n.language === 'en' ? f.labelEn : f.labelVi} — {{${f.key}}}`}</option>)}
            </optgroup>
          ))}
        </select>
      )}
    </div>
  );
}

const AlignSelect = ({ value, onChange }: { value?: Align; onChange: (a: Align) => void }) => {
  const { t } = useTranslation();
  return (
    <Field label={t('emailX.designer.align')}>
      <Select value={value ?? 'left'} onChange={(e) => onChange(e.target.value as Align)}>
        {(['left', 'center', 'right'] as const).map((a) => <option key={a} value={a}>{t(`emailX.designer.alignOpt.${a}`)}</option>)}
      </Select>
    </Field>
  );
};

const ColorInput = ({ label, value, onChange }: { label: string; value?: string; onChange: (v: string | undefined) => void }) => (
  <Field label={label}><Input value={value ?? ''} placeholder="#2563eb" maxLength={7} onChange={(e) => onChange(e.target.value.trim() || undefined)} /></Field>
);

/** Property editor of one block (also used for blocks inside columns). */
export function BlockEditor({ block, onChange, fields, lang, errors }: { block: Block; onChange: (b: Block) => void; fields: MergeField[]; lang: string; errors: string[] }) {
  const { t } = useTranslation();
  const set = (patch: Partial<Block>) => onChange({ ...block, ...patch });
  const linkHint = t('emailX.designer.linkHint');
  return (
    <div className="space-y-2">
      {errors.length > 0 && <ul className="rounded bg-red-50 p-2 text-xs text-red-700">{errors.map((e) => <li key={e}>{e}</li>)}</ul>}
      {block.type === 'header' && <div className="grid grid-cols-1 gap-2 sm:grid-cols-2">
        <Field label={t('emailX.designer.headerTitle')} className="sm:col-span-2"><MergeText value={block.title ?? ''} onChange={(v) => set({ title: v })} fields={fields} /></Field>
        <Field label={t('emailX.designer.logoUrl')} hint={t('emailX.designer.httpsHint')}><Input value={block.logoUrl ?? ''} onChange={(e) => set({ logoUrl: e.target.value || undefined })} /></Field>
        <AlignSelect value={block.align} onChange={(align) => set({ align })} />
        <ColorInput label={t('emailX.designer.background')} value={block.backgroundColor} onChange={(backgroundColor) => set({ backgroundColor })} />
        <ColorInput label={t('emailX.designer.textColor')} value={block.textColor} onChange={(textColor) => set({ textColor })} />
      </div>}
      {block.type === 'text' && <>
        <Field label={t('emailX.designer.text')} hint={linkHint}><MergeText multiline rows={5} value={block.text ?? ''} onChange={(v) => set({ text: v })} fields={fields} /></Field>
        <div className="grid grid-cols-1 gap-2 sm:grid-cols-3">
          <AlignSelect value={block.align} onChange={(align) => set({ align })} />
          <Field label={t('emailX.designer.fontSize')}><Input type="number" min={11} max={32} value={block.fontSize ?? ''} placeholder="15" onChange={(e) => set({ fontSize: e.target.value ? Number(e.target.value) : undefined })} /></Field>
          <ColorInput label={t('emailX.designer.textColor')} value={block.color} onChange={(color) => set({ color })} />
        </div>
      </>}
      {block.type === 'image' && <div className="grid grid-cols-1 gap-2 sm:grid-cols-2">
        <Field label={t('emailX.designer.imageUrl')} required hint={t('emailX.designer.httpsHint')} className="sm:col-span-2"><Input value={block.src ?? ''} onChange={(e) => set({ src: e.target.value })} /></Field>
        <Field label={t('emailX.designer.alt')}><Input value={block.alt ?? ''} onChange={(e) => set({ alt: e.target.value })} /></Field>
        <Field label={t('emailX.designer.link')}><Input value={block.href ?? ''} onChange={(e) => set({ href: e.target.value || undefined })} /></Field>
        <Field label={t('emailX.designer.width')}><Input type="number" min={20} max={600} value={block.width ?? ''} onChange={(e) => set({ width: e.target.value ? Number(e.target.value) : undefined })} /></Field>
        <AlignSelect value={block.align} onChange={(align) => set({ align })} />
      </div>}
      {block.type === 'button' && <div className="grid grid-cols-1 gap-2 sm:grid-cols-2">
        <Field label={t('emailX.designer.buttonLabel')} required><MergeText value={block.label ?? ''} onChange={(v) => set({ label: v })} fields={fields} /></Field>
        <Field label={t('emailX.designer.link')} required hint={t('emailX.designer.buttonLinkHint')}><MergeText value={block.href ?? ''} onChange={(v) => set({ href: v })} fields={fields} /></Field>
        <AlignSelect value={block.align} onChange={(align) => set({ align })} />
        <ColorInput label={t('emailX.designer.background')} value={block.backgroundColor} onChange={(backgroundColor) => set({ backgroundColor })} />
      </div>}
      {block.type === 'divider' && <ColorInput label={t('emailX.designer.color')} value={block.color} onChange={(color) => set({ color })} />}
      {block.type === 'spacer' && <Field label={t('emailX.designer.height')}><Input type="number" min={4} max={120} value={block.height ?? 24} onChange={(e) => set({ height: Number(e.target.value) || 24 })} /></Field>}
      {block.type === 'footer' && <>
        <Field label={t('emailX.designer.footerText')} hint={t('emailX.designer.footerHint')}><MergeText multiline rows={3} value={block.text ?? ''} onChange={(v) => set({ text: v })} fields={fields} /></Field>
        <Field label={t('emailX.designer.unsubscribeLabel')}><Input value={block.unsubscribeLabel ?? ''} onChange={(e) => set({ unsubscribeLabel: e.target.value })} /></Field>
      </>}
      {block.type === 'columns' && (
        <div className="space-y-2">
          <div className="flex items-center gap-2 text-xs">
            <span className="text-slate-500">{t('emailX.designer.columnCount')}</span>
            {[2, 3].map((n) => (
              <Button key={n} size="sm" variant={(block.columns?.length ?? 2) === n ? 'primary' : 'secondary'}
                onClick={() => set({ columns: Array.from({ length: n }, (_, i) => block.columns?.[i] ?? { blocks: [newBlock('text', lang)] }) })}>{n}</Button>
            ))}
          </div>
          <div className={`grid grid-cols-1 gap-2 ${block.columns?.length === 3 ? 'lg:grid-cols-3' : 'lg:grid-cols-2'}`}>
            {(block.columns ?? []).map((col, ci) => (
              <div key={ci} className="space-y-2 rounded border border-dashed border-slate-300 p-2">
                {col.blocks.map((inner, bi) => (
                  <div key={bi} className="rounded bg-slate-50 p-2">
                    <div className="mb-1 flex items-center justify-between text-xs font-medium text-slate-600">{t(`emailX.block.${inner.type}`)}
                      <button type="button" aria-label={t('common.delete')} className="text-red-500" onClick={() => {
                        const columns = block.columns!.map((c, i) => (i === ci ? { blocks: c.blocks.filter((_, j) => j !== bi) } : c));
                        set({ columns });
                      }}><Trash2 className="h-3.5 w-3.5" /></button>
                    </div>
                    <BlockEditor block={inner} lang={lang} fields={fields} errors={[]} onChange={(nb) => {
                      const columns = block.columns!.map((c, i) => (i === ci ? { blocks: c.blocks.map((x, j) => (j === bi ? nb : x)) } : c));
                      set({ columns });
                    }} />
                  </div>
                ))}
                <Select aria-label={t('emailX.designer.addBlock')} value="" onChange={(e) => {
                  if (!e.target.value) return;
                  const columns = block.columns!.map((c, i) => (i === ci ? { blocks: [...c.blocks, newBlock(e.target.value as BlockType, lang)] } : c));
                  set({ columns });
                }}>
                  <option value="">{t('emailX.designer.addBlock')}</option>
                  {ColumnBlockTypes.map((bt) => <option key={bt} value={bt}>{t(`emailX.block.${bt}`)}</option>)}
                </Select>
              </div>
            ))}
          </div>
        </div>
      )}
    </div>
  );
}

/** Errors of a render/save ValidationException, grouped by top-level block index (-1 = design-wide). */
export function errorsByBlock(err: unknown): Map<number, string[]> {
  const m = new Map<number, string[]>();
  if (!(err instanceof ApiError) || !err.errors) return m;
  for (const [k, msgs] of Object.entries(err.errors)) {
    const hit = /^(?:design\.)?blocks\[(\d+)\]/i.exec(k);
    const idx = hit ? Number(hit[1]) : -1;
    m.set(idx, [...(m.get(idx) ?? []), ...msgs]);
  }
  return m;
}

function AiPanel({ meta, design, templateId, onApply }: { meta: Meta; design: Design; templateId?: number; onApply: (r: AiResult, action: AiAction) => void }) {
  const { t } = useTranslation();
  const status = useApiQuery<AiStatus>(['email/ai/status'], 'email/ai/status');
  const [brief, setBrief] = useState('');
  const [result, setResult] = useState<{ r: AiResult; action: AiAction } | null>(null);
  const texts = collectTexts(design).map((x) => x.text);
  const compose = useApiMutation({
    fn: (action: AiAction) => api.post<AiResult>('email/ai/compose', {
      action, language: meta.language, subject: meta.subject || null, texts, brief: brief.trim() || null, productLine: meta.productLine || null,
      purpose: meta.purpose, templateId: templateId ?? null,
    }).then((r) => ({ r, action })),
    success: false,
    onSuccess: setResult,
  });
  const configured = status.data?.configured === true;
  const hasText = texts.some((x) => x.trim());
  const other = meta.language === 'en' ? 'vi' : 'en';
  return (
    <Card title={<span className="flex items-center gap-2"><Bot className="h-4 w-4" />{t('emailX.ai.title')}</span>}>
      {status.isLoading ? <LoadingState /> : !configured ? (
        <div className="rounded border border-amber-200 bg-amber-50 p-3 text-sm text-amber-900" role="status">
          <p className="font-medium">{t('emailX.ai.notConfigured')}</p>
          <p className="mt-1 text-xs">{status.data?.blockedReason ?? t('emailX.ai.notConfiguredHint')}</p>
        </div>
      ) : (
        <div className="space-y-3">
          <Field label={t('emailX.ai.brief')} hint={t('emailX.ai.briefHint')}><Textarea rows={3} value={brief} onChange={(e) => setBrief(e.target.value)} /></Field>
          <div className="flex flex-wrap gap-2">
            <Button size="sm" disabled={!brief.trim()} loading={compose.isPending && compose.variables === 'GENERATE'} onClick={() => compose.mutate('GENERATE')}>{t('emailX.ai.generate')}</Button>
            <Button size="sm" variant="secondary" disabled={!hasText} loading={compose.isPending && compose.variables === 'REWRITE'} onClick={() => compose.mutate('REWRITE')}>{t('emailX.ai.rewrite')}</Button>
            <Button size="sm" variant="secondary" disabled={!hasText} loading={compose.isPending && compose.variables === 'SHORTEN'} onClick={() => compose.mutate('SHORTEN')}>{t('emailX.ai.shorten')}</Button>
            <Button size="sm" variant="secondary" disabled={!hasText} loading={compose.isPending && compose.variables === 'TRANSLATE'} onClick={() => compose.mutate('TRANSLATE')}>
              {t('emailX.ai.translate', { to: other.toUpperCase() })}</Button>
          </div>
          <p className="text-xs text-slate-500">{t('emailX.ai.usageHint')}</p>
          {result && (
            <div className="space-y-2 rounded border border-brand-200 bg-brand-50/40 p-3 text-sm">
              <div className="text-xs font-semibold uppercase text-slate-500">{t('emailX.ai.suggestion')} · {result.r.language.toUpperCase()}</div>
              {result.r.subject && <div><span className="text-slate-500">{t('automation.subject')}:</span> <span className="font-medium">{result.r.subject}</span></div>}
              {result.r.texts.map((x, i) => <p key={i} className="whitespace-pre-wrap rounded bg-white p-2 text-xs">{x}</p>)}
              <div className="flex gap-2">
                <Button size="sm" onClick={() => { onApply(result.r, result.action); setResult(null); }}>{t('emailX.ai.apply')}</Button>
                <Button size="sm" variant="ghost" onClick={() => setResult(null)}>{t('emailX.ai.discard')}</Button>
              </div>
            </div>
          )}
        </div>
      )}
    </Card>
  );
}

export default function EmailDesignerPage() {
  const { t, i18n } = useTranslation();
  const { id } = useParams();
  const navigate = useNavigate();
  const isNew = id === 'new';
  const tplId = isNew ? undefined : Number(id);
  const tpl = useApiQuery<EmailTemplate>(['message-templates', tplId], isNew ? null : `message-templates/${tplId}`);
  const mergeFields = useApiQuery<MergeField[]>(['email/merge-fields'], 'email/merge-fields');
  const fields = useMemo(() => mergeFields.data ?? [], [mergeFields.data]);
  const [meta, setMeta] = useState<Meta>({ code: '', name: '', language: i18n.language === 'en' ? 'en' : 'vi', purpose: 'MARKETING', productLine: '', subject: '', isActive: true });
  const [design, setDesign] = useState<Design>(() => emptyDesign(i18n.language === 'en' ? 'en' : 'vi'));
  const [dirty, setDirty] = useState(false);
  const [touched, setTouched] = useState(false);
  const [device, setDevice] = useState<'desktop' | 'mobile'>('desktop');
  const [view, setView] = useState<'html' | 'text'>('html');
  const [htmlMode, setHtmlMode] = useState(false);
  const [testOpen, setTestOpen] = useState(false);
  const [recipient, setRecipient] = useState('');
  const [testResult, setTestResult] = useState<TestResult | null>(null);

  useEffect(() => {
    const x = tpl.data;
    if (!x) return;
    setMeta({ code: x.code, name: x.name, language: x.language, purpose: x.purpose, productLine: x.productLine ?? '', subject: x.subject ?? '', isActive: x.isActive });
    const d = parseDesign(x.designJson);
    setHtmlMode(!d);
    setDesign(d ?? emptyDesign(x.language));
    setDirty(false);
  }, [tpl.data]);

  const edit = (d: Design) => { setDesign(d); setDirty(true); };
  const setM = (patch: Partial<Meta>) => { setMeta((m) => ({ ...m, ...patch })); setDirty(true); };

  // live preview: server renders the design (the same code that produces the stored HTML)
  const designKey = useDebounced(JSON.stringify({ design, lang: meta.language }), 500);
  const preview = useQuery({
    queryKey: ['email/designer/render', designKey],
    queryFn: () => { const p = JSON.parse(designKey) as { design: Design; lang: string }; return api.post<{ html: string; text: string }>('email/designer/render', { design: p.design, language: p.lang }); },
    retry: false,
    placeholderData: (prev) => prev,
  });

  const save = useApiMutation({
    fn: () => {
      const body = { code: meta.code.trim(), channel: 'EMAIL', purpose: meta.purpose, language: meta.language, name: meta.name.trim(), subject: meta.subject.trim() || null,
        body: '', productLine: meta.productLine || null, isActive: meta.isActive, design };
      return isNew ? api.post<EmailTemplate>('message-templates', body) : api.put<EmailTemplate>(`message-templates/${tplId}`, body);
    },
    invalidate: [['message-templates']],
    onSuccess: (r) => { setDirty(false); setHtmlMode(false); if (isNew) navigate(`/email/templates/${r.id}`, { replace: true }); },
  });
  const ctx = useMemo(() => sampleContext(designFields(design, meta.subject), fields, meta.language), [design, meta.subject, fields, meta.language]);
  const test = useApiMutation({
    fn: () => api.post<TestResult>(`email/templates/${tplId}/test-send`, { recipient: recipient.trim(), context: ctx }),
    success: false,
    onSuccess: setTestResult,
  });

  const blockErrors = errorsByBlock(save.error ?? preview.error);
  const missing = { code: !meta.code.trim(), name: !meta.name.trim(), subject: !meta.subject.trim() };
  const req = (bad: boolean) => (touched && bad ? t('validation.required') : undefined);
  const applyAi = (r: AiResult, action: AiAction) => {
    edit(applyTexts(design, [...r.texts], action === 'GENERATE'));
    setMeta((m) => ({ ...m, subject: r.subject || m.subject, language: r.language === 'en' || r.language === 'vi' ? r.language : m.language }));
  };

  if (!isNew && tpl.isLoading) return <LoadingState />;
  if (!isNew && tpl.error) return <ErrorState error={tpl.error} onRetry={() => void tpl.refetch()} />;
  if (tpl.data && tpl.data.channel !== 'EMAIL') return <ErrorState error={new Error(t('emailX.designer.notEmail'))} />;

  return (
    <div>
      <PageHeader backTo="/messaging/templates" title={isNew ? t('emailX.designer.newTitle') : `${t('emailX.designer.title')} · ${tpl.data?.code ?? ''}`}
        subtitle={dirty ? <Badge tone="warning">{t('emailX.designer.unsaved')}</Badge> : undefined}
        actions={<>
          <Button variant="secondary" icon={<Send className="h-4 w-4" />} disabled={isNew || dirty} title={isNew || dirty ? t('emailX.designer.saveBeforeTest') : undefined}
            onClick={() => { setTestResult(null); setTestOpen(true); }}>{t('emailX.designer.testSend')}</Button>
          <Button icon={<Save className="h-4 w-4" />} loading={save.isPending} onClick={() => { setTouched(true); if (!missing.code && !missing.name && !missing.subject) save.mutate(); }}>{t('common.save')}</Button>
        </>} />
      {htmlMode && <p className="mb-4 rounded bg-amber-50 p-3 text-sm text-amber-800">{t('emailX.designer.htmlModeWarning')}</p>}
      {blockErrors.get(-1) && <ul className="mb-4 rounded bg-red-50 p-3 text-sm text-red-700">{blockErrors.get(-1)!.map((e) => <li key={e}>{e}</li>)}</ul>}
      {save.error && !(save.error instanceof ApiError && save.error.errors) ? <p className="mb-4 rounded bg-red-50 p-3 text-sm text-red-700">{errorMessage(save.error)}</p> : null}
      <div className="grid grid-cols-1 gap-4 2xl:grid-cols-5">
        <div className="space-y-4 2xl:col-span-3">
          <Card title={t('emailX.designer.settings')}>
            <div className="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-3">
              <Field label={t('common.code')} required error={req(missing.code)}><Input value={meta.code} maxLength={80} onChange={(e) => setM({ code: e.target.value.toUpperCase() })} /></Field>
              <Field label={t('common.name')} required error={req(missing.name)}><Input value={meta.name} onChange={(e) => setM({ name: e.target.value })} /></Field>
              <Field label={t('automation.language')}><EnumSelect group="language" codes={Languages} placeholder={false} value={meta.language} onChange={(e) => setM({ language: e.target.value })} /></Field>
              <Field label={t('automation.purpose')}><EnumSelect group="purpose" codes={MessagePurposes} placeholder={false} value={meta.purpose} onChange={(e) => setM({ purpose: e.target.value })} /></Field>
              <Field label={t('automation.productLine')}><EnumSelect group="productLine" codes={ProductLines} value={meta.productLine} onChange={(e) => setM({ productLine: e.target.value })} /></Field>
              <div className="flex items-end pb-2"><Checkbox label={t('common.isActive')} checked={meta.isActive} onChange={(e) => setM({ isActive: e.target.checked })} /></div>
              <Field label={t('automation.subject')} required error={req(missing.subject)} className="sm:col-span-2 lg:col-span-3">
                <MergeText value={meta.subject} onChange={(v) => setM({ subject: v })} fields={fields} invalid={touched && missing.subject} />
              </Field>
              <Field label={t('emailX.designer.preheader')} hint={t('emailX.designer.preheaderHint')} className="sm:col-span-2 lg:col-span-3">
                <Input value={design.settings.preheader ?? ''} maxLength={200} onChange={(e) => edit({ ...design, settings: { ...design.settings, preheader: e.target.value || undefined } })} />
              </Field>
              <ColorInput label={t('emailX.designer.pageBackground')} value={design.settings.backgroundColor} onChange={(v) => edit({ ...design, settings: { ...design.settings, backgroundColor: v } })} />
              <ColorInput label={t('emailX.designer.linkColor')} value={design.settings.linkColor} onChange={(v) => edit({ ...design, settings: { ...design.settings, linkColor: v } })} />
              <Field label={t('emailX.designer.font')}>
                <Select value={design.settings.fontFamily ?? ''} onChange={(e) => edit({ ...design, settings: { ...design.settings, fontFamily: e.target.value || undefined } })}>
                  <option value="">Arial</option><option value="verdana">Verdana</option><option value="tahoma">Tahoma</option><option value="serif">Georgia</option>
                </Select>
              </Field>
            </div>
          </Card>
          <Card title={t('emailX.designer.blocks')}>
            <div className="space-y-3">
              {design.blocks.map((b, i) => (
                <div key={i} className="rounded-md border border-slate-200 p-3" data-block={b.type}>
                  <div className="mb-2 flex items-center justify-between">
                    <span className="text-sm font-semibold text-slate-700">{i + 1}. {t(`emailX.block.${b.type}`)}
                      {b.type === 'footer' && <span className="ml-2 text-xs font-normal text-slate-500">{t('emailX.designer.footerLocked')}</span>}</span>
                    {b.type !== 'footer' && (
                      <div className="flex gap-1">
                        <Button size="sm" variant="ghost" icon={<ArrowUp className="h-4 w-4" />} disabled={i === 0} onClick={() => edit(moveBlock(design, i, -1))} aria-label={t('emailX.designer.moveUp')} />
                        <Button size="sm" variant="ghost" icon={<ArrowDown className="h-4 w-4" />} onClick={() => edit(moveBlock(design, i, 1))} aria-label={t('emailX.designer.moveDown')} />
                        <Button size="sm" variant="ghost" icon={<Trash2 className="h-4 w-4 text-red-500" />} onClick={() => edit(removeBlock(design, i))} aria-label={t('common.delete')} />
                      </div>
                    )}
                  </div>
                  <BlockEditor block={b} lang={meta.language} fields={fields} errors={blockErrors.get(i) ?? []} onChange={(nb) => edit(updateBlock(design, i, nb))} />
                </div>
              ))}
            </div>
            <div className="mt-3 flex flex-wrap gap-2 border-t border-slate-100 pt-3">
              <span className="self-center text-xs text-slate-500">{t('emailX.designer.addBlock')}:</span>
              {BlockTypes.filter((x) => x !== 'footer' || !design.blocks.some((b) => b.type === 'footer')).map((bt) => (
                <Button key={bt} size="sm" variant="secondary" icon={<Plus className="h-3.5 w-3.5" />} onClick={() => edit(addBlock(design, bt, meta.language))}>{t(`emailX.block.${bt}`)}</Button>
              ))}
            </div>
          </Card>
        </div>
        <div className="space-y-4 2xl:col-span-2">
          <Card title={t('common.preview')} actions={
            <div className="flex gap-1">
              <Button size="sm" variant={view === 'html' && device === 'desktop' ? 'primary' : 'ghost'} icon={<Monitor className="h-4 w-4" />} onClick={() => { setView('html'); setDevice('desktop'); }}>{t('emailX.designer.desktop')}</Button>
              <Button size="sm" variant={view === 'html' && device === 'mobile' ? 'primary' : 'ghost'} icon={<Smartphone className="h-4 w-4" />} onClick={() => { setView('html'); setDevice('mobile'); }}>{t('emailX.designer.mobile')}</Button>
              <Button size="sm" variant={view === 'text' ? 'primary' : 'ghost'} onClick={() => setView('text')}>{t('emailX.designer.plainText')}</Button>
            </div>}>
            {meta.subject && <div className="mb-2 text-sm"><span className="text-slate-500">{t('automation.subject')}:</span> <span className="font-medium">{meta.subject}</span></div>}
            {preview.error && <p className="mb-2 rounded bg-amber-50 p-2 text-xs text-amber-800">{t('emailX.designer.previewInvalid')}</p>}
            {view === 'html' ? (
              <div className="flex justify-center overflow-x-auto rounded bg-slate-100 p-2">
                {/* Sandboxed: generated HTML never runs in the app origin. */}
                <iframe title={t('common.preview')} sandbox="" style={{ width: device === 'mobile' ? 375 : 640, height: 640 }} className="rounded border border-slate-200 bg-white"
                  srcDoc={preview.data?.html ?? ''} />
              </div>
            ) : <pre className="max-h-[640px] overflow-auto whitespace-pre-wrap rounded bg-slate-50 p-3 text-xs">{preview.data?.text ?? ''}</pre>}
          </Card>
          <AiPanel meta={meta} design={design} templateId={tplId} onApply={applyAi} />
        </div>
      </div>
      <Modal open={testOpen} onClose={() => setTestOpen(false)} title={t('emailX.designer.testSend')}
        footer={<><Button variant="secondary" onClick={() => setTestOpen(false)}>{t('common.close')}</Button>
          <Button icon={<Send className="h-4 w-4" />} disabled={!/^[^@\s]+@[^@\s]+\.[^@\s]+$/.test(recipient.trim())} loading={test.isPending} onClick={() => { setTestResult(null); test.mutate(); }}>{t('emailX.designer.send')}</Button></>}>
        <div className="space-y-3">
          <Field label={t('emailX.domains.testRecipient')} required><Input value={recipient} onChange={(e) => setRecipient(e.target.value)} /></Field>
          <p className="text-xs text-slate-500">{t('emailX.designer.testHint')}</p>
          {Object.keys(ctx).length > 0 && <pre className="max-h-40 overflow-auto rounded bg-slate-50 p-2 text-[11px]">{JSON.stringify(ctx, null, 2)}</pre>}
          {testResult && <p className={`rounded p-2 text-xs ${testResult.status === 'SENT' ? 'bg-emerald-50 text-emerald-800' : 'bg-red-50 text-red-700'}`}>
            {testResult.status === 'SENT' ? t('emailX.domains.testSent', { id: testResult.providerMessageId ?? '' }) : testResult.error ?? testResult.status}</p>}
        </div>
      </Modal>
    </div>
  );
}
