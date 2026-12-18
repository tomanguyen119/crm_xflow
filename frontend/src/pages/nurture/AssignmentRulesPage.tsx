import { useEffect, useState } from 'react';
import { FlaskConical, Pencil, Plus, Trash2, X } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { ProductLines, SourceChannels } from '@/lib/codes';
import { formatDateTime } from '@/lib/format';
import { useApiMutation, useApiQuery } from '@/lib/hooks';
import { enumLabel, tx, useEnumLabel } from '@/lib/i18n-helpers';
import {
  AssignmentMethods, emptyRule, splitList, toRuleForm, validateRule,
  type AssignmentPreview, type AssignmentRule, type AssignmentRuleForm,
} from '@/lib/nurture';
import { Badge, BoolBadge } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { Card, PageHeader } from '@/components/ui/Card';
import { DataTable } from '@/components/ui/DataTable';
import { Checkbox, EnumSelect, Field, Input, Select, Toggle } from '@/components/ui/form';
import { ConfirmDialog, Modal } from '@/components/ui/Modal';
import { UserPicker } from '@/components/shared/pickers';

const methodLabel = (m: string) => tx(`leadNurture.method.${m}`, { defaultValue: m });

function RuleDialog({ open, onClose, rule }: { open: boolean; onClose: () => void; rule: AssignmentRule | null }) {
  const { t } = useTranslation();
  const label = useEnumLabel();
  const [v, setV] = useState<AssignmentRuleForm>(emptyRule());
  const [members, setMembers] = useState<{ id: number; name: string }[]>([]);
  const [provinces, setProvinces] = useState('');
  const [websites, setWebsites] = useState('');
  const [touched, setTouched] = useState(false);
  useEffect(() => {
    if (!open) return;
    const f = rule ? toRuleForm(rule) : emptyRule();
    setV(f); setTouched(false);
    setMembers(rule ? rule.members.map((m) => ({ id: m.userId, name: m.fullName ?? `#${m.userId}` })) : []);
    setProvinces(f.provinces.join(', ')); setWebsites(f.sourceWebsites.join(', '));
  }, [open, rule]);
  const body = { ...v, provinces: splitList(provinces), sourceWebsites: splitList(websites), memberUserIds: members.map((m) => m.id) };
  const errs: Record<string, string> = {};
  for (const i of validateRule(body)) if (!errs[i.path]) errs[i.path] = tx(i.key, i.params);
  const show = (k: string) => (touched ? errs[k] : undefined);
  const save = useApiMutation({
    fn: () => (rule ? api.put(`lead-assignment-rules/${rule.id}`, { ...body, rowVersion: rule.rowVersion }) : api.post('lead-assignment-rules', body)),
    invalidate: [['lead-assignment-rules']],
    onSuccess: onClose,
  });
  const toggle = (key: 'productLines' | 'sourceChannels', c: string, on: boolean) => setV({ ...v, [key]: on ? [...v[key], c] : v[key].filter((x) => x !== c) });
  return (
    <Modal open={open} onClose={onClose} size="lg" title={rule ? t('leadNurture.editRule') : t('leadNurture.createRule')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={save.isPending} onClick={() => { setTouched(true); if (Object.keys(errs).length === 0) save.mutate(); }}>{t('common.save')}</Button></>}>
      <div className="grid grid-cols-1 gap-3 md:grid-cols-3">
        <Field label={t('common.name')} required className="md:col-span-2" error={show('name')}><Input value={v.name} maxLength={200} onChange={(e) => setV({ ...v, name: e.target.value })} /></Field>
        <Field label={t('leadNurture.priority')} hint={t('leadNurture.priorityHint')} error={show('priority')}>
          <Input type="number" min={0} max={10000} value={v.priority} onChange={(e) => setV({ ...v, priority: Number(e.target.value) })} />
        </Field>
        <Field label={t('leadNurture.methodLabel')}>
          <Select value={v.method} onChange={(e) => setV({ ...v, method: e.target.value })}>{AssignmentMethods.map((m) => <option key={m} value={m}>{methodLabel(m)}</option>)}</Select>
        </Field>
        <div className="flex items-end pb-1 md:col-span-2"><Toggle checked={v.isActive} onChange={(x) => setV({ ...v, isActive: x })} label={t('leadNurture.ruleActive')} /></div>
        <Field label={t('leadNurture.productLines')} hint={t('leadNurture.anyIfEmpty')} className="md:col-span-3">
          <div className="flex flex-wrap gap-x-4 gap-y-1">{ProductLines.map((c) => <Checkbox key={c} label={label('productLine', c)} checked={v.productLines.includes(c)} onChange={(e) => toggle('productLines', c, e.target.checked)} />)}</div>
        </Field>
        <Field label={t('leadNurture.sourceChannels')} hint={t('leadNurture.anyIfEmpty')} className="md:col-span-3">
          <div className="flex flex-wrap gap-x-4 gap-y-1">{SourceChannels.map((c) => <Checkbox key={c} label={label('sourceChannel', c)} checked={v.sourceChannels.includes(c)} onChange={(e) => toggle('sourceChannels', c, e.target.checked)} />)}</div>
        </Field>
        <Field label={t('leadNurture.provinces')} hint={t('leadNurture.listHint')} className="md:col-span-3"><Input value={provinces} onChange={(e) => setProvinces(e.target.value)} placeholder="Hà Nội, Hồ Chí Minh" /></Field>
        <Field label={t('leadNurture.sourceWebsites')} hint={t('leadNurture.listHint')} className="md:col-span-3"><Input value={websites} onChange={(e) => setWebsites(e.target.value)} placeholder="hronline.vn" /></Field>
        <Field label={t('leadNurture.members')} required className="md:col-span-3" error={show('memberUserIds')}>
          <UserPicker key={members.length} value={null} placeholder={t('leadNurture.addMember')} onChange={(id, u) => { if (id && !members.some((m) => m.id === id)) setMembers([...members, { id, name: u?.fullName ?? `#${id}` }]); }} />
          <div className="mt-2 flex flex-wrap gap-1.5" data-testid="rule-members">
            {members.map((m) => (
              <span key={m.id} className="inline-flex items-center gap-1 rounded-full bg-slate-100 px-2 py-0.5 text-xs">{m.name}
                <button type="button" aria-label={t('common.delete')} onClick={() => setMembers(members.filter((x) => x.id !== m.id))}><X className="h-3 w-3" /></button>
              </span>
            ))}
          </div>
        </Field>
      </div>
    </Modal>
  );
}

function PreviewCard() {
  const { t } = useTranslation();
  const [f, setF] = useState({ productLine: '', province: '', sourceChannel: 'WEBSITE', sourceWebsite: '' });
  const [res, setRes] = useState<AssignmentPreview | null>(null);
  const test = useApiMutation({
    fn: () => api.post<AssignmentPreview>('lead-assignment-rules/test', { productLine: f.productLine || null, province: f.province || null, sourceChannel: f.sourceChannel, sourceWebsite: f.sourceWebsite || null }),
    success: false, onSuccess: setRes,
  });
  return (
    <Card title={t('leadNurture.previewTitle')}>
      <div className="grid grid-cols-1 gap-3 md:grid-cols-5">
        <Field label={t('leadNurture.productLine')}><EnumSelect group="productLine" codes={ProductLines} placeholder={t('common.all')} value={f.productLine} onChange={(e) => setF({ ...f, productLine: e.target.value })} /></Field>
        <Field label={t('leadNurture.province')}><Input value={f.province} onChange={(e) => setF({ ...f, province: e.target.value })} /></Field>
        <Field label={t('leadNurture.sourceChannel')}><EnumSelect group="sourceChannel" codes={SourceChannels} placeholder={false} value={f.sourceChannel} onChange={(e) => setF({ ...f, sourceChannel: e.target.value })} /></Field>
        <Field label={t('leadNurture.sourceWebsite')}><Input value={f.sourceWebsite} onChange={(e) => setF({ ...f, sourceWebsite: e.target.value })} /></Field>
        <div className="flex items-end"><Button variant="secondary" icon={<FlaskConical className="h-4 w-4" />} loading={test.isPending} onClick={() => test.mutate()}>{t('leadNurture.testRule')}</Button></div>
      </div>
      {res && (
        <p className="mt-3 text-sm" data-testid="rule-preview">
          {res.matched ? t('leadNurture.previewMatched', { owner: res.ownerName ?? `#${res.ownerUserId}` }) : t('leadNurture.previewNone')}
          {res.detail && <span className="block text-xs text-slate-500">{res.detail}</span>}
        </p>
      )}
    </Card>
  );
}

/** Lead auto-assignment rules (round robin / least loaded by product line, province, source). */
export default function AssignmentRulesPage() {
  const { t } = useTranslation();
  const q = useApiQuery<AssignmentRule[]>(['lead-assignment-rules'], 'lead-assignment-rules');
  const [edit, setEdit] = useState<AssignmentRule | null | 'new'>(null);
  const [del, setDel] = useState<AssignmentRule | null>(null);
  const remove = useApiMutation({ fn: () => api.del(`lead-assignment-rules/${del!.id}`), invalidate: [['lead-assignment-rules']], success: t('common.deleted'), onSuccess: () => setDel(null) });
  const any = (xs: string[], f: (x: string) => string = (x) => x) => (xs.length ? xs.map(f).join(', ') : <span className="text-slate-400">{t('leadNurture.any')}</span>);
  return (
    <div className="space-y-4">
      <PageHeader title={t('leadNurture.rulesTitle')} subtitle={t('leadNurture.rulesSubtitle')}
        actions={<Button icon={<Plus className="h-4 w-4" />} onClick={() => setEdit('new')}>{t('leadNurture.createRule')}</Button>} />
      <Card bodyClassName="p-0">
        <DataTable<AssignmentRule> rows={q.data} loading={q.isLoading} error={q.error} onRetry={() => void q.refetch()} rowKey={(r) => r.id} empty={t('leadNurture.noRules')} columns={[
          { key: 'priority', header: t('leadNurture.priority'), align: 'right' },
          { key: 'name', header: t('common.name'), render: (r) => <div><div className="font-medium text-slate-900">{r.name}</div><Badge tone="info">{methodLabel(r.method)}</Badge></div> },
          { key: 'conditions', header: t('leadNurture.conditions'), render: (r) => (
            <div className="space-y-0.5 text-xs">
              <div>{t('leadNurture.productLines')}: {any(r.productLines, (x) => enumLabel('productLine', x))}</div>
              <div>{t('leadNurture.provinces')}: {any(r.provinces)}</div>
              <div>{t('leadNurture.sourceChannels')}: {any(r.sourceChannels, (x) => enumLabel('sourceChannel', x))}</div>
              {r.sourceWebsites.length > 0 && <div>{t('leadNurture.sourceWebsites')}: {r.sourceWebsites.join(', ')}</div>}
            </div>
          ) },
          { key: 'members', header: t('leadNurture.members'), render: (r) => r.members.map((m) => <span key={m.userId} className={m.isActive ? '' : 'text-slate-400 line-through'}>{m.fullName}{' '}</span>) },
          { key: 'isActive', header: t('common.status'), render: (r) => <BoolBadge value={r.isActive} yes={t('leadNurture.ruleOn')} no={t('leadNurture.ruleOff')} /> },
          { key: 'assignedCount', header: t('leadNurture.assignedCount'), align: 'right', render: (r) => <span title={formatDateTime(r.lastAssignedAt)}>{r.assignedCount}</span> },
          { key: 'actions', header: '', align: 'right', render: (r) => (
            <span className="flex justify-end gap-1">
              <Button size="sm" variant="ghost" aria-label={t('common.edit')} icon={<Pencil className="h-4 w-4" />} onClick={() => setEdit(r)} />
              <Button size="sm" variant="ghost" aria-label={t('common.delete')} icon={<Trash2 className="h-4 w-4 text-red-500" />} onClick={() => setDel(r)} />
            </span>
          ) },
        ]} />
      </Card>
      <PreviewCard />
      <p className="text-xs text-slate-500">{t('leadNurture.rulesFallback')}</p>
      <RuleDialog open={edit !== null} onClose={() => setEdit(null)} rule={edit === 'new' ? null : edit} />
      <ConfirmDialog open={del !== null} onClose={() => setDel(null)} danger loading={remove.isPending} onConfirm={() => remove.mutate()} />
    </div>
  );
}
