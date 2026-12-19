# Cài xFlow AI CRM lên Windows Server 2016 (IIS) và SQL Server 2014 – crm.xflow.vn

> Làm nhanh: đọc **`DOC-TRUOC.txt`** trong gói và chạy **`cai-dat.ps1`**. Tài liệu này là bản chi tiết (tham số, sao lưu, khôi phục, xử lý sự cố).

Gói cài đặt `xflow-crm-iis-<ngày>-<commit>.zip` gồm:

- `cai-dat.ps1`, `DOC-TRUOC.txt` – cài đặt / cập nhật có hướng dẫn: script tự dò SQL Server, ClamAV và hỏi các thông tin còn thiếu.
- `api\` – API (ASP.NET Core 8).
- `web\` – giao diện web.
- `install.ps1`, `backup.ps1`, `restore.ps1` – các script cài đặt (đủ tham số), sao lưu và khôi phục.
- `version.txt` – phiên bản của gói.

Mỗi phiên bản của gói được GitHub Actions cài thử trên Windows Server với IIS, **cả SQL Server 2014 và SQL Server 2022** (workflow *Windows Server package*):

- Toàn bộ kiểm thử backend chạy trên SQL Server 2014 thật (mọi migration và câu truy vấn).
- Cài thử bằng `cai-dat.ps1` trên từng phiên bản SQL Server, chạy qua đủ các bước:

1. Cài bằng `cai-dat.ps1`.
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
| SQL Server | **SQL Server 2014 trở lên** (2014, 2016, 2017, 2019, 2022), cài trên chính máy này, bật *Windows Authentication*. Tài khoản Windows dùng để chạy script phải là **sysadmin**. CRM dùng database riêng `XFlowCrm`, không đụng database khác (ví dụ ERP) trên cùng SQL Server. Bản Standard cho môi trường chính thức; Express chỉ dùng được nếu dữ liệu dưới 10 GB. |
| Tên miền | Bản ghi DNS `A` của `crm.xflow.vn` trỏ về IP công khai của máy chủ. |
| Mạng | Mở cổng **80** và **443** từ Internet (Let's Encrypt cần cổng 80). Máy chủ cần ra được Internet khi cài đặt. |

### Lưu ý khi dùng SQL Server 2014

- Microsoft đã **ngừng hỗ trợ SQL Server 2014 từ 09/07/2024** (không còn bản vá bảo mật), Windows Server 2016 ngừng hỗ trợ ngày 12/01/2027. CRM chạy được, nhưng nên lên kế hoạch chuyển sang SQL Server 2019/2022 (sao lưu → khôi phục sang bản mới, sửa `-SqlInstance`).
- Cài **Service Pack 3** (bản cuối của 2014). Kiểm tra: `SELECT @@VERSION` phải có `SP3`. Script cảnh báo nếu chưa có.
- SQL Server 2014 không có các hàm JSON, `STRING_AGG`, `CREATE OR ALTER`… CRM đã được viết lại để không dùng chúng, và được kiểm thử tự động trên SQL Server 2014.
- Kết nối từ CRM đến SQL Server 2014 trên cùng máy dùng `Encrypt=false`: dữ liệu không rời khỏi máy chủ, và SQL Server 2014 chưa vá TLS 1.2 không bắt tay mã hoá được với .NET 8. Từ SQL Server 2016 trở lên, script dùng `Encrypt=true`.
- Bản Express 2014: tối đa 10 GB mỗi database và 1 GB RAM, không có SQL Server Agent. Lịch sao lưu của CRM chạy bằng Task Scheduler nên không cần Agent.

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

- Mở lần chạy mới nhất có dấu ✓ và tải artifact `xflow-crm-iis-package` (bên trong là file `xflow-crm-iis-<ngày>-<commit>.zip`).
- Nếu chưa có lần chạy nào, bấm **Run workflow**.
- Tự build trên máy Linux/macOS có .NET 8 SDK và Node.js 22: `tools/build-windows-package.sh` → `dist/xflow-crm-iis-*.zip`.

Giải nén vào máy chủ, ví dụ `C:\cai-dat\xflow-crm-iis`.

## 3. Cài đặt lần đầu

Cách đơn giản (như `DOC-TRUOC.txt`): mở **Windows PowerShell** bằng *Run as administrator*:

```powershell
cd C:\cai-dat\xflow-crm-iis
powershell -ExecutionPolicy Bypass -File .\cai-dat.ps1
```

`cai-dat.ps1`:

- tự chọn SQL Server nếu máy chỉ có một instance; có nhiều thì hỏi, hoặc truyền `-SqlInstance "."` / `-SqlInstance ".\TEN"`;
- tự dùng ClamAV nếu đang chạy ở `127.0.0.1:3310`; không có thì hỏi có cho tải file lên mà không quét không;
- hỏi email, mật khẩu quản trị và email nhận cảnh báo chứng chỉ Let's Encrypt (để trống = tạm chạy HTTP, bật HTTPS sau bằng `-LetsEncryptEmail`);
- ghi nhật ký vào `C:\xflow-crm\logs\install-<ngày giờ>.log` (đã xoá mật khẩu, chỉ Administrators đọc được) và in `DONE` khi xong;
- máy chủ không có Internet: cài tay URL Rewrite 2.1, ARR 3.0, Hosting Bundle 8 rồi thêm `-NoDownload`.

Cách đầy đủ tham số: gọi thẳng `install.ps1`, ví dụ:

```powershell
Set-ExecutionPolicy -Scope Process Bypass -Force
cd C:\cai-dat\xflow-crm-iis
.\install.ps1 -InstallPrerequisites `
    -Domain crm.xflow.vn `
    -SqlInstance . `
    -AdminEmail admin@xflow.vn `
    -LetsEncryptEmail it@xflow.vn `
    -ClamAvHost 127.0.0.1
```

Script sẽ hỏi mật khẩu cho tài khoản quản trị đầu tiên. Mật khẩu cần ít nhất 10 ký tự, có chữ hoa, chữ thường, số và ký hiệu.

Các bước script tự làm:

1. Cài IIS, ASP.NET Core 8 Hosting Bundle, URL Rewrite và ARR (tham số `-InstallPrerequisites`). Thành phần đã có thì bỏ qua; IIS chỉ khởi động lại khi vừa cài thêm thành phần (các site khác trên máy dừng vài giây). Nếu Windows yêu cầu khởi động lại, khởi động lại máy rồi chạy lại đúng lệnh trên.
   Script kiểm tra phiên bản SQL Server (cần 2014 trở lên) và cảnh báo nếu SQL Server 2014 chưa có SP3 hoặc là bản Express.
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
| `-SqlInstance .\SQLEXPRESS` | SQL Server instance có tên (`.` là instance mặc định MSSQLSERVER; xem tên bằng `Get-Service MSSQL*`). |
| `-SqlConnectionString "Server=...;Database=XFlowCrm;User Id=...;Password=...;Encrypt=true"` | Dùng SQL Server ở máy khác. Script bỏ qua bước tạo database; nếu login có quyền `dbcreator`, thêm `-CreateDatabaseIfMissing`. Lịch sao lưu phải đặt trên máy SQL (SQL Server Agent). |
| `-InstallRoot D:\xflow-crm` | Thư mục cài đặt. Mặc định `C:\xflow-crm`. |
| `-BackupDirectory E:\xflow-backups` | Nơi lưu bản sao lưu. Nên đặt trên ổ khác ổ chứa dữ liệu. |
| `-ApiPort 5080` | Cổng nội bộ của API. |

## 4. Nâng cấp phiên bản mới

1. Giải nén gói mới.
2. Chạy lại `cai-dat.ps1` (không hỏi gì), hoặc `.\install.ps1 -Domain crm.xflow.vn`:
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\cai-dat.ps1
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
