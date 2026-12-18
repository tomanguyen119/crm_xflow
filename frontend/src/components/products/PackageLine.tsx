import { useTranslation } from 'react-i18next';
import { Package } from 'lucide-react';
import type { Paged } from '@/lib/api';
import { formatMoney } from '@/lib/format';
import { normalizePaged, useApiQuery } from '@/lib/hooks';
import type { ProductPackage } from '@/lib/productPackages';
import { Badge } from '@/components/ui/Badge';
import { Select } from '@/components/ui/form';

/** Active packages (quotation editor). */
export function useActivePackages(enabled = true) {
  const q = useApiQuery<Paged<ProductPackage>>(['product-packages', 'active'], enabled ? 'product-packages' : null, { isActive: true, pageSize: 200 });
  return { ...q, packages: q.data ? normalizePaged(q.data).items : [] };
}

/** Picks a package for a quotation line; the caller fills product / price / description from it. */
export function PackageSelect({ value, packages, onChange, disabled }: { value: number | null | undefined; packages: ProductPackage[]; onChange: (p: ProductPackage | null) => void; disabled?: boolean }) {
  const { t } = useTranslation();
  const known = packages.some((p) => p.id === value);
  return (
    <Select aria-label={t('campaignX.packages.pick')} value={value ?? ''} disabled={disabled} onChange={(e) => onChange(packages.find((p) => p.id === Number(e.target.value)) ?? null)}>
      <option value="">{t('campaignX.packages.noPackage')}</option>
      {value && !known && <option value={value}>{t('campaignX.packages.unavailable', { id: value })}</option>}
      {packages.map((p) => <option key={p.id} value={p.id}>{`${p.code} · ${p.name} (${formatMoney(p.listPrice, p.currency)})`}</option>)}
    </Select>
  );
}

interface PackageInfo { packageId?: number | null; packageCode?: string | null; packageName?: string | null; packageVersionNo?: number | null; parentItemId?: number | null }

/** Package of a quotation / contract line: "Gói X v2", or "thuộc gói X" on a module line expanded from it. */
export function PackageLineTag({ item }: { item: PackageInfo }) {
  const { t } = useTranslation();
  if (!item.packageId) return null;
  if (item.parentItemId) return <span className="text-[11px] text-slate-500" data-testid="package-child">↳ {t('campaignX.packages.partOf', { name: item.packageName ?? item.packageCode })}</span>;
  return (
    <Badge tone="brand" className="mt-0.5">
      <Package className="mr-1 h-3 w-3" />{t('campaignX.packages.lineTag', { code: item.packageCode ?? '', version: item.packageVersionNo ?? '' })}
    </Badge>
  );
}
