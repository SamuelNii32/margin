# Margin private deployment checklist — Render

Audit date: 15 November 2026
Scope: configuration, local verification, and the explicitly authorized Supabase schema migration. No Render resource was provisioned or deployed; no credential, Storage object, AI call, or real book was changed.

## Release verdict

Margin is configured for the approved Render topology and is **artifact-ready with the hosted database schema verified, but the hosted application is not yet verified**. The production Docker image builds and starts as a non-root user, binds `0.0.0.0:$PORT`, and returns 200 from `/api/health`. The frontend production build passes. Data Protection uses the mounted persistent path `/app/data-protection-keys`. Automatic Render deploys are off and Azure reference workflows are hard-disabled.

The source-control gate is satisfied: the configuration is committed on `main` and pushed to the private GitHub repository. Render must still be given repository access before it can read the Blueprint.

## Approved resources and cost

| Resource | Configuration | Monthly base cost |
|---|---|---:|
| Render API web service | Docker, `0.5c-512mb`, one instance, Oregon | US$7.00 |
| Render persistent disk | 1 GB at `/app/data-protection-keys` | US$0.25 |
| Render static site | Free global CDN | US$0.00 |
| Render Hobby workspace | Individual workspace | US$0.00 |
| Existing Supabase | Auth, PostgreSQL, private `private-pdfs` bucket | Existing plan |
| Existing AI provider | Existing model/key and PostgreSQL daily cap | Usage-based, unchanged |

Approved Render base total: **US$7.25/month**, before tax or currency conversion. No larger instance is selected.

Potential extra charges beyond the approved target:

- outbound bandwidth above the Hobby workspace's included allowance (currently US$0.15/GB);
- paid build-pipeline usage if included minutes are exceeded and a payment method/spend policy permits it;
- extra custom domains beyond the workspace allowance (currently US$0.25/domain/month);
- existing Supabase and AI-provider charges; and
- a future compute, disk, or workspace-plan upgrade. None is configured here.

The plan ID and pricing were checked against [Render compute plans](https://render.com/docs/compute-plans) and [Render pricing](https://render.com/pricing). Static sites share workspace bandwidth/build allowances even though hosting is free.

## Hosting configuration

The root `render.yaml` defines both services. Render's Blueprint should be created from this file only after the GitHub and database gates below are satisfied.

### API

- Service: `margin-api`, Docker runtime, one `0.5c-512mb` instance.
- Proposed region: `oregon`, aligned with the existing Supabase PostgreSQL region `us-west-2` (Oregon) to avoid unnecessary cross-region database traffic. Render regions cannot be changed after service creation.
- Build: root `Dockerfile`, context `.`. It uses supported Microsoft `.NET 10` SDK and ASP.NET runtime images and publishes only the API into the final image.
- Start: Docker `CMD` runs `dotnet Margin.Api.dll --urls http://0.0.0.0:${PORT:-10000}`.
- Health check: `GET /api/health`; Render treats 2xx/3xx within five seconds as healthy.
- Persistent disk: 1 GB mounted at `/app/data-protection-keys`; `DataProtection__KeysPath` points to the same path.
- Migrations: `Database__ApplyMigrationsOnStartup=false`. No migration is performed during image build, service start, or Blueprint sync.
- Deploys: `autoDeployTrigger: off`; deploy manually only after backup and migration verification.

Render terminates public TLS and forwards HTTP to the bound container port. The service never exposes Kestrel directly. The disk is encrypted at rest and snapshotted by Render, but attaching it limits the service to one instance and causes a brief interruption during deploys. See [web-service port binding](https://render.com/docs/web-services), [health checks](https://render.com/docs/health-checks), and [persistent-disk constraints](https://render.com/docs/disks).

### Frontend

- Service: `margin-web`, free Render static site.
- Build: `cd frontend && npm ci && npm run test && npm run build`.
- Publish path: `frontend/dist`.
- Authentication: `VITE_AUTH_REQUIRED=true`.
- API routing: `VITE_API_BASE_URL=https://margin-api-mmvc.onrender.com` is an explicit public build-time value. Do not use `fromService.property: host` here: Render documents that property as the private-network hostname. The bearer token remains in headers, including PDF.js initial and range requests.
- SPA routing: `/*` rewrites to `/index.html`; real asset paths remain files.
- Security headers: nosniff, strict-origin referrer policy, disabled camera/microphone/geolocation, and frame denial.
- Deploys: `autoDeployTrigger: off`.

The API receives the static site's Render hostname through `Cors__Origins__0`. Margin normalizes a hostname-only Render reference to one exact HTTPS origin and rejects entries containing paths, queries, or fragments. It does not enable wildcard origins.

## Required settings

`sync: false` values are entered in the Render Blueprint creation form. Do not put them in Git, Docker build arguments, logs, frontend settings, or this document.

### API — enter in Render

| Variable | Secret/sensitive | Required value type |
|---|---:|---|
| `ConnectionStrings__Margin` | yes | Supabase PostgreSQL connection with TLS; direct or session-pooler connection suitable for a long-lived server |
| `SupabaseAuth__Issuer` | no | Project Auth issuer ending `/auth/v1` |
| `SupabaseAuth__OpenIdConfigurationUrl` | no | Verified discovery document ending `/.well-known/openid-configuration` |
| `SupabaseAuth__AllowedUserId` | sensitive identifier | Single owner's Supabase User UID |
| `SupabaseStorage__Url` | no | Supabase project URL |
| `SupabaseStorage__ServiceRoleKey` | **yes** | Server-only service-role key |
| `Ai__ChatCompletionsEndpoint` | no | Existing compatible chat-completions endpoint |
| `Ai__Model` | no | Existing model ID |
| `Ai__ApiKey` | **yes** | Existing provider key |

Optional AI overrides such as `Ai__ReasoningEffort`, `Ai__TimeoutSeconds`, and `Ai__MaxOutputTokens` should be added manually only if the existing provider needs them. Never configure `SupabaseAuth__JwtSecret` when using the verified OIDC discovery path.

### API — fixed or automatically wired by the Blueprint

`ASPNETCORE_ENVIRONMENT`, `PORT`, `ASPNETCORE_FORWARDEDHEADERS_ENABLED`, `Database__ApplyMigrationsOnStartup`, `DataProtection__KeysPath`, `DocumentStorage__Provider`, `SupabaseAuth__Audience`, `SupabaseStorage__Bucket`, `Ai__ProviderLabel`, `Ai__DailyCallLimit`, `AllowedHosts`, and `Cors__Origins__0`.

Review `Ai__DailyCallLimit=100` against the intended spending budget before the first paid provider smoke test. The cap is stored in PostgreSQL and counts actual provider attempts.

### Frontend — enter in Render

| Variable | Exposure | Required value type |
|---|---|---|
| `VITE_SUPABASE_URL` | public browser configuration | Supabase project URL |
| `VITE_SUPABASE_ANON_KEY` | public/publishable browser key | Supabase publishable/anon key; never the service-role key |

`NODE_VERSION`, `VITE_AUTH_REQUIRED`, and `VITE_API_BASE_URL` are fixed by the Blueprint. Changing a `VITE_*` value requires rebuilding the static site.

## Source-control and Azure safeguards

- Current Git state: reviewed source committed on `main`, with the private GitHub repository configured as `origin` and pushed.
- Before Render: grant Render access only to the private repository and review the selected `main` commit before applying the Blueprint.
- `.env.local`, user secrets, `App_Data`, build output, and `.tmp` remain ignored. `.dockerignore` also excludes all environment files and local documents from the Docker context.
- Azure Bicep and settings files remain under `deploy/azure/` for reference.
- Both Azure GitHub workflows are renamed `REFERENCE ONLY` and their only deploy job has `if: ${{ false }}`. Even a manual dispatch is skipped.

## Local verification completed

- Backend Release build: passed; 9 existing test-source warnings, 0 errors.
- Backend tests: **152/152 passed**, including exact Render-hostname CORS normalization and the opt-in maximum-page extraction check.
- Frontend tests: 81/81 passed.
- Frontend production build: passed, 167 modules transformed.
- Docker test-stage image: built successfully.
- Docker production image: built successfully from official `mcr.microsoft.com/dotnet/sdk:10.0` and `aspnet:10.0` images.
- Production container: non-root startup succeeded; `/api/health` returned 200 on port 10000 with placeholder-only configuration.
- Exact disk path: a marker written by the non-root production container remained readable after removing and recreating the container against the same disposable volume.
- Data Protection: unit tests already prove independently constructed providers can decrypt from one shared key ring. A real Render restart/redeploy test remains required.

### 512 MB extraction result

An isolated synthetic selectable-text PDF used the configured maximum of **800 pages**, with dense repeated page text. The Docker test ran with `--cpus=0.5 --memory=512m --memory-swap=512m`:

- result: passed twice;
- extraction duration: approximately 59 seconds;
- sampled peak container memory: **186.1 MiB**;
- exit code: 0; `oomKilled=false`.

This supports the approved 512 MB instance without an upgrade. It is a high-page-count synthetic fixture, not a guarantee for every compressed, font-heavy, malformed, or 50 MiB real-world PDF. Hosted acceptance must upload a disposable representative PDF and monitor Render memory before moving any real books.

## Safe hosted database migration

Render does not own the database. Keep migrations explicit and separate from deployment.

Completed 15 November 2026: a pre-migration hosted Supabase backup was created and verified, the final three migrations were applied, all fourteen EF migration IDs were verified in order through `20261109170000_AddWrittenPracticeBatchReview`, and the migration helper confirmed that Supabase-managed schemas were not targeted. The earlier `42601` failure was caused by a missing terminator in the raw SQL of `20261108035703_GateNeedsRevisitProgression`; the corrected migration was executed successfully against isolated PostgreSQL before the hosted retry. Preserve the verified backup through the deployment acceptance window.

Inspected 17 November 2026: compiled EF discovery found **15** authoritative migrations, with **14 applied** and one pending: `20261117185003_AddChapterReviewFailureRecovery`. The reviewed pending SQL SHA-256 is `534428744c29446ccb5e304e05d67759d4daa27e6bbd8450eeab11a02ab33a59`; it adds only nullable `ChapterReviews.GenerationFailureCode` and `ChapterReviews.GenerationRecoveryToken`, then records the EF history row. This migration has not been applied. It must be applied and all 15 history IDs verified before deploying an API build containing chapter-review save recovery.

1. Freeze the reviewed commit and run `deploy/Build-Release.ps1`. Retain its idempotent `margin-migrations.sql` and checksums.
2. Before touching Supabase PostgreSQL, create an off-device custom-format backup:

   ```powershell
   $env:MARGIN_MIGRATION_CONNECTION = '<hosted-postgres-connection-string>'
   pg_dump --format=custom --no-owner --no-privileges --schema=public `
     --file artifacts\hosted-before-margin.dump $env:MARGIN_MIGRATION_CONNECTION
   pg_restore --list artifacts\hosted-before-margin.dump | Out-File artifacts\hosted-before-margin.contents.txt
   ```

3. Verify both files are non-empty, hash them, and export/inventory `private-pdfs` objects separately. PostgreSQL backups do not contain Storage object bytes.
4. Review the generated SQL and apply it with stop-on-error:

   ```powershell
   psql $env:MARGIN_MIGRATION_CONNECTION -v ON_ERROR_STOP=1 `
     -f artifacts\release-<timestamp>\margin-migrations.sql
   psql $env:MARGIN_MIGRATION_CONNECTION `
     -c 'SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId";'
   ```

5. Confirm all fifteen migrations through `20261117185003_AddChapterReviewFailureRecovery` before manually deploying the API. The API must not be deployed while the hosted database remains at fourteen migrations.
6. Deploy the API, verify health/auth/PDF behavior using one disposable test book, then manually deploy the frontend.

No local data moves automatically. For a first hosted acceptance test, use an empty hosted Margin schema plus one disposable PDF. If existing local books are later required, preserve the local database and PDFs, transform a disposable clone to the production owner UUID and Storage keys, import rows transactionally, upload matching PDF bytes directly to those private keys, and compare every table count, ID, key, size, and hash. Do not upload through the API after importing a book row.

## Rollback

1. Turn off manual deploy activity and suspend writes if data integrity is in doubt.
2. Roll the API and static site back to the previous known-good Render deploy while retaining the same service, hostname, environment variables, and disk.
3. Do not run EF Down migrations. Current migrations are additive; the previous app can ignore added schema.
4. If rows were corrupted, restore the database dump to a separate recovery database first. Validate it, then copy only reviewed affected rows back in a transaction or use the applicable Supabase restore workflow.
5. Restore PDF objects separately from the Storage backup/inventory. Do not assume a database restore restores file bytes.
6. Restore a Render disk snapshot only for a confirmed Data Protection key-ring problem; doing so can invalidate recovery payloads created after the snapshot.

## Hosted acceptance gate

Before moving local books or enabling normal paid AI use, record actual results for:

- health 200 and no startup configuration errors;
- sign-in, reload restoration, expiry refresh, concurrent refresh, revoked session, temporary offline failure, sign-out/sign-in, and destination restoration;
- owner API 200, missing/invalid token 401, wrong owner 403;
- private PDF full 200, range 206, signed-out 401, wrong owner 403, with no token in URL/logs;
- upload/extraction and contents confirmation using a disposable representative PDF while watching instance memory;
- reader and reading-position restoration on a physical phone;
- phone text selection and Explain;
- Quick quiz, written feedback/revision, practice resume, and saved-result reopening;
- chapter-question generation, answer/summary resume, review completion, and next-section unlocking;
- daily AI cap behavior and sanitized usage logs; and
- save-recovery decryption after a real Render restart and deployment.

## Missing setup and exact next action

Still missing: application of the reviewed `20261117185003_AddChapterReviewFailureRecovery` hosted migration, verification of all 15 history rows, Render workspace/repository access, all `sync: false` values, Blueprint API/dashboard validation, and the hosted acceptance matrix. The database migration is the first release gate; do not deploy the new API before it passes.

The next dashboard action, only when deployment is authorized, is: **Render Dashboard → New → Blueprint → connect the private GitHub repository → select `main` containing root `render.yaml` → review the US$7.25/month plan and enter the prompted values.** Do not click Apply during this source-control step.
