# UAT PLAN — xFlow AI CRM

Kế hoạch kiểm thử chấp nhận người dùng (User Acceptance Testing) trước khi go-live. Kịch bản bám theo **PHẦN XVIII — 7 luồng nghiệp vụ end-to-end** của đặc tả và theo từng vai trò hệ thống (`sec.Roles`). Kết quả mỗi kịch bản ghi vào bảng theo dõi (mục 7); biên bản ký ở mục 8.

## 1. Phạm vi và nguyên tắc

- Môi trường: **staging** triển khai đúng như production theo [DEPLOYMENT_GUIDE](DEPLOYMENT_GUIDE.md) (Docker Compose, HTTPS, worker bật, backup + monitoring bật), cơ sở dữ liệu riêng, không dùng chung với production.
- Dữ liệu: dữ liệu thật đã ẩn danh hoá hoặc dữ liệu do người kiểm thử nhập qua giao diện/API trong buổi UAT. Không nạp dữ liệu mẫu bằng SQL; danh mục sản phẩm, bảng giá, mẫu tin nhắn, SLA, checklist triển khai do chủ nghiệp vụ cấu hình như khi vận hành thật.
- Kênh gửi tin: email dùng nhà cung cấp thật với tên miền staging (hoặc hộp thư nội bộ); Zalo OA / SMS dùng tài khoản thử của nhà cung cấp; chỉ gửi tới địa chỉ/số điện thoại của nhóm UAT.
- Tích hợp website: mỗi website (xflow.vn, hronline.vn, conbase.vn, landcore.vn) có một ứng dụng tích hợp riêng trên staging; form đăng ký staging của website trỏ tới API staging.
- AI: dùng khoá API thật với ngân sách token thấp (AI → Cấu hình).
- Ngoài phạm vi: kiểm thử tải (xem [TEST_REPORT](TEST_REPORT.md) §Performance), kiểm thử bảo mật xâm nhập.

## 2. Vai trò và tài khoản kiểm thử

Quản trị tạo mỗi vai trò một tài khoản tại **Hệ thống → Người dùng** (`/system/users`), bật 2FA cho ADMIN. Khách hàng có tài khoản Customer Portal gắn với khách hàng UAT.

| Vai trò (mã) | Người thực hiện | Màn hình chính |
|---|---|---|
| Quản trị (ADMIN) | IT/Quản trị hệ thống | `/system/*`, `/integration/*`, `/messaging/providers`, `/ai/settings` |
| Ban lãnh đạo (EXECUTIVE) | Giám đốc | `/` dashboard điều hành, `/reports`, `/ai` (Management) |
| Sales Manager / Sales Staff / Presales | Phòng kinh doanh | `/leads`, `/opportunities`, `/quotations`, `/contracts`, `/tasks`, `/renewals` |
| Marketing Manager / Staff | Phòng marketing | `/discovery/*`, `/marketing/*`, `/email`, `/messaging/templates` |
| Kế toán (ACCOUNTANT) | Phòng kế toán | `/payments`, `/payments/bank-transactions`, `/receivables` |
| Project Manager / Consultant / Developer / Tester | Phòng triển khai | `/projects`, `/dashboard/projects` |
| Support / Trưởng nhóm hỗ trợ | Phòng hỗ trợ | `/tickets`, `/change-requests`, `/sla-policies`, `/kb` |
| Customer Admin / Customer User | Khách hàng | `/portal` (dự án, ticket, kho tri thức) |

## 3. Tiêu chí bắt đầu / kết thúc

**Bắt đầu:** CI xanh (backend, frontend, E2E); staging chạy bản build sẽ phát hành; `/health` = Healthy; backup service healthy; nhà cung cấp email/Zalo/SMS kiểm tra kết nối thành công; người kiểm thử đã có tài khoản.

**Kết thúc:** 100% kịch bản mức **Bắt buộc** đạt; không còn lỗi mức Nghiêm trọng/Cao mở; lỗi mức Trung bình có kế hoạch xử lý được chủ nghiệp vụ chấp nhận; biên bản mục 8 đã ký.

**Mức lỗi:** Nghiêm trọng (mất/sai dữ liệu, sai phân quyền, sai tiền, luồng không đi tiếp được) · Cao (chức năng chính sai, có cách vòng) · Trung bình (sai hiển thị/thông báo, chức năng phụ) · Thấp (giao diện, chính tả).

## 4. Kịch bản theo luồng nghiệp vụ (PHẦN XVIII)

Mỗi bước ghi mã `Lx.y`. "Kiểm tra" là kết quả mong đợi phải quan sát được trên giao diện (và audit log khi có ghi chú).

### Luồng 1 — Tìm kiếm khách hàng (Marketing, Sales) — Bắt buộc

| Mã | Bước | Kết quả mong đợi |
|---|---|---|
| L1.1 | Marketing tạo chiến dịch tìm kiếm tại `/discovery/campaigns` (ngành, khu vực, sản phẩm, nguồn tìm kiếm đã cấu hình) và chạy | Lần chạy chuyển RUNNING → COMPLETED; kết quả hiển thị tên doanh nghiệp, nguồn, thông tin liên hệ công khai; lỗi nguồn hiển thị rõ, không làm hỏng lần chạy |
| L1.2 | Mở một kết quả, xem phân tích AI | Có nhận định mức độ phù hợp, sản phẩm gợi ý, lý do; trùng khách/lead hiện có được đánh dấu |
| L1.3 | Chuyển kết quả thành lead | Lead mới ở `/leads` với nguồn discovery; kết quả trùng không tạo lead thứ hai |
| L1.4 | Kiểm tra chấm điểm | Lead có điểm, hạng và lý do chấm (cấu hình ở `/settings/lead-scoring`) |
| L1.5 | Kiểm tra phân công | Lead được giao theo quy tắc `/settings/lead-assignment`; người nhận có thông báo |
| L1.6 | Marketing đưa lead vào chuỗi chăm sóc (`/marketing/nurture`) hoặc chiến dịch email | Bản ghi gửi ở `/messaging/logs`; huỷ đăng ký từ email đưa người nhận vào `/messaging/unsubscribes` và không gửi tiếp |
| L1.7 | Sales ghi hoạt động tư vấn, chuyển đổi lead thành cơ hội | Tạo (hoặc khớp) khách hàng + người liên hệ + cơ hội, lead ở trạng thái CONVERTED (không chuyển đổi lại được); audit ghi thao tác chuyển đổi |

### Luồng 2 — Khách hàng đăng ký trên website — Bắt buộc (lặp cho 4 website)

| Mã | Bước | Kết quả mong đợi |
|---|---|---|
| L2.1 | Quản trị tạo ứng dụng tích hợp cho website (`/integration/applications`), cấp scope `lead.write`, dòng sản phẩm, người phụ trách mặc định; giao API key + HMAC secret cho đội website | Secret chỉ hiển thị một lần; ứng dụng ACTIVE |
| L2.2 | Khách gửi form đăng ký trên website staging | `/integration/requests` có request PROCESSED; lead mới gắn sản phẩm đúng website (HrOnline cho hronline.vn…) và nguồn/UTM |
| L2.3 | Gửi lại cùng form (cùng email/số điện thoại) | Không tạo lead trùng: request DUPLICATE hoặc lead hiện có được cập nhật theo quy tắc trùng; gửi lại cùng `Idempotency-Key` trả kết quả cũ |
| L2.4 | Gửi request sai chữ ký / API key thu hồi / quá rate limit | Bị từ chối (401/403/429), ghi vào nhật ký request với lý do; không tạo lead |
| L2.5 | Kiểm tra phân công + email xác nhận + nhiệm vụ tư vấn | Lead có người phụ trách; khách nhận email xác nhận (log SENT); Sales có nhiệm vụ tư vấn trong `/tasks` với hạn xử lý |
| L2.6 | Website nhận webhook trạng thái (nếu đăng ký) | `/integration/webhook-events` có sự kiện gửi thành công; lỗi được retry |

### Luồng 3 — Bán hàng — Bắt buộc

| Mã | Bước | Kết quả mong đợi |
|---|---|---|
| L3.1 | Sales chuyển cơ hội qua các giai đoạn tư vấn, demo (ghi lịch demo) | Lịch sử giai đoạn được lưu; xác suất/giá trị dự kiến cập nhật trên dashboard Sales |
| L3.2 | Tạo báo giá từ cơ hội (`/quotations/new`) với sản phẩm/module từ bảng giá | Tổng tiền, chiết khấu, VAT đúng; phiên bản báo giá tăng khi sửa |
| L3.3 | Gửi duyệt báo giá (tự duyệt khi dưới ngưỡng `Sales:QuotationAutoApproveBelow`); Sales Manager duyệt/từ chối | Không gửi khách khi chưa duyệt; người tạo/gửi duyệt không tự duyệt được; audit ghi quyết định |
| L3.4 | Gửi báo giá cho khách (email/link chia sẻ) | Khách mở link xem được; lượt xem được ghi nhận |
| L3.5 | Tạo hợp đồng từ báo giá (`/contracts/new`), lịch thanh toán tổng 100% | Không lưu khi tổng ≠ 100%; hợp đồng DRAFT có điều khoản, phụ lục |
| L3.6 | Gửi duyệt hợp đồng (người duyệt khác người tạo) rồi ký | DRAFT → PENDING_APPROVAL → PENDING_SIGNATURE → SIGNED; cơ hội thắng; khách hàng ACTIVE; lịch thanh toán có hạn từng đợt |
| L3.7 | Kế toán ghi nhận thanh toán (hoặc đối soát giao dịch ngân hàng) và xác nhận | Công nợ `/receivables` giảm đúng; khách nhận email xác nhận; Sales nhận thông báo; không xác nhận được vượt số còn phải thu |
| L3.8 | Thử với tài khoản Sales Staff khác (không phụ trách) | Không xem/sửa được dữ liệu ngoài phạm vi; thao tác bị chặn trả lỗi quyền |

### Luồng 4 — Triển khai — Bắt buộc

| Mã | Bước | Kết quả mong đợi |
|---|---|---|
| L4.1 | Thanh toán đạt điều kiện kích hoạt (theo hợp đồng) | Dự án được tạo tự động một lần (không trùng), áp checklist theo sản phẩm; PM được tự gán theo kỹ năng/khối lượng và nhận thông báo |
| L4.2 | PM lập kế hoạch: giai đoạn Khảo sát → Phân tích nghiệp vụ → Cấu hình → Import dữ liệu → Kiểm thử → Đào tạo → UAT → Nghiệm thu → Go-live; thêm thành viên, phụ thuộc công việc | Gantt hiển thị đúng phụ thuộc và mốc; ngày làm việc bỏ qua ngày nghỉ lễ |
| L4.3 | Thành viên cập nhật tiến độ, ghi giờ, bình luận | % hoàn thành dự án cập nhật; công việc trễ hiện trên dashboard dự án |
| L4.4 | Lên lịch họp/đào tạo | Người được mời nhận thông báo; buổi đào tạo ghi nhận hoàn thành |
| L4.5 | Gửi phê duyệt UAT và nghiệm thu cho khách | Khách thấy yêu cầu trong portal (xem L5.6–L5.7); kết quả duyệt cập nhật về dự án |
| L4.6 | Chuyển dự án sang bảo hành/hoàn thành | Bị từ chối khi chưa có biên bản nghiệm thu được khách duyệt (`acceptance_required`); sản phẩm của khách (`/customer-success`) có hạn bảo trì |
| L4.7 | Hoàn tiền làm mất điều kiện triển khai | PM nhận thông báo; hợp đồng có cảnh báo; dự án không tự dừng |

### Luồng 5 — Customer Portal (Customer Admin, Customer User) — Bắt buộc

| Mã | Bước | Kết quả mong đợi |
|---|---|---|
| L5.1 | Khách đăng nhập `/portal` (tài khoản do Sales/PM cấp) | Chỉ thấy dự án, ticket, tài liệu của công ty mình |
| L5.2 | Xem tiến độ dự án | Tiến độ, giai đoạn, mốc trùng với dữ liệu PM; không thấy bình luận/tài liệu nội bộ |
| L5.3 | Gửi dữ liệu (file import); đội triển khai kiểm tra, yêu cầu bổ sung; khách gửi bản sửa | File được quét virus, file nhiễm bị từ chối; mỗi lần gửi là một phiên bản, bản cũ chỉ xem; ghi chú nội bộ không hiển thị cho khách |
| L5.4 | Trao đổi (bình luận) trên dự án | PM thấy bình luận; trả lời của PM hiển thị cho khách |
| L5.5 | Theo dõi công việc được chia sẻ cho khách | Chỉ công việc chia sẻ hiển thị |
| L5.6 | Xác nhận nghiệp vụ / kết quả kiểm thử | Phê duyệt ghi người duyệt, thời gian; từ chối bắt buộc nêu lý do |
| L5.7 | Nghiệm thu | Biên bản nghiệm thu ở trạng thái đã duyệt; PM nhận thông báo |
| L5.8 | Customer User thử thao tác chỉ Customer Admin được làm; thử mở URL dự án của công ty khác | Bị chặn (403/404), không lộ dữ liệu |

### Luồng 6 — Hỗ trợ — Bắt buộc

| Mã | Bước | Kết quả mong đợi |
|---|---|---|
| L6.1 | Khách tạo ticket từ portal (kèm tệp) | Ticket mới có mã, SLA phản hồi/xử lý theo chính sách và gói dịch vụ |
| L6.2 | Support tiếp nhận, phân loại (loại, mức ưu tiên, sản phẩm) | Lịch sử ticket ghi từng thay đổi; hạn SLA tính lại khi đổi mức ưu tiên |
| L6.3 | Phân công (tay hoặc tự động) | Người nhận có thông báo; dashboard hỗ trợ cập nhật |
| L6.4 | Xử lý: bình luận nội bộ và trả lời khách; chờ khách → tạm dừng SLA | Khách chỉ thấy trả lời công khai; đồng hồ SLA dừng khi chờ khách |
| L6.5 | Chuyển "Chờ kiểm thử", Tester xác nhận | Trạng thái theo đúng chu trình 9 bước của đặc tả |
| L6.6 | Khách xác nhận trên portal → đóng ticket; thử mở lại một ticket đã giải quyết | Ticket đóng; ticket mở lại có hạn SLA = lúc mở lại + thời gian còn lại, không tính khoảng đã giải quyết |
| L6.7 | Để một ticket quá hạn SLA | Cảnh báo SLA gửi cho người xử lý và trưởng nhóm; ticket đánh dấu vi phạm trong báo cáo |
| L6.8 | Yêu cầu ngoài phạm vi → tạo Change Request | CR có ước lượng, phê duyệt của khách |

### Luồng 7 — Gia hạn — Bắt buộc

| Mã | Bước | Kết quả mong đợi |
|---|---|---|
| L7.1 | Hợp đồng có hạn bảo trì trong cửa sổ nhắc (mặc định 90/60/30/7/0 ngày) | Automation `CONTRACT_MAINTENANCE_RENEWAL` chạy (xem `/automation/executions`), mỗi mốc một lần |
| L7.2 | Nhắc Sales | Sales phụ trách có nhiệm vụ gia hạn và thông báo; hồ sơ gia hạn ở `/renewals` |
| L7.3 | Email khách hàng | Người liên hệ chính nhận email nhắc (log SENT); khách đã huỷ nhận không bị gửi |
| L7.4 | Tạo báo giá gia hạn từ hồ sơ gia hạn | Báo giá liên kết hợp đồng gốc |
| L7.5 | Tạo và ký hợp đồng gia hạn | Hợp đồng loại RENEWAL; nhắc gia hạn dừng cho hợp đồng gốc |
| L7.6 | Thanh toán và xác nhận | Công nợ cập nhật |
| L7.7 | Cập nhật thời hạn mới | Hạn bảo trì sản phẩm khách (`/customer-success`) kéo dài; hồ sơ gia hạn WON |

## 5. Kịch bản theo vai trò (bổ sung ngoài 7 luồng)

| Mã | Vai trò | Kịch bản | Kết quả mong đợi |
|---|---|---|---|
| R1 | ADMIN | Tạo người dùng, gán vai trò, phạm vi dữ liệu, khoá tài khoản; đổi quyền vai trò | Người bị khoá/đổi quyền mất phiên trong ≤ 60 giây; audit `/system/audit-logs` ghi đầy đủ |
| R2 | ADMIN | Cấu hình nhà cung cấp email/Zalo/SMS, kiểm tra kết nối | Bí mật không hiển thị lại sau khi lưu; gửi thử thành công |
| R3 | ADMIN | Cấu hình AI (model, ngân sách), nguồn tri thức (AI → Cấu hình → Nguồn tri thức): thêm nguồn kho tri thức theo dòng sản phẩm, tắt/bật, tìm thử | Kết quả tìm thử chỉ lấy từ nguồn đang bật cho agent đã chọn |
| R4 | ADMIN | Ngày nghỉ lễ năm tới | SLA ticket đang mở được tính lại |
| R5 | EXECUTIVE | Dashboard điều hành, báo cáo, xuất Excel | Số liệu khớp dữ liệu nghiệp vụ đã nhập trong UAT (doanh số, công nợ, pipeline, dự án trễ, ticket vi phạm SLA) |
| R6 | EXECUTIVE | Hỏi AI Management agent về KPI, khách có rủi ro | Trả lời dẫn nguồn dữ liệu thật; không bịa số liệu |
| R7 | SALES_MANAGER | Phân công lại lead/cơ hội, xem pipeline cả nhóm, dự báo | Thấy dữ liệu nhóm, Sales Staff chỉ thấy của mình |
| R8 | SALES_STAFF | Hỏi AI Sales agent soạn email theo lead; xác nhận hành động đề xuất | Hành động chỉ thực hiện sau khi người dùng xác nhận (`/ai/actions`) |
| R9 | MARKETING_MANAGER | Phân khúc, chiến dịch A/B, báo cáo hiệu quả | Số gửi/mở/click khớp nhật ký; tỉ lệ hiển thị trên dashboard Marketing |
| R10 | MARKETING_STAFF | Soạn mẫu email bằng trình thiết kế, xem trước với trường trộn | Xem trước điền nhãn của từng trường trộn có trong mẫu; mẫu ngừng dùng không chọn được trong chiến dịch |
| R11 | ACCOUNTANT | Nhập sao kê ngân hàng, đối soát tự động/tay, hoàn tiền | Giao dịch khớp đúng đợt thanh toán; hoàn tiền cập nhật công nợ và cảnh báo triển khai |
| R12 | PROJECT_MANAGER | Dashboard dự án: tải nguồn lực, dự án trễ, chi phí | Cảnh báo dự án trễ; PM không phải thành viên không xem được dự án khác (trừ quyền quản lý) |
| R13 | SUPPORT_MANAGER | Chính sách SLA, bài viết kho tri thức (nháp → xuất bản) | Bài xuất bản hiển thị trên portal; bài nháp không hiển thị |
| R14 | Mọi vai trò nội bộ | Workspace cá nhân, thông báo, hồ sơ, đổi mật khẩu, 2FA | Hoạt động đúng; đổi mật khẩu đăng xuất các phiên khác |

## 6. Kiểm tra vận hành trước go-live (Quản trị)

| Mã | Kiểm tra | Kết quả mong đợi |
|---|---|---|
| O1 | Backup tự động (DEPLOYMENT_GUIDE §4): có bản full, diff, log mới nhất; `backup-health.sh` ok | Container `backup` healthy |
| O2 | `restore-test.sh` trên staging | Khôi phục vào CSDL tạm, CHECKDB sạch, số dòng khớp |
| O3 | Sao lưu off-site (nếu dùng) | Bản `.bak` mới có trên kho từ xa |
| O4 | Monitoring (DEPLOYMENT_GUIDE §8): Prometheus scrape `/metrics` (port/token riêng), có chỉ số `crm_*` | Cảnh báo outbox tồn đọng/lỗi worker được cấu hình và thử kích hoạt |
| O5 | Tích hợp website staging chạy liên tục 24 giờ | Không có request lỗi ngoài các ca thử L2.4 |
| O6 | Hàng đợi outbox sau buổi UAT | `crm_outbox_backlog` về 0; không có sự kiện FAILED chưa xử lý |

## 7. Bảng theo dõi kết quả

| Mã | Người kiểm thử | Ngày | Đạt / Không đạt | Mã lỗi (nếu có) | Ghi chú |
|---|---|---|---|---|---|
| L1.1 … L7.7, R1 … R14, O1 … O6 | | | | | |

Lỗi ghi vào hệ thống theo dõi lỗi của dự án với: mã kịch bản, vai trò, bước tái hiện, kết quả thực tế, ảnh chụp, mức lỗi.

## 8. Biên bản chấp nhận (sign-off)

- [ ] Toàn bộ kịch bản Bắt buộc của 7 luồng đạt (L1–L7)
- [ ] Kịch bản theo vai trò R1–R14 đạt
- [ ] Kiểm tra vận hành O1–O6 đạt
- [ ] Không còn lỗi Nghiêm trọng/Cao mở; lỗi Trung bình còn lại có kế hoạch được chấp nhận
- [ ] Phân quyền và phạm vi dữ liệu đã được từng trưởng bộ phận xác nhận
- [ ] Mẫu email/Zalo/SMS, SLA, checklist triển khai, bảng giá đã được chủ nghiệp vụ duyệt nội dung
- [ ] Tài liệu hướng dẫn sử dụng và đào tạo người dùng đã hoàn thành
- [ ] Kế hoạch go-live và rollback (khôi phục từ backup) đã được duyệt

| Bộ phận | Đại diện | Kết luận | Chữ ký | Ngày |
|---|---|---|---|---|
| Ban lãnh đạo | | | | |
| Kinh doanh | | | | |
| Marketing | | | | |
| Kế toán | | | | |
| Triển khai | | | | |
| Hỗ trợ | | | | |
| Quản trị hệ thống | | | | |
| Đại diện khách hàng thử nghiệm (portal) | | | | |
