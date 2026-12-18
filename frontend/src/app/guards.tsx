import type { ReactNode } from 'react';
import { Navigate, useLocation } from 'react-router-dom';
import { useAuth } from '@/lib/auth';
import type { PermissionRequirement } from '@/lib/permissions';
import { LoadingState } from '@/components/ui/states';
import { PermissionDeniedPage } from '@/pages/auth/StatusPages';

export function RequireAuth({ children }: { children: ReactNode }) {
  const { user, initializing } = useAuth();
  const loc = useLocation();
  if (initializing) return <div className="flex h-screen items-center justify-center"><LoadingState /></div>;
  if (!user) return <Navigate to="/login" replace state={{ from: loc.pathname + loc.search }} />;
  return <>{children}</>;
}

export function RequirePerm({ perm, children }: { perm: PermissionRequirement; children: ReactNode }) {
  const { can } = useAuth();
  return can(perm) ? <>{children}</> : <PermissionDeniedPage />;
}
