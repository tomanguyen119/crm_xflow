import { useEffect, useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { CalendarDays, Info, Pencil, Plus, Trash2 } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { serverFieldErrors } from '@/lib/errors';
import { formatDate } from '@/lib/format';
import { holidayDay, holidayToastKey, isDuplicateDateError, sortHolidays, ticketsRecalculated, projectsNotified, validateHoliday, weekday, type Holiday, type HolidayForm } from '@/lib/holidays';
import { useApiMutation } from '@/lib/hooks';
import { Button } from '@/components/ui/Button';
import { Card, PageHeader } from '@/components/ui/Card';
import { DataTable } from '@/components/ui/DataTable';
import { Field, Input, Select } from '@/components/ui/form';
import { ConfirmDialog, Modal } from '@/components/ui/Modal';

const thisYear = new Date().getFullYear();

/** Public holidays (core.PublicHolidays): read by the SLA business-hours clock and the project working-day calendar. */
export default function HolidaysPage() {
  const { t, i18n } = useTranslation();
  const [year, setYear] = useState(thisYear);
  const q = useQuery({ queryKey: ['holidays', year], queryFn: () => api.get<Holiday[]>('settings/holidays', { year }) });
  const rows = useMemo(() => sortHolidays(q.data ?? []), [q.data]);
  const [editing, setEditing] = useState<Holiday | null | 'new'>(null);
  const [toDelete, setToDelete] = useState<Holiday | null>(null);
  const [v, setV] = useState<HolidayForm>({ date: '', name: '' });
  const [touched, setTouched] = useState(false);
  const [serverErrors, setServerErrors] = useState<Partial<Record<keyof HolidayForm, string>>>({});
  const current = editing === 'new' ? null : editing;

  useEffect(() => {
    if (editing === null) return;
    setV({ date: current ? holidayDay(current) : '', name: current?.name ?? '' });
    setTouched(false);
    setServerErrors({});
  }, [editing]); // eslint-disable-line react-hooks/exhaustive-deps

  // the loaded list covers only the selected year; a date in another year is checked by the server
  const clientErrors = validateHoliday(v, rows, current?.id);
  const fieldError = (k: keyof HolidayForm) => serverErrors[k] ?? (touched && clientErrors[k] ? t(clientErrors[k]!) : undefined);

  const save = useApiMutation({
    fn: () => {
      const body = { date: v.date, name: v.name.trim(), rowVersion: current?.rowVersion };
      return current ? api.put<Holiday>(`settings/holidays/${current.id}`, body) : api.post<Holiday>('settings/holidays', body);
    },
    invalidate: [['holidays'], ['tickets']],
    success: (h) => {
      const n = ticketsRecalculated(h);
      const msg = t(holidayToastKey('saved', n), { count: n ?? 0 });
      const projects = projectsNotified(h);
      return projects ? `${msg} ${t('holidays.projectsNotified', { count: projects })}` : msg;
    },
    onSuccess: (h) => { setEditing(null); const y = Number(holidayDay(h).slice(0, 4)); if (y && y !== year) setYear(y); },
    onError: (e) => {
      if (isDuplicateDateError(e)) { setServerErrors({ date: t('holidays.duplicate') }); return true; }
      const fields = serverFieldErrors(e, ['date', 'name']);
      if (Object.keys(fields).length) { setServerErrors(fields); return true; }
      return false;
    },
  });
  const remove = useApiMutation({
    fn: (id: number) => api.del<{ ticketsRecalculated?: number } | undefined>(`settings/holidays/${id}`),
    invalidate: [['holidays'], ['tickets']],
    success: (r) => { const n = ticketsRecalculated(r); return t(holidayToastKey('deleted', n), { count: n ?? 0 }); },
    onSuccess: () => setToDelete(null),
  });

  const submit = () => {
    setTouched(true);
    if (Object.keys(clientErrors).length) return;
    save.mutate();
  };
  const set = (patch: Partial<HolidayForm>) => { setV({ ...v, ...patch }); setServerErrors({}); };
  const weekdayName = (day: string) => {
    const w = weekday(day);
    if (w === null) return '';
    return new Intl.DateTimeFormat(i18n.language === 'en' ? 'en-GB' : 'vi-VN', { weekday: 'long', timeZone: 'UTC' }).format(new Date(Date.UTC(2023, 0, 1 + w)));
  };
  const years = Array.from({ length: 7 }, (_, i) => thisYear - 3 + i);

  return (
    <div>
      <PageHeader title={t('holidays.title')} subtitle={t('holidays.subtitle')}
        actions={<Button icon={<Plus className="h-4 w-4" />} onClick={() => setEditing('new')}>{t('holidays.create')}</Button>} />
      <div className="mb-4 flex gap-3 rounded-lg border border-sky-200 bg-sky-50 p-3 text-sm text-sky-900 dark:border-sky-900 dark:bg-sky-950/40 dark:text-sky-100">
        <Info className="mt-0.5 h-4 w-4 shrink-0" />
        <ul className="list-disc space-y-1 pl-4">
          <li>{t('holidays.explainUsage')}</li>
          <li>{t('holidays.explainTiming')}</li>
          <li>{t('holidays.explainProjects')}</li>
          <li>{t('holidays.explainYearly')}</li>
        </ul>
      </div>
      <div className="mb-3 flex items-center gap-3">
        <label className="text-sm text-slate-600 dark:text-slate-300" htmlFor="holiday-year">{t('holidays.year')}</label>
        <div className="w-32">
          <Select id="holiday-year" value={year} onChange={(e) => setYear(Number(e.target.value))}>
            {years.map((y) => <option key={y} value={y}>{y}</option>)}
          </Select>
        </div>
        {q.data && <span className="whitespace-nowrap text-sm text-slate-500">{t('holidays.count', { count: rows.length })}</span>}
      </div>
      <Card bodyClassName="p-0">
        <DataTable<Holiday> rows={rows} loading={q.isLoading} error={q.error} onRetry={() => void q.refetch()}
          empty={<div className="flex flex-col items-center gap-2 py-6 text-sm text-slate-500"><CalendarDays className="h-6 w-6" />{t('holidays.empty', { year })}</div>}
          columns={[
            { key: 'date', header: t('common.date'), render: (h) => <span className="font-medium">{formatDate(holidayDay(h))}</span> },
            { key: 'weekday', header: t('holidays.weekday'), render: (h) => <span className="capitalize">{weekdayName(holidayDay(h))}</span> },
            { key: 'name', header: t('common.name') },
            { key: 'actions', header: '', align: 'right', render: (h) => (
              <div className="flex justify-end gap-1">
                <Button size="sm" variant="ghost" icon={<Pencil className="h-4 w-4" />} onClick={() => setEditing(h)} aria-label={t('common.edit')} />
                <Button size="sm" variant="ghost" icon={<Trash2 className="h-4 w-4 text-red-500" />} onClick={() => setToDelete(h)} aria-label={t('common.delete')} />
              </div>
            ) },
          ]} />
      </Card>
      <Modal open={editing !== null} onClose={() => setEditing(null)} title={current ? t('holidays.edit') : t('holidays.create')}
        footer={<><Button variant="secondary" onClick={() => setEditing(null)}>{t('common.cancel')}</Button><Button loading={save.isPending} onClick={submit}>{t('common.save')}</Button></>}>
        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
          <Field label={t('common.date')} required error={fieldError('date')} hint={v.date ? weekdayName(v.date) : undefined}>
            <Input type="date" min="2000-01-01" max="2100-12-31" value={v.date} invalid={!!fieldError('date')} onChange={(e) => set({ date: e.target.value })} />
          </Field>
          <Field label={t('common.name')} required error={fieldError('name')}>
            <Input value={v.name} maxLength={200} invalid={!!fieldError('name')} placeholder={t('holidays.namePlaceholder')} onChange={(e) => set({ name: e.target.value })} />
          </Field>
        </div>
        <p className="mt-3 text-xs text-slate-500">{t('holidays.explainTiming')}</p>
      </Modal>
      <ConfirmDialog open={!!toDelete} onClose={() => setToDelete(null)} danger loading={remove.isPending}
        message={toDelete ? t('holidays.deleteConfirm', { name: toDelete.name, date: formatDate(holidayDay(toDelete)) }) : undefined}
        onConfirm={() => toDelete && remove.mutate(toDelete.id)} />
    </div>
  );
}
