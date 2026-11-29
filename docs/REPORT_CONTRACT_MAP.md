# Endpoint report contract map (v2.11)

Status of the 87 endpoints of the product report against this backend. `exact` means the path, method and report field names work. Original routes are unchanged.

| Status | Count |
| :--- | :--- |
| exact | 79 |
| partial | 7 |
| not available | 1 |

## Partial
- `POST /auth/register/disabled-user|company|association`: the account is created only after the phone OTP, so the response is the pending ticket (`registration_ticket`) and `POST /auth/register/complete` finishes it. `phone` is required (the report omits it for the disabled user). Steps beyond the core fields (needs, preferences, company details, document URLs) are saved afterwards with the `/me/*` endpoints.
- `POST /auth/register/volunteer`: creates the account at once only when `otp_verification_token` proves the same phone. The extra fields (location, documents, socials, interview) are saved with the `/me/*` endpoints.

## Added in v2.11 (second pass)
- `POST /auth/reset-password` works with `{token, password, confirm_password}` (no `email`): the emailed code embeds the address.
- `PATCH /volunteer/me` accepts `days` (weekday names) next to `availability` slots; `GET /volunteer/me` returns `days`. New nullable column `VOLUNTEER_PROFILE.available_days` (added at startup).
- `GET /places` and `GET /places/{id}` include `obstacles[]` (open obstacles of the place).
- `WS /ws/conversations/{requestId}?access_token=JWT`: only the two accepted parties; sends `{type: history|message, data}`, accepts `{text_body}` frames; closes 1008 for anyone else.
- `POST /auth/register/volunteer` with `otp_verification_token` now stores help mode, governorate, city, pin, distance and socials.

## Not available
