# TEST REPORT — xFlow AI CRM

Ngày chạy: 18/12/2026 · Nhánh `claude/stoic-thompson-27tntv` · Môi trường: Linux container, .NET 8 SDK, SQL Server 2022 (Docker), Node 22, Chromium (Playwright).

## 1. Tổng hợp

| Bộ kiểm thử | Công cụ | Kết quả |
|---|---|---|
| Backend unit + integration (SQL Server thật, mỗi lớp test một database mới, chạy toàn bộ migration) | xUnit + FluentAssertions + WebApplicationFactory | **425 / 425 pass**, 0 skip, ~35 s |
| Build backend (`dotnet build --no-incremental`) | .NET 8 | **0 lỗi, 0 cảnh báo** |
| Frontend unit | Vitest | **45 / 45 pass** (8 file) |
| Frontend lint / type-check / build | ESLint (`--max-warnings=0`), `tsc -b`, Vite | **pass** |
| E2E trên hệ thống chạy thật (API + SQL Server + bản build frontend) | Playwright | **5 / 5 pass** — 29 màn hình nhân viên, Kanban 12 giai đoạn, Gantt dự án, cổng khách hàng |
| Kiểm tra thủ công có chủ đích trên hệ thống chạy thật | curl / Python | xem mục 4 |

Cách chạy lại:

```bash
cd backend && dotnet test                     # cần SQL Server: ConnectionStrings trong tests/…/CrmApiFactory (mặc định localhost:1433)
cd frontend && npm ci && npm run lint && npm test && npm run build
E2E_BASE_URL=http://localhost:4173 E2E_EMAIL=… E2E_PASSWORD=… E2E_PORTAL_EMAIL=… E2E_PORTAL_PASSWORD=… npm run e2e
```

## 2. Phạm vi kiểm thử backend theo module (số test case)

| Module | Test | Nội dung chính được kiểm chứng |
|---|---|---|
| Core (logic thuần) | 36 | Chuẩn hoá SĐT/email/MST/tên công ty; chấm điểm lead (8 tiêu chí, giải thích); tính báo giá (làm tròn VND từng dòng, chiết khấu tổng, chia đợt); ký HMAC + test vector; validator workflow (vòng lặp, https); CPM theo ngày làm việc; lịch làm việc; SLA theo giờ hành chính VN |
| Identity & bảo mật | 67 | Đăng nhập, khoá tài khoản, giới hạn tần suất, 2FA TOTP, refresh token xoay vòng/thu hồi; không cấp quyền vượt quyền mình có; phạm vi dữ liệu; tệp: phân quyền, quét virus, phiên bản, khách chỉ thấy tệp được chia sẻ; audit log |
| CRM | 33 | Tiếp nhận lead đa kênh, chống trùng (SĐT/email/MST/domain), phân công round-robin theo kỹ năng & tải; vòng đời lead; pipeline 12 giai đoạn, lý do thắng/thua |
| Sales | 57 | Báo giá → phê duyệt (ngưỡng) → hợp đồng → ký → lịch thanh toán → xác nhận; `contract.deployment_ready` phát **đúng một lần** khi đủ điều kiện; webhook ngân hàng HMAC, đối soát, giao dịch không khớp; PDF |
| Integration hub | 51 | API key + HMAC, lệch giờ, IP allowlist, rate limit, idempotency, nhật ký; đồng bộ hai chiều chống vòng lặp; webhook callback có ký + retry |
| Automation & messaging | 90 | Outbox dispatcher (lease, retry backoff, FAILED sau 5 lần); engine (điều kiện, delay/resume, tạo task, phân công, thông báo, cập nhật trường whitelist, webhook ký + chống SSRF); chặn vòng lặp sự kiện; lịch nhắc gia hạn 90/60/30/7/0/−7 ngày; consent, huỷ đăng ký, giới hạn tần suất; SMTP thật với server giả lập |
| Marketing | 25 | Biên dịch rule phân khúc → SQL tham số hoá (từ chối injection); ngưỡng phê duyệt; gửi qua worker, bỏ qua do consent/huỷ đăng ký; chạy lại idempotent; redirect click chỉ tới link đã lưu; thống kê |
| Reporting | 7 | Dashboard/ báo cáo với tổng chính xác, theo phạm vi dữ liệu, xuất xlsx, phân quyền |
| Discovery | 24 | Nguồn chưa cấu hình → 422; robots.txt, giới hạn ngày/ngân sách, chống trùng với KH/lead; duyệt kết quả tạo lead |
| Delivery (dự án, cổng KH, hỗ trợ) | 8 (+4 CPM trong Core) | Tạo dự án từ hợp đồng idempotent; Gantt/đường găng; chặn vòng phụ thuộc; cô lập dữ liệu giữa khách hàng; bình luận nội bộ ẩn; cổng nghiệm thu + quyền `portal.approve`; upload/duyệt dữ liệu; vòng đời ticket; SLA breach phát một lần; CR miễn phí cần IN_SCOPE; KB; dashboard giao hàng |
| AI Agent Center | 24 | Vòng lặp tool với client giả lập; agent không đọc được dữ liệu ngoài phạm vi người dùng; quyền theo từng agent; hành động đề xuất chỉ chạy sau xác nhận có quyền; từ chối; vượt ngân sách token; giới hạn số vòng; xử lý `refusal`/`max_tokens` |
| Hạ tầng | 3 | Fixture, problem+json, OpenAPI sinh được cho mọi controller |

## 3. Lỗi phát hiện và đã sửa trong quá trình kiểm thử

| Lỗi | Phát hiện bởi | Sửa |
|---|---|---|
| Đường găng tính theo ngày lịch → công việc nối qua cuối tuần bị coi là có float, chỉ 3/15 việc hiển thị trên đường găng | Chạy thật + ảnh chụp Gantt | CPM tính theo ngày làm việc; thêm 4 unit test |
| Swagger trả 500 do trùng tên kiểu `TemplateInput` giữa hai module | Sinh API_DOCUMENTATION từ hệ thống chạy thật | Schema id dùng tên đầy đủ; thêm test OpenAPI |
| Dữ liệu dạng dictionary (Dapper) trả về PascalCase, lệch hợp đồng camelCase | Integration test Delivery | `DictionaryKeyPolicy = CamelCase` toàn cục |
| ADMIN thiếu quyền `portal.*` mới → test quản trị người dùng 403 | Chạy toàn bộ test sau khi gộp | Bổ sung ánh xạ quyền trong migration |
| E2E điều hướng trước khi đăng nhập xong | E2E trên hệ thống thật | Helper chờ phiên đăng nhập |
| Tool `stale opportunities` của AI agent sai điều kiện | Test smoke từng tool trên dữ liệu thật | Sửa truy vấn (agent 9) |

## 4. Kiểm tra trên hệ thống chạy thật (API + SQL Server + giao diện)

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
| Quét virus ClamAV | Bộ quét giả lập trả CLEAN/INFECTED | Bật ClamAV (`Storage:ClamAv`), upload tệp EICAR để kiểm tra |
| Ký hợp đồng điện tử, webhook ngân hàng thật | Webhook HMAC giả lập | Kết nối nhà cung cấp, đối chiếu định dạng payload |
| CI GitHub Actions (`.github/workflows/ci.yml`) | Lệnh tương đương đã chạy cục bộ | Push và kiểm tra lần chạy đầu tiên |
| Docker image | Image API đã build và chạy (healthcheck pass) với chứng chỉ proxy sandbox; image web chưa build lại sau khi frontend hoàn thiện | `docker compose build && docker compose up` trên máy triển khai |
