-- =============================================================
-- 1121 System workflows of the messaging package (all customer Zalo / SMS / email notices run in the shared automation engine)
--  * CUSTOMER_APPOINTMENT_REMINDER_FLOW / CUSTOMER_PAYMENT_REMINDER_FLOW (ACTIVE): send the reminders the customer reminder scanner publishes
--    (contact.appointment_reminder_due / contact.payment_reminder_due), Zalo / SMS / Zalo then SMS as chosen by the contact.
--  * ZALO_NOTICE_* (PAUSED): ZNS service notices (contract signed, deployment milestones, ticket created / resolved) for contacts who opted in
--    to service notices; activation requires the ZNS template mapping (requireMapping defaults to true).
--  * WARRANTY_RENEWAL_REMINDER / SERVICE_RENEWAL_REMINDER (ACTIVE): email + Zalo / SMS renewal reminders; CUSTOMER_CARE_AFTER_ACCEPTANCE (PAUSED).
--  * PAYMENT_CONFIRMED_FLOW gets an opt-in gated send_zalo step, CONTRACT_MAINTENANCE_RENEWAL an opt-in gated Zalo / SMS branch
--    (new published version; nodes are prepended so changes made by administrators are kept).
-- =============================================================

IF NOT EXISTS (SELECT 1 FROM wf.Workflows WHERE Code='CUSTOMER_APPOINTMENT_REMINDER_FLOW' AND IsDeleted=0)
BEGIN
    INSERT INTO wf.Workflows (Code, Name, Description, TriggerEvent, DefinitionJson, Status, IsSystem, MaxRunsPerEntityPerDay)
    VALUES ('CUSTOMER_APPOINTMENT_REMINDER_FLOW', N'Nhắc lịch hẹn cho khách hàng (Zalo/SMS)', N'Gửi nhắc lịch hẹn/họp/demo cho liên hệ đã đăng ký nhận nhắc: Zalo ZNS, SMS hoặc Zalo rồi SMS dự phòng theo lựa chọn của khách. Sự kiện do bộ quét nhắc khách hàng phát (Kênh gửi › SMS › Nhắc khách hàng).', 'contact.appointment_reminder_due', N'{"start": "c1", "nodes": [{"id": "c1", "type": "condition", "config": {"field": "reminderChannel", "op": "in", "value": ["ZALO", "ZALO_THEN_SMS"]}, "next": "z1", "else": "s1"}, {"id": "z1", "type": "send_zalo", "config": {"to": "reminderPhone", "template": "CUSTOMER_APPOINTMENT_REMINDER", "purpose": "TRANSACTIONAL", "language": "{{reminderLanguage}}", "requireMapping": false}, "next": "c2"}, {"id": "c2", "type": "condition", "config": {"field": "vars.z1_status", "op": "eq", "value": "SENT"}, "next": "end", "else": "c3"}, {"id": "c3", "type": "condition", "config": {"field": "reminderChannel", "op": "eq", "value": "ZALO_THEN_SMS"}, "next": "s1", "else": "end"}, {"id": "s1", "type": "send_sms", "config": {"to": "reminderPhone", "template": "CUSTOMER_APPOINTMENT_REMINDER", "purpose": "TRANSACTIONAL", "language": "{{reminderLanguage}}"}, "next": "end"}, {"id": "end", "type": "end", "config": {}}]}', 'ACTIVE', 1, 100);
    INSERT INTO wf.WorkflowVersions (WorkflowId, VersionNo, TriggerEvent, DefinitionJson, Name, MaxRunsPerEntityPerDay, PublishedAt)
    SELECT Id, 1, TriggerEvent, DefinitionJson, Name, MaxRunsPerEntityPerDay, SYSUTCDATETIME() FROM wf.Workflows WHERE Code='CUSTOMER_APPOINTMENT_REMINDER_FLOW' AND IsDeleted=0;
END
GO

IF NOT EXISTS (SELECT 1 FROM wf.Workflows WHERE Code='CUSTOMER_PAYMENT_REMINDER_FLOW' AND IsDeleted=0)
BEGIN
    INSERT INTO wf.Workflows (Code, Name, Description, TriggerEvent, DefinitionJson, Status, IsSystem, MaxRunsPerEntityPerDay)
    VALUES ('CUSTOMER_PAYMENT_REMINDER_FLOW', N'Nhắc thanh toán cho khách hàng (Zalo/SMS)', N'Gửi nhắc đợt thanh toán sắp đến hạn cho liên hệ đã đăng ký nhận nhắc thanh toán: Zalo ZNS, SMS hoặc Zalo rồi SMS dự phòng.', 'contact.payment_reminder_due', N'{"start": "c1", "nodes": [{"id": "c1", "type": "condition", "config": {"field": "reminderChannel", "op": "in", "value": ["ZALO", "ZALO_THEN_SMS"]}, "next": "z1", "else": "s1"}, {"id": "z1", "type": "send_zalo", "config": {"to": "reminderPhone", "template": "CUSTOMER_PAYMENT_REMINDER", "purpose": "TRANSACTIONAL", "language": "{{reminderLanguage}}", "requireMapping": false}, "next": "c2"}, {"id": "c2", "type": "condition", "config": {"field": "vars.z1_status", "op": "eq", "value": "SENT"}, "next": "end", "else": "c3"}, {"id": "c3", "type": "condition", "config": {"field": "reminderChannel", "op": "eq", "value": "ZALO_THEN_SMS"}, "next": "s1", "else": "end"}, {"id": "s1", "type": "send_sms", "config": {"to": "reminderPhone", "template": "CUSTOMER_PAYMENT_REMINDER", "purpose": "TRANSACTIONAL", "language": "{{reminderLanguage}}"}, "next": "end"}, {"id": "end", "type": "end", "config": {}}]}', 'ACTIVE', 1, 100);
    INSERT INTO wf.WorkflowVersions (WorkflowId, VersionNo, TriggerEvent, DefinitionJson, Name, MaxRunsPerEntityPerDay, PublishedAt)
    SELECT Id, 1, TriggerEvent, DefinitionJson, Name, MaxRunsPerEntityPerDay, SYSUTCDATETIME() FROM wf.Workflows WHERE Code='CUSTOMER_PAYMENT_REMINDER_FLOW' AND IsDeleted=0;
END
GO

IF NOT EXISTS (SELECT 1 FROM wf.Workflows WHERE Code='ZALO_NOTICE_CONTRACT_SIGNED' AND IsDeleted=0)
BEGIN
    INSERT INTO wf.Workflows (Code, Name, Description, TriggerEvent, DefinitionJson, Status, IsSystem, MaxRunsPerEntityPerDay)
    VALUES ('ZALO_NOTICE_CONTRACT_SIGNED', N'Thông báo Zalo: hợp đồng đã ký', N'Gửi tin ZNS giao dịch cho liên hệ đã đồng ý nhận thông báo dịch vụ khi hợp đồng được ký. Cần ánh xạ mẫu ZNS_CONTRACT_SIGNED trước khi kích hoạt.', 'contract.signed', N'{"start": "zc", "nodes": [{"id": "zc", "type": "condition", "config": {"field": "optIn.service.zalo", "op": "eq", "value": true}, "next": "zz", "else": "end"}, {"id": "zz", "type": "send_zalo", "config": {"to": "optIn.service.phone", "template": "ZNS_CONTRACT_SIGNED", "purpose": "TRANSACTIONAL"}, "next": "end"}, {"id": "end", "type": "end", "config": {}}]}', 'PAUSED', 1, 5);
    INSERT INTO wf.WorkflowVersions (WorkflowId, VersionNo, TriggerEvent, DefinitionJson, Name, MaxRunsPerEntityPerDay, PublishedAt)
    SELECT Id, 1, TriggerEvent, DefinitionJson, Name, MaxRunsPerEntityPerDay, NULL FROM wf.Workflows WHERE Code='ZALO_NOTICE_CONTRACT_SIGNED' AND IsDeleted=0;
END
GO

IF NOT EXISTS (SELECT 1 FROM wf.Workflows WHERE Code='ZALO_NOTICE_PROJECT_MILESTONE' AND IsDeleted=0)
BEGIN
    INSERT INTO wf.Workflows (Code, Name, Description, TriggerEvent, DefinitionJson, Status, IsSystem, MaxRunsPerEntityPerDay)
    VALUES ('ZALO_NOTICE_PROJECT_MILESTONE', N'Thông báo Zalo: tiến độ triển khai', N'Gửi tin ZNS khi dự án chuyển sang mốc chính (khởi động, đào tạo, UAT, nghiệm thu, vận hành chính thức, hoàn thành). Cần ánh xạ mẫu ZNS_PROJECT_PROGRESS.', 'project.status_changed', N'{"start": "g1", "nodes": [{"id": "g1", "type": "condition", "config": {"field": "to", "op": "in", "value": ["KICKOFF", "TRAINING", "UAT", "ACCEPTANCE", "GO_LIVE", "COMPLETED"]}, "next": "zc", "else": "end"}, {"id": "zc", "type": "condition", "config": {"field": "optIn.service.zalo", "op": "eq", "value": true}, "next": "zz", "else": "end"}, {"id": "zz", "type": "send_zalo", "config": {"to": "optIn.service.phone", "template": "ZNS_PROJECT_PROGRESS", "purpose": "TRANSACTIONAL"}, "next": "end"}, {"id": "end", "type": "end", "config": {}}]}', 'PAUSED', 1, 10);
    INSERT INTO wf.WorkflowVersions (WorkflowId, VersionNo, TriggerEvent, DefinitionJson, Name, MaxRunsPerEntityPerDay, PublishedAt)
    SELECT Id, 1, TriggerEvent, DefinitionJson, Name, MaxRunsPerEntityPerDay, NULL FROM wf.Workflows WHERE Code='ZALO_NOTICE_PROJECT_MILESTONE' AND IsDeleted=0;
END
GO

IF NOT EXISTS (SELECT 1 FROM wf.Workflows WHERE Code='ZALO_NOTICE_TICKET_CREATED' AND IsDeleted=0)
BEGIN
    INSERT INTO wf.Workflows (Code, Name, Description, TriggerEvent, DefinitionJson, Status, IsSystem, MaxRunsPerEntityPerDay)
    VALUES ('ZALO_NOTICE_TICKET_CREATED', N'Thông báo Zalo: đã tiếp nhận yêu cầu hỗ trợ', N'Gửi tin ZNS xác nhận đã tiếp nhận ticket hỗ trợ. Cần ánh xạ mẫu ZNS_TICKET_CREATED.', 'ticket.created', N'{"start": "zc", "nodes": [{"id": "zc", "type": "condition", "config": {"field": "optIn.service.zalo", "op": "eq", "value": true}, "next": "zz", "else": "end"}, {"id": "zz", "type": "send_zalo", "config": {"to": "optIn.service.phone", "template": "ZNS_TICKET_CREATED", "purpose": "TRANSACTIONAL"}, "next": "end"}, {"id": "end", "type": "end", "config": {}}]}', 'PAUSED', 1, 10);
    INSERT INTO wf.WorkflowVersions (WorkflowId, VersionNo, TriggerEvent, DefinitionJson, Name, MaxRunsPerEntityPerDay, PublishedAt)
    SELECT Id, 1, TriggerEvent, DefinitionJson, Name, MaxRunsPerEntityPerDay, NULL FROM wf.Workflows WHERE Code='ZALO_NOTICE_TICKET_CREATED' AND IsDeleted=0;
END
GO

IF NOT EXISTS (SELECT 1 FROM wf.Workflows WHERE Code='ZALO_NOTICE_TICKET_RESOLVED' AND IsDeleted=0)
BEGIN
    INSERT INTO wf.Workflows (Code, Name, Description, TriggerEvent, DefinitionJson, Status, IsSystem, MaxRunsPerEntityPerDay)
    VALUES ('ZALO_NOTICE_TICKET_RESOLVED', N'Thông báo Zalo: yêu cầu hỗ trợ đã xử lý', N'Gửi tin ZNS khi ticket được xử lý xong / chờ khách xác nhận. Cần ánh xạ mẫu ZNS_TICKET_RESOLVED.', 'ticket.status_changed', N'{"start": "g1", "nodes": [{"id": "g1", "type": "condition", "config": {"field": "to", "op": "in", "value": ["RESOLVED", "WAITING_CONFIRMATION"]}, "next": "zc", "else": "end"}, {"id": "zc", "type": "condition", "config": {"field": "optIn.service.zalo", "op": "eq", "value": true}, "next": "zz", "else": "end"}, {"id": "zz", "type": "send_zalo", "config": {"to": "optIn.service.phone", "template": "ZNS_TICKET_RESOLVED", "purpose": "TRANSACTIONAL"}, "next": "end"}, {"id": "end", "type": "end", "config": {}}]}', 'PAUSED', 1, 10);
    INSERT INTO wf.WorkflowVersions (WorkflowId, VersionNo, TriggerEvent, DefinitionJson, Name, MaxRunsPerEntityPerDay, PublishedAt)
    SELECT Id, 1, TriggerEvent, DefinitionJson, Name, MaxRunsPerEntityPerDay, NULL FROM wf.Workflows WHERE Code='ZALO_NOTICE_TICKET_RESOLVED' AND IsDeleted=0;
END
GO

IF NOT EXISTS (SELECT 1 FROM wf.Workflows WHERE Code='WARRANTY_RENEWAL_REMINDER' AND IsDeleted=0)
BEGIN
    INSERT INTO wf.Workflows (Code, Name, Description, TriggerEvent, DefinitionJson, Status, IsSystem, MaxRunsPerEntityPerDay)
    VALUES ('WARRANTY_RENEWAL_REMINDER', N'Nhắc hết hạn bảo hành', N'Email thông báo bảo hành sắp hết hạn / đã hết hạn cho khách hàng và tin Zalo/SMS cho liên hệ đã đồng ý nhận thông báo dịch vụ (theo chu kỳ nhắc hạn).', 'contract.warranty_expiring', N'{"start": "c1", "nodes": [{"id": "c1", "type": "condition", "config": {"field": "daysRemaining", "op": "gte", "value": 0}, "next": "e1", "else": "e2"}, {"id": "e1", "type": "send_email", "config": {"to": "customer.primaryEmail", "template": "WARRANTY_EXPIRING", "purpose": "TRANSACTIONAL"}, "next": "rn_c1"}, {"id": "e2", "type": "send_email", "config": {"to": "customer.primaryEmail", "template": "SERVICE_EXPIRED", "purpose": "TRANSACTIONAL"}, "next": "rn_c1"}, {"id": "rn_c1", "type": "condition", "config": {"field": "optIn.service.phone", "op": "exists"}, "next": "rn_c2", "else": "end"}, {"id": "rn_c2", "type": "condition", "config": {"field": "optIn.service.zalo", "op": "eq", "value": true}, "next": "rn_z", "else": "rn_s"}, {"id": "rn_z", "type": "send_zalo", "config": {"to": "optIn.service.phone", "template": "RENEWAL_REMINDER", "purpose": "TRANSACTIONAL", "requireMapping": false}, "next": "rn_c3"}, {"id": "rn_c3", "type": "condition", "config": {"field": "vars.rn_z_status", "op": "eq", "value": "SENT"}, "next": "end", "else": "rn_c4"}, {"id": "rn_c4", "type": "condition", "config": {"field": "optIn.service.sms", "op": "eq", "value": true}, "next": "rn_s", "else": "end"}, {"id": "rn_s", "type": "send_sms", "config": {"to": "optIn.service.phone", "template": "RENEWAL_REMINDER", "purpose": "TRANSACTIONAL"}, "next": "end"}, {"id": "end", "type": "end", "config": {}}]}', 'ACTIVE', 1, 5);
    INSERT INTO wf.WorkflowVersions (WorkflowId, VersionNo, TriggerEvent, DefinitionJson, Name, MaxRunsPerEntityPerDay, PublishedAt)
    SELECT Id, 1, TriggerEvent, DefinitionJson, Name, MaxRunsPerEntityPerDay, SYSUTCDATETIME() FROM wf.Workflows WHERE Code='WARRANTY_RENEWAL_REMINDER' AND IsDeleted=0;
END
GO

IF NOT EXISTS (SELECT 1 FROM wf.Workflows WHERE Code='SERVICE_RENEWAL_REMINDER' AND IsDeleted=0)
BEGIN
    INSERT INTO wf.Workflows (Code, Name, Description, TriggerEvent, DefinitionJson, Status, IsSystem, MaxRunsPerEntityPerDay)
    VALUES ('SERVICE_RENEWAL_REMINDER', N'Nhắc gia hạn hosting / dịch vụ hỗ trợ', N'Email thông báo dịch vụ định kỳ (hosting, hỗ trợ…) sắp hết hạn / đã hết hạn và tin Zalo/SMS cho liên hệ đã đồng ý nhận thông báo dịch vụ.', 'contract.service_expiring', N'{"start": "c1", "nodes": [{"id": "c1", "type": "condition", "config": {"field": "daysRemaining", "op": "gte", "value": 0}, "next": "e1", "else": "e2"}, {"id": "e1", "type": "send_email", "config": {"to": "customer.primaryEmail", "template": "SERVICE_EXPIRING", "purpose": "TRANSACTIONAL"}, "next": "rn_c1"}, {"id": "e2", "type": "send_email", "config": {"to": "customer.primaryEmail", "template": "SERVICE_EXPIRED", "purpose": "TRANSACTIONAL"}, "next": "rn_c1"}, {"id": "rn_c1", "type": "condition", "config": {"field": "optIn.service.phone", "op": "exists"}, "next": "rn_c2", "else": "end"}, {"id": "rn_c2", "type": "condition", "config": {"field": "optIn.service.zalo", "op": "eq", "value": true}, "next": "rn_z", "else": "rn_s"}, {"id": "rn_z", "type": "send_zalo", "config": {"to": "optIn.service.phone", "template": "RENEWAL_REMINDER", "purpose": "TRANSACTIONAL", "requireMapping": false}, "next": "rn_c3"}, {"id": "rn_c3", "type": "condition", "config": {"field": "vars.rn_z_status", "op": "eq", "value": "SENT"}, "next": "end", "else": "rn_c4"}, {"id": "rn_c4", "type": "condition", "config": {"field": "optIn.service.sms", "op": "eq", "value": true}, "next": "rn_s", "else": "end"}, {"id": "rn_s", "type": "send_sms", "config": {"to": "optIn.service.phone", "template": "RENEWAL_REMINDER", "purpose": "TRANSACTIONAL"}, "next": "end"}, {"id": "end", "type": "end", "config": {}}]}', 'ACTIVE', 1, 5);
    INSERT INTO wf.WorkflowVersions (WorkflowId, VersionNo, TriggerEvent, DefinitionJson, Name, MaxRunsPerEntityPerDay, PublishedAt)
    SELECT Id, 1, TriggerEvent, DefinitionJson, Name, MaxRunsPerEntityPerDay, SYSUTCDATETIME() FROM wf.Workflows WHERE Code='SERVICE_RENEWAL_REMINDER' AND IsDeleted=0;
END
GO

IF NOT EXISTS (SELECT 1 FROM wf.Workflows WHERE Code='CUSTOMER_CARE_AFTER_ACCEPTANCE' AND IsDeleted=0)
BEGIN
    INSERT INTO wf.Workflows (Code, Name, Description, TriggerEvent, DefinitionJson, Status, IsSystem, MaxRunsPerEntityPerDay)
    VALUES ('CUSTOMER_CARE_AFTER_ACCEPTANCE', N'Chăm sóc khách hàng sau nghiệm thu', N'Email chăm sóc sau nghiệm thu và SMS cảm ơn cho liên hệ đã đồng ý nhận thông báo dịch vụ. Tạm dừng mặc định; kích hoạt khi muốn dùng.', 'project.accepted', N'{"start": "e1", "nodes": [{"id": "e1", "type": "send_email", "config": {"to": "customer.primaryEmail", "template": "POST_ACCEPTANCE_CARE", "purpose": "TRANSACTIONAL"}, "next": "cs_c1"}, {"id": "cs_c1", "type": "condition", "config": {"field": "optIn.service.sms", "op": "eq", "value": true}, "next": "cs_s", "else": "end"}, {"id": "cs_s", "type": "send_sms", "config": {"to": "optIn.service.phone", "template": "CUSTOMER_CARE", "purpose": "TRANSACTIONAL"}, "next": "end"}, {"id": "end", "type": "end", "config": {}}]}', 'PAUSED', 1, 5);
    INSERT INTO wf.WorkflowVersions (WorkflowId, VersionNo, TriggerEvent, DefinitionJson, Name, MaxRunsPerEntityPerDay, PublishedAt)
    SELECT Id, 1, TriggerEvent, DefinitionJson, Name, MaxRunsPerEntityPerDay, NULL FROM wf.Workflows WHERE Code='CUSTOMER_CARE_AFTER_ACCEPTANCE' AND IsDeleted=0;
END
GO

-- PAYMENT_CONFIRMED_FLOW: prepend pz_c1 (continues with the current start node)
DECLARE @def NVARCHAR(MAX), @start NVARCHAR(50), @id BIGINT, @version INT;
SELECT @id = Id, @def = DefinitionJson, @version = VersionNo FROM wf.Workflows WHERE Code='PAYMENT_CONFIRMED_FLOW' AND IsDeleted=0;
IF @id IS NOT NULL AND ISJSON(@def) = 1 AND @def NOT LIKE N'%"pz_c1"%'
BEGIN
    SET @start = JSON_VALUE(@def, '$.start');
    SET @def = JSON_MODIFY(@def, 'append $.nodes', JSON_QUERY(N'{"id": "pz_c1", "type": "condition", "config": {"field": "optIn.payment.zalo", "op": "eq", "value": true}, "next": "pz_z", "else": "'+@start+'"}'));
    SET @def = JSON_MODIFY(@def, 'append $.nodes', JSON_QUERY(N'{"id": "pz_z", "type": "send_zalo", "config": {"to": "optIn.payment.phone", "template": "PAYMENT_CONFIRMED", "purpose": "TRANSACTIONAL", "requireMapping": false}, "next": "'+@start+'"}'));
    SET @def = JSON_MODIFY(@def, '$.start', 'pz_c1');
    UPDATE wf.Workflows SET DefinitionJson = @def, VersionNo = @version + 1, UpdatedAt = SYSUTCDATETIME() WHERE Id = @id;
    INSERT INTO wf.WorkflowVersions (WorkflowId, VersionNo, TriggerEvent, TriggerConfigJson, DefinitionJson, Name, MaxRunsPerEntityPerDay, PublishedAt, PublishedBy)
    SELECT Id, VersionNo, TriggerEvent, TriggerConfigJson, DefinitionJson, Name, MaxRunsPerEntityPerDay,
        CASE WHEN Status = 'ACTIVE' THEN SYSUTCDATETIME() END, CASE WHEN Status = 'ACTIVE' THEN ApprovedBy END FROM wf.Workflows WHERE Id = @id;
END
GO

-- CONTRACT_MAINTENANCE_RENEWAL: prepend rn_c1 (continues with the current start node)
DECLARE @def NVARCHAR(MAX), @start NVARCHAR(50), @id BIGINT, @version INT;
SELECT @id = Id, @def = DefinitionJson, @version = VersionNo FROM wf.Workflows WHERE Code='CONTRACT_MAINTENANCE_RENEWAL' AND IsDeleted=0;
IF @id IS NOT NULL AND ISJSON(@def) = 1 AND @def NOT LIKE N'%"rn_c1"%'
BEGIN
    SET @start = JSON_VALUE(@def, '$.start');
    SET @def = JSON_MODIFY(@def, 'append $.nodes', JSON_QUERY(N'{"id": "rn_c1", "type": "condition", "config": {"field": "optIn.service.phone", "op": "exists"}, "next": "rn_c2", "else": "'+@start+'"}'));
    SET @def = JSON_MODIFY(@def, 'append $.nodes', JSON_QUERY(N'{"id": "rn_c2", "type": "condition", "config": {"field": "optIn.service.zalo", "op": "eq", "value": true}, "next": "rn_z", "else": "rn_s"}'));
    SET @def = JSON_MODIFY(@def, 'append $.nodes', JSON_QUERY(N'{"id": "rn_z", "type": "send_zalo", "config": {"to": "optIn.service.phone", "template": "RENEWAL_REMINDER", "purpose": "TRANSACTIONAL", "requireMapping": false}, "next": "rn_c3"}'));
    SET @def = JSON_MODIFY(@def, 'append $.nodes', JSON_QUERY(N'{"id": "rn_c3", "type": "condition", "config": {"field": "vars.rn_z_status", "op": "eq", "value": "SENT"}, "next": "'+@start+'", "else": "rn_c4"}'));
    SET @def = JSON_MODIFY(@def, 'append $.nodes', JSON_QUERY(N'{"id": "rn_c4", "type": "condition", "config": {"field": "optIn.service.sms", "op": "eq", "value": true}, "next": "rn_s", "else": "'+@start+'"}'));
    SET @def = JSON_MODIFY(@def, 'append $.nodes', JSON_QUERY(N'{"id": "rn_s", "type": "send_sms", "config": {"to": "optIn.service.phone", "template": "RENEWAL_REMINDER", "purpose": "TRANSACTIONAL"}, "next": "'+@start+'"}'));
    SET @def = JSON_MODIFY(@def, '$.start', 'rn_c1');
    UPDATE wf.Workflows SET DefinitionJson = @def, VersionNo = @version + 1, UpdatedAt = SYSUTCDATETIME() WHERE Id = @id;
    INSERT INTO wf.WorkflowVersions (WorkflowId, VersionNo, TriggerEvent, TriggerConfigJson, DefinitionJson, Name, MaxRunsPerEntityPerDay, PublishedAt, PublishedBy)
    SELECT Id, VersionNo, TriggerEvent, TriggerConfigJson, DefinitionJson, Name, MaxRunsPerEntityPerDay,
        CASE WHEN Status = 'ACTIVE' THEN SYSUTCDATETIME() END, CASE WHEN Status = 'ACTIVE' THEN ApprovedBy END FROM wf.Workflows WHERE Id = @id;
END
GO
