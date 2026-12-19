# Cài xFlow AI CRM lên Windows Server 2016 (IIS) – crm.xflow.vn

Gói cài đặt gồm:

- `api\` – API (ASP.NET Core 8).
- `web\` – giao diện web.
- `install.ps1`, `backup.ps1`, `restore.ps1` – các script cài đặt, sao lưu và khôi phục.

Mỗi phiên bản của gói được GitHub Actions cài thử trên Windows Server với IIS và SQL Server Express (workflow *Windows Server package*). Bản cài thử chạy qua đủ các bước:

1. Cài bằng `install.ps1`.
2. Kiểm tra HTTPS và đăng nhập.
3. Chạy E2E qua IIS.
4. Chạy sao lưu theo lịch.
5. Khôi phục thử.
6. Nâng cấp tại chỗ.

## 1. Chuẩn bị máy chủ

| Thành phần | Yêu cầu |
|---|---|
| Hệ điều hành | Windows Server 2016 trở lên, đã cập nhật Windows Update. Cần quyền Administrator. |
| Cấu hình | Tối thiểu 4 vCPU, 8 GB RAM, 100 GB ổ đĩa. Nếu chạy cả SQL Server và ClamAV trên cùng máy, nên dùng 16 GB RAM. |
| SQL Server | SQL Server 2022: bản Standard cho môi trường chính thức, Express dùng được nếu dữ liệu dưới 10 GB. Cài trên chính máy này, bật *Windows Authentication*. Tài khoản Windows dùng để chạy script phải là **sysadmin**. |
| Tên miền | Bản ghi DNS `A` của `crm.xflow.vn` trỏ về IP công khai của máy chủ. |
| Mạng | Mở cổng **80** và **443** từ Internet (Let's Encrypt cần cổng 80). Máy chủ cần ra được Internet khi cài đặt. |

> Windows Server 2016 không chạy được container Linux, nên bản cài này không dùng Docker. IIS phục vụ giao diện và chuyển `/api` sang API, SQL Server chạy trực tiếp trên máy, còn sao lưu chạy bằng Task Scheduler.

### Quét virus file tải lên (ClamAV)

Ở môi trường Production, API **không khởi động** nếu không có máy quét virus. Có hai cách:

- **Khuyến nghị: cài ClamAV cho Windows.**
  1. Tải bản `clamav-*.win.x64.msi` tại <https://www.clamav.net/downloads> và cài vào `C:\Program Files\ClamAV`.
  2. Copy `conf_examples\freshclam.conf.sample` thành `freshclam.conf`, rồi xoá dòng `Example`.
  3. Copy `conf_examples\clamd.conf.sample` thành `clamd.conf`, xoá dòng `Example`, rồi đặt `TCPSocket 3310` và `TCPAddr 127.0.0.1`.
  4. Mở PowerShell (Administrator) tại thư mục ClamAV và chạy lần lượt: `.\freshclam.exe`, `.\clamd.exe --install-service`, `Start-Service clamd`. Tên service có thể khác tuỳ phiên bản, xem trong `services.msc`.
  5. Khi chạy `install.ps1`, thêm `-ClamAvHost 127.0.0.1`.
- **Tạm thời chưa quét:** chạy `install.ps1` với `-AllowUnscannedUploads`.
  - Khi đó `/health` báo `Degraded`.
  - File tải lên không được chia sẻ cho khách hàng.

## 2. Lấy gói cài đặt

Vào GitHub, mở repo `crm_xflow`, chọn **Actions** → **Windows Server package**.

- Mở lần chạy mới nhất có dấu ✓ và tải artifact `xflow-crm-windows`.
- Nếu chưa có lần chạy nào, bấm **Run workflow**.

Giải nén vào máy chủ, ví dụ `C:\setup\xflow-crm-windows`.

## 3. Cài đặt lần đầu

Mở **Windows PowerShell** bằng *Run as administrator*:

```powershell
Set-ExecutionPolicy -Scope Process Bypass -Force
cd C:\setup\xflow-crm-windows
.\install.ps1 -InstallPrerequisites `
    -Domain crm.xflow.vn `
    -SqlInstance localhost `
    -AdminEmail admin@xflow.vn `
    -LetsEncryptEmail it@xflow.vn `
    -ClamAvHost 127.0.0.1
```

Script sẽ hỏi mật khẩu cho tài khoản quản trị đầu tiên. Mật khẩu cần ít nhất 10 ký tự, có chữ hoa, chữ thường, số và ký hiệu.

Các bước script tự làm:

1. Cài IIS, ASP.NET Core 8 Hosting Bundle, URL Rewrite và ARR (tham số `-InstallPrerequisites`). Nếu Windows yêu cầu khởi động lại, khởi động lại máy rồi chạy lại đúng lệnh trên.
2. Tạo database `XFlowCrm` (recovery FULL) và cấp quyền:
   - API kết nối bằng tài khoản app pool `IIS APPPOOL\xflow-crm-api` (Windows Authentication), không cần mật khẩu SQL.
   - Tác vụ sao lưu chạy bằng `NT AUTHORITY\SYSTEM` với quyền `db_backupoperator`.
3. Tạo cấu hình `C:\xflow-crm\api\appsettings.Production.json` với khoá bí mật sinh ngẫu nhiên. Chỉ Administrators, SYSTEM và app pool đọc được file này.
4. Tạo 2 site IIS:
   - `xflow-crm-api`: chỉ nghe ở `127.0.0.1:5080`.
   - `xflow-crm-web`: phục vụ `crm.xflow.vn`, chuyển `/api` và `/health` sang API, gắn header bảo mật như bản nginx.
5. Khởi động API. Lần đầu API chạy migration tạo toàn bộ bảng, có thể mất vài phút. Sau đó script xoá mật khẩu admin khỏi file cấu hình.
6. Lấy chứng chỉ Let's Encrypt bằng win-acme. win-acme tự tạo tác vụ gia hạn chứng chỉ.
7. Tạo lịch sao lưu và chạy ngay một bản sao lưu đầy đủ đầu tiên.

Kiểm tra lại:

- Mở `https://crm.xflow.vn/health`, kết quả phải là `Healthy` (hoặc `Degraded` nếu đang dùng `-AllowUnscannedUploads`).
- Mở `https://crm.xflow.vn` và đăng nhập bằng email admin.

**Cất giữ ngay** file `C:\xflow-crm\api\appsettings.Production.json` vào kho mật khẩu, nhất là giá trị `Security:DataEncryptionKey`. Nếu mất khoá này, database khôi phục từ bản sao lưu sẽ không giải mã được mật khẩu của các nhà cung cấp đã lưu, và phải nhập lại.

### Tham số khác

| Tham số | Ý nghĩa |
|---|---|
| `-CertificateThumbprint <thumbprint>` | Dùng chứng chỉ có sẵn trong `LocalMachine\My` thay cho Let's Encrypt. |
| `-SqlInstance .\SQLEXPRESS` | SQL Server instance có tên. |
| `-SqlConnectionString "Server=...;Database=XFlowCrm;User Id=...;Password=...;Encrypt=true"` | Dùng SQL Server ở máy khác. Script bỏ qua bước tạo database; nếu login có quyền `dbcreator`, thêm `-CreateDatabaseIfMissing`. Lịch sao lưu phải đặt trên máy SQL (SQL Server Agent). |
| `-InstallRoot D:\xflow-crm` | Thư mục cài đặt. Mặc định `C:\xflow-crm`. |
| `-BackupDirectory E:\xflow-backups` | Nơi lưu bản sao lưu. Nên đặt trên ổ khác ổ chứa dữ liệu. |
| `-ApiPort 5080` | Cổng nội bộ của API. |

## 4. Nâng cấp phiên bản mới

1. Giải nén gói mới.
2. Chạy:
   ```powershell
   .\install.ps1 -Domain crm.xflow.vn
   ```

Khi nâng cấp, script giữ nguyên cấu hình, khoá bí mật, database, file tải lên và chứng chỉ. Trong lúc thay file, API tạm dừng khoảng 1 phút. Migration mới tự chạy khi API khởi động lại. Nên chạy sao lưu đầy đủ trước khi nâng cấp:

```powershell
C:\xflow-crm\scripts\backup.ps1 -Type full
```

## 5. Sao lưu và khôi phục

Lịch sao lưu nằm trong Task Scheduler, thư mục **xFlow CRM**, chạy bằng tài khoản SYSTEM:

| Tác vụ | Lịch | Giữ lại |
|---|---|---|
| Sao lưu đầy đủ | 01:00 hằng ngày | 14 ngày |
| Sao lưu khác biệt (differential) | 6 giờ một lần | 7 ngày |
| Sao lưu log giao dịch | 15 phút một lần | 7 ngày |
| Nén thư mục file tải lên (`C:\xflow-crm\storage`) | 01:30 hằng ngày | 14 ngày |
| Dọn bản cũ | 02:30 hằng ngày | – |

- Bản sao lưu nằm ở `C:\xflow-crm\backups`.
- Nhật ký nằm ở `C:\xflow-crm\logs\backup.log`.
- Số ngày giữ lại sửa trong `C:\xflow-crm\config\backup.json`.
- **Nên chép thư mục `backups` sang nơi khác hằng ngày** (NAS, OneDrive for Business, S3…).

Khôi phục, chạy bằng PowerShell Administrator:

```powershell
# khôi phục thử ra database mới XFlowCrm_restored, kiểm tra DBCC CHECKDB rồi xoá
C:\xflow-crm\scripts\restore.ps1 -DropAfterCheck

# khôi phục về một thời điểm (giờ máy chủ) vào database mới để đối chiếu
C:\xflow-crm\scripts\restore.ps1 -StopAt '2026-12-19 09:12:00'

# ghi đè database đang chạy (script tự dừng và chạy lại app pool API)
C:\xflow-crm\scripts\restore.ps1 -TargetDatabase XFlowCrm -Replace -StopAt '2026-12-19 09:12:00'
```

Khôi phục file tải lên: giải nén file `storage_*.zip` tương ứng vào `C:\xflow-crm\storage`.

## 6. Xử lý sự cố

| Hiện tượng | Kiểm tra |
|---|---|
| Lỗi 500.19 hoặc 502.5 khi mở trang | Kiểm tra Hosting Bundle 8, URL Rewrite và ARR đã cài chưa. Xem *Event Viewer → Windows Logs → Application*, nguồn **IIS AspNetCore Module V2**. |
| API không khởi động | Xem lỗi trong Event Viewer. Lỗi hay gặp nhất là chưa cấu hình ClamAV. Có thể bật tạm `stdoutLogEnabled="true"` trong `C:\xflow-crm\api\web.config` (log ghi vào `C:\xflow-crm\logs`), xem xong thì tắt lại. |
| win-acme không lấy được chứng chỉ | Kiểm tra DNS `crm.xflow.vn` đã trỏ đúng IP chưa, cổng 80 đã mở từ Internet chưa. Sau đó chạy lại `install.ps1` với `-LetsEncryptEmail`. |
| Không đăng nhập được, phiên đăng nhập bị mất khi tải lại trang | Phải truy cập bằng `https://crm.xflow.vn`, không dùng IP hay `http`. Cookie phiên đăng nhập chỉ gửi qua HTTPS và đúng tên miền. |
| Tác vụ sao lưu báo lỗi | Xem `C:\xflow-crm\logs\backup.log`. Tài khoản dịch vụ SQL Server phải có quyền ghi vào `C:\xflow-crm\backups\db`. |
