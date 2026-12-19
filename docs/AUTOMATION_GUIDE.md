# Hướng dẫn Automation (xFlow AI CRM)

Tài liệu dành cho người thiết kế quy trình tự động (Marketing/Sales Manager, Admin) và lập trình viên các module khác.

## 1. Nguyên tắc
- Mọi email, Zalo, SMS, nhắc việc, công việc tự động **đều đi qua Automation Engine**. Module nghiệp vụ chỉ ghi sự kiện (`IEventPublisher`) trong cùng transaction; worker xử lý sau (tối đa vài giây).
- Một sự kiện được xử lý **đúng một lần** cho mỗi workflow (kể cả khi bị gửi lại). Tin nhắn và công việc có khóa chống trùng.
- Workflow chỉ chạy khi ở trạng thái **ACTIVE**. Kích hoạt cần quyền `automation.approve`. Sửa một workflow đang ACTIVE bởi người không có quyền duyệt sẽ đưa nó về **DRAFT** (cần duyệt lại). Mỗi lần lưu tạo một phiên bản mới; các lượt chạy đang chờ vẫn dùng phiên bản cũ của chúng.

## 2. Cấu trúc workflow
```json
{
  "start": "c1",
  "nodes": [
    {"id":"c1","type":"condition","config":{"field":"lead.grade","op":"in","value":["HOT","WARM"]},"next":"a1","else":"end"},
    {"id":"a1","type":"assign_owner","config":{"role":"SALES_STAFF","skill":"HRONLINE"},"next":"e1"},
    {"id":"e1","type":"send_email","config":{"to":"lead.email","template":"LEAD_RECEIVED","purpose":"TRANSACTIONAL"},"next":"d1"},
    {"id":"d1","type":"delay","config":{"days":2},"next":"t1"},
    {"id":"t1","type":"create_task","config":{"title":"Gọi lại {{lead.code}} - {{lead.fullName}}","taskType":"CALL","assignee":"lead.ownerUserId","dueInHours":4,"priorityFrom":"lead.priority"},"next":"end"},
    {"id":"end","type":"end"}
  ]
}
```
Mỗi node (trừ `end`) phải có `next`; `condition` có thể có `else` (không có `else` và điều kiện sai → kết thúc). Vòng lặp chỉ được phép nếu đi qua một node `delay`. Tối đa 100 node, 200 bước mỗi lượt chạy. `x`/`y` lưu vị trí trên trình thiết kế. `GET /api/v1/automation/meta` trả danh sách sự kiện và schema cấu hình từng node cho giao diện kéo-thả.

## 3. Dữ liệu dùng trong điều kiện và mẫu `{{...}}`
| Gốc | Có khi | Ví dụ |
|---|---|---|
| `lead` | sự kiện lead.* | `lead.code`, `lead.email`, `lead.phone`, `lead.grade`, `lead.score`, `lead.priority`, `lead.productLine`, `lead.sourceChannel`, `lead.ownerUserId`, `lead.marketingConsent` |
| `customer` | lead đã gắn KH, opportunity, quotation, contract, payment | `customer.name`, `customer.email`, `customer.primaryEmail`, `customer.primaryPhone`, `customer.ownerUserId` |
| `contact` | liên hệ chính / liên hệ của chứng từ | `contact.fullName`, `contact.email`, `contact.marketingConsent` |
| `opportunity`, `quotation`, `contract`, `payment`, `receivable` (đợt thanh toán), `task` | theo sự kiện | `contract.code`, `contract.maintenanceEndDate`, `payment.code`, `receivable.installmentName`, `receivable.remainingAmount` |
| `owner` | người phụ trách thực thể | `owner.fullName`, `owner.email` |
| `event` | luôn có | `event.type`, `event.payload.daysRemaining` |

Sự kiện hoàn tiền và điều kiện triển khai dùng được làm trigger (danh sách đầy đủ ở `GET /api/v1/automation/meta`): `payment.refund_requested`,
`payment.refunded` (payload `paymentId, refundId, contractId, amount, fullyRefunded, paymentCode, contractCode, customerName, currency` và các
object `refund`, `payment`, `contract`, `customer`), `payment.refund_rejected`, `contract.deployment_condition_lost`,
`contract.deployment_condition_restored`. Context `payment` có `payment.refundedAmount`; `contract` có `contract.deploymentReadyAt`,
`contract.deploymentConditionLostAt`. Nghiệm thu: `contract.accepted` (khách duyệt yêu cầu nghiệm thu ACCEPTANCE trên cổng hoặc nhân viên ghi nhận biên bản ký ngoài hệ thống; payload: object `contract` + `source` PORTAL/MANUAL, `approvalId`, `projectId`, `fileId`, `acceptedDate`). Chứng từ bán hàng: `quotation.viewed` (khách mở liên kết báo giá lần đầu; payload: object `quotation`, `customer`, `contact`, `view {linkId, viewedAt, recipientEmail}`, `quotationCode`, `customerName`), `contract.appendix_approved`, `contract.esign_failed` (yêu cầu ký điện tử bị từ chối/hết hạn/lỗi), `contract.payment_proof_submitted` (khách gửi chứng từ chuyển khoản qua portal). Sự kiện nội bộ `sla.recalculation_requested` (tính lại SLA khi đổi ngày nghỉ lễ) không dùng làm trigger.
| `vars` | kết quả node trước | `vars.summary` (ai_generate), `vars.e1_status` |
| `optIn` | mọi thực thể có khách hàng | liên hệ đã đồng ý nhận Zalo/SMS của khách (bảng `mkt.ContactReminderPreferences`), theo loại: `optIn.appointment`, `optIn.payment`, `optIn.service` (thông báo hợp đồng, triển khai, hỗ trợ, gia hạn, chăm sóc). Mỗi loại là liên hệ đầu tiên (ưu tiên liên hệ chính) có số di động hợp lệ: `{contactId, contactName, phone (84…), channel, zalo, sms}`; `null` khi không ai đồng ý. Ví dụ điều kiện `optIn.service.zalo eq true`, người nhận `optIn.service.phone` |
| Bí danh phẳng cho mẫu tin | | `statusLabel` (nhãn tiếng Việt của `to` trong sự kiện đổi trạng thái dự án/ticket), `serviceEndDate` (dd/MM/yyyy từ `endDate` của sự kiện gia hạn), `fullName`, `leadCode`, `productName`, `requestTypeLabel`, `customerName`, `contractCode`, `contractTitle`, `maintenanceEndDate`, `paymentCode`, `amount`, `currency`, `installmentName`, `remainingAmount`, `dueDate`, `daysRemaining`, `daysOverdue`, `unsubscribeUrl` |

Toán tử điều kiện: `eq`, `neq`, `in` (mảng), `gt`, `gte`, `lt`, `lte` (số/ngày), `contains` (chuỗi/mảng), `exists`, `not_exists`. So sánh chuỗi không phân biệt hoa thường.

## 4. Các loại node
| Node | Cấu hình | Ghi chú |
|---|---|---|
| `condition` | field, op, value | rẽ nhánh next/else |
| `delay` | minutes / hours / days (≤ 365 ngày) | lượt chạy chuyển WAITING, worker tiếp tục khi đến hạn |
| `send_email` / `send_sms` / `send_zalo` | to (đường dẫn hoặc địa chỉ cố định), template, purpose (TRANSACTIONAL/MARKETING), language, stopOnFailure | Tin bị chặn/lỗi được ghi log, luồng tiếp tục trừ khi `stopOnFailure=true`. Zalo chỉ TRANSACTIONAL. |
| `create_task` | title, description, taskType, assignee (đường dẫn) hoặc assigneeUserId, dueInHours, priority hoặc priorityFrom | không tạo trùng |
| `assign_owner` | role và/hoặc skill (+minLevel), target (lead/opportunity), onlyIfUnassigned (mặc định true) | chia đều xoay vòng; phát sự kiện `lead.assigned` |
| `notify` | user (đường dẫn) / userId / role, title, body, link | thông báo trong hệ thống |
| `update_field` | field, value | chỉ cho phép: `lead.status` (NEW, CONTACTED, NURTURING, QUALIFIED, UNQUALIFIED), `lead.priority`, `customer.status`. Không sửa giai đoạn cơ hội, số tiền, hợp đồng. |
| `webhook` | url (https), method (POST/PUT), timeoutSeconds, maxAttempts | ký HMAC; lỗi 5xx/408/429/timeout thử lại sau 2, 4, 8… phút |
| `ai_generate` | prompt, system, outputKey, maxTokens | kết quả ở `vars.<outputKey>`; cần cấu hình AI |
| `create_quotation` | title, opportunity (mặc định `opportunity.id`), validDays (30), vatPercent (10), unit ("Gói"), notes, skipIfOpenQuotation (true) | báo giá **nháp** từ cơ hội: 1 dòng sản phẩm của cơ hội (giá theo bảng giá) hoặc dòng "Khác" theo giá trị dự kiến; bỏ qua cơ hội WON/LOST hoặc đã có báo giá đang mở. Xem mục 12. |
| `create_contract` | quotation (mặc định `quotation.id`), title, startInDays, warrantyMonths, maintenanceMonths, installments ("50,50") | hợp đồng **nháp** chỉ từ báo giá ACCEPTED; báo giá đã có hợp đồng → bỏ qua |
| `create_project` | contract (đường dẫn id hợp đồng, mặc định `contract.id` trong ngữ cảnh trigger hợp đồng / thanh toán) | tạo **dự án triển khai** từ hợp đồng qua `ProjectService.CreateFromContractAsync` — cùng quy tắc với `DeploymentReadyHandler`: hợp đồng phải sẵn sàng triển khai (đã ký + đợt điều kiện triển khai đã thanh toán), tối đa 1 dự án/hợp đồng (idempotent). Chưa sẵn sàng hoặc đã có dự án → bỏ qua (SKIPPED). Xem mục 12. |
| `create_project_task` | title, description, project (mặc định `project.id` / `ticket.projectId`), assignee / assigneeUserId, dueInDays, priority, isCustomerVisible | công việc trong dự án triển khai |
| `create_ticket` | title, description, ticketType, priority, customer (mặc định `customer.id`), project, contract | ticket hỗ trợ; không dùng được với trigger `ticket.created` |
| `create_reminder` | user / userId, title, body, link, delayMinutes/Hours/Days **hoặc** relativeTo (đường dẫn ngày) + offsetDays + atTime (HH:mm giờ VN) | thông báo trong hệ thống gửi đúng giờ hẹn (loại `AUTOMATION_REMINDER`); hủy lượt chạy thì hủy nhắc chưa gửi |
| `run_ai_agent` | agentType (SALES/MARKETING/PROJECT/SUPPORT/MANAGEMENT), prompt, outputKey, proposeTask, taskAssignee, taskDueInDays | chạy AI Agent, câu trả lời ghi vào nhật ký và `vars.<outputKey>`; tùy chọn tạo **đề xuất** công việc chờ người xác nhận |
| `end` | | kết thúc |

## 5. Chạy thử (test-run)
`POST /api/v1/workflows/{id}/test-run {"entityType":"LEAD","entityId":123}` chạy định nghĩa hiện tại trên dữ liệu thật **không gây tác động**:
- Tin nhắn được dựng nội dung và ghi log `BLOCKED` lý do `TEST_RUN` (kèm ghi chú nếu thực tế sẽ bị chặn, ví dụ thiếu đồng ý nhận tin).
- Không tạo công việc, không gửi thông báo, không đổi chủ sở hữu/trường dữ liệu, không gọi webhook/AI (log `SKIPPED`, nêu điều sẽ xảy ra).
- Node `delay` được bỏ qua để thấy toàn bộ đường đi. Kết quả trả về ngay: log từng node và tin nhắn.

## 6. Chống vòng lặp và giới hạn
- Sự kiện do automation sinh ra có độ sâu +1; từ độ sâu 5 workflow không chạy nữa (ghi CANCELLED).
- `maxRunsPerEntityPerDay` (mặc định 5) giới hạn số lần một workflow chạy cho cùng một đối tượng trong 24 giờ. Với sự kiện chiến dịch
  (`campaign.sent`, `campaign.link_clicked`) giới hạn tính theo **người nhận** (lead, nếu không có thì liên hệ, sau cùng là người nhận của chiến dịch),
  không tính chung cho cả chiến dịch.
- Hủy lượt chạy: `POST /api/v1/workflow-executions/{id}/cancel`.

## 7. Tin nhắn, đồng ý nhận tin và hủy đăng ký
- **TRANSACTIONAL** (xác nhận đăng ký, thanh toán, thông báo bảo trì…): gửi không cần đồng ý tiếp thị; chỉ bị chặn khi người nhận hủy đăng ký **tất cả** kênh (`ALL`).
- **MARKETING**: cần `marketingConsent` (của lead hoặc liên hệ), chưa hủy đăng ký kênh đó, tối đa 3 tin/tuần/người nhận. Email tiếp thị luôn có link hủy đăng ký có chữ ký và header `List-Unsubscribe`.
- Mẫu Zalo: phần Body là JSON tham số ZNS, ví dụ `{"customer_name":"{{customerName}}","contract_code":"{{contractCode}}"}`; `providerTemplateId` là mã mẫu ZNS đã được Zalo duyệt.
- Node `send_zalo` có thêm `requireMapping` (mặc định `true`): workflow có node này chỉ **kích hoạt** được (activate, lưu khi đang ACTIVE, rollback) khi mẫu ZALO cùng mã đã ánh xạ tới mẫu ZNS **đã duyệt** (`ENABLE`); lỗi 400 nêu rõ node và mẫu. Đặt `requireMapping=false` khi workflow có kênh thay thế (SMS/email) — khi chưa ánh xạ, tin Zalo ghi `BLOCKED ZALO_TEMPLATE_REQUIRED` và nhánh sau (`vars.<node>_status`) gửi SMS. Trang Zalo OA › *Thông báo tự động* (`GET /api/v1/messaging/zalo/notice-workflows`, quyền `messaging.manage`) liệt kê sự kiện nào có workflow gửi Zalo và trạng thái ánh xạ mẫu.
- `language` của node gửi tin nhận `vi`, `en` hoặc placeholder (`{{reminderLanguage}}`); giá trị khác sau khi thay thế được coi là `vi`.
- Xem trước mẫu: `POST /api/v1/message-templates/{id}/preview` với `context` tự nhập hoặc `entityType`/`entityId` thật; kết quả liệt kê placeholder còn thiếu.

## 8. Cấu hình kênh gửi
Màn hình Automation > Kênh gửi (`/api/v1/messaging/providers`). Mật khẩu/khóa được mã hóa, chỉ hiển thị `********`; để trống hoặc giữ `********` khi lưu thì giữ giá trị cũ. Nút "Gửi thử" (`POST .../{channel}/test`) gửi một tin thật và ghi log.
- Email: SMTP (host, port, bảo mật, tài khoản, người gửi, `publicBaseUrl` để tạo link hủy đăng ký).
- Zalo OA: access token ZNS.
- SMS: hai nhà cung cấp eSMS.vn (`sms`) và SpeedSMS (`sms_speedsms`); thẻ *Nhà cung cấp SMS đang dùng* (`GET/PUT /api/v1/messaging/sms/providers[/active]`) chọn nhà cung cấp gửi mọi tin SMS (xem INTEGRATION_GUIDE phụ lục B.6).
- AI: khóa Anthropic API, model mặc định `claude-sonnet-5-5`.
- Webhook: khóa ký HMAC.
Kênh chưa cấu hình → tin ghi `BLOCKED NO_PROVIDER`, không lỗi luồng.

## 9. Webhook đi
Header: `X-XFlow-Timestamp`, `X-XFlow-Signature` = hex(HMAC-SHA256(secret, "{timestamp}\n{METHOD}\n{path}\n{hex(sha256(body))}")) (cùng chuẩn `RequestSigning`), `X-XFlow-Event`, `Idempotency-Key`. Body: `executionId, workflowId, nodeId, eventType, eventId, entityType, entityId, data (thực thể), vars`. Chỉ cho phép https và địa chỉ IP công cộng (chặn SSRF), không theo redirect.

## 10. Workflow hệ thống có sẵn
| Mã | Sự kiện | Hành động |
|---|---|---|
| WEBSITE_LEAD_INTAKE | lead.created | lead từ website → email xác nhận; tạo việc gọi tư vấn (4h); thông báo người phụ trách |
| PAYMENT_CONFIRMED_FLOW | payment.confirmed | (mới) nếu `optIn.payment.zalo` → Zalo `PAYMENT_CONFIRMED` (requireMapping=false); email xác nhận thanh toán; thông báo người phụ trách HĐ |
| OPPORTUNITY_STALE_REMINDER | opportunity.stale | việc chăm sóc lại cơ hội |
| CONTRACT_MAINTENANCE_RENEWAL | contract.maintenance_expiring (mặc định 90/60/30/7/0 ngày trước, 7 ngày sau — cấu hình tại Gia hạn › Chu kỳ nhắc hạn) | (mới) khối nhắc gia hạn Zalo/SMS cho liên hệ đã đồng ý `optIn.service`; việc gia hạn cho người phụ trách HĐ + email thông báo dịch vụ cho khách |
| WARRANTY_RENEWAL_REMINDER | contract.warranty_expiring | email `WARRANTY_EXPIRING` (còn hạn) hoặc `SERVICE_EXPIRED` (đã hết); nếu `optIn.service`: Zalo `RENEWAL_REMINDER` khi kênh có Zalo, SMS `RENEWAL_REMINDER` khi Zalo không gửi được và kênh có SMS (hoặc kênh SMS) |
| SERVICE_RENEWAL_REMINDER | contract.service_expiring (hosting, dịch vụ hỗ trợ) | như trên với email `SERVICE_EXPIRING` / `SERVICE_EXPIRED` |
| CUSTOMER_APPOINTMENT_REMINDER_FLOW | contact.appointment_reminder_due | Zalo `CUSTOMER_APPOINTMENT_REMINDER` tới `reminderPhone` (requireMapping=false); kênh `ZALO_THEN_SMS` và Zalo không SENT → SMS; kênh `SMS` → SMS |
| CUSTOMER_PAYMENT_REMINDER_FLOW | contact.payment_reminder_due | như trên với mẫu `CUSTOMER_PAYMENT_REMINDER` |
| ZALO_NOTICE_CONTRACT_SIGNED | contract.signed | **tạm dừng mặc định**; `optIn.service.zalo` → ZNS `ZNS_CONTRACT_SIGNED` (cần ánh xạ mẫu mới kích hoạt được) |
| ZALO_NOTICE_PROJECT_MILESTONE | project.status_changed (`to` ∈ KICKOFF, TRAINING, UAT, ACCEPTANCE, GO_LIVE, COMPLETED) | tạm dừng mặc định; ZNS `ZNS_PROJECT_PROGRESS` (`statusLabel`) |
| ZALO_NOTICE_TICKET_CREATED / ZALO_NOTICE_TICKET_RESOLVED | ticket.created / ticket.status_changed (`to` ∈ RESOLVED, WAITING_CONFIRMATION) | tạm dừng mặc định; ZNS `ZNS_TICKET_CREATED` / `ZNS_TICKET_RESOLVED` |
| CUSTOMER_CARE_AFTER_ACCEPTANCE | project.accepted | tạm dừng mặc định; email `POST_ACCEPTANCE_CARE` + SMS `CUSTOMER_CARE` khi `optIn.service.sms` |
Mọi tin Zalo/SMS tới khách trong các workflow trên đều qua `IMessageService` (đồng ý nhận tin, hủy đăng ký, hạn mức ngày và ngân sách SMS tháng: TRANSACTIONAL vẫn gửi và ghi audit khi vượt ngân sách). Mẫu ZNS/SMS/email mới nằm trong migration `1120_Messaging_Automation.sql`, workflow trong `1121_Messaging_System_Workflows.sql`; trên hệ thống đã có, hai workflow cũ được thêm bước bằng một phiên bản mới (`wf.WorkflowVersions`).

### Một bộ máy tự động hoá chung
- **Nhắc lịch hẹn / hạn thanh toán cho khách**: bộ quét `CustomerReminderScanner` chỉ **phát sự kiện** `contact.appointment_reminder_due` / `contact.payment_reminder_due` (EntityType `CONTACT`, mỗi mốc một lần qua `wf.ScheduledEventMarks`, bỏ qua mốc đã gửi theo cơ chế cũ); việc gửi do hai workflow hệ thống trên thực hiện. Payload có sẵn các khóa của mẫu (`contactName`, `subject`, `startAt`, `location`, `contractCode`, `installmentName`, `amount`, `dueDate`…) cùng `reminderPhone`, `reminderChannel`, `reminderLanguage`. Tạm dừng workflow = tắt loại nhắc đó (bộ quét không phát sự kiện khi workflow không ACTIVE). Nút *Chạy ngay* trả về số sự kiện đã đưa vào hàng đợi.
- **Ngoại lệ — cảnh báo SLA nội bộ**: `SupportService.ScanSlaAsync` vẫn tự tạo thông báo trong ứng dụng cho người xử lý / trưởng nhóm khi ticket sắp/đã vi phạm SLA (cần chạy ngay trong cùng giao dịch cập nhật cờ SLA, không có tin tới khách) và đồng thời phát `ticket.sla_warning` / `ticket.sla_breached` để workflow xử lý phần còn lại (ví dụ gửi email/Zalo cho khách). Mọi tin tới **khách hàng** đều đi qua bộ máy workflow.
- **Ngoại lệ — NurtureEngine**: chuỗi nuôi dưỡng lead vẫn là bộ máy chuỗi riêng vì đó là trạng thái **đăng ký dài hạn** của từng lead (`mkt.NurtureEnrollments`): tự ghi danh theo phân khúc, mỗi bước gửi đúng một lần (`mkt.NurtureStepRuns`), chỉ gửi trong khung giờ làm việc (giờ Việt Nam, bỏ ngày lễ), thoát chuỗi khi lead trả lời / hủy đăng ký / chuyển trạng thái, và thống kê theo bước — mô hình "một lần chạy theo một sự kiện" của workflow không biểu diễn được các trạng thái đó. NurtureEngine vẫn gửi qua `IMessageDispatcher` (cùng quy tắc đồng ý, hủy đăng ký, giới hạn tần suất và ngân sách SMS như workflow).
| PAYMENT_OVERDUE_REMINDER | payment.overdue (1/7/15/30/60/90 ngày) | việc thu hồi công nợ + thông báo người phụ trách |
Workflow hệ thống không xóa được, chỉ tạm dừng hoặc chỉnh sửa (có phiên bản).

### Gia hạn dịch vụ (module renewals)
Bộ quét định kỳ đọc chu kỳ nhắc hạn trong `core.Settings` khóa `renewals.reminders` (`{"daysBefore":[90,60,30,7,0],"daysAfter":[7]}`, sửa ở trang **Gia hạn › Chu kỳ nhắc hạn**, quyền `settings.manage`) và áp dụng cho mọi dịch vụ định kỳ của hợp đồng (`sales.ServiceTerms`): bảo trì, bảo hành, hosting, dịch vụ hỗ trợ. Mỗi mốc phát sự kiện đúng một lần (`wf.ScheduledEventMarks`). Trigger mới:
| Sự kiện | Khi nào | Dữ liệu chính |
|---|---|---|
| `contract.service_expiring` | dịch vụ HOSTING / SUPPORT (hoặc bảo trì/bảo hành nhập tay) chạm mốc nhắc | `daysRemaining`, `bucket`, `endDate`, `termId`, `termType`, `renewal.*`, `contract.*`, `customer.*` |
| `renewal.succeeded` | hồ sơ gia hạn thành công (khách chấp nhận báo giá gia hạn hoặc ký hợp đồng gia hạn); thời hạn dịch vụ đã được cộng thêm | `previousEndDate`, `newEndDate`, `months`, `quotationId`, `renewalContractId`, `trigger` |
| `renewal.expired` | dịch vụ quá ngày hết hạn mà hồ sơ chưa gia hạn thành công (một lần cho mỗi kỳ) | `endDate`, `daysOverdue`, `renewal.status` |
Cả ba có EntityType `CONTRACT` (EntityId = hợp đồng). `contract.maintenance_expiring` / `contract.warranty_expiring` giữ nguyên tên và payload, có thêm `termId`, `termType`.

## 11. Dành cho lập trình viên module khác
- Phát sự kiện: `await _events.PublishAsync(conn, tx, new DomainEventMessage(EventTypes.X, "LEAD", id, payload), ct)` trong cùng transaction với thay đổi dữ liệu. EntityType dùng `EntityTypes` (`LEAD`, `CUSTOMER`, `OPPORTUNITY`, `QUOTATION`, `CONTRACT`, `PAYMENT`, `PAYMENT_SCHEDULE`, `TASK`).
- Tự tiêu thụ sự kiện: đăng ký `services.AddScoped<IDomainEventHandler, MyHandler>()`; handler phải idempotent, chạy với actor `AUTOMATION`.
- Gửi tin trực tiếp từ worker của bạn: `IMessageService.SendAsync(new OutboundMessage(...DedupeKey: "..."))` — không gọi provider trực tiếp.
- Test: dùng `Workers:Enabled=false` và gọi `IEventDispatcher.DispatchPendingAsync()`, `IWorkflowEngine.ResumeDueAsync(now)`, `IScheduledScanner.RunAsync(now)` trong scope `ActorScope.Create(sp, ActorScope.Automation)`.

## 12. Hành động tạo dữ liệu, AI Agent, lịch chạy, chạy lại và phiên bản
**Quyền khi chạy.** Các node `create_quotation`, `create_contract`, `create_project`, `create_project_task`, `create_ticket`, `run_ai_agent` chạy **với quyền
và phạm vi dữ liệu của người đã kích hoạt (duyệt) workflow**, qua đúng service của module (cùng kiểm tra nghiệp vụ, audit, sự kiện như khi
người đó thao tác trên màn hình). Người duyệt phải có quyền tương ứng: `quotations.create`, `contracts.create`, `projects.manage`,
`tickets.manage`, `ai.use`. Thiếu quyền, tài khoản bị khóa hoặc workflow chưa có người duyệt → bước lỗi (FAILED) kèm lý do; sửa xong có thể chạy lại.
Bản ghi được tạo ghi vào bảng kết quả của lượt chạy (màn hình chi tiết lượt chạy, mục "Dữ liệu được tạo"); bước đã tạo dữ liệu không bao giờ tạo lại.

**AI Agent.** Mỗi lần chạy là một hội thoại AI của người duyệt (tính vào ngân sách AI; vượt ngân sách → bước lỗi). Agent chỉ đề xuất,
không tự thực hiện thao tác quan trọng: đề xuất (kể cả `proposeTask`) nằm ở màn hình "Đề xuất hành động" chờ người có quyền xác nhận.

**Trigger theo lịch.**
- `customer.inactive` — *Khách hàng không tương tác N ngày* (thiết lập `inactiveDays`). Lần tương tác gần nhất = mới nhất của ngày tạo khách,
  hoạt động, cơ hội, liên hệ, ticket. Chỉ khách ACTIVE/PROSPECT. Mỗi khách kích hoạt **một lần cho mỗi chu kỳ N ngày** (N, 2N, …) kể từ lần tương tác
  cuối; có tương tác mới thì đếm lại. Workflow chỉ nhận sự kiện có đúng N của mình. Dữ liệu: `event.payload.daysInactive`, `lastInteractionAt`.
- `schedule.fired` — *Theo lịch định kỳ*: hằng ngày / hằng tuần (thứ) / hằng tháng (ngày; tháng ngắn chạy ngày cuối) lúc HH:mm **giờ Việt Nam**.
  Mỗi mốc chạy đúng một lần, chỉ cho chính workflow đó; không chạy bù các mốc trước khi kích hoạt. Dữ liệu: `event.payload.scheduledFor`.
  Màn hình thiết kế hiển thị lần chạy tiếp theo.
Hai trigger được bộ quét định kỳ phát (`Automation:ScanIntervalMinutes`), nên giờ chạy thực tế trễ tối đa một chu kỳ quét.

**Chạy lại lượt lỗi** (quyền `automation.manage`): nút "Chạy lại" ở chi tiết lượt chạy, hoặc chọn nhiều lượt lỗi ở danh sách → "Chạy lại N lượt"
(tối đa 100, xếp hàng cho worker). Lượt mới chạy theo **phiên bản hiện hành**, liên kết với lượt gốc, ghi audit `RERUN` (kèm lý do).
Không chạy lại được: lượt chạy thử, lượt không lỗi, lượt đang được chạy lại, lượt đã chạy lại thành công, workflow đã xóa.
Nhật ký thực thi lọc được theo khoảng ngày, nguồn chạy (sự kiện / chạy thử / chạy lại), sự kiện kích hoạt và tìm theo nội dung lỗi.

**Phiên bản.** Mỗi lần phát hành (lưu khi đang ACTIVE hoặc kích hoạt) tạo một phiên bản **bất biến** (CSDL chặn sửa/xóa). Mục "Lịch sử phiên bản"
ở màn hình thiết kế: xem người lưu/phát hành, so sánh hai phiên bản cạnh nhau (JSON), **Khôi phục** (quyền `automation.approve`) = phát hành bản
sao của phiên bản cũ thành phiên bản mới và kích hoạt với người khôi phục là người duyệt (nội dung cũ được kiểm tra lại theo quy tắc hiện tại).

**Tạo dự án triển khai (`create_project`).** Dự án vẫn được tạo **mặc định** bởi `DeploymentReadyHandler` khi có sự kiện
`contract.deployment_ready`; node này dành cho quy trình muốn tự quyết thời điểm (ví dụ sau `contract.signed` với hợp đồng không có đợt điều kiện,
hoặc sau `payment.confirmed`). Node dùng chung `ProjectService.CreateFromContractAsync` (chọn checklist theo dòng sản phẩm, sinh kế hoạch, tự gán PM,
chuyển hợp đồng sang IN_PROGRESS, audit) với quyền `projects.manage` của người duyệt workflow. Hợp đồng chưa sẵn sàng triển khai hoặc đã có dự án →
SKIPPED kèm lý do (không lỗi); khi chạy thử không tạo dữ liệu. Dự án tạo ra ghi vào "Dữ liệu được tạo" (loại `PROJECT`). Kiểm tra khi lưu: cần trigger
về hợp đồng / thanh toán (hoặc khai báo đường dẫn `contract`).
