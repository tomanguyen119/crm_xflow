# Hướng dẫn tích hợp website → xFlow AI CRM

Tài liệu này dành cho các nhóm (và các phiên Claude Code) xây dựng 4 website sản phẩm:

| Website | Mã ứng dụng (`application`) | Dòng sản phẩm mặc định |
|---|---|---|
| https://xflow.vn | `xflow` | `XFLOW` |
| https://hronline.vn | `hronline` | `HRONLINE` |
| https://conbase.vn | `conbase` | `CONBASE` |
| https://landcore.vn | `landcore` | `LANDCORE` |

CRM là **nơi tiếp nhận duy nhất** cho mọi form đăng ký tư vấn / demo / báo giá / dùng thử / liên hệ / hỗ trợ.
Website **không** lưu lead riêng làm nguồn chính, **không** tự gửi email chăm sóc: CRM chấm điểm, phân công, tạo công việc và chạy automation.

Client mẫu dùng ngay: [`sdk/typescript/xflow-crm-client.ts`](../sdk/typescript/xflow-crm-client.ts),
[`sdk/php/XFlowCrmClient.php`](../sdk/php/XFlowCrmClient.php), [`sdk/csharp/XFlowCrmClient.cs`](../sdk/csharp/XFlowCrmClient.cs).

---

## 1. Cấp thông tin xác thực

1. Quản trị viên CRM vào **Tích hợp → Ứng dụng → (website) → Rotate key** (`POST /api/v1/integration/applications/{id}/rotate-key`).
2. CRM trả về **một lần duy nhất**: `apiKey` (dạng `xfk_<8 hex>_<43 ký tự>`) và `hmacSecret` (dạng `xfs_...`). CRM chỉ lưu hash của key và bản mã hóa của secret – không thể xem lại.
3. Lưu vào biến môi trường **phía server** của website:

```dotenv
XFLOW_CRM_BASE_URL=https://crm.xflow.vn
XFLOW_CRM_API_KEY=xfk_xxxxxxxx_...
XFLOW_CRM_HMAC_SECRET=xfs_...
XFLOW_CRM_CALLBACK_SECRET=xcs_...   # chỉ khi nhận callback (mục 9)
```

> ⚠️ **Không bao giờ** đưa key/secret vào JavaScript chạy trên trình duyệt, file `NEXT_PUBLIC_*`, HTML, app mobile hay repo git.
> Form trên trình duyệt gửi tới **API route của chính website** (ví dụ `POST /api/lead`), route đó mới gọi CRM.

**Đăng ký ứng dụng mới** (website / đối tác thứ 5…): **Tích hợp → Ứng dụng → Đăng ký ứng dụng** (`POST /api/v1/integration/applications`) – nhập mã
(chữ thường, số, `-`, `_`), tên, website, mô tả, **scope** được cấp, IP allowlist, rate limit. Key + secret đầu tiên được trả **một lần**.

**Scope** – ứng dụng chỉ gọi được endpoint thuộc scope đã cấp; gọi endpoint ngoài scope → **403 `insufficient_scope`** (kiểm tra sau IP allowlist, trước rate limit):

| Scope | Endpoint |
|---|---|
| `lead.write` | `leads`, `demo-requests`, `contact-requests`, `pricing-requests`, `support-requests` |
| `trial.write` | `trial-requests` |
| `events.write` | `webhook/events` |
| `customer.read` | `GET customers/status` (mục 14) |
| `license.activate` | `licenses/activate` (mục 13) |
| `license.read` | `licenses/verify` (mục 13) |
| `usage.write` | `usage` (mục 14b) |

`GET ping` không cần scope. 4 website có sẵn được cấp `lead.write, trial.write, events.write`; admin bật thêm scope trong tab *Chi tiết*.

**Xoay vòng key có thời gian chồng lấn**: tab *API key* → *Tạo lại API key* với `overlapHours` (0–168,
`POST …/rotate-key?overlapHours=24`). Với `0` mọi key cũ hết hiệu lực **ngay**; với `N > 0` key cũ vẫn dùng được thêm N giờ
(trạng thái `EXPIRING`, phản hồi có `previousKeysValidUntil`) để website kịp triển khai key mới, sau đó trả **401 `api_key_expired`**.
Mỗi key có *dùng lần cuối* + IP; admin có thể **thu hồi** từng key (`POST …/keys/{keyId}/revoke`) → **401 `api_key_revoked`**.
Mỗi key có HMAC secret riêng – ký bằng secret đi kèm key đang dùng.

Quản trị viên cũng cấu hình cho mỗi ứng dụng: IP allowlist (IP đơn hoặc CIDR, IPv4/IPv6), giới hạn `RateLimitPerMinute` (mặc định 60, tối đa 6000),
`RequireSignature` (mặc định bật), callback URL (bắt buộc `https://`), danh sách sự kiện đồng bộ ngược và người phụ trách mặc định.

## 2. Endpoint

Base URL: `https://<crm-host>` – chỉ chấp nhận **HTTPS**. Body tối đa 256 KB, `Content-Type: application/json; charset=utf-8`.

| Method | Path | RequestType trong CRM | Dùng cho |
|---|---|---|---|
| POST | `/api/integration/v1/leads` | `LEAD` | Form đăng ký tư vấn / nhận thông tin chung |
| POST | `/api/integration/v1/demo-requests` | `DEMO` | Đăng ký demo |
| POST | `/api/integration/v1/contact-requests` | `CONTACT` | Form liên hệ |
| POST | `/api/integration/v1/pricing-requests` | `PRICING` | Yêu cầu báo giá |
| POST | `/api/integration/v1/trial-requests` | `TRIAL` | Đăng ký dùng thử |
| POST | `/api/integration/v1/support-requests` | `SUPPORT` | Yêu cầu hỗ trợ |
| POST | `/api/integration/v1/webhook/events` | – | Sự kiện từ website (mục 8) |
| GET | `/api/integration/v1/ping` | – | Kiểm tra key, chữ ký, đồng hồ |
| GET | `/api/integration/v1/customers/status?externalRef=…` hoặc `?email=…` | – | Trạng thái đăng ký / dùng thử / bản quyền (mục 14) |
| POST | `/api/integration/v1/licenses/activate` | – | Kích hoạt mã bản quyền (mục 13) |
| POST | `/api/integration/v1/licenses/verify` | – | Kiểm tra mã bản quyền (mục 13) |
| POST | `/api/integration/v1/usage` | – | Số người dùng thực tế của sản phẩm khách đang dùng (mục 14b, scope `usage.write`) |

Tài liệu tương tác cho đội website: trong CRM **Hệ thống → Tài liệu API tích hợp** (`/integration/docs`, sinh từ `GET /api/v1/integration/catalog`),
và nhóm thẻ **Integration Hub** trong OpenAPI/Swagger.

## 3. Xác thực & chữ ký

| Header | Bắt buộc | Giá trị |
|---|---|---|
| `X-Api-Key` | ✔ | API key đầy đủ |
| `X-Timestamp` | ✔ | Unix time **giây** (UTC) lúc gửi, ví dụ `1767225600`. Lệch quá **±300 giây** → 401 |
| `X-Signature` | ✔ (khi `RequireSignature`) | HMAC như dưới đây, hex chữ thường |
| `Idempotency-Key` | ✔ cho 6 endpoint lead; tùy chọn cho webhook | 1–100 ký tự `[A-Za-z0-9._:-]`, bắt đầu bằng chữ/số. Mỗi lần **submit form** một key (UUID), giữ nguyên key khi retry |
| `Content-Type` | ✔ với POST | `application/json; charset=utf-8` |

**Thuật toán ký** (giống hệt `RequestSigning` trong CRM):

```
bodyHash     = hex( SHA-256( rawBodyBytes ) )                  // body rỗng (GET) → hash của chuỗi rỗng
stringToSign = timestamp + "\n" + METHOD + "\n" + path + "\n" + bodyHash
X-Signature  = hex( HMAC-SHA256( key = UTF-8(hmacSecret), message = UTF-8(stringToSign) ) )   // chữ thường
```

- `rawBodyBytes`: **chính xác** các byte UTF-8 được gửi đi. Serialize JSON **một lần** thành chuỗi, ký chuỗi đó, gửi đúng chuỗi đó (không để thư viện HTTP serialize lại).
- `METHOD`: viết hoa (`POST`, `GET`).
- `path`: phần path của URL, không gồm host và query, ví dụ `/api/integration/v1/leads`.
- Ký lại (timestamp mới) ở mỗi lần retry; giữ nguyên `Idempotency-Key`.

### 3.1. OAuth2 client credentials (tùy chọn, thay cho gửi API key mỗi request)

Thay vì gửi `X-Api-Key` ở mọi request, server của website có thể đổi API key lấy **access token ngắn hạn** (RFC 6749 §4.4):

```
POST /api/integration/v1/oauth/token
Content-Type: application/x-www-form-urlencoded        (hoặc application/json)

grant_type=client_credentials&client_id=xfk_ab12cd34&client_secret=<API key đầy đủ>&scope=lead.write trial.write
```

- `client_id` = **tiền tố key** (`apiKeyPrefix`, ví dụ `xfk_ab12cd34`), `client_secret` = **API key đầy đủ**. Có thể gửi qua
  `Authorization: Basic base64(client_id:client_secret)` thay cho body.
- `scope` (tùy chọn, cách nhau bằng dấu cách) phải là tập con của scope đã cấp cho ứng dụng; bỏ trống = mọi scope đã cấp.
- Chỉ qua HTTPS. Phản hồi `Cache-Control: no-store`:
  `{"access_token":"eyJ…","token_type":"Bearer","expires_in":900,"scope":"lead.write trial.write"}` (mặc định 15 phút, `Integration:OAuth:TokenMinutes`).
- Lỗi theo RFC 6749: `{"error":"invalid_client","error_description":"…","traceId":"…"}` – `invalid_request` / `unsupported_grant_type` /
  `invalid_scope` (400), `invalid_client` (401: sai key, key/ứng dụng bị thu hồi/hết hạn, IP ngoài allowlist), `slow_down` (429 + `Retry-After`:
  quá nhiều lần thất bại từ một IP – mặc định 20/phút – hoặc vượt giới hạn request của ứng dụng). Mỗi lần lấy token tính vào giới hạn request/phút của ứng dụng.

Gọi API bằng `Authorization: Bearer <access_token>` **thay cho** `X-Api-Key`. Mọi quy tắc khác giữ nguyên: `X-Timestamp`,
`Idempotency-Key`, IP allowlist, giới hạn request, và **chữ ký HMAC** khi ứng dụng bật `RequireSignature` – ký bằng `hmacSecret`
của **chính API key đã dùng để lấy token**. Token chỉ dùng được cho các scope đã ghi trong token (403 khi thiếu scope) và chỉ cho
API tích hợp (audience `xflow-integration`, không dùng được cho `/api/v1`). Lấy token mới khi nhận 401 hoặc trước `expires_in`; không
cần lấy token cho mỗi request.

Token bị từ chối ngay khi: API key cấp nó bị thu hồi/hết hạn, ứng dụng bị tắt, hoặc admin bấm *Thu hồi mọi token* ở tab **OAuth2** của
ứng dụng (`POST /api/v1/integration/applications/{id}/oauth/revoke-tokens`, ghi audit `REVOKE_OAUTH_TOKENS`). Tab OAuth2
(`GET /api/v1/integration/applications/{id}/oauth`, quyền `integration.manage`) hiển thị endpoint, client theo từng key, số token còn hiệu
lực và 20 token cấp gần nhất (IP, lần dùng cuối, thu hồi). Secret không bao giờ được lưu hay hiển thị lại.

### Ví dụ đã tính sẵn (test vector – dùng để kiểm thử code ký của bạn)

| Thành phần | Giá trị |
|---|---|
| hmacSecret | `xfs_test_secret_do_not_use` |
| X-Timestamp | `1767225600` (2026-01-01T00:00:00Z) |
| Method / path | `POST` `/api/integration/v1/leads` |
| Body (UTF-8, đúng từng byte) | `{"fullName":"Nguyễn Văn An","phone":"0912345678","email":"an@example.vn"}` |
| bodyHash | `c62b90910446a72408766c909b1111661c67d4a01ebb5c2c1f375381cb3c56ba` |
| stringToSign | `1767225600\nPOST\n/api/integration/v1/leads\nc62b90910446a72408766c909b1111661c67d4a01ebb5c2c1f375381cb3c56ba` |
| **X-Signature** | **`ea5569bce82fd6d0ceae7cdd377b2be8b27f913b77a161de3659038fdb6c03c6`** |

Vector này được kiểm tra tự động trong CRM (`IntegrationRulesTests`) và bởi
`node --experimental-strip-types sdk/typescript/xflow-crm-client.test.mjs`, `php sdk/php/verify_vector.php`.

Ví dụ curl (bash):

```bash
BODY='{"fullName":"Nguyễn Văn An","phone":"0912345678","email":"an@example.vn"}'
TS=$(date +%s); P=/api/integration/v1/leads
SIG=$(printf '%s\n%s\n%s\n%s' "$TS" POST "$P" "$(printf '%s' "$BODY" | sha256sum | cut -d' ' -f1)" \
      | openssl dgst -sha256 -hmac "$XFLOW_CRM_HMAC_SECRET" -hex | sed 's/^.* //')
curl -sS "$XFLOW_CRM_BASE_URL$P" -H "Content-Type: application/json; charset=utf-8" \
  -H "X-Api-Key: $XFLOW_CRM_API_KEY" -H "X-Timestamp: $TS" -H "X-Signature: $SIG" \
  -H "Idempotency-Key: $(uuidgen)" --data-binary "$BODY"
```

## 4. Payload (JSON camelCase)

Tất cả trường đều tùy chọn **trừ**: phải có **ít nhất `phone` hoặc `email`**. Trường không biết sẽ bị bỏ qua. Chuỗi được trim.

| Trường | Kiểu | Giới hạn / quy tắc |
|---|---|---|
| `fullName` | string | ≤ 200 |
| `phone` | string | ≤ 30; số VN (`0912345678`, `+84 912 345 678`, `84912345678`) hoặc quốc tế `+<mã nước>...` |
| `email` | string | ≤ 256; email hợp lệ |
| `jobTitle` | string | ≤ 150 |
| `companyName` | string | ≤ 300 |
| `taxCode` | string | Mã số thuế: 10 chữ số hoặc `10 chữ số-3 chữ số` |
| `industry` | string | ≤ 150 |
| `companySize` | string | Một trong `1-10`, `11-50`, `51-200`, `201-500`, `501-1000`, `1000+` |
| `employeeCount` | integer | 0 … 10 000 000 |
| `address` | string | ≤ 500 |
| `province` | string | ≤ 100 (tên tỉnh/thành) |
| `website` | string | ≤ 300; tên miền hợp lệ |
| `productCode` | string | ≤ 50; mã sản phẩm trong CRM (nếu website bán nhiều gói) |
| `productLine` | string | `XFLOW` \| `HRONLINE` \| `CONBASE` \| `LANDCORE` \| `CUSTOM` \| `SERVICE`; bỏ trống = dòng sản phẩm của website |
| `needs` | string | ≤ 2000 – nhu cầu chính (checkbox/ô chọn) |
| `message` | string | ≤ 4000 – lời nhắn tự do |
| `budget` | number | ≥ 0 (VND) |
| `landingPage` | string | ≤ 1000 – URL trang có form |
| `referrer` | string | ≤ 1000 – `document.referrer` lúc vào site |
| `utm` | object | `{ source, medium, campaign, content, term }`, mỗi trường ≤ 200. Cũng chấp nhận dạng phẳng `utmSource`, `utmMedium`, `utmCampaign`, `utmContent`, `utmTerm` (dạng lồng nhau được ưu tiên) |
| `marketingConsent` | boolean | Khách **chủ động** tích đồng ý nhận thông tin marketing (mặc định `false`) |
| `consentText` | string | ≤ 1000; **bắt buộc khi `marketingConsent=true`**: nguyên văn câu đồng ý hiển thị cho khách |
| `registeredAt` | string ISO-8601 | Thời điểm khách bấm gửi (có múi giờ), không ở tương lai quá 10 phút |
| `externalRef` | string | ≤ 200; ID của bạn cho lượt đăng ký/tài khoản – dùng để nhận callback và liên kết sự kiện |
| `tags` | string[] | ≤ 10 thẻ; mỗi thẻ 1–50 ký tự chữ, số, khoảng trắng, `-`, `_`, `.` (lưu chữ thường, bỏ trùng). CRM gắn thẻ vào lead – dùng để ghi **loại form** (ví dụ `web-bao-gia`, `web-doi-tac`, `web-certify`), lọc phân khúc và hiển thị trên trang lead. Lượt gửi bị gộp vào lead trùng thì thẻ được gắn vào lead đó |

Ví dụ theo loại yêu cầu:

```jsonc
// POST /api/integration/v1/demo-requests   (xflow.vn)
{ "fullName": "Nguyễn Văn An", "phone": "0912345678", "email": "an@minhphat.vn", "jobTitle": "Giám đốc vận hành",
  "companyName": "Công ty TNHH Minh Phát", "taxCode": "0101234567", "companySize": "51-200", "province": "Hà Nội",
  "needs": "Tự động hóa quy trình phê duyệt", "message": "Xin lịch demo chiều thứ 5",
  "landingPage": "https://xflow.vn/dang-ky-demo", "referrer": "https://www.google.com/",
  "utm": { "source": "google", "medium": "cpc", "campaign": "xflow-q1" },
  "marketingConsent": true, "consentText": "Tôi đồng ý nhận thông tin sản phẩm và ưu đãi từ xFlow AI.",
  "registeredAt": "2026-12-18T09:15:00+07:00", "externalRef": "demo-7f3a91" }

// POST /api/integration/v1/trial-requests   (hronline.vn)
{ "fullName": "Trần Thị Bình", "email": "binh@abc.com.vn", "phone": "0987654321", "companyName": "CTCP ABC",
  "employeeCount": 350, "needs": "Chấm công, tính lương", "externalRef": "tenant-abc", "marketingConsent": false }

// POST /api/integration/v1/pricing-requests  (conbase.vn)
{ "fullName": "Lê Văn Cường", "phone": "+84 903 111 222", "companyName": "Xây dựng Đông Á", "budget": 300000000,
  "needs": "Quản lý dự án, vật tư", "productCode": "CONBASE-PRO", "utmSource": "facebook", "utmCampaign": "cb-2027" }

// POST /api/integration/v1/contact-requests  (landcore.vn)
{ "fullName": "Phạm Thu", "email": "thu@datxanh.vn", "message": "Cần tư vấn phân phối dự án", "province": "TP. Hồ Chí Minh" }

// POST /api/integration/v1/leads              (bất kỳ website: form "Nhận tư vấn")
{ "fullName": "Hoàng Nam", "phone": "0935000111", "needs": "Tư vấn chuyển đổi số" }

// POST /api/integration/v1/support-requests   (khách hàng đã dùng sản phẩm)
{ "fullName": "Đỗ Hà", "email": "ha@khachhang.vn", "companyName": "KH Việt", "message": "Không xuất được báo cáo lương", "externalRef": "tenant-khviet" }
```

## 5. Phản hồi

**201 Created** – yêu cầu được tiếp nhận:

```json
{ "requestId": 1287, "leadCode": "LD0001287", "status": "accepted", "duplicate": false, "idempotentReplay": false }
```

- `duplicate: true` nghĩa là CRM nhận ra người này đã đăng ký trước đó (trùng email/SĐT…). Yêu cầu **vẫn được ghi nhận**; với khách, hiển thị bình thường "Cảm ơn, chúng tôi sẽ liên hệ".
- CRM **không** trả về người phụ trách, điểm, hạng lead hay bất kỳ dữ liệu nội bộ nào.
- Có thể hiển thị `leadCode` cho khách làm mã tham chiếu.

**200 OK + `"idempotentReplay": true`** – cùng `Idempotency-Key` và **cùng body** đã được xử lý trước đó: CRM trả lại kết quả cũ, không tạo lead mới.

Lỗi dùng RFC 7807 `application/problem+json`:

```json
{ "status": 400, "title": "One or more fields are invalid.", "code": "validation_failed", "traceId": "0HN...",
  "errors": { "phone": ["Số điện thoại không hợp lệ / invalid phone number."] } }
```

| HTTP | `code` | Ý nghĩa / cách xử lý |
|---|---|---|
| 400 | `validation_failed` | Sai dữ liệu (xem `errors` theo tên trường; `Idempotency-Key` nếu thiếu header; `body` nếu JSON hỏng). Hiển thị lỗi cho khách, **không retry nguyên trạng**. Có thể gửi lại bản đã sửa **với cùng Idempotency-Key** |
| 401 | `invalid_api_key`, `application_inactive`, `invalid_signature`, `invalid_timestamp`, `timestamp_expired`, `signature_not_configured` | Kiểm tra key/secret, đồng hồ server (NTP), cách ký. Không retry |
| 403 | `ip_not_allowed`, `https_required` | IP server website chưa nằm trong allowlist / gọi bằng http |
| 404 | `not_found` | Sai đường dẫn |
| 409 | `conflict` | `Idempotency-Key` đã dùng với **body khác**, hoặc yêu cầu cùng key đang được xử lý. Không retry với body khác – tạo key mới cho lần submit mới |
| 413 | `payload_too_large` | Body > 256 KB |
| 415 | – | Thiếu `Content-Type: application/json` |
| 422 | (mã nghiệp vụ) | Vi phạm quy tắc nghiệp vụ (ví dụ `productCode` không tồn tại) |
| 429 | `rate_limited` | Vượt `RateLimitPerMinute` của ứng dụng. Chờ đúng số giây trong header `Retry-After` |
| 5xx | `server_error` | Lỗi tạm thời – retry |

## 6. Idempotency & retry

- Sinh `Idempotency-Key` (UUID) **khi người dùng bấm gửi**, lưu cùng bản ghi submit ở website (hoặc trong job queue), dùng lại cho mọi lần retry của **cùng** submit.
- Retry khi: lỗi mạng/timeout (đặt timeout 10 giây), HTTP 429 (theo `Retry-After`), HTTP 5xx. Backoff gợi ý: 1s, 2s, 4s rồi đưa vào hàng đợi nền (ví dụ 1 phút, 5 phút, 15 phút, 1 giờ) tối đa 24 giờ.
- Không retry 400/401/403/404/409/413/415/422 – ghi log và cảnh báo đội vận hành.
- Nếu CRM tạm thời không truy cập được, website **vẫn báo thành công cho khách** và đưa submit vào hàng đợi gửi lại (không làm mất lead).
- Key được giữ vĩnh viễn trong CRM (theo từng ứng dụng). Yêu cầu bị từ chối (400/401/403/429) **không** chiếm key.

## 7. Quy tắc đồng ý (consent) & dữ liệu cá nhân

- Checkbox nhận marketing **mặc định không tích**; chỉ gửi `marketingConsent: true` khi khách tự tích. Gửi kèm `consentText` đúng nguyên văn đang hiển thị (CRM lưu nguyên payload làm bằng chứng đồng ý cùng thời điểm, IP server).
- Lead không đồng ý vẫn được tư vấn theo yêu cầu (giao dịch), nhưng CRM sẽ không gửi nội dung marketing cho họ.
- Không gửi mật khẩu, token, số thẻ, OTP… vào bất kỳ trường nào. CRM tự che (`***`) các trường có tên dạng `password`, `secret`, `token`, `apiKey`, `otp`… trước khi lưu log.
- Hiển thị liên kết chính sách bảo mật bên cạnh form.

## 8. Sự kiện từ website → CRM (`POST /api/integration/v1/webhook/events`)

Dùng cho những gì xảy ra **sau** khi đăng ký: kích hoạt dùng thử, tạo tài khoản, khách cập nhật thông tin.

```json
{
  "eventId": "6d0c2a8e-8f5b-4b0b-9b8a-2f0f4c2f1d11",
  "eventType": "trial.activated",
  "occurredAt": "2026-12-18T10:02:11+07:00",
  "data": { "externalRef": "tenant-abc", "email": "binh@abc.com.vn", "phone": "0987654321", "plan": "TRIAL_14D", "trialEndsAt": "2027-01-01" }
}
```

| Trường | Quy tắc |
|---|---|
| `eventId` | Bắt buộc, duy nhất phía website, 1–100 ký tự `[A-Za-z0-9._:-]`. CRM chống trùng theo (ứng dụng, `eventId`) |
| `eventType` | Bắt buộc, chữ thường. CRM xử lý: `trial.activated`, `account.created`, `customer.updated`. Loại khác được lưu với trạng thái `ignored` (không lỗi) |
| `occurredAt` | Tùy chọn, ISO-8601 |
| `data` | Object tùy chọn. CRM tìm lead theo `data.externalRef` (của chính website), rồi `data.email`, `data.phone` |

`Idempotency-Key` tùy chọn (mặc định dùng `eventId`). Phản hồi **200**:

```json
{ "requestId": 1290, "eventId": "6d0c2a8e-...", "status": "processed", "duplicate": false, "idempotentReplay": false }
```

`status`: `processed` (đã ghi hoạt động vào lead và kích hoạt automation `website.event_received`), `ignored` (loại sự kiện chưa hỗ trợ).
`trial.activated` còn chuyển bản ghi dùng thử (mục 12) đang `REQUESTED` của website sang `ACTIVE` (tìm theo `data.externalRef` rồi lead):
ngày bắt đầu = `occurredAt` (giờ Việt Nam), ngày kết thúc = `data.trialEndsAt` nếu có, ngược lại cộng số ngày dùng thử; `data.instanceUrl` được lưu làm instance.
`duplicate: true` khi `eventId` đã nhận trước đó. Lỗi và retry như mục 5–6.

## 8b. Phản hồi của khách (`POST /api/integration/v1/message-replies`)

Dành cho cổng nhận thư, Zalo OA relay hoặc bộ chuyển tiếp SMS chiều về: báo cho CRM khi khách **trả lời** email / Zalo / SMS. Phản hồi được lưu
vào lịch sử hoạt động của lead/khách hàng, gắn với chiến dịch đã gửi (nếu tìm được) và đánh thức các quy trình đang ở bước "Chờ phản hồi".
Xác thực và chữ ký như mục 3.

```json
{ "channel": "EMAIL", "from": "binh@abc.com.vn", "messageId": "<CAF=abc@mail.gmail.com>", "inReplyTo": "STUB-EMAIL-123",
  "receivedAt": "2026-12-18T10:02:11+07:00", "subject": "Re: Demo HrOnline", "text": "Chúng tôi muốn hẹn lịch demo." }
```

| Trường | Quy tắc |
|---|---|
| `channel` | Bắt buộc: `EMAIL`, `ZALO` hoặc `SMS` |
| `from` | Bắt buộc: email người gửi (EMAIL) hoặc số điện thoại Việt Nam (ZALO/SMS) |
| `messageId` | Khuyến nghị, 1–200 ký tự ASCII; CRM chống trùng theo (ứng dụng, `messageId`) |
| `inReplyTo` | Tùy chọn: mã tin nhắn nhà cung cấp của tin CRM đã gửi (để gắn đúng chiến dịch) |
| `receivedAt` | Tùy chọn, ISO-8601, không ở tương lai, không quá 1 năm |
| `subject`, `text` | Tùy chọn; `subject` ≤ 300 ký tự, CRM chỉ lưu 1000 ký tự đầu của `text` |

Phản hồi **201** (mới) hoặc **200** (trùng `messageId`):

```json
{ "replyId": 57, "duplicate": false, "channel": "EMAIL", "sender": "binh@abc.com.vn", "leadId": 1290, "contactId": null, "customerId": null,
  "campaignId": 12, "wokenExecutions": 1 }
```

## 9. Đồng bộ ngược CRM → website (callback)

Khi admin bật **SyncEnabled** và nhập **callback URL** (`https://`), CRM gửi `POST` tới URL đó mỗi khi trạng thái của lead do website đó gửi thay đổi.
Callback chỉ chứa thông tin tối thiểu, **không** có giá trị hợp đồng, giá, ghi chú nội bộ hay người phụ trách.

Headers:

| Header | Giá trị |
|---|---|
| `X-XFlow-Event` | Loại sự kiện CRM, ví dụ `opportunity.stage_changed` |
| `X-XFlow-Delivery` | ID lần gửi (dùng để chống xử lý trùng) |
| `X-XFlow-Origin` | Luôn là `crm` |
| `X-Timestamp`, `X-Signature` | Ký **đúng thuật toán mục 3**, dùng **callback secret** (admin lấy qua *Rotate callback secret*), `METHOD=POST`, `path` = path của callback URL của bạn |

Body:

```json
{
  "eventId": "crm-evt-98211",
  "event": "opportunity.stage_changed",
  "occurredAt": "2026-12-20T03:15:00Z",
  "externalRef": "tenant-abc",
  "leadCode": "LD0001287",
  "productLine": "HRONLINE",
  "status": "demo",
  "statusLabel": "Demo sản phẩm"
}
```

| `status` | Ý nghĩa | Phát sinh từ |
|---|---|---|
| `received` | Đã tiếp nhận yêu cầu | lead → NEW |
| `contacted` | Đã liên hệ | lead → CONTACTED |
| `consulting` | Đang tư vấn | lead → NURTURING; cơ hội ở giai đoạn đầu (NEW…CONSULTED) |
| `qualified` | Đã xác định nhu cầu | lead → QUALIFIED |
| `not_qualified` | Chưa phù hợp | lead → UNQUALIFIED |
| `converted` | Đã chuyển thành cơ hội | `lead.converted` |
| `demo` | Demo sản phẩm | cơ hội → DEMO |
| `proposal` | Đang báo giá / đề xuất | cơ hội → QUOTING / QUOTE_SENT / NEGOTIATION |
| `contract_pending` | Chờ ký hợp đồng | cơ hội → AWAITING_SIGNATURE |
| `won` | Đã chốt | `opportunity.won` / cơ hội → WON |
| `closed_lost` | Đã đóng | cơ hội → LOST |
| `contract_signed` | Đã ký hợp đồng | `contract.signed` |
| `payment_confirmed` | Đã xác nhận thanh toán | `payment.confirmed` |
| `deployment` | Sẵn sàng triển khai | `contract.deployment_ready` |

Danh sách sự kiện có thể chọn (`SyncEvents`, mặc định tất cả): `lead.status_changed`, `lead.converted`, `opportunity.stage_changed`,
`opportunity.won`, `contract.signed`, `payment.confirmed`, `contract.deployment_ready`. Website nên bỏ qua `status` lạ (có thể bổ sung sau).

Yêu cầu với endpoint callback của website:

1. Đọc **raw body** trước khi parse JSON, xác thực chữ ký + timestamp (±300 s). Sai → trả 401.
2. Chống trùng theo `X-XFlow-Delivery` hoặc `eventId` (CRM có thể gửi lại).
3. Trả **2xx trong 10 giây**; xử lý nặng thì đưa vào hàng đợi.
4. Ngoài 2xx, CRM thử lại sau 1 phút, 5 phút, 15 phút, 1 giờ, rồi mỗi 6 giờ; sau **8 lần** thất bại chuyển `DEAD` (admin có thể gửi lại thủ công). Callback không theo redirect.
5. **Chống vòng lặp**: thay đổi do callback gây ra trên website **không** được gửi ngược lại CRM như một sự kiện mới. CRM cũng không bao giờ gửi callback cho thay đổi bắt nguồn từ chính website đó.

Ví dụ Next.js (App Router) – `app/api/crm-callback/route.ts`:

```ts
import { verifyCallback } from '@/lib/xflow-crm-client';

export async function POST(req: Request) {
  const raw = Buffer.from(await req.arrayBuffer());
  const ok = verifyCallback(process.env.XFLOW_CRM_CALLBACK_SECRET!, new URL(req.url).pathname, raw,
    req.headers.get('x-timestamp'), req.headers.get('x-signature'));
  if (!ok) return new Response('invalid signature', { status: 401 });

  const deliveryId = req.headers.get('x-xflow-delivery')!;
  const evt = JSON.parse(raw.toString('utf8')) as { externalRef?: string; leadCode: string; status: string; statusLabel: string };
  // if (await alreadyProcessed(deliveryId)) return new Response(null, { status: 204 });
  // await updateRegistrationStatus(evt.externalRef, evt.status, evt.statusLabel);  // KHÔNG gửi sự kiện ngược lại CRM
  return new Response(null, { status: 204 });
}
```

PHP: `XFlowCrmClient::verifyCallback(getenv('XFLOW_CRM_CALLBACK_SECRET'), parse_url($_SERVER['REQUEST_URI'], PHP_URL_PATH), file_get_contents('php://input'), $_SERVER['HTTP_X_TIMESTAMP'] ?? null, $_SERVER['HTTP_X_SIGNATURE'] ?? null)`.
C#: `XFlowCrmClient.VerifyCallback(secret, Request.Path, rawBodyBytes, Request.Headers["X-Timestamp"], Request.Headers["X-Signature"])`.

## 10. Code mẫu gửi lead

### TypeScript – Next.js (server)

Sao chép `sdk/typescript/xflow-crm-client.ts` vào `lib/` (không phụ thuộc gói ngoài, Node 18+).

```ts
// app/api/lead/route.ts  – form trên trình duyệt POST tới route này, KHÔNG gọi CRM trực tiếp
import { randomUUID } from 'node:crypto';
import { XFlowCrmClient, XFlowCrmError } from '@/lib/xflow-crm-client';

const crm = new XFlowCrmClient({
  baseUrl: process.env.XFLOW_CRM_BASE_URL!, apiKey: process.env.XFLOW_CRM_API_KEY!, hmacSecret: process.env.XFLOW_CRM_HMAC_SECRET!,
});

export async function POST(req: Request) {
  const form = await req.json();
  const idempotencyKey = form.submissionId ?? randomUUID();   // sinh ở client khi bấm gửi để double-click không tạo 2 lead
  try {
    const r = await crm.submit('demo-requests', {
      fullName: form.fullName, phone: form.phone, email: form.email, companyName: form.companyName,
      needs: form.needs, message: form.message,
      landingPage: req.headers.get('referer') ?? undefined,
      utm: form.utm, marketingConsent: form.consent === true,
      consentText: form.consent === true ? 'Tôi đồng ý nhận thông tin sản phẩm và ưu đãi từ xFlow AI.' : undefined,
      registeredAt: new Date().toISOString(),
    }, idempotencyKey);
    return Response.json({ ok: true, ref: r.leadCode });
  } catch (e) {
    if (e instanceof XFlowCrmError && e.status === 400) return Response.json({ ok: false, errors: e.errors }, { status: 400 });
    // lỗi tạm thời: lưu vào hàng đợi gửi lại với cùng idempotencyKey, vẫn báo thành công cho khách
    console.error('CRM submit failed', e instanceof XFlowCrmError ? e.code : e);
    return Response.json({ ok: true });
  }
}
```

### PHP

```php
require __DIR__ . '/XFlowCrmClient.php';
$crm = new XFlowCrmClient(getenv('XFLOW_CRM_BASE_URL'), getenv('XFLOW_CRM_API_KEY'), getenv('XFLOW_CRM_HMAC_SECRET'));
try {
    $r = $crm->submit('pricing-requests', [
        'fullName' => $_POST['full_name'], 'phone' => $_POST['phone'], 'email' => $_POST['email'] ?? null,
        'companyName' => $_POST['company'] ?? null, 'utm' => ['source' => $_COOKIE['utm_source'] ?? null],
        'marketingConsent' => isset($_POST['consent']),
        'consentText' => isset($_POST['consent']) ? 'Tôi đồng ý nhận thông tin từ ConBase.' : null,
    ], $_POST['submission_id']);
    echo json_encode(['ok' => true, 'ref' => $r['leadCode']]);
} catch (XFlowCrmException $e) {
    http_response_code($e->getCode() === 400 ? 400 : 200);
    echo json_encode(['ok' => $e->getCode() !== 400, 'errors' => $e->problem['errors'] ?? null]);
}
```

### C# (.NET)

```csharp
builder.Services.AddSingleton(new XFlowCrmOptions { ApiKey = cfg["XFlowCrm:ApiKey"]!, HmacSecret = cfg["XFlowCrm:HmacSecret"]! });
builder.Services.AddHttpClient<XFlowCrmClient>(c => { c.BaseAddress = new Uri(cfg["XFlowCrm:BaseUrl"]!); c.Timeout = TimeSpan.FromSeconds(10); });

var result = await crm.SubmitAsync("trial-requests", new { fullName, email, phone, companyName, employeeCount, externalRef = tenantId }, submissionId);
await crm.SendEventAsync(Guid.NewGuid().ToString(), "trial.activated", new { externalRef = tenantId, email }, DateTimeOffset.UtcNow);
```

## 11. Webhook đăng ký (CRM → website, nhiều URL / nhiều loại sự kiện)

Ngoài callback URL mặc định (mục 9), mỗi ứng dụng có thể có nhiều **webhook đăng ký**: tab *Webhook đăng ký* của ứng dụng
(`GET/POST /api/v1/integration/applications/{id}/subscriptions`, `PUT …/subscriptions/{subId}`). Mỗi webhook có tên, URL `https://`,
danh sách sự kiện, bật/tắt và **secret ký riêng** (`xws_…`, trả một lần khi tạo hoặc khi *Tạo lại secret*).

| Sự kiện | `status` có thể nhận |
|---|---|
| `lead.status_changed`, `lead.converted`, `opportunity.stage_changed`, `opportunity.won`, `contract.signed`, `payment.confirmed`, `contract.deployment_ready` | như bảng mục 9 |
| `project.status_changed` | `project_pending`, `project_kickoff`, `project_survey`, …, `project_uat`, `project_acceptance`, `project_go_live`, `project_warranty`, `project_completed`, `project_on_hold`, `project_cancelled` |
| `trial.status_changed` | `trial_requested`, `trial_active`, `trial_extended`, `trial_expired`, `trial_converted`, `trial_cancelled` |
| `license.status_changed` | `license_issued`, `license_active`, `license_suspended`, `license_revoked`, `license_expired` |
| `customer.account_provisioned` | `account_provisioned` – CRM cấp tài khoản cổng khách hàng |
| `customer.account_status_changed` | `account_active`, `account_disabled`, `account_deleted` |
| `integration.ping` | gửi khi admin bấm *Gửi thử* (không cần chọn) |

Danh sách đầy đủ kèm nhãn tiếng Việt: `GET /api/v1/integration/catalog` hoặc trang *Tài liệu API tích hợp*.
Sự kiện được gửi cho ứng dụng **liên quan** tới đối tượng: ứng dụng đã gửi lead / dùng thử / bản quyền đó, hoặc mọi ứng dụng từng gửi lead của khách hàng đó.

Header giống mục 9, thêm `X-XFlow-Subscription: <id>`; chữ ký dùng **secret của webhook**, `path` = path của URL webhook. Body:

```json
{
  "eventId": "crm-evt-99120", "event": "trial.status_changed", "occurredAt": "2026-12-21T02:00:00Z",
  "application": "hronline", "externalRef": "tenant-abc", "leadCode": "LD0001290", "customerCode": "KH000431", "productLine": "HRONLINE",
  "status": "trial_active", "statusLabel": "Đang dùng thử",
  "data": { "trialCode": "TR000017", "productCode": "HRO-CLOUD", "plan": "PRO", "instanceRef": "https://abc.hronline.vn", "startDate": "2026-12-21", "endDate": "2027-01-04" }
}
```

`data` theo loại: hợp đồng/thanh toán (`contractCode`), dự án (`projectCode`), dùng thử (`trialCode`, `productCode`, `plan`, `instanceRef`, `startDate`, `endDate`), bản quyền (`licenseCode`, `productCode`, `keyLast4`, `activatedDomain`, `instanceId`, `activatedAt`, `expiresAt`); lead/cơ hội: `null`; tài khoản khách hàng (`accountRef` = `PA-{id}`, `accountStatus` = `ACTIVE` / `DISABLED` / `DELETED`) – **không** gửi
email, tên hay số điện thoại của tài khoản; website dùng `customerCode` / `externalRef` để ánh xạ và tự khóa/mở tài khoản phía mình.
Sự kiện tài khoản chỉ phát cho tài khoản cổng khách hàng (`UserType = CUSTOMER`) khi được tạo, bật/tắt (chỉ khi trạng thái thực sự đổi) hoặc xóa.
Retry, `DEAD`, chống trùng, chống vòng lặp như mục 9. Tab *Lịch sử gửi* (`GET /api/v1/integration/sync-logs?applicationId=&subscriptionId=`) cho phép
**gửi lại** (`POST /api/v1/integration/sync-logs/{id}/redeliver`): bản ghi đã `SENT` được nhân bản thành lần gửi mới (`redeliveryOfId`), bản ghi lỗi được đưa lại hàng đợi.

## 12. Dùng thử sản phẩm (trial)

`POST /api/integration/v1/trial-requests` (scope `trial.write`) nhận thêm `trialDays` (1–90, mặc định 14), `trialPlan` (≤ 50 ký tự) và `productCode`.
CRM tạo lead **và** một bản ghi dùng thử `REQUESTED`; phản hồi 201 có thêm `"trialCode": "TR000017"` (gửi lại cùng `Idempotency-Key` trả lại cùng mã).

Vòng đời: `REQUESTED → ACTIVE` (website gửi `trial.activated` hoặc nhân viên *Kích hoạt*) → `EXPIRED` (tự động mỗi giờ khi qua ngày kết thúc, người phụ trách nhận thông báo)
→ có thể *Gia hạn* (`trial_extended`) hoặc *Chuyển sang mua* (`CONVERTED`, gắn hợp đồng cùng khách hàng) / *Hủy* (`CANCELLED`, cần lý do).
Mỗi thay đổi phát `trial.status_changed` tới webhook đăng ký. Nhân viên quản lý ở tab *Dùng thử sản phẩm* của khách hàng và thẻ trên trang lead
(API `GET/POST /api/v1/trials`, `POST /api/v1/trials/{id}/activate|extend|convert|cancel`, quyền `trials.manage`).

## 13. Kích hoạt bản quyền

Sau khi hợp đồng được ký, người có quyền `licenses.manage` vào tab *Kích hoạt bản quyền* của hợp đồng → *Cấp mã kích hoạt* cho dòng `LICENSE`/`UPGRADE`
(tùy chọn: chỉ cho một ứng dụng, ngày hết hạn – mặc định ngày kết thúc hợp đồng với gói thuê bao). Mã dạng `XFL-XXXXX-XXXXX-XXXXX-XXXXX`
(CRM lưu hash + bản mã hóa; *Xem mã* được ghi audit). Website / phần mềm của khách gửi:

```json
// POST /api/integration/v1/licenses/activate   (scope license.activate)
{ "activationKey": "XFL-AB2CD-EF3GH-JK4LM-NP5QR", "instanceId": "tenant-abc-prod", "domain": "hr.abc.com.vn" }
// POST /api/integration/v1/licenses/verify     (scope license.read)
{ "activationKey": "XFL-AB2CD-EF3GH-JK4LM-NP5QR", "instanceId": "tenant-abc-prod" }
```

Phản hồi 200: `{ "licenseCode", "valid", "status", "statusLabel", "productCode", "productLine", "domain", "instanceId", "activatedAt", "expiresAt" }`.
Kích hoạt lại cùng `instanceId` là idempotent. Lỗi 422: `license_already_activated` (đã gắn instance khác – CRM phải *Gỡ liên kết domain*),
`license_not_active` (tạm khóa / thu hồi), `license_expired`; 404 khi mã sai hoặc mã chỉ dành cho ứng dụng khác. `activationKey` được che trong nhật ký request.
*Tạm khóa / Mở khóa / Thu hồi / Gỡ liên kết* và hết hạn tự động đều phát `license.status_changed`.

## 14. Tra cứu trạng thái khách hàng

`GET /api/integration/v1/customers/status?externalRef=tenant-abc` (hoặc `?email=`; scope `customer.read`; ký với `path` **không gồm query string**)
trả về trạng thái của các đăng ký **do chính ứng dụng gửi**, không có dữ liệu nội bộ (người phụ trách, điểm, giá trị, ghi chú):

```json
{ "found": true,
  "registrations": [{ "leadCode": "LD0001290", "externalRef": "tenant-abc", "requestType": "trial", "status": "qualified", "statusLabel": "Đã xác định nhu cầu", "registeredAt": "2026-12-18T03:00:00Z" }],
  "trials": [{ "trialCode": "TR000017", "status": "trial_active", "statusLabel": "Đang dùng thử", "productCode": "HRO-CLOUD", "plan": "PRO", "startDate": "2026-12-21", "endDate": "2027-01-04" }],
  "licenses": [] }
```

404 khi không có đăng ký nào khớp.

## 14b. Gửi dữ liệu sử dụng sản phẩm (`POST /api/integration/v1/usage`, scope `usage.write`)

Sản phẩm (bản cloud / máy chủ của khách) hoặc website quản trị gửi định kỳ **số người dùng đang hoạt động** cho từng sản phẩm / phân hệ khách đang dùng.
CRM dùng số liệu này cho điểm sức khỏe khách hàng (yếu tố "Ít người dùng thực tế") và gợi ý bán thêm khi khách sắp vượt số lượng bản quyền.
Ký như các endpoint khác; cấp scope `usage.write` cho ứng dụng tại **Hệ thống → Ứng dụng tích hợp**. Không cần `Idempotency-Key`: gửi lại đúng
`measuredAt` của cùng sản phẩm được nhận ra là trùng và không ghi hai lần.

```json
{ "taxCode": "0312345678", "externalRef": "tenant-abc", "measuredAt": "2026-12-18T17:00:00Z",
  "items": [ { "productCode": "HRO-CLOUD", "activeUsers": 182 }, { "productCode": "HRO-CLOUD", "moduleCode": "PAYROLL", "activeUsers": 95 } ] }
```

| Trường | Bắt buộc | Quy tắc |
|---|---|---|
| `taxCode` / `externalRef` | ít nhất một | `taxCode` (≤ 20) là mã số thuế khách hàng trong CRM; `externalRef` (≤ 200) là mã mà **chính ứng dụng này** đã gửi khi đăng ký lead / dùng thử (đã chuyển thành khách hàng). Gửi cả hai mà trỏ tới hai khách khác nhau → 422 `customer_mismatch`. |
| `measuredAt` | không | ISO 8601, mặc định thời điểm nhận; không ở tương lai (cho phép lệch 5 phút), không cũ hơn 1 năm. |
| `items[]` | có | 1–100 mục; mỗi cặp `productCode` + `moduleCode` chỉ xuất hiện một lần. |
| `items[].productCode` | có | Mã sản phẩm trong CRM (≤ 50, không phân biệt hoa thường). |
| `items[].moduleCode` | không | Mã phân hệ (≤ 50); bỏ trống = toàn bộ sản phẩm. |
| `items[].activeUsers` | có | Số nguyên 0..1.000.000. |

**200 OK**:

```json
{ "accepted": true, "measuredAt": "2026-12-18T17:00:00Z", "applied": 1, "historyOnly": 0,
  "items": [ { "productCode": "HRO-CLOUD", "moduleCode": null, "activeUsers": 182, "status": "applied" },
             { "productCode": "HRO-CLOUD", "moduleCode": "PAYROLL", "status": "not_installed", "message": "…" } ] }
```

`status` của từng mục: `applied` (số liệu mới nhất, đã cập nhật), `history_only` (cũ hơn số liệu hiện có, chỉ lưu lịch sử), `duplicate` (đã nhận
đúng lần đo này), `not_installed` (khách không có sản phẩm / phân hệ đang hiệu lực). Lỗi: 400 `validation_failed` (xem `errors`, ví dụ
`items[0].activeUsers`), 404 không tìm thấy khách hàng, 422 `customer_mismatch`, 403 `insufficient_scope` khi ứng dụng không có scope `usage.write`. CRM không trả về
dữ liệu nội bộ (điểm sức khỏe, người phụ trách).

## 15. Checklist trước khi go-live

- [ ] Key/secret chỉ nằm trong biến môi trường server; đã chạy test vector (mục 3) với code ký của mình.
- [ ] `GET /api/integration/v1/ping` trả 200 từ server production (IP đã nằm trong allowlist nếu có).
- [ ] Mỗi submit có `Idempotency-Key` riêng, giữ nguyên khi retry; có hàng đợi gửi lại cho lỗi 429/5xx/timeout.
- [ ] Form có validate phía client (SĐT hoặc email) nhưng vẫn xử lý lỗi 400 từ CRM.
- [ ] Checkbox đồng ý marketing mặc định không tích, gửi kèm `consentText`.
- [ ] Gửi UTM, `landingPage`, `referrer`, `externalRef` để CRM đo hiệu quả kênh và đồng bộ ngược.
- [ ] (Nếu nhận callback) endpoint https, xác thực chữ ký, chống trùng, trả 2xx < 10 s, không gửi ngược sự kiện do callback gây ra.
- [ ] Website chỉ được cấp đúng scope cần dùng; quy trình xoay key dùng `overlapHours` để không gián đoạn.
- [ ] (Nếu dùng OAuth2) token được cache tới gần `expires_in`, lấy lại khi 401; vẫn ký HMAC bằng secret của key đã lấy token; xử lý `slow_down` (429, `Retry-After`).
- [ ] (Nếu dùng webhook đăng ký) đã bấm *Gửi thử* thành công và xử lý được `status` lạ (bỏ qua an toàn).

## 16. Kết nối nguồn dữ liệu AI Lead Discovery (Discovery > Sources)

Mỗi nguồn là một connector riêng (`IDiscoveryConnector`). Màn hình **Discovery > Nguồn dữ liệu** (quyền `discovery.manage`) cho phép
bật/tắt, nhập cấu hình và khóa bí mật (lưu mã hóa AES-GCM bằng `Security:DataEncryptionKey`, chỉ hiển thị dạng `********1234`, không ghi
vào audit log), đặt **giới hạn yêu cầu/phút** và **hạn mức yêu cầu/ngày** (ngày Việt Nam), bấm **Kiểm tra kết nối** (gọi thật tới nhà
cung cấp với cấu hình đang nhập, kể cả khóa chưa lưu, và hiển thị nguyên văn lỗi của nhà cung cấp + mã HTTP) và xem **Thống kê & nhật ký**
(lượt gọi, yêu cầu tính hạn mức, kết quả, lỗi theo ngày; nhật ký từng yêu cầu). Nguồn chưa có khóa hiển thị “Chưa cấu hình”, không bật
được và chiến dịch dùng nó dừng với lỗi `source_not_configured` — hệ thống không bao giờ sinh dữ liệu giả.

| Nguồn | Nhà cung cấp & cách lấy khóa | Cấu hình | Khóa bí mật |
|---|---|---|---|
| `GOOGLE_PLACES` | Google Cloud: bật **Places API (New)**, tạo API key giới hạn theo API + IP máy chủ | `languageCode`, `regionCode`, `pageSize`, `costPerRequest` | `apiKey` |
| `SEARCH_ENGINE` | `provider=GOOGLE_CSE`: tạo Programmable Search Engine (tìm trên toàn web) lấy **cx**, bật *Custom Search JSON API* lấy API key (100 truy vấn/ngày miễn phí, sau đó tính phí theo Google; Google đã thông báo hạn chế API này với khách hàng mới – kiểm tra tình trạng hiện hành trên Google Cloud trước khi chọn). `provider=BING`: Bing Web Search API v7 (`Ocp-Apim-Subscription-Key`; Microsoft đã thông báo ngừng Bing Search API năm 2025 – chỉ dùng nếu tài khoản còn hiệu lực hoặc có endpoint tương thích, khai báo qua `endpoint`). `provider=BRAVE`: Brave Search API (header `X-Subscription-Token`, có gói miễn phí) | `provider`, `searchEngineId` (cx, bắt buộc với Google), `querySuffix` (mặc định “công ty”), `pageSize`, `maxPagesPerQuery`, `language`, `country`, `excludeDomains` (danh bạ/báo/tuyển dụng không phải website doanh nghiệp), `endpoint` (tùy chọn), `costPerRequest` | `apiKey` |
| `BUSINESS_REGISTRY` | `provider=VIETQR`: API tra cứu doanh nghiệp theo MST của VietQR `GET https://api.vietqr.io/v2/business/{mst}` (header `x-client-id`/`x-api-key` khi tài khoản VietQR yêu cầu). `provider=GENERIC`: bất kỳ API dữ liệu doanh nghiệp VN trả phí trả JSON (khai báo đường dẫn và tên trường) | `provider`, `baseUrl` (https), `verifyTaxCodes` (tự xác minh MST tìm được từ website/nguồn khác), GENERIC: `lookupPath` (`/companies/{taxCode}`), `searchPath` (`/companies?q={query}&province={province}&page={page}&size={pageSize}`), `itemsPath`, `itemPath`, `apiKeyHeader`, `apiKeyPrefix`, `firstPage`, `fieldName`, `fieldTaxCode`, `fieldAddress`, `fieldProvince`, `fieldPhone`, `fieldEmail`, `fieldWebsite`, `fieldIndustry`, `fieldEmployees`, `fieldStatus`, `fieldUrl` | `apiKey` (GENERIC bắt buộc), `clientId` (VietQR) |
| `FILE_IMPORT` | File CSV/XLSX do người dùng tải lên (danh bạ có bản quyền, danh sách hội viên hiệp hội, dữ liệu đối tác) | `maxRows` (≤ 5000, mặc định 2000), `maxRowsWithWebsiteCheck` (mặc định 200) | — |
| `WEBSITE_ANALYZER` | Trang chủ công khai của doanh nghiệp (tuân thủ robots.txt) | `timeoutSeconds`, `maxBytes` | — |
| `RECRUITMENT_FEED`, `ASSOCIATION_FEED`, `FORUM_FEED`, `PARTNER_FEED` | API / feed JSON được cấp phép (nền tảng tuyển dụng có API cho đối tác, danh sách hội viên hiệp hội, diễn đàn có API chính thức, dữ liệu đối tác theo thỏa thuận chia sẻ). Một connector chung `JsonFeedConnector` | `url` (https, có thể dùng `{query}`, `{keyword}`, `{province}`, `{needs}`, `{businessType}`, `{page}`, `{pageSize}`, `{offset}`, `{cursor}`), `method` (GET/POST) + `bodyTemplate` (JSON), `authHeader` (mặc định `Authorization`), `authPrefix` (mặc định `Bearer` với Authorization), `itemsPath`, `fieldName`, `fieldTaxCode`, `fieldAddress`, `fieldProvince`, `fieldPhone`, `fieldEmail`, `fieldWebsite`, `fieldIndustry`, `fieldEmployees`, `fieldStatus`, `fieldUrl`, `fieldId`, `paginationMode` (PAGE / OFFSET / CURSOR + `nextCursorPath`), `firstPage`, `pageSize`, `maxPagesPerQuery`, `costPerRequest` | `apiKey` |

Lưu ý tuân thủ: chỉ dùng API có giấy phép; không scrape các trang (ví dụ trang tra cứu MST, danh bạ) có điều khoản cấm thu thập tự động —
vì vậy `masothue.com`, `trangvangvietnam.com`… nằm trong `excludeDomains` mặc định và chỉ được tra cứu qua API của nhà cung cấp. Kiểm tra
điều khoản lưu trữ dữ liệu của từng nhà cung cấp trước khi bật.

**Hạn mức**: trước mỗi yêu cầu CRM kiểm tra `DailyQuota` (tổng yêu cầu trong ngày) và `RateLimitPerMinute`. Hết hạn mức ngày → lần chạy
dừng với lý do `SOURCE_QUOTA`, chiến dịch vẫn RUNNING và chạy tiếp vào ngày hôm sau; vượt giới hạn/phút (phải chờ > 5 giây) →
`SOURCE_RATE_LIMIT`. Kiểm tra kết nối khi hết hạn mức trả 422 `source_quota_exceeded` / `source_rate_limited`. Nên đặt hạn mức thấp hơn
hạn mức của nhà cung cấp (ví dụ 100/ngày cho gói miễn phí Google Custom Search).

**Nhập file**: trong trang chiến dịch bấm **Nhập từ file** → chọn file → CRM gợi ý ghép cột theo tiêu đề (tên công ty, MST, địa chỉ,
tỉnh/thành, điện thoại, email, website, ngành nghề, số nhân sự, URL nguồn), xem trước 50 dòng đầu với lỗi từng ô và kết quả kiểm tra trùng
(khách hàng, lead, kết quả discovery trước đó, dòng lặp trong file) → **Nhập**. Dòng lỗi bị loại và liệt kê theo số dòng; dòng hợp lệ
thành kết quả chờ duyệt (nguồn `FILE_IMPORT`), nhập lại cùng file không tạo trùng.

### 16.1. Facebook, LinkedIn và mạng xã hội

Facebook và LinkedIn **không** phải là nguồn dữ liệu của AI Lead Discovery. Điều khoản của hai nền tảng cấm thu thập tự động (scraping),
và API chính thức của họ không cung cấp danh sách doanh nghiệp để tìm khách hàng. CRM không đăng nhập thay người dùng, không vượt CAPTCHA,
không đọc trang hồ sơ; website mạng xã hội không được nhận làm “website mục tiêu” của chiến dịch và bị loại khỏi kết quả tìm kiếm web. Nếu
doanh nghiệp có thỏa thuận dữ liệu hợp pháp (ví dụ LinkedIn Sales Navigator / đối tác dữ liệu cung cấp file hoặc API theo hợp đồng), hãy
đưa dữ liệu vào qua **Nhập từ file** hoặc cấu hình nguồn `PARTNER_FEED` với API của đối tác đó.

### 16.2. Kiểm tra doanh nghiệp cho lead từ website và file nhập

Lead mới từ website (`sourceChannel = WEBSITE`) hoặc từ file nhập (`IMPORT`) được kiểm tra **sau khi** đã lưu (không làm chậm API nhận
lead): phân tích website của lead (hoặc tên miền email công ty) bằng `WEBSITE_ANALYZER`, rồi kiểm tra MST (trên form hoặc công bố trên
website) trong `BUSINESS_REGISTRY`. Trường trống (MST, địa chỉ, tên công ty, ngành) chỉ được bổ sung từ dữ liệu đã xác minh; mọi kết quả
ghi vào nhật ký bổ sung thông tin của lead. Nguồn chưa bật → dòng “skipped: not configured”; hết hạn mức → “skipped: quota”. Website gửi
lead không cần làm gì thêm.

---

## 17. Email platform: nhà cung cấp gửi email và webhook sự kiện gửi

Phần này dành cho quản trị viên CRM (không phải nhóm website). Màn hình: **Tự động hóa > Nền tảng email** (`/email`, quyền `messaging.manage`).

### 17.1. Nhà cung cấp

| Nhà cung cấp | Kênh cấu hình (`messaging/providers/{channel}`) | Trường | Cách gửi |
|---|---|---|---|
| SMTP | `email` | host, port, security, username, password, fromEmail … | MimeKit qua SMTP |
| SendGrid | `email_sendgrid` | `apiKey` (bí mật), `webhookVerificationKey` (public key ECDSA của Signed Event Webhook), `baseUrl` (mặc định `https://api.sendgrid.com`) | `POST /v3/mail/send`, mã log gửi trong `custom_args.xflow_id` |
| Amazon SES | `email_ses` | `accessKeyId`, `secretAccessKey` (bí mật), `region` (mặc định `ap-southeast-1`), `configurationSet`, `snsTopicArn` | SES v2 `POST /v2/email/outbound-emails` (raw MIME), ký AWS Signature V4, tag `xflow_id` |
| Mailgun | `email_mailgun` | `apiKey` (bí mật), `webhookSigningKey` (bí mật), `baseUrl` (`https://api.mailgun.net` hoặc `https://api.eu.mailgun.net`) | `POST /v3/{domain}/messages`, biến `v:xflow_id` |

Khóa được mã hóa AES-GCM trong `core.Settings` như các nhà cung cấp khác; đổi trường endpoint (`baseUrl`, `region`) cần quyền
`settings.manage` và xóa các bí mật đã lưu. Nhà cung cấp dùng cho một email được chọn theo **tên miền gửi mặc định**: chưa có
tên miền gửi nào thì hệ thống dùng SMTP như trước. Nút *Gửi thử* của SendGrid/SES/Mailgun cần một tên miền gửi dùng nhà cung cấp đó.

### 17.2. Tên miền gửi và DNS

1. *Tên miền gửi > Thêm tên miền*: tên miền (ví dụ `mail.xflow.vn`), nhà cung cấp, email người gửi (thuộc tên miền), tên người gửi, reply-to.
   Với SMTP nhập thêm SPF include của máy chủ gửi (ví dụ `_spf.google.com`) và DKIM selector.
2. SendGrid/SES/Mailgun: bấm **Đồng bộ với nhà cung cấp** — CRM đăng ký tên miền ở nhà cung cấp (SendGrid domain authentication,
   SES email identity với Easy DKIM, Mailgun domain) và lưu các bản ghi DKIM/return-path nhà cung cấp yêu cầu.
3. Khai báo tại DNS các bản ghi hiển thị (nút sao chép tên và giá trị). Hệ thống luôn yêu cầu:
   - **SPF** (TXT tại tên miền): một bản ghi `v=spf1` duy nhất chứa `include:` của máy chủ SMTP, `include:sendgrid.net`, `include:amazonses.com` hoặc `include:mailgun.org`;
   - **DKIM**: CNAME/TXT do nhà cung cấp cấp (hoặc `{selector}._domainkey` với SMTP);
   - **DMARC** (TXT tại `_dmarc.{tên miền}`): gợi ý `v=DMARC1; p=none; rua=mailto:dmarc-reports@{tên miền}` rồi nâng dần lên `quarantine`/`reject`.
4. **Kiểm tra DNS**: tra cứu DNS thật (DnsClient, không cache; máy chủ DNS cấu hình bằng `Email:DnsServers`) từng bản ghi và
   hỏi lại nhà cung cấp; tất cả bản ghi bắt buộc đúng (và nhà cung cấp xác nhận) thì tên miền chuyển `VERIFIED`, ngược lại `FAILED` với cột *Đang có* hiển thị giá trị tìm thấy.
5. **Chặn gửi marketing**: khi `Email:RequireVerifiedDomainForMarketing=true` (mặc định) email MARKETING (chiến dịch, workflow
   marketing) chỉ được gửi khi tên miền gửi mặc định đã `VERIFIED`: lên lịch chiến dịch trả `422 sending_domain_unverified`, chiến dịch đang chạy
   bị tạm dừng với lý do, các lần gửi khác được ghi nhật ký `BLOCKED` / `DOMAIN_UNVERIFIED`. Email giao dịch không bị chặn.

### 17.3. Webhook sự kiện gửi (delivered / bounce / complaint)

URL công khai (không cần đăng nhập, xác thực bằng chữ ký của nhà cung cấp; giới hạn kích thước `Email:WebhookMaxBodyBytes`):

| Nhà cung cấp | URL | Cấu hình ở nhà cung cấp | Xác thực |
|---|---|---|---|
| SendGrid | `https://{máy chủ CRM}/api/public/email-events/sendgrid` | Settings > Mail Settings > Event Webhook: chọn delivered, bounce, dropped, deferred, spamreport, open, click, unsubscribe; bật **Signed Event Webhook** và dán *Verification Key* vào `webhookVerificationKey` | ECDSA P-256/SHA-256 trên `timestamp + body` (header `X-Twilio-Email-Event-Webhook-Signature`, `X-Twilio-Email-Event-Webhook-Timestamp`), lệch giờ tối đa `Email:WebhookToleranceMinutes` |
| Amazon SES | `https://{máy chủ CRM}/api/public/email-events/ses` | Configuration set > Event destination **Amazon SNS** (Delivery, Bounce, Complaint, Open, Click, Reject); tạo subscription HTTPS của topic tới URL — CRM tự xác nhận subscription; nhập ARN của topic vào `snsTopicArn` | Chữ ký SNS (SignatureVersion 1 SHA1withRSA / 2 SHA256withRSA) bằng chứng chỉ tải từ `https://sns.{region}.amazonaws.com/…`; `TopicArn` phải trùng `snsTopicArn` |
| Mailgun | `https://{máy chủ CRM}/api/public/email-events/mailgun` | Sending > Webhooks: delivered, permanent_fail, temporary_fail, complained, unsubscribed, opened, clicked; nhập *HTTP webhook signing key* vào `webhookSigningKey` | HMAC-SHA256(`timestamp + token`) dạng hex, lệch giờ tối đa `Email:WebhookToleranceMinutes` |

Chữ ký sai hoặc thiếu khóa → `401`; nội dung không đọc được → `400`; thành công → `200 {received, applied, duplicates}`.
Mỗi sự kiện được lưu một lần (`mkt.EmailProviderEvents`, khóa trùng theo nhà cung cấp + mã sự kiện), ghép với nhật ký gửi
(`xflow_id` hoặc message id của nhà cung cấp) để cập nhật `DELIVERED` / `OPENED` / `CLICKED` / `BOUNCED`, thời điểm tương ứng và loại bounce.

### 17.4. Bounce và danh sách chặn

- **Hard bounce** và **khiếu nại spam** → địa chỉ vào danh sách chặn ngay (`mkt.EmailSuppressions`, lý do `HARD_BOUNCE` / `COMPLAINT`).
- **Soft bounce** được đếm theo địa chỉ (mỗi email gửi tính một lần); đạt giới hạn (mặc định 3, chỉnh 1–20 ở *Chính sách bounce*) → chặn với lý do `SOFT_BOUNCE_LIMIT`.
- Sự kiện *unsubscribe* từ nhà cung cấp được ghi vào danh sách hủy đăng ký của CRM.
- Quản trị viên có thể chặn thủ công (`MANUAL`) hoặc bỏ chặn (bắt buộc nhập lý do); mọi thao tác ghi `core.AuditLogs`.
- Mọi email (giao dịch, marketing, gửi thử) tới địa chỉ bị chặn đều **không gửi** và được ghi nhật ký `BLOCKED` / `SUPPRESSED`.

### 17.5. Trình thiết kế email và AI

- Mẫu EMAIL có thể soạn bằng khối (tiêu đề, văn bản, ảnh, nút, cột, đường kẻ, khoảng trống, chân trang bắt buộc có liên kết hủy đăng ký
  `{{unsubscribeUrl}}`) tại `/email/templates/{id}`. Máy chủ sinh HTML dạng bảng responsive và bản văn bản thuần (multipart/alternative) từ thiết kế
  (`DesignJson`); HTML do client gửi lên không được dùng. Trường dữ liệu dùng cú pháp `{{tenTruong}}` (danh sách: `GET /api/v1/email/merge-fields`).
- Trợ lý AI (soạn mới / viết lại / rút gọn / dịch Việt↔Anh) dùng nhà cung cấp AI đã cấu hình (Anthropic), kiểm tra hạn mức AI ngày của tổ chức và ghi
  `ai.UsageLedger` với nguồn `EMAIL_TEMPLATE`. Câu trả lời tự thêm trường dữ liệu không có trong nội dung gốc bị từ chối (`ai_invalid_answer`).
- Migration `1041_Email_Template_Seeds.sql` thêm các mẫu ví dụ (giới thiệu HRONLINE/CONBASE/LANDCORE, mời demo, nhắc lịch tư vấn,
  nhắc ký hợp đồng, nhắc thanh toán, hướng dẫn triển khai, chăm sóc sau nghiệm thu; tiếng Việt và tiếng Anh) nếu mã mẫu chưa tồn tại.

---

# Phụ lục A. Zalo Official Account (ZNS, webhook, tin khách trả lời)

Màn hình: **Tự động hóa → Zalo OA** (`/messaging/zalo`, quyền `messaging.manage`).

## A.1 Cấu hình ứng dụng Zalo

1. Tạo ứng dụng trên Zalo for Developers, liên kết với Official Account, bật quyền gửi ZNS / quản lý tin nhắn.
2. Trong **Cấu hình kênh gửi tin → Zalo** nhập: `appId`, `appSecret`*, `oaSecretKey`* (khóa bí mật OA dùng xác thực webhook), `oaName`.
   `apiUrl`, `templateApiUrl` (mặc định `https://business.openapi.zalo.me/template`) và `oauthUrl` (mặc định `https://oauth.zaloapp.com/v4/oa`)
   là trường endpoint: chỉ người có `settings.manage` được đổi, đổi thì các secret đã lưu bị xóa. (* = lưu mã hóa, API chỉ trả bản che.)
3. Khai báo **Callback URL** của ứng dụng: `https://<crm>/messaging/zalo/callback` (đúng origin của giao diện CRM).
4. Khai báo **Webhook URL**: `https://<crm>/api/public/messaging/zalo/webhook` (giá trị hiển thị sẵn trên màn hình; cần `Messaging:PublicBaseUrl`).
   Bật các sự kiện: `user_received_message`, `user_send_*`, `follow`, `unfollow`, `user_submit_info`.

## A.2 Kết nối OA (OAuth v4 + PKCE) và vòng đời token

- **Kết nối OA** → `POST /api/v1/messaging/zalo/connect {redirectUri}` tạo `code_verifier` (lưu mã hóa) + `state` dùng một lần, hiệu lực 15 phút,
  rồi chuyển người dùng tới `oauth.zaloapp.com/v4/oa/permission?app_id&redirect_uri&code_challenge&state`.
- Zalo chuyển về `/messaging/zalo/callback?code&state&oa_id`; trang gọi `POST /api/v1/messaging/zalo/oauth-callback`. State chỉ dùng được một lần,
  phải cùng người dùng đã bấm kết nối; sai/hết hạn → 422 `zalo_oauth_state_invalid`.
- Access token (≈25 giờ) và refresh token (3 tháng, dùng một lần) được **mã hóa** trong `mkt.ZaloOaConnections`.
- Worker `ZaloOaTokenWorker` (mỗi `ZaloSms:TokenWorkerIntervalMinutes` = 10 phút) làm mới token khi còn dưới `ZaloSms:RefreshBeforeMinutes` (120) phút;
  việc làm mới được khóa bằng applock nên không bao giờ dùng một refresh token hai lần. Khi gửi ZNS mà token đã hết hạn, hệ thống làm mới ngay trong request.
- Làm mới lỗi → trạng thái `REFRESH_FAILED` (hoặc `EXPIRED` khi access token đã hết hạn), lưu lỗi, **gửi thông báo `MESSAGING_ALERT` một lần**
  cho người có `messaging.manage`. Quản trị viên bấm *Làm mới token* hoặc *Kết nối lại*. Có thể dùng access token nhập tay (`accessToken`) nếu chưa kết nối OAuth.

## A.3 Mẫu ZNS

- *Đồng bộ từ Zalo* (`POST messaging/zalo/templates/sync`) gọi `GET {templateApiUrl}/all` và `/info/v2?template_id=` cho từng mẫu; lưu trạng thái
  (ENABLE/PENDING_REVIEW/REJECT/DISABLE), chất lượng (HIGH/MEDIUM/LOW), đơn giá, danh sách tham số (kiểu, bắt buộc, độ dài). Mẫu không còn trên Zalo được đánh dấu không dùng được.
- *Ánh xạ biến*: mỗi tham số ZNS gán một biến CRM (`{{contactName}}`, `{{contractCode}}`, `{{amount}}`, `{{dueDate}}`, `{{startAt}}`…) hoặc giá trị cố định.
  Lưu ánh xạ tạo/cập nhật mẫu tin kênh ZALO (`MessageTemplates`, mã do bạn đặt, `ProviderTemplateId` = id ZNS) để quy trình tự động và nhắc lịch dùng.
- Khi gửi, dữ liệu được kiểm tra với mẫu đã duyệt: thiếu tham số bắt buộc, tham số lạ, vượt độ dài, mẫu không ở trạng thái ENABLE → tin `FAILED` với lỗi rõ ràng, không gọi Zalo.

## A.4 Webhook Zalo (`POST /api/public/messaging/zalo/webhook`, không cần đăng nhập)

- Chữ ký: header `X-ZEvent-Signature: mac=<sha256 hex>` với `sha256(appId + rawBody + timestamp + oaSecretKey)` (`timestamp` lấy trong body).
  Sai chữ ký → 401; chưa cấu hình `appId`/`oaSecretKey` → 503; body > 256 KB → 413.
- Chống trùng: mỗi payload (SHA-256) chỉ xử lý một lần (`mkt.ProviderCallbacks`); gửi lại trả 200 `{"outcome":"DUPLICATE"}`.
- `user_received_message` → nhật ký tin (`mkt.MessageDeliveryLogs`, theo `msg_id`) chuyển `DELIVERED`, ghi nhận Zalo user id ↔ số điện thoại.
- `user_send_*` → lưu `mkt.InboundMessages`, tìm người gửi (tin Zalo gần nhất gửi tới user/số đó, kể cả người nhận chiến dịch; sau đó liên hệ, rồi lead theo SĐT),
  ghi **hoạt động ZALO** trên lead/khách hàng và phát sự kiện **`message.replied`** (dùng làm trigger trong quy trình tự động). Không xác định được người gửi thì vẫn lưu, hiển thị ở tab *Tin khách trả lời*.

# Phụ lục B. SMS (eSMS.vn, SpeedSMS): brandname, callback trạng thái, ngân sách, OTP

## B.1 Cấu hình
`messaging.sms`: `apiKey`*, `secretKey`*, `brandname` (CSKH), `smsType` (2 = CSKH), `marketingBrandname` + `marketingSmsType` (mặc định 1 = quảng cáo),
`dailyLimit`, `apiUrl`. Tin MARKETING dùng brandname/loại tin quảng cáo nếu có, còn lại dùng brandname CSKH.

## B.2 Callback trạng thái eSMS
Mỗi tin gửi kèm `CallbackUrl = {PublicBaseUrl}/api/public/messaging/esms/callback?t=<HMAC theo id tin>`. eSMS gọi lại (GET hoặc POST) với
`SMSID`, `SendStatus` (5 = đã nhận → `DELIVERED`; 4/6 = lỗi → `FAILED`), `TotalPrice` (cập nhật chi phí thực). Token sai → 401. Chống trùng như webhook Zalo.

## B.3 Ngân sách SMS tháng
Màn hình **SMS & chi phí** (`/messaging/sms`): ngân sách tháng (VND), số tin tối đa/tháng, đơn giá ước tính mỗi phần tin (GSM 160/153 ký tự,
Unicode 70/67), ngưỡng cảnh báo %. Chi phí ước tính được ghi khi gửi, thay bằng `TotalPrice` khi eSMS báo về. Khi vượt ngân sách hoặc số tin:
tin **MARKETING bị chặn** (`BLOCKED SMS_BUDGET`); tin **TRANSACTIONAL vẫn gửi** và được ghi audit `sms.over_budget_transactional`.
Thông báo `MESSAGING_ALERT` khi đạt ngưỡng cảnh báo và khi đạt 100% (mỗi mốc một lần mỗi tháng). Tháng tính theo giờ Việt Nam.

## B.4 OTP xác minh số điện thoại (cổng khách hàng)
Hồ sơ cổng khách hàng có thẻ *Số điện thoại & nhắc lịch*: `POST /api/v1/portal/phone/otp {phone}` gửi mã 6 số (mẫu SMS `OTP_VERIFY`),
`POST /api/v1/portal/phone/verify {code}` xác minh. Mã chỉ lưu dạng HMAC, hết hạn sau `ZaloSms:OtpLengthMinutes` (5) phút, tối đa
`OtpMaxAttempts` (5) lần nhập; gửi lại sau `OtpResendSeconds` (60s); tối đa `OtpMaxPerPhonePerHour` (5) mã/số/giờ và `OtpMaxPerUserPerDay` (10) mã/người/ngày
(→ 422 `otp_rate_limited`). Nội dung mã không được ghi vào nhật ký tin.

## B.5 Nhắc lịch hẹn & hạn thanh toán cho khách hàng
- Đồng ý nhận tin theo từng liên hệ: nhân viên (nút chuông trong danh sách liên hệ, `PUT /api/v1/contacts/{id}/reminder-preferences`, quyền `customers.update`)
  hoặc khách tự bật trên cổng sau khi xác minh số (`PUT /api/v1/portal/phone/reminders`). Kênh: `ZALO_THEN_SMS` (mặc định), `ZALO`, `SMS`.
- Cấu hình chung (`messaging.customerReminders`): bật/tắt, nhắc lịch hẹn trước N giờ (mặc định 24), nhắc hạn thanh toán trước N ngày (mặc định 3, 0), ngôn ngữ.
- Bộ quét nhắc lịch của workspace chạy kèm: lịch hẹn loại APPOINTMENT/MEETING/DEMO/CONSULT có liên hệ đã đồng ý; đợt thanh toán còn nợ của hợp đồng
  gửi cho mọi liên hệ của khách hàng đã bật nhắc hạn thanh toán. Mẫu: `CUSTOMER_APPOINTMENT_REMINDER`, `CUSTOMER_PAYMENT_REMINDER` (SMS có sẵn; Zalo cần ánh xạ mẫu ZNS cùng mã).
  Mỗi mốc chỉ gửi một lần (khóa chống trùng); Zalo lỗi/chưa cấu hình thì gửi SMS khi kênh là `ZALO_THEN_SMS`.
- Từ bản này bộ quét chỉ phát sự kiện `contact.appointment_reminder_due` / `contact.payment_reminder_due`; workflow hệ thống `CUSTOMER_APPOINTMENT_REMINDER_FLOW` /
  `CUSTOMER_PAYMENT_REMINDER_FLOW` gửi tin (xem AUTOMATION_GUIDE mục 10). Liên hệ có thêm lựa chọn **Thông báo dịch vụ** (`serviceNotices`) — đồng ý nhận Zalo/SMS về
  hợp đồng đã ký, tiến độ triển khai, ticket hỗ trợ, gia hạn và chăm sóc khách hàng; dùng trong workflow qua `optIn.service`.

## B.6 Nhà cung cấp SMS thứ hai (SpeedSMS) và định tuyến
- Mọi tin SMS đi qua `SmsProviderRouter` (`ISmsProvider`), chọn adapter theo cài đặt `messaging.sms.routing` (`{"provider":"ESMS"|"SPEEDSMS"}`, mặc định ESMS).
  Màn hình **Kênh gửi** có thẻ *Nhà cung cấp SMS đang dùng*: `GET /api/v1/messaging/sms/providers` (trạng thái từng nhà cung cấp, URL callback SpeedSMS),
  `PUT /api/v1/messaging/sms/providers/active {provider}` (quyền `messaging.manage`; mã lạ → 400; nhà cung cấp chưa cấu hình → 422 `sms_provider_not_configured`; ghi audit `messaging.sms_provider_changed`).
- Cấu hình SpeedSMS (`PUT /api/v1/messaging/providers/sms_speedsms`, khóa `messaging.sms.speedsms`): `accessToken`* (mã hóa), `sender` (brandname / đầu số),
  `smsType` (2 = CSKH, 3 = brandname, 4 = số cố định, 5 = app Android, 6 = số 10 chữ số), `marketingSender` (brandname cho tin MARKETING), `dailyLimit` (500), `apiUrl`
  (mặc định `https://api.speedsms.vn/index.php/sms/send`, chỉ https, đổi địa chỉ cần quyền `settings.manage`). Nút *Gửi thử* gửi một tin thật qua đúng SpeedSMS.
- Gọi API: `POST apiUrl`, Basic auth `accessToken:x`, body `{"to":["84…"],"content","sms_type","sender"}`. Thành công `{"status":"success","data":{"tranId","totalPrice","invalidPhone":[]}}`
  → log `SENT`, `Provider=SPEEDSMS`, `ProviderMessageId=tranId`, chi phí = `totalPrice` (hoặc ước tính theo ngân sách). `status=error` / số không hợp lệ / 401-403 → `FAILED` (không thử lại);
  lỗi mạng / 5xx → thử lại theo cơ chế chung.
- Báo cáo trạng thái: khai báo trong trang quản trị SpeedSMS URL `{PublicBaseUrl}/api/public/messaging/speedsms/callback?t=<token HMAC>` (hiển thị trên thẻ định tuyến).
  Body JSON `{"type":"report","tranId","phone","status"}`: `status=0` → `DELIVERED`, khác 0 → `FAILED`. Token sai → 401; JSON lỗi → 400; trùng payload → `DUPLICATE`;
  không tìm thấy tin (Channel SMS, Provider SPEEDSMS, `tranId` + số) → `UNMATCHED`. Callback ghi vào `mkt.ProviderCallbacks` (Provider `SPEEDSMS`).
