# xFlow AI CRM

CRM doanh nghiệp cho xFlow AI: tích hợp 4 website (xflow.vn, hronline.vn, conbase.vn, landcore.vn), tìm kiếm và chấm điểm khách hàng tiềm năng, marketing automation (Email/Zalo/SMS), bán hàng (báo giá → hợp đồng → thanh toán), triển khai dự án (WBS/Gantt), cổng khách hàng, hỗ trợ có SLA, nhắc gia hạn và trung tâm AI Agent.

**Stack:** ASP.NET Core 8 · C# · Dapper · SQL Server 2014+ (dev/CI 2022) · React + TypeScript + Tailwind.

## Chạy nhanh (Docker)

```bash
cp .env.example .env   # đặt MSSQL_SA_PASSWORD, JWT/ khoá mã hoá, tài khoản admin khởi tạo
docker compose up -d --build
```

Chi tiết: [`docs/DEPLOYMENT_GUIDE.md`](docs/DEPLOYMENT_GUIDE.md).

## Phát triển

```bash
cd backend && dotnet test          # cần SQL Server tại localhost:1433
cd frontend && npm ci && npm run dev
```

## Tài liệu

| Tài liệu | Nội dung |
|---|---|
| [ARCHITECTURE.md](ARCHITECTURE.md) | Kiến trúc modular monolith, outbox, bảo mật |
| [docs/DATABASE_DESIGN.md](docs/DATABASE_DESIGN.md) | 77 bảng (sinh từ database thật) |
| [docs/API_DOCUMENTATION.md](docs/API_DOCUMENTATION.md) | 298 endpoint (sinh từ OpenAPI) · chi tiết: [docs/API_CONTRACT.md](docs/API_CONTRACT.md) |
| [docs/INTEGRATION_GUIDE.md](docs/INTEGRATION_GUIDE.md) | Tích hợp website: API key + HMAC, SDK |
| [docs/AUTOMATION_GUIDE.md](docs/AUTOMATION_GUIDE.md) | Workflow, sự kiện, mẫu tin |
| [docs/DEPLOYMENT_GUIDE.md](docs/DEPLOYMENT_GUIDE.md) | Triển khai, cấu hình, sao lưu |
| [docs/TEST_REPORT.md](docs/TEST_REPORT.md) | Kết quả kiểm thử và phạm vi chưa kiểm chứng |
| [docs/PROJECT_PROGRESS.md](docs/PROJECT_PROGRESS.md) | Tiến độ theo đặc tả, việc còn lại |
| [docs/modules/](docs/modules) | Tài liệu từng module |
