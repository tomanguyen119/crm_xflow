/** Analytics reports (GET /api/v1/reports/analytics/{name}); backend: XFlow.Crm.Core/Reporting/AnalyticsReports.cs. */
export type AnalyticsReportName = 'marketing' | 'projects' | 'tickets' | 'renewals';

/** Drill-down reference: send kind + params back to `{name}/drill` with the same filters. */
export interface ReportDrill { kind: string; params: Record<string, string> }

/** value null = not computable. type: number | money | percent | days | hours | score */
export interface ReportKpi { key: string; title: string; value: number | null; type: string; drill?: ReportDrill | null }

export interface ReportColumnDef { key: string; title: string; type: string }

/** `_drill`: clickable figures of the row by column key; `_link`: detail page of the row's record. */
export type ReportRow = Record<string, unknown> & { _drill?: Record<string, ReportDrill>; _link?: string };

export interface ReportSection { key: string; title: string; columns: ReportColumnDef[]; rows: ReportRow[]; totals: Record<string, unknown> }

export interface ReportBook { name: string; title: string; from: string; to: string; kpis: ReportKpi[]; sections: ReportSection[]; notes: string[] }

export interface ReportTableResult { name: string; title: string; from: string; to: string; columns: ReportColumnDef[]; rows: ReportRow[]; totals: Record<string, unknown> }

export interface ReportFilters { from: string; to: string; ownerUserId: number | null; productLine: string; customerId: number | null }

/** Marketing dashboard tiles (dashboard/marketing → efficiency). */
export interface MarketingEfficiency {
  campaignCost: number; campaignLeads: number; campaignWonLeads: number; costPerLead: number | null; costPerWon: number | null;
  emailOpenRate: number | null; emailClickRate: number | null;
}

export interface ProjectCostEntry {
  id: number; projectId: number; entryDate: string; category: string; amount: number; description: string; createdAt: string; createdByName?: string | null;
  updatedAt?: string | null; updatedByName?: string | null; rowVersion: string;
}

export interface ProjectCostSummary {
  projectId: number; budget: number | null; actualCost: number; variance: number | null; usedPercent: number | null; canManage: boolean;
  byCategory: { category: string; amount: number }[]; entries: ProjectCostEntry[];
}
