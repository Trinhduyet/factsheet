# Management access

The management UI and API require a cookie session. Configure accounts on the server before opening `/companies`. Each account either has access to its configured CompanyCodes or is an administrator. Creating, onboarding or deleting companies requires an administrator. Company lists and preview HTML/CSS use the same company grants as design, dataset, AI and market APIs. `/health` and published `/embed` routes are public.

## Account configuration

Store a password hash and its grants in deployment configuration. Each account takes an index under `ManagementAuth:Accounts` and supports `UserName`, `PasswordHash`, `IsAdmin` and a `CompanyCodes` array. CompanyCodes are normalized, and an account without grants sees an empty company list. No accounts are provisioned by default. Restart the app after changing accounts or grants. A restart invalidates existing sessions.

Use a secret store or environment variables for the configuration. This PowerShell 7 example prompts for a unique password and prepares one scoped account for the current session. Add further accounts by incrementing the index. Set `IsAdmin` to `true` for a dedicated administrator.

```powershell
$env:ManagementAuth__Accounts__0__UserName = Read-Host 'Management username'
$managementPassword = Read-Host 'Management password' -MaskInput
$managementSalt = [Security.Cryptography.RandomNumberGenerator]::GetBytes(16)
$managementDigest = [Security.Cryptography.Rfc2898DeriveBytes]::Pbkdf2(
    $managementPassword, $managementSalt, 600000, [Security.Cryptography.HashAlgorithmName]::SHA256, 32)
$env:ManagementAuth__Accounts__0__PasswordHash = @(
    'v1', [Convert]::ToBase64String($managementSalt), [Convert]::ToBase64String($managementDigest)
) -join ':'
Remove-Variable managementPassword, managementSalt, managementDigest
$env:ManagementAuth__Accounts__0__CompanyCodes__0 = Read-Host 'Authorized CompanyCode'
```

## HTTPS and local testing

Production uses an HTTPS-only, HttpOnly session cookie with `SameSite=Strict` and an eight-hour expiry. For an HTTPS reverse proxy, set `ManagementAuth__Origin` to the exact public scheme and host, including a nondefault port if needed. Keep the application port private to the proxy. The proxy must preserve the public Host header. Mutating browser requests must originate from the management origin.

For Compose, supply the `ManagementAuth__*` settings through the deployment secret store or the ignored `.env` file. The default port binding permits a TLS proxy on the same host to forward traffic to the app. When running ASP.NET Core directly on the host, `ManagementAuth__AllowInsecureLoopback=true` allows HTTP from loopback only in `Development`. Set the variable before running the existing `http` launch profile with `dotnet run --project src/Factsheet.Web`.

Sign in through `/login`, or send a same-origin `POST /api/auth/login` with a JSON body containing `userName` and `password`. The returned session cookie authenticates subsequent API calls and the preview iframe. `GET /api/auth/session` returns the current username and administrator flag. `POST /api/auth/logout` clears the session cookie.
