import { useCallback, useEffect, useMemo, useState, type DragEvent } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import {
  Background, Controls, Handle, MiniMap, Position, ReactFlow, ReactFlowProvider, addEdge, useEdgesState, useNodesState, useReactFlow,
  type Connection, type Edge, type Node, type NodeProps,
} from '@xyflow/react';
import clsx from 'clsx';
import { CheckCircle2, Flag, Pause, Play, Save, ShieldCheck, Trash2, FlaskConical } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api, type Paged } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { normalizePaged, useApiMutation, useApiQuery } from '@/lib/hooks';
import { enumLabel, tx } from '@/lib/i18n-helpers';
import { P } from '@/lib/permissions';
import {
  autoLayout, FALLBACK_SCHEMAS, KNOWN_NODE_TYPES, normalizeTriggerEvents, parseConfigSchema, parseDefinition, placeholderRoots, triggerLabel, triggerOptions, validateWorkflow,
  type ConfigField, type ValidationIssue, type WfDefinition,
} from '@/lib/workflow';
import { useToast } from '@/lib/toast';
import { Button } from '@/components/ui/Button';
import { Card, PageHeader } from '@/components/ui/Card';
import { StatusBadge } from '@/components/ui/Badge';
import { Checkbox, Field, Input, Select, Textarea } from '@/components/ui/form';
import { ErrorState, LoadingState } from '@/components/ui/states';
import { definitionText, defaultTriggerSettings, hasTriggerSettings, normalizeTriggerSettings, validateTriggerSettings, type TriggerSettings } from '@/lib/automationX';
import { TriggerSettingsEditor } from '@/components/automation/TriggerSettingsEditor';
import { WorkflowVersionsPanel } from '@/components/automation/WorkflowVersionsPanel';
import { TestRunDialog, type Workflow } from './WorkflowsPage';
import { defaultConfig, hasElsePort } from '@/lib/campaignNodes';
import { NodeStatsPanel } from '@/components/automation/NodeStatsPanel';

/** `automation/meta`: triggerEvents are objects {code,label,entityType,contextRoots} (see normalizeTriggerEvents). */
interface Meta { triggerEvents?: unknown; nodeTypes?: { type: string; configSchema?: unknown }[] }


function VariablePicker({ roots }: { roots: string[] }) {
  const { t } = useTranslation();
  const toast = useToast();
  if (!roots.length) return <p className="text-[11px] text-slate-500">{t('automation.variablesNone')}</p>;
  return (
    <div data-testid="wf-variables">
      <div className="mb-1 text-xs font-medium text-slate-600">{t('automation.variables')}</div>
      <div className="flex flex-wrap gap-1">
        {roots.map((r) => (
          <button key={r} type="button" title={tx(`automation.contextRoot.${r}`, { defaultValue: r })}
            onClick={() => void navigator.clipboard?.writeText(`{{${r}.}}`).then(() => toast.success(t('common.copied')))}
            className="rounded border border-slate-200 bg-slate-50 px-1.5 py-0.5 font-mono text-[11px] text-slate-700 hover:border-brand-400 hover:bg-brand-50">
            {`{{${r}.…}}`} <span className="font-sans text-slate-500">{tx(`automation.contextRoot.${r}`, { defaultValue: r })}</span>
          </button>
        ))}
      </div>
      <p className="mt-1 text-[11px] text-slate-500">{t('automation.variablesHint', { example: `{{${roots[0]}.name}}` })}</p>
    </div>
  );
}
type NodeData = { type: string; config: Record<string, unknown>; isStart: boolean; hasError: boolean };
type FlowNode = Node<NodeData, 'wf'>;

function WfNodeView({ id, data, selected }: NodeProps<FlowNode>) {
  const { t } = useTranslation();
  const isEnd = data.type === 'end';
  const summary = Object.entries(data.config ?? {}).filter(([, v]) => v !== '' && v !== null && v !== undefined).slice(0, 2).map(([k, v]) => `${k}: ${String(v)}`).join(' · ');
  return (
    <div className={clsx('min-w-[190px] max-w-[240px] rounded-lg border bg-white px-3 py-2 text-xs shadow-sm', selected ? 'border-brand-600 ring-2 ring-brand-200' : data.hasError ? 'border-red-400' : 'border-slate-300', isEnd && 'bg-slate-50')}>
      {!data.isStart && <Handle type="target" position={Position.Top} className="!h-2.5 !w-2.5 !bg-slate-400" />}
      <div className="flex items-center gap-1.5">
        {data.isStart && <Flag className="h-3.5 w-3.5 text-accent-600" />}
        <span className="font-semibold text-slate-800">{enumLabel('nodeType', data.type)}</span>
        <span className="ml-auto font-mono text-[10px] text-slate-400">{id}</span>
      </div>
      {summary && <div className="mt-0.5 truncate text-[11px] text-slate-500">{summary}</div>}
      {!isEnd && (
        <>
          <Handle type="source" id="next" position={Position.Bottom} className="!h-2.5 !w-2.5 !bg-brand-600" title={t('automation.nextPort')} />
          {hasElsePort(data.type) && <Handle type="source" id="else" position={Position.Right} className="!h-2.5 !w-2.5 !bg-amber-500" title={t('automation.elsePort')} />}
        </>
      )}
    </div>
  );
}
const nodeTypes = { wf: WfNodeView };

function toFlow(def: WfDefinition): { nodes: FlowNode[]; edges: Edge[] } {
  const laid = autoLayout(def);
  const nodes: FlowNode[] = laid.nodes.map((n) => ({ id: n.id, type: 'wf', position: { x: n.x ?? 0, y: n.y ?? 0 }, data: { type: n.type, config: n.config ?? {}, isStart: n.id === def.start, hasError: false } }));
  const edges: Edge[] = [];
  for (const n of laid.nodes) {
    if (n.next) edges.push(edgeOf(n.id, n.next, 'next'));
    if (n.else) edges.push(edgeOf(n.id, n.else, 'else'));
  }
  return { nodes, edges };
}
function edgeOf(source: string, target: string, handle: 'next' | 'else'): Edge {
  return { id: `${source}-${handle}-${target}`, source, target, sourceHandle: handle, label: handle === 'else' ? tx('automation.elsePort') : undefined, style: { stroke: handle === 'else' ? '#f59e0b' : '#4338ca' }, animated: handle === 'else' };
}
function fromFlow(nodes: FlowNode[], edges: Edge[], start: string): WfDefinition {
  return {
    start,
    nodes: nodes.map((n) => ({
      id: n.id, type: n.data.type, config: n.data.config,
      next: edges.find((e) => e.source === n.id && (e.sourceHandle ?? 'next') === 'next')?.target ?? null,
      else: edges.find((e) => e.source === n.id && e.sourceHandle === 'else')?.target ?? null,
      x: Math.round(n.position.x), y: Math.round(n.position.y),
    })),
  };
}

function ConfigForm({ fields, config, onChange, templates }: { fields: ConfigField[]; config: Record<string, unknown>; onChange: (c: Record<string, unknown>) => void; templates: string[] }) {
  const set = (k: string, v: unknown) => onChange({ ...config, [k]: v });
  return (
    <div className="space-y-2">
      {fields.map((f) => {
        const val = config[f.key];
        const label = f.label ?? f.key;
        if (f.type === 'boolean') return <Checkbox key={f.key} label={label} checked={!!val} onChange={(e) => set(f.key, e.target.checked)} />;
        const opts = f.options ?? (f.key === 'template' && templates.length ? templates : undefined);
        return (
          <Field key={f.key} label={label} required={f.required}>
            {opts ? (
              <Select value={String(val ?? '')} onChange={(e) => set(f.key, e.target.value)}>
                <option value="" />
                {opts.map((o) => <option key={o} value={o}>{o}</option>)}
              </Select>
            ) : f.type === 'text' ? (
              <Textarea rows={4} value={String(val ?? '')} onChange={(e) => set(f.key, e.target.value)} />
            ) : (
              <Input type={f.type === 'number' ? 'number' : 'text'} value={val === undefined || val === null ? '' : String(val)} onChange={(e) => set(f.key, f.type === 'number' ? (e.target.value === '' ? '' : Number(e.target.value)) : e.target.value)} />
            )}
          </Field>
        );
      })}
    </div>
  );
}

function Builder({ workflow, meta }: { workflow: Workflow | null; meta: Meta | undefined }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const nav = useNavigate();
  const rf = useReactFlow();
  const initial = useMemo(() => toFlow(parseDefinition(definitionText(workflow))), [workflow]);
  const [nodes, setNodes, onNodesChange] = useNodesState<FlowNode>(initial.nodes);
  const [edges, setEdges, onEdgesChange] = useEdgesState<Edge>(initial.edges);
  const [start, setStart] = useState(parseDefinition(definitionText(workflow)).start);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [issues, setIssues] = useState<ValidationIssue[] | null>(null);
  const [head, setHead] = useState({ code: workflow?.code ?? '', name: workflow?.name ?? '', description: workflow?.description ?? '', triggerEvent: workflow?.triggerEvent ?? '', maxRunsPerEntityPerDay: workflow?.maxRunsPerEntityPerDay ?? 5 });
  const [triggerSettings, setTriggerSettings] = useState<TriggerSettings | null>(workflow?.triggerConfig ?? (workflow ? defaultTriggerSettings(workflow.triggerEvent) : null));
  const [rawText, setRawText] = useState('');
  const [rawError, setRawError] = useState(false);
  const [testing, setTesting] = useState(false);
  const manage = can(P.AutomationManage) && !(workflow?.status === 'ARCHIVED');

  const templates = useQuery({ queryKey: ['message-templates', 'codes'], queryFn: () => api.get<Paged<{ code: string }> | { code: string }[]>('message-templates', { pageSize: 200 }).then((d) => [...new Set(normalizePaged(d).items.map((x) => x.code))]), enabled: can(P.MessagingManage) });

  const triggerEvents = useMemo(() => normalizeTriggerEvents(meta?.triggerEvents), [meta]);
  const selectedTrigger = triggerEvents.find((e) => e.code === head.triggerEvent);
  const paletteTypes = (meta?.nodeTypes?.map((n) => n.type) ?? KNOWN_NODE_TYPES).filter(Boolean);
  const fieldsFor = useCallback((type: string): ConfigField[] => parseConfigSchema(meta?.nodeTypes?.find((n) => n.type === type)?.configSchema) ?? FALLBACK_SCHEMAS[type] ?? [], [meta]);

  const selected = nodes.find((n) => n.id === selectedId) ?? null;
  useEffect(() => { setRawText(selected ? JSON.stringify(selected.data.config, null, 2) : ''); setRawError(false); }, [selectedId]); // eslint-disable-line react-hooks/exhaustive-deps

  // keep visual flags in sync (start marker, error highlight)
  useEffect(() => {
    const bad = new Set((issues ?? []).map((i) => String(i.params?.id ?? '')));
    setNodes((ns) => ns.map((n) => (n.data.isStart === (n.id === start) && n.data.hasError === bad.has(n.id) ? n : { ...n, data: { ...n.data, isStart: n.id === start, hasError: bad.has(n.id) } })));
  }, [start, issues, setNodes]);

  const onConnect = useCallback((c: Connection) => {
    const handle = (c.sourceHandle ?? 'next') as 'next' | 'else';
    setEdges((es) => addEdge(edgeOf(c.source, c.target, handle), es.filter((e) => !(e.source === c.source && (e.sourceHandle ?? 'next') === handle))));
  }, [setEdges]);

  const addNode = (type: string, position?: { x: number; y: number }) => {
    const base = type.replace(/[^a-z]/g, '').slice(0, 2) || 'n';
    let i = 1;
    while (nodes.some((n) => n.id === `${base}${i}`)) i++;
    const id = `${base}${i}`;
    const pos = position ?? { x: 80 + (nodes.length % 4) * 240, y: 60 + Math.floor(nodes.length / 4) * 140 };
    setNodes((ns) => [...ns, { id, type: 'wf', position: pos, data: { type, config: defaultConfig(type), isStart: false, hasError: false } }]);
    if (!start) setStart(id);
    setSelectedId(id);
  };
  const onDrop = (e: DragEvent) => {
    e.preventDefault();
    const type = e.dataTransfer.getData('application/x-wf-node');
    if (type) addNode(type, rf.screenToFlowPosition({ x: e.clientX, y: e.clientY }));
  };
  const updateConfig = (config: Record<string, unknown>) => {
    if (!selected) return;
    setNodes((ns) => ns.map((n) => (n.id === selected.id ? { ...n, data: { ...n.data, config } } : n)));
    setRawText(JSON.stringify(config, null, 2));
  };
  const removeSelected = () => {
    if (!selected) return;
    setNodes((ns) => ns.filter((n) => n.id !== selected.id));
    setEdges((es) => es.filter((e) => e.source !== selected.id && e.target !== selected.id));
    if (start === selected.id) setStart('');
    setSelectedId(null);
  };

  const definition = () => fromFlow(nodes, edges, start);
  const runValidation = () => {
    const errs = [...validateTriggerSettings(head.triggerEvent, triggerSettings), ...validateWorkflow(definition(), head.triggerEvent)];
    if (!head.name.trim() || !head.code.trim() || !head.triggerEvent) errs.unshift({ key: 'validation.required' });
    setIssues(errs);
    return errs.length === 0;
  };
  const save = useApiMutation({
    fn: () => {
      const body = { ...head, maxRunsPerEntityPerDay: Number(head.maxRunsPerEntityPerDay) || 5, definition: definition(), triggerConfig: normalizeTriggerSettings(head.triggerEvent, triggerSettings), rowVersion: workflow?.rowVersion };
      return workflow ? api.put<Workflow>(`workflows/${workflow.id}`, body) : api.post<Workflow>('workflows', body);
    },
    invalidate: [['workflows']],
    onSuccess: (r) => { if (!workflow && r?.id) nav(`/automation/workflows/${r.id}`, { replace: true }); },
    onError: (e) => {
      const errs = (e as { errors?: Record<string, string[]> }).errors;
      if (errs) setIssues(Object.values(errs).flat().map((m) => ({ key: '__raw', params: { m } })));
    },
  });
  const status = useApiMutation({ fn: (a: 'activate' | 'pause') => api.post(`workflows/${workflow!.id}/${a}`), invalidate: [['workflows']], success: (_r) => t('common.done') });

  return (
    <div>
      <PageHeader backTo="/automation/workflows"
        title={<span className="flex items-center gap-2">{workflow ? workflow.name : t('automation.create')}{workflow && <StatusBadge group="workflowStatus" code={workflow.status} />}</span>}
        subtitle={workflow ? `${workflow.code} · ${t('automation.version')} ${workflow.versionNo}` : t('automation.builder')}
        actions={<>
          <Button variant="secondary" icon={<ShieldCheck className="h-4 w-4" />} onClick={runValidation}>{t('automation.validate')}</Button>
          {workflow && can(P.AutomationManage) && <Button variant="secondary" icon={<FlaskConical className="h-4 w-4" />} onClick={() => setTesting(true)}>{t('automation.testRun')}</Button>}
          {workflow && can(P.AutomationApprove) && workflow.status !== 'ACTIVE' && <Button variant="accent" icon={<Play className="h-4 w-4" />} loading={status.isPending} onClick={() => status.mutate('activate')}>{t('automation.activate')}</Button>}
          {workflow && can(P.AutomationApprove) && workflow.status === 'ACTIVE' && <Button variant="secondary" icon={<Pause className="h-4 w-4" />} loading={status.isPending} onClick={() => status.mutate('pause')}>{t('automation.pause')}</Button>}
          {manage && <Button icon={<Save className="h-4 w-4" />} loading={save.isPending} onClick={() => runValidation() && save.mutate()}>{workflow ? t('automation.saveNewVersion') : t('common.save')}</Button>}
        </>} />
      <Card className="mb-3">
        <div className="grid grid-cols-1 gap-3 md:grid-cols-5">
          <Field label={t('common.code')} required><Input value={head.code} disabled={!!workflow} onChange={(e) => setHead({ ...head, code: e.target.value })} /></Field>
          <Field label={t('common.name')} required className="md:col-span-2"><Input value={head.name} disabled={!manage} onChange={(e) => setHead({ ...head, name: e.target.value })} /></Field>
          <Field label={t('automation.triggerEvent')} required>
            <Select value={head.triggerEvent} disabled={!manage} onChange={(e) => { setHead({ ...head, triggerEvent: e.target.value }); setTriggerSettings(e.target.value === workflow?.triggerEvent && workflow.triggerConfig ? workflow.triggerConfig : defaultTriggerSettings(e.target.value)); }}>
              <option value="">{t('common.select')}</option>
              {triggerOptions(triggerEvents, head.triggerEvent).map((ev) => <option key={ev.code} value={ev.code}>{triggerLabel(ev)}</option>)}
            </Select>
            {selectedTrigger?.entityType && <p className="mt-1 text-[11px] text-slate-500">{t('automation.triggerEntity', { entity: enumLabel('entityType', selectedTrigger.entityType) })} · <code>{selectedTrigger.code}</code></p>}
          </Field>
          <Field label={t('automation.maxRuns')}><Input type="number" min={1} value={head.maxRunsPerEntityPerDay} disabled={!manage} onChange={(e) => setHead({ ...head, maxRunsPerEntityPerDay: Number(e.target.value) })} /></Field>
          <Field label={t('common.description')} className="md:col-span-5"><Input value={head.description} disabled={!manage} onChange={(e) => setHead({ ...head, description: e.target.value })} /></Field>
          {hasTriggerSettings(head.triggerEvent) && <div className="md:col-span-5"><TriggerSettingsEditor trigger={head.triggerEvent} value={triggerSettings} onChange={setTriggerSettings} disabled={!manage}
            nextRunAt={workflow?.status === 'ACTIVE' && workflow.triggerEvent === head.triggerEvent ? workflow.nextRunAt : null} /></div>}
        </div>
      </Card>
      {issues && (
        <div className={clsx('mb-3 rounded-lg border p-3 text-sm', issues.length ? 'border-red-200 bg-red-50 text-red-800' : 'border-accent-500/30 bg-accent-50 text-accent-700')} role="status" data-testid="wf-validation">
          {issues.length === 0 ? <span className="flex items-center gap-1"><CheckCircle2 className="h-4 w-4" />{t('automation.valid')}</span> : (
            <><div className="font-semibold">{t('automation.errorsTitle')}</div><ul className="ml-5 list-disc">{issues.map((i, n) => <li key={n}>{i.key === '__raw' ? String(i.params?.m) : tx(i.key, i.params)}</li>)}</ul></>
          )}
        </div>
      )}
      <div className="grid grid-cols-1 gap-3 lg:grid-cols-[180px_1fr_300px]">
        <Card title={t('automation.palette')} bodyClassName="p-2">
          <p className="mb-2 text-[11px] text-slate-500">{t('automation.dragHint')}</p>
          <div className="flex flex-row flex-wrap gap-1.5 lg:flex-col">
            {paletteTypes.map((type) => (
              <button key={type} type="button" draggable={manage} disabled={!manage}
                onDragStart={(e) => { e.dataTransfer.setData('application/x-wf-node', type); e.dataTransfer.effectAllowed = 'move'; }}
                onClick={() => addNode(type)}
                className="cursor-grab rounded-md border border-slate-200 bg-white px-2 py-1.5 text-left text-xs font-medium text-slate-700 hover:border-brand-400 hover:bg-brand-50 disabled:cursor-not-allowed disabled:opacity-50">
                {enumLabel('nodeType', type)}
              </button>
            ))}
          </div>
        </Card>
        <div className="h-[560px] overflow-hidden rounded-xl border border-slate-200 bg-white" onDrop={onDrop} onDragOver={(e) => { e.preventDefault(); e.dataTransfer.dropEffect = 'move'; }} data-testid="wf-canvas">
          <ReactFlow<FlowNode, Edge> nodes={nodes} edges={edges} nodeTypes={nodeTypes} onNodesChange={onNodesChange} onEdgesChange={onEdgesChange} onConnect={onConnect}
            onNodeClick={(_, n) => setSelectedId(n.id)} onPaneClick={() => setSelectedId(null)} nodesDraggable={manage} nodesConnectable={manage} elementsSelectable fitView deleteKeyCode={manage ? ['Delete', 'Backspace'] : null}>
            <Background gap={16} color="#e2e8f0" />
            <MiniMap pannable zoomable className="!hidden md:!block" />
            <Controls />
          </ReactFlow>
        </div>
        <Card title={t('automation.nodeConfig')}>
          {!selected ? <p className="text-sm text-slate-500">{t('automation.selectNode')}</p> : (
            <div className="space-y-3">
              <div className="flex items-center justify-between">
                <span className="text-sm font-semibold">{enumLabel('nodeType', selected.data.type)} <span className="font-mono text-xs text-slate-400">{selected.id}</span></span>
                {manage && <Button size="sm" variant="ghost" icon={<Trash2 className="h-4 w-4 text-red-500" />} onClick={removeSelected} aria-label={t('automation.removeNode')} />}
              </div>
              {start === selected.id ? <p className="flex items-center gap-1 text-xs text-accent-700"><Flag className="h-3.5 w-3.5" />{t('automation.isStart')}</p> : manage && <Button size="sm" variant="secondary" icon={<Flag className="h-4 w-4" />} onClick={() => setStart(selected.id)}>{t('automation.setStart')}</Button>}
              <fieldset disabled={!manage} className="space-y-3">
                <ConfigForm fields={fieldsFor(selected.data.type)} config={selected.data.config} onChange={updateConfig} templates={templates.data ?? []} />
                <Field label={t('automation.rawConfig')} error={rawError ? t('common.invalidJson') : undefined}>
                  <Textarea rows={6} className="font-mono text-xs" value={rawText} invalid={rawError} onChange={(e) => {
                    setRawText(e.target.value);
                    try { const v = JSON.parse(e.target.value || '{}') as unknown; if (v && typeof v === 'object' && !Array.isArray(v)) { setRawError(false); setNodes((ns) => ns.map((n) => (n.id === selected.id ? { ...n, data: { ...n.data, config: v as Record<string, unknown> } } : n))); } else setRawError(true); } catch { setRawError(true); }
                  }} />
                </Field>
              </fieldset>
              <p className="text-[11px] text-slate-500">{t('automation.placeholdersHint', { example: '{{lead.fullName}}' })}</p>
              <VariablePicker roots={placeholderRoots(triggerEvents, head.triggerEvent)} />
            </div>
          )}
        </Card>
      </div>
      {workflow && <p className="mt-3 text-xs text-slate-500"><Link className="text-brand-700 hover:underline" to={`/automation/executions?workflowId=${workflow.id}`}>{t('automation.executions')}</Link></p>}
      {workflow && <NodeStatsPanel workflowId={workflow.id} />}
      {workflow && <WorkflowVersionsPanel workflow={workflow} />}
      {workflow && <TestRunDialog open={testing} onClose={() => setTesting(false)} workflowId={workflow.id} />}
    </div>
  );
}

export default function WorkflowBuilderPage() {
  const { id } = useParams();
  const wfId = id && id !== 'new' ? Number(id) : null;
  const { t } = useTranslation();
  const wf = useApiQuery<Workflow>(['workflows', wfId], wfId ? `workflows/${wfId}` : null);
  const meta = useApiQuery<Meta>(['automation/meta'], 'automation/meta');
  if ((wfId && wf.isLoading) || meta.isLoading) return <LoadingState />;
  if (wfId && wf.error) return <ErrorState error={wf.error} onRetry={() => void wf.refetch()} />;
  return (
    <ReactFlowProvider>
      {meta.error && <div className="mb-2 rounded-md bg-amber-50 px-3 py-2 text-xs text-amber-800">{t('automation.noMeta')}</div>}
      <Builder key={`${wf.data?.id ?? 'new'}-${wf.data?.versionNo ?? 0}`} workflow={wf.data ?? null} meta={meta.data} />
    </ReactFlowProvider>
  );
}
