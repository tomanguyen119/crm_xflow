import sys, collections
cols = collections.OrderedDict()
for line in open('cols.tsv', encoding='utf-8'):
    p = line.rstrip('\n').split('\t')
    if len(p) < 8: continue
    cols.setdefault((p[0], p[1]), []).append(p[2:])
idx = collections.defaultdict(list)
for line in open('idx.tsv', encoding='utf-8'):
    p = line.rstrip('\n').split('\t')
    if len(p) < 6: continue
    idx[(p[0], p[1])].append(p[2:])
views = [l.strip().split('\t') for l in open('views.tsv', encoding='utf-8') if l.strip()]
# foreign keys: child schema, child table, child column, parent schema, parent table, child column nullable (1/0)
fks = [l.rstrip('\n').split('\t') for l in open('fks.tsv', encoding='utf-8') if l.count('\t') >= 5]
SCHEMAS = {
 'sec': 'Bảo mật & tổ chức: người dùng, phòng ban, vai trò, quyền, refresh token, kỹ năng nhân sự.',
 'core': 'Dịch vụ dùng chung: audit log, thông báo, tệp đính kèm (quét virus), cấu hình (bí mật mã hoá AES-GCM).',
 'crm': 'CRM: sản phẩm/module/bảng giá, khách hàng, người liên hệ, lead, cơ hội (12 giai đoạn), hoạt động, công việc.',
 'sales': 'Bán hàng: báo giá (phiên bản), hợp đồng, lịch thanh toán, thanh toán, đối soát ngân hàng; view công nợ.',
 'intg': 'Tích hợp website: ứng dụng tích hợp (API key/HMAC), nhật ký request, webhook, đồng bộ hai chiều.',
 'wf': 'Automation: outbox sự kiện miền, workflow + phiên bản, thực thi, nhật ký thực thi.',
 'mkt': 'Marketing: mẫu tin, nhật ký gửi, huỷ đăng ký, phân khúc, chiến dịch, người nhận, tracking, tag.',
 'discovery': 'Tìm kiếm khách hàng tiềm năng (AI Lead Discovery): nguồn, chiến dịch, lần chạy, kết quả.',
 'prj': 'Dự án triển khai: checklist mẫu, dự án, thành viên, giai đoạn, công việc (WBS), phụ thuộc, bình luận, phê duyệt, dữ liệu khách gửi.',
 'sup': 'Hỗ trợ: chính sách SLA, ticket, bình luận, lịch sử, yêu cầu thay đổi, kho tri thức.',
 'ai': 'AI Agent Center: hội thoại, tin nhắn, lời gọi tool, hành động đề xuất (cần xác nhận), insight, sổ token, nguồn tri thức.',
 'cs': 'Customer success: sản phẩm khách đang dùng, điểm sức khoẻ khách hàng và lịch sử.',
}

# Spec PHẦN XV (table names of the specification) -> implementation. Maintained here (the rest of the file is generated):
# check it when a migration adds or renames a table; gen-db-doc.sh fails if a table named here does not exist.
MAPPING = [
 ('Integration', [
  ('IntegrationSources', 'intg.IntegrationApplications', 'Mỗi website/đối tác là một ứng dụng tích hợp (Code, Website, ProductLine, DefaultOwnerUserId); lead ghi nguồn ở crm.Leads.SourceApplicationId/SourceWebsite'),
  ('IntegrationApplications', 'intg.IntegrationApplications', 'scope, rate limit, IP allowlist, callback URL/secret, đồng bộ'),
  ('IntegrationApiKeys', 'intg.IntegrationApiKeys', 'chỉ lưu hash + prefix; xoay vòng có thời gian chồng lấn'),
  ('IntegrationRequests', 'intg.IntegrationRequests', 'mọi request vào (cả bị từ chối), idempotency key, payload đã lọc bí mật'),
  ('IntegrationWebhookEvents', 'intg.WebhookEvents, intg.WebhookSubscriptions', 'webhook ra (sự kiện CRM → website), đăng ký theo sự kiện'),
  ('IntegrationSyncLogs', 'intg.IntegrationSyncLogs', 'đồng bộ hai chiều, retry/dead-letter'),
 ]),
 ('Lead & Customer', [
  ('Leads', 'crm.Leads', ''),
  ('LeadSources', 'crm.Leads.SourceChannel / SourceApplicationId / SourceWebsite / LandingPage / Utm*', 'nguồn là thuộc tính của lead (không cần bảng riêng); báo cáo `leads-by-source`'),
  ('LeadActivities', 'crm.Activities (EntityType = LEAD)', 'bảng hoạt động dùng chung cho lead / khách hàng / cơ hội / báo giá / hợp đồng'),
  ('LeadScores', 'crm.Leads.Score / Grade / ScoreReasonsJson / ScoredAt, crm.LeadEnrichmentLogs', 'điểm hiện tại + lý do; lịch sử làm giàu dữ liệu'),
  ('LeadCampaigns', 'crm.Leads.UtmCampaign, mkt.CampaignRecipients, mkt.NurtureEnrollments, discovery.Campaigns', 'lead từ chiến dịch quảng cáo / chăm sóc / tìm kiếm khách hàng'),
  ('Customers', 'crm.Customers', ''),
  ('CustomerContacts', 'crm.Contacts', ''),
  ('CustomerAddresses', 'crm.Customers.Address / Province / Country', 'một địa chỉ giao dịch cho mỗi khách hàng doanh nghiệp'),
  ('CustomerProducts', 'cs.CustomerProducts', 'sản phẩm/module khách đang dùng, hạn bảo trì'),
  ('CustomerInteractions', 'crm.Activities, mkt.MessageDeliveryLogs, mkt.InboundMessages, mkt.MessageReplies', 'cuộc gọi/gặp/ghi chú + tin email/Zalo/SMS gửi và nhận'),
 ]),
 ('Marketing', [
  ('MarketingCampaigns', 'mkt.Campaigns, mkt.CampaignVariants, mkt.CampaignLinks, mkt.CampaignEvents', 'A/B, tracking link, sự kiện mở/click'),
  ('MarketingSegments', 'mkt.Segments', 'điều kiện phân khúc (JSON)'),
  ('MarketingTemplates', 'mkt.MessageTemplates, mkt.ZnsTemplates', 'mẫu email (có DesignJson)/Zalo/SMS; mẫu ZNS đồng bộ từ Zalo'),
  ('MarketingMessages', 'mkt.CampaignRecipients, mkt.MessageDeliveryLogs', 'mỗi người nhận của chiến dịch → một bản ghi gửi'),
  ('EmailAccounts', 'core.Settings (messaging.email*), mkt.EmailSendingDomains, mkt.EmailDomainDnsRecords', 'cấu hình SMTP/SendGrid/SES/Mailgun (bí mật mã hoá) + tên miền gửi'),
  ('ZaloAccounts', 'mkt.ZaloOaConnections, mkt.ZaloUsers, core.Settings (messaging.zalo)', 'OA kết nối OAuth, người theo dõi'),
  ('SmsProviders', 'core.Settings (messaging.sms)', 'nhà cung cấp SMS + ngân sách'),
  ('MessageDeliveryLogs', 'mkt.MessageDeliveryLogs, mkt.EmailProviderEvents, mkt.ProviderCallbacks', ''),
  ('UnsubscribeRecords', 'mkt.UnsubscribeRecords, mkt.EmailSuppressions', 'huỷ đăng ký theo kênh + suppression bounce/complaint'),
 ]),
 ('Sales', [
  ('Opportunities', 'crm.Opportunities', ''),
  ('OpportunityActivities', 'crm.Activities (EntityType = OPPORTUNITY), crm.OpportunityStageHistory', ''),
  ('Products', 'crm.Products, crm.ProductPackages, crm.ProductPackageVersions', ''),
  ('ProductModules', 'crm.ProductModules, crm.ProductPackageVersionModules', ''),
  ('PriceLists', 'crm.PriceLists, crm.PriceListItems', ''),
  ('Quotations', 'sales.Quotations, sales.QuotationShareLinks, sales.QuotationViews, sales.QuotationEmails', 'phiên bản báo giá, link chia sẻ'),
  ('QuotationDetails', 'sales.QuotationItems', ''),
  ('Contracts', 'sales.Contracts, sales.ContractESignRequests, sales.ServiceTerms', ''),
  ('ContractDetails', 'sales.ContractItems, sales.ContractAppendices, sales.ContractAppendixItems', ''),
  ('ContractRenewals', 'sales.RenewalCases, sales.RenewalCaseLogs', ''),
  ('PaymentSchedules', 'sales.PaymentSchedules', ''),
  ('Payments', 'sales.Payments, sales.PaymentAllocations, sales.PaymentRefunds, sales.PaymentProofs, sales.BankTransactions', ''),
  ('Receivables', 'view sales.vReceivables', 'công nợ tính từ lịch thanh toán − thanh toán đã xác nhận (không lưu trùng)'),
 ]),
 ('Project', [
  ('Projects', 'prj.Projects', ''),
  ('ProjectPhases', 'prj.ProjectPhases', ''),
  ('ProjectTasks', 'prj.ProjectTasks, prj.ProjectTaskHistory', ''),
  ('ProjectTaskDependencies', 'prj.ProjectTaskDependencies', 'FS/SS/FF/SF + độ trễ'),
  ('ProjectMembers', 'prj.ProjectMembers', ''),
  ('EmployeeSkills', 'sec.EmployeeSkills', ''),
  ('ProjectDocuments', 'prj.ProjectDocuments (+ core.Files)', 'phân loại, phiên bản, chia sẻ cho khách'),
  ('ProjectComments', 'prj.ProjectComments', 'nội bộ/khách hàng, mention'),
  ('ProjectMilestones', 'prj.ProjectTasks.IsMilestone', 'mốc là công việc có IsMilestone = 1'),
  ('ProjectApprovals', 'prj.ProjectApprovals', ''),
  ('ProjectUAT', 'prj.ProjectApprovals (ApprovalType = UAT / TEST_RESULT), prj.DataSubmissions', ''),
  ('ProjectAcceptance', 'prj.ProjectApprovals (ApprovalType = ACCEPTANCE / HANDOVER), prj.ProjectDocuments (DocType = ACCEPTANCE)', ''),
 ]),
 ('Support', [
  ('SupportTickets', 'sup.Tickets', ''),
  ('TicketComments', 'sup.TicketComments', ''),
  ('TicketAttachments', 'core.Files (EntityType = TICKET)', 'kho tệp dùng chung, quét virus'),
  ('TicketAssignments', 'sup.Tickets.AssigneeUserId, sup.TicketHistory', 'người xử lý hiện tại + lịch sử phân công'),
  ('TicketSLA', 'sup.SlaPolicies, sup.Tickets (…DueAt, …Breached), sup.TicketSlaAlerts, sup.SlaHolidayRecalculations', ''),
  ('TicketHistory', 'sup.TicketHistory', ''),
  ('ChangeRequests', 'sup.ChangeRequests', ''),
  ('KnowledgeArticles', 'sup.KnowledgeArticles', ''),
 ]),
 ('Automation', [
  ('AutomationWorkflows', 'wf.Workflows, wf.WorkflowVersions', ''),
  ('AutomationNodes', 'wf.WorkflowVersions.DefinitionJson', 'các node/cạnh của workflow là JSON có phiên bản (thay đổi nguyên khối khi publish)'),
  ('AutomationTriggers', 'wf.Workflows.TriggerEvent / TriggerConfigJson, wf.DomainEvents', 'sự kiện miền từ outbox kích hoạt workflow'),
  ('AutomationExecutions', 'wf.WorkflowExecutions, wf.WorkflowActionResults', ''),
  ('AutomationExecutionLogs', 'wf.WorkflowExecutionLogs', ''),
  ('AutomationSchedules', 'wf.Workflows (TriggerEvent = schedule.fired, TriggerConfigJson cron), wf.ScheduledEventMarks, wf.WorkflowReminders', ''),
 ]),
 ('AI', [
  ('AIAgents', 'mã nguồn (AgentTypes: SALES, MARKETING, PROJECT, SUPPORT, MANAGEMENT) + ai.Conversations.AgentType', 'agent là cấu hình trong code (prompt + bộ tool), không phải dữ liệu'),
  ('AITasks', 'ai.AgentActions', 'hành động agent đề xuất, cần người xác nhận'),
  ('AIExecutionLogs', 'ai.Messages, ai.ToolCalls, ai.UsageLedger', 'từng lượt, lời gọi tool, token/chi phí'),
  ('AIConfigurations', 'core.Settings (ai, ai.agents)', 'khoá API (mã hoá), model, ngân sách token, chế độ kiểm chứng'),
  ('AIKnowledgeSources', 'ai.KnowledgeSources', 'nguồn tri thức search_kb được dùng'),
 ]),
]

def mermaid_id(full):
    return full.replace('.', '_')

def mtype(t):
    return t.split('(')[0].replace(' ', '_')
schemas = []
for (s, t) in cols:
    if s not in schemas: schemas.append(s)
out = []
w = out.append
w('# DATABASE DESIGN — xFlow AI CRM\n')
w('> Tài liệu này được **sinh tự động từ cơ sở dữ liệu thật** sau khi chạy toàn bộ migration (`backend/src/XFlow.Crm.Infrastructure/Database/Migrations`). Không chỉnh tay — chạy lại `tools/gen-db-doc.sh` khi schema thay đổi.\n')
w('## Nguyên tắc thiết kế\n')
for b in ['SQL Server 2022; migration DbUp nhúng (journal `dbo.SchemaVersions`), chạy khi khởi động (`Database:MigrateOnStartup`). Dải số migration theo module: 0001–0099 nền tảng, 01xx identity, 02xx CRM, 03xx sales, 04xx integration, 05xx automation, 06xx marketing, 07xx reporting/discovery, 08xx delivery (dự án/hỗ trợ), 0900–0920 AI; sau đó số tăng dần theo gói mở rộng (09xx–10xx renewals, customer success, SLA, email/Zalo/SMS, integration hub…, 11xx vận hành/AI knowledge sources). Sơ đồ ER (Mermaid) mỗi schema sinh từ khoá ngoại thật.',
          'Khoá chính `BIGINT IDENTITY`; mã nghiệp vụ là cột tính toán PERSISTED (KH000001, LD0000001, DA000001, TK0000001…).',
          'Soft delete bằng `IsDeleted`; index lọc `WHERE IsDeleted = 0` cho truy vấn nóng.',
          'Kiểm soát đồng thời bằng `ROWVERSION` (API trả/nhận `rowVersion` base64).',
          'Trạng thái dùng `VARCHAR` + `CHECK` constraint; tiền tệ `DECIMAL(18,2)`; thời gian `DATETIME2(3)` UTC.',
          'Mọi thay đổi quan trọng ghi `core.AuditLogs`; sự kiện miền ghi cùng transaction vào outbox `wf.DomainEvents`.',
          'Bí mật (API key nhà cung cấp, secret tích hợp) mã hoá AES-256-GCM trước khi lưu; API key website chỉ lưu hash.']:
    w(f'- {b}')
total = len(cols)
w(f'\n**Tổng số bảng:** {total} trong {len(schemas)} schema. **View:** ' + ', '.join(f'`{s}.{n}`' for s, n in views) + '\n')
import re
known = {f'{a}.{b}' for (a, b) in cols} | {f'{a}.{b}' for a, b in views}
missing = sorted({m for _, rows in MAPPING for _, impl, _ in rows for m in re.findall(r'\b(?:sec|core|crm|sales|intg|wf|mkt|discovery|prj|sup|ai|cs)\.[A-Z][A-Za-z]+', impl) if m not in known})
if missing:
    sys.exit('MAPPING names tables/views that do not exist: ' + ', '.join(missing))
w('## Ánh xạ bảng theo đặc tả (PHẦN XV) → triển khai\n')
w('Danh sách bảng trong đặc tả là định hướng; bảng thực tế được chuẩn hoá lại (gộp bảng hoạt động dùng chung, tách phiên bản, dùng view cho số liệu tính toán).\n')
for group, rows in MAPPING:
    w(f'### {group}\n')
    w('| Đặc tả | Triển khai (schema.bảng / cột / view / cấu hình) | Ghi chú |')
    w('|---|---|---|')
    for spec, impl, note in rows:
        w(f'| {spec} | {impl} | {note} |')
    w('')
w('## Mục lục\n')
for s in schemas:
    tabs = [t for (ss, t) in cols if ss == s]
    w(f'- **{s}** ({len(tabs)} bảng) — {SCHEMAS.get(s, "")}')
for s in schemas:
    w(f'\n## Schema `{s}`\n\n{SCHEMAS.get(s, "")}\n')
    # ERD of the schema from the live foreign keys (tables of other schemas appear with their schema prefix)
    rel = [f for f in fks if f[0] == s]
    tabs = [t for (ss, t) in cols if ss == s]
    w('```mermaid')
    w('erDiagram')
    for t in tabs:
        keys = [c for c in cols[(s, t)] if c[3] == 'PK' or c[4]]
        if keys:
            w(f'    {mermaid_id(s + "." + t)} {{')
            for c in keys:
                w(f'        {mtype(c[1])} {c[0]} {"PK" if c[3] == "PK" else "FK"}')
            w('    }')
        else:
            w(f'    {mermaid_id(s + "." + t)}')
    seen = set()
    for cs_, ct, cc, ps, pt, nullable in rel:
        key = (ct, cc, ps, pt)
        if key in seen: continue
        seen.add(key)
        w(f'    {mermaid_id(ps + "." + pt)} {"|o" if nullable == "1" else "||"}--o{{ {mermaid_id(cs_ + "." + ct)} : "{cc}"')
    w('```\n')
    for (ss, t), cs in cols.items():
        if ss != s: continue
        w(f'### {s}.{t}\n')
        w('| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |')
        w('|---|---|---|---|---|---|')
        for c in cs:
            name, typ, nul, pk, ref, note = c[:6]
            w(f'| {name} | {typ} | {nul} | {pk} | {ref} | {note} |')
        ix = idx.get((s, t), [])
        if ix:
            w('\nIndex: ' + '; '.join(f'`{n}` ({cols_})' + (' UNIQUE' if u == '1' else '') + (f' WHERE {f}' if f else '') for n, u, f, cols_ in ix))
        w('')
open(sys.argv[1], 'w', encoding='utf-8').write('\n'.join(out) + '\n')
print(total, 'tables')
