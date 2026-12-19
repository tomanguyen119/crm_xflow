import { afterEach, describe, expect, it } from 'vitest';
import i18n from '@/i18n';
import { buildDashboard, categoryOf, CHART_SPECS, formatKpi, formatMetric, formatMoneyCompact, formatMonth, groupLabel, metricKind, metricLabel, resolveSpec } from './dashboard';

const executive = {
  period: { from: '2026-12-01T00:00:00', to: '2027-01-01T00:00:00' },
  leads: { total: 12, newInPeriod: 3, qualified: 2, hot: 1 },
  customers: { total: 5, active: 4 },
  opportunities: { openCount: 2, pipelineValue: 1_250_000_000, weightedValue: 400_000_000 },
  revenue: { signedContracts: 1, signedRevenue: 500_000_000, collectedRevenue: 100_000_000 },
  receivables: { outstanding: 400_000_000, overdue: 50_000_000, overdueInstallments: 1 },
  quotationsAwaitingResponse: { count: 2, amount: 90_000_000 },
  contractsAwaitingSignature: { count: 0, amount: 0 },
  tasks: { open: 7, overdue: 0 },
  contractsUpForRenewal: 2,
  renewalTermsExpiringIn90Days: 3,
};

describe('dashboard model', () => {
  afterEach(() => { void i18n.changeLanguage('vi'); });

  it('turns the executive payload into KPI groups, never into bar charts of field names', () => {
    const m = buildDashboard(executive);
    expect(m.charts).toEqual([]);
    expect(m.period).toEqual({ from: executive.period.from, to: executive.period.to });
    expect(m.kpiGroups.map((g) => g.key)).toEqual(['overview', 'leads', 'customers', 'opportunities', 'revenue', 'receivables', 'quotationsAwaitingResponse', 'contractsAwaitingSignature', 'tasks']);
    const rec = m.kpiGroups.find((g) => g.key === 'receivables')!;
    expect(rec.tiles.map((t) => [t.key, t.kind, t.alert])).toEqual([['outstanding', 'money', false], ['overdue', 'money', true], ['overdueInstallments', 'count', true]]);
    const tasks = m.kpiGroups.find((g) => g.key === 'tasks')!;
    expect(tasks.tiles.find((t) => t.key === 'overdue')).toMatchObject({ kind: 'count', alert: false });
  });

  it('has a translated label for every key the executive, sales and marketing DTOs return', () => {
    const sales = {
      conversion: { leadsCreated: 1, leadsConverted: 1, opportunitiesCreated: 1, opportunitiesWon: 1, leadToOpportunityRate: 1, opportunityToWonRate: 1, leadToWonRate: 1 },
      winLoss: { wonCount: 1, wonValue: 1, lostCount: 1, lostValue: 1, winRate: 1, lossRate: 1 },
    };
    for (const g of [...buildDashboard(executive).kpiGroups, ...buildDashboard(sales).kpiGroups, ...buildDashboard({ totalLeads: 4 }).kpiGroups]) {
      expect(groupLabel(g.key)).toBeTruthy();
      expect(i18n.exists(`dashboard.groups.${g.key}`)).toBe(true);
      for (const t of g.tiles) expect(i18n.exists(`dashboard.kpi.${g.key}.${t.key}`)).toBe(true);
    }
    for (const [name, spec] of Object.entries(CHART_SPECS)) {
      expect(i18n.exists(`dashboard.keys.${name}`), name).toBe(true);
      for (const f of [...spec.series, ...(spec.extras ?? [])]) expect(i18n.exists(`dashboard.keys.${f}`), f).toBe(true);
    }
  });

  it('classifies money, counts and rates (rates are already percentages)', () => {
    expect(metricKind('overdue', 'receivables')).toBe('money');
    expect(metricKind('overdue', 'tasks')).toBe('count');
    expect(metricKind('signedAmount')).toBe('money');
    expect(metricKind('contractCount')).toBe('count');
    expect(metricKind('winRate')).toBe('percent');
    expect(formatKpi('percent', 33.33)).toBe('33,33%');
    expect(formatKpi('percent', 0.5)).toBe('0,5%');
    expect(formatMetric('conversionRate', 12.5)).toBe('12,5%');
  });

  it('formats money compactly in VND for both languages', async () => {
    expect(formatMoneyCompact(1_250_000_000)).toBe('1,3 tỷ ₫');
    expect(formatMoneyCompact(12_500_000)).toBe('12,5 triệu ₫');
    expect(formatMoneyCompact(950)).toMatch(/950/);
    await i18n.changeLanguage('en');
    expect(formatMoneyCompact(1_250_000_000)).toBe('1.3B ₫');
    expect(metricLabel('signedRevenue', 'revenue')).toBe('Signed revenue');
  });

  it('formats month axes and translates category codes', () => {
    expect(formatMonth('2026-03-01T00:00:00')).toBe('03/2026');
    expect(formatMonth('2026-11')).toBe('11/2026');
    expect(categoryOf(CHART_SPECS.pipelineByStage, { stage: 'NEGOTIATION' })).toBe('Đàm phán');
    expect(categoryOf(CHART_SPECS.quotations, { status: 'SENT', count: 1 })).toBe('Đã gửi');
    expect(categoryOf(CHART_SPECS.messageDelivery, { channel: 'EMAIL', status: 'FAILED' })).toBe('Email · Lỗi');
    expect(categoryOf(CHART_SPECS.revenueByOwner, { ownerName: null })).toBe('Chưa xác định');
  });

  it('keeps one value axis: chart series share a kind', () => {
    for (const spec of Object.values(CHART_SPECS)) expect(new Set(spec.series.map((s) => metricKind(s))).size).toBe(1);
    const guessed = resolveSpec('unknownTable', [{ name: 'A', amount: 10, count: 2, paidAmount: 5 }]);
    expect(guessed?.series).toEqual(['amount', 'paidAmount']);
    expect(guessed?.extras).toEqual(['count']);
  });

  it('shows empty known datasets (as an empty chart) and skips null groups', () => {
    const m = buildDashboard({ revenueByMonth: [], receivables: null, winLoss: { wonCount: 0 } });
    expect(m.charts.map((c) => c.key)).toEqual(['revenueByMonth']);
    expect(m.kpiGroups.map((g) => g.key)).toEqual(['winLoss']);
  });
});
