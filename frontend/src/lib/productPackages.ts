import { roundAwayFromZero } from './quotation';

/**
 * Product packages / editions (backend XFlow.Crm.Core.Sales.ProductPackageRules, api/v1/product-packages): a versioned set of
 * modules of one product with a user tier, a list price and an optional maintenance %.
 */
export interface PackageModule { id: number; code: string; name: string; isActive: boolean }
export interface PackageVersion {
  id: number; packageId: number; versionNo: number; minUsers?: number | null; maxUsers?: number | null; listPrice: number; currency: string;
  maintenancePercent?: number | null; changeNote?: string | null; createdAt: string; createdByName?: string | null; isCurrent: boolean; modules?: PackageModule[];
}
export interface ProductPackage {
  id: number; code: string; productId: number; productCode?: string | null; productName?: string | null; productLine?: string | null; name: string; edition: string;
  description?: string | null; isActive: boolean; currentVersionNo: number; currentVersionId: number; minUsers?: number | null; maxUsers?: number | null; tierLabel?: string;
  listPrice: number; currency: string; maintenancePercent?: number | null; moduleCount: number; inUse: boolean; createdAt: string; updatedAt?: string | null;
  rowVersion?: string; modules?: PackageModule[] | null; versions?: PackageVersion[] | null;
}

export const MAX_PACKAGE_MODULES = 200;
export const MAX_USERS = 1_000_000;
export const PACKAGE_LINE_TYPES = ['LICENSE', 'MAINTENANCE'];

export interface PackageForm {
  code: string; name: string; edition: string; description: string; minUsers: string; maxUsers: string; listPrice: string; currency: string;
  maintenancePercent: string; moduleIds: number[]; changeNote: string; isActive: boolean;
}

export const emptyPackageForm = (): PackageForm => ({
  code: '', name: '', edition: '', description: '', minUsers: '', maxUsers: '', listPrice: '', currency: 'VND', maintenancePercent: '', moduleIds: [], changeNote: '', isActive: true,
});

export const packageToForm = (p: ProductPackage): PackageForm => ({
  code: p.code, name: p.name, edition: p.edition, description: p.description ?? '', minUsers: p.minUsers?.toString() ?? '', maxUsers: p.maxUsers?.toString() ?? '',
  listPrice: String(p.listPrice), currency: p.currency, maintenancePercent: p.maintenancePercent?.toString() ?? '', moduleIds: (p.modules ?? []).map((m) => m.id),
  changeNote: '', isActive: p.isActive,
});

const optInt = (s: string) => (s.trim() === '' ? null : Number(s));
const optNum = (s: string) => (s.trim() === '' ? null : Number(s));

/** Request body of POST / PUT product-packages. */
export const packageBody = (productId: number, f: PackageForm, rowVersion?: string) => ({
  code: f.code.trim(), productId, name: f.name.trim(), edition: f.edition.trim(), description: f.description.trim() || null,
  minUsers: optInt(f.minUsers), maxUsers: optInt(f.maxUsers), listPrice: optNum(f.listPrice), currency: f.currency.trim().toUpperCase(),
  maintenancePercent: optNum(f.maintenancePercent), moduleIds: f.moduleIds, changeNote: f.changeNote.trim() || null, isActive: f.isActive, rowVersion,
});

/** Field → i18n key (campaignX.packages.errors.*), mirror of ProductPackageRules.ValidateVersion + the required fields. */
export function validatePackageForm(f: PackageForm): Record<string, string> {
  const e: Record<string, string> = {};
  if (!f.code.trim()) e.code = 'validation.required';
  else if (!/^[A-Za-z0-9][A-Za-z0-9_.-]*$/.test(f.code.trim()) || f.code.trim().length > 50) e.code = 'campaignX.packages.errors.code';
  if (!f.name.trim()) e.name = 'validation.required';
  if (!f.edition.trim()) e.edition = 'validation.required';
  const isUsers = (s: string) => s.trim() === '' || (/^\d+$/.test(s.trim()) && Number(s) >= 1 && Number(s) <= MAX_USERS);
  if (!isUsers(f.minUsers)) e.minUsers = 'campaignX.packages.errors.users';
  if (!isUsers(f.maxUsers)) e.maxUsers = 'campaignX.packages.errors.users';
  else if (!e.minUsers && f.minUsers.trim() && f.maxUsers.trim() && Number(f.maxUsers) < Number(f.minUsers)) e.maxUsers = 'campaignX.packages.errors.tier';
  const price = Number(f.listPrice);
  if (f.listPrice.trim() === '') e.listPrice = 'validation.required';
  else if (!Number.isFinite(price) || price < 0 || roundAwayFromZero(price, 2) !== price) e.listPrice = 'campaignX.packages.errors.price';
  if (!/^[A-Za-z]{3}$/.test(f.currency.trim())) e.currency = 'campaignX.packages.errors.currency';
  if (f.maintenancePercent.trim() !== '') {
    const m = Number(f.maintenancePercent);
    if (!Number.isFinite(m) || m < 0 || m > 100) e.maintenancePercent = 'campaignX.packages.errors.maintenance';
  }
  if (f.moduleIds.length === 0) e.moduleIds = 'campaignX.packages.errors.modules';
  else if (f.moduleIds.length > MAX_PACKAGE_MODULES) e.moduleIds = 'campaignX.packages.errors.tooManyModules';
  return e;
}

/** Whether saving the form creates a new package version (mirror of ProductPackageRules.ContentChanged). */
export function contentChanged(p: ProductPackage, f: PackageForm): boolean {
  const sameModules = (() => {
    const a = [...new Set((p.modules ?? []).map((m) => m.id))].sort((x, y) => x - y);
    const b = [...new Set(f.moduleIds)].sort((x, y) => x - y);
    return a.length === b.length && a.every((v, i) => v === b[i]);
  })();
  return (p.minUsers ?? null) !== optInt(f.minUsers) || (p.maxUsers ?? null) !== optInt(f.maxUsers) || p.listPrice !== optNum(f.listPrice)
    || p.currency !== f.currency.trim().toUpperCase() || (p.maintenancePercent ?? null) !== optNum(f.maintenancePercent) || !sameModules;
}

/** Unit price of a package quotation line: list price (licence) or list price × maintenance % (package %, else the product's). */
export function packageLinePrice(itemType: string, p: Pick<ProductPackage, 'listPrice' | 'maintenancePercent' | 'currency'>, productMaintenancePercent?: number | null): number | null {
  if (itemType === 'LICENSE') return p.listPrice;
  const pct = p.maintenancePercent ?? productMaintenancePercent;
  if (itemType !== 'MAINTENANCE' || pct === null || pct === undefined) return null;
  return roundAwayFromZero((p.listPrice * pct) / 100, p.currency === 'VND' ? 0 : 2);
}

/** "1–50", "≥ 51", "≤ 50", "∞" plus the unit (translated by the caller). */
export function tierText(min: number | null | undefined, max: number | null | undefined): { key: 'range' | 'from' | 'upTo' | 'unlimited'; min?: number; max?: number } {
  if (min && max) return { key: 'range', min, max };
  if (min) return { key: 'from', min };
  if (max) return { key: 'upTo', max };
  return { key: 'unlimited' };
}
