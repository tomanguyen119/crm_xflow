import sys, collections
cols = collections.OrderedDict()
for line in open('cols.tsv', encoding='utf-8'):
    p = line.rstrip('\n').split('\t')
    if len(p) < 8: continue
    cols.setdefault((p[0], p[1]), []).append(p[2:])
idx = collections.defaultdict(list)
for line in open('idx.tsv', encoding='utf-8'):
    p = line.rstrip('\n').split('\t')
    if len(p) < 6: continue
    idx[(p[0], p[1])].append(p[2:])
views = [l.strip().split('\t') for l in open('views.tsv', encoding='utf-8') if l.strip()]
SCHEMAS = {
 'sec': 'Bảo mật & tổ chức: người dùng, phòng ban, vai trò, quyền, refresh token, kỹ năng nhân sự.',
 'core': 'Dịch vụ dùng chung: audit log, thông báo, tệp đính kèm (quét virus), cấu hình (bí mật mã hoá AES-GCM).',
 'crm': 'CRM: sản phẩm/module/bảng giá, khách hàng, người liên hệ, lead, cơ hội (12 giai đoạn), hoạt động, công việc.',
 'sales': 'Bán hàng: báo giá (phiên bản), hợp đồng, lịch thanh toán, thanh toán, đối soát ngân hàng; view công nợ.',
 'intg': 'Tích hợp website: ứng dụng tích hợp (API key/HMAC), nhật ký request, webhook, đồng bộ hai chiều.',
 'wf': 'Automation: outbox sự kiện miền, workflow + phiên bản, thực thi, nhật ký thực thi.',
 'mkt': 'Marketing: mẫu tin, nhật ký gửi, huỷ đăng ký, phân khúc, chiến dịch, người nhận, tracking, tag.',
 'discovery': 'Tìm kiếm khách hàng tiềm năng (AI Lead Discovery): nguồn, chiến dịch, lần chạy, kết quả.',
 'prj': 'Dự án triển khai: checklist mẫu, dự án, thành viên, giai đoạn, công việc (WBS), phụ thuộc, bình luận, phê duyệt, dữ liệu khách gửi.',
 'sup': 'Hỗ trợ: chính sách SLA, ticket, bình luận, lịch sử, yêu cầu thay đổi, kho tri thức.',
 'ai': 'AI Agent Center: hội thoại, tin nhắn, lời gọi tool, hành động đề xuất (cần xác nhận), insight.',
}
schemas = []
for (s, t) in cols:
    if s not in schemas: schemas.append(s)
out = []
w = out.append
w('# DATABASE DESIGN — xFlow AI CRM\n')
w('> Tài liệu này được **sinh tự động từ cơ sở dữ liệu thật** sau khi chạy toàn bộ migration (`backend/src/XFlow.Crm.Infrastructure/Database/Migrations`). Không chỉnh tay — chạy lại `tools/gen-db-doc.sh` khi schema thay đổi.\n')
w('## Nguyên tắc thiết kế\n')
for b in ['SQL Server 2022; migration DbUp nhúng (journal `dbo.SchemaVersions`), chạy khi khởi động (`Database:MigrateOnStartup`). Dải số migration theo module: 0001–0099 nền tảng, 01xx identity, 02xx CRM, 03xx sales, 04xx integration, 05xx automation, 06xx marketing, 07xx reporting/discovery, 08xx delivery (dự án/hỗ trợ), 09xx AI.',
          'Khoá chính `BIGINT IDENTITY`; mã nghiệp vụ là cột tính toán PERSISTED (KH000001, LD0000001, DA000001, TK0000001…).',
          'Soft delete bằng `IsDeleted`; index lọc `WHERE IsDeleted = 0` cho truy vấn nóng.',
          'Kiểm soát đồng thời bằng `ROWVERSION` (API trả/nhận `rowVersion` base64).',
          'Trạng thái dùng `VARCHAR` + `CHECK` constraint; tiền tệ `DECIMAL(18,2)`; thời gian `DATETIME2(3)` UTC.',
          'Mọi thay đổi quan trọng ghi `core.AuditLogs`; sự kiện miền ghi cùng transaction vào outbox `wf.DomainEvents`.',
          'Bí mật (API key nhà cung cấp, secret tích hợp) mã hoá AES-256-GCM trước khi lưu; API key website chỉ lưu hash.']:
    w(f'- {b}')
total = len(cols)
w(f'\n**Tổng số bảng:** {total} trong {len(schemas)} schema. **View:** ' + ', '.join(f'`{s}.{n}`' for s, n in views) + '\n')
w('## Mục lục\n')
for s in schemas:
    tabs = [t for (ss, t) in cols if ss == s]
    w(f'- **{s}** ({len(tabs)} bảng) — {SCHEMAS.get(s, "")}')
for s in schemas:
    w(f'\n## Schema `{s}`\n\n{SCHEMAS.get(s, "")}\n')
    for (ss, t), cs in cols.items():
        if ss != s: continue
        w(f'### {s}.{t}\n')
        w('| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |')
        w('|---|---|---|---|---|---|')
        for c in cs:
            name, typ, nul, pk, ref, note = c[:6]
            w(f'| {name} | {typ} | {nul} | {pk} | {ref} | {note} |')
        ix = idx.get((s, t), [])
        if ix:
            w('\nIndex: ' + '; '.join(f'`{n}` ({cols_})' + (' UNIQUE' if u == '1' else '') + (f' WHERE {f}' if f else '') for n, u, f, cols_ in ix))
        w('')
open(sys.argv[1], 'w', encoding='utf-8').write('\n'.join(out) + '\n')
print(total, 'tables')
