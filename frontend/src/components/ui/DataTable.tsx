import type { ReactNode } from 'react';
import clsx from 'clsx';
import { ArrowDown, ArrowUp, ChevronLeft, ChevronRight } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { EmptyState, ErrorState, Spinner } from './states';

export interface Column<T> {
  key: string;
  header: ReactNode;
  render?: (row: T) => ReactNode;
  sortable?: boolean;
  className?: string;
  align?: 'left' | 'right' | 'center';
}

interface DataTableProps<T> {
  columns: Column<T>[];
  rows: T[] | undefined;
  loading?: boolean;
  fetching?: boolean;
  error?: unknown;
  onRetry?: () => void;
  rowKey?: (row: T, index: number) => string | number;
  onRowClick?: (row: T) => void;
  sortBy?: string;
  sortDesc?: boolean;
  onSort?: (key: string) => void;
  empty?: ReactNode;
  rowClassName?: (row: T) => string | undefined;
  footer?: ReactNode;
}

export function DataTable<T>({
  columns, rows, loading, fetching, error, onRetry, rowKey, onRowClick, sortBy, sortDesc, onSort, empty, rowClassName, footer,
}: DataTableProps<T>) {
  const cellValue = (row: T, c: Column<T>): ReactNode => {
    if (c.render) return c.render(row);
    const v = (row as Record<string, unknown>)[c.key];
    return v === null || v === undefined || v === '' ? '—' : String(v);
  };
  return (
    <div className="relative overflow-x-auto">
      {fetching && !loading && (
        <div className="absolute right-2 top-2 z-10">
          <Spinner className="h-4 w-4" />
        </div>
      )}
      <table className="min-w-full divide-y divide-slate-200 text-sm">
        <thead className="bg-slate-50">
          <tr>
            {columns.map((c) => (
              <th
                key={c.key}
                scope="col"
                className={clsx(
                  'whitespace-nowrap px-3 py-2.5 text-xs font-semibold uppercase tracking-wide text-slate-500',
                  c.align === 'right' ? 'text-right' : c.align === 'center' ? 'text-center' : 'text-left',
                  c.className,
                )}
              >
                {c.sortable && onSort ? (
                  <button type="button" className="inline-flex items-center gap-1 hover:text-slate-800" onClick={() => onSort(c.key)}>
                    {c.header}
                    {sortBy === c.key && (sortDesc ? <ArrowDown className="h-3 w-3" /> : <ArrowUp className="h-3 w-3" />)}
                  </button>
                ) : (
                  c.header
                )}
              </th>
            ))}
          </tr>
        </thead>
        <tbody className="divide-y divide-slate-100 bg-white">
          {loading ? (
            <tr>
              <td colSpan={columns.length} className="py-10 text-center">
                <Spinner className="mx-auto h-6 w-6" />
              </td>
            </tr>
          ) : error ? (
            <tr>
              <td colSpan={columns.length}>
                <ErrorState error={error} onRetry={onRetry} />
              </td>
            </tr>
          ) : !rows || rows.length === 0 ? (
            <tr>
              <td colSpan={columns.length}>{empty ?? <EmptyState />}</td>
            </tr>
          ) : (
            rows.map((row, i) => (
              <tr
                key={rowKey ? rowKey(row, i) : ((row as { id?: number }).id ?? i)}
                onClick={onRowClick ? () => onRowClick(row) : undefined}
                className={clsx(onRowClick && 'cursor-pointer hover:bg-brand-50/40', rowClassName?.(row))}
              >
                {columns.map((c) => (
                  <td key={c.key} className={clsx('px-3 py-2.5 align-middle text-slate-700', c.align === 'right' ? 'text-right tabular-nums' : c.align === 'center' ? 'text-center' : '', c.className)}>
                    {cellValue(row, c)}
                  </td>
                ))}
              </tr>
            ))
          )}
        </tbody>
        {footer}
      </table>
    </div>
  );
}

export function Pagination({ page, pageSize, total, onPage, onPageSize }: { page: number; pageSize: number; total: number; onPage: (p: number) => void; onPageSize?: (s: number) => void }) {
  const { t } = useTranslation();
  const pages = Math.max(1, Math.ceil(total / pageSize));
  return (
    <div className="flex flex-wrap items-center justify-between gap-2 border-t border-slate-100 px-3 py-2 text-xs text-slate-500">
      <span>{t('common.totalRows', { total })}</span>
      <div className="flex items-center gap-2">
        {onPageSize && (
          <label className="flex items-center gap-1">
            {t('common.pageSize')}
            <select className="rounded border border-slate-300 px-1 py-0.5" value={pageSize} onChange={(e) => onPageSize(Number(e.target.value))}>
              {[10, 20, 50, 100].map((s) => (
                <option key={s} value={s}>{s}</option>
              ))}
            </select>
          </label>
        )}
        <button type="button" className="rounded p-1 hover:bg-slate-100 disabled:opacity-40" disabled={page <= 1} onClick={() => onPage(page - 1)} aria-label={t('common.prev')}>
          <ChevronLeft className="h-4 w-4" />
        </button>
        <span>{t('common.page', { page, pages })}</span>
        <button type="button" className="rounded p-1 hover:bg-slate-100 disabled:opacity-40" disabled={page >= pages} onClick={() => onPage(page + 1)} aria-label={t('common.next')}>
          <ChevronRight className="h-4 w-4" />
        </button>
      </div>
    </div>
  );
}
