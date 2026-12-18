import { useState } from 'react';
import { Plus } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { useAuth } from '@/lib/auth';
import { useListParams, usePaged } from '@/lib/hooks';
import { P } from '@/lib/permissions';
import type { Contact } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { Card, PageHeader } from '@/components/ui/Card';
import { Pagination } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { CustomerSelect } from '@/components/shared/pickers';
import { ContactFormDialog } from './ContactFormDialog';
import { ContactsTable } from './ContactsTable';

export default function ContactsPage() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const lp = useListParams();
  const list = usePaged<Contact>('contacts', lp.query);
  const [creating, setCreating] = useState(false);
  return (
    <div>
      <PageHeader title={t('contacts.title')} actions={can(P.CustomersUpdate) && <Button icon={<Plus className="h-4 w-4" />} onClick={() => setCreating(true)}>{t('contacts.create')}</Button>} />
      <Card bodyClassName="p-0">
        <FilterBar search={lp.params.search} onSearch={lp.setSearch} onReset={lp.reset}>
          <FilterItem label={t('contacts.customer')} className="w-64">
            <CustomerSelect value={lp.params.filters.customerId ? Number(lp.params.filters.customerId) : null} onChange={(id) => lp.setFilter('customerId', id ? String(id) : '')} />
          </FilterItem>
        </FilterBar>
        <ContactsTable rows={list.data?.items} loading={list.isLoading} error={list.error} showCustomer />
        {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
      </Card>
      <ContactFormDialog open={creating} onClose={() => setCreating(false)} />
    </div>
  );
}
