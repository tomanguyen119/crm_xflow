import { useCallback, useEffect, useState } from 'react';
import { keepPreviousData, useMutation, useQuery, useQueryClient, type QueryKey } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { api, type Paged, type QueryParams } from './api';
import { errorLink, errorMessage } from './errors';
import { useToast } from './toast';

export interface ListParams {
  page: number;
  pageSize: number;
  sortBy?: string;
  sortDesc: boolean;
  search: string;
  filters: Record<string, string>;
}

export function useListParams(initial?: Partial<ListParams>) {
  const [params, setParams] = useState<ListParams>({
    page: 1, pageSize: 20, sortDesc: true, search: '', filters: {}, ...initial,
  });
  const setFilter = useCallback((key: string, value: string) => setParams((p) => ({ ...p, page: 1, filters: { ...p.filters, [key]: value } })), []);
  const setSearch = useCallback((search: string) => setParams((p) => ({ ...p, page: 1, search })), []);
  const setPage = useCallback((page: number) => setParams((p) => ({ ...p, page })), []);
  const setPageSize = useCallback((pageSize: number) => setParams((p) => ({ ...p, page: 1, pageSize })), []);
  const toggleSort = useCallback(
    (sortBy: string) => setParams((p) => ({ ...p, sortBy, sortDesc: p.sortBy === sortBy ? !p.sortDesc : false })),
    [],
  );
  const reset = useCallback(() => setParams((p) => ({ ...p, page: 1, search: '', filters: {} })), []);
  const query: QueryParams = {
    page: params.page, pageSize: params.pageSize, search: params.search || undefined, sortBy: params.sortBy, sortDesc: params.sortBy ? params.sortDesc : undefined,
    ...params.filters,
  };
  return { params, query, setFilter, setSearch, setPage, setPageSize, toggleSort, reset };
}

/** Normalises a list response: either the standard page envelope or a bare array. */
export function normalizePaged<T>(data: Paged<T> | T[] | undefined | null): Paged<T> {
  if (!data) return { items: [], total: 0, page: 1, pageSize: 20 };
  if (Array.isArray(data)) return { items: data, total: data.length, page: 1, pageSize: data.length || 20 };
  return { items: data.items ?? [], total: data.total ?? data.items?.length ?? 0, page: data.page ?? 1, pageSize: data.pageSize ?? 20 };
}

export function usePaged<T>(path: string, query: QueryParams, enabled = true) {
  return useQuery<Paged<T>>({
    queryKey: [path, query],
    queryFn: ({ signal }) => api.get<Paged<T> | T[]>(path, query, signal).then((d) => normalizePaged<T>(d)),
    placeholderData: keepPreviousData,
    enabled,
  });
}

export function useApiQuery<T>(key: QueryKey, path: string | null, query?: QueryParams, enabled = true) {
  return useQuery({
    queryKey: key,
    queryFn: ({ signal }) => api.get<T>(path as string, query, signal),
    enabled: enabled && !!path,
  });
}

interface MutationOpts<TVars, TResult> {
  fn: (vars: TVars) => Promise<TResult>;
  success?: string | ((r: TResult) => string) | false;
  invalidate?: QueryKey[];
  onSuccess?: (r: TResult, vars: TVars) => void;
  onError?: (err: unknown) => boolean | void;
}

/** useMutation + success toast + error toast + query invalidation. onError returning true suppresses the toast. */
export function useApiMutation<TVars = void, TResult = unknown>(opts: MutationOpts<TVars, TResult>) {
  const qc = useQueryClient();
  const toast = useToast();
  const { t } = useTranslation();
  return useMutation({
    mutationFn: opts.fn,
    onSuccess: (r, vars) => {
      if (opts.success !== false) toast.success(typeof opts.success === 'function' ? opts.success(r) : opts.success ?? t('common.saved'));
      opts.invalidate?.forEach((k) => void qc.invalidateQueries({ queryKey: k }));
      opts.onSuccess?.(r, vars);
    },
    onError: (err) => {
      if (opts.onError?.(err) === true) return;
      toast.error(errorMessage(err), errorLink(err));
    },
  });
}

export function useDebounced<T>(value: T, delay = 350): T {
  const [v, setV] = useState(value);
  useEffect(() => {
    const id = setTimeout(() => setV(value), delay);
    return () => clearTimeout(id);
  }, [value, delay]);
  return v;
}
