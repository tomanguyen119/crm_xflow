# Module: Delivery — Dự án triển khai, Cổng khách hàng, Hỗ trợ (Projects · Customer Portal · Support)

Code: `Core/Projects`, `Core/Support`, `Infrastructure/Projects`, `Infrastructure/Support`, `Infrastructure/Delivery`, `Api/Controllers/Delivery`.
Migrations: `0800_Projects.sql` (schema `prj`), `0850_Support.sql` (schema `sup`), `0870_Sla_Holiday_Recalculation.sql` (tính lại SLA khi đổi ngày nghỉ lễ). Registration: `Modules/DeliveryModule.cs`.

## 1. Khởi tạo dự án từ hợp đồng
- Sales phát `contract.deployment_ready` khi hợp đồng **đã ký** và **đợt thanh toán điều kiện triển khai đã được xác nhận**.
- `DeploymentReadyHandler` gọi `ProjectService.CreateFromContractAsync`:
  - idempotent (khoá `UPDLOCK,HOLDLOCK` + unique index `ContractId`) — tối đa 1 dự án/hợp đồng;
  - chỉ tạo khi hợp đồng ở trạng thái SIGNED/IN_PROGRESS; chuyển hợp đồng sang IN_PROGRESS;
  - dòng sản phẩm lấy từ dòng LICENSE phần mềm của hợp đồng → chọn checklist `HRONLINE_STD` / `CONBASE_STD` / `LANDCORE_STD`;
  - kế hoạch sinh tự động: các giai đoạn chuẩn (Kickoff → Khảo sát → … → Go-live → Bảo hành), công việc nối FS theo **ngày làm việc** (T2–T6), mốc kickoff;
  - tự gán PM (`Delivery:AutoAssignProjectManager`, mặc định bật): người có vai trò PROJECT_MANAGER, ưu tiên kỹ năng đúng dòng sản phẩm (ví dụ `HRONLINE`), rồi ít dự án đang phụ trách nhất, rồi trình độ; ghi audit `AUTO_ASSIGN_PM` kèm lý do và gửi thông báo cho PM. Nếu chưa có PM nào thì để trống, trưởng bộ phận triển khai gán tay.
- Tạo thủ công: `POST /api/v1/projects` (có thể chọn `templateCode`). Nếu gắn `contractId` thì hợp đồng phải **sẵn sàng triển khai** (SIGNED/IN_PROGRESS và mọi đợt điều kiện triển khai đã PAID), nếu không → 422 `deployment_not_ready`.
- `POST /api/v1/projects/from-contract/{contractId}` (quyền `projects.manage`): 404 nếu không có hợp đồng, 422 `deployment_not_ready` nếu chưa sẵn sàng, trả 200 kèm dự án (dự án đã có thì trả lại dự án đó). Luồng sự kiện chỉ ghi log khi chưa sẵn sàng.
- Hoàn tiền làm mất điều kiện triển khai (`contract.deployment_condition_lost`): `DeploymentConditionHandler` gửi thông báo `PROJECT_DEPLOYMENT_CONDITION_LOST` cho PM của dự án gắn với hợp đồng (dự án không tự dừng; chưa có dự án/PM thì không gửi). Khi điều kiện được đáp ứng lại (`contract.deployment_condition_restored`): gọi tạo dự án idempotent (không tạo dự án thứ hai) rồi thông báo `PROJECT_DEPLOYMENT_CONDITION_RESTORED`.
- Hợp đồng chuyển SIGNED → IN_PROGRESS là thay đổi trạng thái thật: audit `CONTRACT_IN_PROGRESS` và sự kiện `contract.status_changed` (`fromStatus`, `toStatus`, `reason`).

## 2. WBS, Gantt, đường găng
- Task có cha/con (WBS), giai đoạn, người thực hiện/review/duyệt, kỹ năng yêu cầu, checklist JSON, mốc, cờ hiển thị cho khách, cờ cần khách xác nhận.
- Phụ thuộc FS/SS/FF/SF + lag; thêm phụ thuộc tạo vòng → 422.
- Lịch làm việc: T2–T6 trừ **ngày nghỉ lễ** do quản trị viên khai báo (`/api/v1/settings/holidays`, quyền `settings.manage`); áp dụng cho ngày bắt đầu, sinh kế hoạch và đường găng.
- Mốc (milestone) có thời lượng 0: việc sau mốc có thể bắt đầu ngay ngày của mốc; mốc cuối cùng quyết định ngày kết thúc dự án.
- `GET /projects/{id}/gantt` tính CPM (forward/backward pass) → `isCritical`, `totalFloatDays`, so sánh baseline (`POST /baseline` chụp kế hoạch), `isDelayed`.
- Tiến độ dự án = bình quân theo thời lượng; sức khoẻ GREEN/AMBER/RED tính từ trễ hạn.
- Gợi ý nhân sự: điểm = trình độ kỹ năng 40% + kinh nghiệm 20% + số việc đang mở 30% (ít hơn tốt hơn) + số dự án đang tham gia 10%, kèm lý do.
- Gợi ý người thực hiện cho task (nút **Gợi ý** cạnh ô người thực hiện, dùng kỹ năng của task): `GET /projects/staff-suggestions?skillCode=&projectId=&productLineOnly=` — có `projectId` (phải có quyền xem dự án) thì cộng điểm kỹ năng dòng sản phẩm của dự án: trình độ 35% + kinh nghiệm 15% + việc mở 25% + dự án 10% + kỹ năng dòng sản phẩm 15%; `productLineOnly=true` chỉ giữ người có kỹ năng đó. Mỗi dòng kèm khối lượng việc hiện tại: `openTasks`, `overdueTasks`, `activeProjects`, `allocationPercent` (tổng phân bổ ở các dự án đang chạy), `productLineLevel`, `isProjectMember`.
- Người phê duyệt (`approverUserId`) và người phối hợp (`collaboratorIdsCsv`, tối đa 20, bỏ trùng) phải là nhân viên đang hoạt động thuộc dự án (thành viên không phải CUSTOMER/OBSERVER, hoặc PM) → 400 trên đúng trường; chỉ kiểm tra người **mới** được gán nên người đã rời dự án không chặn các sửa đổi khác. Người phối hợp mới nhận thông báo `PROJECT_TASK_ASSIGNED` như người thực hiện.
- Checklist task (`checklistJson`): mảng `[{"text","done"}]`, tối đa 100 mục, mỗi mục 1–500 ký tự, không có thuộc tính lạ → 400 `checklistJson`; lưu dạng chuẩn hoá. Người thực hiện/review/duyệt (quyền `projects.tasks.update`) chỉ được tích/bỏ tích qua `POST .../progress`; đổi nội dung mục chỉ PM (`projects.manage`).
- Lịch sử thay đổi task: bảng `prj.ProjectTaskHistory` (migration `0890`), ghi trong cùng transaction khi tạo/sửa/cập nhật tiến độ/xoá; mỗi trường thay đổi một dòng với giá trị đọc được (tên người, tên giai đoạn, ngày `yyyy-MM-dd`, mã trạng thái/ưu tiên, checklist dạng `1/3: [x] A; [ ] B`). `GET /projects/{id}/tasks/{taskId}/history` (quyền `projects.view` + quy tắc truy cập dự án; khách hàng 403; task của dự án khác 404). Audit `PROJECT_TASK` UPDATE nay chứa giá trị cũ/mới. Dữ liệu trước migration được nhập từ audit log (ai, khi nào, trạng thái).
- Checklist triển khai theo sản phẩm (màn hình **Dự án → Checklist triển khai**, quyền `projects.templates.manage`): `GET /projects/checklist-templates?activeOnly=`, `GET /projects/checklist-templates/{id}`, `POST` (tạo; mã trùng → 422 `checklist_template_code_exists`), `PUT /{id}` (tên, dòng sản phẩm, đang dùng, hạng mục — thay toàn bộ), `DELETE /{id}` (ngừng dùng; bật lại bằng PUT). Dự án đã tạo không bị ảnh hưởng; mẫu ngừng dùng không còn được đề xuất khi tạo dự án.
- Nhắc việc quá hạn: `ScheduledScanner` phát `project.task_overdue` (thực thể PROJECT, payload có `taskId`, `daysOverdue`, `bucket`, `assigneeUserId`, `projectManagerId`) cho task chưa DONE/CANCELLED của dự án đang chạy (không COMPLETED/CANCELLED/ON_HOLD) đã qua hạn theo **ngày Việt Nam**; mỗi task một lần cho mỗi mốc 1/7/15/30/60/90 ngày (khoá chống lặp `wf.ScheduledEventMarks` theo PROJECT_TASK + hạn + mốc; dời hạn thì tính lại). Người thực hiện và PM nhận thông báo `PROJECT_TASK_OVERDUE` (liên kết mở tab Công việc). Sự kiện có trong danh mục trigger của Automation.

## 3. Quy tắc nghiệp vụ quan trọng
| Quy tắc | Kết quả khi vi phạm |
|---|---|
| Task `RequiresCustomerApproval` chỉ DONE khi có phê duyệt APPROVED | 422 `customer_approval_required` |
| Dự án sang WARRANTY/COMPLETED cần biên bản nghiệm thu (ACCEPTANCE) được khách duyệt | 422 `acceptance_required` |
| Khách từ chối phải nêu lý do | 400 |
| Phê duyệt đã phản hồi không thể phản hồi lại | 422 |
| Phê duyệt lưu người duyệt, thời điểm, IP, SHA-256 nội dung tại thời điểm yêu cầu | bằng chứng audit |
| PM phạm vi DEPARTMENT/OWN chỉ thấy dự án mình quản lý hoặc là thành viên | 403 |
| Tệp đính kèm dự án (`/api/v1/files`, entityType `PROJECT`) theo cùng quy tắc: phạm vi ALL, PM hoặc thành viên dự án (`ProjectService.StaffAccessFilter`) | 403 |
| Phê duyệt có `fileId`: tệp phải thuộc chính dự án và đã chia sẻ với khách (`isCustomerVisible`) | 400 / 422 `file_not_customer_visible` |

## 4. Cổng khách hàng (`/api/v1/portal/*`)
- Chỉ tài khoản khách hàng (`sec.Users.CustomerId` có giá trị, quyền `portal.access`); nhân viên bị từ chối.
- Mọi truy vấn khoá theo `CustomerId` của người dùng — dữ liệu công ty khác trả 404.
- Không bao giờ trả: bình luận nội bộ, ghi chú nội bộ của task, task không hiển thị cho khách, thành viên OBSERVER, lịch sử ticket chi tiết.
- Dashboard: dự án, phê duyệt đang chờ, ticket đang mở / đang chờ khách, hợp đồng (hạn bảo hành/bảo trì), công nợ còn lại.
- Gửi dữ liệu: upload `POST /api/v1/files` (entityType `PROJECT`, quét virus bởi FileService; tệp INFECTED bị từ chối) → `POST /portal/projects/{id}/data-submissions`. Khách không xoá được tệp.
- Khách chỉ được đăng ký làm "dữ liệu gửi" những tệp do người dùng của chính công ty mình upload vào dự án đó qua cổng; mọi `fileId` khác (tệp nội bộ của nhân viên, kể cả tệp đã chia sẻ) trả 404 để không lộ sự tồn tại, và cờ `IsCustomerVisible` của tệp không bao giờ bị thay đổi.
- `CUSTOMER_ADMIN` có `portal.approve` (nghiệm thu); `CUSTOMER_USER` chỉ xem/bình luận/gửi dữ liệu/ticket.

## 5. Hỗ trợ khách hàng
- Ticket: BUG, BUSINESS_ERROR, SUPPORT, HOWTO, CHANGE_REQUEST, FEATURE_REQUEST, INTEGRATION, UPGRADE, MAINTENANCE.
- Khách khai báo mức ảnh hưởng; nhân viên đặt độ ưu tiên.
- SLA: chọn chính sách cụ thể nhất (hợp đồng > dòng sản phẩm > loại ticket > độ ưu tiên). Thời hạn phản hồi/xử lý tính theo **giờ làm việc** T2–T6 08:00–17:30 giờ Việt Nam (`SlaCalculator`).
- Giờ làm việc bỏ qua ngày nghỉ lễ do quản trị viên khai báo (`core.PublicHolidays`).
- **Tính lại SLA khi đổi ngày nghỉ lễ** (`Infrastructure/Support/SlaHolidayRecalculator.cs`): mỗi lần thêm/đổi ngày/xoá ngày nghỉ (đổi tên thì không) ghi một phiên bản lịch `core.HolidayChanges` (migration 0120: ngày thêm, ngày bỏ, danh sách sau thay đổi). Ticket được tính lại: chưa xoá, trạng thái khác RESOLVED/WAITING_CONFIRMATION/CLOSED/WAITING_CUSTOMER, chính sách theo giờ làm việc, có hạn phản hồi (chưa phản hồi) hoặc hạn xử lý **chưa tới** và rơi vào hoặc sau ngày bị thay đổi (chỉ tính các ngày từ hôm nay). Mỗi hạn giữ nguyên thời gian SLA còn lại tại thời điểm thay đổi: còn lại = phút làm việc từ bây giờ tới hạn theo lịch cũ; hạn mới = bây giờ + còn lại theo lịch mới (`SlaCalculator.MoveDeadline`). Thời gian đã dùng, thời gian tạm dừng, hạn đã qua và cờ vi phạm không đổi; chính sách 24/7 không bị ảnh hưởng. Mỗi hạn đổi ghi `sup.TicketHistory`; audit `SLA_RECALCULATED` (entity `HOLIDAY_CHANGE`, số ticket) và log số lượng.
  - Tối đa `Delivery:SlaRecalcInlineLimit` (mặc định 200) ticket được cập nhật ngay trong request; nhiều hơn (hoặc còn thay đổi trước đó đang chờ) thì xếp hàng sự kiện `sla.recalculation_requested` (`{holidayChangeId, addedDate, removedDate, reason}`), handler outbox xử lý theo lô `Delivery:SlaRecalcBatchSize` (mặc định 100) ticket/transaction, đúng thứ tự các thay đổi; response trả `slaRecalculationDeferred: true`. Bảng `sup.SlaHolidayRecalculations` theo dõi PENDING/DONE; `sup.Tickets.SlaHolidayChangeId` ghi phiên bản lịch mà hạn của ticket dựa vào nên chạy lại không áp dụng hai lần.
  - Ticket đang dừng đồng hồ lưu số phút còn lại (`SlaResolutionRemainingMinutes`) lúc dừng; khi tiếp tục, hạn mới = lúc tiếp tục + số phút đó theo lịch hiện tại, nên ngày nghỉ thêm/bớt trong lúc dừng không làm thay đổi thời gian còn lại.
- SLA tạm dừng khi WAITING_CUSTOMER và tiếp tục khi khách trả lời: hạn xử lý mới = thời điểm tiếp tục + đúng thời gian còn lại lúc tạm dừng, tính theo đồng hồ của chính chính sách (24/7 hoặc giờ làm việc).
- Mở lại ticket đã RESOLVED: khoảng thời gian đã giải quyết không bị tính, hạn mới = lúc mở lại + thời gian còn lại lúc giải quyết.
- Đổi độ ưu tiên: tính lại hạn và xoá cờ vi phạm nếu hạn mới chưa bị vượt; lần quét sau có thể đánh dấu vi phạm lại theo hạn mới.
- Ticket hiển thị cho toàn bộ nhân viên có quyền hỗ trợ (`tickets.view`, không áp phạm vi dữ liệu) — đây là thiết kế có chủ đích để đội hỗ trợ trực thay nhau; tệp đính kèm ticket theo đúng quy tắc này.
- Phân công tự động: nhân viên SUPPORT ít việc nhất, ưu tiên kỹ năng `SUPPORT_{dòng sản phẩm}`.
- Luồng trạng thái được kiểm soát (`TicketStatuses.CanTransition`). Khách xác nhận đã xử lý → CLOSED; chưa xử lý → mở lại (IN_PROGRESS, tăng `ReopenCount`). Khách đánh giá CSAT 1–5 sau khi đóng.
- **Không tự cam kết làm miễn phí**:
  - mặc định `ScopeDecision = UNDECIDED`;
  - chuyển thành yêu cầu thay đổi (CR) không tính phí chỉ khi đã xác định IN_SCOPE (bảo hành/bảo trì);
  - CR tính phí chỉ được IN_PROGRESS sau khi APPROVED.
- Máy trạng thái CR: DRAFT → ESTIMATED/QUOTED/APPROVED/REJECTED/CANCELLED; ESTIMATED → DRAFT/QUOTED/APPROVED/REJECTED/CANCELLED; QUOTED → ESTIMATED/APPROVED/REJECTED/CANCELLED; APPROVED → IN_PROGRESS/CANCELLED; IN_PROGRESS → DONE/CANCELLED; REJECTED → DRAFT/CANCELLED; DONE, CANCELLED là trạng thái cuối (422 `change_request_closed`). Bước nhảy sai → 422 `invalid_status_transition`; REJECTED/CANCELLED bắt buộc `reason`.
- Duyệt CR (→ APPROVED) cần quyền `change_requests.approve` (migration 0860: ADMIN, EXECUTIVE, SALES_MANAGER). CR tính phí chỉ APPROVED/IN_PROGRESS khi có báo giá APPROVED/SENT/ACCEPTED (422 `quotation_not_approved`); CR miễn phí cần ticket IN_SCOPE (422 `scope_not_confirmed`).
- Đổi tính phí → miễn phí: chỉ khi DRAFT/ESTIMATED (422 `billing_locked`), cần quyền `change_requests.approve`, lý do và ticket IN_SCOPE. Sau APPROVED/IN_PROGRESS không đổi tính phí/báo giá (422 `change_request_committed`). Sự kiện `change_request.status_changed`, `change_request.billing_changed`; audit `STATUS`, `MADE_FREE`/`MADE_BILLABLE`.
- `SlaScanWorker` (mỗi `Delivery:SlaScanIntervalMinutes`, mặc định 5 phút; tắt khi `Workers:Enabled=false`) phát `ticket.sla_warning` / `ticket.sla_breached` — mỗi loại tối đa một lần cho mỗi ticket.
- Knowledge base: khách chỉ thấy bài `IsPublic=1` và `PUBLISHED`.

## 6. Sự kiện cho Automation
Các sự kiện project.\*, ticket.\* và change_request.created có thể dùng làm trigger workflow. Các loại thực thể tương ứng là PROJECT, TICKET và CHANGE_REQUEST. Context template gồm `project`, `ticket`, `changeRequest`, `customer`, `contact` và `owner` (PM hoặc người được giao).

## 7. Dashboard giao hàng
`GET /api/v1/dashboard/delivery` trả về:
- dự án theo trạng thái và sức khoẻ;
- dự án trễ, kèm số việc quá hạn;
- phê duyệt và dữ liệu đang chờ;
- ticket mở theo độ ưu tiên và ticket có nguy cơ vi phạm SLA;
- tỷ lệ tuân thủ SLA 30 ngày, CSAT 90 ngày và thời gian xử lý trung bình.

Chỉ số không có dữ liệu trả `null`, không trả 0 giả.

## 8. Kiểm thử
`tests/XFlow.Crm.Tests/Delivery/DeliveryTests.cs` (integration, SQL Server thật) và `Core/CoreLogicTests.cs` (CPM, lịch làm việc, SLA). Các kịch bản đã kiểm thử:
- tạo dự án idempotent; hợp đồng chưa ký không tạo dự án;
- Gantt và đường găng; chặn vòng phụ thuộc;
- cô lập dữ liệu giữa các khách hàng; bình luận nội bộ bị ẩn với khách;
- cổng nghiệm thu và quyền `portal.approve`; upload và review dữ liệu; khách không thể "gửi" tệp nội bộ của nhân viên (404) (`Security/SecurityReviewTests`, `DeliveryTests`);
- quyền tệp đính kèm dự án/ticket/liên hệ (`Security/FileAccessTests`);
- vòng đời ticket; SLA breach phát đúng một lần; quy tắc CR miễn phí/tính phí;
- hiển thị knowledge base; dashboard theo phạm vi dữ liệu.
- `Delivery/ProjectTasksTests.cs`: người phê duyệt/phối hợp/checklist (validate, thông báo, lịch sử, quyền xem lịch sử), mẫu checklist (CRUD, quyền, validate), gợi ý nhân sự theo dòng sản phẩm, nhắc `project.task_overdue` theo mốc; frontend `pages/projects/ProjectTasks.test.tsx`.
