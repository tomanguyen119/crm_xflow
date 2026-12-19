/** Fixed document types of a deployment project (ProjectDocumentTypes.cs / CK_ProjectDocuments_DocType). */
export const ProjectDocumentTypes = [
  'CONTRACT', 'APPENDIX', 'SURVEY', 'BRD', 'DESIGN', 'MEETING_MINUTES', 'TRAINING_MINUTES', 'SAMPLE_DATA', 'IMPORT_FILE', 'USER_GUIDE', 'ACCEPTANCE',
  'HANDOVER', 'OTHER',
] as const;
export type ProjectDocumentType = (typeof ProjectDocumentTypes)[number];

/** A project document (staff view): the latest version of a file, or one version in its history. */
export interface ProjectDocument {
  fileId: number; projectId: number; rootFileId: number; fileName: string; contentType: string; sizeBytes: number; scanStatus: string;
  versionNo: number; previousFileId?: number | null; docType?: ProjectDocumentType | null; phaseId?: number | null; phaseCode?: string | null;
  phaseName?: string | null; phaseSortOrder?: number | null; title?: string | null; visibility: 'INTERNAL' | 'CUSTOMER'; uploadedByCustomer: boolean;
  sharedAt?: string | null; sharedByName?: string | null; createdAt: string; createdByName?: string | null;
  folderId?: number | null; folderName?: string | null; accessRoles?: string[]; accessUserIds?: number[]; isRestricted?: boolean;
  /** Concurrency token (base64) sent back on classify/share. */
  rowVersion?: string | null;
}

/** A user-defined folder of project documents (tree, at most 3 levels). */
export interface ProjectFolder { id: number; projectId: number; parentId?: number | null; name: string; depth: number; sortOrder: number; documentCount: number; childCount: number }

/** A document shared with the customer (portal). */
export interface PortalDocument {
  fileId: number; fileName: string; contentType: string; sizeBytes: number; versionNo: number; docType: ProjectDocumentType; phaseId?: number | null;
  phaseName?: string | null; phaseSortOrder?: number | null; title?: string | null; sharedAt?: string | null; createdAt: string;
}
