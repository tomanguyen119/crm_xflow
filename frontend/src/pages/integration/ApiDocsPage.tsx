import { useTranslation } from 'react-i18next';
import { useApiQuery } from '@/lib/hooks';
import { tx } from '@/lib/i18n-helpers';
import { codeKey, methodTone, type CatalogEndpoint, type IntegrationCatalog } from '@/lib/integrationX';
import { Badge } from '@/components/ui/Badge';
import { Card, PageHeader } from '@/components/ui/Card';
import { QueryView } from '@/components/ui/states';

function Endpoints({ rows }: { rows: CatalogEndpoint[] }) {
  return (
    <ul className="divide-y divide-slate-100">
      {rows.map((e) => (
        <li key={`${e.method} ${e.path}`} className="flex flex-wrap items-center gap-2 py-1.5 text-sm">
          <Badge tone={methodTone(e.method)}>{e.method}</Badge>
          <code className="text-xs text-slate-800">{e.path}</code>
          <span className="text-slate-500">{e.description}</span>
        </li>
      ))}
    </ul>
  );
}

function HeaderTable({ rows }: { rows: { name: string; required: boolean; description: string }[] }) {
  const { t } = useTranslation();
  return (
    <table className="w-full text-sm">
      <tbody className="divide-y divide-slate-100">
        {rows.map((h) => (
          <tr key={h.name}>
            <td className="py-1.5 pr-3 align-top"><code className="text-xs">{h.name}</code></td>
            <td className="py-1.5 pr-3 align-top text-xs">{h.required ? <Badge tone="warning">{t('integrationX.docs.required')}</Badge> : <Badge>{t('integrationX.docs.optional')}</Badge>}</td>
            <td className="py-1.5 text-slate-600">{h.description}</td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}

const PAYLOAD_FIELDS = ['eventId', 'event', 'occurredAt', 'application', 'externalRef', 'leadCode', 'customerCode', 'productLine', 'status', 'statusLabel', 'data'];

/** In-app documentation for website / partner integrators, generated from the server catalogue (scopes, endpoints, events). */
export default function ApiDocsPage() {
  const { t } = useTranslation();
  const q = useApiQuery<IntegrationCatalog>(['integration/catalog'], 'integration/catalog');
  return (
    <div>
      <PageHeader title={t('integrationX.docs.title')} subtitle={t('integrationX.docs.subtitle')} />
      <QueryView query={q}>
        {(c) => (
          <div className="space-y-4">
            <Card title={t('integrationX.docs.auth')}>
              <div className="space-y-3 text-sm text-slate-700">
                <p>{t('integrationX.docs.authIntro', { base: c.basePath, skew: c.signing.clockSkewSeconds, max: Math.round(c.maxBodyBytes / 1024) })}</p>
                <div><div className="mb-1 text-xs font-medium text-slate-500">{t('integrationX.docs.stringToSign')}</div><pre className="overflow-x-auto rounded-md bg-slate-900 p-3 text-xs text-slate-100">{c.signing.stringToSign}{'\n'}{c.signing.signature}</pre></div>
                <div><div className="mb-1 text-xs font-medium text-slate-500">{t('integrationX.docs.requestHeaders')}</div><HeaderTable rows={c.signing.requestHeaders} /></div>
              </div>
            </Card>
            <Card title={t('integrationX.docs.scopes')}>
              <div className="space-y-4">
                {c.scopes.map((s) => (
                  <section key={s.code}>
                    <div className="flex flex-wrap items-center gap-2"><code className="rounded bg-brand-50 px-1.5 py-0.5 text-xs font-semibold text-brand-800">{s.code}</code>
                      <span className="font-medium text-slate-800">{tx(`integrationX.scopes.${codeKey(s.code)}`, { defaultValue: s.label })}</span></div>
                    <p className="mb-1 text-xs text-slate-500">{s.description}</p>
                    <Endpoints rows={s.endpoints} />
                  </section>
                ))}
                <section>
                  <div className="font-medium text-slate-800">{t('integrationX.docs.noScope')}</div>
                  <Endpoints rows={c.endpoints.filter((e) => !e.scope)} />
                </section>
              </div>
            </Card>
            <Card title={t('integrationX.docs.outbound')}>
              <div className="space-y-3 text-sm text-slate-700">
                <p>{t('integrationX.docs.outboundIntro', { attempts: c.retry.maxAttempts, backoff: c.retry.backoffSeconds.map((s) => (s >= 3600 ? `${s / 3600}h` : `${s / 60}m`)).join(', ') })}</p>
                <div><div className="mb-1 text-xs font-medium text-slate-500">{t('integrationX.docs.callbackHeaders')}</div><HeaderTable rows={c.signing.callbackHeaders} /></div>
                <div><div className="mb-1 text-xs font-medium text-slate-500">{t('integrationX.docs.payloadFields')}</div>
                  <div className="flex flex-wrap gap-1">{PAYLOAD_FIELDS.map((f) => <code key={f} className="rounded bg-slate-100 px-1.5 py-0.5 text-xs">{f}</code>)}</div></div>
                <table className="w-full text-sm">
                  <thead><tr className="text-left text-xs text-slate-500"><th className="py-1 pr-3">{t('integration.eventType')}</th><th className="py-1">{t('integrationX.docs.statuses')}</th></tr></thead>
                  <tbody className="divide-y divide-slate-100">
                    {c.outboundEvents.map((e) => (
                      <tr key={e.code}>
                        <td className="py-1.5 pr-3 align-top"><code className="text-xs">{e.code}</code><div className="text-xs text-slate-500">{tx(`integrationX.events.${codeKey(e.code)}`, { defaultValue: e.label })}</div></td>
                        <td className="py-1.5"><div className="flex flex-wrap gap-1">{e.statuses.map((s) => <span key={s.code} title={s.label}><Badge>{s.code}</Badge></span>)}</div></td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </Card>
            <div className="grid grid-cols-1 gap-4 lg:grid-cols-2">
              <Card title={t('integrationX.docs.inbound')}>
                <ul className="space-y-1 text-sm">{c.inboundEvents.map((e) => <li key={e.code}><code className="text-xs">{e.code}</code> <span className="text-slate-500">— {e.label}</span></li>)}</ul>
              </Card>
              <Card title={t('integrationX.docs.errors')}>
                <ul className="grid grid-cols-1 gap-1 text-sm sm:grid-cols-2">{c.errors.map((e) => <li key={`${e.status}-${e.code}`}><Badge tone={e.status >= 500 ? 'danger' : e.status === 429 ? 'warning' : 'neutral'}>{e.status}</Badge> <code className="text-xs">{e.code}</code></li>)}</ul>
              </Card>
            </div>
            <p className="text-xs text-slate-500">{t('integrationX.docs.openApi')}</p>
          </div>
        )}
      </QueryView>
    </div>
  );
}
