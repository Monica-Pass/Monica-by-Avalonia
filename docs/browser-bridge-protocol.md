# Browser Bridge Protocol

The Monica desktop browser bridge is a versioned, authenticated HTTP protocol exposed only on the IPv4 loopback interface. Version 2 supports Chrome and Edge Manifest V3 extensions.

## Trust boundary

The official extension service worker resolves the active tab, selected frame and current document through browser APIs. It derives the target origin from that verified frame, not a content-script supplied URL. Monica accepts only HTTPS target origins and returns credentials whose stored website host is equal to, or a parent domain of, the requested host.

The bridge token authorizes the installed extension for the current unlocked vault session. The token is a 256-bit random base64url value. It is never persisted by Monica and is revoked when the vault locks, browser integration is disabled, the listening port changes, Monica exits, or Monica restarts.

The official Monica-for-Extension client stores the paired token only in trusted-context `chrome.storage.session`, never in local/sync storage or vault backups. Disconnecting or detecting a revoked token removes it; a browser-session restart clears it. A revoked token has no value because a new token is generated whenever the bridge starts. The bearer token and extension origin are not a defense against malicious processes running as the same OS user.

Pair through the official extension's **Settings and backup > Connect to Monica Desktop** page using the desktop port (default `49152`) and temporary token. Both vaults must be unlocked. Popup and inline menus receive only summaries marked as Desktop; the worker requests one password only after an explicit selection and sends the selected username and password to the verified document. The extension never submits the form, imports desktop items, writes back, or uses desktop TOTP and Passkeys. Firefox is unsupported.

## Transport

- Address: `127.0.0.1`
- Configurable port: `1024` through `65535`
- Maximum request headers: 16 KiB
- Maximum request body: 8 KiB
- Maximum serialized credential response: 64 KiB (65,536 UTF-8 bytes, including the JSON envelope and escaping)
- Request timeout: 5 seconds
- Maximum concurrent clients: 4
- Cache policy: `Cache-Control: no-store`
- Browser callers: only the exact origin `chrome-extension://lebnfedmijifofonogjdphpojihgohmc`

Every authenticated request uses `Authorization: Bearer <session-token>`. Token comparison uses fixed-time byte comparison.

The allowed caller ID is derived from the fixed public `key` in `Monica-for-Extension/public/manifest.json`: SHA-256 of the base64-decoded public key, taking its first 16 bytes and mapping each hexadecimal digit `0`–`f` to `a`–`p`. Chrome and Chromium-based Edge both use the resulting `chrome-extension://` origin. Other extension IDs, Firefox `moz-extension://` origins, legacy `ms-browser-extension://` origins, and origins with added paths or ports are not allowed. There is no wildcard or production bypass.

Allowed origins retain CORS support for `POST` and `OPTIONS`, with `Authorization` and `Content-Type` allowed headers and `Vary: Origin`. Preflight does not require a bearer token; actual requests do. Missing or unsupported caller origins receive HTTP 403 with `{"error":"extension_origin_required"}` and no `Access-Control-Allow-Origin` header.

## Version 2 endpoints

The current extension requires v2. A v1-only desktop returns HTTP 404 for the session check and the extension prompts the user to update.

### `POST /v2/session/check`

Validates the session without reading vault records and returns `{"ready":true,"protocolVersion":2}`.

### `POST /v2/credentials/query`

Send `{"origin":"https://accounts.example.com"}` as JSON. Each item has exactly four fields.

```json
{"items":[{"id":7,"title":"Example","username":"person@example.com","website":"https://example.com"}]}
```

### `POST /v2/credentials/read`

On explicit selection send `{"origin":"https://accounts.example.com","id":7}` as JSON. The ID must be a positive JavaScript safe integer. The desktop matches the current unlocked vault against the origin again and returns the selected item with its password in the same envelope. Missing or ambiguous matches return `{"items":[]}`. Both v2 responses use the same 64 KiB limit as v1.

## Legacy version 1 endpoints

These endpoints remain available to existing clients. The current extension never calls them.

### `POST /v1/session/check`

Validates pairing without reading vault records.

```json
{
  "ready": true,
  "protocolVersion": 1
}
```

### `POST /v1/credentials/query`

Requires `Content-Type: application/json`.

```json
{
  "origin": "https://accounts.example.com"
}
```

Successful responses contain only fields required for login selection and filling:

```json
{
  "items": [
    {
      "id": 7,
      "title": "Example",
      "username": "person@example.com",
      "password": "secret",
      "website": "https://example.com"
    }
  ]
}
```

Deleted and archived entries are excluded. Notes, custom fields, attachments, passkeys, TOTP seeds, card data, and password history are never returned.

The complete serialized successful response must not exceed 65,536 UTF-8 bytes. Responses exactly at the limit are allowed. If the complete result would exceed the limit, the bridge returns HTTP 413 (`Payload Too Large`) with only `{"error":"credential_response_too_large"}` instead of any credentials. Results are never truncated or partially returned. The error retains CORS headers for the allowed caller and `Cache-Control: no-store`, and contains no exception details.

## Rejection rules

The bridge rejects missing or invalid extension origins, missing or invalid bearer tokens, HTTP target origins, user-info components in target URLs, unsupported methods and paths, duplicate headers, transfer encoding, oversized payloads, malformed JSON, and requests exceeding the deadline. Error responses contain stable error codes without exception details.
