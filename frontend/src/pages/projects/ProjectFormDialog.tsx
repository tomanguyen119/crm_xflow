import { useEffect, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { HealthStatuses, ProductLines } from '@/lib/codes';
import { toDateInput } from '@/lib/format';
import { useApiMutation } from '@/lib/hooks';
import type { Project } from '@/types/delivery';
import type { Contract } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { EnumSelect, Field, Input, Select, Textarea } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { RemoteSelect } from '@/components/shared/RemoteSelect';
import { CustomerSelect, ProductSelect, UserSelect } from '@/components/shared/pickers';

interface Template { code: string; name: string; productLine?: string | null }

/** Create (no `project`) or edit a delivery project. */
export function ProjectFormDialog({ open, onClose, project }: { open: boolean; onClose: () => void; project?: Project | null }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const templates = useQuery({ queryKey: ['projects', 'templates'], queryFn: () => api.get<Template[]>('projects/checklist-templates'), enabled: open && !project });
  const blank = { name: '', customerId: null as number | null, contractId: null as number | null, productId: null as number | null, productLine: '', scope: '', startDate: '',
    plannedEndDate: '', projectManagerId: null as number | null, budget: '', templateCode: '', customerSummary: '', healthStatus: 'GREEN' };
  const [v, setV] = useState(blank);
  const [touched, setTouched] = useState(false);
  useEffect(() => {
    if (!open) return;
    setTouched(false);
    setV(project ? { ...blank, name: project.name, customerId: project.customerId, contractId: project.contractId ?? null, productId: project.productId ?? null,
      productLine: project.productLine ?? '', scope: project.scope ?? '', startDate: toDateInput(project.startDate), plannedEndDate: toDateInput(project.plannedEndDate),
      projectManagerId: project.projectManagerId ?? null, budget: project.budget?.toString() ?? '', customerSummary: project.customerSummary ?? '', healthStatus: project.healthStatus } : blank);
  }, [open, project]); // eslint-disable-line react-hooks/exhaustive-deps
  const save = useApiMutation({
    fn: () => project
      ? api.put(`projects/${project.id}`, { name: v.name.trim(), scope: v.scope || null, startDate: v.startDate || null, plannedEndDate: v.plannedEndDate || null,
        projectManagerId: v.projectManagerId, budget: v.budget ? Number(v.budget) : null, customerSummary: v.customerSummary || null, healthStatus: v.healthStatus, rowVersion: project.rowVersion })
      : api.post<{ id: number }>('projects', { name: v.name.trim(), customerId: v.customerId, contractId: v.contractId, productId: v.productId, productLine: v.productLine || null,
        scope: v.scope || null, startDate: v.startDate || null, projectManagerId: v.projectManagerId, budget: v.budget ? Number(v.budget) : null, templateCode: v.templateCode || null }),
    invalidate: [['projects']],
    onSuccess: (r) => { onClose(); const id = (r as { id?: number } | undefined)?.id; if (!project && id) navigate(`/projects/${id}`); },
  });
  const invalid = !v.name.trim() || (!project && !v.customerId);
  return (
    <Modal open={open} onClose={onClose} size="lg" title={project ? t('projects.edit') : t('projects.create')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={save.isPending} onClick={() => { setTouched(true); if (!invalid) save.mutate(); }}>{t('common.save')}</Button></>}>
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <Field label={t('projects.name')} required className="sm:col-span-2" error={touched && !v.name.trim() ? t('validation.required') : undefined}><Input value={v.name} onChange={(e) => setV({ ...v, name: e.target.value })} /></Field>
        {!project && (
          <>
            <Field label={t('projects.customer')} required error={touched && !v.customerId ? t('validation.required') : undefined}><CustomerSelect value={v.customerId} onChange={(id) => setV({ ...v, customerId: id, contractId: null })} /></Field>
            <Field label={t('projects.contract')}>
              <RemoteSelect<Contract> path="contracts" value={v.contractId} onChange={(id) => setV({ ...v, contractId: id })} extraQuery={v.customerId ? { customerId: v.customerId } : undefined}
                getLabel={(c) => `${c.code} — ${c.title}`} disabled={!v.customerId} />
            </Field>
            <Field label={t('projects.product')}><ProductSelect value={v.productId} onChange={(id) => setV({ ...v, productId: id })} /></Field>
            <Field label={t('projects.productLine')}><EnumSelect group="productLine" codes={ProductLines} value={v.productLine} onChange={(e) => setV({ ...v, productLine: e.target.value })} /></Field>
            <Field label={t('projects.templateCode')} className="sm:col-span-2">
              <Select value={v.templateCode} onChange={(e) => setV({ ...v, templateCode: e.target.value })}>
                <option value="">{t('common.select')}</option>
                {(templates.data ?? []).map((x) => <option key={x.code} value={x.code}>{x.name}</option>)}
              </Select>
            </Field>
          </>
        )}
        <Field label={t('projects.pm')}><UserSelect value={v.projectManagerId} onChange={(id) => setV({ ...v, projectManagerId: id })} /></Field>
        <Field label={t('projects.budget')}><Input type="number" min={0} value={v.budget} onChange={(e) => setV({ ...v, budget: e.target.value })} /></Field>
        <Field label={t('projects.startDate')}><Input type="date" value={v.startDate} onChange={(e) => setV({ ...v, startDate: e.target.value })} /></Field>
        {project && <Field label={t('projects.plannedEndDate')}><Input type="date" value={v.plannedEndDate} onChange={(e) => setV({ ...v, plannedEndDate: e.target.value })} /></Field>}
        {project && <Field label={t('projects.health')}><EnumSelect group="health" codes={HealthStatuses} placeholder={false} value={v.healthStatus} onChange={(e) => setV({ ...v, healthStatus: e.target.value })} /></Field>}
        <Field label={t('projects.scope')} className="sm:col-span-2"><Textarea rows={3} value={v.scope} onChange={(e) => setV({ ...v, scope: e.target.value })} /></Field>
        {project && <Field label={t('projects.customerSummary')} className="sm:col-span-2"><Textarea rows={2} value={v.customerSummary} onChange={(e) => setV({ ...v, customerSummary: e.target.value })} /></Field>}
      </div>
    </Modal>
  );
}
