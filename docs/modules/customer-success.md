# Module: Customer Success — Customer 360, Installed base, Điểm sức khỏe, Rủi ro rời bỏ, Bán thêm

Code: `Core/CustomerSuccess/CustomerSuccessCodes.cs` (mã, cấu hình, `HealthScorer`), `Infrastructure/CustomerSuccess` (`InstalledBase`, `InstalledBaseSyncHandler`,
`CustomerHealthService`, `Customer360Service`, `UpsellService`, `CustomerHealthWorker`), `Infrastructure/Ai/Tools/CustomerSuccessTools.cs`,
`Api/Controllers/CustomerSuccess/CustomerSuccessController.cs`. Registration: `Modules/CustomerSuccessModule.cs` (`AddCustomerSuccessModule` trong `Program.cs`).
Migration: `0940_Customer_Success.sql` (schema `cs`). Frontend: tab **Customer 360** trên trang khách hàng (`components/customerSuccess/Customer360Panel.tsx`),
trang `/customer-success` (`pages/customerSuccess/CustomerSuccessPage.tsx`, menu nhóm Hỗ trợ), i18n namespace `customerSuccess`.

## 1. Dữ liệu (migration 0940)
| Bảng | Nội dung |
|---|---|
| `cs.CustomerProducts` | Installed base: 1 dòng / dòng hợp đồng (`ContractItemId` unique) loại LICENSE/UPGRADE của hợp đồng SIGNED/IN_PROGRESS/COMPLETED/LIQUIDATED. Sản phẩm, phân hệ, dòng sản phẩm, loại bản quyền (`LicenseModel` của sản phẩm), số lượng + đơn vị, `ActiveUsers` (ghi nhận tay, kèm người/lúc cập nhật), ngày hiệu lực (`StartDate`/`EndDate` của hợp đồng), `GoLiveDate` (từ dự án), `Status` ACTIVE/EXPIRED, `RowVersion`. |
| `cs.CustomerHealth` | Snapshot điểm sức khỏe mới nhất / khách hàng: `Score` 0–100, `Band`, điểm/mức trước đó, `BandChangedAt`, `FactorsJson`, các chỉ số thô (công nợ quá hạn, ticket mở, vi phạm SLA, CSAT, dự án trễ, số ngày chưa liên hệ, dịch vụ sắp hết hạn), `ComputedAt`. |
| `cs.CustomerHealthHistory` | Lịch sử điểm (ghi khi điểm hoặc mức thay đổi). |
| `core.Settings` key `customerSuccess.health` | Trọng số & ngưỡng (JSON) — seed giá trị mặc định. |

Backfill: migration tạo installed base cho mọi hợp đồng đã ký hiện có. Quyền mới: `customer_success.view` (ADMIN, EXECUTIVE, SALES_MANAGER, SALES_STAFF,
PROJECT_MANAGER, SUPPORT, ACCOUNTANT), `customer_success.manage` (ADMIN, SALES_MANAGER).

## 2. Installed base (đồng bộ tự động)
- `InstalledBaseSyncHandler` (outbox, tên `customer_success.installed_base`) xử lý:
  - `contract.status_changed` → `InstalledBase.SyncContractAsync` (MERGE theo hợp đồng): hợp đồng có hiệu lực → thêm/cập nhật dòng; LIQUIDATED hoặc hết `EndDate` → `EXPIRED`;
    hợp đồng bị huỷ/không còn ở trạng thái hợp lệ → xoá dòng. Audit `INSTALLED_BASE_SYNCED`.
  - `project.status_changed` sang GO_LIVE/WARRANTY/COMPLETED → ghi `GoLiveDate` (ngày go-live thực tế của dự án, theo `VietnamTime`) cho các dòng của hợp đồng gắn dự án. Audit `INSTALLED_BASE_GO_LIVE`.
  - Sau đồng bộ tính lại điểm sức khỏe của khách hàng.
- Worker quét định kỳ gọi `RefreshStatusesAsync` (chuyển ACTIVE → EXPIRED khi hết hạn, và ngược lại nếu gia hạn).
- `PUT /customer-success/installed-products/{id}/usage` ghi nhận số người dùng thực tế (0..1.000.000 hoặc `null` để xoá, `rowVersion` tuỳ chọn → 409 khi xung đột). Audit `INSTALLED_PRODUCT_USAGE`. Hệ thống chưa có API đo lượng sử dụng từ sản phẩm nên số này do CS/triển khai nhập.

### 2b. Dữ liệu sử dụng từ API (migration `1132_Customer_Product_Usage.sql`)
- Sản phẩm / website của khách gửi số người dùng đang hoạt động qua API công khai `POST /api/integration/v1/usage` (scope `usage.write`, xem `docs/INTEGRATION_GUIDE.md` mục 14b; `Infrastructure/CustomerSuccess/ProductUsageService.cs`).
- Khách hàng được xác định bằng mã số thuế và/hoặc `externalRef` mà **chính ứng dụng** đã đăng ký (lead hoặc dùng thử đã chuyển thành khách hàng); hai cách trỏ tới hai khách khác nhau, hoặc `externalRef` khớp nhiều khách → 422 `customer_mismatch`; không tìm thấy → 404.
- Mỗi mục (`productCode`, `moduleCode` tuỳ chọn, `activeUsers` 0..1.000.000) gắn vào dòng installed base ACTIVE mới nhất của sản phẩm/phân hệ (ưu tiên LICENSE). Mọi lần đo được lưu ở `cs.CustomerProductUsage` (nguồn API/MANUAL, thời điểm đo, ứng dụng gửi; gửi lại đúng lần đo của cùng ứng dụng → `duplicate`, không ghi hai lần). Lần đo **mới nhất** cập nhật `cs.CustomerProducts.ActiveUsers` (+ `ActiveUsersSource`, `ActiveUsersMeasuredAt`); lần đo cũ hơn chỉ lưu lịch sử (`history_only`). Sản phẩm khách không dùng → `not_installed`.
- Ghi nhận tay (`PUT installed-products/{id}/usage`) cũng ghi một dòng lịch sử nguồn MANUAL. Customer 360 hiển thị nhãn "API" khi số liệu đến từ API.
- Có cập nhật → audit `CUSTOMER_USAGE_REPORTED` (entity `CUSTOMER`) và tính lại điểm sức khỏe; số liệu này dùng cho yếu tố `LOW_USAGE` và gợi ý bán thêm `NEAR_LICENCE_LIMIT`.
- Kiểm thử: `tests/XFlow.Crm.Tests/CustomerSuccess/ProductUsageApiTests.cs`.

## 3. Điểm sức khỏe
`Score = 100 − Σ(trọng số × mức độ)`, mức độ mỗi yếu tố 0..1, tổng trọng số phải = 100 (`HealthScorer`, thuần, có unit test).

| Yếu tố | Trọng số mặc định | Nguồn dữ liệu → mức độ |
|---|---|---|
| `OVERDUE_DEBT` | 25 | `sales.vReceivables` quá hạn: tối thiểu 0,25 khi có nợ quá hạn, tăng theo số ngày quá hạn lâu nhất / `overdueDaysForFullPenalty` (60). |
| `SLA_BREACHES` | 15 | Ticket đang quá hạn SLA hoặc đã vi phạm SLA trong `slaLookbackDays` (90) / `slaBreachesForFullPenalty` (3). |
| `OPEN_TICKETS` | 10 | Ticket chưa RESOLVED/WAITING_CONFIRMATION/CLOSED / `openTicketsForFullPenalty` (5). |
| `LOW_CSAT` | 15 | CSAT trung bình trong `csatLookbackDays` (180) dưới `csatTarget` (4): (target − avg)/(target − 1). Không có đánh giá → 0. |
| `LATE_PROJECTS` | 15 | Dự án trễ (`DeliveryFilters.ProjectLate`) hoặc RED → 1; chỉ AMBER → 0,5. |
| `INACTIVITY` | 10 | Số ngày từ hoạt động gần nhất (`crm.Activities`, hoặc ngày tạo khách): tuyến tính từ `inactivityWarnDays` (30) đến `inactivityFullDays` (90). |
| `LOW_USAGE` | 0 (tắt) | Tỷ lệ người dùng thực tế / số lượng bản quyền thấp nhất trong các dòng LICENSE đang hiệu lực (số lượng > 0) có số liệu cập nhật trong `usageLookbackDays` (90): dưới `lowUsageThresholdPercent` (30 %) → (ngưỡng − tỷ lệ)/ngưỡng. Không có số liệu → 0. Mặc định trọng số 0 để điểm của khách không đổi cho tới khi quản trị viên chủ động chia lại trọng số (tổng vẫn phải = 100). |
| `EXPIRING_SERVICES` | 10 | Hợp đồng có bảo hành/bảo trì hết hạn trong `expiringWithinDays` (60) mà chưa có hợp đồng khác gia hạn → 1. |

Mức: `HEALTHY` ≥ `healthyMinScore` (70), `AT_RISK` ≥ `atRiskMinScore` (40), còn lại `CRITICAL`. `licenceUsageThresholdPercent` (90) dùng cho gợi ý bán thêm.
Chỉ dùng cột bảo hành/bảo trì có sẵn trên hợp đồng (`WarrantyEndDate`, `MaintenanceEndDate`).

Tính lại: worker `CustomerHealthWorker` (cấu hình `CustomerSuccess:HealthScanIntervalMinutes`, mặc định 360; chạy khi `Workers:Enabled`), sau đồng bộ installed base,
theo yêu cầu (`POST .../customers/{id}/health/recompute`, `POST .../health/recompute`). Khách được chấm: ACTIVE hoặc đã có hợp đồng đã ký.

Khi **mức thay đổi** (so với lần trước, lần đầu coi như HEALTHY): audit `CUSTOMER_HEALTH_CHANGED`, phát sự kiện outbox **`customer.health_changed`**
(đã thêm vào `EventTypes.Triggerable` và `AutomationCatalog` nên dùng được trong Automation) với payload
`{ customer{…}, customerId, fromBand, toBand, score, previousScore, worsened, daysSinceLastContact, overdueAmount, factors[] }`; khi xấu đi gửi thông báo
`CUSTOMER_HEALTH_CHANGED` cho người phụ trách khách hàng (link `/customers/{id}`). Tính lại không đổi gì thì không ghi gì (idempotent).

## 4. API (`/api/v1/customer-success`)
| Method & path | Quyền | Mô tả |
|---|---|---|
| `GET customers/{id}/360` | `customers.view` (+ phạm vi dữ liệu) | Customer 360 một lần gọi: khách hàng, sức khỏe (`customer_success.view`), mua hàng (báo giá `quotations.view`, hợp đồng `contracts.view`), tài chính (`receivables.view`/`payments.view`: tổng phải thu, đã thu, quá hạn, đợt chưa thu, thanh toán gần đây), sản phẩm đang dùng, dịch vụ & hạn (`contracts.view`; ACTIVE/EXPIRING/EXPIRED/UPCOMING), dự án (`projects.view` + quy tắc truy cập dự án), ticket + trạng thái SLA + CSAT (`tickets.view`). Phần không có quyền trả `null`. Khách hàng ngoài phạm vi → 404; tài khoản portal → 403. |
| `GET customers/{id}/installed-products` | `customers.view` | Installed base của khách. |
| `PUT installed-products/{id}/usage` | `customer_success.manage` | Ghi nhận người dùng thực tế. |
| `GET customers/{id}/health` | `customer_success.view` | Snapshot + yếu tố + 30 điểm lịch sử (tính ngay nếu chưa có). |
| `POST customers/{id}/health/recompute` | `customer_success.manage` | Tính lại một khách. |
| `POST health/recompute` | `customer_success.manage` | Quét toàn bộ → `{customers, bandChanges, installedProductStatusChanges}`. |
| `GET health?band=&ownerUserId=&riskOnly=&search=&page=&sortBy=` | `customer_success.view` | Danh sách rủi ro rời bỏ (mặc định AT_RISK + CRITICAL, điểm thấp nhất trước; `riskOnly=false` lấy tất cả). Sort: `score`, `customerName`, `overdueAmount`, `computedAt`, `daysSinceLastContact`. |
| `GET health/summary` | `customer_success.view` | Số khách theo mức. |
| `GET settings` / `PUT settings` | view / manage | Trọng số & ngưỡng; 400 khi tổng trọng số ≠ 100 hoặc ngưỡng sai thứ tự/miền. Audit `SETTINGS_UPDATED`. |
| `GET upsell?kind=&productLine=&customerId=&search=` | `customer_success.view` | Gợi ý bán thêm: `MISSING_PRODUCT` (khách đã dùng một dòng sản phẩm nhưng chưa có sản phẩm phần mềm khác cùng dòng), `MISSING_MODULE` (khách mua sản phẩm theo phân hệ nhưng còn thiếu phân hệ đang bán), `NEAR_LICENCE_LIMIT` (người dùng thực tế ≥ ngưỡng % số lượng bản quyền). Bỏ khách CHURNED và gợi ý đã có cơ hội đang mở cùng khách + sản phẩm. |
| `POST upsell/opportunities` | `customer_success.view` + `opportunities.create` | Tạo cơ hội (giai đoạn NEW) qua `OpportunityService` → 201. 404 khách ngoài phạm vi; 422 `upsell_opportunity_exists`, `upsell_not_applicable`. Audit `UPSELL_OPPORTUNITY_CREATED`. |

Mọi truy vấn khách hàng áp `DataScopeFilter` theo người phụ trách khách hàng.

## 5. AI
Tool chỉ đọc `customer_health` (agent Sales, Support, Management; cần `customer_success.view`): trả điểm, mức, các yếu tố và chỉ số của một khách hàng trong phạm vi dữ liệu — dùng để AI giải thích nguy cơ không gia hạn.

## 6. Giao diện
- **Customer 360** (tab trên trang khách hàng): thẻ sức khỏe (điểm, mức, bảng yếu tố trọng số/điểm trừ/giá trị, nút Tính lại), thanh toán & công nợ, sản phẩm đang dùng (sửa số người dùng nếu có quyền manage), dịch vụ & thời hạn, mua hàng, dự án, ticket & SLA/CSAT. Phần không có quyền hiện thông báo.
- **/customer-success**: tab Rủi ro rời bỏ (ô tổng theo mức, lọc mức, tìm kiếm, tính lại tất cả), Cơ hội bán thêm (lọc loại/dòng sản phẩm, tạo cơ hội rồi mở cơ hội vừa tạo), Cấu hình điểm sức khỏe (chỉ sửa với quyền manage, chặn lưu khi tổng trọng số ≠ 100).

## 7. Kiểm thử
`backend/tests/XFlow.Crm.Tests/CustomerSuccess/CustomerSuccessTests.cs` (scorer unit tests + API/integration), smoke test tool AI trong `Ai/AiAgentTests.cs`,
`frontend/src/pages/customerSuccess/CustomerSuccess.test.tsx`.
