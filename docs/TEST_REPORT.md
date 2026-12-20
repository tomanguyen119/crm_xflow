# TEST REPORT — xFlow AI CRM

Ngày chạy: 18/12/2026 · Nhánh `claude/stoic-thompson-27tntv` · Môi trường: Linux container, .NET 8 SDK, SQL Server 2022 (Docker), Node 22, Chromium (Playwright).

## 1. Tổng hợp

| Bộ kiểm thử | Công cụ | Kết quả |
|---|---|---|
| Backend unit + integration (SQL Server thật, mỗi lớp test một database mới, chạy toàn bộ migration) | xUnit + FluentAssertions + WebApplicationFactory | **1013 / 1013 pass**, 0 skip, ~3.5 phút trên máy dùng chung (19/12/2026), SQL Server 2022. Cùng bộ test chạy trên **SQL Server 2014 SP3 Express thật** (12.0.6024, Windows runner, workflow *Windows Server package*): **1013 / 1013 pass**. Lần chạy đầu lỗi 1 test do Windows checkout đổi xuống dòng trong file `.sql` (đã cố định LF bằng `.gitattributes`), không phải do SQL Server 2014. HttpClient của test chờ tối đa 5 phút vì request đầu của mỗi lớp test phải chạy toàn bộ migration trên database mới |
| Build backend (`dotnet build --no-incremental`) | .NET 8 | **0 lỗi, 0 cảnh báo** |
| Frontend unit | Vitest | **491 / 491 pass** (71 file) |
| Frontend lint / type-check / build | ESLint (`--max-warnings=0`), `tsc -b`, Vite | **pass** |
| E2E trên hệ thống chạy thật (API + SQL Server + bản build frontend) | Playwright | **6 / 6 pass** (dữ liệu tự tạo qua API trong `global-setup`, chạy cả trong CI — mục 6) — 34 màn hình nhân viên (gồm trình tạo workflow, ngày nghỉ lễ, nhà cung cấp tin nhắn), Kanban 12 giai đoạn, Gantt dự án, cổng khách hàng |
| Gói cài Windows Server / IIS (`deploy/windows`, workflow *Windows Server package*) | GitHub Actions `windows-2022`, PowerShell 5.1, **SQL Server 2014 Express và SQL Server 2022 Express** (ma trận) | **pass trên cả hai**. Cài bằng `cai-dat.ps1` đúng như `DOC-TRUOC.txt` (gói `xflow-crm-iis-<ngày>-<commit>.zip`, cùng kiểu với gói website ConBase); nhật ký cài đặt có `DONE` và không chứa mật khẩu. `install.ps1` cài IIS, Hosting Bundle, URL Rewrite, ARR và tạo database. Đã kiểm: HTTPS, chuyển http→https, header bảo mật, đăng nhập và cookie Secure/HttpOnly qua ARR, **E2E 6/6 qua IIS**, sao lưu full/diff/log/file chạy bằng SYSTEM, khôi phục thử kèm DBCC CHECKDB, cập nhật tại chỗ (chạy lại `cai-dat.ps1`) giữ khoá và dữ liệu. Chưa thử trên máy Windows Server 2016 thật. |
| Kiểm tra thủ công có chủ đích trên hệ thống chạy thật | curl / Python | xem mục 4 |
| CI GitHub Actions (`.github/workflows/ci.yml`, Node 22) | GitHub | **3 / 3 job xanh** (backend, frontend, Docker image + compose) |

Cách chạy lại:

```bash
# trên máy có giới hạn inotify thấp (ví dụ container dùng chung), thêm DOTNET_USE_POLLING_FILE_WATCHER=1
cd backend && dotnet test                     # cần SQL Server: ConnectionStrings trong tests/…/CrmApiFactory (mặc định localhost:1433)
cd frontend && npm ci && npm run lint && npm test && npm run build
E2E_BASE_URL=http://localhost:4173 E2E_EMAIL=… E2E_PASSWORD=… E2E_PORTAL_EMAIL=… E2E_PORTAL_PASSWORD=… npm run e2e
```

## 2. Phạm vi kiểm thử backend theo module (số test case)

| Module | Test | Nội dung chính được kiểm chứng |
|---|---|---|
| Core (logic thuần) | 36 | Chuẩn hoá SĐT/email/MST/tên công ty; chấm điểm lead (8 tiêu chí, giải thích); tính báo giá (làm tròn VND từng dòng, chiết khấu tổng, chia đợt); ký HMAC + test vector; validator workflow (vòng lặp, https); CPM theo ngày làm việc; lịch làm việc; SLA theo giờ hành chính VN |
| Identity & bảo mật | 67 | Đăng nhập, khoá tài khoản, giới hạn tần suất, 2FA TOTP, refresh token xoay vòng/thu hồi; không cấp quyền vượt quyền mình có; phạm vi dữ liệu; tệp: phân quyền, quét virus, phiên bản, khách chỉ thấy tệp được chia sẻ; audit log |
| CRM | 34 | Tiếp nhận lead đa kênh, chống trùng (SĐT/email/MST/domain), phân công round-robin theo kỹ năng & tải; vòng đời lead; pipeline 12 giai đoạn, lý do thắng/thua |
| Sales | 67 | Báo giá → phê duyệt (ngưỡng) → hợp đồng → ký → lịch thanh toán → xác nhận; `contract.deployment_ready` phát **đúng một lần** khi đủ điều kiện; webhook ngân hàng HMAC, đối soát, giao dịch không khớp; PDF; **hoàn tiền**: hoàn một phần/toàn phần (REFUNDED), vượt số tiền 422 `refund_exceeds_payment`, validation, tách bạch người đề nghị/người duyệt 403 `separation_of_duties`, từ chối cần ghi chú, phạm vi OWN, đảo phân bổ đợt mới nhất trước, mất/khôi phục điều kiện triển khai (thông báo, không tạo dự án thứ hai), duyệt đồng thời |
| Integration hub | 51 | API key + HMAC, lệch giờ, IP allowlist, rate limit, idempotency, nhật ký; đồng bộ hai chiều chống vòng lặp; webhook callback có ký + retry |
| Automation & messaging | 93 | Outbox dispatcher (lease, retry backoff, FAILED sau 5 lần); engine (điều kiện, delay/resume, tạo task, phân công, thông báo, cập nhật trường whitelist, webhook ký + chống SSRF); chặn vòng lặp sự kiện; lịch nhắc gia hạn 90/60/30/7/0/−7 ngày; consent, huỷ đăng ký, giới hạn tần suất; SMTP thật với server giả lập |
| Marketing | 40 | Biên dịch rule phân khúc → SQL tham số hoá (từ chối injection); ngưỡng phê duyệt; gửi qua worker, bỏ qua do consent/huỷ đăng ký; chạy lại idempotent; redirect click chỉ tới link đã lưu; tự ghi lại link http(s) + chèn pixel mở (bỏ qua huỷ đăng ký/mailto/tel/tương đối); thống kê |
| Reporting | 7 | Dashboard/ báo cáo với tổng chính xác, theo phạm vi dữ liệu, xuất xlsx, phân quyền |
| Discovery | 24 | Nguồn chưa cấu hình → 422; robots.txt, giới hạn ngày/ngân sách, chống trùng với KH/lead; duyệt kết quả tạo lead |
| Delivery (dự án, cổng KH, hỗ trợ) | 12 (+4 CPM trong Core) | Tạo dự án từ hợp đồng idempotent; Gantt/đường găng; chặn vòng phụ thuộc; cô lập dữ liệu giữa khách hàng; bình luận nội bộ ẩn; cổng nghiệm thu + quyền `portal.approve`; upload/duyệt dữ liệu; vòng đời ticket; SLA breach phát một lần; CR miễn phí cần IN_SCOPE; KB; dashboard giao hàng; **tính lại SLA khi đổi ngày nghỉ lễ**: thêm lùi đúng một ngày làm việc, xoá kéo về, dời ngày, đổi tên không tính lại, hạn đã qua / 24/7 / WAITING_CUSTOMER không đổi, tiếp tục dùng số phút còn lại đã lưu, xếp hàng qua outbox theo lô đúng thứ tự |
| AI Agent Center | 38 | Vòng lặp tool với client giả lập; agent không đọc được dữ liệu ngoài phạm vi người dùng; quyền theo từng agent; hành động đề xuất chỉ chạy sau xác nhận có quyền; từ chối; vượt ngân sách token; giới hạn số vòng; xử lý `refusal`/`max_tokens`; ngân sách token tổ chức; cổng kiểm chứng (sửa một lần rồi giữ lại câu trả lời không có nguồn); SSE tiến trình, huỷ khi client ngắt |
| Hạ tầng | 4 | Fixture, problem+json, OpenAPI sinh được cho mọi controller |
| Rà soát bảo mật (`Security/`) | 113 | Chiếm tài khoản qua `users.manage`; lộ secret nhà cung cấp/SSRF (đổi endpoint, guard IP công khai, SMTP, không trả body); cổng khách hàng gửi tệp nội bộ; phạm vi dữ liệu báo giá, tệp liên hệ/dự án/ticket; chính sách địa chỉ IP (IPv4/IPv6 đặc biệt); `Network:PrivateAllowlist` (theo mục đích, host chính xác / CIDR, DNS trả IP nội bộ không khai báo vẫn bị chặn, loopback/link-local/metadata luôn bị chặn, 16 cấu hình nguy hiểm/sai bị từ chối khi khởi động, DISCOVERY bị từ chối) |
| Rà soát nghiệp vụ (`tests/…/Review`) | 51 | 17 test chứng minh lỗi R01–R11 (giữ nguyên) + test cho từng bản sửa: sẵn sàng triển khai, máy trạng thái CR, SLA tạm dừng/mở lại/đổi ưu tiên, ngày theo giờ VN, cơ hội (khoá, mở lại, xác suất, ký khi LOST), SĐT + migration, từ khoá chấm điểm, một hợp đồng/thương vụ, webhook ngân hàng đồng thời, consent theo địa chỉ, giới hạn tần suất theo người, ngày nghỉ lễ, mốc 0 ngày, đợt thanh toán > 0 |

## 3. Lỗi phát hiện và đã sửa trong quá trình kiểm thử

| Lỗi | Phát hiện bởi | Sửa |
|---|---|---|
| 3 test (nhắc gia hạn bảo trì, nhắc công nợ quá hạn, báo cáo công nợ) hỏng nếu chạy từ 17:00 đến 24:00 UTC: test lấy ngày theo UTC còn hệ thống tính hạn theo ngày Việt Nam (hệ thống đúng) | Chạy toàn bộ test lúc 00:30 giờ Việt Nam | Mọi test dùng `VietnamTime.Today(...)` thay cho `DateTime.UtcNow.Date` (23 chỗ) |
| Hoàn tiền thanh toán nhập ngoài (không có dòng phân bổ) không hiện ở cột `refundedAmount` của công nợ | Rà soát điểm mở | Phần đảo được ghi thành dòng phân bổ; test `Refund_of_an_imported_payment_without_allocation_rows...` |
| Ngày nghỉ sửa trực tiếp trong database chỉ được nhận sau 5 phút | Rà soát điểm mở | Phiên bản lịch = (số dòng, rowversion lớn nhất) của `core.PublicHolidays`; test `Rows_edited_directly_in_the_database...` |
| Cờ cũ `Messaging:AllowPrivateSmtpHosts` cho SMTP tới mọi địa chỉ (kể cả loopback/metadata) trên bản cài thật | Rà soát điểm mở | Chỉ còn hiệu lực ở Development/Testing, môi trường khác API từ chối khởi động; test `LegacySmtpSwitchTests` |
| Người đề nghị hoàn tiền tự từ chối được đề nghị của mình (ghi nhận như một quyết định duyệt) | Rà soát sau khi gộp hoàn tiền | Từ chối bởi chính người đề nghị → 403 `separation_of_duties`; thêm rút yêu cầu `cancel` (trạng thái `CANCELLED`, chỉ người đề nghị); nút trên giao diện; test `Requester_cannot_reject_but_can_cancel...`, `Refunds.test.tsx`, kiểm tra trên trình duyệt |
| Tự xác nhận thanh toán / tự duyệt báo giá, hợp đồng trả mã chung `forbidden` → giao diện không giải thích được lý do | Rà soát sau khi gộp hoàn tiền | Mã `separation_of_duties` thống nhất; test `Confirming_your_own_payment_is_refused...` |
| API instance khác dùng lịch nghỉ cũ tới 5 phút sau khi đổi ngày nghỉ | Rà soát SLA | Kiểm tra phiên bản `core.HolidayChanges` mỗi 15 giây; test `HolidayCalendarSyncTests` |
| Ngày nghỉ mới rơi vào công việc dự án đang mở mà quản lý dự án không được biết | Rà soát SLA | Thông báo `PROJECT_SCHEDULE_HOLIDAY` cho quản lý dự án đang chạy (không dời ngày); số dự án được báo hiện trong toast; test `A_new_holiday_inside_open_tasks...` |
| Nhãn của ô nhập không gắn với ô (htmlFor không được truyền) → trình đọc màn hình và `getByLabel` không tìm thấy ô; lỗi/gợi ý không gắn với ô | Kiểm thử luồng hoàn tiền trên trình duyệt | `Field` tự gắn nhãn (`aria-labelledby`), lỗi/gợi ý (`aria-describedby`), `aria-invalid` cho ô duy nhất bên trong; test `form.test.tsx` |
| Loại thông báo mất điều kiện triển khai ở giao diện khác backend (`DEPLOYMENT_CONDITION_LOST` vs `CONTRACT_/PROJECT_DEPLOYMENT_CONDITION_LOST`) | Đối chiếu hợp đồng API khi gộp | Giao diện dùng đúng 3 loại của backend; dịch mã `payment_not_refundable` |
| Outbox dispatcher / workflow / chiến dịch / đồng bộ website lỗi "You can only specify the READPAST lock in the READ COMMITTED…" khi kết nối lấy từ pool vẫn giữ mức cô lập SERIALIZABLE của giao dịch trước (tạo dự án từ hợp đồng) | Test hoàn tiền (khôi phục điều kiện triển khai) | Bốn truy vấn nhận việc `READPAST` đặt `SET TRANSACTION ISOLATION LEVEL READ COMMITTED` trước khi khoá |
| [Giao diện] Trình tạo workflow trắng trang (sự kiện kích hoạt là object); dashboard điều hành/kinh doanh hiện tên trường API thô; hộp chuyển đổi lead mất kết quả và cho chuyển đổi lại; trang kết quả discovery luôn lỗi (trạng thái PENDING không tồn tại); không tạo được tài khoản cổng khách hàng; ô chọn nhân viên lẫn người dùng cổng khách hàng; lỗi trường của form cơ hội bị nuốt; nút xác nhận thanh toán hiện cho chính người ghi nhận; nhóm menu rỗng; lỗi nghiệp vụ hiện tiếng Anh; mã thô trên màn hình; trang cài đặt nhà cung cấp gửi sai định dạng | Rà soát giao diện trên hệ thống thật theo 7 vai trò | Sửa từng lỗi + error boundary toàn ứng dụng; 94 mã lỗi được dịch; smoke E2E thêm các màn hình liên quan; 45 test frontend mới |
| AI: bấm Dừng rồi hỏi lại ngay có thể nhận 409 (khoá lượt chưa kịp nhả); huỷ giữa chừng đôi khi ghi ERROR thay vì CANCELLED (huỷ lộ ra dưới dạng SqlException/IOException) | CI trên GitHub (test chập chờn) | Lượt mới chờ khoá tối đa 3 giây; mọi ngoại lệ khi yêu cầu đã bị huỷ được xử lý là huỷ; test lặp 10 lần ổn định |
| Sắp xếp lead/khách hàng theo "Mã" trả lỗi 500 (cột `Id` lặp trong ORDER BY với cột phụ) | Rà soát giao diện trên hệ thống thật | Sắp xếp theo cột `Code`; test `Leads_and_customers_sort_by_code_in_both_directions` |
| Lỗi nghiệp vụ trả `Content-Type: application/json` thay vì `application/problem+json` như tài liệu | Rà soát khi thêm SSE cho AI | Bộ xử lý lỗi ghi `application/problem+json`; test `Business_errors_are_rfc7807_problem_json` |
| Token của node workflow `ai_generate` không được ghi lại nên vượt ngân sách AI toàn tổ chức | Rà soát ngân sách token tổ chức | Bảng `ai.UsageLedger` (migration `0920`), node kiểm tra ngân sách trước khi gọi; test `AiUsageLedgerTests` |
| Endpoint danh sách bỏ qua `?page=` (luôn trả trang 1) và bỏ qua `pageSize` khi có `page`, vì MVC dùng tên tham số `page` làm tiền tố bind | Rà soát khi thêm lọc hành động AI; tái hiện trên `/api/v1/leads` | Quy ước bind chung `PageRequestBindingConvention` + test hồi quy `PagingBindingTests` |
| CI frontend lỗi trên Node 20 (`undici`/`jsdom` cần Node ≥ 22) | Lần chạy CI đầu tiên trên GitHub | CI và image web dùng Node 22; `engines.node >= 22` trong `package.json` |
| Đường găng tính theo ngày lịch → công việc nối qua cuối tuần bị coi là có float, chỉ 3/15 việc hiển thị trên đường găng | Chạy thật + ảnh chụp Gantt | CPM tính theo ngày làm việc; thêm 4 unit test |
| Swagger trả 500 do trùng tên kiểu `TemplateInput` giữa hai module | Sinh API_DOCUMENTATION từ hệ thống chạy thật | Schema id dùng tên đầy đủ; thêm test OpenAPI |
| Dữ liệu dạng dictionary (Dapper) trả về PascalCase, lệch hợp đồng camelCase | Integration test Delivery | `DictionaryKeyPolicy = CamelCase` toàn cục |
| ADMIN thiếu quyền `portal.*` mới → test quản trị người dùng 403 | Chạy toàn bộ test sau khi gộp | Bổ sung ánh xạ quyền trong migration |
| E2E điều hướng trước khi đăng nhập xong | E2E trên hệ thống thật | Helper chờ phiên đăng nhập |
| Tool `stale opportunities` của AI agent sai điều kiện | Test smoke từng tool trên dữ liệu thật | Sửa truy vấn (agent 9) |
| **[Bảo mật – CAO]** Người có `users.manage` (không phải ADMIN) đặt lại mật khẩu/2FA, đổi email, khoá, xoá hoặc gỡ vai trò của tài khoản có nhiều quyền hơn (ví dụ ADMIN) → chiếm tài khoản quản trị | Rà soát bảo mật đối kháng (test chứng minh) | Mọi thao tác quản trị lên người dùng khác yêu cầu quyền của người bị tác động là tập con quyền của người thao tác, ngược lại 403 `target_has_more_permissions`; test `Users_manage_cannot_*` |
| **[Bảo mật – CAO]** `messaging.manage` đổi `apiUrl` Zalo/SMS (hoặc host SMTP) trong khi secret đã lưu vẫn giữ, rồi bấm "gửi thử" → CRM gửi access token tới máy chủ của kẻ tấn công; đồng thời là SSRF có đọc lại body phản hồi | Rà soát bảo mật đối kháng (test chứng minh) | Đổi endpoint cần `settings.manage` (403 `endpoint_change_forbidden`) và xoá secret nếu không nhập lại; audit `provider.endpoint_changed`; client Zalo/SMS/AI/callback đồng bộ dùng guard IP công khai lúc kết nối; SMTP chỉ tới IP công khai trừ khi bật `Messaging:AllowPrivateSmtpHosts`; kết quả gửi thử không trả body; test `ProviderSettingsSecurityTests`, `ProviderSecretExfiltrationTests` |
| **[Bảo mật – CAO]** Khách hàng "gửi dữ liệu" bằng `fileId` của tệp nội bộ do nhân viên upload → hệ thống bật `IsCustomerVisible` và khách tải được tài liệu nội bộ (giá vốn, biên lợi nhuận) | Rà soát bảo mật đối kháng (test chứng minh) | Chỉ chấp nhận tệp do người dùng cùng công ty upload vào đúng dự án qua cổng, còn lại 404; không bao giờ đổi cờ hiển thị; phê duyệt chỉ tham chiếu tệp của dự án đã chia sẻ; test `Portal_data_submission_*`, `DeliveryTests` |
| **[Bảo mật – TRUNG BÌNH]** Tạo báo giá không kiểm tra phạm vi dữ liệu khách hàng → nhân viên OWN đọc được thông tin khách của người khác qua báo giá/PDF | Rà soát bảo mật đối kháng (test chứng minh) | Kiểm tra khách hàng (404) và cơ hội (400) theo phạm vi người dùng khi tạo/sửa báo giá; test `Quotation_create_must_respect_customer_data_scope`, `Quotation_relations_must_be_in_the_callers_data_scope` |
| **[Bảo mật – TRUNG BÌNH]** Tệp đính kèm liên hệ (CONTACT) không áp phạm vi dữ liệu → nhân viên khác tải được CMND/số tài khoản của liên hệ không thuộc mình | Rà soát bảo mật đối kháng (test chứng minh) | Phạm vi theo người phụ trách khách hàng của liên hệ (như ContactService); rà soát toàn bộ `FileEntityDefinition`; test `Contact_files_*` |
| **[Bảo mật – TRUNG BÌNH]** Tệp dự án chỉ lọc theo `ProjectManagerId` + phạm vi phòng ban → PM cùng phòng không phải thành viên vẫn tải được tệp dự án | Rà soát bảo mật đối kháng (test chứng minh) | Tệp dự án theo đúng quy tắc truy cập dự án (ALL/PM/thành viên) qua `FileEntityDefinition.StaffAccess`; tệp ticket theo quyền xem ticket; test `Project_files_*`, `FileAccessTests` |
| **[Bảo mật – THẤP]** Nhập sai mã TOTP/mật khẩu ở `2fa/disable`, `2fa/enable`, `change-password` không bị tính vào khoá tài khoản → phiên bị đánh cắp có thể dò mã 2FA không giới hạn | Rà soát bảo mật | Tính vào cùng bộ đếm khoá với đăng nhập, khoá thì thu hồi mọi phiên, 422 `account_locked`, áp giới hạn tần suất theo IP; test `SessionVerificationLockoutTests` |
| **[Bảo mật – THẤP]** Bộ lọc SSRF coi địa chỉ IPv6 nhúng IPv4 nội bộ (NAT64 `64:ff9b::7f00:1`, 6to4 `2002:7f00:1::`, IPv4-compatible `::127.0.0.1`, Teredo) và một số dải đặc biệt là công khai; hai bản cài đặt trùng lặp | Rà soát bảo mật | Một chính sách dùng chung `Core.Security.NetworkAddressPolicy` + guard lúc kết nối `PublicNetworkGuard`; test `NetworkAddressPolicyTests` |
| **[Bảo mật – THẤP]** `GET /payments/bank-transactions` trả mọi giao dịch ngân hàng (kể cả chưa khớp) cho mọi người có `payments.view`, kể cả nhân viên phạm vi OWN | Rà soát bảo mật | Người có phạm vi ALL thấy tất cả; người khác chỉ thấy giao dịch gắn hợp đồng trong phạm vi; áp dụng cho cả match/ignore (404); test `BankWebhookTests` |
| Tạo dự án từ hợp đồng (API `from-contract` và tạo tay có `contractId`) không kiểm tra hợp đồng đã sẵn sàng triển khai; chuyển hợp đồng sang IN_PROGRESS không phát sự kiện, không ghi audit (R01, R02) | Rà soát nghiệp vụ (test R01/R02) | Mọi đường tạo dự án kiểm tra `ContractDeployment.CheckReadinessAsync` → 422 `deployment_not_ready`; SIGNED→IN_PROGRESS qua `MarkInProgressAsync` (audit + `contract.status_changed`); test `ReviewFixesDeliveryTests` |
| Change request đổi trạng thái tuỳ ý, tự chuyển tính phí → miễn phí không cần duyệt (R03) | Rà soát nghiệp vụ (test R03) | Máy trạng thái `ChangeRequestWorkflow`, quyền `change_requests.approve` (migration `0860`), lý do bắt buộc, khoá tính phí sau khi duyệt, CR tính phí cần báo giá đã duyệt; sự kiện + audit |
| SLA: tiếp tục sau WAITING_CUSTOMER / mở lại ticket cộng sai thời gian (lẫn giờ hành chính và 24/7, tính cả thời gian đã giải quyết); đổi độ ưu tiên không xoá cờ vi phạm (R04) | Rà soát nghiệp vụ (test R04) | Hạn mới = lúc tiếp tục + thời gian còn lại theo đồng hồ của chính sách; reset cờ vi phạm khi hạn mới chưa qua; quét SLA chống trùng theo từng hạn; test `ReviewFixesSlaTests` |
| Hợp đồng đã gia hạn vẫn nhận nhắc hết hạn bảo trì (R05) | Rà soát nghiệp vụ (test R05) | Bộ quét bỏ qua hợp đồng có hợp đồng RENEWAL đang hiệu lực |
| Nhiều chỗ lấy "hôm nay" theo UTC (quá hạn, hạn mức SMS/ngày, báo cáo, Gantt…) → sai ngày từ 00:00–07:00 giờ VN (R06) | Rà soát nghiệp vụ (test R06) | Helper `VietnamTime` trong Core, dùng ở mọi nơi (SQL `VietnamTime.SqlToday`); riêng ngân sách token AI giữ theo ngày UTC như tài liệu |
| Công nợ (`vReceivables`) gồm cả hợp đồng nháp/đã huỷ (R07) | Rà soát nghiệp vụ (test R07) | Migration `0310`: chỉ hợp đồng đã ký trở đi, thêm `ContractStatus`, quá hạn theo ngày VN |
| Nhiều yêu cầu "thắng" đồng thời làm cơ hội đóng nhiều lần, phát `opportunity.won` nhiều lần (R08) | Rà soát nghiệp vụ (test R08) | Khoá UPDLOCK dòng cơ hội trước khi đọc giai đoạn; yêu cầu sau nhận 422 `stage_unchanged` |
| Mở lại cơ hội đã đóng không cần quyền/lý do, kể cả khi đã có hợp đồng; sửa được xác suất của cơ hội đã đóng; ký hợp đồng khi cơ hội LOST (P2) | Truy vết luồng nghiệp vụ | Quyền `opportunities.reopen` (migration `0210`) + lý do; 422 `opportunity_has_contract`, `probability_locked`, `opportunity_lost` |
| SĐT dạng `+84 0912…`, `+84 (0) 912…`, `0084 0912…`, `84 0912…` chuẩn hoá sai → không phát hiện lead trùng, không gửi được SMS (R09) | Rà soát nghiệp vụ (test R09) | Sửa `ContactNormalizer` và `RecipientNormalizer`; migration `0220` + `0710` chuẩn hoá lại dữ liệu đã lưu |
| Chấm điểm lead khớp từ khoá theo chuỗi con ("ai" trong "lại", "hai") (R10) | Rà soát nghiệp vụ (test R10) | So khớp theo ranh giới từ cho nhu cầu, ngành, chức danh, ngân sách |
| Tạo phiên bản báo giá mới sau khi đã có hợp đồng → một thương vụ có hai hợp đồng hiệu lực (R11) | Rà soát nghiệp vụ (test R11) | 422 `quotation_already_contracted` khi tạo phiên bản mới / tạo hợp đồng nếu cả nhóm báo giá đã có hợp đồng chưa huỷ |
| Webhook ngân hàng bỏ qua khoản chờ xác nhận (gây trả thừa), khoá lịch thanh toán trước hợp đồng (ngược thứ tự → deadlock), deadlock trả 500 (P1) | Truy vết luồng nghiệp vụ | Tính cả PENDING_CONFIRMATION (để UNMATCHED kèm lý do), khoá hợp đồng → lịch, READ COMMITTED, thử lại 3 lần khi deadlock; test chạy đồng thời |
| Gửi marketing tin cờ `marketingConsent` trong ngữ cảnh workflow thay vì consent của chính địa chỉ nhận; giới hạn tần suất tính theo từng địa chỉ chứ không theo người (P3, P4) | Truy vết luồng nghiệp vụ | Consent tra theo lead/liên hệ có địa chỉ nhận; giới hạn tuần tính trên mọi email/SĐT của người đó, mọi kênh; huỷ đăng ký vẫn theo từng kênh |
| Không có ngày nghỉ lễ: SLA và lịch dự án coi ngày lễ là ngày làm việc (P5) | Truy vết luồng nghiệp vụ | Bảng `core.PublicHolidays` (migration `0110`) + API `settings/holidays` (`settings.manage`), dùng cho SLA và lịch dự án; không mã cứng ngày nào |
| Đường găng tính mốc (milestone) là 1 ngày làm việc → đẩy lùi việc sau mốc và ngày kết thúc (P6) | Truy vết luồng nghiệp vụ | Mốc có thời lượng 0; mốc cuối quyết định ngày kết thúc dự án |
| Chia đợt thanh toán theo % có thể sinh đợt 0 đ (tổng nhỏ) → đợt điều kiện triển khai không bao giờ thanh toán được (P7) | Truy vết luồng nghiệp vụ | 422 `installment_amount_not_positive` khi có đợt ≤ 0 |

## 4. Kiểm tra trên hệ thống chạy thật (API + SQL Server + giao diện)

- **Đợt rà soát lại (19/12/2026):**
  - Các migration 1110–1170 chạy trên database đã có dữ liệu mà không lỗi; kết quả là 157 bảng và 625 endpoint.
  - E2E đạt 6/6.
  - Duyệt 24 màn hình nhân viên mới hoặc đã sửa và 3 màn hình cổng khách hàng: không có lỗi console, không có API lỗi.
  - Các màn hình đã duyệt gồm dashboard có bộ lọc/xuất file, bug, ma trận kỹ năng, phụ lục, webhook, cấu hình thanh toán/automation, menu deep-link, Zalo thông báo tự động, nhà cung cấp SMS, nguồn tri thức AI, tài liệu dự án và địa chỉ khách hàng.
  - Đăng nhập bằng refresh-token cookie hoạt động.

- **Nâng cấp database:** migration chạy trên database đã có dữ liệu. Các migration 0600 và 0900 được thêm sau vẫn áp dụng đúng; kết quả là 77 bảng.
- **Website gửi lead có chữ ký HMAC** (`/api/integration/v1/demo-requests`):
  - Tạo lead LD0000001 với điểm 64/WARM.
  - Gửi lại cùng Idempotency-Key trả về đúng kết quả cũ, có `idempotentReplay: true`, và không tạo lead mới.
  - Chữ ký sai bị từ chối 401.
  - Cùng người, Idempotency-Key mới: lead được đánh dấu trùng.
- **Phân khúc marketing:** preview trên dữ liệu thật trả 1 bản ghi khớp. Có 0 người đủ điều kiện nhận email, vì lead từ website chưa đồng ý nhận tin.
- **AI agent khi chưa có API key:** API trả 422 `ai_not_configured`, giao diện báo "Chưa cấu hình nhà cung cấp AI", và agent không tự bịa câu trả lời.
- **Cổng khách hàng:** khách chỉ thấy dự án của công ty mình và phê duyệt đang chờ.

## 5. Chưa được kiểm chứng với dịch vụ thật (không có mạng/khoá trong môi trường build)

| Hạng mục | Đã kiểm thử bằng | Việc cần làm khi triển khai |
|---|---|---|
| Gửi email SMTP | Server SMTP giả lập trong tiến trình (MailKit thật) | Cấu hình SMTP, gửi thử từ màn hình Providers |
| Zalo ZNS, SMS eSMS.vn | Stub HTTP theo tài liệu nhà cung cấp | Nhập key, gửi thử template đã duyệt |
| Anthropic API (AI Agent, node `ai_generate`) | Client giả lập kịch bản (tool_use → text, refusal, max_tokens) | Nhập API key trong cài đặt `ai`, hỏi thử từng agent |
| Google Places (Discovery) | Stub HTTP | Nhập key, chạy chiến dịch nhỏ, theo dõi chi phí |
| SendGrid / Amazon SES / Mailgun, webhook bounce | Stub HTTP; chữ ký webhook kiểm bằng test vector chính thức | Nhập key, xác thực tên miền gửi (DNS), cấu hình webhook sự kiện |
| Zalo OA OAuth, đồng bộ mẫu ZNS, webhook Zalo, callback eSMS | Stub HTTP | Tạo ứng dụng Zalo, kết nối OA, đồng bộ mẫu, đăng ký webhook |
| Google CSE / Bing / Brave, API tra cứu doanh nghiệp (Discovery) | Stub HTTP | Nhập key, kiểm tra kết nối, đặt hạn mức ngày |
| Quét virus ClamAV | Bộ quét giả lập trả CLEAN/INFECTED | Bật ClamAV (`Storage:ClamAv`), upload tệp EICAR để kiểm tra |
| Ký hợp đồng điện tử, webhook ngân hàng thật | Webhook HMAC giả lập | Kết nối nhà cung cấp, đối chiếu định dạng payload |
| Docker image | Image API và web được build trên GitHub Actions (job `Docker images & compose` xanh); chưa chạy trên máy triển khai thật | `docker compose build && docker compose up` trên máy triển khai |

## 6. Vận hành: E2E trong CI, backup, monitoring (gói opsdocs)

- **E2E Playwright trong CI** (job `e2e` trong `.github/workflows/ci.yml`): SQL Server service, API bản publish (bootstrap admin, worker bật), bản build frontend chạy bằng `vite preview`. `e2e/global-setup.ts` tự tạo dữ liệu kiểm thử **qua API thật** (khách hàng, dự án + công việc có ngày, tài khoản cổng khách hàng, chiến dịch discovery), không chèn SQL và không phụ thuộc dữ liệu có sẵn. Thất bại → tải lên `playwright-report`, `test-results`, log API. Chạy cục bộ với cùng cấu hình: **6 / 6 pass**.
- **Backup** (`deploy/backups`, service `backup` trong docker-compose): chạy thật trong container SQL Server 2022 trên database có dữ liệu: full → log → diff → log → CHECKDB thành công, `RESTORE VERIFYONLY` + checksum sha256 từng tệp; `backup-health.sh` ok; `restore-test.sh` khôi phục chuỗi full + diff + log vào database tạm, CHECKDB sạch, số dòng 10 bảng chính khớp; khôi phục theo thời điểm (`restore.sh --stopat`) đúng; scheduler tự chạy full + log theo lịch; đồng bộ off-site (`offsite-sync.sh`, rclone) chép `.bak/.trn` và **không** chép script/cấu hình rclone.
- **Monitoring** (`TelemetryTests`, 4 test): `/metrics` (cổng riêng + scrape token) xuất chỉ số tuỳ biến `crm_outbox_events_total{result="processed"}` sau khi tạo lead và chạy dispatcher, cùng chỉ số HTTP server; thiếu/sai token hoặc dùng JWT nhân viên → 401; không cấu hình exporter → không đăng ký MeterProvider (no-op); bật Prometheus mà không có cổng riêng hoặc token → lỗi khi khởi động. Kiểm tra trên API chạy thật: cổng 9464 trả 45 dòng `crm_*`, `/metrics` trên cổng ứng dụng → 404.

## 7. Hiệu năng (k6)

Kịch bản `tools/perf/crm-perf.js` (chạy `tools/perf/run.sh`, hoặc workflow thủ công **Performance (k6)** `.github/workflows/perf.yml`). Script tự đăng ký một ứng dụng tích hợp `perf-<thời điểm>` qua API, tạo trước N lead qua API tích hợp, và vô hiệu hoá ứng dụng khi kết thúc — không chèn SQL.

| Kịch bản | Nội dung | Ngưỡng p95 |
|---|---|---|
| `lead_intake` | `POST /api/integration/v1/leads` có API key + HMAC + Idempotency-Key, mỗi lần một người liên hệ khác | 800 ms |
| `lists` | danh sách lead / cơ hội / dự án / khách hàng (trang 1, 20 dòng) | 500 ms |
| `dashboards` | dashboard điều hành, sales, marketing, delivery; phân tích dự án, ticket | 1 500 ms |
| `report_export` | xuất báo cáo xlsx | 2 500 ms |

**Môi trường đo (19/12/2026):** API bản Release chạy trực tiếp (Kestrel, worker bật, Prometheus bật), SQL Server 2022 trong Docker cùng máy, k6 2.4 trong Docker (host network). Máy 4 vCPU / 15 GB **dùng chung với nhiều tiến trình build/test khác** (load average 10–17, RAM gần đầy trong lúc đo) — số liệu dưới đây là **cận dưới**, chỉ dùng để so sánh tương đối; cần đo lại trên máy staging riêng trước go-live.

Lần đo chính: `PERF_VUS=5`, `PERF_INTAKE_VUS=3`, `PERF_DURATION=60s`, 200 lead tạo trước, các kịch bản chạy đồng thời:

| Kịch bản | Request | RPS | p50 ms | p95 ms | p99 ms | Lỗi |
|---|---|---|---|---|---|---|
| lead_intake | 204 | 3.4 | 850 | 1 308 | 2 977 | 0% |
| lists | 3 255 | 54.3 | 31 | 345 | 513 | 0% |
| dashboards | 1 537 | 25.6 | 49 | 809 | 1 538 | 0% |
| report_export | 3 747 | 62.5 | 21 | 175 | 273 | 0% |

Đo tách riêng (30 s): lead_intake 1 VU — 6.2 rps, p50 153 / p95 337 ms; chỉ các kịch bản đọc 5 VU — lists 60 rps p95 351 ms, dashboards 31 rps p95 726 ms, export 60 rps p95 167 ms; 0% lỗi. Lần đo sớm hơn khi máy ít tải (2 VU, 15 s): intake p95 214 ms (15 rps), lists p95 38 ms, dashboards p95 48 ms, export p95 39 ms.

Nhận xét:

- Không có lỗi HTTP ở mọi mức tải đã thử; các kịch bản đọc đạt ngưỡng.
- `lead_intake` vượt ngưỡng 800 ms khi chạy song song với tải đọc. Nguyên nhân chính: tiếp nhận lead được **tuần tự hoá có chủ đích** bằng `sp_getapplock` (khoá toàn cục `crm:lead-intake`, cộng khoá `crm:lead-assignment` cho phân công vòng tròn — chống tạo trùng khi cùng một người gửi từ nhiều website cùng lúc), nên thông lượng tối đa bị giới hạn bởi thời gian một giao dịch tiếp nhận (chống trùng, chấm điểm, phân công, outbox); thêm VU chỉ làm tăng thời gian chờ khoá. Website gửi lead với tần suất thấp (form người dùng), nên mức vài lead/giây là đủ; nếu cần cao hơn, có thể thu hẹp khoá theo khoá chống trùng (SĐT/email chuẩn hoá) thay vì khoá toàn cục.
- Hàng đợi outbox (`crm_outbox_backlog`) tăng tới ~300 sự kiện trong lúc đo rồi được worker xử lý dần — theo dõi chỉ số này trên production (cảnh báo gợi ý trong DEPLOYMENT_GUIDE §8).
