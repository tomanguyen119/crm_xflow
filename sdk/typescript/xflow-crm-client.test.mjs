// Self-test of the TypeScript client against the published signing test vector (docs/INTEGRATION_GUIDE.md §3).
// Run: node --experimental-strip-types sdk/typescript/xflow-crm-client.test.mjs   (Node 22.6+; flag not needed on 23.6+)
import assert from 'node:assert/strict';
import { sha256Hex, signRequest, stringToSign, verifyCallback } from './xflow-crm-client.ts';

const secret = 'xfs_test_secret_do_not_use';
const timestamp = '1767225600';
const path = '/api/integration/v1/leads';
const body = '{"fullName":"Nguyễn Văn An","phone":"0912345678","email":"an@example.vn"}';

assert.equal(sha256Hex(body), 'c62b90910446a72408766c909b1111661c67d4a01ebb5c2c1f375381cb3c56ba');
assert.equal(stringToSign(timestamp, 'post', path, body),
  '1767225600\nPOST\n/api/integration/v1/leads\nc62b90910446a72408766c909b1111661c67d4a01ebb5c2c1f375381cb3c56ba');
assert.equal(signRequest(secret, timestamp, 'POST', path, body), 'ea5569bce82fd6d0ceae7cdd377b2be8b27f913b77a161de3659038fdb6c03c6');
assert.equal(verifyCallback(secret, path, Buffer.from(body, 'utf8'), timestamp,
  'ea5569bce82fd6d0ceae7cdd377b2be8b27f913b77a161de3659038fdb6c03c6', 1767225600 + 30), true);
assert.equal(verifyCallback(secret, path, body + ' ', timestamp,
  'ea5569bce82fd6d0ceae7cdd377b2be8b27f913b77a161de3659038fdb6c03c6', 1767225600 + 30), false);
assert.equal(verifyCallback(secret, path, body, timestamp,
  'ea5569bce82fd6d0ceae7cdd377b2be8b27f913b77a161de3659038fdb6c03c6', 1767225600 + 3600), false);
console.log('xflow-crm-client: signing test vector OK');
