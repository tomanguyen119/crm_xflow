import { existsSync, readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';

/** Records created through the API by global-setup.ts for this run. */
export interface E2eData {
  run: string;
  customerId: number;
  projectId: number;
  projectName: string;
  portalEmail: string;
  portalPassword: string;
  campaignId: number | null;
}

export const E2E_DATA_FILE = fileURLToPath(new URL('./.state/e2e-data.json', import.meta.url));

export function readE2eData(): E2eData | null {
  return existsSync(E2E_DATA_FILE) ? (JSON.parse(readFileSync(E2E_DATA_FILE, 'utf8')) as E2eData) : null;
}
