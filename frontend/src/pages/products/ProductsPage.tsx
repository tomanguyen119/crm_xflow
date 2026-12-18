import { useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { Plus } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { useAuth } from '@/lib/auth';
import { ProductLines } from '@/lib/codes';
import { useListParams, usePaged } from '@/lib/hooks';
import { useEnumLabel } from '@/lib/i18n-helpers';
import { P } from '@/lib/permissions';
import type { Product } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { Card, PageHeader } from '@/components/ui/Card';
import { DataTable, Pagination } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { EnumSelect, Select } from '@/components/ui/form';
import { BoolBadge } from '@/components/ui/Badge';
import { ProductFormDialog } from './ProductFormDialog';

export default function ProductsPage() {
  const { t } = useTranslation();
  const label = useEnumLabel();
  const { can } = useAuth();
  const nav = useNavigate();
  const lp = useListParams({ pageSize: 50 });
  const list = usePaged<Product>('products', lp.query);
  const [creating, setCreating] = useState(false);
  const f = lp.params.filters;
  return (
    <div>
      <PageHeader title={t('products.title')} actions={can(P.ProductsManage) && <Button icon={<Plus className="h-4 w-4" />} onClick={() => setCreating(true)}>{t('products.create')}</Button>} />
      <Card bodyClassName="p-0">
        <FilterBar search={lp.params.search} onSearch={lp.setSearch} onReset={lp.reset}>
          <FilterItem label={t('products.productLine')}><EnumSelect group="productLine" codes={ProductLines} placeholder={t('common.all')} value={f.productLine ?? ''} onChange={(e) => lp.setFilter('productLine', e.target.value)} /></FilterItem>
          <FilterItem label={t('common.status')}>
            <Select value={f.isActive ?? ''} onChange={(e) => lp.setFilter('isActive', e.target.value)}>
              <option value="">{t('common.all')}</option><option value="true">{t('common.active')}</option><option value="false">{t('common.inactive')}</option>
            </Select>
          </FilterItem>
        </FilterBar>
        <DataTable<Product>
          rows={list.data?.items} loading={list.isLoading} error={list.error} onRetry={() => void list.refetch()} onRowClick={(p) => nav(`/products/${p.id}`)}
          columns={[
            { key: 'code', header: t('common.code'), render: (p) => <span className="font-mono text-xs">{p.code}</span> },
            { key: 'name', header: t('common.name'), render: (p) => <span className="font-medium text-slate-800">{p.name}</span> },
            { key: 'productLine', header: t('products.productLine'), render: (p) => label('productLine', p.productLine) },
            { key: 'category', header: t('products.category'), render: (p) => label('productCategory', p.category) },
            { key: 'licenseModel', header: t('products.licenseModel'), render: (p) => label('licenseModel', p.licenseModel) },
            { key: 'version', header: t('products.version') },
            { key: 'isActive', header: t('common.status'), render: (p) => <BoolBadge value={p.isActive} yes={t('common.active')} no={t('common.inactive')} /> },
          ]}
        />
        {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
      </Card>
      <ProductFormDialog open={creating} onClose={() => setCreating(false)} onSaved={(id) => nav(`/products/${id}`)} />
    </div>
  );
}
