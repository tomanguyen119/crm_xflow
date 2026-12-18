/* Shapes of API DTOs. Field names follow the SQL columns in camelCase (see docs/API_CONTRACT.md).
   Joined display names (ownerName, customerName…) are optional: the UI falls back to ids when absent. */

export interface Audited {
  id: number;
  createdAt?: string;
  updatedAt?: string | null;
  rowVersion?: string;
}

export interface UserLite { id: number; fullName: string; email?: string }

export interface ScoreReason { criterion: string; points: number; maxPoints: number; explanation: string }

export interface Lead extends Audited {
  code?: string;
  fullName?: string | null; phone?: string | null; email?: string | null; jobTitle?: string | null;
  companyName?: string | null; taxCode?: string | null; industry?: string | null; companySize?: string | null; employeeCount?: number | null;
  address?: string | null; province?: string | null; website?: string | null;
  productLine?: string | null; productId?: number | null; productName?: string | null; needs?: string | null; message?: string | null; budget?: number | null;
  hasDecisionMaker?: boolean | null; requestType?: string; sourceChannel?: string; sourceWebsite?: string | null; sourceApplicationId?: number | null;
  landingPage?: string | null; referrer?: string | null; utmSource?: string | null; utmMedium?: string | null; utmCampaign?: string | null; utmContent?: string | null; utmTerm?: string | null;
  marketingConsent?: boolean; status: string; score?: number | null; grade?: string | null; qualification?: string | null; scoreReasons?: ScoreReason[]; scoredAt?: string | null;
  priority?: string; ownerUserId?: number | null; ownerName?: string | null; customerId?: number | null; contactId?: number | null;
  duplicateOfLeadId?: number | null; convertedOpportunityId?: number | null; convertedAt?: string | null; unqualifiedReason?: string | null;
  companyDomain?: string | null; assignmentRuleId?: number | null; mergedIntoLeadId?: number | null; mergedAt?: string | null;
  lastActivityAt?: string | null; registeredAt?: string;
}

export interface Contact extends Audited {
  customerId?: number | null; customerName?: string | null; fullName: string; title?: string | null; contactRole?: string; phone?: string | null; email?: string | null;
  isPrimary?: boolean; marketingConsent?: boolean; notes?: string | null;
}

export interface Opportunity extends Audited {
  code?: string; name: string; customerId: number; customerName?: string | null; contactId?: number | null; contactName?: string | null; leadId?: number | null;
  productId?: number | null; productName?: string | null; stage: string; estimatedValue: number; currency?: string; probability?: number;
  expectedCloseDate?: string | null; ownerUserId?: number | null; ownerName?: string | null; needs?: string | null; competitors?: string | null;
  winLossReason?: string | null; closedAt?: string | null; lastActivityAt?: string | null; stageHistory?: StageHistory[];
}

export interface StageHistory { id: number; fromStage?: string | null; toStage: string; note?: string | null; changedBy?: number | null; changedByName?: string | null; changedAt: string }

export interface Customer extends Audited {
  code?: string; name: string; taxCode?: string | null; industry?: string | null; companySize?: string | null; employeeCount?: number | null;
  website?: string | null; phone?: string | null; email?: string | null; address?: string | null; province?: string | null; country?: string;
  legalRepresentative?: string | null; status: string; ownerUserId?: number | null; ownerName?: string | null; notes?: string | null;
  contacts?: Contact[]; opportunities?: Opportunity[]; contracts?: Contract[]; recentActivities?: Activity[]; activities?: Activity[];
}

export interface Activity extends Audited {
  entityType: string; entityId: number; customerId?: number | null; activityType: string; subject: string; content?: string | null; outcome?: string | null;
  activityAt: string; durationMinutes?: number | null; userId?: number | null; userName?: string | null;
}

export interface Task extends Audited {
  title: string; description?: string | null; taskType?: string; entityType?: string | null; entityId?: number | null; assigneeUserId?: number | null;
  assigneeName?: string | null; dueAt?: string | null; priority: string; status: string; completedAt?: string | null; isOverdue?: boolean;
}

export interface FileItem extends Audited {
  entityType: string; entityId: number; category?: string | null; fileName: string; contentType?: string; sizeBytes: number; scanStatus?: string;
  versionNo?: number; previousFileId?: number | null;
}

export interface ProductModule extends Audited { productId: number; code: string; name: string; description?: string | null; isActive: boolean }

export interface Product extends Audited {
  code: string; name: string; productLine: string; category: string; description?: string | null; version?: string | null; targetSegment?: string | null;
  featuresJson?: string | null; licenseModel: string; deploymentPolicy?: string | null; maintenancePolicy?: string | null; upgradePolicy?: string | null;
  defaultMaintenanceRatePercent?: number | null; isActive: boolean; modules?: ProductModule[];
}

export interface PriceListItem { id?: number; productId: number; productName?: string | null; moduleId?: number | null; moduleName?: string | null; itemType: string; unit: string; unitPrice: number; note?: string | null }

export interface PriceList extends Audited { code: string; name: string; currency: string; effectiveFrom: string; effectiveTo?: string | null; isActive: boolean; items?: PriceListItem[] }

export interface QuotationItem {
  id?: number; lineNumber?: number; productId?: number | null; moduleId?: number | null; itemType: string; description: string; phase?: string | null;
  quantity: number; unit: string; unitPrice: number; discountPercent: number; vatPercent: number;
  lineSubTotal?: number; lineDiscount?: number; lineVat?: number; lineTotal?: number;
  /** Product package line (priced from package version packageVersionNo); contract module lines expanded from it carry parentItemId. */
  packageId?: number | null; packageVersionId?: number | null; packageCode?: string | null; packageName?: string | null; packageVersionNo?: number | null; parentItemId?: number | null;
}

export interface QuotationVersion { id: number; code?: string; versionNo: number; status: string; totalAmount?: number; createdAt?: string }

export interface Quotation extends Audited {
  code?: string; quotationGroupId?: number | null; versionNo: number; customerId: number; customerName?: string | null; contactId?: number | null;
  opportunityId?: number | null; opportunityName?: string | null; quotationType: string; title: string; status: string; currency: string; issueDate: string;
  validUntil?: string | null; subTotal: number; discountAmount: number; vatAmount: number; totalAmount: number; headerDiscountPercent: number;
  paymentTerms?: string | null; notes?: string | null; ownerUserId?: number | null; ownerName?: string | null; approvalNote?: string | null;
  submittedAt?: string | null; approvedAt?: string | null; sentAt?: string | null; respondedAt?: string | null; items?: QuotationItem[]; versions?: QuotationVersion[];
}

export interface PaymentSchedule {
  id?: number; installmentNo: number; name: string; sharePercent?: number | null; amount: number; dueDate?: string | null; condition?: string | null;
  paidAmount?: number; status?: string; isDeploymentTrigger: boolean;
}

export interface Payment extends Audited {
  code?: string; contractId: number; contractCode?: string | null; paymentScheduleId?: number | null; customerId?: number; customerName?: string | null;
  amount: number; currency?: string; paidAt: string; method: string; referenceNo?: string | null; source?: string; status: string;
  confirmedAt?: string | null; rejectReason?: string | null; note?: string | null;
  /** Recorder: may not confirm their own payment (separation of duties). */
  createdBy?: number | null; createdByName?: string | null; confirmedByName?: string | null;
  /** Sum of CONFIRMED refunds (pending ones are not included). */
  refundedAmount?: number | null;
  /** Only on `GET payments/{id}`. */
  refunds?: Refund[] | null;
}

/** `GET payments/refunds` item; also `payments/{id}.refunds[]`. */
export interface Refund {
  id: number; paymentId: number; paymentCode?: string | null; contractId: number; contractCode?: string | null; customerName?: string | null;
  amount: number; reason: string; method: string; refundedAt: string; reference?: string | null; status: string;
  /** Requester: may not approve their own refund (separation of duties). */
  requestedBy?: number | null; requestedByName?: string | null; requestedAt?: string | null;
  decidedBy?: number | null; decidedByName?: string | null; decidedAt?: string | null; decisionNote?: string | null; rowVersion?: string | null;
}

export interface Contract extends Audited {
  code?: string; contractNumber?: string | null; contractType: string; parentContractId?: number | null; customerId: number; customerName?: string | null;
  opportunityId?: number | null; quotationId?: number | null; title: string; scope?: string | null; terms?: string | null; currency: string;
  subTotal: number; discountAmount: number; vatAmount: number; totalAmount: number; startDate?: string | null; endDate?: string | null;
  warrantyMonths?: number | null; warrantyEndDate?: string | null; maintenanceStartDate?: string | null; maintenanceEndDate?: string | null;
  status: string; signedAt?: string | null; signedByCustomer?: string | null; signedByCompany?: string | null; ownerUserId?: number | null; ownerName?: string | null;
  cancelReason?: string | null; items?: QuotationItem[]; paymentSchedules?: PaymentSchedule[]; payments?: Payment[];
  /** Set when a confirmed refund left a deployment-trigger installment unpaid after the project started. */
  deploymentConditionLostAt?: string | null;
}

export interface Notification {
  id: number; type: string; title: string; body?: string | null; link?: string | null; entityType?: string | null; entityId?: number | null; isRead: boolean; createdAt: string;
}
