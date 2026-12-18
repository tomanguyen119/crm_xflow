import { useEffect, useState } from 'react';
import { useParams } from 'react-router-dom';
import { KeyRound, RefreshCw, Save, ShieldAlert } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { ProductLines } from '@/lib/codes';
import { formatDateTime } from '@/lib/format';
import { useApiMutation, useApiQuery } from '@/lib/hooks';
import { Button } from '@/components/ui/Button';
import { Card, InfoGrid, PageHeader } from '@/components/ui/Card';
import { Checkbox, EnumSelect, Field, Input, Toggle } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { QueryView } from '@/components/ui/states';
import { UserSelect } from '@/components/shared/pickers';
import { SecretRevealDialog } from '@/components/shared/SecretReveal';
import { RequestLogTable } from './LogPages';
import type { IntegrationApp } from './ApplicationsPage';

const IP_RE = /^[0-9a-fA-F:.]+(\/\d{1,3})?$/;

export default function ApplicationDetailPage() {
  const { id } = useParams();
  const appId = Number(id);
  const { t } = useTranslation();
  const q = useApiQuery<IntegrationApp>(['integration/applications', appId], `integration/applications/${appId}`);
  const [v, setV] = useState<IntegrationApp | null>(null);
  const [touched, setTouched] = useState(false);
  const [confirm, setConfirm] = useState<null | 'key' | 'callback'>(null);
  const [secrets, setSecrets] = useState<{ label: string; value: string }[] | null>(null);
  useEffect(() => { if (q.data) setV(q.data); }, [q.data]);
  const save = useApiMutation({
    fn: (x: IntegrationApp) => api.put(`integration/applications/${appId}`, {
      name: x.name, website: x.website || null, productLine: x.productLine || null, requireSignature: x.requireSignature, ipAllowlist: x.ipAllowlist?.trim() || null,
      rateLimitPerMinute: Number(x.rateLimitPerMinute), callbackUrl: x.callbackUrl?.trim() || null, syncEnabled: x.syncEnabled, syncEventsCsv: x.syncEventsCsv?.trim() || null,
      defaultOwnerUserId: x.defaultOwnerUserId ?? null, isActive: x.isActive, rowVersion: x.rowVersion,
    }),
    invalidate: [['integration/applications']],
  });
  const rotate = useApiMutation({
    fn: (kind: 'key' | 'callback') => api.post<{ apiKey?: string; hmacSecret?: string; callbackSecret?: string }>(`integration/applications/${appId}/${kind === 'key' ? 'rotate-key' : 'rotate-callback-secret'}`),
    invalidate: [['integration/applications']],
    success: false,
    onSuccess: (r) => {
      setConfirm(null);
      setSecrets([
        ...(r.apiKey ? [{ label: t('integration.apiKey'), value: r.apiKey }] : []),
        ...(r.hmacSecret ? [{ label: t('integration.hmacSecret'), value: r.hmacSecret }] : []),
        ...(r.callbackSecret ? [{ label: t('integration.callbackSecret'), value: r.callbackSecret }] : []),
      ]);
    },
  });
  const ips = (v?.ipAllowlist ?? '').split(',').map((s) => s.trim()).filter(Boolean);
  const ipInvalid = ips.some((ip) => !IP_RE.test(ip));
  const urlInvalid = !!v?.callbackUrl?.trim() && !/^https:\/\/\S+$/i.test(v.callbackUrl.trim());
  const rateInvalid = !(Number(v?.rateLimitPerMinute) > 0);
  const nameInvalid = !v?.name?.trim();
  const invalid = ipInvalid || urlInvalid || rateInvalid || nameInvalid;
  return (
    <QueryView query={q}>
      {(app) => v && (
        <div>
          <PageHeader backTo="/integration/applications" title={app.name} subtitle={app.code}
            actions={<>
              <Button variant="secondary" icon={<RefreshCw className="h-4 w-4" />} onClick={() => setConfirm('callback')}>{t('integration.rotateCallbackSecret')}</Button>
              <Button variant="danger" icon={<KeyRound className="h-4 w-4" />} onClick={() => setConfirm('key')}>{t('integration.rotateKey')}</Button>
            </>} />
          <div className="grid grid-cols-1 gap-4 xl:grid-cols-3">
            <Card className="xl:col-span-2" title={t('common.details')} actions={<Button size="sm" icon={<Save className="h-4 w-4" />} loading={save.isPending} onClick={() => { setTouched(true); if (!invalid) save.mutate(v); }}>{t('common.save')}</Button>}>
              <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
                <Field label={t('common.name')} required error={touched && nameInvalid ? t('validation.required') : undefined}><Input value={v.name} onChange={(e) => setV({ ...v, name: e.target.value })} /></Field>
                <Field label={t('integration.website')}><Input value={v.website ?? ''} onChange={(e) => setV({ ...v, website: e.target.value })} /></Field>
                <Field label={t('integration.productLine')}><EnumSelect group="productLine" codes={ProductLines} value={v.productLine ?? ''} onChange={(e) => setV({ ...v, productLine: e.target.value })} /></Field>
                <Field label={t('integration.defaultOwner')}><UserSelect value={v.defaultOwnerUserId} onChange={(x) => setV({ ...v, defaultOwnerUserId: x })} /></Field>
                <Field label={t('integration.callbackUrl')} className="sm:col-span-2" error={touched && urlInvalid ? t('validation.https') : undefined}><Input value={v.callbackUrl ?? ''} placeholder="https://" onChange={(e) => setV({ ...v, callbackUrl: e.target.value })} /></Field>
                <Field label={t('integration.ipAllowlist')} className="sm:col-span-2" error={touched && ipInvalid ? t('validation.invalid') : undefined}><Input value={v.ipAllowlist ?? ''} onChange={(e) => setV({ ...v, ipAllowlist: e.target.value })} /></Field>
                <Field label={t('integration.rateLimit')} error={touched && rateInvalid ? t('validation.min', { min: 1 }) : undefined}><Input type="number" min={1} value={v.rateLimitPerMinute} onChange={(e) => setV({ ...v, rateLimitPerMinute: Number(e.target.value) })} /></Field>
                <Field label={t('integration.syncEvents')}><Input value={v.syncEventsCsv ?? ''} onChange={(e) => setV({ ...v, syncEventsCsv: e.target.value })} /></Field>
                <div className="flex flex-wrap gap-6 sm:col-span-2">
                  <Toggle checked={v.syncEnabled} onChange={(x) => setV({ ...v, syncEnabled: x })} label={t('integration.syncEnabled')} />
                  <Checkbox label={t('integration.requireSignature')} checked={v.requireSignature} onChange={(e) => setV({ ...v, requireSignature: e.target.checked })} />
                  <Checkbox label={t('common.isActive')} checked={v.isActive} onChange={(e) => setV({ ...v, isActive: e.target.checked })} />
                </div>
              </div>
            </Card>
            <Card title={t('integration.application')}>
              <InfoGrid cols={1} items={[
                { label: t('integration.keyPrefix'), value: app.apiKeyPrefix ? <code>{app.apiKeyPrefix}…</code> : t('common.notConfigured') },
                { label: t('integration.keyRotatedAt'), value: formatDateTime(app.keyRotatedAt) },
                { label: t('integration.lastRequestAt'), value: formatDateTime(app.lastRequestAt) },
              ]} />
            </Card>
          </div>
          <Card className="mt-4" title={t('integration.requests')} bodyClassName="p-0"><RequestLogTable applicationId={appId} /></Card>
          <Modal open={!!confirm} onClose={() => setConfirm(null)} title={confirm === 'key' ? t('integration.rotateKey') : t('integration.rotateCallbackSecret')}
            footer={<><Button variant="secondary" onClick={() => setConfirm(null)}>{t('common.cancel')}</Button><Button variant="danger" loading={rotate.isPending} onClick={() => confirm && rotate.mutate(confirm)}>{t('integration.confirmRotate')}</Button></>}>
            <div className="flex gap-2 text-sm text-slate-700"><ShieldAlert className="h-5 w-5 shrink-0 text-red-600" />{t('integration.rotateWarning')}</div>
          </Modal>
          <SecretRevealDialog open={!!secrets} onClose={() => setSecrets(null)} title={t('integration.rotateKey')} secrets={secrets ?? []} />
        </div>
      )}
    </QueryView>
  );
}
