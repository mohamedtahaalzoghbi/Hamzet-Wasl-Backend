# Hamzet Wasl — API Contract (Phase 1)

The single source of truth for Flutter/Web clients consuming `https://<host>/api/v1`.
Everything here is implemented in Phase 1 and verified against the running API.
Phase 2 endpoints follow the same rules and will be added in their own sections when delivered.

- Machine-readable sibling: `docs/openapi.json` (exported from the running app; validated in CI).
- Conventions and assumptions live in `docs/OPEN_QUESTIONS.md`.
- Table-to-endpoint mapping lives in `docs/ERD_TO_API_MAP.md`.
- The deviations from the master prompt live in `docs/DEVIATIONS.md`.
- The change history lives in `docs/CHANGELOG.md`.

## 1. Global conventions

| Concern | Rule |
|---|---|
| Base path | All endpoints live under `/api/v1` |
| Envelope | Every JSON response (success and error) uses the envelope below |
| JSON | camelCase property names; enums as lowercase snake_case strings |
| IDs | GUIDs, lowercase hyphenated |
| Dates | ISO-8601 UTC with the `Z` suffix (`2026-01-15T10:30:00Z`) — every timestamp, wherever it comes from |
| Phone | E.164 (`+201012345678`); input accepts `01xxxxxxxxx` and is normalised server-side |
| Pagination | `?page=1&pageSize=20` (default 1/20, max 100); paged payloads are `PagedResult` |
| Errors | Stable English `code` + Arabic human `message`; `fields` lists per-property violations |
| Auth | `Authorization: Bearer <accessToken>` |
| Clock | All timestamps are produced by the server in UTC; client-supplied times are validated, never trusted |
| Trace | Each response carries a `traceId` string (echo it in bug reports) |
| No content | The endpoints marked `204` answer with an **empty body** (no envelope) |
| Files | The file endpoint answers with the binary content, not with the envelope |

### Success envelope

```json
{
  "success": true,
  "data": { },
  "error": null,
  "traceId": "0HN7..."
}
```

### Error envelope

```json
{
  "success": false,
  "data": null,
  "error": {
    "code": "VALIDATION_ERROR",
    "message": "بيانات الطلب غير صحيحة.",
    "fields": { "email": ["صيغة البريد الإلكتروني غير صحيحة."] }
  },
  "traceId": "0HN7..."
}
```

Status codes are conventional (200/201/204/400/401/403/404/409/413/422/429/500).
Clients must branch on `error.code`, never on `error.message` (messages are Arabic and may change).

### Paged payload

```json
{ "items": [], "page": 1, "pageSize": 20, "totalCount": 42 }
```

### HTTP status → error-code map (Phase 1 codes)

Only the codes the API really produces are listed.

| code | Status | Meaning |
|---|---|---|
| `VALIDATION_ERROR` | 400 | Request failed validation, `fields` populated |
| `UNAUTHORIZED` | 401 | Missing/expired access token, wrong credentials, locked account |
| `FORBIDDEN` | 403 | Authenticated but role not permitted |
| `NOT_FOUND` | 404 | Resource missing or not owned by caller |
| `CONFLICT` | 409 | Generic conflict |
| `EMAIL_ALREADY_EXISTS` | 409 | Registration email taken |
| `PHONE_ALREADY_EXISTS` | 409 | The phone number is already used by another account |
| `INVALID_CREDENTIALS` | 401 | Login failed (unknown address, wrong password or locked account) |
| `ACCOUNT_SUSPENDED` | 403 | Admin suspended this account |
| `EMAIL_NOT_VERIFIED` / `PHONE_NOT_VERIFIED` | 422 | Action requires a verified channel first |
| `OTP_EXPIRED` | 422 | The code expired |
| `OTP_INVALID` | 400/422 | The code is wrong, or the password reset token is invalid |
| `OTP_TOO_MANY_ATTEMPTS` | 422 | Too many wrong codes |
| `OTP_RESEND_TOO_SOON` | 429 | Cooldown between two codes |
| `REGISTRATION_EXPIRED` | 422 | The pending registration is unknown, consumed or expired — register again |
| `GOOGLE_NOT_CONFIGURED` | 503 | Google client id is not configured |
| `GOOGLE_TOKEN_INVALID` | 401 | Google id token rejected |
| `VERIFICATION_INCOMPLETE` | 422 | Volunteer verification steps unfinished |
| `DOCUMENTS_MISSING` | 422 | Organization submit lacks required documents |
| `PROFILE_INCOMPLETE` | 422 | Organization submit lacks a complete profile (the message lists what is missing) |
| `DOCUMENT_TYPE_INVALID` | 400 | Unknown document type path segment |
| `ORGANIZATION_ALREADY_SUBMITTED` | 409 | A review is already pending |
| `DELETION_REQUEST_ALREADY_PENDING` | 409 | The caller already has a pending account-deletion request |
| `FILE_TOO_LARGE` | 413 | The uploaded file is bigger than the limit of its category |
| `REQUEST_TOO_LARGE` | 413 | The request itself is bigger than the limit of the endpoint |
| `FILE_TYPE_NOT_ALLOWED` | 400 | Extension, content type or magic bytes rejected |
| `INTERVIEW_SLOT_UNAVAILABLE` | 409 | Slot taken/cancelled/past |
| `INTERVIEW_ALREADY_BOOKED` | 409 | Volunteer holds an active booking |
| `INVALID_STATE` | 422 | Transition not allowed in the current state |
| `SELF_ACTION_NOT_ALLOWED` | 422 | E.g. admin acting on own account |
| `ACCESSIBILITY_NOT_ALLOWED` | 403 | Only `disabled_user` may own accessibility settings |
| `RATE_LIMITED` | 429 | Rate limit hit; the answer carries a `Retry-After` header |
| `INTERNAL_ERROR` | 500 | Unexpected; traceId for support |

## 2. Authentication

Roles: `disabled_user`, `volunteer`, `association`, `company`, `admin`.
`admin` is never publicly registrable (seeded). Access tokens live 15 minutes, refresh tokens 30 days,
are single-use (rotation on every `/auth/refresh`), stored server-side hashed.

Only an **access token** authenticates a request: a refresh token or a Google registration ticket
is rejected with 401, even if it is sent as a bearer token.

| Method | Path | Auth | Description |
|---|---|---|---|
| POST | `/auth/register` | – | Start registration for the 4 public roles: validates the data and sends the phone OTP; **no account is created yet** (200 `RegisterPending`) |
| POST | `/auth/register/complete` | – | `registrationTicket` + OTP code → creates the account and returns the session (201 `Auth`) |
| POST | `/auth/register/resend` | – | New OTP code for a pending registration (204) |
| POST | `/auth/login` | – | Email or phone + password (200) |
| POST | `/auth/google` | – | Google ID token sign-in (200); a first-time user gets `registrationRequired` in the payload, and after supplying role/phone/terms gets `phoneVerificationRequired` — the account is created through `/auth/register/complete` like any other registration |
| POST | `/auth/refresh` | – | Rotate refresh token → new pair (200) |
| POST | `/auth/logout` | Bearer | Revoke the supplied refresh token (204) |
| POST | `/auth/forgot-password` | – | Always 204 (never reveals existence) |
| POST | `/auth/reset-password` | – | Email + `token` + new password (204) |
| POST | `/auth/change-password` | Bearer | Current + new password (204) |
| POST | `/auth/email/send-code` \| `/auth/email/verify` | Bearer | 6-digit email OTP (204) |
| POST | `/auth/phone/send-code` \| `/auth/phone/verify` | Bearer | 6-digit phone OTP (204) |
| GET | `/auth/session` | Bearer | Current `UserSession` (200) |

`POST /auth/register` body:

```json
{
  "role": "volunteer",
  "name": "أحمد",                    // personal roles: disabled_user, volunteer
  "organizationName": "شركة أمجاد",  // organization roles: association, company
  "email": "user@example.com",
  "phone": "01012345678",
  "password": "Passw0rd!2026",
  "confirmPassword": "Passw0rd!2026",
  "termsAccepted": true,
  "policyVersion": "1.0"
}
```

`200` → `RegisterPending` (below). Failed: 409 `EMAIL_ALREADY_EXISTS` / `PHONE_ALREADY_EXISTS`,
400 `VALIDATION_ERROR`.

**Nothing is persisted at this step.** The phone, email and password do not reach the
database before the phone ownership is proven. The pending state is a short-lived,
server-side record (cache, expires with the code after 10 minutes); the returned
`registrationTicket` is an opaque id for it and carries no personal data and no password.

`RegisterPending` payload:

```json
{
  "requiresPhoneVerification": true,
  "registrationTicket": "…",
  "expiresAt": "2026-01-15T10:40:00Z",
  "phone": "+201012345678"
}
```

`POST /auth/register/complete` body `{ "registrationTicket": "…", "code": "<otp-code>" }` →
`201 Auth` (see `/auth/login`); the account is created with `phoneVerified: true`. Failed:
422 `OTP_INVALID` (with remaining attempts), 422 `OTP_EXPIRED`, 422 `OTP_TOO_MANY_ATTEMPTS`,
422 `REGISTRATION_EXPIRED` (unknown/used/expired ticket — start over), 409
`EMAIL_ALREADY_EXISTS` / `PHONE_ALREADY_EXISTS` (re-checked at creation). The ticket is
single-use: a successful complete consumes it.

`POST /auth/register/resend` body `{ "registrationTicket": "…" }` → 204 with a fresh code.
Failed: 422 `REGISTRATION_EXPIRED`, 429 `OTP_RESEND_TOO_SOON`. Resends renew the code but
cannot keep a registration alive forever: the whole flow ends 30 minutes after the first
code. With the in-memory cache an API restart drops the pending state; with Redis
configured it survives restarts. Either way the client simply registers again — no account
was created, so nothing conflicts. Ticket consumption is atomic: a per-ticket lock (Redis
lock when Redis is configured, in-process lock otherwise) serializes code verification,
attempt counting and ticket deletion.

Google sign-up follows the same rule: a first-time Google user that supplies
`role`/`phone`/`termsAccepted` gets `phoneVerificationRequired` (a `RegisterPending`)
instead of a session, and finishes through `/auth/register/complete` like any other
registration; the completed account starts with `emailVerified: true` (Google proved it).

`POST /auth/login` body `{ "emailOrPhone": "user@example.com", "password": "Passw0rd!2026" }` →
`200 Auth`. Failed: 401 `INVALID_CREDENTIALS` (unknown address, wrong password **or a locked
account**) or 403 `ACCOUNT_SUSPENDED`. After five failed attempts the account is locked for
15 minutes.

`Auth` payload (login and completed registration):

```json
{
  "userId": "…",
  "role": "volunteer",
  "accountStatus": "active",
  "email": "user@example.com",
  "emailVerified": false,
  "phone": "+201012345678",
  "phoneVerified": false,
  "displayName": "أحمد",
  "accessToken": "…",
  "accessTokenExpiresAt": "2026-01-15T10:45:00Z",
  "refreshToken": "…",
  "refreshTokenExpiresAt": "2026-02-14T10:30:00Z"
}
```

Registering organization accounts (`association`, `company`) creates the organization row with
`approval_status='pending'`. Their `accountStatus` starts as `pending_approval`.

### Phone verification and change

`POST /auth/phone/send-code` sends a code to the number given in the body. The number stays
**pending** until the code is verified: the account keeps the number it owns and no other
account can take a number over. `POST /auth/phone/verify` applies the number (409
`PHONE_ALREADY_EXISTS` if another account owns it). One code per number per minute.

## 3. Meta (public reference data)

| Method | Path | Returns |
|---|---|---|
| GET | `/meta/account-types` | `[{key, nameAr, descriptionAr}]` |
| GET | `/meta/governorates` | `[{key, nameAr, areas:[{key,nameAr}]}]` |
| GET | `/meta/governorates/{key}/areas` | `[{key, nameAr}]` |
| GET | `/meta/business-fields` | `[{key, nameAr}]` |
| GET | `/meta/employee-ranges` | `[{key, nameAr}]` |
| GET | `/meta/skills` | `[{id, key, nameAr}]` |
| GET | `/meta/interests` | `[{id, key, nameAr}]` |
| GET | `/meta/need-types` | `[{id, key, nameAr, descriptionAr}]` (visual, motor, hearing) |
| GET | `/meta/accommodations` | `[{id, key, nameAr, category}]` |

The governorate/area lists are **database-backed** (tables `GOVERNORATE` and `AREA`, active rows
only, cached in memory for ten minutes). While the two tables are empty (a database that has not
been seeded yet) the static fallback catalogue is served. `{key}` accepts the stable code
(`cairo`) or the Arabic name (`القاهرة`); an unknown governorate answers **404** `NOT_FOUND`.
The volunteer-location and organization-profile endpoints validate against the same catalogue and
answer **400** `VALIDATION_ERROR` with the `governorate`, `serviceArea` or `city` field key.

## 4. Profile (`RoleNames` any authenticated user)

| Method | Path | Description |
|---|---|---|
| GET | `/me/profile` | Own profile (200) |
| PUT | `/me/profile` | `{displayName, bio, city, visibility}` (`public|followers|private`) (200) |
| PUT | `/me/profile/avatar` | multipart `file` (PNG/JPG/WebP ≤ 5 MB) → `{ "avatarUrl": "…" }` (200) |
| PUT | `/me/interests` | `{interestIds:[int]}` replaces the set (204) |
| PUT | `/me/skills` | `{skillIds:[int]}` replaces the set (204) |
| POST | `/me/deletion-request` | Creates the caller's `pending` deletion request; 201 with `{deletionRequestId, status, requestedAt}`; 409 `DELETION_REQUEST_ALREADY_PENDING` while one is pending |
| POST | `/me/delete-account` | `{password?}`; deletes the caller's own account at once (204); 401 on a wrong or missing password; 403 for an admin |
| GET | `/me/notifications` | Notification centre, paged and newest first (`?page=1&pageSize=20`, size clamped to 1..100) (200) |
| PUT | `/me/notifications/{id}/read` | Marks one notification read; idempotent (204); 404 when the id is unknown or belongs to another user |

Note: skills are the volunteer competency list; organizations use `business-field`.

The deletion request only **asks** for deletion: the account stays usable until an admin approves
it and the anonymisation runs (`POST /admin/deletion-requests/{id}/resolve`). There is no
withdrawal endpoint in Phase 1 because the Figma has no such action.

## 5. Accessibility profile (`disabled_user` only)

| Method | Path | Description |
|---|---|---|
| GET | `/me/accessibility` | Current settings (200) or 404 `NOT_FOUND` if never created |
| PUT | `/me/accessibility` | Upsert (creates on first call) (200) |
| DELETE | `/me/accessibility` | Consent withdrawal; deletes the row and resets the need type (204) |

`PUT` body:

```json
{
  "needType": "visual",               // primary: visual | motor | hearing
  "needTypes": ["visual", "hearing"], // optional: 1–3 distinct values; first must equal needType
  "theme": "system",                  // system | light | dark | high_contrast
  "fontScale": 1.0,                  // 1.0 – 2.0
  "reducedMotion": false,
  "interactionMode": "touch",        // touch | keyboard | screen_reader | voice
  "notificationMode": "in_app",      // in_app | push | visual_alert | vibration
  "manualOverrides": { "any": "json" } // optional; JSON object ≤ 4 KB, client-owned
}
```

- `needType` is always stored in `ACCESSIBILITY_PROFILE.need_type_id`; it is the **primary** need.
- `needTypes` is optional. It accepts **1 to 3** values, rejects duplicates, and its **first item
  must equal `needType`**. When omitted, the request means `["<needType>"]`, so older clients keep
  working.
- The additional needs are stored in `manual_overrides.needTypes` (the schema still has a single
  `need_type_id` column). If a request contains only one need type, that key is removed.
- `manualOverrides` must be a valid JSON value and must not exceed **4 KB (4096 bytes, UTF-8)**.

Response `Accessibility` adds `needTypes` (the declared list, primary first), `updatedAt` and
`effectivePreset` — the **calculated** preset the client should render.

### How `effectivePreset` is calculated

Precedence: **manual overrides → the user's own preferences → need-type defaults → neutral defaults**.

| Need type | Theme | Font scale | Reduced motion | Interaction | Notification |
|---|---|---|---|---|---|
| `visual` | `high_contrast` | 1.25 | false | `screen_reader` | `visual_alert` |
| `hearing` | `dark` | 1.0 | false | `touch` | `visual_alert` |
| `motor` | `light` | 1.0 | true | `keyboard` | `vibration` |

- A value the user changed away from the neutral baseline is always kept.
- A value the user never chose (still `system` / `1.0` / `false` / `touch` / `in_app`) is filled
  from the need type.
- **Several needs at once**: send them in `needTypes` (`["visual","hearing"]`). The declared
  `needType` is applied first and the first need type that suggests a value wins; the other needs
  only fill the values the first one leaves open. The user's own preferences still win over the
  need types. Older clients may keep writing the same list directly in
  `manualOverrides.needTypes`; that legacy form is still honoured when `needTypes` is omitted.
- `manualOverrides` may set `theme`, `fontScale`, `reducedMotion`, `interactionMode`,
  `notificationMode`, `highContrast` and `textDirection` directly; it has the highest priority.

`effectivePreset` = `{ theme, fontScale, reducedMotion, interactionMode, notificationMode,
highContrast, textDirection, needType, needTypes }`.

Non-`disabled_user` callers get 403 `ACCESSIBILITY_NOT_ALLOWED`.

## 6. Volunteer

| Method | Path | Description |
|---|---|---|
| GET/PUT | `/me/volunteer-profile` | `{introduction, helpMode, skillLevel, weeklyHours (1–168), experienceNotes, skillIds}` (200) |
| GET/PUT | `/me/volunteer-location` | `{governorate, serviceArea, latitude?, longitude?, serviceRadiusKm? (1–100, optional)}` (200) |
| GET | `/me/verification` | `Verification` status object (drives the verification wizard UI) (200) |
| POST | `/me/verification/evidence` | multipart `evidenceType` + `file` (images ≤ 10 MB); `national_id_front` \| `national_id_back` \| `face_photo` (204) |
| PUT | `/me/verification/social-links` | `{links:[{platform,url}]}`; `platform` ∈ `facebook\|linkedin\|instagram` (204) |
| GET | `/interview-slots` | the upcoming slots with their status — a **volunteer token is required** (200) |
| POST | `/me/verification/interview` | `{interviewSlotId}` — book atomically (200) |
| PUT | `/me/verification/interview` | change booking (blocked once admin approved) (200) |
| DELETE | `/me/verification/interview` | cancel booking (frees slot; blocked once approved) (200) |
| PUT | `/me/availability` | `{slots:[{startsAt, endsAt, timezone}]}` — ordered, non-overlapping, future (200) |
| GET | `/me/availability` | own availability (200) |
| GET | `/me/training` | `{moduleId, title, version, attempts:[{attemptId, score, result, completedAt}]}` (200) |
| POST | `/me/training/{moduleId}/attempts` | `{score 0–100}`; ≥ 70 = `passed` (200) |

`Verification` shape:

```json
{
  "status": "interview_scheduled",
  "currentStep": "interview",
  "reviewId": "…",
  "interviewAt": "2026-01-20T12:00:00Z",
  "canSubmit": true,
  "canBookInterview": true,
  "steps": [{ "key": "national_id_front", "titleAr": "…", "completed": true, "required": true }],
  "uploadedEvidenceTypes": ["national_id_front", "national_id_back", "face_photo"],
  "socialLinks": [{ "platform": "linkedin", "url": "https://…" }]
}
```

- `status` ∈ `unverified`, `interview_scheduled`, `approved`, `rejected`.
- `steps[].key` ∈ `email`, `phone`, `national_id_front`, `national_id_back`, `social_links`,
  `face_photo`, `interview`, `decision`.
- `currentStep` ∈ the same values plus `admin_review` (waiting for the admin), `completed`
  (approved) and `reapply` (rejected).
- `uploadedEvidenceTypes` ∈ `national_id_front`, `national_id_back`, `face_photo`.

Lifecycle: `unverified` → verify the email → verify the phone → upload the three evidence files
→ add a social link → book the interview → `interview_scheduled` → admin `approve` → `approved`,
or `rejected` (the review goes back to `draft` and the volunteer can apply again).
Rejection is silent to volunteers (no `decision_notes` in `VERIFICATION_REVIEW`; the reason lives
in `ADMIN_AUDIT`).

## 7. Organization (`association` and `company` only)

| Method | Path | Description |
|---|---|---|
| GET | `/me/organization` | Current organization profile (403 for a non-organization account) (200) |
| PUT | `/me/organization` | `{name, field, description, governorate, city, website?, employeeCountRange, contactInformation?}` (200) |
| PUT | `/me/organization/logo` | multipart image (PNG/JPG/WebP ≤ 5 MB) → `{ "logoUrl": "…" }` (200) |
| PUT | `/me/organization/cover` | multipart image (PNG/JPG/WebP ≤ 5 MB) → `{ "coverUrl": "…" }` (200) |
| PUT | `/me/organization/documents/{documentType}` | `commercial_register` \| `tax_card` \| `address_proof` (PDF/JPG/PNG/WebP ≤ 10 MB); `license` optional (200) |
| POST | `/me/organization/submit` | Create/refresh admin review (200) |
| GET | `/me/organization/review-status` | `{approvalStatus, reviewId?, reviewStatus?, requestedAt?, decidedAt?, decisionNotes?, missingDocuments[], canSubmit}` (200) |

Rules:
- `documents` returns `[ {documentType, uploadedAt} ]` (no keys or URLs).
- `canSubmit` is true only when the profile is complete **and** the three required documents
  and the logo exist.
- Submit with gaps → 422 `PROFILE_INCOMPLETE` or 422 `DOCUMENTS_MISSING` (never a partial state).
- Rejected organizations stay `pending_approval` and may edit + resubmit; each submit creates a new review.
- On approval `approval_status='approved'`, `account_status='active'`, and the owner is notified.

## 8. Admin (`admin` only)

| Method | Path | Description |
|---|---|---|
| GET | `/admin/volunteer-reviews` | paged; filter `?status=` (200) |
| GET | `/admin/volunteer-reviews/{reviewId}` | detail incl. evidence short-lived URLs (200) |
| POST | `/admin/volunteer-reviews/{reviewId}/decision` | `{approve, notes?}` — `notes` is optional (not persisted on `VERIFICATION_REVIEW`) (204) |
| GET | `/admin/organization-reviews` | paged; filter `?status=` (200) |
| GET | `/admin/organization-reviews/{reviewId}` | detail incl. documents short-lived URLs (200) |
| POST | `/admin/organization-reviews/{reviewId}/decision` | `{approve, notes?}` — `notes` is **required when `approve=false`** (204) |
| GET | `/admin/interview-slots` | list (200) |
| POST | `/admin/interview-slots` | create `{startsAt, durationMinutes}` (201) |
| DELETE | `/admin/interview-slots/{slotId}` | free slot (available + unbooked only) (204) |
| PUT | `/admin/users/{userId}/suspension` | `{suspend, reason?}`; org suspension restores `pending_approval` when applicable (204) |
| POST | `/admin/users/{userId}/ban` | `{reason?}`; permanent ban, no way back (204); 403 for an admin, 422 for yourself |
| DELETE | `/admin/users/{userId}` | permanently erases the account (204); 403 for an admin, 422 for yourself, 409 if already deleted |
| GET | `/admin/deletion-requests` | paged queue; filter `?status=` (200) |
| POST | `/admin/deletion-requests/{id}/resolve` | `{approve, notes?}`; approve runs the anonymisation (204) |
| GET | `/admin/audit` | paged audit trail `[ {auditId, actorUserId, action, targetType, targetId, outcome, occurredAt} ]` (200) |

Reviewer evidence/document URLs are short-lived signed URLs (**10-minute** expiry).
All decisions are written to `ADMIN_AUDIT`.
Interview booking, change, cancel and both decision endpoints use conditional atomic
updates, so concurrent duplicates answer 409/422 instead of corrupting state, and
`UX_VERIFICATION_REVIEW_volunteer_open` guarantees one open round per volunteer.

## 9. Files

| Method | Path | Description |
|---|---|---|
| GET | `/files?key={key}&expires={unix}&signature={hmac}` | Validates the HMAC and streams the content (200, `application/octet-stream` or the real media type); 401 when the signature is invalid, 404 when the file is gone |

The key, the expiry and the signature are **query parameters** (the key contains slashes).
Direct media (`/media/{userId}/{file}.png`) is only for public assets (logos, covers, avatars).
Evidence and organization documents are **private** — they always require signature + expiry and
are stored outside the web root.

## 10. Real-time notifications (SignalR)

- Route: `/hubs/notifications`
- Auth: send `Authorization: Bearer <accessToken>` on negotiate. The browser transports
  (WebSocket/SSE) cannot set headers, so the negotiate call may carry the token as the
  `access_token` query parameter.
- Client method: **`notificationReceived(NOTIFICATION)`** with the payload:

```json
{
  "id": "…",
  "type": "organization_approved",
  "titleAr": "تم اعتماد مؤسستك",
  "bodyAr": "تم اعتماد مؤسستك. يمكنك الآن نشر الفرص والخدمات.",
  "createdAt": "2026-01-15T10:30:00Z",
  "payloadJson": "{\"channel\":\"in_app\",\"targetType\":\"organization_review\",\"targetId\":\"…\"}"
}
```

- `type` ∈ `organization_approved`, `organization_rejected`, `verification_approved`,
  `verification_rejected`, `interview_booked`, `interview_changed`, `interview_cancelled`,
  `account_suspended`, `account_reactivated`.
- Emitted on: organization approval/rejection, volunteer verification approval/rejection,
  interview booked/changed/cancelled, suspension and reactivation.

### Notification centre (REST)

The same rows that are pushed over SignalR are readable as history, so a client that was
offline can recover what it missed.

```
GET  /api/v1/me/notifications?page=1&pageSize=20
PUT  /api/v1/me/notifications/{notificationId}/read
```

```json
{
  "items": [
    {
      "id": "…",
      "type": "organization_approved",
      "titleAr": "تم اعتماد مؤسستك",
      "bodyAr": "تم اعتماد مؤسستك. يمكنك الآن نشر فرصك وخدماتك.",
      "createdAt": "2026-01-15T10:30:00Z",
      "isRead": false,
      "readAt": null
    }
  ],
  "page": 1,
  "pageSize": 20,
  "totalCount": 1
}
```

- Ordering is `createdAt` **descending**; the id breaks ties, so paging is stable.
- `PUT …/read` writes `NOTIFICATION.read_at` once. A second call answers 204 without moving the
  timestamp (idempotent), and another user's id answers 404 `NOT_FOUND` (no existence leak).
- **Limitation:** `payloadJson` (the target type/id) exists only in the live SignalR event.
  `NOTIFICATION` has no column for it, so history items do not carry it; a deep link from a
  historical row needs the deferred `payload_json` column (see `docs/DEVIATIONS.md`, entry 19).

## 11. Uploads

| Category | Limit | Error |
|---|---|---|
| Logo, cover, avatar | 5 MB | `FILE_TOO_LARGE` (413) |
| Organization documents | 10 MB | `FILE_TOO_LARGE` (413) |
| Verification evidence | 10 MB | `FILE_TOO_LARGE` (413) |
| Any request | the endpoint limit (file limit + 1 MB) | `REQUEST_TOO_LARGE` (413) |

The extension, the content type and the magic bytes are all validated; a rejected file answers
400 `FILE_TYPE_NOT_ALLOWED`.

## 12. Non-functional guarantees

- **No PII in logs**: Serilog never writes the request URLs (they carry the file signatures and
  the SignalR token) and no email, phone or token reaches the log file.
- **Envelope consistency**: even 5xx responses pass through the exception middleware and use the
  standard envelope with `INTERNAL_ERROR`.
- **Idempotent lookups**: GET endpoints are side-effect free; PUT upserts replace-entire-set semantics.
- **Localization**: `message` is always Arabic (Egyptian); `code` is stable ASCII.
- **OpenAPI**: served at `/swagger/v1/swagger.json` **in development only**; the exported copy is
  committed to `docs/openapi.json` with a CI drift check.
- **Rate limiting**: the authentication, OTP and upload endpoints are limited per identity; the
  answer carries `Retry-After`.

## 13. Social: post media, full profiles, direct chat (v2.6)

### Post images

| Method | Path | Description |
|---|---|---|
| POST | `/social/posts/{id}/media` | multipart `file` (PNG/JPG/WebP ≤ 5 MB) + form field `altText` (required). Author only, up to 4 images per post. 201 → `{mediaId, url, altText}` |

`altText` is required for every image (the `POST_MEDIA` check constraint enforces it in the
database); it is the text screen readers announce. Every `PostDto` (feed, post detail, create
response) carries `media: [{mediaId, url, altText}]`, empty when the post has no images.

### Full public profile

`GET /social/users/{id}` keeps its original fields and adds:

| Field | Content |
|---|---|
| `bio`, `city`, `avatarUrl`, `memberSince` | From the owner's profile |
| `volunteer` | `{introduction, governorate, serviceArea, weeklyHours, skillLevel, verificationStatus, skills[], interests[]}` when the account is a volunteer, else `null` |
| `organization` | `{organizationId, name, organizationType, field, description, governorate, city, website, logoUrl, approvalStatus}` for association/company/shop, else `null` |
| `needType` | The need type of a person with a disability (`visual\|motor\|hearing`), else `null` |

Visibility rules: `public` shows everything; `followers` shows the extra fields to followers
(and the owner) only; `private` shows them to the owner only. Identity fields (name, role,
counts, follow state) are always visible.

### Direct chat (`Member` policy: every role except `admin`)

| Method | Path | Description |
|---|---|---|
| GET | `/chat/conversations` | The caller's conversations, newest activity first: `{conversationId, other:{userId, displayName, role, avatarUrl}, lastMessageBody, lastMessageSenderId, lastMessageAt, unreadCount, createdAt}` (200) |
| POST | `/chat/conversations` | `{userId}` opens the direct conversation with that user, creating it on first contact; the same pair always returns the same conversation (200). 400 when `userId` is the caller, 404 when the user does not exist |
| GET | `/chat/conversations/{id}/messages` | Paged, newest first (`?page=1&pageSize=20`); members only, others get 404 (200) |
| POST | `/chat/conversations/{id}/messages` | `{body}` (≤ 2000 chars) → 201 `{messageId, senderId, senderName, body, sentAt, readAt, isMine}`; the other side gets a `chat_message_received` notification (centre + SignalR) |
| PUT | `/chat/conversations/{id}/read` | Marks everything from the other side read; idempotent (204) |

One conversation exists per pair of accounts: the pair is stored ordered
(`user_low_id < user_high_id`) under a unique index, so either side can start it and both
always land in the same conversation.

### Role-restricted communities (v2.7)

`POST /social/communities` (admin) accepts an optional `audienceRole` (`disabled_user`,
`volunteer`, `association`, `company` or `shop`). A restricted community belongs to that role
only: other roles do not see it in `GET /social/communities`, and joining, its posts in their
feed, and direct post, comment, reaction or report access all answer 404 for them. The admin
sees every community for moderation. `CommunityDto.audienceRole` is `null` for
open communities. This powers the per-disability communities (one per need type) that belong
to disabled-user accounts only.

### Safety review, consent, matching, job social, post video (v2.8)

| Method | Path | Notes |
|---|---|---|
| GET | `/admin/safety-reports?status=&page=&pageSize=` | Admin. Open first, oldest first |
| GET | `/admin/safety-reports/{id}` | Admin. Full description and the request it came from |
| POST | `/admin/safety-reports/{id}/resolve` | Admin. `{status: resolved\|dismissed, resolution}`; 409 if already closed; notifies the reporter |
| GET/PUT/DELETE | `/me/accessibility/consent` | Disabled user. `PUT {policyVersion}` grants (idempotent). `DELETE` withdraws and erases stored needs |
| GET/PUT/DELETE | `/me/employment-preferences` | Disabled user. `PUT` needs an active consent, else 422 `NEEDS_CONSENT_REQUIRED` |
| GET | `/jobs/{id}/match`, `/jobs/matches` | Disabled user. `{score 0-100, complete, reasons[]}` |
| GET | `/help/requests/{id}/matches` | Requester or admin. Offers ranked by score with reasons |
| GET | `/me/training/quiz` | Volunteer. Awareness quiz questions without answers |
| POST | `/me/training/quiz/attempts` | Volunteer. `{answers:[{questionId,optionIndex}]}`, graded on the server |
| PUT/DELETE | `/social/organizations/{id}/follow` | Follow or unfollow by organization id |
| POST | `/help/requests/{id}/confirm` | Picked volunteer confirms; chat opens, request becomes `accepted` |
| POST | `/help/requests/{id}/decline` | Picked volunteer declines; request stays open |
| POST | `/help/requests/{id}/start` | Requester or assigned volunteer; `accepted` to `in_progress` |
| PUT/DELETE | `/social/posts/{id}/repost` | Repost or undo (non-admin) |
| GET | `/auth/2fa` | 2FA status |
| POST | `/auth/2fa/setup` | Start setup, returns key and otpauth URI |
| POST | `/auth/2fa/enable` | `{code}`, returns 10 recovery codes once |
| POST | `/auth/2fa/disable` | `{password, code}` |
| POST | `/auth/2fa/recovery-codes` | `{password, code}`, regenerates codes |
| PUT/DELETE | `/jobs/{id}/reaction` | Non-admin. `{type: like\|support\|thanks}` |
| GET/POST | `/jobs/{id}/comments` | GET public. POST non-admin `{body}` |
| DELETE | `/jobs/comments/{commentId}` | Author or admin (hides it) |
| PUT/DELETE | `/jobs/{id}/repost` | Non-admin. `{comment?}` up to 1000 characters |
| POST | `/social/posts/{id}/video` | Author. Multipart `file` (mp4/webm, 50 MB) and `transcript` (required). One per post |

`POST /jobs` accepts `skillIds`. Application status `under_review` is accepted as `reviewing`.
A help request `category` that is not one of the four values is mapped to one of them and the
original words are kept at the start of the description.

