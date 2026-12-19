# Module: Delivery — Dự án triển khai, Cổng khách hàng, Hỗ trợ (Projects · Customer Portal · Support)

Code: `Core/Projects`, `Core/Support`, `Infrastructure/Projects`, `Infrastructure/Support`, `Infrastructure/Delivery`, `Api/Controllers/Delivery`.
Migrations: `0800_Projects.sql` (schema `prj`), `0885_Project_Documents.sql` (tài liệu dự án), `0850_Support.sql` (schema `sup`), `0870_Sla_Holiday_Recalculation.sql` (tính lại SLA khi đổi ngày nghỉ lễ). Registration: `Modules/DeliveryModule.cs`.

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

## 3b. Tài liệu dự án (`ProjectDocumentService`, `prj.ProjectDocuments`)
- Tài liệu là tệp dự án (`core.Files`, entityType `PROJECT`, vẫn dùng chung lưu trữ, quét virus, chuỗi phiên bản `PreviousFileId`). `prj.ProjectDocuments` (khoá `FileId`) bổ sung: loại cố định `CONTRACT, APPENDIX, SURVEY, BRD, DESIGN, MEETING_MINUTES, TRAINING_MINUTES, SAMPLE_DATA, IMPORT_FILE, USER_GUIDE, ACCEPTANCE, HANDOVER, OTHER`, giai đoạn (`prj.ProjectPhases`), tiêu đề, `RootFileId` (phiên bản đầu của chuỗi) và `SharedAt/SharedBy`.
- Mức hiển thị: `INTERNAL` (chỉ đội dự án) / `CUSTOMER` (chia sẻ cho khách) = cờ `core.Files.IsCustomerVisible` mà API tải tệp bảo mật đã kiểm tra.
- API nhân viên (`projects.view` + quy tắc truy cập dự án: phạm vi ALL, PM hoặc thành viên; ngoài dự án → 403):
  - `GET /api/v1/projects/{id}/documents?phaseId=&docType=&unclassified=` — phiên bản mới nhất của mọi tệp dự án kèm loại/giai đoạn; tệp tải lên ngoài màn hình tài liệu (vd. dữ liệu khách gửi) hiện là "chưa phân loại" (`docType` null).
  - `POST /api/v1/projects/{id}/documents` (multipart `file, docType, phaseId?, title?, previousFileId?`) — tải lên (cần `projects.manage`, quét virus bởi FileService), luôn bắt đầu ở INTERNAL. Phiên bản mới (`previousFileId`) giữ loại/giai đoạn/tiêu đề; chỉ tự chia sẻ tiếp nếu bản trước đang chia sẻ và bản mới CLEAN.
  - `PUT /api/v1/projects/{id}/documents/{fileId}` `{ docType, phaseId?, title? }` — phân loại, áp dụng cho mọi phiên bản của tài liệu.
  - `POST /api/v1/projects/{id}/documents/{fileId}/share` `{ shared }` — chia sẻ/ngừng chia sẻ.
  - `GET /api/v1/projects/{id}/documents/{fileId}/versions` — lịch sử phiên bản.
  - Phân loại / chia sẻ: `projects.manage` hoặc chính PM của dự án; khác → 403. Audit `DOCUMENT_UPLOADED`, `DOCUMENT_CLASSIFIED`, `DOCUMENT_SHARED`, `DOCUMENT_UNSHARED` (entity `PROJECT`).
- Quy tắc: chỉ chia sẻ tệp có `ScanStatus = CLEAN` (PENDING/INFECTED/ERROR/SKIPPED → 422 `document_not_clean`; khi chưa cấu hình ClamAV mọi tệp là SKIPPED nên không chia sẻ được); phải phân loại trước khi chia sẻ (422 `document_unclassified`); tệp do khách tải lên luôn hiển thị với khách (422 `document_customer_upload` khi ngừng chia sẻ).
- Cổng khách: `GET /api/v1/portal/projects/{id}/documents` (`portal.access`) — chỉ tài liệu đã phân loại, đang chia sẻ, CLEAN, của dự án thuộc công ty mình (công ty khác → 404); mỗi tài liệu trả phiên bản mới nhất thoả điều kiện; không trả trạng thái quét hay tên nhân viên. Tải qua `GET /api/v1/files/{id}/download`.
- UI: tab "Tài liệu" của dự án (`components/delivery/ProjectDocumentsPanel.tsx`, thay tab tệp chung): thư mục giai đoạn → loại, lọc, tải lên kèm loại + giai đoạn, phiên bản mới, lịch sử, công tắc chia sẻ (tắt khi tệp chưa CLEAN). Cổng khách: tab "Tài liệu" (`PortalDocumentsPanel.tsx`).

## 4. Cổng khách hàng (`/api/v1/portal/*`)
- Chỉ tài khoản khách hàng (`sec.Users.CustomerId` có giá trị, quyền `portal.access`); nhân viên bị từ chối.
- Mọi truy vấn khoá theo `CustomerId` của người dùng — dữ liệu công ty khác trả 404.
- Không bao giờ trả: bình luận nội bộ, ghi chú nội bộ của task, task không hiển thị cho khách, thành viên OBSERVER, lịch sử ticket chi tiết.
- Dashboard: dự án, phê duyệt đang chờ, ticket đang mở / đang chờ khách, hợp đồng (hạn bảo hành/bảo trì), công nợ còn lại.
- Tiến độ từng dự án (`GET /portal/dashboard/projects`, `PortalProjectOverviewService`): giai đoạn hiện tại (giai đoạn đầu tiên theo thứ tự còn việc mở), số việc đang làm (IN_PROGRESS/IN_REVIEW) / đã xong / chờ khách / quá hạn — chỉ đếm việc hiển thị cho khách, không đếm việc tổng hợp (có việc con hiển thị). Mốc nghiệm thu sắp tới: phê duyệt UAT/ACCEPTANCE/HANDOVER đang chờ (trước) và task mốc (`IsMilestone`) hiển thị cho khách chưa xong (theo hạn); tối đa 20. Mỗi số liệu mở vào dự án. Bảng công việc trên cổng có cột "Người phụ trách" (chỉ tên hiển thị).
- Gửi dữ liệu: upload `POST /api/v1/files` (entityType `PROJECT`, quét virus bởi FileService; tệp INFECTED bị từ chối) → `POST /portal/projects/{id}/data-submissions`. Khách không xoá được tệp.
- Phiên bản & lịch sử dữ liệu (migration `0875_Data_Submission_History.sql`): mỗi lần gửi là một chuỗi phiên bản (`prj.DataSubmissions.VersionNo/RootSubmissionId/PreviousSubmissionId/SupersededById`). Khi đội triển khai yêu cầu bổ sung (`NEEDS_INFO`) hoặc từ chối (`REJECTED`, bắt buộc lý do), khách bấm **Gửi bản sửa** → `POST /portal/projects/{id}/data-submissions/{sid}/resubmit { fileId, title?, note? }` tạo phiên bản mới (VersionNo+1), phiên bản cũ đóng lại (chỉ xem, vẫn tải được). Quy tắc: chỉ phiên bản mới nhất (`data_submission_superseded`), không sửa dữ liệu đã chấp nhận VALID/PROCESSED (`data_submission_accepted`), chưa kiểm tra thì chưa gửi bản sửa (`data_submission_not_reviewed`), chỉ dữ liệu do người dùng cùng công ty gửi (khác → 404), tệp phải do khách tải lên dự án đó và khác tệp của các phiên bản trước. Kiểm tra (`POST /projects/{id}/data-submissions/{sid}/review`, quyền `projects.tasks.update` + quyền truy cập dự án) chỉ áp dụng cho phiên bản mới nhất, có `internalNote` chỉ nội bộ.
- Mọi thao tác (SUBMITTED, RESUBMITTED, REVIEWED kèm trạng thái từ → đến, ghi chú, người thực hiện, thời điểm) ghi vào `prj.DataSubmissionHistory` trong cùng transaction + audit (`SUBMIT_DATA`, `RESUBMIT_DATA`, `REVIEW_DATA`). `GET .../data-submissions/{sid}/history` (staff và portal) trả `{ rootSubmissionId, versions, history }`; portal không bao giờ nhận `internalNote`. Danh sách chỉ trả phiên bản mới nhất (`versionNo`, `versionCount`, `canResubmit`).
- Thông báo: (gửi/gửi bản sửa) PM + thành viên nội bộ dự án (+ người kiểm tra lần trước) nhận `PROJECT_DATA_SUBMITTED` / `PROJECT_DATA_RESUBMITTED`; kết quả kiểm tra gửi `PORTAL_DATA_REVIEWED` cho mọi người dùng portal đang hoạt động của công ty người gửi (liên kết `/portal/projects/{id}?tab=data`).
- Khách chỉ được đăng ký làm "dữ liệu gửi" những tệp do người dùng của chính công ty mình upload vào dự án đó qua cổng; mọi `fileId` khác (tệp nội bộ của nhân viên, kể cả tệp đã chia sẻ) trả 404 để không lộ sự tồn tại, và cờ `IsCustomerVisible` của tệp không bao giờ bị thay đổi.
- `CUSTOMER_ADMIN` có `portal.approve` (nghiệm thu); `CUSTOMER_USER` chỉ xem/bình luận/gửi dữ liệu/ticket.

## 4b. Cộng tác: đính kèm, @nhắc tên, trao đổi theo công việc (migration 0895)
- **Đính kèm trong trao đổi**: tệp gắn vào bình luận qua `POST /api/v1/files` với `entityType` `PROJECT_COMMENT` (dự án) hoặc `TICKET_COMMENT` (ticket), `entityId` = id bình luận (UI: tạo bình luận trước rồi tải tệp lên). Ảnh, video (mp4), tài liệu theo `FileTypePolicy`; quét virus bởi FileService và **tệp nhiễm mã độc bị từ chối** (422 `file_infected`, không lưu, audit `file.rejected_infected`).
  - Quyền theo bình luận cha: nhân viên theo quyền truy cập dự án (ALL / PM / thành viên — như `ProjectService.StaffAccessFilter`) hoặc `tickets.view`; khách chỉ với bình luận công khai thuộc dự án/ticket của công ty mình (bình luận của task ẩn với khách cũng bị ẩn) — ngoài phạm vi trả 404.
  - Chỉ **người viết bình luận** được đính kèm/xoá tệp của bình luận đó (403). `IsCustomerVisible` của tệp suy ra từ bình luận (bình luận nội bộ → không bao giờ hiển thị cho khách, bỏ qua cờ gửi lên).
  - Cơ chế chung trong `FileEntityDefinition`: `AuthorSql`, `CustomerVisibleSql`, `RejectInfected` (đăng ký trong `DeliveryModule`).
- **@nhắc tên**: `GET .../mentionable` trả danh sách người có thể nhắc. Dự án — nhân viên: PM + thành viên; khách: PM + thành viên không phải OBSERVER (đúng nhóm hiển thị trên cổng). Ticket — nhân viên: nhân viên có `tickets.view`; khách: người phụ trách + nhân viên đã trả lời công khai. `mentionUserIds` ngoài danh sách → 400 (khách không thể nhắc nhân viên bất kỳ). Người được nhắc nhận thông báo `PROJECT_MENTION` / `TICKET_MENTION`; tin nhắn của khách vẫn báo cho phần còn lại của đội dự án (`PROJECT_CUSTOMER_MESSAGE`). `sup.TicketComments.MentionUserIdsCsv` lưu người được nhắc.
- **Trao đổi theo công việc**: `GET/POST .../comments?taskId=` (nút "Trao đổi về công việc" ở bảng công việc — staff và cổng khách hàng, chỉ task hiển thị cho khách). Trả lời (`parentId`) phải thuộc cùng dự án và khách phải nhìn thấy được.
- **Bằng chứng ticket trên cổng**: khi tạo ticket khách đính kèm ảnh/video/log (`TICKET`), trang chi tiết ticket liệt kê tệp khách được xem và cho thêm tệp khi ticket chưa đóng.
- Audit: `COMMENT` (PROJECT/TICKET, kèm id bình luận, task, người được nhắc), `file.uploaded`, `file.rejected_infected`.
- UI: `components/delivery/CommentsPanel` (ô nhập có gợi ý @, chọn nhiều tệp), `ProjectDiscussion` / `TaskCommentsDrawer`, `TicketDiscussion` / `TicketEvidence`; i18n `collab.*`.
## 4c. Lịch họp & đào tạo dự án (migration `0880_Project_Meetings.sql`)
- Bảng `prj.ProjectMeetings` (loại `MEETING` | `TRAINING`, tiêu đề, nội dung, bắt đầu/kết thúc UTC, địa điểm và/hoặc link trực tuyến, trạng thái `SCHEDULED` → `DONE` | `CANCELLED`, `IsCustomerVisible`, biên bản, tệp biên bản, lý do hủy, audit, rowversion) và `prj.ProjectMeetingAttendees` (nhân sự `sec.Users` hoặc người liên hệ `crm.Contacts` của chính khách hàng của dự án, cờ `Attended` ghi khi hoàn thành).
- Xem: `projects.view` + quyền truy cập dự án (phạm vi ALL, PM hoặc thành viên — cùng quy tắc `ProjectService.StaffAccessFilter`). Tạo/sửa/hoàn thành/hủy: `projects.manage` hoặc chính PM của dự án (403 nếu không).
- Kiểm tra: kết thúc > bắt đầu; cần địa điểm hoặc link; link phải là URL http(s); nhân sự phải là nhân viên đang hoạt động; khách tham dự phải là liên hệ của khách hàng của dự án (400). Trùng lịch cùng loại + cùng tiêu đề + chồng giờ (chưa hủy) → 422 `meeting_duplicate`. Chỉ lịch `SCHEDULED` được sửa/hoàn thành/hủy (422 `meeting_not_scheduled`); sửa cần `rowVersion` (409 khi cũ). Dự án COMPLETED/CANCELLED không lên lịch mới.
- Hoàn thành: bắt buộc biên bản (đào tạo: nội dung đào tạo) — 400 nếu trống; chỉ sau giờ bắt đầu (422 `meeting_not_started`); đào tạo có khách tham dự phải gửi điểm danh `attendedContactIds`; tệp biên bản (tuỳ chọn) upload trước qua `POST /api/v1/files` với entityType `PROJECT_MEETING` (quyền tệp theo dự án; khách chỉ tải được khi lịch hiển thị cho khách và tệp `isCustomerVisible`). Hủy: bắt buộc lý do.
- Thông báo (`INotificationWriter`, trừ người thao tác): `PROJECT_MEETING_SCHEDULED` cho nhân sự được mời (tạo mới / được thêm khi sửa), `PROJECT_MEETING_RESCHEDULED` khi đổi giờ/địa điểm/link, `PROJECT_MEETING_CANCELLED` khi hủy hoặc bị bỏ khỏi danh sách. Sự kiện outbox `project.meeting_scheduled`, `project.meeting_completed` (entity PROJECT) — có trong danh mục trigger automation. Audit `CREATE/UPDATE/COMPLETE/CANCEL` trên `PROJECT_MEETING`.
- Cổng khách hàng: tab "Lịch họp & đào tạo" trên trang dự án (`GET /api/v1/portal/projects/{id}/meetings`, chỉ lịch `IsCustomerVisible`, biên bản khi DONE, không trả lý do hủy/cờ nội bộ/email nhân viên; dự án công ty khác → 404) và thẻ "Lịch họp & đào tạo sắp tới" trên trang chủ (`GET /api/v1/portal/meetings/upcoming`).
- Customer Success: tab "Lịch sử đào tạo" trên trang khách hàng (`GET /api/v1/customers/{id}/trainings`, `customers.view` + phạm vi dữ liệu khách hàng, ngoài phạm vi → 404): các buổi TRAINING đã DONE trên mọi dự án của khách, giảng viên, học viên và điểm danh.

## 5. Hỗ trợ khách hàng
- Ticket: BUG, BUSINESS_ERROR, SUPPORT, HOWTO, CHANGE_REQUEST, FEATURE_REQUEST, INTEGRATION, UPGRADE, MAINTENANCE.
- Khách khai báo mức ảnh hưởng; nhân viên đặt độ ưu tiên.
- SLA: chọn chính sách cụ thể nhất (hợp đồng > sản phẩm > gói hỗ trợ > dòng sản phẩm > loại ticket > độ ưu tiên; xem 5c). Thời hạn phản hồi/xử lý tính theo **giờ làm việc** T2–T6 08:00–17:30 giờ Việt Nam (`SlaCalculator`).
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
- `SlaScanWorker` (mỗi `Delivery:SlaScanIntervalMinutes`, mặc định 5 phút; tắt khi `Workers:Enabled=false`) phát cảnh báo/vượt cấp SLA và cảnh báo quá hạn thống nhất (xem 5b).

## 5b. Cải tiến SLA & nâng cấp (migration `0950_Support_Sla_Upgrades.sql`, `Support/SupportSlaService.cs`)
- **SLA theo gói bảo trì/hỗ trợ**: hợp đồng có `SupportPackage` (BASIC/STANDARD/PREMIUM), sửa trên trang hợp đồng (`PUT /contracts/{id}/support-package`, quyền `contracts.update` + phạm vi dữ liệu hợp đồng, audit `SUPPORT_PACKAGE`; hợp đồng CANCELLED/LIQUIDATED → 422 `contract_closed`). Chính sách SLA có thể gắn `SupportPackage`. Gói của ticket (`SupportPackageResolver`): hợp đồng của ticket nếu có gói, nếu không thì gói cao nhất trong các hợp đồng hiệu lực của khách (SIGNED/IN_PROGRESS/COMPLETED và còn bảo hành hoặc bảo trì, hoặc không khai báo hạn). Chính sách gắn gói chỉ áp dụng cho ticket có đúng gói đó; không có gói → quy tắc mặc định (chính sách không gắn gói). Gói được lưu lại trên ticket (`sup.Tickets.SupportPackage`) khi tạo và khi đổi độ ưu tiên/loại; đổi gói của hợp đồng không tính lại ticket đang mở.
- **Cảnh báo và vượt cấp**: ngưỡng `WarningPercent` của chính sách (10–99 %, tính theo phút làm việc với chính sách giờ hành chính) áp dụng cho cả phản hồi đầu tiên và xử lý. Đạt ngưỡng → thông báo `TICKET_SLA_WARNING` cho người phụ trách (chưa có người phụ trách → quản lý hỗ trợ), sự kiện `ticket.sla_warning`. Quá hạn → cờ vi phạm, `TICKET_SLA_BREACHED` cho người phụ trách, `TICKET_SLA_ESCALATED` cho **quản lý hỗ trợ** (vai trò mới `SUPPORT_MANAGER`; nếu chưa ai có vai trò này thì người có `sla.manage`), sự kiện `ticket.sla_breached` + `ticket.sla_escalated`. Mỗi (ticket, loại, mức, hạn) chỉ phát một lần: khoá idempotent là dòng `sup.TicketSlaAlerts` (unique), nên hạn tính lại sau đổi ưu tiên/tạm dừng/mở lại có thể cảnh báo lại. Dữ liệu cảnh báo cũ trong `TicketHistory` được chuyển sang khi migrate.
- **Hạn xử lý thống nhất với khách**: nhân viên (`tickets.manage`) đề xuất ngày (≥ hôm nay theo giờ Việt Nam, ≤ 1 năm) kèm lý do khách xem được; đề xuất đang chờ cũ bị thay thế (SUPERSEDED). Khách trả lời trên cổng (từ chối phải nêu lý do) hoặc nhân viên ghi nhận ý kiến khách đưa qua điện thoại/họp (bắt buộc tên người đại diện). Đồng ý → `sup.Tickets.AgreedDueDate`, hiển thị ở ticket, danh sách và cổng khách hàng. Mọi bước ghi `TicketHistory` + audit (`DUE_DATE_PROPOSED/ACCEPTED/DECLINED/WITHDRAWN`), thông báo cho khách (người tạo ticket, hoặc CUSTOMER_ADMIN) và cho người phụ trách. Quá ngày thống nhất mà ticket chưa xử lý xong → `TICKET_AGREED_DUE_OVERDUE` cho người phụ trách (hoặc quản lý hỗ trợ) và sự kiện `ticket.agreed_due_overdue`, một lần cho mỗi ngày thống nhất (`AgreedDueOverdueNotifiedFor`).
- **Chuyển ticket thành nâng cấp/thay đổi**: `POST /tickets/{id}/opportunity` tạo cơ hội bán nâng cấp qua `OpportunityService` (quyền `tickets.view` + `opportunities.create`, phạm vi dữ liệu khách hàng, người phụ trách mặc định là người phụ trách khách hàng, sự kiện `opportunity.created`); ticket IN_SCOPE không được bán (422 `ticket_in_scope`), mỗi ticket tối đa một cơ hội còn sống (422 `ticket_already_converted`). Chuyển thành CR dùng luồng cũ với `kind` = CHANGE hoặc UPGRADE_PROJECT (dự án nâng cấp). Liên kết hai chiều ở `sup.TicketConversions`: ticket hiển thị thẻ "Đã chuyển thành", cơ hội hiển thị "Ticket nguồn" (`GET /opportunities/{id}/source-tickets`), danh sách CR hiển thị ticket và loại.
- Vai trò `SUPPORT_MANAGER` (phạm vi ALL): tickets.\*, sla.manage, kb.manage, change_requests.manage, opportunities.view/create, xem khách hàng/hợp đồng/dự án.
- Giao diện: `frontend/src/pages/support/sla/*` (thẻ hạn thống nhất cho nhân viên và cổng, thẻ liên kết chuyển đổi, nút tạo cơ hội nâng cấp, gói hỗ trợ trên hợp đồng, trường gói trong chính sách SLA); i18n `supportSla`.
- Knowledge base: khách chỉ thấy bài `IsPublic=1` và `PUBLISHED`.

## 5c. Quản lý lỗi phát triển (Bug) & SLA theo sản phẩm (migration `1130_Support_Bugs_Sla_Product.sql`)
Mục đích: tách **lỗi thật của phần mềm** (bug, đội phát triển xử lý) khỏi **yêu cầu phát triển mới** (yêu cầu thay đổi / tính năng / nâng cấp) và cho đội hỗ trợ thấy tiến độ sửa lỗi ngay trên ticket.
- Dữ liệu: `sup.Bugs` (mã `BUG000001`, tiêu đề, mô tả, bước tái hiện, sản phẩm/phân hệ, phiên bản bị lỗi, phiên bản sửa, mức độ CRITICAL/HIGH/MEDIUM/LOW, người xử lý, bug gốc khi trùng, ghi chú xử lý, mốc FIXED/VERIFIED/CLOSED, `RowVersion`), `sup.BugTickets` (liên kết nhiều ticket ↔ bug), `sup.BugHistory`. `sup.TicketConversions.TargetType` thêm `BUG`.
- Luồng trạng thái (`Core/Support/BugCodes.cs` `BugWorkflow`): NEW → CONFIRMED → IN_PROGRESS → FIXED → VERIFIED → CLOSED; NEW/CONFIRMED → REJECTED (không phải lỗi) hoặc DUPLICATE (bắt buộc chọn bug gốc, không trỏ vào chính nó hay một bug trùng khác); IN_PROGRESS → CONFIRMED; FIXED/VERIFIED → IN_PROGRESS (kiểm thử không đạt); CLOSED → CONFIRMED, REJECTED/DUPLICATE → NEW (mở lại). FIXED bắt buộc phiên bản sửa; từ chối, kiểm thử không đạt và mở lại bắt buộc ghi chú (400). Bước nhảy sai → 422 `invalid_status_transition`.
- Chuyển ticket thành bug: `POST /tickets/{id}/bug` (quyền `bugs.manage` + `tickets.manage`) lấy tiêu đề, mô tả, sản phẩm, phiên bản từ ticket, mức độ mặc định = mức ảnh hưởng của ticket. Chỉ ticket lỗi (không phải CHANGE_REQUEST / FEATURE_REQUEST / UPGRADE → 422 `ticket_not_a_defect`, những loại này đi luồng yêu cầu thay đổi); ticket đã gắn một bug còn mở → 422 `ticket_already_linked`. Liên kết ticket với bug có sẵn: `POST /bugs/{id}/tickets {ticketId}` (bug đã CLOSED/REJECTED/DUPLICATE → 422 `bug_closed`), bỏ liên kết `DELETE /bugs/{id}/tickets/{ticketId}`. Mỗi lần chuyển / liên kết ghi `sup.TicketHistory` (trường `Bug`) và `sup.BugHistory`.
- Ticket hiển thị trạng thái bug: `GET /tickets/{id}/bugs` (quyền `tickets.view`) — thẻ "Bug liên quan" trên trang ticket (mã, trạng thái, phiên bản sửa).
- Bug chuyển sang **FIXED** hoặc **VERIFIED**: mọi ticket còn mở liên kết với bug nhận một bình luận nội bộ (phiên bản sửa, ghi chú) + dòng lịch sử, người xử lý ticket nhận thông báo `TICKET_BUG_FIXED`; sự kiện `bug.status_changed`. Ticket không tự đóng: nhân viên hỗ trợ vẫn xác nhận với khách theo luồng ticket.
- API: `GET /bugs?search&status&severity&productId&assigneeUserId&openOnly&page&pageSize`, `GET /bugs/{id}` (kèm ticket liên kết, lịch sử, `nextStatuses`), `POST /bugs`, `PUT /bugs/{id}` (rowVersion, 409 khi bị sửa đồng thời), `POST /bugs/{id}/status {status, note?, fixVersion?, duplicateOfBugId?}`, `POST /bugs/{id}/assign {assigneeUserId}` (nhân viên đang hoạt động; người được giao nhận thông báo). Chỉ nhân viên nội bộ: tài khoản cổng khách hàng → 403. Audit `CREATE`/`UPDATE`/`STATUS`/`ASSIGN`/`LINK_TICKET`/`UNLINK_TICKET` (entity `BUG`) và `CONVERT_BUG` (entity `TICKET`), sự kiện `bug.created`.
- Quyền: `bugs.view` (xem) và `bugs.manage` (tạo, sửa, giao, chuyển trạng thái, liên kết). Đủ quyền: ADMIN, SUPPORT, SUPPORT_MANAGER, PROJECT_MANAGER, DEVELOPER, TESTER; chỉ xem: CONSULTANT, EXECUTIVE.
- **SLA theo sản phẩm**: `sup.SlaPolicies.ProductId` (tùy chọn). Thứ tự ưu tiên khi chọn chính sách (trọng số): hợp đồng 32 > sản phẩm 16 > gói hỗ trợ 8 > dòng sản phẩm 4 > loại ticket 2; chính sách gắn sản phẩm chỉ áp dụng cho ticket của đúng sản phẩm đó. Cập nhật chính sách gửi kèm `rowVersion` (thiếu → 400, đã cũ → 409). Màn hình chính sách SLA có trường "Sản phẩm" (lọc theo dòng sản phẩm đã chọn), danh sách hiển thị tên sản phẩm.
- Giao diện: menu Hỗ trợ → "Quản lý lỗi (Bug)" (`/bugs`, `/bugs/:id`, `frontend/src/pages/support/bugs/*`), thẻ "Bug liên quan" + nút "Chuyển thành bug" / "Liên kết bug có sẵn" trên trang ticket, nhãn BUG trong thẻ "Đã chuyển thành"; i18n `supportX`.
- Kiểm thử: `tests/XFlow.Crm.Tests/Delivery/SupportBugTests.cs` (chuyển/liên kết/luồng trạng thái/thông báo ticket, quyền 403/404, trùng lặp, SLA theo sản phẩm so với hợp đồng), `frontend/src/pages/support/bugs/*.test.ts(x)`.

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

Tham số `section=projects|support` chỉ tính phần được yêu cầu (thiếu quyền của phần đó → 403; giá trị khác → 400) và thêm:
- `projects` (giao diện **Dashboard dự án**, `/dashboard/projects`, quyền `projects.view`): đang triển khai (KICKOFF…GO_LIVE), trễ hạn (chưa COMPLETED/WARRANTY/CANCELLED và quá ngày kết thúc dự kiến hoặc có việc quá hạn), tiến độ trung bình của dự án đang triển khai, hoàn thành đúng hạn (`ActualEndDate ≤ PlannedEndDate`) / tổng hoàn thành, tỷ lệ nghiệm thu đạt (APPROVED / (APPROVED+REJECTED) của phê duyệt UAT/ACCEPTANCE/HANDOVER), nghiệm thu đang chờ, dự án theo trạng thái / dòng sản phẩm, khối lượng việc mở theo người (việc lá, dự án chưa đóng).
- `support` (giao diện **Dashboard hỗ trợ**, `/dashboard/support`, quyền `tickets.view`): ticket mới / đang xử lý / quá hạn SLA (đã vi phạm hoặc quá hạn khi đồng hồ đang chạy), thời gian phản hồi đầu tiên và xử lý trung bình 30 ngày, CSAT 90 ngày (kèm số đánh giá), ticket mở theo dòng sản phẩm / loại / độ ưu tiên; `scopeAssigneeUserId` khi người xem chỉ thấy ticket được giao.
- Phạm vi: dự án theo `ProjectService.StaffAccessFilter` (ALL hoặc PM/thành viên); ticket theo ALL hoặc người được giao.
- Drill-down: mỗi số liệu mở danh sách đã lọc. Định nghĩa dùng chung trong `Projects/DeliveryFilters.cs` với bộ lọc danh sách: `GET /projects?bucket=ACTIVE|LATE|COMPLETED_ON_TIME`, `GET /tickets?statusGroup=PROCESSING|SLA_OVERDUE&productLine=` (giá trị lạ → 400). Trang danh sách đọc bộ lọc ban đầu từ query string.
- Dashboard điều hành có thêm nhóm `delivery { projectsInProgress, lateProjects, openTickets }` (cùng định nghĩa/phạm vi; trường null khi thiếu quyền, cả nhóm null khi không có quyền dự án lẫn ticket).

Báo cáo phân tích dự án / ticket (lọc, drill-down, xuất Excel/PDF) và chi phí thực tế của dự án (tab **Chi phí**, `prj.ProjectCostEntries`, quyền `projects.costs.view` / `projects.costs.manage`): xem [reports.md](reports.md).

## 8. Kiểm thử
`tests/XFlow.Crm.Tests/Delivery/SupportSlaUpgradeTests.cs` (gói SLA, cảnh báo/vượt cấp một lần, hạn thống nhất, chuyển thành cơ hội/CR), `tests/XFlow.Crm.Tests/Delivery/DeliveryTests.cs` (integration, SQL Server thật) và `Core/CoreLogicTests.cs` (CPM, lịch làm việc, SLA). Các kịch bản đã kiểm thử:
- tạo dự án idempotent; hợp đồng chưa ký không tạo dự án;
- Gantt và đường găng; chặn vòng phụ thuộc;
- cô lập dữ liệu giữa các khách hàng; bình luận nội bộ bị ẩn với khách;
- cổng nghiệm thu và quyền `portal.approve`; upload và review dữ liệu; khách không thể "gửi" tệp nội bộ của nhân viên (404) (`Security/SecurityReviewTests`, `DeliveryTests`);
- quyền tệp đính kèm dự án/ticket/liên hệ (`Security/FileAccessTests`);
- vòng đời ticket; SLA breach phát đúng một lần; quy tắc CR miễn phí/tính phí;
- hiển thị knowledge base; dashboard theo phạm vi dữ liệu;
- cộng tác (`Delivery/CollaborationTests`): tệp đính kèm bình luận theo quyền bình luận cha, tệp của bình luận nội bộ/task ẩn không lộ cho khách, chỉ người viết được đính kèm, tệp nhiễm mã độc bị từ chối; @nhắc tên giới hạn theo nhóm nhìn thấy được; trao đổi lọc theo task; bằng chứng ticket.
- lịch họp & đào tạo (`Delivery/ProjectMeetingTests.cs`): kiểm tra dữ liệu, quyền PM/thành viên/người ngoài, trùng lịch, rowversion, thông báo, hoàn thành cần biên bản + điểm danh, cổng khách (công ty khác 404, lịch nội bộ ẩn), lịch sử đào tạo theo phạm vi dữ liệu, quyền tệp biên bản.
- hiển thị knowledge base; dashboard theo phạm vi dữ liệu.
- `Delivery/ProjectTasksTests.cs`: người phê duyệt/phối hợp/checklist (validate, thông báo, lịch sử, quyền xem lịch sử), mẫu checklist (CRUD, quyền, validate), gợi ý nhân sự theo dòng sản phẩm, nhắc `project.task_overdue` theo mốc; frontend `pages/projects/ProjectTasks.test.tsx`.
- `DeliveryDashboardsTests`: tiến độ/mốc nghiệm thu trên cổng (cô lập khách hàng, việc ẩn không tính), KPI dashboard dự án/hỗ trợ khớp đúng danh sách drill-down, phạm vi PM/SUPPORT, quyền theo section, nhóm delivery của dashboard điều hành.

## 9. Bổ sung deliveryX (migrations `1140`–`1144`)

### 9.1 Dữ liệu cổng khách hàng
- `GET /api/v1/projects/{id}` gọi từ tài khoản khách (`portal/projects/{id}` dùng chung) **không trả** `email` và `allocationPercent` của thành viên đội dự án (chỉ họ tên, chức danh, vai trò). Nhân viên vẫn nhận đủ.

### 9.2 Thư mục tài liệu & quyền xem từng tài liệu (`1141_Project_Document_Folders_Access.sql`)
- `prj.ProjectDocumentFolders` (cây thư mục **tối đa 3 cấp**, `Depth` 1..3, tên duy nhất trong cùng thư mục cha), `prj.ProjectDocuments.FolderId`.
- API (`projects.view` + quyền truy cập dự án; tạo/sửa/xoá: `projects.manage` hoặc PM của dự án):
  - `GET|POST /api/v1/projects/{id}/document-folders`, `PUT|DELETE /api/v1/projects/{id}/document-folders/{folderId}` `{ name, parentId?, sortOrder? }`.
    Lỗi: 422 `folder_too_deep`, `folder_name_taken`, `folder_not_empty` (còn tài liệu hoặc thư mục con); không chuyển thư mục vào chính nó/con của nó.
  - Tải lên / phân loại nhận thêm `folderId` (multipart / `PUT documents/{fileId}`); phiên bản mới kế thừa thư mục; `GET documents?folderId=` lọc theo thư mục.
- Quyền xem từng tài liệu: `prj.ProjectDocumentAccess` (theo `RootFileId`, mỗi dòng là một **vai trò dự án** hoặc một **thành viên**).
  - `PUT /api/v1/projects/{id}/documents/{fileId}/access` `{ roles: [], userIds: [] }` — rỗng = mọi thành viên xem được (mặc định). Vai trò hợp lệ là vai trò dự án trừ `CUSTOMER`; người dùng phải là nhân viên thuộc dự án hoặc PM. Tài liệu phải được phân loại (422 `document_unclassified`). Audit `DOCUMENT_ACCESS_CHANGED`.
  - Thực thi tại `ProjectDocumentService.DocumentAccessFilter` cho danh sách, lịch sử phiên bản (404 khi không được xem) **và** tải tệp `/api/v1/files/{id}` + `/download` (`FileEntityDefinition.FileAccess` của PROJECT). Luôn xem được: `projects.manage`, PM, người được liệt kê, thành viên có vai trò được liệt kê. Khách hàng vẫn theo cờ chia sẻ `CUSTOMER` (không bị ảnh hưởng bởi danh sách này).
- UI: `components/delivery/ProjectDocumentFolders.tsx` (cây thư mục bên trái tab "Tài liệu", chọn thư mục để lọc cả thư mục con, tạo/sửa/xoá; hộp thoại "Phân quyền xem" với vai trò + thành viên; nhãn "Giới hạn").

### 9.3 Xác nhận của khách: chọn tài liệu + phiên bản, lịch sử, nhắc, gửi lại (`1142_Project_Approval_History.sql`)
- Khi tạo yêu cầu xác nhận, nhân viên chọn **tài liệu dự án có sẵn và đúng phiên bản** (chỉ phiên bản đã chia sẻ cho khách) hoặc tải tệp mới (tệp mới được chia sẻ cho khách ngay). Yêu cầu lưu `FileId` + `FileVersionNo`; danh sách phê duyệt (nhân viên và cổng) hiển thị `tên tệp · vN` (`fileName`, `fileVersionNo`).
- `prj.ProjectApprovalEvents`: `REQUESTED`, `REMINDED`, `APPROVED`, `REJECTED`, `CANCELLED`, `RE_REQUESTED` (người thực hiện, ghi chú, tệp + phiên bản, yêu cầu liên quan). `ProjectApprovals` thêm `PreviousApprovalId`, `ReminderCount`, `LastRemindedAt`.
- API:
  - `GET /api/v1/projects/{id}/approvals/{approvalId}/history` (`projects.view`) và `GET /api/v1/portal/projects/{id}/approvals/{approvalId}/history` (`portal.access`, chỉ dự án của công ty mình) — lịch sử của cả chuỗi gửi lại.
  - `POST .../approvals/{approvalId}/remind` `{ note? }` (`projects.manage`): chỉ yêu cầu đang PENDING, cách lần nhắc trước ≥ 1 giờ (422 `approval_reminded_recently`); thông báo `PORTAL_APPROVAL_REMINDER` cho người dùng `CUSTOMER_ADMIN` của khách; audit `REMIND_APPROVAL`.
  - `POST .../approvals/{approvalId}/re-request` `{ title?, content?, fileId? }` (`projects.manage`): chỉ yêu cầu REJECTED/CANCELLED (422 `approval_not_rerequestable`), mỗi yêu cầu gửi lại một lần (422 `approval_already_rerequested`); tạo yêu cầu mới liên kết `PreviousApprovalId`, trường bỏ trống lấy từ yêu cầu cũ.
  - Huỷ yêu cầu nay chạy trong transaction kèm sự kiện `CANCELLED` + audit `CANCEL_APPROVAL`.
- UI: `components/delivery/ApprovalExtras.tsx` (chọn tài liệu/phiên bản, lịch sử, nhắc, gửi lại), chèn vào `ApprovalsPanel`.

### 9.4 Nghiệm thu hợp đồng từ cổng khách
- Khi khách **duyệt** yêu cầu `ACCEPTANCE` của dự án gắn hợp đồng, `ContractAcceptance.RecordFromApprovalAsync` ghi biên bản nghiệm thu lên hợp đồng (cùng transaction): `AcceptedAt`, ngày nghiệm thu (giờ Việt Nam), người duyệt, người liên hệ khớp email, `AcceptanceApprovalId`, tệp + phiên bản; phát `contract.accepted`, audit `CONTRACT_ACCEPTED`, thông báo `CONTRACT_ACCEPTED` cho người phụ trách hợp đồng. Hợp đồng đã nghiệm thu thì không ghi lại. Chi tiết và ghi nhận thủ công: `docs/modules/sales.md` (Contract acceptance).

### 9.5 Ma trận kỹ năng (`1140_Skill_Catalog.sql`)
- `sec.SkillCatalog` (Code, Name, SkillGroup `BUSINESS|PRODUCT|TECHNICAL|SERVICE|MANAGEMENT|SALES|SUPPORT|OTHER`, ProductLine, IsActive, SortOrder) với 13 kỹ năng của đặc tả (HRM, TIMEKEEPING, PAYROLL, SOCIAL_INSURANCE, CONBASE, ESTIMATION, CONSTRUCTION, LANDCORE, CRM, DATABASE, API_INTEGRATION, INFRASTRUCTURE, TRAINING) và các mã hệ thống đang dùng (HRONLINE, XFLOW, PM, UAT, SALES_*, SUPPORT_*). Mã tự do cũ trong `EmployeeSkills` / checklist / công việc được đưa vào danh mục (nhóm OTHER) rồi thêm `FK_EmployeeSkills_Skill`.
- Quyền mới `skills.view` (EXECUTIVE, SALES_MANAGER, PRESALES, SUPPORT, MARKETING_MANAGER, PROJECT_MANAGER, ADMIN) và `skills.manage` (ADMIN, PROJECT_MANAGER).
- API: `GET /api/v1/skills/catalog?includeInactive=` (nhân viên có `skills.view`/`users.view`/`projects.view`/`projects.templates.manage`), `POST /api/v1/skills/catalog`, `PUT /api/v1/skills/catalog/{code}` (`skills.manage`; mã không đổi, ngừng dùng thay vì xoá), `GET /api/v1/skills/matrix?departmentId=&productLine=&skillCode=&skillGroup=&search=` (`skills.view`), `PUT /api/v1/skills/matrix/{userId}/{skillCode}` `{ level, yearsOfExperience?, note? }` (`skills.manage`; level 0 = bỏ kỹ năng; 422 `skill_inactive`, `not_staff`). `PUT /users/{id}/skills` từ chối mã không có trong danh mục (400).
- UI: `/system/skill-matrix` (`pages/system/SkillMatrixPage.tsx`): lưới người × kỹ năng, lọc phòng ban / dòng sản phẩm / nhóm / kỹ năng / tên, sửa cấp độ ngay trên ô; tab danh mục kỹ năng. Trang kỹ năng từng nhân viên chọn mã từ danh mục.

### 9.6 Tạo dự án từ Automation
Node `create_project` (xem `docs/AUTOMATION_GUIDE.md` §12) gọi cùng `ProjectService.CreateFromContractAsync` như `DeploymentReadyHandler` (vẫn là cơ chế mặc định).

### 9.7 Kiểm thử
`tests/XFlow.Crm.Tests/Delivery/DeliveryGapsTests.cs`, `tests/XFlow.Crm.Tests/Automation/CreateProjectActionTests.cs`; frontend `components/deliveryX/DeliveryX.test.tsx`, `lib/deliveryX.test.ts`.
