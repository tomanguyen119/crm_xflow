-- =============================================================
-- 1120 Messaging automation
--  * mkt.ContactReminderPreferences.ServiceNotices: opt-in to service notices by Zalo / SMS (contract signed, deployment milestones,
--    support ticket updates, renewal and care messages); appointment / payment reminders keep their own flags.
--  * ZALO templates (ProviderTemplateId empty until an administrator maps them to an approved ZNS template on Zalo OA > ZNS templates):
--    body = ZNS parameters. SMS templates RENEWAL_REMINDER, CUSTOMER_CARE; email templates WARRANTY_EXPIRING, SERVICE_EXPIRING, SERVICE_EXPIRED.
--  The active SMS provider (eSMS.vn / SpeedSMS) is stored by the application in core.Settings messaging.sms.routing (absent = eSMS.vn).
-- =============================================================
IF COL_LENGTH('mkt.ContactReminderPreferences', 'ServiceNotices') IS NULL
    ALTER TABLE mkt.ContactReminderPreferences ADD ServiceNotices BIT NOT NULL CONSTRAINT DF_ContactReminderPreferences_Service DEFAULT 0;
GO

IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='CUSTOMER_APPOINTMENT_REMINDER' AND Channel='ZALO' AND Language='vi' AND IsDeleted=0)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body) VALUES
('CUSTOMER_APPOINTMENT_REMINDER', 'ZALO', 'TRANSACTIONAL', 'vi', N'Nhắc lịch hẹn (ZNS)', NULL, N'{"customer_name": "{{contactName}}", "schedule_name": "{{subject}}", "time": "{{startAt}}", "location": "{{location}}", "staff_name": "{{ownerName}}"}');
IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='CUSTOMER_PAYMENT_REMINDER' AND Channel='ZALO' AND Language='vi' AND IsDeleted=0)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body) VALUES
('CUSTOMER_PAYMENT_REMINDER', 'ZALO', 'TRANSACTIONAL', 'vi', N'Nhắc thanh toán (ZNS)', NULL, N'{"customer_name": "{{contactName}}", "contract_code": "{{contractCode}}", "installment": "{{installmentName}}", "amount": "{{amount}}", "due_date": "{{dueDate}}"}');
IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='PAYMENT_CONFIRMED' AND Channel='ZALO' AND Language='vi' AND IsDeleted=0)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body) VALUES
('PAYMENT_CONFIRMED', 'ZALO', 'TRANSACTIONAL', 'vi', N'Xác nhận thanh toán (ZNS)', NULL, N'{"customer_name": "{{customerName}}", "contract_code": "{{contractCode}}", "payment_code": "{{paymentCode}}", "amount": "{{amount}}", "paid_date": "{{paidAt}}"}');
IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='ZNS_CONTRACT_SIGNED' AND Channel='ZALO' AND Language='vi' AND IsDeleted=0)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body) VALUES
('ZNS_CONTRACT_SIGNED', 'ZALO', 'TRANSACTIONAL', 'vi', N'Hợp đồng đã ký (ZNS)', NULL, N'{"customer_name": "{{customerName}}", "contract_code": "{{contractCode}}", "contract_title": "{{contractTitle}}"}');
IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='ZNS_PROJECT_PROGRESS' AND Channel='ZALO' AND Language='vi' AND IsDeleted=0)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body) VALUES
('ZNS_PROJECT_PROGRESS', 'ZALO', 'TRANSACTIONAL', 'vi', N'Tiến độ triển khai (ZNS)', NULL, N'{"customer_name": "{{customerName}}", "project_code": "{{projectCode}}", "project_name": "{{projectName}}", "status": "{{statusLabel}}"}');
IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='ZNS_TICKET_CREATED' AND Channel='ZALO' AND Language='vi' AND IsDeleted=0)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body) VALUES
('ZNS_TICKET_CREATED', 'ZALO', 'TRANSACTIONAL', 'vi', N'Đã tiếp nhận yêu cầu hỗ trợ (ZNS)', NULL, N'{"customer_name": "{{customerName}}", "ticket_code": "{{ticketCode}}", "ticket_title": "{{ticketTitle}}"}');
IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='ZNS_TICKET_RESOLVED' AND Channel='ZALO' AND Language='vi' AND IsDeleted=0)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body) VALUES
('ZNS_TICKET_RESOLVED', 'ZALO', 'TRANSACTIONAL', 'vi', N'Yêu cầu hỗ trợ đã xử lý (ZNS)', NULL, N'{"customer_name": "{{customerName}}", "ticket_code": "{{ticketCode}}", "ticket_title": "{{ticketTitle}}", "status": "{{statusLabel}}"}');
IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='RENEWAL_REMINDER' AND Channel='ZALO' AND Language='vi' AND IsDeleted=0)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body) VALUES
('RENEWAL_REMINDER', 'ZALO', 'TRANSACTIONAL', 'vi', N'Nhắc gia hạn dịch vụ (ZNS)', NULL, N'{"customer_name": "{{customerName}}", "contract_code": "{{contractCode}}", "service_name": "{{termName}}", "end_date": "{{serviceEndDate}}"}');
IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='RENEWAL_REMINDER' AND Channel='SMS' AND Language='vi' AND IsDeleted=0)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body) VALUES
('RENEWAL_REMINDER', 'SMS', 'TRANSACTIONAL', 'vi', N'Nhắc gia hạn dịch vụ (SMS)', NULL, N'xFlow thong bao: dich vu {{termName}} theo HD {{contractCode}} het han ngay {{serviceEndDate}}. Vui long lien he {{ownerName}} de gia han. Xin cam on.');
IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='RENEWAL_REMINDER' AND Channel='SMS' AND Language='en' AND IsDeleted=0)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body) VALUES
('RENEWAL_REMINDER', 'SMS', 'TRANSACTIONAL', 'en', N'Service renewal reminder (SMS)', NULL, N'xFlow notice: {{termName}} of contract {{contractCode}} expires on {{serviceEndDate}}. Please contact {{ownerName}} to renew. Thank you.');
IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='CUSTOMER_CARE' AND Channel='SMS' AND Language='vi' AND IsDeleted=0)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body) VALUES
('CUSTOMER_CARE', 'SMS', 'TRANSACTIONAL', 'vi', N'Chăm sóc sau nghiệm thu (SMS)', NULL, N'xFlow cam on Quy khach da nghiem thu du an {{projectName}}. Can ho tro xin gui yeu cau qua cong khach hang hoac lien he {{ownerName}}.');
IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='CUSTOMER_CARE' AND Channel='SMS' AND Language='en' AND IsDeleted=0)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body) VALUES
('CUSTOMER_CARE', 'SMS', 'TRANSACTIONAL', 'en', N'Post-acceptance care (SMS)', NULL, N'Thank you for accepting project {{projectName}} with xFlow. For support, use the customer portal or contact {{ownerName}}.');
IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='WARRANTY_EXPIRING' AND Channel='EMAIL' AND Language='vi' AND IsDeleted=0)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body) VALUES
('WARRANTY_EXPIRING', 'EMAIL', 'TRANSACTIONAL', 'vi', N'Thông báo bảo hành sắp hết hạn', N'Thông báo: bảo hành hợp đồng {{contractCode}} sắp hết hạn', N'<p>Kính gửi {{customerName}},</p><p>xFlow AI xin thông báo thời hạn bảo hành theo hợp đồng <b>{{contractCode}}</b> ({{contractTitle}}) sẽ kết thúc vào ngày <b>{{serviceEndDate}}</b> (còn {{daysRemaining}} ngày).</p><p>Để hệ thống tiếp tục được hỗ trợ kỹ thuật sau thời gian bảo hành, chuyên viên phụ trách {{ownerName}} sẽ liên hệ anh/chị để tư vấn gói bảo trì phù hợp.</p><p>Trân trọng,<br/>xFlow AI</p>');
IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='WARRANTY_EXPIRING' AND Channel='EMAIL' AND Language='en' AND IsDeleted=0)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body) VALUES
('WARRANTY_EXPIRING', 'EMAIL', 'TRANSACTIONAL', 'en', N'Warranty expiring notice', N'Notice: the warranty of contract {{contractCode}} is ending', N'<p>Dear {{customerName}},</p><p>The warranty of contract <b>{{contractCode}}</b> ({{contractTitle}}) ends on <b>{{serviceEndDate}}</b> ({{daysRemaining}} days remaining).</p><p>To keep receiving technical support after the warranty, our account manager {{ownerName}} will contact you about a maintenance plan.</p><p>Best regards,<br/>xFlow AI</p>');
IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='SERVICE_EXPIRING' AND Channel='EMAIL' AND Language='vi' AND IsDeleted=0)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body) VALUES
('SERVICE_EXPIRING', 'EMAIL', 'TRANSACTIONAL', 'vi', N'Thông báo dịch vụ sắp hết hạn', N'Thông báo: dịch vụ {{termName}} (HĐ {{contractCode}}) sắp hết hạn', N'<p>Kính gửi {{customerName}},</p><p>Dịch vụ <b>{{termName}}</b> theo hợp đồng <b>{{contractCode}}</b> sẽ hết hạn vào ngày <b>{{serviceEndDate}}</b> (còn {{daysRemaining}} ngày).</p><p>Để dịch vụ không bị gián đoạn, chuyên viên phụ trách {{ownerName}} sẽ liên hệ anh/chị về việc gia hạn.</p><p>Trân trọng,<br/>xFlow AI</p>');
IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='SERVICE_EXPIRING' AND Channel='EMAIL' AND Language='en' AND IsDeleted=0)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body) VALUES
('SERVICE_EXPIRING', 'EMAIL', 'TRANSACTIONAL', 'en', N'Service expiring notice', N'Notice: {{termName}} of contract {{contractCode}} is expiring', N'<p>Dear {{customerName}},</p><p>The service <b>{{termName}}</b> of contract <b>{{contractCode}}</b> expires on <b>{{serviceEndDate}}</b> ({{daysRemaining}} days remaining).</p><p>To avoid any interruption, our account manager {{ownerName}} will contact you about the renewal.</p><p>Best regards,<br/>xFlow AI</p>');
IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='SERVICE_EXPIRED' AND Channel='EMAIL' AND Language='vi' AND IsDeleted=0)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body) VALUES
('SERVICE_EXPIRED', 'EMAIL', 'TRANSACTIONAL', 'vi', N'Thông báo dịch vụ đã hết hạn', N'Thông báo: dịch vụ {{termName}} (HĐ {{contractCode}}) đã hết hạn', N'<p>Kính gửi {{customerName}},</p><p>Dịch vụ <b>{{termName}}</b> theo hợp đồng <b>{{contractCode}}</b> đã hết hạn từ ngày <b>{{serviceEndDate}}</b>.</p><p>Anh/chị vui lòng liên hệ {{ownerName}} hoặc xFlow AI để gia hạn và tiếp tục được hỗ trợ.</p><p>Trân trọng,<br/>xFlow AI</p>');
IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='SERVICE_EXPIRED' AND Channel='EMAIL' AND Language='en' AND IsDeleted=0)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body) VALUES
('SERVICE_EXPIRED', 'EMAIL', 'TRANSACTIONAL', 'en', N'Service expired notice', N'Notice: {{termName}} of contract {{contractCode}} has expired', N'<p>Dear {{customerName}},</p><p>The service <b>{{termName}}</b> of contract <b>{{contractCode}}</b> expired on <b>{{serviceEndDate}}</b>.</p><p>Please contact {{ownerName}} or xFlow AI to renew it and keep receiving support.</p><p>Best regards,<br/>xFlow AI</p>');
GO
