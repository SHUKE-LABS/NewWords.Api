# Local Development Guide

This guide helps you set up a local development environment for NewWords.Api. MySQL is provided by
the shared e6420 dev/test database; Docker Compose provides the local Redis and Seq services.

## Prerequisites

- Docker Desktop or Docker Engine with Docker Compose
- .NET 8 SDK
- Git

## Quick Start

1. Start the local supporting services:
```bash
docker compose up -d redis seq
```

2. Create your local configuration:
```bash
cp src/NewWords.Api/appsettings.Local.json.example src/NewWords.Api/appsettings.Local.json
```

3. Run the API:
```bash
dotnet run --project src/NewWords.Api --launch-profile Local
```

## Services

The shared e6420 server provides the MySQL dev/test database. Docker Compose provides Redis and Seq
for the Local profile. The compose `db` service remains available only as an offline/isolated MySQL
fallback; it is not used by the shared configuration below.

| Service | URL | Description |
|---------|-----|-------------|
| MySQL | `e6420.shukebeta.eu.org:6316` | Shared dev/test database |
| Redis | `127.0.0.1:6379` | Cache server |
| Seq | http://localhost:5341 | Log viewer UI |

### Accessing Services

**MySQL** (shared e6420 dev/test database):
```bash
mysql -h e6420.shukebeta.eu.org -P 6316 -u default_user -p NewWords
```

Enter the password at the prompt. It is the shared credential documented in
`shukebeta/devops`'s `runbooks/shared-dev-db.md` and stored in `~/mysql-server/hp16/.env` on
e6420. Never put it in a command, committed configuration, or documentation.

**Redis**:
```bash
redis-cli -h 127.0.0.1 -p 6379 ping
```

**Seq UI**: Open http://localhost:5341 in your browser.

## Configuration

The `appsettings.Local.json.example` file contains the shared MySQL connection and the local
compose Redis/Seq connections:

```json
{
  "DatabaseConnectionOptions": {
    "ConnectionString": "Server=e6420.shukebeta.eu.org;Port=6316;Database=NewWords;User Id=default_user;Password=E6420_SHARED_DEV_DB_PASSWORD;Charset=utf8mb4;",
    "DbType": "MySql",
    "ApplicationName": "NewWords"
  },
  "Redis": {
    "ConnectionString": "127.0.0.1:6379",
    "Database": 0,
    "ProjectPrefix": "newwords.api"
  },
  "SeqServerUrl": "http://localhost:5341"
}
```

`E6420_SHARED_DEV_DB_PASSWORD` is a placeholder only. Get the real shared password from the source
documented above and keep it in the git-ignored `appsettings.Local.json` on the development machine.

Email verification and password reset use the following `EmailVerification` settings:

```json
{
  "EmailVerification": {
    "ApiKey": "your-resend-api-key",
    "FromAddress": "verified-sender@example.com",
    "FromName": "NewWords",
    "VerificationUrl": "https://localhost:5001/Account/VerifyEmail",
    "PasswordResetUrl": "https://localhost:5001/Account/ResetPassword"
  }
}
```

`ApiKey` is a Resend API key and `FromAddress` must be a sender verified in Resend. Keep both
values local or in deployment configuration; never commit them. Production deploys read the
`PRODUCTION_RESEND_API_KEY` repository secret and the `PRODUCTION_EMAIL_FROM_ADDRESS` repository
variable.

Google sign-in uses the public **web** OAuth client ID as the token audience for every platform:

```json
{
  "GoogleOAuth": {
    "ClientId": "your-newwords-google-client-id.apps.googleusercontent.com"
  }
}
```

The client is in Google Cloud project `new-words-api`; do not use HappyNotes' client ID. The API validates ID tokens against this audience and needs outbound HTTPS access to Google's
authentication/certificate endpoints. Production reads the client ID from the repository
variable `PRODUCTION_GOOGLE_OAUTH_CLIENT_ID`; it is not a secret.

`DELETE /account/delete` uses the current JWT session. Password accounts send
`{"password":"<account password>"}`; Google- or Apple-only accounts may send an empty body.
Legacy `idToken` fields are ignored and do not satisfy the password requirement. After deletion, the
account's tokens get HTTP 401 on every device.

To start the isolated local MySQL fallback explicitly, run `docker compose up -d db` and use a
separate local configuration. The shared example does not connect to that container.

## Database Migrations

Database migration scripts are located in `migration_scripts/`. Inspect the shared database with
the ledger-aware runner; do not pipe the raw SQL files or an unbounded shell loop into e6420.

```bash
export MYSQL_HOST=e6420.shukebeta.eu.org
export MYSQL_PORT=6316
export MYSQL_USER=default_user
export MYSQL_DB=NewWords
read -r -s -p "Shared MySQL password: " MYSQL_PASSWORD
printf '\n'
export MYSQL_PASSWORD
DRY_RUN=1 bash migration_scripts/apply_migrations.sh
unset MYSQL_HOST MYSQL_PORT MYSQL_USER MYSQL_DB MYSQL_PASSWORD
```

Run the same `DRY_RUN=1` check against xps and e6420; their pending sets must match. The known
pre-existing pending entry is `11_word_explanations_drop_pending_status.sql`. A dry run executes
nothing, and migration 11 must remain pending until the maintainer decision recorded in
`shukebeta/devops#38`; the email-verification migration 12 is a separate schema change to apply
with its deployment.

## Stopping Services

Stop the compose services:
```bash
docker compose down
```

Stop and remove local compose volumes (clears local data):
```bash
docker compose down -v
```

## Troubleshooting

**Port already in use**: If the local MySQL fallback's port 3306, Redis port 6379, or Seq port 5341
is already in use, modify the port mappings in `docker-compose.yml`.

**Connection refused**: Check Redis and Seq with `docker compose ps`; for MySQL, check LAN/Tailscale
reachability to `e6420.shukebeta.eu.org:6316`.

**Data persistence**: Data is stored in Docker volumes. Use `docker compose down -v` to reset.

## Security Note

The e6420 password is intentionally absent from `.env.example` and `appsettings.Local.json.example`.
Use the documented source and keep the real value local; do not use the shared dev credential in
production.
