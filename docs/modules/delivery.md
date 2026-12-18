# Module: Delivery — Dự án triển khai, Cổng khách hàng, Hỗ trợ (Projects · Customer Portal · Support)

Code: `Core/Projects`, `Core/Support`, `Infrastructure/Projects`, `Infrastructure/Support`, `Infrastructure/Delivery`, `Api/Controllers/Delivery`.
Migrations: `0800_Projects.sql` (schema `prj`), `0850_Support.sql` (schema `sup`). Registration: `Modules/DeliveryModule.cs`.

## 1. Khởi tạo dự án từ hợp đồng
- Sales phát `contract.deployment_ready` khi hợp đồng **đã ký** và **đợt thanh toán điều kiện triển khai đã được xác nhận**.
- `DeploymentReadyHandler` gọi `ProjectService.CreateFromContractAsync`:
  - idempotent (khoá `UPDLOCK,HOLDLOCK` + unique index `ContractId`) — tối đa 1 dự án/hợp đồng;
  - chỉ tạo khi hợp đồng ở trạng thái SIGNED/IN_PROGRESS; chuyển hợp đồng sang IN_PROGRESS;
  - dòng sản phẩm lấy từ dòng LICENSE phần mềm của hợp đồng → chọn checklist `HRONLINE_STD` / `CONBASE_STD` / `LANDCORE_STD`;
  - kế hoạch sinh tự động: các giai đoạn chuẩn (Kickoff → Khảo sát → … → Go-live → Bảo hành), công việc nối FS theo **ngày làm việc** (T2–T6), mốc kickoff;
  - tự gán PM (`Delivery:AutoAssignProjectManager`, mặc định bật): người có vai trò PROJECT_MANAGER, ưu tiên kỹ năng đúng dòng sản phẩm (ví dụ `HRONLINE`), rồi ít dự án đang phụ trách nhất, rồi trình độ; ghi audit `AUTO_ASSIGN_PM` kèm lý do và gửi thông báo cho PM. Nếu chưa có PM nào thì để trống, trưởng bộ phận triển khai gán tay.
- Tạo thủ công: `POST /api/v1/projects` (có thể chọn `templateCode`).

## 2. WBS, Gantt, đường găng
- Task có cha/con (WBS), giai đoạn, người thực hiện/review/duyệt, kỹ năng yêu cầu, checklist JSON, mốc, cờ hiển thị cho khách, cờ cần khách xác nhận.
- Phụ thuộc FS/SS/FF/SF + lag; thêm phụ thuộc tạo vòng → 422.
- `GET /projects/{id}/gantt` tính CPM (forward/backward pass) → `isCritical`, `totalFloatDays`, so sánh baseline (`POST /baseline` chụp kế hoạch), `isDelayed`.
- Tiến độ dự án = bình quân theo thời lượng; sức khoẻ GREEN/AMBER/RED tính từ trễ hạn.
- Gợi ý nhân sự: điểm = trình độ kỹ năng 40% + kinh nghiệm 20% + số việc đang mở 30% (ít hơn tốt hơn) + số dự án đang tham gia 10%, kèm lý do.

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
- SLA tạm dừng khi WAITING_CUSTOMER và tiếp tục khi khách trả lời.
- Ticket hiển thị cho toàn bộ nhân viên có quyền hỗ trợ (`tickets.view`, không áp phạm vi dữ liệu) — đây là thiết kế có chủ đích để đội hỗ trợ trực thay nhau; tệp đính kèm ticket theo đúng quy tắc này.
- Phân công tự động: nhân viên SUPPORT ít việc nhất, ưu tiên kỹ năng `SUPPORT_{dòng sản phẩm}`.
- Luồng trạng thái được kiểm soát (`TicketStatuses.CanTransition`). Khách xác nhận đã xử lý → CLOSED; chưa xử lý → mở lại (IN_PROGRESS, tăng `ReopenCount`). Khách đánh giá CSAT 1–5 sau khi đóng.
- **Không tự cam kết làm miễn phí**:
  - mặc định `ScopeDecision = UNDECIDED`;
  - chuyển thành yêu cầu thay đổi (CR) không tính phí chỉ khi đã xác định IN_SCOPE (bảo hành/bảo trì);
  - CR tính phí chỉ được IN_PROGRESS sau khi APPROVED.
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
