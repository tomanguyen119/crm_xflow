-- =============================================================
-- 0500 Automation engine runtime tables + renewal / receivable
--      reminder templates and system workflows
-- =============================================================

-- Which handler already processed which outbox event (retries skip handlers that succeeded)
CREATE TABLE wf.DomainEventHandlerRuns (
    DomainEventId BIGINT NOT NULL CONSTRAINT FK_DomainEventHandlerRuns_Event REFERENCES wf.DomainEvents(Id) ON DELETE CASCADE,
    HandlerName   VARCHAR(100) NOT NULL,
    ProcessedAt   DATETIME2(3) NOT NULL CONSTRAINT DF_DomainEventHandlerRuns_At DEFAULT SYSUTCDATETIME(),
    CONSTRAINT PK_DomainEventHandlerRuns PRIMARY KEY (DomainEventId, HandlerName)
);

-- Scheduler de-duplication: one event per (type, entity, bucket), e.g. maintenance expiring "20270131:30"
CREATE TABLE wf.ScheduledEventMarks (
    Id            BIGINT IDENTITY(1,1) CONSTRAINT PK_ScheduledEventMarks PRIMARY KEY,
    EventType     VARCHAR(100) NOT NULL,
    EntityType    VARCHAR(30) NOT NULL,
    EntityId      BIGINT NOT NULL,
    Bucket        VARCHAR(60) NOT NULL,
    DomainEventId BIGINT NULL,
    CreatedAt     DATETIME2(3) NOT NULL CONSTRAINT DF_ScheduledEventMarks_CreatedAt DEFAULT SYSUTCDATETIME(),
    CONSTRAINT UQ_ScheduledEventMarks UNIQUE (EventType, EntityType, EntityId, Bucket)
);

-- Round-robin state of assign_owner nodes (scope = role/skill combination)
CREATE TABLE wf.AssignmentCursors (
    Scope      VARCHAR(200) NOT NULL CONSTRAINT PK_AssignmentCursors PRIMARY KEY,
    LastUserId BIGINT NULL,
    UpdatedAt  DATETIME2(3) NOT NULL CONSTRAINT DF_AssignmentCursors_UpdatedAt DEFAULT SYSUTCDATETIME()
);

CREATE INDEX IX_MessageDeliveryLogs_Cap ON mkt.MessageDeliveryLogs(Recipient, Purpose, CreatedAt) INCLUDE (Status, Channel);
CREATE INDEX IX_MessageDeliveryLogs_Exec ON mkt.MessageDeliveryLogs(WorkflowExecutionId) WHERE WorkflowExecutionId IS NOT NULL;
CREATE INDEX IX_DomainEvents_Correlation ON wf.DomainEvents(CorrelationId) WHERE CorrelationId IS NOT NULL;
GO

INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body) VALUES
('MAINTENANCE_EXPIRING', 'EMAIL', 'TRANSACTIONAL', 'vi', N'Thông báo bảo trì sắp hết hạn',
 N'Thông báo: dịch vụ bảo trì hợp đồng {{contractCode}} sắp hết hạn',
 N'<p>Kính gửi {{customerName}},</p><p>xFlow AI xin thông báo dịch vụ bảo trì theo hợp đồng <b>{{contractCode}}</b> ({{contractTitle}}) sẽ hết hạn vào ngày <b>{{maintenanceEndDate}}</b> (còn {{daysRemaining}} ngày).</p><p>Để hệ thống tiếp tục được hỗ trợ, cập nhật và vận hành ổn định, chuyên viên phụ trách sẽ liên hệ anh/chị để trao đổi về việc gia hạn.</p><p>Trân trọng,<br/>xFlow AI</p>'),
('MAINTENANCE_EXPIRING', 'EMAIL', 'TRANSACTIONAL', 'en', N'Maintenance expiring notice',
 N'Notice: maintenance of contract {{contractCode}} is expiring',
 N'<p>Dear {{customerName}},</p><p>The maintenance service of contract <b>{{contractCode}}</b> ({{contractTitle}}) expires on <b>{{maintenanceEndDate}}</b> ({{daysRemaining}} days remaining).</p><p>Our account manager will contact you about the renewal.</p><p>Best regards,<br/>xFlow AI</p>'),
('MAINTENANCE_EXPIRED', 'EMAIL', 'TRANSACTIONAL', 'vi', N'Thông báo bảo trì đã hết hạn',
 N'Thông báo: dịch vụ bảo trì hợp đồng {{contractCode}} đã hết hạn',
 N'<p>Kính gửi {{customerName}},</p><p>Dịch vụ bảo trì theo hợp đồng <b>{{contractCode}}</b> ({{contractTitle}}) đã hết hạn từ ngày <b>{{maintenanceEndDate}}</b>.</p><p>Anh/chị vui lòng liên hệ xFlow AI để gia hạn và tiếp tục nhận hỗ trợ kỹ thuật.</p><p>Trân trọng,<br/>xFlow AI</p>');

INSERT INTO wf.Workflows (Code, Name, Description, TriggerEvent, DefinitionJson, Status, IsSystem) VALUES
('CONTRACT_MAINTENANCE_RENEWAL', N'Nhắc gia hạn bảo trì', N'Tạo nhiệm vụ gia hạn cho người phụ trách hợp đồng và gửi thông báo dịch vụ cho khách hàng (90/60/30/7/0 ngày trước và 7 ngày sau khi hết hạn)', 'contract.maintenance_expiring',
N'{"start":"t1","nodes":[
 {"id":"t1","type":"create_task","config":{"title":"Gia hạn bảo trì HĐ {{contract.code}} - {{customer.name}} (hết hạn {{maintenanceEndDate}})","description":"Còn {{daysRemaining}} ngày đến hạn bảo trì. Liên hệ khách hàng và lập báo giá gia hạn.","taskType":"RENEWAL","assignee":"contract.ownerUserId","dueInHours":72,"priority":"HIGH"},"next":"c1"},
 {"id":"c1","type":"condition","config":{"field":"daysRemaining","op":"gte","value":0},"next":"e1","else":"e2"},
 {"id":"e1","type":"send_email","config":{"to":"customer.primaryEmail","template":"MAINTENANCE_EXPIRING","purpose":"TRANSACTIONAL"},"next":"end"},
 {"id":"e2","type":"send_email","config":{"to":"customer.primaryEmail","template":"MAINTENANCE_EXPIRED","purpose":"TRANSACTIONAL"},"next":"end"},
 {"id":"end","type":"end"}]}', 'ACTIVE', 1),
('PAYMENT_OVERDUE_REMINDER', N'Nhắc thu hồi công nợ quá hạn', N'Tạo nhiệm vụ thu hồi công nợ và thông báo cho người phụ trách hợp đồng khi một đợt thanh toán quá hạn', 'payment.overdue',
N'{"start":"t1","nodes":[
 {"id":"t1","type":"create_task","config":{"title":"Thu hồi công nợ HĐ {{contract.code}} - {{receivable.installmentName}} (quá hạn {{daysOverdue}} ngày)","description":"Khách hàng {{customer.name}} còn phải thanh toán {{remainingAmount}} {{currency}}, hạn {{dueDate}}.","taskType":"PAYMENT","assignee":"contract.ownerUserId","dueInHours":24,"priority":"HIGH"},"next":"n1"},
 {"id":"n1","type":"notify","config":{"user":"contract.ownerUserId","title":"Công nợ quá hạn {{daysOverdue}} ngày: HĐ {{contract.code}} - {{customer.name}}","link":"/contracts/{{contract.id}}"},"next":"end"},
 {"id":"end","type":"end"}]}', 'ACTIVE', 1);

INSERT INTO wf.WorkflowVersions (WorkflowId, VersionNo, TriggerEvent, DefinitionJson)
SELECT Id, VersionNo, TriggerEvent, DefinitionJson FROM wf.Workflows WHERE Code IN ('CONTRACT_MAINTENANCE_RENEWAL','PAYMENT_OVERDUE_REMINDER');
GO
