// xFlow AI CRM - k6 load test (lead intake with HMAC, list endpoints, dashboards, report export).
//
//   k6 run tools/perf/crm-perf.js                                   # k6 installed locally
//   tools/perf/run.sh                                               # same through the grafana/k6 docker image
//
// Environment:
//   PERF_BASE_URL      API base URL (default http://localhost:5080). NEVER point it at production: the test creates leads.
//   PERF_EMAIL / PERF_PASSWORD   an administrator (needs integration.manage to register the load-test application)
//   PERF_VUS           virtual users per read scenario (default 5)      PERF_DURATION   per scenario (default 60s)
//   PERF_INTAKE_VUS    virtual users posting leads (default 3: intake is serialised by design - duplicate check + assignment
//                      run under an application lock - so its throughput is capped per database, see docs/TEST_REPORT.md)
//   PERF_SEED_LEADS    leads created in setup() so the list endpoints page through real rows (default 200)
//   PERF_SCENARIOS     comma list of lead_intake,lists,dashboards,report_export (default: all)
//   PERF_SUMMARY_FILE  where to write the JSON summary (default tools/perf/results/summary.json)
//
// setup() registers a dedicated integration application "perf-<timestamp>" (scope lead.write, 6000 req/min) through the
// admin API and signs every intake request exactly like a website (X-Api-Key + X-Timestamp + X-Signature, see
// docs/INTEGRATION_GUIDE.md). teardown() deactivates that application. No data is written to the database directly.
import http from 'k6/http';
import crypto from 'k6/crypto';
import { check, fail } from 'k6';

const BASE = (__ENV.PERF_BASE_URL || 'http://localhost:5080').replace(/\/$/, '');
const VUS = Number(__ENV.PERF_VUS || 5);
const INTAKE_VUS = Number(__ENV.PERF_INTAKE_VUS || 3);
const DURATION = __ENV.PERF_DURATION || '60s';
const SEED = Number(__ENV.PERF_SEED_LEADS || 200);
const SUMMARY_FILE = __ENV.PERF_SUMMARY_FILE || 'tools/perf/results/summary.json';
const ALL = ['lead_intake', 'lists', 'dashboards', 'report_export'];
const ENABLED = (__ENV.PERF_SCENARIOS || ALL.join(',')).split(',').map((s) => s.trim()).filter((s) => ALL.includes(s));

const EXEC = { lead_intake: 'leadIntake', lists: 'lists', dashboards: 'dashboards', report_export: 'reportExport' };
// p95 budgets (ms) per scenario: a regression above them fails the run
const P95 = { lead_intake: 800, lists: 500, dashboards: 1500, report_export: 2500 };

const scenarios = {};
const thresholds = { http_req_failed: ['rate<0.01'], checks: ['rate>0.99'] };
for (const name of ENABLED) {
  scenarios[name] = { executor: 'constant-vus', exec: EXEC[name], vus: name === 'lead_intake' ? INTAKE_VUS : name === 'report_export' ? Math.max(1, Math.ceil(VUS / 2)) : VUS, duration: DURATION };
  thresholds[`http_req_duration{scenario:${name}}`] = [`p(95)<${P95[name]}`];
  thresholds[`http_req_failed{scenario:${name}}`] = ['rate<0.01'];
  thresholds[`http_reqs{scenario:${name}}`] = ['count>0'];
}

export const options = {
  scenarios,
  thresholds,
  summaryTrendStats: ['avg', 'min', 'med', 'p(90)', 'p(95)', 'p(99)', 'max'],
  setupTimeout: '300s',
  teardownTimeout: '60s',
};

const json = { 'Content-Type': 'application/json; charset=utf-8' };
const authHeaders = (token) => ({ ...json, Authorization: `Bearer ${token}` });

function rnd(n) { return Math.floor(Math.random() * n); }
function phone() { return `09${String(10000000 + rnd(89999999))}`; }

function signedLead(app, tag) {
  const path = '/api/integration/v1/leads';
  const p = phone();
  const body = JSON.stringify({
    fullName: `Khách hàng tải thử ${tag} ${p.slice(-4)}`, phone: p, email: `perf-${p}@perf.example`, companyName: `Công ty tải thử ${p.slice(-5)}`,
    message: 'Cần tư vấn phần mềm nhân sự', landingPage: 'https://hronline.vn/dang-ky', utmSource: 'k6', marketingConsent: false,
  });
  const ts = String(Math.floor(Date.now() / 1000));
  const sig = crypto.hmac('sha256', app.hmacSecret, `${ts}\nPOST\n${path}\n${crypto.sha256(body, 'hex')}`, 'hex');
  return http.post(`${BASE}${path}`, body, {
    headers: { ...json, 'X-Api-Key': app.apiKey, 'X-Timestamp': ts, 'X-Signature': sig, 'Idempotency-Key': `perf-${ts}-${p}-${rnd(1e9)}` },
    tags: { name: 'POST /api/integration/v1/leads' },
  });
}

export function setup() {
  const login = http.post(`${BASE}/api/v1/auth/login`, JSON.stringify({ email: __ENV.PERF_EMAIL, password: __ENV.PERF_PASSWORD }), { headers: json });
  if (login.status !== 200) fail(`admin login failed: ${login.status} ${login.body}`);
  const token = login.json('accessToken');
  const created = http.post(`${BASE}/api/v1/integration/applications`, JSON.stringify({
    code: `perf-${Date.now().toString(36)}`, name: 'k6 load test', productLine: 'HRONLINE', scopes: ['lead.write'], rateLimitPerMinute: 6000, requireSignature: true,
  }), { headers: authHeaders(token) });
  if (created.status !== 200 && created.status !== 201) fail(`cannot register the load-test integration application: ${created.status} ${created.body}`);
  const app = { id: created.json('application.id'), apiKey: created.json('credentials.apiKey'), hmacSecret: created.json('credentials.hmacSecret') };
  for (let i = 0; i < SEED; i++) {
    const r = signedLead(app, 'seed');
    if (r.status >= 300) fail(`seeding lead ${i} failed: ${r.status} ${r.body}`);
  }
  return { token, app };
}

export function leadIntake(data) {
  const r = signedLead(data.app, 'k6');
  check(r, { 'intake 2xx': (x) => x.status === 200 || x.status === 201, 'intake returns leadCode': (x) => !!x.json('leadCode') });
}

const LISTS = [
  ['/api/v1/leads?page=1&pageSize=20', 'GET leads'],
  ['/api/v1/leads?page=3&pageSize=20&search=t%E1%BA%A3i', 'GET leads search'],
  ['/api/v1/opportunities?page=1&pageSize=20', 'GET opportunities'],
  ['/api/v1/projects?page=1&pageSize=20', 'GET projects'],
  ['/api/v1/customers?page=1&pageSize=20', 'GET customers'],
];
export function lists(data) {
  const [url, name] = LISTS[rnd(LISTS.length)];
  const r = http.get(`${BASE}${url}`, { headers: authHeaders(data.token), tags: { name } });
  check(r, { 'list 200': (x) => x.status === 200 });
}

const DASHBOARDS = [
  ['/api/v1/dashboard/executive', 'GET dashboard executive'],
  ['/api/v1/dashboard/sales', 'GET dashboard sales'],
  ['/api/v1/dashboard/marketing', 'GET dashboard marketing'],
  ['/api/v1/dashboard/delivery', 'GET dashboard delivery'],
  ['/api/v1/reports/analytics/projects', 'GET analytics projects'],
  ['/api/v1/reports/analytics/tickets', 'GET analytics tickets'],
];
export function dashboards(data) {
  const [url, name] = DASHBOARDS[rnd(DASHBOARDS.length)];
  const r = http.get(`${BASE}${url}`, { headers: authHeaders(data.token), tags: { name } });
  check(r, { 'dashboard 200': (x) => x.status === 200 });
}

const REPORTS = ['leads-by-source', 'pipeline', 'sales-by-owner', 'revenue-by-month'];
export function reportExport(data) {
  const name = REPORTS[rnd(REPORTS.length)];
  const r = http.get(`${BASE}/api/v1/reports/${name}?format=xlsx`, { headers: authHeaders(data.token), tags: { name: 'GET report xlsx' }, responseType: 'binary' });
  check(r, { 'export 200 xlsx': (x) => x.status === 200 && String(x.headers['Content-Type'] || '').includes('spreadsheetml') });
}

export function teardown(data) {
  const app = http.get(`${BASE}/api/v1/integration/applications/${data.app.id}`, { headers: authHeaders(data.token) });
  if (app.status !== 200) return;
  const a = app.json();
  http.put(`${BASE}/api/v1/integration/applications/${data.app.id}`, JSON.stringify({
    name: a.name, website: a.website, productLine: a.productLine, requireSignature: a.requireSignature, ipAllowlist: a.ipAllowlist,
    rateLimitPerMinute: a.rateLimitPerMinute, defaultOwnerUserId: a.defaultOwnerUserId, scopes: a.scopes, description: 'k6 load test (finished)',
    isActive: false, rowVersion: a.rowVersion,
  }), { headers: authHeaders(data.token) });
}

function fmt(v) { return v === undefined ? '-' : Number(v).toFixed(1); }
export function handleSummary(data) {
  const m = data.metrics;
  // scenarios run in parallel for DURATION; setup()/teardown() requests carry no scenario tag and are not counted
  const unit = { ms: 0.001, s: 1, m: 60, h: 3600 };
  const secs = DURATION.match(/(\d+(?:\.\d+)?)(ms|s|m|h)/g).reduce((t, part) => { const [, v, u] = part.match(/(\d+(?:\.\d+)?)(ms|s|m|h)/); return t + Number(v) * unit[u]; }, 0);
  const rows = ENABLED.map((s) => {
    const d = m[`http_req_duration{scenario:${s}}`]?.values || {};
    const n = m[`http_reqs{scenario:${s}}`]?.values?.count || 0;
    const f = m[`http_req_failed{scenario:${s}}`]?.values?.rate || 0;
    return { scenario: s, requests: n, rps: n / secs, p50: d.med, p95: d['p(95)'], p99: d['p(99)'], max: d.max, errorRate: f };
  });
  const lines = ['', 'scenario        requests     rps    p50 ms   p95 ms   p99 ms   max ms   errors',
    ...rows.map((r) => `${r.scenario.padEnd(15)} ${String(r.requests).padStart(8)} ${fmt(r.rps).padStart(7)} ${fmt(r.p50).padStart(9)} ${fmt(r.p95).padStart(8)} ${fmt(r.p99).padStart(8)} ${fmt(r.max).padStart(8)} ${(r.errorRate * 100).toFixed(2).padStart(7)}%`),
    '', `checks passed: ${((m.checks?.values?.rate || 0) * 100).toFixed(2)}%  thresholds: ${Object.values(m).some((x) => x.thresholds && Object.values(x.thresholds).some((t) => !t.ok)) ? 'FAILED' : 'ok'}`, ''];
  return { stdout: lines.join('\n'), [SUMMARY_FILE]: JSON.stringify({ baseUrl: BASE, vus: VUS, intakeVus: INTAKE_VUS, duration: DURATION, seedLeads: SEED, scenarios: rows }, null, 2) };
}
