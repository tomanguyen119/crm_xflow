# PROJECT PROGRESS — xFlow AI CRM

Cập nhật: 18/12/2026. Mã nguồn: nhánh `claude/stoic-thompson-27tntv`.

## Trạng thái theo yêu cầu

| # | Hạng mục (theo đặc tả) | Trạng thái | Ghi chú |
|---|---|---|---|
| 1 | Integration hub 4 website (đăng ký ứng dụng, scope, xoay API key, HMAC, rate limit, IP allowlist, idempotency, audit, retry, webhook đăng ký nhiều URL, dùng thử và kích hoạt bản quyền, trang tài liệu cho bên tích hợp) | ✅ Hoàn thành | SDK TypeScript/PHP + test vector; `docs/INTEGRATION_GUIDE.md` |
| 2 | Đồng bộ hai chiều chống vòng lặp | ✅ | Origin/causation tracking |
| 3 | AI Lead Discovery hợp lệ (không vượt CAPTCHA/đăng nhập, không bịa liên hệ) | ✅ | Google Places, API tìm kiếm web (Google CSE/Bing/Brave), tra cứu doanh nghiệp theo MST, nhập file, phân tích trang chủ theo robots.txt, hạn mức theo nguồn; chưa chạy với key thật |
| 4 | Chấm điểm lead 0–100 có giải thích; làm giàu dữ liệu, phát hiện và gộp lead trùng, quy tắc phân công | ✅ | 8 tiêu chí, HOT/WARM/COLD, trọng số cấu hình được |
| 5 | Marketing automation: Email (SMTP/SendGrid/SES/Mailgun, xác thực tên miền, bounce và danh sách chặn, trình thiết kế, AI viết nội dung), Zalo OA (OAuth, mẫu ZNS, tin trả lời), SMS (OTP, ngân sách), campaign builder (chờ phản hồi, rẽ nhánh, cập nhật cơ hội, chuyển đổi lead), chuỗi nuôi dưỡng, giới hạn tần suất, consent | ✅ | Zalo chỉ cho tin giao dịch (ZNS); chưa chạy với tài khoản nhà cung cấp thật |
| 6 | Sales CRM: lead, khách hàng, liên hệ, cơ hội 12 giai đoạn, hoạt động, sản phẩm và gói sản phẩm (bản quyền vĩnh viễn mặc định) | ✅ | |
| 7 | Báo giá (gửi email, link xem có theo dõi), hợp đồng (phụ lục, luồng ký điện tử), thanh toán (chứng từ chuyển khoản, nhập sao kê và khớp giao dịch); chỉ triển khai khi đủ điều kiện hợp đồng + thanh toán | ✅ | `contract.deployment_ready` đúng một lần; ký điện tử cần viết provider cho nhà cung cấp được chọn |
| 8 | Quản lý dự án khách hàng: WBS, Gantt (phụ thuộc, mốc, đường găng, baseline), ma trận kỹ năng, checklist HrOnline/ConBase/LandCore (mẫu checklist sửa được), tài liệu theo loại/giai đoạn có phiên bản, lịch họp & đào tạo có biên bản/điểm danh, trao đổi có @nhắc tên và đính kèm, checklist + lịch sử thay đổi + người phê duyệt/phối hợp cho từng công việc, gợi ý nhân sự theo kỹ năng và tải việc, nhắc việc quá hạn, dashboard dự án | ✅ | Tạo dự án tự động từ hợp đồng |
| 9 | Cổng khách hàng: dashboard (giai đoạn hiện tại, mốc nghiệm thu, lịch họp sắp tới), tiến độ, trao đổi, tài liệu được chia sẻ, lịch sử đào tạo, upload dữ liệu có phiên bản và gửi bản sửa (quét virus), phê duyệt có audit | ✅ | Chia sẻ tài liệu cần kết quả quét CLEAN (ClamAV trong docker-compose) |
| 10 | Hỗ trợ: ticket, SLA theo gói hỗ trợ, cảnh báo trước hạn và báo lên quản lý, hạn thỏa thuận với khách, chuyển ticket thành cơ hội nâng cấp, bug/change request, không tự cam kết làm miễn phí | ✅ | Vai trò mới SUPPORT_MANAGER |
| 11 | Gia hạn: điều khoản dịch vụ (bảo trì, hosting, hỗ trợ, bảo hành), chu kỳ nhắc cấu hình được (mặc định 90/60/30/7/0 và sau hết hạn), hồ sơ gia hạn, báo giá gia hạn; Customer Success: khách hàng 360, sản phẩm đang dùng, điểm sức khỏe, rủi ro rời bỏ, bán thêm | ✅ | |
| 12 | AI agents: Sales, Marketing, Project, Support, Management (dự báo pipeline, rủi ro deal/dự án/gia hạn, hiệu quả chiến dịch, gợi ý xử lý ticket, nháp báo giá/chiến dịch/mẫu tin); chỉ dữ liệu thật; hành động quan trọng cần xác nhận; nút "Hỏi AI" trên trang chi tiết | ✅ | Chưa gọi Anthropic API thật |
| 13 | Automation engine dùng chung: hành động tạo báo giá/hợp đồng/công việc/ticket/nhắc việc, chạy AI agent; trigger theo lịch và khách không hoạt động; chạy lại lần lỗi; phiên bản và rollback | ✅ | Workflow builder trực quan |
| 14 | Dashboard, báo cáo (marketing, dự án, ticket, gia hạn; drill-down; Excel/PDF), RBAC 16 vai trò + phạm vi dữ liệu, lịch hoạt động, trang thông báo, quản lý phiên đăng nhập, tìm kiếm toàn cục, cấu hình chấm điểm lead, chính sách lưu trữ dữ liệu, giao diện vi/en | ✅ | |
| 15 | Tài liệu ARCHITECTURE, DATABASE_DESIGN, API_DOCUMENTATION, INTEGRATION_GUIDE, AUTOMATION_GUIDE, DEPLOYMENT_GUIDE, TEST_REPORT, PROJECT_PROGRESS | ✅ | DATABASE_DESIGN và API_DOCUMENTATION sinh tự động từ hệ thống thật |

### Menu theo đặc tả (PHẦN XIV) và báo cáo

- Sidebar 10 nhóm đúng thứ tự đặc tả; mục nào là bộ lọc thì mở thẳng danh sách đã lọc (lead chờ xác minh, lịch tư vấn, demo, pipeline,
  lịch sử hỗ trợ, quản lý bug, cổng khách hàng, 7 báo cáo). Trang mới: danh mục module, phụ lục hợp đồng, quản lý webhook, cấu hình thanh toán,
  cấu hình automation. Bỏ cơ chế "sắp ra mắt". Chi tiết: `docs/modules/frontend.md`, `docs/modules/reports.md`.
- Dashboard điều hành/kinh doanh/marketing có bộ lọc kỳ, phụ trách, dòng sản phẩm; bấm chỉ số/cột để xem bản ghi; xuất Excel/PDF. Báo cáo dạng bảng xuất PDF.
  KPI mới: chi phí triển khai (ngân sách và thực tế), tỷ lệ xử lý ticket đúng hạn, hợp đồng sắp gia hạn tính theo mọi điều khoản dịch vụ.
- Chưa có: trang riêng cho AI Lead Discovery (mở bằng chiến dịch tìm kiếm), mục menu riêng cho từng phần của dự án (Gantt, giai đoạn, UAT… nằm trong trang chi tiết dự án).

## Số liệu

- Backend có 65 migration, 157 bảng và 625 endpoint API.
- 1.013 test backend (chạy cả trên SQL Server 2014 thật), 491 test frontend và 6 test E2E (tự tạo dữ liệu qua API, chạy trong CI) trên hệ thống thật, tất cả đều pass.
- Rà soát độc lập (bảo mật, nghiệp vụ, giao diện) tìm 29 lỗi có test chứng minh; tất cả đã sửa.
- Phát triển song song bởi 11 nhóm công việc (agent):
  - nền tảng/identity, CRM, sales, integration, automation, frontend;
  - reporting/discovery/triển khai, marketing, AI;
  - delivery do điều phối viên thực hiện.

## Việc còn lại / rủi ro đã biết

1. **Kết nối dịch vụ thật chưa kiểm chứng** (SMTP, SendGrid/SES/Mailgun, Zalo OA/ZNS, eSMS, Anthropic, Google Places, Google CSE/Bing/Brave, API tra cứu doanh nghiệp, ClamAV, eContract, ngân hàng) — cần khoá/tài khoản thật; xem `TEST_REPORT.md` §5.
2. **CI GitHub Actions:** đã chạy trên GitHub, cả 3 job (backend, frontend, Docker image + compose) đều xanh; CI và image web dùng Node 22.
3. **AI agent:** đã xử lý — ngân sách token toàn tổ chức/ngày (`dailyTokenBudgetOrg`, mặc định 2.000.000, 0 = không giới hạn; 422
   `ai_org_token_budget_exceeded`; `GET /ai/usage` trả thêm `orgUsed/orgLimit/orgRemaining`); cổng kiểm chứng câu trả lời (`groundingMode`
   BLOCK mặc định / WARN): câu trả lời có số liệu/trích dẫn không có trong kết quả công cụ được yêu cầu sửa một lần, nếu vẫn sai thì bị giữ lại
   (thông báo song ngữ, bản gốc lưu `WithheldText` chỉ admin AI xem được, ghi audit `ai.answer.withheld`); tiến trình một lượt qua SSE
   (`POST …/messages/stream`: status / tool_result / answer / error), client ngắt kết nối thì lượt bị huỷ gọn (`CANCELLED`); migration `0910`.
   Còn lại: câu trả lời không stream từng token (cố ý, phải qua cổng kiểm chứng trước); kiểm tra số liệu vẫn là heuristic (số do mô hình tự
   tính từ dữ liệu thật cũng bị coi là không có nguồn); ngân sách được kiểm tra trước mỗi lần gọi mô hình chứ không giữ chỗ, nên một lần gọi
   có thể vượt trần một ít; chưa gọi Anthropic API thật. Token của node workflow `ai_generate` và lần thử nhà cung cấp AI được ghi vào
   `ai.UsageLedger` (migration `0920`) và tính vào ngân sách tổ chức; node bị chặn khi ngân sách tổ chức đã hết.
4. **Marketing:** đã xử lý — email chiến dịch tự động theo dõi click/mở (mọi link http(s) tuyệt đối được ghi lại thành link có chữ ký, pixel tự chèn;
   migration `0610`), giới hạn `maxRunsPerEntityPerDay` của workflow theo sự kiện chiến dịch tính theo từng người nhận (lead/liên hệ; migration `0510`).
   Link trong comment điều kiện của Outlook (`<!--[if mso]>`, nút VML) nay cũng được theo dõi, dùng chung link với nút HTML cùng URL; pixel
   không bao giờ chèn vào trong comment. Còn lại: link tương đối và link trong comment HTML thường không được theo dõi (link tương đối có cảnh
   báo `trackingWarnings`).
5. **Giao diện:** đã xử lý — mọi ô nhập ID dạng số được thay bằng ô chọn có tìm kiếm (`EntityPicker`); hộp hành động AI lọc `agentType` phía server.
6. **Dự án:** đã xử lý — dự án tạo từ hợp đồng được tự gán PM (ưu tiên kỹ năng dòng sản phẩm, ít dự án đang quản lý nhất); trưởng bộ phận vẫn có thể đổi.
7. **Phân trang API:** đã xử lý — quy ước bind chung `PageRequestBindingConvention` cho mọi endpoint danh sách (`?page=&pageSize=` luôn có hiệu lực), có test hồi quy.
8. **Hoàn tiền thanh toán:** đã xử lý — đề nghị / duyệt (tách bạch người đề nghị và người duyệt) / từ chối, đảo phân bổ vào đợt thanh toán
   (đợt mới nhất trước), trạng thái `REFUNDED`, doanh thu và công nợ tính ròng, mất/khôi phục điều kiện triển khai có thông báo (migration `0320`).
   Thanh toán tạo trong hệ thống luôn có phân bổ (mọi lần xác nhận đều ghi vào audit từ phiên bản đầu, migration `0320` dựng lại
   chính xác). Thanh toán nhập từ ngoài không có lịch sử phân bổ được đảo theo các đợt đã thanh toán gần nhất và phần đảo đó được ghi
   thành dòng phân bổ, nên cột `refundedAmount` của công nợ vẫn đúng; người đề nghị không còn tự từ chối được: họ rút yêu cầu (`POST payments/refunds/{id}/cancel`,
   trạng thái `CANCELLED`, migration `0330`), còn từ chối phải do người khác;
   tiền hoàn ra ngoài (chuyển khoản trả khách) vẫn làm thủ công, hệ thống chỉ ghi nhận; giao diện màn hình hoàn tiền do nhóm frontend làm.
9. **Địa chỉ nội bộ khi cài on-premise:** đã xử lý — `Network:PrivateAllowlist` (host/CIDR theo mục đích INTEGRATION_CALLBACK, AI, WEBHOOK,
   MESSAGING, SMTP; kiểm tra khi khởi động; xem `DEPLOYMENT_GUIDE.md` §1.1). Cờ cũ `Messaging:AllowPrivateSmtpHosts` chỉ còn hiệu lực ở Development/Testing; môi trường khác API từ chối khởi động và chỉ cách khai báo `Network:PrivateAllowlist` (đã xử lý).
10. **SLA khi đổi ngày nghỉ lễ:** đã xử lý — thêm/dời/xoá ngày nghỉ tính lại hạn còn chưa tới của ticket đang mở theo giờ làm việc, giữ nguyên
   thời gian còn lại; nhiều ticket thì xếp hàng qua outbox (migration `0120`, `0870`). Ngày nghỉ mới rơi vào công việc đang mở
   của dự án đang chạy: quản lý dự án nhận thông báo `PROJECT_SCHEDULE_HOLIDAY` (mở thẳng tab Gantt); ngày của công việc không tự dời vì đó là
   cam kết do người lập — quản lý dự án quyết định. Các API instance khác kiểm tra phiên bản lịch (`core.HolidayChanges`) mỗi 15 giây và chỉ
   tải lại khi có thay đổi (trước đây tối đa 5 phút); phiên bản là (số dòng, rowversion lớn nhất) của bảng ngày nghỉ nên cả sửa trực tiếp
   trong database cũng được nhận trong 15 giây.
11. **Mã lỗi tách bạch nhiệm vụ:** đã xử lý — tự duyệt/xác nhận/từ chối báo giá, hợp đồng, thanh toán, hoàn tiền đều trả 403 với mã
   `separation_of_duties` (trước đây xác nhận thanh toán, báo giá, hợp đồng trả mã chung `forbidden`), giao diện hiện thông điệp tiếng Việt riêng.

## Nhật ký mốc chính

| Mốc | Nội dung |
|---|---|
| 1 | Nền tảng: solution, schema, auth, outbox, audit, fixture test |
| 2 | Gộp Identity, CRM, Integration, Sales |
| 3 | Gộp Automation, Reporting/Discovery/Deploy; Delivery (dự án, cổng KH, hỗ trợ) |
| 4 | Gộp Frontend, Marketing, AI Agent Center; sửa CPM, Swagger; chạy hệ thống thật + E2E |
| 5 | Tài liệu sinh tự động, báo cáo kiểm thử |
| 6 | Vận hành: OpenTelemetry/Prometheus, backup tự động + restore test + off-site, E2E Playwright trong CI, kiểm thử tải k6, UAT plan, ánh xạ đặc tả → bảng + ERD, nguồn tri thức AI |
