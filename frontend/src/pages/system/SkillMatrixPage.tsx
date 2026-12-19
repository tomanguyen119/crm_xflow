import { useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Pencil, Plus } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { ProductLines, SkillLevels } from '@/lib/codes';
import { useApiMutation } from '@/lib/hooks';
import { SkillGroupCodes, useSkillCatalog, type SkillCatalogItem } from '@/lib/skillCatalog';
import { P } from '@/lib/permissions';
import { Badge } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { Card, PageHeader } from '@/components/ui/Card';
import { DataTable } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { Checkbox, Field, Input, Select, Textarea } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { DeniedState, EmptyState, ErrorState, LoadingState } from '@/components/ui/states';
import { Tabs } from '@/components/ui/Tabs';

export interface SkillMatrixCell { skillCode: string; level: number; yearsOfExperience?: number | null; note?: string | null }
export interface SkillMatrixPerson { userId: number; fullName: string; title?: string | null; departmentId?: number | null; departmentName?: string | null; skills: SkillMatrixCell[] }
export interface SkillMatrix { skills: SkillCatalogItem[]; people: SkillMatrixPerson[] }

interface Filters { departmentId: string; productLine: string; skillCode: string; skillGroup: string; search: string }
const noFilters: Filters = { departmentId: '', productLine: '', skillCode: '', skillGroup: '', search: '' };

/** Background of a matrix cell by level (0 = none … 5 = expert). */
export function levelClass(level: number): string {
  return ['bg-white text-slate-300', 'bg-sky-50 text-sky-800', 'bg-sky-100 text-sky-900', 'bg-emerald-100 text-emerald-900', 'bg-emerald-200 text-emerald-900', 'bg-emerald-400 text-white'][level] ?? 'bg-white';
}

function MatrixCell({ person, skill, cell, canEdit }: { person: SkillMatrixPerson; skill: SkillCatalogItem; cell?: SkillMatrixCell; canEdit: boolean }) {
  const { t } = useTranslation();
  const [editing, setEditing] = useState(false);
  const level = cell?.level ?? 0;
  const save = useApiMutation({
    fn: (value: number) => api.put(`skills/matrix/${person.userId}/${skill.code}`, { level: value, yearsOfExperience: cell?.yearsOfExperience ?? null, note: cell?.note ?? null }),
    invalidate: [['skills', 'matrix'], ['skills', 'catalog'], ['users', person.userId, 'skills']],
    success: false,
    onSuccess: () => setEditing(false),
  });
  const title = `${person.fullName} · ${skill.name}: ${level ? t('deliveryX.skills.levelN', { level }) : t('deliveryX.skills.none')}${cell?.yearsOfExperience != null ? ` · ${t('deliveryX.skills.years', { years: cell.yearsOfExperience })}` : ''}`;
  if (editing)
    return (
      <Select aria-label={title} autoFocus className="h-7 !w-16 !px-1 text-xs" value={level} disabled={save.isPending}
        onChange={(e) => save.mutate(Number(e.target.value))} onBlur={() => !save.isPending && setEditing(false)}>
        <option value={0}>–</option>
        {SkillLevels.map((l) => <option key={l} value={l}>{l}</option>)}
      </Select>
    );
  const content = <span className={`inline-flex h-7 w-10 items-center justify-center rounded text-xs font-semibold ${levelClass(level)}`}>{level || '·'}</span>;
  return canEdit && skill.isActive
    ? <button type="button" title={title} aria-label={title} data-cell={`${person.userId}-${skill.code}`} className="rounded hover:ring-2 hover:ring-brand-300" onClick={() => setEditing(true)}>{content}</button>
    : <span title={title} data-cell={`${person.userId}-${skill.code}`}>{content}</span>;
}

function MatrixTab({ canEdit }: { canEdit: boolean }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const [f, setF] = useState<Filters>(noFilters);
  const catalog = useSkillCatalog();
  const departments = useQuery({ queryKey: ['departments'], queryFn: () => api.get<{ id: number; name: string }[]>('departments'), enabled: can(P.UsersView) });
  const q = useQuery({
    queryKey: ['skills', 'matrix', f],
    queryFn: () => api.get<SkillMatrix>('skills/matrix', {
      departmentId: f.departmentId || undefined, productLine: f.productLine || undefined, skillCode: f.skillCode || undefined, skillGroup: f.skillGroup || undefined, search: f.search || undefined,
    }),
  });
  // without users.view the department list comes from the people already loaded
  const [seenDepts, setSeenDepts] = useState<Map<number, string>>(new Map());
  const peopleDepts = useMemo(() => (q.data?.people ?? []).filter((p) => p.departmentId != null).map((p) => [p.departmentId!, p.departmentName ?? `#${p.departmentId}`] as const), [q.data]);
  if (peopleDepts.some(([id]) => !seenDepts.has(id))) setSeenDepts(new Map([...seenDepts, ...peopleDepts]));
  const deptOptions = departments.data ?? [...seenDepts].map(([id, name]) => ({ id, name })).sort((a, b) => a.name.localeCompare(b.name));
  const set = (patch: Partial<Filters>) => setF((x) => ({ ...x, ...patch }));
  const skills = q.data?.skills ?? [];
  return (
    <Card bodyClassName="p-0">
      <FilterBar search={f.search} onSearch={(search) => set({ search })} placeholder={t('deliveryX.skills.searchPeople')} onReset={() => setF(noFilters)}>
        <FilterItem label={t('deliveryX.skills.department')}>
          <Select aria-label={t('deliveryX.skills.department')} value={f.departmentId} onChange={(e) => set({ departmentId: e.target.value })}>
            <option value="">{t('common.all')}</option>
            {deptOptions.map((d) => <option key={d.id} value={d.id}>{d.name}</option>)}
          </Select>
        </FilterItem>
        <FilterItem label={t('deliveryX.skills.productLine')}>
          <Select aria-label={t('deliveryX.skills.productLine')} value={f.productLine} onChange={(e) => set({ productLine: e.target.value })}>
            <option value="">{t('common.all')}</option>
            {ProductLines.map((l) => <option key={l} value={l}>{l}</option>)}
          </Select>
        </FilterItem>
        <FilterItem label={t('deliveryX.skills.group')}>
          <Select aria-label={t('deliveryX.skills.group')} value={f.skillGroup} onChange={(e) => set({ skillGroup: e.target.value })}>
            <option value="">{t('common.all')}</option>
            {SkillGroupCodes.map((g) => <option key={g} value={g}>{t(`deliveryX.skills.groups.${g}`)}</option>)}
          </Select>
        </FilterItem>
        <FilterItem label={t('deliveryX.skills.skill')} className="w-56">
          <Select aria-label={t('deliveryX.skills.skill')} value={f.skillCode} onChange={(e) => set({ skillCode: e.target.value })}>
            <option value="">{t('common.all')}</option>
            {(catalog.data ?? []).map((s) => <option key={s.code} value={s.code}>{s.name}</option>)}
          </Select>
        </FilterItem>
      </FilterBar>
      {q.isLoading ? <LoadingState /> : q.error ? <ErrorState error={q.error} onRetry={() => void q.refetch()} />
        : !q.data || q.data.people.length === 0 || skills.length === 0 ? <EmptyState message={t('deliveryX.skills.emptyMatrix')} /> : (
          <div className="overflow-auto">
            <table className="min-w-full border-separate border-spacing-0 text-sm" data-testid="skill-matrix">
              <thead>
                <tr>
                  <th className="sticky left-0 z-10 border-b border-slate-200 bg-slate-50 px-3 py-2 text-left font-medium text-slate-600">{t('deliveryX.skills.person')}</th>
                  {skills.map((s) => (
                    <th key={s.code} className="border-b border-slate-200 bg-slate-50 px-1 py-2 text-center align-bottom font-medium text-slate-600" title={s.description ?? s.name}>
                      <div className="mx-auto w-16 break-words text-xs leading-tight">{s.name}</div>
                      <div className="text-[10px] font-normal text-slate-400">{s.productLine ?? s.code}</div>
                    </th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {q.data.people.map((p) => {
                  const cells = new Map(p.skills.map((c) => [c.skillCode, c]));
                  return (
                    <tr key={p.userId} className="hover:bg-slate-50/60">
                      <td className="sticky left-0 z-10 whitespace-nowrap border-b border-slate-100 bg-white px-3 py-1.5">
                        <div className="font-medium text-slate-900">{p.fullName}</div>
                        <div className="text-xs text-slate-500">{[p.title, p.departmentName].filter(Boolean).join(' · ') || '—'}</div>
                      </td>
                      {skills.map((s) => (
                        <td key={s.code} className="border-b border-slate-100 px-1 py-1.5 text-center">
                          <MatrixCell person={p} skill={s} cell={cells.get(s.code)} canEdit={canEdit} />
                        </td>
                      ))}
                    </tr>
                  );
                })}
              </tbody>
            </table>
            <div className="flex flex-wrap items-center gap-2 border-t border-slate-100 px-3 py-2 text-xs text-slate-500">
              {t('deliveryX.skills.legend')}:
              {[1, 2, 3, 4, 5].map((l) => <span key={l} className={`rounded px-1.5 py-0.5 font-semibold ${levelClass(l)}`}>{l}</span>)}
              {canEdit && <span className="ml-2">{t('deliveryX.skills.editHint')}</span>}
            </div>
          </div>
        )}
    </Card>
  );
}

function SkillDialog({ skill, onClose }: { skill?: SkillCatalogItem | null; onClose: () => void }) {
  const { t } = useTranslation();
  const [v, setV] = useState({
    code: skill?.code ?? '', name: skill?.name ?? '', skillGroup: skill?.skillGroup ?? 'PRODUCT', productLine: skill?.productLine ?? '',
    description: skill?.description ?? '', isActive: skill?.isActive ?? true, sortOrder: String(skill?.sortOrder ?? 0),
  });
  const [touched, setTouched] = useState(false);
  const set = (patch: Partial<typeof v>) => setV((x) => ({ ...x, ...patch }));
  const save = useApiMutation({
    fn: () => {
      const body = { code: v.code.trim().toUpperCase(), name: v.name.trim(), skillGroup: v.skillGroup, productLine: v.productLine || null, description: v.description.trim() || null, isActive: v.isActive, sortOrder: Number(v.sortOrder) || 0 };
      return skill ? api.put(`skills/catalog/${skill.code}`, body) : api.post('skills/catalog', body);
    },
    invalidate: [['skills']],
    onSuccess: onClose,
  });
  const codeError = !skill && !/^[A-Z0-9_]{2,50}$/.test(v.code.trim().toUpperCase()) ? t('deliveryX.skills.codeFormat') : undefined;
  const nameError = !v.name.trim() ? t('validation.required') : undefined;
  return (
    <Modal open onClose={onClose} title={skill ? t('deliveryX.skills.editSkill') : t('deliveryX.skills.addSkill')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={save.isPending} onClick={() => { setTouched(true); if (!codeError && !nameError) save.mutate(); }}>{t('common.save')}</Button></>}>
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <Field label={t('deliveryX.skills.code')} required htmlFor="sk-code" error={touched ? codeError : undefined}>
          <Input id="sk-code" disabled={!!skill} maxLength={50} value={v.code} onChange={(e) => set({ code: e.target.value.toUpperCase() })} />
        </Field>
        <Field label={t('deliveryX.skills.name')} required htmlFor="sk-name" error={touched ? nameError : undefined}><Input id="sk-name" maxLength={200} value={v.name} onChange={(e) => set({ name: e.target.value })} /></Field>
        <Field label={t('deliveryX.skills.group')} required htmlFor="sk-group">
          <Select id="sk-group" value={v.skillGroup} onChange={(e) => set({ skillGroup: e.target.value })}>
            {SkillGroupCodes.map((g) => <option key={g} value={g}>{t(`deliveryX.skills.groups.${g}`)}</option>)}
          </Select>
        </Field>
        <Field label={t('deliveryX.skills.productLine')} htmlFor="sk-line">
          <Select id="sk-line" value={v.productLine} onChange={(e) => set({ productLine: e.target.value })}>
            <option value="">—</option>
            {ProductLines.map((l) => <option key={l} value={l}>{l}</option>)}
          </Select>
        </Field>
        <Field label={t('deliveryX.skills.description')} className="sm:col-span-2" htmlFor="sk-desc"><Textarea id="sk-desc" rows={2} maxLength={500} value={v.description} onChange={(e) => set({ description: e.target.value })} /></Field>
        <Field label={t('deliveryX.skills.sortOrder')} htmlFor="sk-sort"><Input id="sk-sort" type="number" min={0} value={v.sortOrder} onChange={(e) => set({ sortOrder: e.target.value })} /></Field>
        <div className="flex items-end pb-2"><Checkbox label={t('deliveryX.skills.active')} checked={v.isActive} onChange={(e) => set({ isActive: e.target.checked })} /></div>
      </div>
    </Modal>
  );
}

function CatalogTab({ canManage }: { canManage: boolean }) {
  const { t } = useTranslation();
  const q = useSkillCatalog(true);
  const [editing, setEditing] = useState<SkillCatalogItem | 'new' | null>(null);
  return (
    <Card bodyClassName="p-0" title={t('deliveryX.skills.catalog')}
      actions={canManage && <Button size="sm" icon={<Plus className="h-4 w-4" />} onClick={() => setEditing('new')}>{t('deliveryX.skills.addSkill')}</Button>}>
      <DataTable<SkillCatalogItem> rows={q.data} loading={q.isLoading} error={q.error} rowKey={(s) => s.code} columns={[
        { key: 'code', header: t('deliveryX.skills.code'), render: (s) => <span className="font-mono text-xs">{s.code}</span> },
        { key: 'name', header: t('deliveryX.skills.name'), render: (s) => <div><div className="font-medium">{s.name}</div>{s.description && <div className="text-xs text-slate-500">{s.description}</div>}</div> },
        { key: 'skillGroup', header: t('deliveryX.skills.group'), render: (s) => t(`deliveryX.skills.groups.${s.skillGroup}` as never, { defaultValue: s.skillGroup }) },
        { key: 'productLine', header: t('deliveryX.skills.productLine') },
        { key: 'holderCount', header: t('deliveryX.skills.holders'), align: 'right' },
        { key: 'isActive', header: t('common.status'), render: (s) => s.isActive ? <Badge tone="success">{t('deliveryX.skills.active')}</Badge> : <Badge>{t('deliveryX.skills.inactive')}</Badge> },
        { key: 'x', header: '', align: 'right', render: (s) => canManage && <Button size="sm" variant="ghost" icon={<Pencil className="h-4 w-4" />} aria-label={t('common.edit')} onClick={() => setEditing(s)} /> },
      ]} />
      {editing && <SkillDialog skill={editing === 'new' ? null : editing} onClose={() => setEditing(null)} />}
    </Card>
  );
}

/** People × skills matrix (spec: Skill Matrix) with filters and in-place editing (skills.manage), plus the skill catalog. */
export default function SkillMatrixPage() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const [tab, setTab] = useState('matrix');
  if (!can(P.SkillsView)) return <DeniedState />;
  const manage = can(P.SkillsManage);
  return (
    <div>
      <PageHeader title={t('deliveryX.skills.title')} subtitle={t('deliveryX.skills.subtitle')} />
      <Tabs active={tab} onChange={setTab} tabs={[{ key: 'matrix', label: t('deliveryX.skills.matrix') }, { key: 'catalog', label: t('deliveryX.skills.catalog') }]} />
      {tab === 'matrix' ? <MatrixTab canEdit={manage} /> : <CatalogTab canManage={manage} />}
    </div>
  );
}
