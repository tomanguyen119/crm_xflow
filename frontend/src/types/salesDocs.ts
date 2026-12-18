/** Sales documents: quotation e-mail / tracking, contract e-signature and appendices, payment proofs, bank statements. */

export interface QuotationEmailTemplate { id: number; code: string; language: string; name: string; subject?: string | null }

export interface QuotationEmailResult { contactId?: number | null; recipient: string; status: string; blockReason?: string | null; error?: string | null; deliveryLogId?: number | null }
export interface SendQuotationEmailResponse { results: QuotationEmailResult[]; sentCount: number; quotationStatus: string }

export interface QuotationLink {
  id: number; contactId?: number | null; contactName?: string | null; recipientEmail?: string | null; language: string; expiresAt: string;
  revokedAt?: string | null; createdAt: string; createdByName?: string | null; viewCount: number; lastViewedAt?: string | null; isActive: boolean;
}
export interface QuotationEmail {
  id: number; contactId?: number | null; contactName?: string | null; recipient: string; templateCode: string; language: string; subject?: string | null;
  status: string; blockReason?: string | null; error?: string | null; attachedPdf: boolean; linkId?: number | null; sentAt: string; sentByName?: string | null;
}
export interface QuotationView { id: number; linkId: number; kind: 'VIEW' | 'PDF' | string; viewedAt: string; recipientEmail?: string | null; viewer?: string | null; userAgent?: string | null }
export interface QuotationTracking {
  viewCount: number; pdfDownloadCount: number; firstViewedAt?: string | null; lastViewedAt?: string | null;
  links: QuotationLink[]; emails: QuotationEmail[]; recentViews: QuotationView[];
}
export interface QuotationLinkCreated { id: number; url: string; expiresAt: string }

export interface ESignSetup { configured: boolean; provider?: string | null; callbackConfigured: boolean; callbackPath: string; requiredSettings: string[] }
export interface ESignSigner { fullName: string; email: string; phone?: string | null; role: 'CUSTOMER' | 'COMPANY' | string }
export interface ESignRequest {
  id: number; contractId: number; provider: string; documentId: string; fileId?: number | null; fileName: string; signers: ESignSigner[]; signingUrl?: string | null;
  status: string; signedAt?: string | null; lastError?: string | null; lastCheckedAt?: string | null; completedAt?: string | null; requestedAt: string; requestedByName?: string | null;
}

export interface ContractAppendixItem { id?: number; lineNumber?: number; itemDescription: string; oldValue?: string | null; newValue: string; amountDelta: number }
export interface ContractAppendix {
  id: number; contractId: number; contractCode?: string | null; currency: string; appendixNumber: string; title: string; effectiveDate: string; reason: string;
  valueDelta: number; status: string; submittedAt?: string | null; submittedBy?: number | null; submittedByName?: string | null; decidedAt?: string | null;
  decidedByName?: string | null; decisionNote?: string | null; createdAt: string; createdBy?: number | null; createdByName?: string | null;
  items?: ContractAppendixItem[]; rowVersion?: string | null;
}

export interface PaymentProof {
  id: number; contractId: number; contractCode?: string | null; paymentScheduleId: number; installmentNo: number; installmentName?: string | null;
  customerId: number; customerName?: string | null; amount: number; currency: string; paidAt: string; referenceNo?: string | null; note?: string | null;
  status: string; paymentId?: number | null; paymentCode?: string | null; rejectReason?: string | null; submittedByName?: string | null; createdAt: string;
  processedAt?: string | null; processedByName?: string | null; fileCount: number;
}

export interface BankTransaction {
  id: number; externalTransactionId: string; amount: number; currency: string; transactionAt: string; description?: string | null; accountNumber?: string | null;
  referenceNo?: string | null; status: string; matchNote?: string | null; contractId?: number | null; contractCode?: string | null; paymentId?: number | null;
  receivedAt: string; resolvedAt?: string | null; source: string; importId?: number | null;
}

export const BANK_FIELDS = ['transactionAt', 'amount', 'credit', 'debit', 'description', 'referenceNo', 'transactionId', 'accountNumber'] as const;
export type BankField = (typeof BANK_FIELDS)[number];
export type BankMapping = Partial<Record<BankField, number | null>> & { dateFormat?: string | null; currency?: string | null };

export interface BankStatementPreview { fileName: string; headers: string[]; sampleRows: string[][]; totalRows: number; suggestedMapping: Partial<Record<BankField, number>>; dateFormats: string[] }
export interface BankStatementImportResult { importId: number; totalRows: number; imported: number; duplicates: number; skippedDebits: number; errors: { row: number; message: string }[] }
export interface BankStatementImport { id: number; fileName: string; accountNumber?: string | null; totalRows: number; importedCount: number; duplicateCount: number; skippedCount: number; errorCount: number; createdAt: string; createdByName?: string | null }
export interface BankMatchSuggestion {
  contractId: number; contractCode: string; contractNumber?: string | null; customerId: number; customerName: string; paymentScheduleId: number; installmentNo: number;
  installmentName: string; amount: number; remaining: number; dueDate?: string | null; score: number; reasons: string[];
}
