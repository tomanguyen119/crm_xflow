/** Zalo OA & SMS: API shapes and pure helpers used by the messaging pages, the contact reminder dialog and the portal profile. */

export interface ZaloOaStatus {
  status: 'CONNECTED' | 'REFRESH_FAILED' | 'EXPIRED' | 'DISCONNECTED';
  appConfigured: boolean; webhookSecretConfigured: boolean; manualToken: boolean;
  oaId?: string | null; oaName?: string | null;
  accessTokenExpiresAt?: string | null; refreshTokenExpiresAt?: string | null; lastRefreshedAt?: string | null;
  lastRefreshError?: string | null; consecutiveFailures: number; connectedAt?: string | null; webhookUrl?: string | null;
}

export interface ZnsParam { name: string; require: boolean; type?: string | null; maxLength?: number | null; minLength?: number | null; acceptNull: boolean }

export interface ZnsTemplate {
  id: number; zaloTemplateId: string; name: string; status: string; quality?: string | null; tag?: string | null; price?: number | null;
  previewUrl?: string | null; isAvailable: boolean; syncedAt: string; mappedCount: number; params: ZnsParam[];
}

export interface InboundMessage {
  id: number; channel: string; providerUserId?: string | null; phone?: string | null; entityType?: string | null; entityId?: number | null;
  entityName?: string | null; customerId?: number | null; messageType: string; text?: string | null; relatedDeliveryLogId?: number | null;
  campaignId?: number | null; activityId?: number | null; receivedAt: string;
}

export interface SmsBudgetSettings { monthlyBudget?: number | null; monthlyMessageLimit?: number | null; costPerSegment?: number | null; alertPercent: number }
export interface SpendRow { key: string; messages: number; segments: number; cost: number }
export interface SmsDashboard {
  month: string; settings: SmsBudgetSettings; spent: number; messages: number; budgetUsedPercent?: number | null; remaining?: number | null;
  delivered: number; failed: number; blocked: number; blockedByBudget: number; byPurpose: SpendRow[]; byDay: SpendRow[]; byTemplate: SpendRow[];
  lastMonths: SpendRow[]; brandname?: string | null; marketingBrandname?: string | null;
}

export interface CustomerReminderSettings { enabled: boolean; appointmentHoursBefore: number[]; paymentDueDays: number[]; language: string }
export interface SettingsEnvelope<T> { value: T; updatedAt?: string | null; updatedBy?: number | null }

export const REMINDER_CHANNELS = ['ZALO_THEN_SMS', 'ZALO', 'SMS'] as const;
export interface ReminderPreference {
  contactId: number; appointmentReminders: boolean; paymentReminders: boolean; channel: string;
  /** Contract, deployment, support, renewal and care notices (Zalo ZNS / SMS through the automation workflows). */
  serviceNotices?: boolean; phone?: string | null; source?: string | null;
  optInAt?: string | null; updatedAt?: string | null; contactPhone?: string | null;
}
export interface PortalPhoneState { verifiedPhone?: string | null; verifiedAt?: string | null; contactLinked: boolean; contactName?: string | null; preferences?: ReminderPreference | null }
export interface OtpSendResult { challengeId: number; maskedPhone: string; expiresAt: string; resendAfterSeconds: number }

/** Variables offered when mapping ZNS parameters (the reminder scanner and the entity context provide them). */
export const CRM_VARIABLES = [
  'contactName', 'customerName', 'contractCode', 'installmentName', 'amount', 'dueDate', 'subject', 'startAt', 'startDate', 'startTime', 'location',
  'ownerName', 'fullName', 'lead.fullName', 'customer.name', 'contract.code', 'quotation.code', 'ticketCode', 'projectName',
];

/** Token health for display: expired, expiring within 2 hours, or ok. */
export function tokenState(expiresAt: string | null | undefined, now: Date = new Date()): 'none' | 'expired' | 'expiring' | 'ok' {
  if (!expiresAt) return 'none';
  const ms = new Date(expiresAt).getTime() - now.getTime();
  if (ms <= 0) return 'expired';
  return ms < 2 * 3600_000 ? 'expiring' : 'ok';
}

/** "24, 2" → [24, 2]; null when a value is not an integer in [min, max] or there are too many. */
export function parseNumberList(text: string, min: number, max: number, maxCount = 5): number[] | null {
  const parts = text.split(/[,;\s]+/).map((s) => s.trim()).filter(Boolean);
  if (parts.length > maxCount) return null;
  const nums = parts.map((p) => (/^\d+$/.test(p) ? Number(p) : NaN));
  if (nums.some((n) => Number.isNaN(n) || n < min || n > max)) return null;
  return [...new Set(nums)].sort((a, b) => b - a);
}

/** Parameters still missing a value (required and not nullable). */
export function unmappedRequired(params: ZnsParam[], values: Record<string, string>): string[] {
  return params.filter((p) => p.require && !p.acceptNull && !(values[p.name] ?? '').trim()).map((p) => p.name);
}

/** Keeps only non-empty values of known parameters. */
export function mappingBody(params: ZnsParam[], values: Record<string, string>): Record<string, string> {
  const out: Record<string, string> = {};
  for (const p of params) {
    const v = (values[p.name] ?? '').trim();
    if (v) out[p.name] = v;
  }
  return out;
}

/** Colour of the budget gauge. */
export function budgetTone(percent: number | null | undefined, alertPercent = 80): 'success' | 'warning' | 'danger' | 'neutral' {
  if (percent === null || percent === undefined) return 'neutral';
  if (percent >= 100) return 'danger';
  return percent >= alertPercent ? 'warning' : 'success';
}

/** Basic client check of a Vietnamese mobile number (server normalises / validates authoritatively). */
export function isVnMobile(raw: string): boolean {
  let d = raw.replace(/\D/g, '');
  if (d.startsWith('84')) d = '0' + d.slice(2);
  return /^0[35789]\d{8}$/.test(d);
}
