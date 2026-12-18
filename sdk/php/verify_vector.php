<?php
// Self-test of XFlowCrmClient against the published signing test vector (docs/INTEGRATION_GUIDE.md §3).
// Run: php sdk/php/verify_vector.php
declare(strict_types=1);
require __DIR__ . '/XFlowCrmClient.php';

$secret = 'xfs_test_secret_do_not_use';
$timestamp = '1767225600';
$path = '/api/integration/v1/leads';
$body = '{"fullName":"Nguyễn Văn An","phone":"0912345678","email":"an@example.vn"}';
$expected = 'ea5569bce82fd6d0ceae7cdd377b2be8b27f913b77a161de3659038fdb6c03c6';

$ok = hash('sha256', $body) === 'c62b90910446a72408766c909b1111661c67d4a01ebb5c2c1f375381cb3c56ba'
    && XFlowCrmClient::sign($secret, $timestamp, 'POST', $path, $body) === $expected
    && XFlowCrmClient::verifyCallback($secret, $path, $body, $timestamp, $expected, 1767225600 + 30)
    && !XFlowCrmClient::verifyCallback($secret, $path, $body . ' ', $timestamp, $expected, 1767225600 + 30);

echo $ok ? "XFlowCrmClient.php: signing test vector OK\n" : "XFlowCrmClient.php: signing test vector FAILED\n";
exit($ok ? 0 : 1);
