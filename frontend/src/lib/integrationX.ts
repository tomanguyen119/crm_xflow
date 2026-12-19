import type { Tone } from '@/components/ui/Badge';

/** Public API scopes (mirrors backend IntegrationScopes). */
export const IntegrationScopeCodes = ['lead.write', 'trial.write', 'events.write', 'customer.read', 'license.read', 'license.activate', 'usage.write'] as const;
export type IntegrationScope = (typeof IntegrationScopeCodes)[number];

export const TrialStatusCodes = ['REQUESTED', 'ACTIVE', 'EXPIRED', 'CONVERTED', 'CANCELLED'] as const;
export const LicenseStatusCodes = ['ISSUED', 'ACTIVE', 'SUSPENDED', 'REVOKED', 'EXPIRED'] as const;
export const ApiKeyStatusCodes = ['ACTIVE', 'EXPIRING', 'EXPIRED', 'REVOKED'] as const;

export const MAX_OVERLAP_HOURS = 168;
export const TRIAL_MAX_DAYS = 365;
export const APP_CODE_RE = /^[a-z0-9][a-z0-9_-]{1,49}$/;
const IP_RE = /^[0-9a-fA-F:.]+(\/\d{1,3})?$/;
const HTTPS_RE = /^https:\/\/[^\s/$.?#].[^\s]*$/i;

export interface ApiKey {
  id: number; keyPrefix: string; status: string; expiresAt?: string | null; lastUsedAt?: string | null; lastUsedIp?: string | null;
  createdAt: string; revokedAt?: string | null; revokeReason?: string | null;
}

export interface WebhookSubscription {
  id: number; applicationId: number; name: string; url: string; eventTypes: string[]; isActive: boolean; lastDeliveryAt?: string | null;
  pendingCount: number; failedCount: number; createdAt: string; updatedAt?: string | null; rowVersion: string;
}

export interface Credentials { apiKey: string; hmacSecret: string; apiKeyPrefix: string; keyRotatedAt: string; previousKeysValidUntil?: string | null }

export interface Trial {
  id: number; code: string; applicationId?: number | null; applicationCode?: string | null; leadId?: number | null; leadCode?: string | null; leadName?: string | null;
  customerId?: number | null; customerName?: string | null; productId?: number | null; productCode?: string | null; productName?: string | null; productLine: string;
  trialPlan?: string | null; externalRef?: string | null; durationDays: number; startDate?: string | null; endDate?: string | null; daysRemaining?: number | null;
  instanceRef?: string | null; status: string; convertedContractId?: number | null; convertedContractCode?: string | null; statusReason?: string | null;
  notes?: string | null; createdAt: string; updatedAt?: string | null;
}

export interface License {
  id: number; code: string; contractId: number; contractCode: string; contractItemId?: number | null; customerId: number; customerName: string;
  productId: number; productCode: string; productName: string; applicationId?: number | null; applicationCode?: string | null; keyLast4: string; maskedKey: string;
  status: string; expiresAt?: string | null; activatedDomain?: string | null; instanceId?: string | null; activatedAt?: string | null; lastVerifiedAt?: string | null;
  statusReason?: string | null; notes?: string | null; createdAt: string;
}

export interface CatalogEndpoint { method: string; path: string; scope?: string | null; description: string }
export interface IntegrationCatalog {
  basePath: string; maxBodyBytes: number;
  signing: { clockSkewSeconds: number; stringToSign: string; signature: string; requestHeaders: { name: string; required: boolean; description: string }[]; callbackHeaders: { name: string; required: boolean; description: string }[] };
  scopes: { code: string; label: string; description: string; endpoints: CatalogEndpoint[] }[];
  endpoints: CatalogEndpoint[];
  outboundEvents: { code: string; label: string; description: string; statuses: { code: string; label: string }[] }[];
  inboundEvents: { code: string; label: string }[];
  retry: { maxAttempts: number; backoffSeconds: number[] };
  errors: { status: number; code: string }[];
}

export const trialTone: Record<string, Tone> = { REQUESTED: 'info', ACTIVE: 'success', EXPIRED: 'warning', CONVERTED: 'brand', CANCELLED: 'neutral' };
export const licenseTone: Record<string, Tone> = { ISSUED: 'info', ACTIVE: 'success', SUSPENDED: 'warning', REVOKED: 'danger', EXPIRED: 'neutral' };
export const keyTone: Record<string, Tone> = { ACTIVE: 'success', EXPIRING: 'warning', EXPIRED: 'neutral', REVOKED: 'danger' };

export type TrialAction = 'activate' | 'extend' | 'convert' | 'cancel';
export type LicenseAction = 'reveal' | 'suspend' | 'reinstate' | 'revoke' | 'reset';

/** Actions allowed by the backend state machine for a trial in `status`. */
export function trialActions(status: string): TrialAction[] {
  switch (status) {
    case 'REQUESTED': return ['activate', 'convert', 'cancel'];
    case 'ACTIVE': return ['extend', 'convert', 'cancel'];
    case 'EXPIRED': return ['extend', 'convert'];
    default: return [];
  }
}

/** Actions allowed by the backend state machine for a licence in `status`. */
export function licenseActions(status: string): LicenseAction[] {
  switch (status) {
    case 'ISSUED': return ['reveal', 'suspend', 'revoke'];
    case 'ACTIVE': return ['reveal', 'suspend', 'reset', 'revoke'];
    case 'SUSPENDED': return ['reveal', 'reinstate', 'revoke'];
    case 'EXPIRED': return ['revoke'];
    default: return [];
  }
}

/** Splits a comma separated list, trimming and dropping blanks / duplicates. */
export function splitCsv(value: string | null | undefined): string[] {
  return Array.from(new Set((value ?? '').split(',').map((s) => s.trim()).filter(Boolean)));
}

export function invalidIps(value: string | null | undefined): string[] {
  return splitCsv(value).filter((ip) => !IP_RE.test(ip));
}

export const isHttpsUrl = (url: string | null | undefined) => !!url && HTTPS_RE.test(url.trim());

export function toggle<T>(list: readonly T[], item: T): T[] {
  return list.includes(item) ? list.filter((x) => x !== item) : [...list, item];
}

export type FormErrors<K extends string> = Partial<Record<K, 'required' | 'invalid' | 'range' | 'dateOrder'>>;

export interface RegisterForm { code: string; name: string; website: string; productLine: string; description: string; scopes: string[]; ipAllowlist: string; rateLimitPerMinute: string; requireSignature: boolean }

export const emptyRegisterForm = (): RegisterForm => ({
  code: '', name: '', website: '', productLine: '', description: '', scopes: ['lead.write'], ipAllowlist: '', rateLimitPerMinute: '60', requireSignature: true,
});

export function validateRegisterForm(f: RegisterForm): FormErrors<keyof RegisterForm> {
  const e: FormErrors<keyof RegisterForm> = {};
  if (!f.code.trim()) e.code = 'required';
  else if (!APP_CODE_RE.test(f.code.trim())) e.code = 'invalid';
  if (!f.name.trim()) e.name = 'required';
  if (f.website.trim() && !/^https?:\/\/\S+$/i.test(f.website.trim())) e.website = 'invalid';
  if (f.scopes.length === 0) e.scopes = 'required';
  if (invalidIps(f.ipAllowlist).length) e.ipAllowlist = 'invalid';
  const rate = Number(f.rateLimitPerMinute);
  if (!Number.isInteger(rate) || rate < 1 || rate > 6000) e.rateLimitPerMinute = 'range';
  if (f.description.length > 1000) e.description = 'range';
  return e;
}

export function registerPayload(f: RegisterForm) {
  return {
    code: f.code.trim(), name: f.name.trim(), website: f.website.trim() || null, productLine: f.productLine || null, description: f.description.trim() || null,
    scopes: f.scopes, ipAllowlist: splitCsv(f.ipAllowlist).join(',') || null, rateLimitPerMinute: Number(f.rateLimitPerMinute), requireSignature: f.requireSignature,
  };
}

export interface SubscriptionForm { name: string; url: string; eventTypes: string[]; isActive: boolean }

export function validateSubscriptionForm(f: SubscriptionForm): FormErrors<keyof SubscriptionForm> {
  const e: FormErrors<keyof SubscriptionForm> = {};
  if (!f.name.trim()) e.name = 'required';
  if (!f.url.trim()) e.url = 'required';
  else if (!isHttpsUrl(f.url)) e.url = 'invalid';
  if (f.eventTypes.length === 0) e.eventTypes = 'required';
  return e;
}

export function overlapValid(hours: string): boolean {
  const n = Number(hours);
  return hours.trim() !== '' && Number.isInteger(n) && n >= 0 && n <= MAX_OVERLAP_HOURS;
}

export interface TrialForm { productId: number | null; durationDays: string; trialPlan: string; notes: string }

export function validateTrialForm(f: TrialForm): FormErrors<keyof TrialForm> {
  const e: FormErrors<keyof TrialForm> = {};
  if (!f.productId) e.productId = 'required';
  const d = Number(f.durationDays);
  if (!Number.isInteger(d) || d < 1 || d > TRIAL_MAX_DAYS) e.durationDays = 'range';
  if (f.trialPlan.length > 50) e.trialPlan = 'range';
  return e;
}

/** HTTP method badge tone for the API docs page. */
export const methodTone = (method: string): Tone => (method === 'GET' ? 'info' : method === 'POST' ? 'success' : method === 'DELETE' ? 'danger' : 'warning');

/** i18n-safe key for codes containing dots (scopes, event types): "lead.write" → "lead_write". */
export const codeKey = (code: string) => code.replace(/\./g, '_');

/** Event types a subscription can receive (mirrors backend OutboundEvents.All). */
export const OutboundEventCodes = [
  'lead.status_changed', 'lead.converted', 'opportunity.stage_changed', 'opportunity.won', 'contract.signed', 'payment.confirmed',
  'contract.deployment_ready', 'project.status_changed', 'trial.status_changed', 'license.status_changed',
  'customer.account_provisioned', 'customer.account_status_changed',
] as const;

/** Events supported by the legacy per-application callback URL (backend SyncStatusMapper.DefaultSyncEvents). */
export const LegacyCallbackEventCodes = OutboundEventCodes.slice(0, 7);
