import { useEffect, useState } from 'react';
import { useParams } from 'react-router-dom';
import { RefreshCw, Save, ShieldAlert } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { ProductLines } from '@/lib/codes';
import { formatDateTime } from '@/lib/format';
import { useApiMutation, useApiQuery } from '@/lib/hooks';
import { IntegrationScopeCodes, LegacyCallbackEventCodes, invalidIps, isHttpsUrl, splitCsv } from '@/lib/integrationX';
import { Button } from '@/components/ui/Button';
import { Card, InfoGrid, PageHeader } from '@/components/ui/Card';
import { Checkbox, EnumSelect, Field, Input, Textarea, Toggle } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { QueryView } from '@/components/ui/states';
import { Tabs } from '@/components/ui/Tabs';
import { UserSelect } from '@/components/shared/pickers';
import { SecretRevealDialog } from '@/components/shared/SecretReveal';
import { ApiKeysPanel } from '@/components/integrationX/ApiKeysPanel';
import { CodeChecklist } from '@/components/integrationX/CodeChecklist';
import { OAuthPanel } from '@/components/securityX/OAuthPanel';
import { DeliveriesTable, SubscriptionsPanel } from '@/components/integrationX/SubscriptionsPanel';
import { RequestLogTable } from './LogPages';
import type { IntegrationApp } from './ApplicationsPage';

export default function ApplicationDetailPage() {
  const { id } = useParams();
  const appId = Number(id);
  const { t } = useTranslation();
  const q = useApiQuery<IntegrationApp>(['integration/applications', appId], `integration/applications/${appId}`);
  const [v, setV] = useState<IntegrationApp | null>(null);
  const [tab, setTab] = useState('settings');
  const [touched, setTouched] = useState(false);
  const [confirm, setConfirm] = useState(false);
  const [secret, setSecret] = useState<string | null>(null);
  useEffect(() => { if (q.data) setV(q.data); }, [q.data]);
  const save = useApiMutation({
    fn: (x: IntegrationApp) => api.put(`integration/applications/${appId}`, {
      name: x.name, website: x.website || null, productLine: x.productLine || null, requireSignature: x.requireSignature,
      ipAllowlist: splitCsv(x.ipAllowlist).join(',') || null, rateLimitPerMinute: Number(x.rateLimitPerMinute), callbackUrl: x.callbackUrl?.trim() || null,
      syncEnabled: x.syncEnabled, syncEvents: x.syncEvents ?? [], defaultOwnerUserId: x.defaultOwnerUserId ?? null, isActive: x.isActive,
      scopes: x.scopes ?? [], description: x.description?.trim() || null, rowVersion: x.rowVersion,
    }),
    invalidate: [['integration/applications']],
  });
  const rotateCallback = useApiMutation({
    fn: () => api.post<{ callbackSecret: string }>(`integration/applications/${appId}/rotate-callback-secret`),
    invalidate: [['integration/applications']], success: false,
    onSuccess: (r) => { setConfirm(false); setSecret(r.callbackSecret); },
  });
  const ipInvalid = invalidIps(v?.ipAllowlist).length > 0;
  const urlInvalid = !!v?.callbackUrl?.trim() && !isHttpsUrl(v.callbackUrl);
  const rate = Number(v?.rateLimitPerMinute);
  const rateInvalid = !(Number.isInteger(rate) && rate >= 1 && rate <= 6000);
  const nameInvalid = !v?.name?.trim();
  const scopesInvalid = (v?.scopes ?? []).length === 0;
  const invalid = ipInvalid || urlInvalid || rateInvalid || nameInvalid || scopesInvalid;
  return (
    <QueryView query={q}>
      {(app) => v && (
        <div>
          <PageHeader backTo="/integration/applications" title={app.name} subtitle={[app.code, app.website].filter(Boolean).join(' · ')}
            actions={<Button variant="secondary" icon={<RefreshCw className="h-4 w-4" />} onClick={() => setConfirm(true)}>{t('integration.rotateCallbackSecret')}</Button>} />
          <Tabs active={tab} onChange={setTab} tabs={[
            { key: 'settings', label: t('common.details') },
            { key: 'keys', label: t('integrationX.keys.title') },
            { key: 'oauth', label: t('securityX.oauth.title') },
            { key: 'subscriptions', label: t('integrationX.subscriptions.title') },
            { key: 'deliveries', label: t('integrationX.deliveries.title') },
            { key: 'requests', label: t('integration.requests') },
          ]} />
          {tab === 'settings' && (
            <div className="grid grid-cols-1 gap-4 xl:grid-cols-3">
              <Card className="xl:col-span-2" title={t('common.details')} actions={<Button size="sm" icon={<Save className="h-4 w-4" />} loading={save.isPending} onClick={() => { setTouched(true); if (!invalid) save.mutate(v); }}>{t('common.save')}</Button>}>
                <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
                  <Field label={t('common.name')} required error={touched && nameInvalid ? t('validation.required') : undefined}><Input value={v.name} onChange={(e) => setV({ ...v, name: e.target.value })} /></Field>
                  <Field label={t('integration.website')}><Input value={v.website ?? ''} onChange={(e) => setV({ ...v, website: e.target.value })} /></Field>
                  <Field label={t('integration.productLine')}><EnumSelect group="productLine" codes={ProductLines} value={v.productLine ?? ''} onChange={(e) => setV({ ...v, productLine: e.target.value })} /></Field>
                  <Field label={t('integration.defaultOwner')}><UserSelect value={v.defaultOwnerUserId} onChange={(x) => setV({ ...v, defaultOwnerUserId: x })} /></Field>
                  <Field label={t('integrationX.description')} className="sm:col-span-2"><Textarea value={v.description ?? ''} maxLength={1000} onChange={(e) => setV({ ...v, description: e.target.value })} /></Field>
                  <Field label={t('integrationX.scopesLabel')} required className="sm:col-span-2" error={touched && scopesInvalid ? t('validation.required') : undefined}>
                    <CodeChecklist kind="scopes" codes={IntegrationScopeCodes} value={v.scopes ?? []} onChange={(scopes) => setV({ ...v, scopes })} />
                  </Field>
                  <Field label={t('integration.ipAllowlist')} className="sm:col-span-2" error={touched && ipInvalid ? t('validation.invalid') : undefined}><Input value={v.ipAllowlist ?? ''} onChange={(e) => setV({ ...v, ipAllowlist: e.target.value })} /></Field>
                  <Field label={t('integration.rateLimit')} error={touched && rateInvalid ? t('validation.range', { min: 1, max: 6000 }) : undefined}><Input type="number" min={1} max={6000} value={v.rateLimitPerMinute} onChange={(e) => setV({ ...v, rateLimitPerMinute: Number(e.target.value) })} /></Field>
                  <div className="flex flex-wrap items-end gap-6 pb-2">
                    <Checkbox label={t('integration.requireSignature')} checked={v.requireSignature} onChange={(e) => setV({ ...v, requireSignature: e.target.checked })} />
                    <Checkbox label={t('common.isActive')} checked={v.isActive} onChange={(e) => setV({ ...v, isActive: e.target.checked })} />
                  </div>
                  <div className="border-t border-slate-200 pt-3 sm:col-span-2">
                    <div className="mb-2 text-sm font-medium text-slate-700">{t('integrationX.legacyCallback')}</div>
                    <p className="mb-3 text-xs text-slate-500">{t('integrationX.legacyCallbackHint')}</p>
                    <div className="grid grid-cols-1 gap-3">
                      <Field label={t('integration.callbackUrl')} error={touched && urlInvalid ? t('validation.https') : undefined}><Input value={v.callbackUrl ?? ''} placeholder="https://" onChange={(e) => setV({ ...v, callbackUrl: e.target.value })} /></Field>
                      <Toggle checked={v.syncEnabled} onChange={(x) => setV({ ...v, syncEnabled: x })} label={t('integration.syncEnabled')} />
                      <Field label={t('integrationX.callbackEvents')} hint={t('integrationX.callbackEventsHint')}>
                        <CodeChecklist kind="events" codes={LegacyCallbackEventCodes} value={v.syncEvents ?? []} onChange={(syncEvents) => setV({ ...v, syncEvents })} disabled={!v.syncEnabled} />
                      </Field>
                    </div>
                  </div>
                </div>
              </Card>
              <Card title={t('integration.application')}>
                <InfoGrid cols={1} items={[
                  { label: t('integration.keyPrefix'), value: app.apiKeyPrefix ? <code>{app.apiKeyPrefix}…</code> : t('common.notConfigured') },
                  { label: t('integration.keyRotatedAt'), value: formatDateTime(app.keyRotatedAt) },
                  { label: t('integration.lastRequestAt'), value: formatDateTime(app.lastRequestAt) },
                  { label: t('integration.callbackSecret'), value: app.hasCallbackSecret ? t('integrationX.configured') : t('common.notConfigured') },
                ]} />
              </Card>
            </div>
          )}
          {tab === 'keys' && <ApiKeysPanel applicationId={appId} />}
          {tab === 'oauth' && <OAuthPanel applicationId={appId} />}
          {tab === 'subscriptions' && <SubscriptionsPanel applicationId={appId} />}
          {tab === 'deliveries' && <Card bodyClassName="p-0"><DeliveriesTable applicationId={appId} /></Card>}
          {tab === 'requests' && <Card bodyClassName="p-0"><RequestLogTable applicationId={appId} /></Card>}
          <Modal open={confirm} onClose={() => setConfirm(false)} title={t('integration.rotateCallbackSecret')}
            footer={<><Button variant="secondary" onClick={() => setConfirm(false)}>{t('common.cancel')}</Button><Button variant="danger" loading={rotateCallback.isPending} onClick={() => rotateCallback.mutate()}>{t('integration.confirmRotate')}</Button></>}>
            <div className="flex gap-2 text-sm text-slate-700"><ShieldAlert className="h-5 w-5 shrink-0 text-red-600" />{t('integrationX.callbackRotateWarning')}</div>
          </Modal>
          <SecretRevealDialog open={!!secret} onClose={() => setSecret(null)} title={t('integration.rotateCallbackSecret')}
            secrets={secret ? [{ label: t('integration.callbackSecret'), value: secret }] : []} />
        </div>
      )}
    </QueryView>
  );
}
