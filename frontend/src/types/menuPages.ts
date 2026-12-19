import type { ReminderSettings } from '@/lib/workspace';

/** GET product-modules: the module catalogue across products. */
export interface ProductModuleListItem {
  id: number; productId: number; productCode: string; productName: string; productLine?: string | null; productIsActive: boolean;
  code: string; name: string; description?: string | null; isActive: boolean; contractCount: number;
}

/** GET contract-appendices: appendices of every contract the user may see. */
export interface AppendixListItem {
  id: number; contractId: number; contractCode: string; contractTitle: string; customerId: number; customerName: string;
  appendixNumber: string; title: string; effectiveDate: string; status: string; valueDelta: number; currency: string;
  ownerName?: string | null; submittedAt?: string | null; decidedAt?: string | null; createdAt: string;
}

/** GET integration/webhook-subscriptions: outbound webhooks with their delivery health. */
export interface WebhookSubscriptionListItem {
  id: number; applicationId: number; applicationCode: string; applicationName: string; applicationIsActive: boolean;
  name: string; url: string; eventTypes: string[]; isActive: boolean; lastDeliveryAt?: string | null; lastDeliveryStatus?: string | null;
  pendingCount: number; failedCount: number; sentLast7Days: number; createdAt: string;
}

/** GET settings/payments. */
export interface PaymentSettingsOverview {
  bankWebhookConfigured: boolean; bankWebhookPath: string; timestampHeader: string; signatureHeader: string;
  eSignConfigured: boolean; eSignProvider?: string | null; eSignCallbackConfigured: boolean; eSignCallbackPath: string;
  quotationAutoApproveBelow: number; sellerDetailsComplete: boolean; missingSellerFields: string[];
  unmatchedBankTransactions: number; paymentsPendingConfirmation: number; paymentProofsPending: number;
  reminders: ReminderSettings; remindersUpdatedAt?: string | null;
}

export interface WorkflowLimitRow {
  id: number; code: string; name: string; status: string; triggerEvent: string; maxRunsPerEntityPerDay: number;
  runsLast24h: number; skippedByLimitLast24h: number; skippedByDepthLast24h: number;
}

/** GET automation/settings. */
export interface AutomationSettingsOverview {
  maxCausationDepth: number; maxStepsPerExecution: number; maxDelayDays: number; defaultMaxRunsPerEntityPerDay: number;
  staleOpportunityDays: number; dispatchIntervalSeconds: number; scanIntervalMinutes: number; taskOverdueLookbackDays: number; workersEnabled: boolean;
  integrationLogRetentionDays?: number | null; messageLogRetentionDays?: number | null; autoPurgeEnabled: boolean; workflows: WorkflowLimitRow[];
}
