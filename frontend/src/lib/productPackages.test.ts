import { describe, expect, it } from 'vitest';
import { contentChanged, emptyPackageForm, packageBody, packageLinePrice, packageToForm, tierText, validatePackageForm, type ProductPackage } from './productPackages';

const pkg: ProductPackage = {
  id: 7, code: 'HRO-STD', productId: 3, name: 'HrOnline Standard', edition: 'Standard', isActive: true, currentVersionNo: 2, currentVersionId: 12,
  minUsers: 1, maxUsers: 50, listPrice: 120_000_000, currency: 'VND', maintenancePercent: 18, moduleCount: 2, inUse: false, createdAt: '2026-12-01T00:00:00',
  rowVersion: 'AAA', modules: [{ id: 1, code: 'HR', name: 'Hồ sơ', isActive: true }, { id: 2, code: 'PAY', name: 'Lương', isActive: true }],
};

describe('product package form', () => {
  it('validates like the server', () => {
    expect(Object.keys(validatePackageForm(emptyPackageForm()))).toEqual(['code', 'name', 'edition', 'listPrice', 'moduleIds']);
    const f = { ...packageToForm(pkg), code: 'bad code', minUsers: '60', maxUsers: '50', listPrice: '1.234', currency: 'VN', maintenancePercent: '120' };
    expect(validatePackageForm(f)).toEqual({
      code: 'campaignX.packages.errors.code', maxUsers: 'campaignX.packages.errors.tier', listPrice: 'campaignX.packages.errors.price',
      currency: 'campaignX.packages.errors.currency', maintenancePercent: 'campaignX.packages.errors.maintenance',
    });
    expect(validatePackageForm(packageToForm(pkg))).toEqual({});
  });

  it('builds the request body and detects content changes (new version)', () => {
    const f = packageToForm(pkg);
    expect(packageBody(3, { ...f, maxUsers: '', currency: 'vnd', description: ' ' }, 'AAA')).toMatchObject({ productId: 3, maxUsers: null, currency: 'VND', description: null, listPrice: 120_000_000, rowVersion: 'AAA' });
    expect(contentChanged(pkg, { ...f, name: 'Khác' })).toBe(false);
    expect(contentChanged(pkg, { ...f, moduleIds: [2, 1, 1] })).toBe(false);
    expect(contentChanged(pkg, { ...f, moduleIds: [1] })).toBe(true);
    expect(contentChanged(pkg, { ...f, listPrice: '130000000' })).toBe(true);
    expect(contentChanged(pkg, { ...f, maintenancePercent: '' })).toBe(true);
  });

  it('prices package lines and labels tiers', () => {
    expect(packageLinePrice('LICENSE', pkg)).toBe(120_000_000);
    expect(packageLinePrice('MAINTENANCE', { ...pkg, listPrice: 99_999_999 })).toBe(18_000_000);
    expect(packageLinePrice('MAINTENANCE', { ...pkg, maintenancePercent: null }, 20)).toBe(24_000_000);
    expect(packageLinePrice('MAINTENANCE', { ...pkg, maintenancePercent: null })).toBeNull();
    expect(packageLinePrice('TRAINING', pkg)).toBeNull();
    expect(tierText(1, 50)).toEqual({ key: 'range', min: 1, max: 50 });
    expect(tierText(51, null).key).toBe('from');
    expect(tierText(null, 50).key).toBe('upTo');
    expect(tierText(null, undefined).key).toBe('unlimited');
  });
});
