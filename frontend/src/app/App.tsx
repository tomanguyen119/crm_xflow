import { lazy, type ComponentType, type LazyExoticComponent } from 'react';
import { Navigate, Route, Routes } from 'react-router-dom';
import LoginPage from '@/pages/auth/LoginPage';
import { NotFoundPage } from '@/pages/auth/StatusPages';
import { AppLayout } from '@/components/layout/AppLayout';
import { useAuth } from '@/lib/auth';
import { P, type PermissionRequirement } from '@/lib/permissions';
import { RequireAuth, RequirePerm } from './guards';
import { appRoutesExtra, portalRoutes } from './routes-extra';
import { PortalLayout } from '@/pages/portal/PortalLayout';

const DashboardPage = lazy(() => import('@/pages/dashboard/DashboardPage'));
const page = (f: () => Promise<{ default: ComponentType }>) => lazy(f);

export interface AppRoute { path: string; perm?: PermissionRequirement; element: LazyExoticComponent<ComponentType> | (() => JSX.Element) }

const routes: AppRoute[] = [
  { path: '/', perm: P.DashboardView, element: () => <DashboardPage kind="executive" /> },
  { path: '/dashboard/sales', perm: P.DashboardView, element: () => <DashboardPage kind="sales" /> },
  { path: '/dashboard/marketing', perm: P.DashboardView, element: () => <DashboardPage kind="marketing" /> },
  { path: '/leads', perm: P.LeadsView, element: page(() => import('@/pages/leads/LeadsPage')) },
  { path: '/leads/:id', perm: P.LeadsView, element: page(() => import('@/pages/leads/LeadDetailPage')) },
  { path: '/customers', perm: P.CustomersView, element: page(() => import('@/pages/customers/CustomersPage')) },
  { path: '/customers/:id', perm: P.CustomersView, element: page(() => import('@/pages/customers/CustomerDetailPage')) },
  { path: '/contacts', perm: P.CustomersView, element: page(() => import('@/pages/customers/ContactsPage')) },
  { path: '/opportunities', perm: P.OpportunitiesView, element: page(() => import('@/pages/opportunities/OpportunitiesPage')) },
  { path: '/opportunities/:id', perm: P.OpportunitiesView, element: page(() => import('@/pages/opportunities/OpportunityDetailPage')) },
  { path: '/tasks', perm: P.TasksView, element: page(() => import('@/pages/tasks/MyTasksPage')) },
  { path: '/products', perm: P.ProductsView, element: page(() => import('@/pages/products/ProductsPage')) },
  { path: '/products/:id', perm: P.ProductsView, element: page(() => import('@/pages/products/ProductDetailPage')) },
  { path: '/price-lists', perm: P.ProductsView, element: page(() => import('@/pages/products/PriceListsPage')) },
  { path: '/price-lists/:id', perm: P.ProductsView, element: page(() => import('@/pages/products/PriceListDetailPage')) },
  { path: '/quotations', perm: P.QuotationsView, element: page(() => import('@/pages/quotations/QuotationsPage')) },
  { path: '/quotations/new', perm: P.QuotationsCreate, element: page(() => import('@/pages/quotations/QuotationEditorPage')) },
  { path: '/quotations/:id', perm: P.QuotationsView, element: page(() => import('@/pages/quotations/QuotationDetailPage')) },
  { path: '/quotations/:id/edit', perm: P.QuotationsUpdate, element: page(() => import('@/pages/quotations/QuotationEditorPage')) },
  { path: '/contracts', perm: P.ContractsView, element: page(() => import('@/pages/contracts/ContractsPage')) },
  { path: '/contracts/new', perm: P.ContractsCreate, element: page(() => import('@/pages/contracts/ContractWizardPage')) },
  { path: '/contracts/:id', perm: P.ContractsView, element: page(() => import('@/pages/contracts/ContractDetailPage')) },
  { path: '/payments', perm: P.PaymentsView, element: page(() => import('@/pages/payments/PaymentsPage')) },
  { path: '/payments/refunds', perm: P.PaymentsView, element: page(() => import('@/pages/payments/RefundsPage')) },
  { path: '/payments/bank-transactions', perm: P.PaymentsView, element: page(() => import('@/pages/payments/BankTransactionsPage')) },
  { path: '/payments/:id', perm: P.PaymentsView, element: page(() => import('@/pages/payments/PaymentDetailPage')) },
  { path: '/receivables', perm: P.ReceivablesView, element: page(() => import('@/pages/payments/ReceivablesPage')) },
  ...appRoutesExtra,
];

/** Customer (portal) users never see the staff app. */
function StaffOnly({ children }: { children: JSX.Element }) {
  const { user } = useAuth();
  if (user?.userType === 'CUSTOMER') return <Navigate to="/portal" replace />;
  return children;
}

export function App() {
  return (
    <Routes>
      <Route path="/login" element={<LoginPage />} />
      <Route element={<RequireAuth><StaffOnly><AppLayout /></StaffOnly></RequireAuth>}>
        {routes.map((r) => {
          const El = r.element;
          return <Route key={r.path} path={r.path} element={r.perm ? <RequirePerm perm={r.perm}><El /></RequirePerm> : <El />} />;
        })}
        <Route path="*" element={<NotFoundPage />} />
      </Route>
      <Route path="/portal" element={<RequireAuth><PortalLayout /></RequireAuth>}>
        {portalRoutes.map((r) => {
          const El = r.element;
          return <Route key={r.path} index={r.path === ''} path={r.path || undefined} element={r.perm ? <RequirePerm perm={r.perm}><El /></RequirePerm> : <El />} />;
        })}
        <Route path="*" element={<NotFoundPage />} />
      </Route>
    </Routes>
  );
}
