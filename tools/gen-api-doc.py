"""Regenerates docs/API_DOCUMENTATION.md from the OpenAPI document of a running API.
Usage: curl -s http://localhost:5080/swagger/v1/swagger.json -o swagger.json && python3 tools/gen-api-doc.py swagger.json"""
import json, collections, re, sys, os
sw = json.load(open(sys.argv[1], encoding='utf-8'))
groups = collections.OrderedDict()
n = 0
for path, ops in sw['paths'].items():
    for m, op in ops.items():
        tag = (op.get('tags') or ['Other'])[0]
        groups.setdefault(tag, []).append((path, m.upper(), op.get('summary') or ''))
        n += 1
out = ['# API DOCUMENTATION — xFlow AI CRM', '',
 f'> Danh mục endpoint được **sinh từ OpenAPI của API đang chạy** (`/swagger/v1/swagger.json`, bật bằng `Swagger:Enabled=true` hoặc môi trường Development; chạy lại `tools/gen-api-doc.py`). Tổng cộng **{n} endpoint** trong {len(groups)} nhóm.',
 '> Hình dạng request/response chi tiết và quy tắc nghiệp vụ: `docs/API_CONTRACT.md` và `docs/modules/*.md`. Tích hợp website (API key + HMAC): `docs/INTEGRATION_GUIDE.md`. Swagger UI: `/swagger`.', '',
 '## Quy ước chung', '',
 '- Base URL: `/api/v1`. JSON camelCase (kể cả dữ liệu dạng dictionary); tiếng Việt không bị escape.',
 '- Xác thực: `Authorization: Bearer <JWT>` từ `POST /api/v1/auth/login` (2FA TOTP nếu bật), làm mới bằng `POST /api/v1/auth/refresh` (refresh token xoay vòng).',
 '- Phân quyền: mỗi endpoint yêu cầu một permission (`[HasPermission]`); dữ liệu lọc theo phạm vi ALL / DEPARTMENT / OWN / CUSTOMER của vai trò.',
 '- Phân trang: `page`, `pageSize`, `search`, `sortBy`, `sortDesc` → `{ items, page, pageSize, totalCount }`.',
 '- Đồng thời: bản ghi có `rowVersion` (base64) — gửi lại khi cập nhật; lệch phiên bản → 409.',
 '- Lỗi: `application/problem+json` `{ title, status, code, errors? }` — 400 validation, 401, 403, 404 (kể cả dữ liệu ngoài phạm vi), 409, 422 vi phạm quy tắc nghiệp vụ, 429 giới hạn tần suất.',
 '- Endpoint công khai: `/api/public/*` (huỷ đăng ký, tracking), endpoint tích hợp website (API key + chữ ký HMAC), webhook ngân hàng (HMAC), `/health`.', '']
for tag, items in groups.items():
    out += [f'## {tag}', '', '| Method | Path | Mô tả |', '|---|---|---|']
    for p, m, s in items:
        s = re.sub(r'\s+', ' ', s).replace('|', '\\|')
        out.append(f'| {m} | `{p}` | {s} |')
    out.append('')
dest = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'docs', 'API_DOCUMENTATION.md')
open(dest, 'w', encoding='utf-8').write('\n'.join(out) + '\n')
print(n, 'endpoints,', len(groups), 'groups')
