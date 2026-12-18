import { useEffect, useState } from 'react';
import { Plus, Trash2 } from 'lucide-react';
import { useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { api, ApiError } from '@/lib/api';
import { CAMPAIGN_CODE_RE, evenSplit, nextVariantKey, splitTotal, validateLinks, validateVariants } from '@/lib/campaigns';
import { CampaignChannels, Languages } from '@/lib/codes';
import { useApiMutation } from '@/lib/hooks';
import { enumLabel, tx } from '@/lib/i18n-helpers';
import type { Campaign, CampaignLink, CampaignVariant, SegmentItem } from '@/types/marketing';
import { Button } from '@/components/ui/Button';
import { Checkbox, EnumSelect, Field, Input, Textarea, Toggle } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { RemoteSelect } from '@/components/shared/RemoteSelect';
import { UserSelect } from '@/components/shared/pickers';

interface Template { id: number; code: string; name: string; channel: string; purpose: string; language: string; isActive: boolean }

const blank = { name: '', code: '', objective: '', channel: 'EMAIL', templateId: null as number | null, language: 'vi', segmentId: null as number | null,
  throttlePerMinute: '60', budget: '', actualCost: '', currency: 'VND', ownerUserId: null as number | null, autoTracking: true };

/** Create or edit (DRAFT only) a marketing campaign. */
export function CampaignFormDialog({ open, onClose, campaign }: { open: boolean; onClose: () => void; campaign?: Campaign | null }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const [v, setV] = useState(blank);
  const [variants, setVariants] = useState<CampaignVariant[]>([]);
  const [links, setLinks] = useState<CampaignLink[]>([]);
  const [touched, setTouched] = useState(false);
  const [serverErrors, setServerErrors] = useState<Record<string, string>>({});
  useEffect(() => {
    if (!open) return;
    setTouched(false);
    setServerErrors({});
    if (campaign) {
      setV({ name: campaign.name, code: campaign.code, objective: campaign.objective ?? '', channel: campaign.channel, templateId: campaign.templateId, language: campaign.language ?? 'vi',
        segmentId: campaign.segmentId ?? null, throttlePerMinute: String(campaign.throttlePerMinute ?? 60), budget: campaign.budget?.toString() ?? '',
        actualCost: campaign.actualCost?.toString() ?? '', currency: campaign.currency ?? 'VND', ownerUserId: campaign.ownerUserId ?? null,
        autoTracking: campaign.autoTracking ?? true });
      setVariants(campaign.variants.map((x) => ({ ...x })));
      setLinks(campaign.links.map((l) => ({ key: l.key, url: l.url, appendUtm: l.appendUtm })));
    } else { setV(blank); setVariants([]); setLinks([]); }
  }, [open, campaign]);

  const throttle = Number(v.throttlePerMinute);
  const errs = {
    name: !v.name.trim() ? t('validation.required') : undefined,
    code: v.code.trim() && !CAMPAIGN_CODE_RE.test(v.code.trim()) ? t('marketing.keyFormat') : undefined,
    templateId: !v.templateId ? t('validation.required') : undefined,
    throttle: !(Number.isInteger(throttle) && throttle >= 1 && throttle <= 10000) ? t('validation.range', { min: 1, max: 10000 }) : undefined,
    budget: v.budget && !(Number(v.budget) >= 0) ? t('validation.invalid') : undefined,
    currency: !/^[A-Z]{3}$/.test(v.currency) ? t('validation.invalid') : undefined,
  };
  const variantErr = validateVariants(v.channel, variants);
  const linkErrs = validateLinks(links);
  const invalid = Object.values(errs).some(Boolean) || !!variantErr || linkErrs.length > 0;

  const save = useApiMutation({
    fn: () => {
      const body = { name: v.name.trim(), code: v.code.trim() || null, objective: v.objective || null, channel: v.channel, templateId: v.templateId, language: v.language,
        segmentId: v.segmentId, throttlePerMinute: throttle, budget: v.budget ? Number(v.budget) : null, actualCost: v.actualCost ? Number(v.actualCost) : null,
        currency: v.currency, ownerUserId: v.ownerUserId, autoTracking: v.channel === 'EMAIL' ? v.autoTracking : null,
        variants: v.channel === 'EMAIL' ? variants.map((x) => ({ key: x.key.trim().toUpperCase(), subject: x.subject.trim(), splitPercent: Number(x.splitPercent) })) : [],
        links: links.map((l) => ({ key: l.key.trim(), url: l.url.trim(), appendUtm: l.appendUtm })) };
      return campaign ? api.put(`marketing/campaigns/${campaign.id}`, { ...body, rowVersion: campaign.rowVersion }) : api.post<{ id: number }>('marketing/campaigns', body);
    },
    invalidate: [['marketing/campaigns'], ['marketing', 'campaigns']],
    onSuccess: (r) => { onClose(); const id = (r as { id?: number } | undefined)?.id; if (!campaign && id) navigate(`/marketing/campaigns/${id}`); },
    onError: (e) => {
      if (e instanceof ApiError && e.errors) setServerErrors(Object.fromEntries(Object.entries(e.errors).map(([k, m]) => [k.charAt(0).toLowerCase() + k.slice(1), m.join(' ')])));
      return false;
    },
  });

  const setChannel = (channel: string) => { setV({ ...v, channel, templateId: null }); if (channel !== 'EMAIL') setVariants([]); };
  const rebalance = (list: CampaignVariant[]) => { const s = evenSplit(list.length); return list.map((x, i) => ({ ...x, splitPercent: s[i] })); };
  const se = (k: string) => serverErrors[k];
  const show = (msg?: string) => (touched ? msg : undefined);

  return (
    <Modal open={open} onClose={onClose} size="xl" title={campaign ? t('marketing.editCampaign') : t('marketing.createCampaign')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={save.isPending} onClick={() => { setTouched(true); if (!invalid) save.mutate(); }}>{t('common.save')}</Button></>}>
      <div className="grid grid-cols-1 gap-3 md:grid-cols-3">
        <Field label={t('marketing.name')} required className="md:col-span-2" error={show(errs.name) ?? se('name')}><Input value={v.name} onChange={(e) => setV({ ...v, name: e.target.value })} /></Field>
        <Field label={t('marketing.code')} hint={t('marketing.codeHint')} error={errs.code ?? se('code')}><Input value={v.code} onChange={(e) => setV({ ...v, code: e.target.value })} /></Field>
        <Field label={t('marketing.channel')} required hint={t('marketing.zaloRefused')} error={se('channel')}>
          <EnumSelect group="channel" codes={CampaignChannels} placeholder={false} value={v.channel} onChange={(e) => setChannel(e.target.value)} />
        </Field>
        <Field label={t('marketing.template')} required className="md:col-span-2" error={show(errs.templateId) ?? se('templateId')}>
          <RemoteSelect<Template> key={v.channel} path="message-templates" value={v.templateId} extraQuery={{ channel: v.channel }} onChange={(id) => setV({ ...v, templateId: id })}
            getLabel={(x) => `${x.name} (${x.code} · ${enumLabel('language', x.language)})`} initialLabel={campaign && campaign.templateId === v.templateId ? campaign.template.name : undefined} />
        </Field>
        <Field label={t('marketing.segment')} className="md:col-span-2" error={se('segmentId')}>
          <RemoteSelect<SegmentItem> path="marketing/segments" value={v.segmentId} onChange={(id) => setV({ ...v, segmentId: id })} getLabel={(s) => s.name}
            initialLabel={campaign?.segment && campaign.segment.id === v.segmentId ? campaign.segment.name : undefined} lookupById={false} />
        </Field>
        <Field label={t('marketing.language')}><EnumSelect group="language" codes={Languages} placeholder={false} value={v.language} onChange={(e) => setV({ ...v, language: e.target.value })} /></Field>
        <Field label={t('marketing.throttle')} error={errs.throttle ?? se('throttlePerMinute')}><Input type="number" min={1} max={10000} value={v.throttlePerMinute} onChange={(e) => setV({ ...v, throttlePerMinute: e.target.value })} /></Field>
        <Field label={t('marketing.budget')} error={errs.budget ?? se('budget')}><Input type="number" min={0} value={v.budget} onChange={(e) => setV({ ...v, budget: e.target.value })} /></Field>
        <Field label={t('marketing.currency')} error={errs.currency ?? se('currency')}><Input maxLength={3} value={v.currency} onChange={(e) => setV({ ...v, currency: e.target.value.toUpperCase() })} /></Field>
        <Field label={t('marketing.owner')}><UserSelect value={v.ownerUserId} onChange={(id) => setV({ ...v, ownerUserId: id })} /></Field>
        <Field label={t('marketing.objective')} className="md:col-span-3"><Textarea rows={2} value={v.objective} onChange={(e) => setV({ ...v, objective: e.target.value })} /></Field>
      </div>

      {v.channel === 'EMAIL' && (
        <section className="mt-5 rounded-lg border border-slate-200 bg-slate-50 p-3" data-testid="auto-tracking">
          <Toggle checked={v.autoTracking} onChange={(autoTracking) => setV({ ...v, autoTracking })} label={<span className="font-medium">{t('marketing.autoTracking')}</span>} />
          <p className="mt-1 text-xs text-slate-600">{t('marketing.autoTrackingHint')}</p>
          {se('autoTracking') && <p className="mt-1 text-xs text-red-600">{se('autoTracking')}</p>}
        </section>
      )}

      {v.channel === 'EMAIL' && (
        <section className="mt-5">
          <div className="mb-2 flex items-center gap-2">
            <h3 className="text-sm font-semibold text-slate-800">{t('marketing.variants')}</h3>
            <span className="text-xs text-slate-500">{variants.length > 0 && `${splitTotal(variants)}%`}</span>
            <Button className="ml-auto" size="sm" variant="secondary" icon={<Plus className="h-4 w-4" />} disabled={variants.length >= 5}
              onClick={() => {
                const list = variants.length === 0 ? [{ key: 'A', subject: '', splitPercent: 50 }, { key: 'B', subject: '', splitPercent: 50 }] : [...variants, { key: nextVariantKey(variants), subject: '', splitPercent: 0 }];
                setVariants(rebalance(list));
              }}>{t('marketing.addVariant')}</Button>
          </div>
          {variants.map((x, i) => (
            <div key={i} className="mb-2 grid grid-cols-[5rem_1fr_6rem_auto] gap-2">
              <Input aria-label={t('marketing.variantKey')} value={x.key} maxLength={10} onChange={(e) => setVariants(variants.map((y, j) => (j === i ? { ...y, key: e.target.value.toUpperCase() } : y)))} />
              <Input aria-label={t('marketing.subject')} placeholder={t('marketing.subject')} value={x.subject} onChange={(e) => setVariants(variants.map((y, j) => (j === i ? { ...y, subject: e.target.value } : y)))} />
              <Input aria-label={t('marketing.split')} type="number" min={1} max={99} value={x.splitPercent} onChange={(e) => setVariants(variants.map((y, j) => (j === i ? { ...y, splitPercent: Number(e.target.value) } : y)))} />
              <Button size="sm" variant="ghost" icon={<Trash2 className="h-4 w-4 text-red-500" />} aria-label={t('common.delete')}
                onClick={() => { const rest = variants.filter((_, j) => j !== i); setVariants(rest.length < 2 ? [] : rebalance(rest)); }} />
            </div>
          ))}
          {variantErr && (touched || variants.length > 0) && <p className="text-xs text-red-600">{tx(variantErr.key, variantErr.params)}</p>}
          {se('variants') && <p className="text-xs text-red-600">{se('variants')}</p>}
        </section>
      )}

      <section className="mt-5">
        <div className="mb-2 flex items-center gap-2">
          <h3 className="text-sm font-semibold text-slate-800">{t('marketing.links')}</h3>
          <span className="text-xs text-slate-500">{t('marketing.linkHint', { placeholder: '{{link.<key>}}' })}</span>
          <Button className="ml-auto" size="sm" variant="secondary" icon={<Plus className="h-4 w-4" />} onClick={() => setLinks([...links, { key: '', url: 'https://', appendUtm: true }])}>{t('marketing.addLink')}</Button>
        </div>
        {links.map((l, i) => {
          const err = linkErrs.find((x) => x.index === i);
          return (
            <div key={i} className="mb-2">
              <div className="grid grid-cols-[9rem_1fr_auto_auto] items-center gap-2">
                <Input aria-label={t('marketing.linkKey')} placeholder={t('marketing.linkKey')} value={l.key} onChange={(e) => setLinks(links.map((y, j) => (j === i ? { ...y, key: e.target.value } : y)))} />
                <Input aria-label={t('marketing.url')} value={l.url} onChange={(e) => setLinks(links.map((y, j) => (j === i ? { ...y, url: e.target.value } : y)))} />
                <Checkbox label={t('marketing.appendUtm')} checked={l.appendUtm} onChange={(e) => setLinks(links.map((y, j) => (j === i ? { ...y, appendUtm: e.target.checked } : y)))} />
                <Button size="sm" variant="ghost" icon={<Trash2 className="h-4 w-4 text-red-500" />} aria-label={t('common.delete')} onClick={() => setLinks(links.filter((_, j) => j !== i))} />
              </div>
              {err && (touched || l.key) && <p className="mt-0.5 text-xs text-red-600">{tx(err.key)}</p>}
            </div>
          );
        })}
        {se('links') && <p className="text-xs text-red-600">{se('links')}</p>}
      </section>
    </Modal>
  );
}
