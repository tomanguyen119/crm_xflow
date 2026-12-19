import { useTranslation } from 'react-i18next';
import { drillLink } from '@/lib/drilldown';
import { formatValue } from '@/lib/analyticsReports';
import { formatNumber } from '@/lib/format';
import type { ProjectCostKpis, SupportDashboardKpis } from '@/types/deliveryDashboards';
import { KpiTile } from './DeliveryDashboardPages';

/**
 * Project dashboard: implementation cost of the open projects (budget vs actual, projects.costs.view). "Not configured" when no open project
 * has a budget; every tile opens the project report, whose over-budget figure drills down to the projects.
 */
export function ProjectCostTiles({ costs }: { costs: ProjectCostKpis }) {
  const { t } = useTranslation();
  const link = drillLink('/reports', { tab: 'projects' });
  const configured = costs.budget !== null;
  return (
    <div className="grid grid-cols-2 gap-3 lg:grid-cols-4" data-testid="project-costs" aria-label={t('reportsMenuX.costs.title')}>
      <KpiTile testId="kpi-budget" label={t('reportsMenuX.costs.budget')} to={link}
        value={configured ? formatValue(costs.budget, 'money') : t('reportsMenuX.costs.notConfigured')}
        hint={t('reportsMenuX.costs.budgetedOf', { budgeted: costs.budgetedProjects, total: costs.projects })} />
      <KpiTile testId="kpi-actualCost" label={t('reportsMenuX.costs.actual')} value={formatValue(costs.actualCost, 'money')} to={link} />
      <KpiTile testId="kpi-costVariance" label={t('reportsMenuX.costs.variance')} to={link} alert={(costs.variance ?? 0) > 0}
        value={formatValue(costs.variance, 'money')}
        hint={costs.budgetUsedPercent === null ? undefined : t('reportsMenuX.costs.used', { value: formatNumber(costs.budgetUsedPercent) })} />
      <KpiTile testId="kpi-overBudget" label={t('reportsMenuX.costs.overBudget')} value={formatNumber(costs.overBudgetProjects)} alert={costs.overBudgetProjects > 0} to={link} />
    </div>
  );
}

/** Support dashboard: tickets resolved in the last 30 days without a resolution SLA breach. */
export function OnTimeResolutionTile({ kpis }: { kpis: SupportDashboardKpis }) {
  const { t } = useTranslation();
  if (kpis.onTimeResolutionRateLast30Days === undefined) return null;
  return (
    <KpiTile testId="kpi-onTimeResolution" label={t('reportsMenuX.onTimeResolution')} value={formatValue(kpis.onTimeResolutionRateLast30Days, 'percent')}
      hint={t('reportsMenuX.onTimeResolutionHint', { onTime: kpis.resolvedOnTimeLast30Days ?? 0, total: kpis.resolvedLast30Days ?? 0 })}
      to={drillLink('/reports', { tab: 'tickets' })} />
  );
}
