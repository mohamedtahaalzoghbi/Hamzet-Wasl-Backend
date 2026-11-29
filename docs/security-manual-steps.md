# Security manual steps

Things that cannot be fixed in code. Do them by hand. Nothing here contains a secret value.

## F-01 Fixed OTP code (demo decision, kept on purpose)
- The fixed OTP code stays working. The value is read from `Otp__FixedCode` (not in the code, README or docs).
- New: in Production the app refuses to start when `Otp__FixedCode` is set unless `Otp__AllowFixedCodeInProduction=true`.
- **Before you deploy this branch to the demo service on Render:** add the env var `Otp__AllowFixedCodeInProduction=true` next to `Otp__FixedCode`. Without it the service will not start.
- A warning is logged at every startup while the fixed code is active.
- TODO before real users: remove `Otp__FixedCode` and `Otp__AllowFixedCodeInProduction`, and connect a real SMS and email provider.

## F-04 Admin password and default credentials
- The README and docs no longer list default passwords or dev keys. Generate your own values.
- A **new** admin is created only with a strong `Seed__AdminPassword` (12+ characters, 3 character classes, no common words) outside Development. The existing admin is not touched.
- On Render: after the admin exists, delete `Seed__AdminPassword` from the service environment, or set a strong random value. Change the admin password in the app if the old one was shared (it was shared in chat and docs).
- The app never seeds the `*@example.com` or `demo.*` test accounts. They come only from `tools/seed-demo-accounts.ps1`, which you run by hand. Do not run it against a service with real users, and change its default password with `-Password`.

## F-05 Secret strength
- At startup `Jwt__SigningKey`, `Storage__SigningKey` and `Otp__HashKey` must have 32+ characters. Outside Development they are also rejected when they contain DEV-ONLY, change-me, YOUR_, example or placeholder, or have fewer than 12 distinct characters.
- **Before deploying:** check on Render that the three values are random (for example from `openssl rand -base64 48`). If one of them looks like a placeholder, the service will not start. Rotating the signing key logs everyone out; rotating `Storage__SigningKey` invalidates old signed file URLs.

## F-09 Signed file links

Signed links for private files now last 10 minutes at most. Clients that stored the old 7-day link must call `GET /api/v1/files/link?key=<file_id>` (owner or admin only) to get a fresh one. Needs verification: check no client caches the signed URL for later use.

## F-12, F-13, F-14 Defaults changed (set these on Render before deploying)

- `Cors:AllowAll` now defaults to false. The web client origin must be in `Cors__AllowedOrigins__0`, `__1`, and so on, or browser calls fail. Flutter mobile is not affected by CORS.
- Swagger is off outside Development. Set `Swagger__Enabled=true` to keep it on for the demo.
- Set `AllowedHosts` to the real host name (for example `AllowedHosts=<your-service>.onrender.com`). The default `*` is kept so nothing breaks. Needs verification: confirm the custom domains in use before restricting it.
- HSTS is sent outside Development, only on HTTPS responses.

## F-11 Password policy (reverted for now, must come back before real users)

Decision by Mohamed on Nov 29 2026: because the mobile app is not in use yet, the password minimum is 8 characters again and common passwords are allowed again. **Before any real users: set `PasswordPolicy.MinLength` to 10 and `EnforceCommonList` to true (src/HamzetWasl.Application/Validation/PasswordPolicy.cs), set `Password.RequiredLength` to 10 in DependencyInjection.cs, change the Arabic messages back to 10, update the Flutter check in signup_screen.dart, and restore the unit tests.** The common-password list and its tests are still in the code, switched off. Lockout stays at 5 failed tries for 15 minutes and the auth rate limit limits tries per IP.

## F-20 Render disk is ephemeral

On Render Free the disk is wiped on every deploy and restart. Uploaded files under `App_Data/uploads` (including identity documents and public images) and the `logs` folder are lost then. For anything beyond the demo, add a Render persistent disk or move storage to an object store (S3 or similar) before relying on uploads. The Docker HEALTHCHECK is new: Needs verification that it reports healthy on Render (it calls /health on port 8080 inside the container).
