/** Shapes of the marketing module (docs/modules/marketing.md). */
export type SegmentValueKind = 'EnumList' | 'TextList' | 'Text' | 'Integer' | 'Date' | 'Days' | 'Channel' | 'TagList';

export interface SegmentFieldMeta {
  field: string; label: string; kind: SegmentValueKind | string; ops: string[]; entities: string[];
  options?: string[] | null; min?: number | null; max?: number | null;
}
export interface SegmentMeta {
  entityTypes: string[]; matches: string[]; fields: SegmentFieldMeta[]; exclusionReasons: string[];
  limits: { maxRules: number; maxListItems: number; maxTextLength: number; maxAudience?: number };
}
export interface SegmentRule { field: string; op: string; value: unknown }
export interface SegmentItem {
  id: number; name: string; description?: string | null; entityType: string; lastCount?: number | null; lastCountedAt?: string | null;
  ownerUserId?: number | null; ownerName?: string | null; campaignCount: number; createdAt: string; updatedAt?: string | null;
}
export interface SegmentDetail {
  id: number; name: string; description?: string | null; entityType: string; match: string; rules: SegmentRule[];
  lastCount?: number | null; lastCountedAt?: string | null; rowVersion?: string | null;
}
export interface ReasonCount { reason: string; count: number }
export interface AudienceRow {
  entityType: string; entityId: number; leadId?: number | null; contactId?: number | null; customerId?: number | null; fullName?: string | null;
  email?: string | null; phone?: string | null; marketingConsent: boolean; companyName?: string | null;
}
export interface SegmentPreview { count: number; sample: AudienceRow[]; channel?: string | null; eligible?: number | null; excluded?: ReasonCount[] | null; eligibilityTruncated: boolean }
export interface TagCount { tag: string; entityType: string; count: number }

export interface CampaignVariant { key: string; subject: string; splitPercent: number }
/** A tracked link; `isAuto` = registered automatically from an href of the e-mail (key "auto:…"), not defined by the marketer. */
export interface CampaignLink { id?: number; key: string; url: string; targetUrl?: string; appendUtm: boolean; isAuto?: boolean }
export interface CampaignListItem {
  id: number; code: string; name: string; channel: string; status: string; templateId: number; templateName: string; segmentId?: number | null;
  segmentName?: string | null; scheduledAt?: string | null; startedAt?: string | null; completedAt?: string | null; audienceCount: number; sentCount: number;
  approvalRequired: boolean; approvedAt?: string | null; ownerUserId?: number | null; ownerName?: string | null; budget?: number | null; createdAt: string;
}
export interface Campaign {
  id: number; code: string; name: string; objective?: string | null; channel: string; templateId: number; language?: string | null; segmentId?: number | null;
  scheduledAt?: string | null; throttlePerMinute: number; budget?: number | null; actualCost?: number | null; currency?: string | null; ownerUserId?: number | null;
  ownerName?: string | null; status: string; startedAt?: string | null; completedAt?: string | null; pausedAt?: string | null; pauseReason?: string | null;
  cancelledAt?: string | null; cancelReason?: string | null; createdAt: string; updatedAt?: string | null; rowVersion?: string;
  template: { id: number; code: string; name: string; channel: string; purpose: string; language: string; subject?: string | null; isUsable: boolean };
  segment?: { id: number; name: string; entityType: string; lastCount?: number | null } | null;
  variants: CampaignVariant[]; links: CampaignLink[];
  /** EMAIL: rewrite the e-mail's links to tracked links and inject the open pixel. */
  autoTracking: boolean;
  autoLinks: CampaignLink[];
  audience: { count: number; builtAt?: string | null; matched?: number | null; excluded: ReasonCount[]; byStatus: { queued: number; sent: number; skipped: number; failed: number } };
  approval: { required: boolean; threshold: number; approvedBy?: number | null; approvedByName?: string | null; approvedAt?: string | null; note?: string | null };
  allowedActions: string[]; trackingWarnings: string[];
}
export interface AudienceBuildResult { campaignId: number; matched: number; audienceCount: number; excluded: ReasonCount[]; approvalRequired: boolean; approvalThreshold: number; variants: { key: string; count: number }[] }
export interface CampaignRecipient {
  id: number; recipient: string; entityType: string; entityId: number; leadId?: number | null; contactId?: number | null; customerId?: number | null; fullName?: string | null;
  variantKey?: string | null; status: string; skipReason?: string | null; error?: string | null; sentAt?: string | null; firstOpenedAt?: string | null; openCount: number;
  firstClickedAt?: string | null; clickCount: number;
}
export interface CampaignStats {
  audience: number; queued: number; sent: number; skipped: number; skippedByReason: ReasonCount[]; failed: number; excludedFromAudience: ReasonCount[];
  uniqueOpens: number; uniqueClicks: number; totalOpens: number; totalClicks: number; openRate: number | null; ctr: number | null; clickToOpenRate: number | null;
  unsubscribes: number; unsubscribeRate: number | null; leadsCreated: number; leadsConverted: number; returningLeads: number; conversionRate: number | null;
  budget?: number | null; actualCost?: number | null; messageCost: number; totalCost: number; currency?: string | null; costPerLead: number | null; budgetUsedPercent: number | null;
  variants: { key: string; subject: string; splitPercent: number; audience: number; sent: number; uniqueOpens: number; uniqueClicks: number }[];
  links: { key: string; url: string; isAuto: boolean; totalClicks: number; uniqueClicks: number }[];
}
