/**
 * Discovery campaign form <-> API contract (backend CampaignRequest / CampaignDto in DiscoveryModels.cs).
 * Client validation mirrors DiscoveryCampaignService.ValidateAsync; the field names are the server's error keys, so
 * server validation errors land on the same fields (applyFieldErrors). The exact body built here is pinned by
 * campaign-request.contract.json, which the backend integration test posts to the real API.
 */

export const SCHEDULE_TYPES = ['MANUAL', 'INTERVAL', 'CRON'] as const;
export type ScheduleType = (typeof SCHEDULE_TYPES)[number];

/** Limits of DiscoveryCampaignService.ValidateAsync. */
export const LIMITS = {
  nameMax: 200, listMax: 50, entryMax: 100, combinationsMax: 2500, targetMin: 1, targetMax: 100_000, dailyMin: 1, dailyMax: 10_000,
  intervalMin: 15, scoreMin: 0, scoreMax: 100, defaultMinScore: 45,
} as const;

/** CampaignDto (GET discovery/campaigns, item of the list and `campaign` of the detail). */
export interface CampaignDto {
  id: number; code: string; name: string; productLine: string; sourceCodes: string[]; enrichWebsite: boolean;
  industries: string[]; provinces: string[]; keywords: string[]; companySizeMin: number | null; companySizeMax: number | null;
  targetCount: number; dailyLimit: number; budget: number | null; costPerRequest: number | null;
  scheduleType: ScheduleType; scheduleCron: string | null; scheduleIntervalMinutes: number | null; nextRunAt: string | null;
  status: string; statusReason: string | null; requireReview: boolean; autoImportMinScore: number; defaultOwnerUserId: number | null;
  totalFound: number; totalDuplicates: number; totalImported: number; totalRequests: number; costSpent: number;
  lastRunAt: string | null; createdAt: string; rowVersion: string;
}

export interface CampaignForm {
  name: string; productLine: string; sourceCodes: string[]; enrichWebsite: boolean;
  industries: string; provinces: string; keywords: string;
  companySizeMin: string; companySizeMax: string;
  targetCount: string; dailyLimit: string; budget: string; costPerRequest: string;
  scheduleType: ScheduleType; scheduleCron: string; scheduleIntervalMinutes: string;
  requireReview: boolean; autoImportMinScore: string; defaultOwnerUserId: number | null;
}

export type CampaignField = keyof CampaignForm;

/** Splits a comma / semicolon / newline separated list, trimmed, empty entries and case-insensitive duplicates removed. */
export function splitList(s: string): string[] {
  const seen = new Set<string>();
  return s.split(/[,;\n]/).map((x) => x.trim()).filter((x) => {
    const k = x.toLowerCase();
    if (!x || seen.has(k)) return false;
    seen.add(k);
    return true;
  });
}

const str = (n: number | null | undefined) => (n === null || n === undefined ? '' : String(n));
const num = (s: string): number | null => (s.trim() === '' ? null : Number(s));

export function emptyCampaignForm(defaultSources: string[] = []): CampaignForm {
  return {
    name: '', productLine: '', sourceCodes: defaultSources, enrichWebsite: true, industries: '', provinces: '', keywords: '',
    companySizeMin: '', companySizeMax: '', targetCount: '100', dailyLimit: '50', budget: '', costPerRequest: '',
    scheduleType: 'MANUAL', scheduleCron: '', scheduleIntervalMinutes: '1440', requireReview: true,
    autoImportMinScore: String(LIMITS.defaultMinScore), defaultOwnerUserId: null,
  };
}

export function campaignToForm(c: CampaignDto): CampaignForm {
  return {
    name: c.name, productLine: c.productLine, sourceCodes: [...c.sourceCodes], enrichWebsite: c.enrichWebsite,
    industries: c.industries.join(', '), provinces: c.provinces.join(', '), keywords: c.keywords.join(', '),
    companySizeMin: str(c.companySizeMin), companySizeMax: str(c.companySizeMax), targetCount: str(c.targetCount), dailyLimit: str(c.dailyLimit),
    budget: str(c.budget), costPerRequest: str(c.costPerRequest), scheduleType: c.scheduleType, scheduleCron: c.scheduleCron ?? '',
    scheduleIntervalMinutes: str(c.scheduleIntervalMinutes ?? 1440), requireReview: c.requireReview, autoImportMinScore: str(c.autoImportMinScore),
    defaultOwnerUserId: c.defaultOwnerUserId,
  };
}

/** Request body of POST discovery/campaigns and PUT discovery/campaigns/{id} (backend CampaignRequest). */
export function buildCampaignBody(v: CampaignForm, rowVersion?: string | null) {
  return {
    name: v.name.trim(),
    productLine: v.productLine,
    sourceCodes: v.sourceCodes,
    enrichWebsite: v.enrichWebsite,
    industries: splitList(v.industries),
    provinces: splitList(v.provinces),
    keywords: splitList(v.keywords),
    companySizeMin: num(v.companySizeMin),
    companySizeMax: num(v.companySizeMax),
    targetCount: Number(v.targetCount),
    dailyLimit: Number(v.dailyLimit),
    budget: num(v.budget),
    costPerRequest: num(v.costPerRequest),
    scheduleType: v.scheduleType,
    scheduleCron: v.scheduleType === 'CRON' ? v.scheduleCron.trim() : null,
    scheduleIntervalMinutes: v.scheduleType === 'INTERVAL' ? num(v.scheduleIntervalMinutes) : null,
    requireReview: v.requireReview,
    autoImportMinScore: Number(v.autoImportMinScore),
    defaultOwnerUserId: v.defaultOwnerUserId,
    rowVersion: rowVersion ?? null,
  };
}

/** i18n key (under `discoveryUi.validation`) and interpolation values. */
export type CampaignError = [key: string, values?: Record<string, unknown>];

const isInt = (s: string) => /^-?\d+$/.test(s.trim());
const isNum = (s: string) => s.trim() !== '' && Number.isFinite(Number(s));

/** Same rules as DiscoveryCampaignService.ValidateAsync (source existence and owner activity are checked by the server only). */
export function validateCampaign(v: CampaignForm): Partial<Record<CampaignField, CampaignError>> {
  const e: Partial<Record<CampaignField, CampaignError>> = {};
  const name = v.name.trim();
  if (!name) e.name = ['required'];
  else if (name.length > LIMITS.nameMax) e.name = ['maxLength', { max: LIMITS.nameMax }];
  if (!v.productLine) e.productLine = ['required'];

  const lists: Record<'industries' | 'provinces' | 'keywords', string[]> = {
    industries: splitList(v.industries), provinces: splitList(v.provinces), keywords: splitList(v.keywords),
  };
  for (const f of ['industries', 'provinces', 'keywords'] as const) {
    if (lists[f].length > LIMITS.listMax) e[f] = ['listMax', { max: LIMITS.listMax }];
    else if (lists[f].some((x) => x.length > LIMITS.entryMax)) e[f] = ['entryMax', { max: LIMITS.entryMax }];
  }
  if (!e.keywords) {
    if (lists.keywords.length === 0 && lists.industries.length === 0) e.keywords = ['keywordOrIndustry'];
    else if (Math.max(1, lists.keywords.length || lists.industries.length) * Math.max(1, lists.provinces.length) > LIMITS.combinationsMax)
      e.keywords = ['combinations', { max: LIMITS.combinationsMax }];
  }
  if (v.sourceCodes.length === 0) e.sourceCodes = ['sourceRequired'];

  const range = (f: CampaignField, s: string, min: number, max: number, required: boolean) => {
    if (s.trim() === '') { if (required) e[f] = ['required']; return; }
    if (!isInt(s) || Number(s) < min || Number(s) > max) e[f] = ['intRange', { min, max }];
  };
  range('targetCount', v.targetCount, LIMITS.targetMin, LIMITS.targetMax, true);
  range('dailyLimit', v.dailyLimit, LIMITS.dailyMin, LIMITS.dailyMax, true);
  range('autoImportMinScore', v.autoImportMinScore, LIMITS.scoreMin, LIMITS.scoreMax, true);
  range('companySizeMin', v.companySizeMin, 0, 2_147_483_647, false);
  range('companySizeMax', v.companySizeMax, 0, 2_147_483_647, false);
  if (!e.companySizeMin && !e.companySizeMax && v.companySizeMin.trim() && v.companySizeMax.trim() && Number(v.companySizeMin) > Number(v.companySizeMax))
    e.companySizeMin = ['sizeOrder'];
  for (const f of ['budget', 'costPerRequest'] as const) {
    if (v[f].trim() !== '' && (!isNum(v[f]) || Number(v[f]) < 0)) e[f] = ['nonNegative'];
  }

  if (v.scheduleType === 'CRON') {
    const parts = v.scheduleCron.trim().split(/\s+/).filter(Boolean);
    if (parts.length === 0) e.scheduleCron = ['required'];
    else if (parts.length !== 5 && parts.length !== 6) e.scheduleCron = ['cronFormat'];
  } else if (v.scheduleType === 'INTERVAL') {
    const s = v.scheduleIntervalMinutes;
    if (!isInt(s) || Number(s) < LIMITS.intervalMin) e.scheduleIntervalMinutes = ['intervalMin', { min: LIMITS.intervalMin }];
  }
  return e;
}
