<?php
/**
 * xFlow AI CRM – website integration client for PHP 7.4+ (ext-curl, ext-json). Server-side only.
 * Keep the API key / HMAC secret in environment variables, never in HTML or JavaScript.
 *
 * Signing: stringToSign = "{timestamp}\n{METHOD}\n{path}\n{hex(sha256(rawBody))}",
 *          X-Signature  = hex(HMAC-SHA256(secret, stringToSign)) lower-case.
 * See docs/INTEGRATION_GUIDE.md.
 */

declare(strict_types=1);

final class XFlowCrmException extends RuntimeException
{
    /** @var array<string, mixed>|null */
    public $problem;

    public function __construct(int $status, ?array $problem)
    {
        parent::__construct($problem['title'] ?? "xFlow CRM request failed with HTTP $status", $status);
        $this->problem = $problem;
    }
}

final class XFlowCrmClient
{
    public const KINDS = ['leads', 'demo-requests', 'contact-requests', 'pricing-requests', 'trial-requests', 'support-requests'];

    private $baseUrl;
    private $apiKey;
    private $hmacSecret;
    private $timeout;
    private $maxRetries;

    public function __construct(string $baseUrl, string $apiKey, string $hmacSecret, int $timeoutSeconds = 10, int $maxRetries = 3)
    {
        $this->baseUrl = rtrim($baseUrl, '/');
        $this->apiKey = $apiKey;
        $this->hmacSecret = $hmacSecret;
        $this->timeout = $timeoutSeconds;
        $this->maxRetries = $maxRetries;
    }

    public static function stringToSign(string $timestamp, string $method, string $path, string $rawBody): string
    {
        return $timestamp . "\n" . strtoupper($method) . "\n" . $path . "\n" . hash('sha256', $rawBody);
    }

    public static function sign(string $secret, string $timestamp, string $method, string $path, string $rawBody): string
    {
        return hash_hmac('sha256', self::stringToSign($timestamp, $method, $path, $rawBody), $secret);
    }

    /**
     * Verifies a CRM -> website callback. $rawBody must be the exact bytes received (file_get_contents('php://input')).
     */
    public static function verifyCallback(string $callbackSecret, string $path, string $rawBody, ?string $timestamp, ?string $signature,
        ?int $now = null, int $allowedSkew = 300): bool
    {
        if ($timestamp === null || $signature === null || !ctype_digit($timestamp)) {
            return false;
        }
        if (abs(($now ?? time()) - (int)$timestamp) > $allowedSkew) {
            return false;
        }
        return hash_equals(self::sign($callbackSecret, $timestamp, 'POST', $path, $rawBody), strtolower(trim($signature)));
    }

    /** Submits a lead-type request. Reuse the same $idempotencyKey when retrying the same form submission. */
    public function submit(string $kind, array $payload, ?string $idempotencyKey = null): array
    {
        if (!in_array($kind, self::KINDS, true)) {
            throw new InvalidArgumentException("Unknown request kind: $kind");
        }
        return $this->request('POST', "/api/integration/v1/$kind", $payload, $idempotencyKey ?? self::uuid());
    }

    public function sendEvent(array $event, ?string $idempotencyKey = null): array
    {
        return $this->request('POST', '/api/integration/v1/webhook/events', $event, $idempotencyKey ?? (string)$event['eventId']);
    }

    public function ping(): array
    {
        return $this->request('GET', '/api/integration/v1/ping', null, null);
    }

    private function request(string $method, string $path, ?array $body, ?string $idempotencyKey): array
    {
        $url = $this->baseUrl . $path;
        $signPath = parse_url($url, PHP_URL_PATH) ?: $path;
        $raw = $body === null ? '' : json_encode($body, JSON_UNESCAPED_UNICODE | JSON_UNESCAPED_SLASHES | JSON_THROW_ON_ERROR);

        for ($attempt = 0; ; $attempt++) {
            $timestamp = (string)time();
            $headers = [
                'X-Api-Key: ' . $this->apiKey,
                'X-Timestamp: ' . $timestamp,
                'X-Signature: ' . self::sign($this->hmacSecret, $timestamp, $method, $signPath, $raw),
                'Accept: application/json',
            ];
            if ($body !== null) {
                $headers[] = 'Content-Type: application/json; charset=utf-8';
            }
            if ($idempotencyKey !== null) {
                $headers[] = 'Idempotency-Key: ' . $idempotencyKey;
            }

            $responseHeaders = [];
            $ch = curl_init($url);
            curl_setopt_array($ch, [
                CURLOPT_CUSTOMREQUEST => $method,
                CURLOPT_HTTPHEADER => $headers,
                CURLOPT_RETURNTRANSFER => true,
                CURLOPT_TIMEOUT => $this->timeout,
                CURLOPT_HEADERFUNCTION => function ($ch, $line) use (&$responseHeaders) {
                    $parts = explode(':', $line, 2);
                    if (count($parts) === 2) {
                        $responseHeaders[strtolower(trim($parts[0]))] = trim($parts[1]);
                    }
                    return strlen($line);
                },
            ]);
            if ($body !== null) {
                curl_setopt($ch, CURLOPT_POSTFIELDS, $raw);
            }
            $response = curl_exec($ch);
            $status = (int)curl_getinfo($ch, CURLINFO_RESPONSE_CODE);
            $curlError = curl_error($ch);
            curl_close($ch);

            if ($response !== false && $status >= 200 && $status < 300) {
                return json_decode((string)$response, true, 512, JSON_THROW_ON_ERROR);
            }
            $retryable = $response === false || $status === 429 || $status >= 500;
            if (!$retryable || $attempt >= $this->maxRetries) {
                if ($response === false) {
                    throw new RuntimeException('xFlow CRM request failed: ' . $curlError);
                }
                throw new XFlowCrmException($status, json_decode((string)$response, true) ?: null);
            }
            $retryAfter = (int)($responseHeaders['retry-after'] ?? 0);
            sleep($retryAfter > 0 ? $retryAfter : (2 ** $attempt));
        }
    }

    private static function uuid(): string
    {
        $b = random_bytes(16);
        $b[6] = chr(ord($b[6]) & 0x0f | 0x40);
        $b[8] = chr(ord($b[8]) & 0x3f | 0x80);
        return vsprintf('%s%s-%s-%s-%s-%s%s%s', str_split(bin2hex($b), 4));
    }
}
