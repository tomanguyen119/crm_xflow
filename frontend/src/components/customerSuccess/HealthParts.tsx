import { RefreshCw } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { formatDateTime, formatMoney, formatNumber } from '@/lib/format';
import { useApiMutation } from '@/lib/hooks';
import { P } from '@/lib/permissions';
import type { CustomerHealth, HealthBand, HealthFactor } from '@/types/customerSuccess';
import { Badge, type Tone } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { Card } from '@/components/ui/Card';

export const bandTone = (band: HealthBand | null | undefined): Tone =>
  band === 'CRITICAL' ? 'danger' : band === 'AT_RISK' ? 'warning' : band === 'HEALTHY' ? 'success' : 'neutral';

export function HealthBadge({ band, score }: { band: HealthBand | null | undefined; score?: number | null }) {
  const { t } = useTranslation();
  if (!band) return <span className="text-slate-400">—</span>;
  return (
    <Badge tone={bandTone(band)}>
      {score !== undefined && score !== null ? `${score} · ` : ''}{t(`customerSuccess.band.${band}`)}
    </Badge>
  );
}

/** Observed value of a factor in words (money, days, counts, CSAT). */
export function useFactorValue() {
  const { t } = useTranslation();
  return (f: HealthFactor): string => {
    if (f.value === null || f.value === undefined) return '—';
    switch (f.code) {
      case 'OVERDUE_DEBT': return formatMoney(f.value);
      case 'INACTIVITY': return t('customerSuccess.days', { count: f.value });
      case 'LOW_CSAT': return `${formatNumber(f.value)} / 5`;
      case 'LOW_USAGE': return `${formatNumber(f.value)}%`;
      default: return formatNumber(f.value);
    }
  };
}

/** Every factor with its weight, the points it deducted and the observed value; contributing factors first. */
export function FactorTable({ factors }: { factors: HealthFactor[] }) {
  const { t } = useTranslation();
  const value = useFactorValue();
  if (factors.every((f) => f.penalty === 0)) return <p className="text-sm text-slate-500">{t('customerSuccess.noFactors')}</p>;
  return (
    <table className="min-w-full text-sm" aria-label={t('customerSuccess.factors')}>
      <thead>
        <tr className="text-left text-xs uppercase tracking-wide text-slate-500">
          <th className="py-1 pr-3 font-semibold">{t('customerSuccess.factorCol')}</th>
          <th className="py-1 pr-3 text-right font-semibold">{t('customerSuccess.penalty')}</th>
          <th className="py-1 pr-3 text-right font-semibold">{t('customerSuccess.weight')}</th>
          <th className="py-1 text-right font-semibold">{t('customerSuccess.observed')}</th>
        </tr>
      </thead>
      <tbody>
        {factors.map((f) => (
          <tr key={f.code} data-testid={`factor-${f.code}`} className={f.penalty > 0 ? 'text-slate-900' : 'text-slate-400'}>
            <td className="py-1 pr-3">{t(`customerSuccess.factor.${f.code}`)}</td>
            <td className="py-1 pr-3 text-right tabular-nums">{f.penalty > 0 ? `−${formatNumber(f.penalty)}` : '0'}</td>
            <td className="py-1 pr-3 text-right tabular-nums">{f.weight}</td>
            <td className="py-1 text-right tabular-nums">{value(f)}</td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}

/** Health card of one customer (score, band, factors, trend) with "recompute" for customer_success.manage. */
export function HealthCard({ customerId, health }: { customerId: number; health: CustomerHealth | null }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const recompute = useApiMutation({
    fn: () => api.post<CustomerHealth>(`customer-success/customers/${customerId}/health/recompute`),
    success: t('customerSuccess.recomputed'),
    invalidate: [['customer360', customerId], ['customerSuccess']],
  });
  return (
    <Card title={t('customerSuccess.health')} actions={can(P.CustomerSuccessManage) && (
      <Button size="sm" variant="secondary" icon={<RefreshCw className="h-3.5 w-3.5" />} loading={recompute.isPending} onClick={() => recompute.mutate()}>
        {t('customerSuccess.recompute')}
      </Button>
    )}>
      {!health ? <p className="text-sm text-slate-500">{t('customerSuccess.notComputed')}</p> : (
        <div className="space-y-3">
          <div className="flex flex-wrap items-end gap-3">
            <div className="text-3xl font-semibold tabular-nums text-slate-900" data-testid="health-score">{health.score}<span className="text-base text-slate-400">/100</span></div>
            <HealthBadge band={health.band} />
            {health.previousBand && health.previousScore !== null && (
              <span className="text-xs text-slate-500">{t('customerSuccess.previous', { score: health.previousScore, band: t(`customerSuccess.band.${health.previousBand}`) })}</span>
            )}
          </div>
          <FactorTable factors={health.factors} />
          {health.history && health.history.length > 1 && (
            <div>
              <div className="mb-1 text-xs font-medium text-slate-500">{t('customerSuccess.history')}</div>
              <div className="flex h-10 items-end gap-0.5" aria-label={t('customerSuccess.history')}>
                {health.history.map((h, i) => (
                  <span key={i} title={`${formatDateTime(h.computedAt)}: ${h.score}`} className="w-2 rounded-t"
                    style={{ height: `${Math.max(4, h.score) * 0.4}px`, background: h.band === 'CRITICAL' ? '#dc2626' : h.band === 'AT_RISK' ? '#d97706' : '#059669' }} />
                ))}
              </div>
            </div>
          )}
          <div className="text-xs text-slate-500">{t('customerSuccess.computedAt')}: {formatDateTime(health.computedAt)}</div>
        </div>
      )}
    </Card>
  );
}
