import type { ReactNode } from 'react';
import { AlertTriangle, Inbox, Loader2, ShieldOff } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { ApiError } from '@/lib/api';
import { errorMessage } from '@/lib/errors';
import { Button } from './Button';

export function Spinner({ className = 'h-5 w-5' }: { className?: string }) {
  return <Loader2 className={`animate-spin text-brand-600 ${className}`} />;
}

export function LoadingState({ label }: { label?: string }) {
  const { t } = useTranslation();
  return (
    <div className="flex items-center justify-center gap-2 py-12 text-sm text-slate-500" data-testid="loading">
      <Spinner /> {label ?? t('common.loading')}
    </div>
  );
}

export function EmptyState({ message, action }: { message?: ReactNode; action?: ReactNode }) {
  const { t } = useTranslation();
  return (
    <div className="flex flex-col items-center justify-center gap-2 py-12 text-center text-sm text-slate-500">
      <Inbox className="h-8 w-8 text-slate-300" />
      <div>{message ?? t('common.empty')}</div>
      {action}
    </div>
  );
}

export function DeniedState() {
  const { t } = useTranslation();
  return (
    <div className="flex flex-col items-center justify-center gap-2 py-12 text-center text-sm text-slate-500">
      <ShieldOff className="h-8 w-8 text-slate-300" />
      <div>{t('errors.forbidden')}</div>
    </div>
  );
}

export function ErrorState({ error, onRetry }: { error: unknown; onRetry?: () => void }) {
  const { t } = useTranslation();
  if (error instanceof ApiError && error.status === 403) return <DeniedState />;
  return (
    <div className="flex flex-col items-center justify-center gap-2 py-12 text-center text-sm text-red-600" role="alert">
      <AlertTriangle className="h-8 w-8 text-red-300" />
      <div>{errorMessage(error)}</div>
      {onRetry && (
        <Button variant="secondary" size="sm" onClick={onRetry}>
          {t('common.retry')}
        </Button>
      )}
    </div>
  );
}

interface QueryLike<T> {
  data: T | undefined;
  isLoading: boolean;
  error: unknown;
  refetch: () => unknown;
}

/** Renders loading / error states for a query and the children once data is available. */
export function QueryView<T>({ query, children, empty }: { query: QueryLike<T>; children: (data: T) => ReactNode; empty?: (data: T) => boolean }) {
  if (query.isLoading) return <LoadingState />;
  if (query.error) return <ErrorState error={query.error} onRetry={() => void query.refetch()} />;
  if (query.data === undefined) return <EmptyState />;
  if (empty?.(query.data)) return <EmptyState />;
  return <>{children(query.data)}</>;
}
