import { useState } from 'react';
import { useNavigate, useParams } from 'react-router-dom';
import { Pencil, Plus, Trash2 } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { formatDate, formatMoney } from '@/lib/format';
import { useApiMutation, useApiQuery, usePaged } from '@/lib/hooks';
import { P } from '@/lib/permissions';
import type { Contact, Contract, Customer, Opportunity, Quotation } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { Card, InfoGrid, PageHeader } from '@/components/ui/Card';
import { DataTable } from '@/components/ui/DataTable';
import { StatusBadge } from '@/components/ui/Badge';
import { ConfirmDialog } from '@/components/ui/Modal';
import { QueryView } from '@/components/ui/states';
import { Tabs } from '@/components/ui/Tabs';
import { ActivityTimeline } from '@/components/shared/ActivityTimeline';
import { FilesPanel } from '@/components/shared/FilesPanel';
import { CustomerTrainingHistory } from '@/components/delivery/CustomerTrainingHistory';
import { Customer360Panel } from '@/components/customerSuccess/Customer360Panel';
import { TrialsPanel } from '@/components/integrationX/TrialsPanel';
import { TasksPanel } from '@/components/shared/TasksPanel';
import { CustomerAddressesPanel } from '@/components/deliveryX/CustomerAddressesPanel';
import { useUserName } from '@/components/shared/pickers';
import { OpportunityFormDialog } from '@/pages/opportunities/OpportunityFormDialog';
import { CustomerFormDialog } from './CustomerFormDialog';
import { ContactFormDialog } from './ContactFormDialog';
import { ContactsTable } from './ContactsTable';

export default function CustomerDetailPage() {
  const { id } = useParams();
  const customerId = Number(id);
  const { t } = useTranslation();
  const { can } = useAuth();
  const nav = useNavigate();
  const userName = useUserName();
  const [tab, setTab] = useState('overview');
  const [dialog, setDialog] = useState<null | 'edit' | 'contact' | 'opp' | 'delete'>(null);
  const q = useApiQuery<Customer>(['customers', customerId], `customers/${customerId}`);
  const contacts = usePaged<Contact>('contacts', { customerId, page: 1, pageSize: 100 }, tab === 'contacts' && !q.data?.contacts);
  const opps = usePaged<Opportunity>('opportunities', { customerId, page: 1, pageSize: 100 }, tab === 'opportunities' && can(P.OpportunitiesView));
  const quotes = usePaged<Quotation>('quotations', { customerId, page: 1, pageSize: 100 }, tab === 'quotations' && can(P.QuotationsView));
  const contracts = usePaged<Contract>('contracts', { customerId, page: 1, pageSize: 100 }, tab === 'contracts' && can(P.ContractsView));
  const remove = useApiMutation({ fn: () => api.del(`customers/${customerId}`), invalidate: [['customers']], success: t('common.deleted'), onSuccess: () => nav('/customers') });

  return (
    <QueryView query={q}>
      {(c) => {
        const contactRows = c.contacts ?? contacts.data?.items;
        const oppRows = opps.data?.items ?? c.opportunities;
        const contractRows = contracts.data?.items ?? c.contracts;
        return (
          <div>
            <PageHeader
              backTo="/customers"
              title={<span className="flex items-center gap-2">{c.name}<StatusBadge group="customerStatus" code={c.status} /></span>}
              subtitle={[c.code, c.taxCode, t('customers.view360')].filter(Boolean).join(' · ')}
              actions={<>
                {can(P.CustomersUpdate) && <Button variant="secondary" icon={<Pencil className="h-4 w-4" />} onClick={() => setDialog('edit')}>{t('common.edit')}</Button>}
                {can(P.OpportunitiesCreate) && <Button icon={<Plus className="h-4 w-4" />} onClick={() => setDialog('opp')}>{t('opportunities.create')}</Button>}
                {can(P.CustomersDelete) && <Button variant="ghost" icon={<Trash2 className="h-4 w-4 text-red-500" />} onClick={() => setDialog('delete')} aria-label={t('common.delete')} />}
              </>}
            />
            <Tabs active={tab} onChange={setTab} tabs={[
              { key: 'overview', label: t('customers.overview') },
              { key: 'success360', label: t('customerSuccess.tab360') },
              { key: 'contacts', label: t('customers.contacts'), count: c.contacts?.length },
              { key: 'addresses', label: t('deliveryX.addresses.title') },
              { key: 'opportunities', label: t('customers.opportunities'), count: c.opportunities?.length, hidden: !can(P.OpportunitiesView) },
              { key: 'quotations', label: t('customers.quotations'), hidden: !can(P.QuotationsView) },
              { key: 'contracts', label: t('customers.contracts'), count: c.contracts?.length, hidden: !can(P.ContractsView) },
              ...(can(P.ActivitiesManage) ? [{ key: 'activities', label: t('customers.activities') }] : []),
              { key: 'trials', label: t('integrationX.trials.title') },
              { key: 'trainings', label: t('projectMeetings.trainingHistory') },
              { key: 'files', label: t('customers.files') },
            ]} />
            {tab === 'overview' && (
              <div className="grid grid-cols-1 gap-4 xl:grid-cols-3">
                <Card title={t('customers.overview')} className="xl:col-span-2">
                  <InfoGrid cols={3} items={[
                    { label: t('customers.name'), value: c.name },
                    { label: t('customers.taxCode'), value: c.taxCode },
                    { label: t('customers.industry'), value: c.industry },
                    { label: t('customers.companySize'), value: c.companySize },
                    { label: t('customers.employeeCount'), value: c.employeeCount },
                    { label: t('customers.website'), value: c.website },
                    { label: t('common.phone'), value: c.phone },
                    { label: t('common.email'), value: c.email },
                    { label: t('customers.province'), value: c.province },
                    { label: t('common.address'), value: c.address },
                    { label: t('customers.legalRepresentative'), value: c.legalRepresentative },
                    { label: t('common.owner'), value: userName(c.ownerUserId, c.ownerName) },
                    { label: t('common.createdAt'), value: formatDate(c.createdAt) },
                    { label: t('customers.notes'), value: c.notes && <span className="whitespace-pre-wrap">{c.notes}</span>, full: true },
                  ]} />
                </Card>
                <div className="space-y-4">
                  <Card title={t('customers.opportunities')}>
                    <div className="text-2xl font-semibold">{c.opportunities?.length ?? '—'}</div>
                    <div className="text-sm text-slate-500">{formatMoney((c.opportunities ?? []).filter((o) => o.stage !== 'LOST').reduce((a, o) => a + (o.estimatedValue ?? 0), 0))}</div>
                  </Card>
                  <Card title={t('customers.contracts')}>
                    <div className="text-2xl font-semibold">{c.contracts?.length ?? '—'}</div>
                    <div className="text-sm text-slate-500">{formatMoney((c.contracts ?? []).filter((x) => x.status !== 'CANCELLED').reduce((a, x) => a + (x.totalAmount ?? 0), 0))}</div>
                  </Card>
                  <TasksPanel entityType="CUSTOMER" entityId={c.id} />
                </div>
              </div>
            )}
            {tab === 'contacts' && (
              <Card bodyClassName="p-0" title={t('customers.contacts')} actions={can(P.CustomersUpdate) && <Button size="sm" icon={<Plus className="h-4 w-4" />} onClick={() => setDialog('contact')}>{t('contacts.create')}</Button>}>
                <ContactsTable rows={contactRows} loading={!c.contacts && contacts.isLoading} error={contacts.error} customerId={c.id} />
              </Card>
            )}
            {tab === 'opportunities' && (
              <Card bodyClassName="p-0">
                <DataTable<Opportunity> rows={oppRows} loading={opps.isLoading && !c.opportunities} error={opps.error} onRowClick={(o) => nav(`/opportunities/${o.id}`)} columns={[
                  { key: 'code', header: t('common.code'), render: (o) => <span className="font-mono text-xs">{o.code}</span> },
                  { key: 'name', header: t('opportunities.name') },
                  { key: 'stage', header: t('opportunities.stage'), render: (o) => <StatusBadge group="stage" code={o.stage} /> },
                  { key: 'estimatedValue', header: t('opportunities.estimatedValue'), align: 'right', render: (o) => formatMoney(o.estimatedValue) },
                  { key: 'expectedCloseDate', header: t('opportunities.expectedCloseDate'), render: (o) => formatDate(o.expectedCloseDate) },
                  { key: 'owner', header: t('common.owner'), render: (o) => userName(o.ownerUserId, o.ownerName) },
                ]} />
              </Card>
            )}
            {tab === 'quotations' && (
              <Card bodyClassName="p-0">
                <DataTable<Quotation> rows={quotes.data?.items} loading={quotes.isLoading} error={quotes.error} onRowClick={(x) => nav(`/quotations/${x.id}`)} columns={[
                  { key: 'code', header: t('common.code'), render: (x) => <span className="font-mono text-xs">{x.code} v{x.versionNo}</span> },
                  { key: 'title', header: t('quotations.titleField') },
                  { key: 'status', header: t('common.status'), render: (x) => <StatusBadge group="quotationStatus" code={x.status} /> },
                  { key: 'issueDate', header: t('quotations.issueDate'), render: (x) => formatDate(x.issueDate) },
                  { key: 'totalAmount', header: t('quotations.totalAmount'), align: 'right', render: (x) => formatMoney(x.totalAmount, x.currency) },
                ]} />
              </Card>
            )}
            {tab === 'contracts' && (
              <Card bodyClassName="p-0">
                <DataTable<Contract> rows={contractRows} loading={contracts.isLoading && !c.contracts} error={contracts.error} onRowClick={(x) => nav(`/contracts/${x.id}`)} columns={[
                  { key: 'code', header: t('common.code'), render: (x) => <span className="font-mono text-xs">{x.code}</span> },
                  { key: 'title', header: t('contracts.titleField') },
                  { key: 'status', header: t('common.status'), render: (x) => <StatusBadge group="contractStatus" code={x.status} /> },
                  { key: 'startDate', header: t('contracts.startDate'), render: (x) => formatDate(x.startDate) },
                  { key: 'totalAmount', header: t('common.total'), align: 'right', render: (x) => formatMoney(x.totalAmount, x.currency) },
                ]} />
              </Card>
            )}
            {tab === 'activities' && <ActivityTimeline entityType="CUSTOMER" entityId={c.id} customerId={c.id} byCustomer />}
            {tab === 'success360' && <Customer360Panel customerId={c.id} />}
            {tab === 'addresses' && <CustomerAddressesPanel customerId={c.id} />}
            {tab === 'trials' && <TrialsPanel customerId={c.id} />}
            {tab === 'trainings' && <CustomerTrainingHistory customerId={c.id} />}
            {tab === 'files' && <FilesPanel entityType="CUSTOMER" entityId={c.id} canUpload={can(P.CustomersUpdate)} />}
            <CustomerFormDialog open={dialog === 'edit'} onClose={() => setDialog(null)} customer={c} />
            <ContactFormDialog open={dialog === 'contact'} onClose={() => setDialog(null)} customerId={c.id} />
            <OpportunityFormDialog open={dialog === 'opp'} onClose={() => setDialog(null)} customerId={c.id} customerName={c.name} />
            <ConfirmDialog open={dialog === 'delete'} onClose={() => setDialog(null)} danger loading={remove.isPending} onConfirm={() => remove.mutate()} />
          </div>
        );
      }}
    </QueryView>
  );
}
