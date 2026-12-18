import { useTranslation } from 'react-i18next';
import { drillLink } from '@/lib/drilldown';
import { formatValue } from '@/lib/analyticsReports';
import type { MarketingEfficiency } from '@/types/analyticsReports';
import { KpiTile } from './DeliveryDashboardPages';

/**
 * Marketing dashboard: cost per lead, cost per won deal and e-mail open / click rates (same definitions as the marketing report,
 * which each tile opens). Open / click rates are only returned to callers with the organisation-wide data scope.
 */
export function MarketingEfficiencyTiles({ data }: { data: MarketingEfficiency | null | undefined }) {
  const { t } = useTranslation();
  if (!data) return null;
  const link = drillLink('/reports', { tab: 'marketing' });
  const hint = t('reportsX.dashTiles.campaignHint', { cost: formatValue(data.campaignCost, 'money'), leads: data.campaignLeads });
  return (
    <div className="mb-4 grid grid-cols-2 gap-3 lg:grid-cols-4" data-testid="marketing-efficiency" aria-label={t('reportsX.dashTiles.title')}>
      <KpiTile testId="kpi-costPerLead" label={t('reportsX.kpi.costPerLead')} value={formatValue(data.costPerLead, 'money')} hint={hint} to={link} />
      <KpiTile testId="kpi-costPerWon" label={t('reportsX.kpi.costPerWon')} value={formatValue(data.costPerWon, 'money')}
        hint={t('reportsX.dashTiles.wonHint', { count: data.campaignWonLeads })} to={link} />
      {data.emailOpenRate !== null && <KpiTile testId="kpi-emailOpenRate" label={t('reportsX.kpi.emailOpenRate')} value={formatValue(data.emailOpenRate, 'percent')} to={link} />}
      {data.emailClickRate !== null && <KpiTile testId="kpi-emailClickRate" label={t('reportsX.kpi.emailClickRate')} value={formatValue(data.emailClickRate, 'percent')} to={link} />}
    </div>
  );
}
