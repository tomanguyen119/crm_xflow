import { useEffect, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Plus, Save, Search, Trash2 } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { SkillLevels } from '@/lib/codes';
import { useApiMutation, useApiQuery } from '@/lib/hooks';
import { P } from '@/lib/permissions';
import { skillOptions, useSkillCatalog } from '@/lib/skillCatalog';
import { Button } from '@/components/ui/Button';
import { Card, PageHeader } from '@/components/ui/Card';
import { DataTable } from '@/components/ui/DataTable';
import { Field, Input, Select } from '@/components/ui/form';
import { EmptyState } from '@/components/ui/states';
import { UserSelect } from '@/components/shared/pickers';

interface Skill { skillCode: string; level: number; yearsOfExperience?: number | null; note?: string | null }
interface SkillHit { userId: number; fullName: string; skillCode?: string; level: number; yearsOfExperience?: number | null; openTaskCount?: number; openTasks?: number }

export default function SkillsPage() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const [userId, setUserId] = useState<number | null>(null);
  const q = useApiQuery<Skill[]>(['users', userId, 'skills'], userId ? `users/${userId}/skills` : null);
  const [rows, setRows] = useState<Skill[]>([]);
  useEffect(() => { setRows(q.data ?? []); }, [q.data]);
  const save = useApiMutation({ fn: () => api.put(`users/${userId}/skills`, rows.filter((r) => r.skillCode.trim()).map((r) => ({ ...r, skillCode: r.skillCode.trim().toUpperCase(), level: Number(r.level), yearsOfExperience: r.yearsOfExperience === null || r.yearsOfExperience === undefined || String(r.yearsOfExperience) === '' ? null : Number(r.yearsOfExperience), note: r.note || null }))), invalidate: [['users'], ['skills']] });
  const [search, setSearch] = useState({ skillCode: '', minLevel: '3' });
  const [submitted, setSubmitted] = useState<typeof search | null>(null);
  const hits = useQuery({ queryKey: ['skills', 'search', submitted], queryFn: () => api.get<SkillHit[]>('skills/search', { skillCode: submitted!.skillCode, minLevel: submitted!.minLevel }), enabled: !!submitted?.skillCode });
  const manage = can(P.UsersManage);
  const catalog = useSkillCatalog(true);
  const set = (i: number, patch: Partial<Skill>) => setRows((rs) => rs.map((r, j) => (j === i ? { ...r, ...patch } : r)));
  return (
    <div>
      <PageHeader title={t('skills.title')} />
      <div className="grid grid-cols-1 gap-4 xl:grid-cols-2">
        <Card title={t('users.skills')} actions={userId && manage && <><Button size="sm" variant="secondary" icon={<Plus className="h-4 w-4" />} onClick={() => setRows([...rows, { skillCode: '', level: 3, yearsOfExperience: null, note: '' }])}>{t('skills.addSkill')}</Button><Button size="sm" icon={<Save className="h-4 w-4" />} loading={save.isPending} onClick={() => save.mutate()}>{t('skills.saveSkills')}</Button></>}>
          <Field label={t('skills.selectUser')} className="mb-3"><UserSelect value={userId} onChange={setUserId} placeholder={t('common.select')} /></Field>
          {!userId ? <EmptyState message={t('skills.selectUser')} /> : (
            <DataTable<Skill> rows={rows} loading={q.isLoading} error={q.error} rowKey={(_, i) => i} columns={[
              { key: 'skillCode', header: t('skills.skillCode'), render: (r) => (
                <Select aria-label={t('skills.skillCode')} value={r.skillCode} disabled={!manage} onChange={(e) => set(rows.indexOf(r), { skillCode: e.target.value })}>
                  <option value="">{t('common.select')}</option>
                  {skillOptions(catalog.data, r.skillCode).map((s) => <option key={s.code} value={s.code} disabled={!s.isActive && s.code !== r.skillCode}>{s.name} ({s.code})</option>)}
                </Select>
              ) },
              { key: 'level', header: t('skills.level'), render: (r) => <Select value={r.level} disabled={!manage} onChange={(e) => set(rows.indexOf(r), { level: Number(e.target.value) })}>{SkillLevels.map((l) => <option key={l} value={l}>{l}</option>)}</Select> },
              { key: 'yearsOfExperience', header: t('skills.years'), render: (r) => <Input type="number" step="0.5" min={0} value={r.yearsOfExperience ?? ''} disabled={!manage} onChange={(e) => set(rows.indexOf(r), { yearsOfExperience: e.target.value === '' ? null : Number(e.target.value) })} /> },
              { key: 'note', header: t('skills.note'), render: (r) => <Input value={r.note ?? ''} disabled={!manage} onChange={(e) => set(rows.indexOf(r), { note: e.target.value })} /> },
              { key: 'x', header: '', render: (r) => manage && <Button size="sm" variant="ghost" icon={<Trash2 className="h-4 w-4 text-red-500" />} onClick={() => setRows(rows.filter((x) => x !== r))} aria-label={t('common.delete')} /> },
            ]} />
          )}
        </Card>
        <Card title={t('skills.search')}>
          <form className="mb-3 flex flex-wrap items-end gap-2" onSubmit={(e) => { e.preventDefault(); setSubmitted({ ...search }); }}>
            <Field label={t('skills.skillCode')} className="flex-1">
              <Select value={search.skillCode} onChange={(e) => setSearch({ ...search, skillCode: e.target.value })}>
                <option value="">{t('common.select')}</option>
                {skillOptions(catalog.data).map((s) => <option key={s.code} value={s.code}>{s.name} ({s.code})</option>)}
              </Select>
            </Field>
            <Field label={t('skills.minLevel')}><Select value={search.minLevel} onChange={(e) => setSearch({ ...search, minLevel: e.target.value })}>{SkillLevels.map((l) => <option key={l} value={l}>{l}</option>)}</Select></Field>
            <Button type="submit" icon={<Search className="h-4 w-4" />} disabled={!search.skillCode.trim()}>{t('common.search')}</Button>
          </form>
          {submitted && <DataTable<SkillHit> rows={Array.isArray(hits.data) ? hits.data : (hits.data as unknown as { items?: SkillHit[] })?.items} loading={hits.isLoading} error={hits.error} rowKey={(r) => r.userId} columns={[
            { key: 'fullName', header: t('users.fullName') },
            { key: 'level', header: t('skills.level'), align: 'center' },
            { key: 'yearsOfExperience', header: t('skills.years'), align: 'right' },
            { key: 'openTasks', header: t('skills.openTasks'), align: 'right', render: (r) => r.openTaskCount ?? r.openTasks ?? 0 },
          ]} />}
        </Card>
      </div>
    </div>
  );
}
