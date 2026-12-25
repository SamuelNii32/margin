# Margin private deployment checklist — Render

Audit date: 26 November 2026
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
| `SupabaseAuth__AllowedUserId` | sensitive identifier | Existing owner's Supabase User UID; retained for backwards compatibility |
| `SupabaseAuth__AllowedUserIds__0` | sensitive identifier | Invited friend's Supabase User UID; additional entries use `__1`, `__2`, and so on |
| `SupabaseStorage__Url` | no | Supabase project URL |
| `SupabaseStorage__ServiceRoleKey` | **yes** | Server-only service-role key |
| `Ai__ChatCompletionsEndpoint` | no | Existing compatible chat-completions endpoint |
| `Ai__Model` | no | Existing model ID |
| `Ai__ApiKey` | **yes** | Existing provider key |

Optional AI overrides such as `Ai__ReasoningEffort`, `Ai__TimeoutSeconds`, and `Ai__MaxOutputTokens` should be added manually only if the existing provider needs them. Never configure `SupabaseAuth__JwtSecret` when using the verified OIDC discovery path.

### API — fixed or automatically wired by the Blueprint

`ASPNETCORE_ENVIRONMENT`, `PORT`, `ASPNETCORE_FORWARDEDHEADERS_ENABLED`, `Database__ApplyMigrationsOnStartup`, `DataProtection__KeysPath`, `DocumentStorage__Provider`, `SupabaseAuth__Audience`, `SupabaseStorage__Bucket`, `Ai__ProviderLabel`, `Ai__DailyCallLimit`, `Ai__ChapterReviewGenerationMaxOutputTokens`, `Ai__ChapterReviewGenerationTimeoutSeconds`, `Ai__ChapterReviewAssessmentBatchMaxOutputTokens`, `Ai__ChapterReviewAssessmentBatchReasoningEffort`, `Ai__ChapterReviewAssessmentBatchTimeoutSeconds`, `Ai__ChapterReviewFeedbackExplanationMaxOutputTokens`, `Ai__ChapterReviewFeedbackExplanationTimeoutSeconds`, `AllowedHosts`, and `Cors__Origins__0`.

Review `Ai__DailyCallLimit=100` against the intended spending budget before the first paid provider smoke test. The cap is stored in PostgreSQL and counts actual provider attempts.

### Invite-only two-account access

Margin accepts only verified Supabase users whose UID appears in the explicit server allowlist. Keep the existing owner in `SupabaseAuth__AllowedUserId`; add the friend as `SupabaseAuth__AllowedUserIds__0`. Do not remove the owner setting and do not enable public signup. A valid Supabase session from any other UID is rejected with 403 before application endpoints run.

To create the friend's usable email/password account without exposing a signup route:

1. In the Supabase project, open **Authentication → Users → Add user**.
2. Margin currently has email/password sign-in but no invite-password setup screen. Use **Create new user**, enter the friend's email and a strong temporary password, and leave the email confirmed only if you have verified the address out of band. Send the temporary password through a separate secure channel. If using **Send invitation** instead, first add a trusted password-setup/recovery route to the Supabase redirect allowlist; Margin does not currently provide that setup screen.
3. Open the created user in **Authentication → Users** and copy its **UID**. Do not copy a token or password.
4. In Render, open **margin-api → Environment**. Keep `SupabaseAuth__AllowedUserId=<OWNER_UID>` and set `SupabaseAuth__AllowedUserIds__0=<FRIEND_UID>`.
5. Save the environment change, then rebuild/redeploy `margin-api` only after authorization. The frontend has no per-user secret and needs no invite-specific variable; deploy its account-isolation changes as part of the same release.

The friend starts with an empty private library. Existing owner books, PDFs, vocabulary, practice, reviews, and progress stay under the existing owner UID and require no copy or migration. Storage remains private and object keys retain the owner-UID prefix. The frontend keys device drafts and reading state by account and remounts protected screens on account changes.

Cost/rate-limit scope is intentionally unchanged:

- `Ai__DailyCallLimit=100` is one shared UTC provider-call cap for the whole Margin deployment, not 100 calls per user.
- Provider account spend/rate limits and Supabase project Auth/email limits are shared infrastructure limits.
- AI reservations, idempotency, cached results, drafts, and Data Protection recovery payloads remain tied to the owning account and resource.

The browser still uses Supabase only for Auth. Keep **Integrations → Data API → Enable Data API** off, the hardened no-browser-role grants/RLS state unchanged, and `private-pdfs` private. No permissive RLS policy is needed for the friend because all Margin table access continues through the authenticated ASP.NET API and direct PostgreSQL connection.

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

Historical 17 November 2026 Inspect: compiled EF discovery found **15** authoritative migrations, with **14 applied** and `20261117185003_AddChapterReviewFailureRecovery` pending. That additive migration was subsequently applied and verified before the public-schema hardening work. The current confirmed hosted baseline is all **18** migrations through `20261127170129_AddChapterReviewWritingCorrections`; no application migration in this repository remains pending.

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

5. Confirm the hosted history still contains all eighteen migrations through `20261127170129_AddChapterReviewWritingCorrections` before manually deploying the new API. This prerequisite was last verified on 30 November 2026.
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

## Supabase Data API containment and public-schema hardening — prepared 24 November 2026

Margin does not use PostgREST, GraphQL, `supabase.from()`, or `supabase.rpc()`. The frontend Supabase client is used only for Auth session management; private PDFs use the separate Storage API through the backend; application data uses the backend's direct EF Core/Npgsql PostgreSQL connection.

Immediate hosted containment is a dashboard-only change: open project `cqoahohbpojzthjjzeax`, go to **Integrations → Data API**, and turn **Enable Data API** off. This disables the generated database REST/GraphQL surface without disabling Auth or private Storage. This dashboard change has not been made by this repository task.

Prepared migration `20261124120000_HardenPublicDataAccess` adds defense in depth for all thirteen Margin tables and `public.__EFMigrationsHistory`. It revokes all table privileges from `PUBLIC`, `anon`, `authenticated`, and `service_role`; enables RLS with no permissive policies; and changes `postgres` default privileges so future public tables and sequences are not exposed to those roles. PostgreSQL's built-in `PUBLIC EXECUTE` default for functions is global and cannot be reduced with a schema-scoped default privilege; a global change could affect future Supabase-managed functions, so any future Margin migration that creates a public function must revoke its privileges explicitly. The migration does not use `FORCE ROW LEVEL SECURITY`, grant browser access, or reference Supabase-managed schemas. The backend must continue using the reviewed direct PostgreSQL owner/BYPASSRLS role.

The secure local helper now audits table grant and RLS metadata, includes EF migration history, fingerprints that security state in its version-4 manifest, and refuses to prepare this migration when the connected backend/migration role cannot bypass RLS. Run the read-only audit before considering Apply:

```powershell
pwsh -File .tmp\prepare-supabase.ps1 -Mode Inspect
```

The 24 November Inspect artifact with SHA-256 `7d2885e91e16a7e83dd5df24f02ac50382217603a2b79cdb8915e7ab058d20a3` was invalidated during review because it contained the ineffective schema-scoped function default-privilege statement. A fresh read-only hosted Inspect on 25 November found 16 authoritative migrations, 15 applied, and only `20261124120000_HardenPublicDataAccess` pending. Its corrected SQL SHA-256 is `5b2ac6c1d140bf9ad840ad604fd9085919c224ec587d386bde3a583ad4975f07`, matching the reviewed local artifact.

The hosted Inspect connection resolved to `current_user=postgres` with RLS bypass, and the verified hosted backup metadata records `postgres` as owner of all fourteen audited tables. Render's configured database username was separately confirmed as the matching `postgres.<project-ref>` Session-pooler identity, so the running backend retains owner/BYPASSRLS access after RLS is enabled.

Hosted update confirmed 26 November 2026: `20261124120000_HardenPublicDataAccess` was applied through the reviewed secure helper, and all **16** authoritative migrations were verified in order. The confirmation covers migration history and hardening; it does not claim that the Supabase Data API dashboard toggle or any later application migration was changed.

Later on 26 November 2026, `20261125150342_AddChapterReviewBatchRecoveryAndFeedbackExplanations` was also applied and verified as migration 17. On 30 November 2026, `20261127170129_AddChapterReviewWritingCorrections` was applied and all **18** authoritative migrations were verified in order. That is the latest confirmed hosted baseline; this repository does not treat the local migration list alone as proof of future hosted state.

## Missing setup and exact next action

Still missing: the remaining hosted acceptance matrix and deployment of the reviewed application builds. Public-schema hardening, batch-review recovery, and structured writing feedback are no longer database release blockers: all 18 migrations through `20261127170129_AddChapterReviewWritingCorrections` are applied and verified.

Before a future schema change, the next safe database action remains the read-only command `pwsh -File .tmp\prepare-supabase.ps1 -Mode Inspect`. No Apply is currently required for this release. Do not rebuild either Render service until deployment is separately authorized.
# Unreleased practice/review work (verified locally 2026-11-26)

The implementation is complete locally. Its batch-recovery migration `20261125150342_AddChapterReviewBatchRecoveryAndFeedbackExplanations` and writing-corrections migration `20261127170129_AddChapterReviewWritingCorrections` are already hosted and verified as migrations 17 and 18. No database Apply remains for this release. Deployment of either service still requires separate authorization and the acceptance checks below.

Vocabulary target selection rules for this unreleased work:

1. Filter Ready saved notes by owner and book, then by the selected section's inclusive paragraph range when section scope is used. A short section pool is never filled from another section.
2. Deduplicate by normalized expression plus normalized contextual meaning, retaining the earliest saved occurrence as the session snapshot.
3. Summarize the most recent completed outcome across Quick quiz, Write and explain, and a written skip. Incorrect meaning/usage is highest need; grammar-only difficulty or a skip is lower need; a later successful outcome clears an older failure priority.
4. Fill in a repeating two-needs-practice/one-rotation pattern where candidates exist. Rotation candidates put never-practised first, then least-recently-practised. Equal candidates receive a SHA-256 tie key derived from the cryptographically random session request ID, so equal candidates vary between genuinely new sessions while a retried request is stable.
5. If a new session would repeat the exact previous set for the same scope and an unused candidate exists, replace the last selected target. Small pools may repeat.
6. Persist selected targets and order in the session. Resume, reload, explicit retry, and replacement-request retry read that snapshot and never reselect or call AI.

Chapter-review release behavior:

- Draft navigation makes no grading call. The initial submission grades the three questions and summary in one bounded provider request. Reopening saved work makes zero calls. A revision batch grades only its changed responses together; unchanged items are not reassessed.
- Validated batch output is matched by stable item ID and committed atomically with the server-authoritative completion/unlock status. A database failure stores an account-bound, expiring Data Protection recovery payload. `Retry saving` persists that exact output and cannot regenerate it.
- An ambiguous provider timeout retains its reservation and writing; refresh or an immediate retry cannot create a competing call. Any later retry is explicit and clearly identified as potentially making a new request.
- `Explain this feedback` is explicit, source-grounded, bounded to 900 output tokens and 60 seconds, saved against the exact answer/feedback version, and reused on reopen. A revision cannot display the prior explanation. Explanation failure leaves the grade and feedback unchanged.

The batch-recovery migration adds exactly 16 nullable columns to the already hardened `ChapterReviews`, `ChapterReviewAnswers`, and `ChapterReviewSummaryAttempts` tables. The writing-corrections migration adds only nullable `WritingCorrectionsJson` columns (`varchar(4000)`) to `ChapterReviewAnswers` and `ChapterReviewSummaryAttempts`. Neither creates a table, policy, grant, RLS change, or Supabase-managed schema reference. Compiled EF discovery found 18 ordered migrations and no pending model change. Full idempotent 18-migration SQL SHA-256: `290C3620AFCBCCE10C26DE1D41F25B379A7066D84C3D6AE4803D1ED7C09E487D`. All 18 migrations executed in a disposable local PostgreSQL schema; the 14-table security audit retained RLS, no policies/public privileges, future-table denial, and direct backend-owner CRUD access.

Before a future schema deployment, rerun the authoritative hosted audit from the confirmed 18-migration baseline:

```powershell
pwsh -File .tmp\prepare-supabase.ps1 -Mode Inspect
```

The last confirmed hosted history already contains all 18 migrations through `20261127170129_AddChapterReviewWritingCorrections`, verified in order on 30 November 2026. A future Inspect should begin from that baseline; review any new manifest/hash and backup before a separately authorized Apply. For the current release, no migration is pending. When deployment is authorized, rebuild/redeploy `margin-api`, then rebuild/redeploy `margin-web`. The Blueprint already carries the operation-specific AI settings; no secret value changes are required.

Latest local verification: backend **276/276** tests passed; frontend **109/109** tests passed; the Release solution build passed with 36 existing nullable/analyzer warnings and zero errors; the production frontend build passed with **175 modules**; and EF reports no pending model change. The updated review fixture was rendered and visually inspected in headless Edge at 1365px desktop, 768px tablet, and the reliable 518px phone-like breakpoint. Exact 390px interactive testing was blocked by Windows Edge's minimum viewport, and the Computer Use browser host was unavailable. This does not claim an authenticated hosted journey, physical iPhone Safari, full keyboard traversal in a live browser, or real-provider grading quality.
# Unreleased inline chapter-review corrections (verified locally 11 December 2026)

Chapter-review assessment responses now carry bounded, persisted spelling and grammar corrections with exact UTF-16 answer offsets and plain-English reasons. This extends the existing `WritingCorrectionsJson` payload and does not change the EF model or database schema. Historical correction JSON and prose feedback remain readable; entries without reliable offsets use a labelled list rather than guessed inline placement. Popup viewing is frontend-only and makes no provider call.

Release requirements:

1. No database migration or new Render variable is required. The latest confirmed hosted baseline remains all 18 migrations through `20261127170129_AddChapterReviewWritingCorrections`, verified on 30 November 2026.
2. Rebuild/redeploy `margin-api` first so new assessments persist the expanded strict correction contract.
3. Rebuild/redeploy `margin-web` second so exact anchored corrections render inline; the frontend remains tolerant of historical payloads.
4. Acceptance-check one deterministic or disposable review containing spelling, grammar, uncertain wording, repeated text, and no-error answers. Confirm popups make no network request, revision replaces only the revised answer's markings, and old reviews remain readable.
5. Check an actual iPhone Safari and a 390px-class phone before declaring physical-device acceptance. Local headless Edge inspection covered 518px phone-like, 768px tablet, and 1365px desktop fixtures only.

Rollback remains application-only: restore the prior API and web builds. No schema rollback applies.

# Unreleased chapter-review batch completion adjustment (verified locally 14 December 2026)

A hosted `chapter_review_assessment_batch` attempt exhausted the exact 4,000-token completion budget with `finishReason=length` and no visible content. The shared `Ai__ReasoningEffort` was the only reasoning control in source, and `render.yaml` did not define it, so a clean Blueprint sync could leave the batch request using the provider default. The four-result structured schema also grew when exact spelling and grammar corrections were added.

This release changes only chapter-review batch assessment:

- `Ai__ChapterReviewAssessmentBatchMaxOutputTokens=6000` (bounded in code to 1,200–8,000).
- `Ai__ChapterReviewAssessmentBatchReasoningEffort=none`, normalized independently and preferred over the shared reasoning setting for this operation only.
- `Ai__ChapterReviewAssessmentBatchTimeoutSeconds=120` remains unchanged.
- Batch prose is explicitly concise, and the strict schema caps each result at six spelling corrections, six grammar corrections, and four uncertain-wording suggestions. Server validation, stable item matching, atomic persistence, explicit retry, reservations, and save-only recovery remain unchanged.

No database migration or frontend deployment is required. When separately authorized, sync the Blueprint variables above and rebuild/redeploy `margin-api` only. Do not replay an ambiguous or potentially completed submission with a new request ID; use the existing review state and explicit retry controls. Rollback restores the prior API build and the prior batch values (`4000` and removal of the batch-specific reasoning override).

Verification for this adjustment: **276/276** backend tests and **109/109** frontend tests passed; the Release solution and production frontend builds passed; EF reports no pending model changes. Tests use mocked/deterministic provider responses, including exact budget exhaustion, and make no paid request. A real-provider completion remains a post-deployment acceptance check.

# Unreleased optional chapter-review writing feedback (verified locally 16 December 2026)

The confirmed `missing_grammar_feedback` batch failure came from treating the writing-help layer as essential assessment data. This release keeps the complete item-ID set, understanding status/feedback, and citations strict and atomic. Each returned citation must belong to the source set supplied for that exact response, not merely another paragraph in the same section. Missing, null, or empty grammar prose and malformed optional corrections no longer discard otherwise valid understanding results or block server-authoritative chapter progression.

Writing feedback now has explicit `available`, `partial`, and `unavailable` states persisted inside the existing protected/persisted writing-corrections JSON. A confirmed no-error message is shown only when the provider supplied it. Valid corrections are retained independently; invalid quotations are omitted; and valid exact quotations with unreliable offsets use the labelled fallback list instead of a guessed underline. Save-only recovery preserves the normalized availability state and performs no second provider call. Historical structured JSON and prose feedback remain readable.

Release requirements:

1. No database migration is required. The latest confirmed hosted baseline remains all **18** migrations through `20261127170129_AddChapterReviewWritingCorrections`, verified on 30 November 2026.
2. No new Render variable or secret is required. Existing batch token, reasoning, timeout, daily-cap, and Data Protection settings remain unchanged.
3. Rebuild/redeploy `margin-api` first, then `margin-web`, only after separate authorization. Deploying the API first keeps the response contract aligned before the frontend starts displaying availability states.
4. Hosted acceptance should use a disposable review to confirm valid understanding survives unavailable writing feedback, citations and item IDs still fail closed, revision/save recovery makes no duplicate call, and chapter progression follows understanding only.

Local verification used deterministic/mocked provider responses: **287/287** backend tests and **110/110** frontend tests passed; the frontend production build passed with 175 modules; and the Release solution build completed with no errors. The backend regression includes a valid in-section citation deliberately attached to the wrong batch item and confirms the complete batch is rejected without persistence. Isolated Edge screenshots were opened at 1365px desktop and Edge's reliable 518px phone-like viewport for both partial and unavailable states. The exact 390px Edge capture was unreliable because Edge rendered a wider minimum layout and cropped it; physical iPhone Safari and real-provider behavior remain unverified. No paid request, hosted migration, deployment, or real-record change was made.

# Planned PDF presentation pipeline (design only, 17 December 2026)

This is a staged implementation plan, not a release authorization. It combines the completed generic PDF-visual investigation with the Learning SQL source-page investigation. The evidence already shows five connected defects: source diagrams are absent from extracted reading text; mixed-case headings and captions can merge into body prose; alternating running footers can survive extraction; geometry-confirmed Unicode line-break hyphens can remain as broken words; and `SupabaseDocumentStorage.OpenReadAsync` buffers the entire private object before ASP.NET serves even a byte range. The plan deliberately leaves existing `Paragraph.Id`, `Paragraph.Text`, chapter maps, review fingerprints, vocabulary anchors, and reading positions unchanged.

## Invariants and release boundaries

- The original private PDF remains the visual source of truth. Margin will not redraw figures with AI, invent captions, OCR pages, or generate descriptions.
- Stored paragraph text and its zero-based UTF-16 offsets remain the canonical coordinate system. Existing data is not rewritten, split, renumbered, or re-uploaded.
- Layout and visual metadata is optional and versioned. If it is absent, incomplete, stale, or failed, the current reader remains fully usable.
- Reviews remain explicitly text-only. This work does not send figures to review generation or imply that review feedback understands a diagram.
- Every PDF, manifest, backfill, and reader endpoint remains authenticated and owner-scoped. Browser roles retain no direct table access and the Storage bucket remains private.
- No backfill, hosted migration, new Render variable, or deployment is authorized by this plan.

## Stage 1 - authenticated PDF range streaming

Replace the remote-storage `Stream` assumption with a response-oriented storage contract that can return object length, validator metadata, status, content range, and a response-owned stream. Keep the current local-file implementation, but let the Supabase implementation forward a single validated `Range: bytes=start-end` request to the private object endpoint with the service-role credential confined to the API. Verify Supabase's actual range behavior with an isolated private object before depending on it.

The `/api/books/{bookId}/pdf` sequence remains:

1. Validate the bearer session and resolve the book by both `bookId` and the authenticated `OwnerId` before making any Storage request.
2. Accept no range or one RFC 9110 byte range. Reject malformed or multiple ranges deterministically; return `416` with `Content-Range: bytes */length` when the requested range is unsatisfiable.
3. For a valid range, return `206`, the exact `Content-Range`, `Content-Length`, `Accept-Ranges: bytes`, `application/pdf`, and safe upstream validators. A full response returns `200`. Do not apply content encoding to byte ranges.
4. Use `HttpCompletionOption.ResponseHeadersRead`, copy with a small bounded buffer, keep the upstream response alive until the downstream copy completes, and dispose both promptly on completion, disconnect, timeout, or request cancellation. Never copy the complete object into `MemoryStream`.
5. Preserve PDF.js authentication: the clean URL and current bearer token stay in request headers, never URLs or logs. A refreshed Supabase session rebuilds the PDF.js source. A confirmed invalid session signs out; a transient network failure does not. A `403` remains access denied and does not trigger a refresh loop.
6. Do not automatically retry interrupted PDF requests in API code. PDF.js may issue its normal follow-up ranges using the same current authenticated source.

If Supabase ignores an upstream range, the API must not pretend the upstream response was partial. A bounded compatibility path may stream and discard bytes without buffering only after measuring transfer cost; otherwise the feature remains blocked until a correct upstream range path is available.

Acceptance gate: initial, suffix, open-ended, final-byte, invalid, and cancelled ranges return correct bytes and headers; the owner gets `200/206`, an allowed but non-owning account gets the existing non-disclosing `404`, a UID outside the invite allowlist gets `403`, and a signed-out request gets `401`; four concurrent ranges do not allocate file-sized buffers; downstream cancellation closes the upstream request; PDF.js still opens after token refresh.

### Stage 1 implementation status (18 December 2026)

Stage 1 is implemented locally and remains undeployed. The private PDF endpoint resolves the authenticated owner's book before contacting Storage, forwards at most one validated byte range to Supabase with `ResponseHeadersRead`, and streams the response through a fixed 64 KiB copy buffer. It returns exact `200`, `206`, and `416` metadata, rejects malformed/multiple ranges without contacting Storage, refuses to disguise an ignored or malformed upstream range as `206`, maps sanitized upstream failures to `502/503`, performs no API-side retry, and keeps the upstream response alive only until completion or downstream cancellation. The existing PDF.js source still supplies the current bearer token in headers for its initial and range requests; no token is put in a URL or log.

Controlled-upstream and isolated-account verification covers full, bounded, open-ended, suffix, final-byte, malformed, multiple, unsatisfiable, ignored, malformed-upstream, failed-upstream, timed-out, and cancelled requests. It also proves that obtaining headers performs zero source reads and that completion/cancellation disposes the source stream. Four concurrent 1 MiB ranges against a virtual 50 MiB object reached concurrency 4, transferred 4,194,305 bytes total including the 1-byte warm-up (not four full objects), and increased process working set from 99,700,736 to 104,075,264 bytes: a 4,374,528-byte increase, below the 32 MiB gate and far below the 512 MiB service limit. The full backend suite passed 302/302; the frontend suite passed 117/117; the Release solution build passed with no errors; and the frontend production build passed with 175 transformed modules.

Limitations before deployment: this work intentionally made no hosted request, so the real private Supabase bucket's current `200/206/416`, `Content-Range`, and cancellation behavior is not yet measured. The API tests use a controlled in-process HTTP server and isolated identities; JWT `401/403` and refreshed PDF.js bearer behavior remain covered by the existing auth/frontend regressions rather than a new real-Supabase browser run. No browser PDF render or physical iPhone Safari check was performed for this backend-only stage. There is no migration, backfill, new dependency, new setting, Storage change, or frontend source change. A future release needs only the `margin-api` rebuild for Stage 1, after a private non-production object passes the same range matrix; no application-side compatibility fallback is enabled if Supabase ignores ranges.

## Stage 2 - independent layout and visual metadata

Add an additive presentation model rather than changing `Paragraph`:

- `BookPresentationManifests`: owner/book, scanner contract version, immutable PDF fingerprint/size and canonical paragraph-text fingerprint, state (`building`, `published`, `failed`, `superseded`), attempt/lease/checkpoint fields, bounded failure code, page count, and timestamps. Only one version per book can be published.
- `ParagraphLayoutSpans`: manifest, existing paragraph ID, canonical UTF-16 start/end, PDF page, normalized page bounds, source order, and role (`heading`, `caption`, `body`, `runningFooter`). A single existing paragraph may render as several semantic blocks without changing its ID or text.
- `ParagraphDisplayRuns`: manifest, paragraph, canonical source start/end, deterministic displayed replacement and transform kind (`identity`, `hiddenRunningFooter`, `lineBreakJoin`). Runs must be ordered, non-overlapping, cover only the canonical paragraph, and retain enough boundary information to map in both directions.
- `PdfVisualRegions`: manifest, page, page size/rotation, normalized bounds when reliable, display mode (`crop` or `fullPage`), confidence/reason code, existing paragraph anchor and placement, and stable source order. Metadata contains no invented caption or description.

Classification must use general evidence rather than book titles:

- headings: typography, isolation, geometry, neighboring prose, and structural peers, including mixed case;
- captions: typography and proximity to a visual region plus line/block boundaries, without synthesizing caption text;
- body: remaining ordered source text;
- running footers: page-edge geometry, font/size, normalized recurrence across odd/even page sequences, and page-number patterns. Alternating footer text must not evade detection merely because each exact string appears on fewer than 60 percent of pages;
- line-break joins: only a source hyphen at a geometry-confirmed line end followed by a continuation at the next source line. Preserve same-line and otherwise uncertain compounds such as `high-speed` and `single-parent` exactly;
- visuals: bitmap bounds may produce a crop only when one region and its placement are unambiguous. Vector paths, mixed bitmap/vector figures, multiple figures, rotation, uncertain boundaries, or uncertain caption association use a clearly labelled full-page preview.

The first release stores metadata only. It does not create derived image files, public URLs, or a second Storage bucket. PDF.js renders both bitmap and vector source content from the existing private PDF.

## Stage 3 - accurate selection and position mapping

The canonical source coordinate is `(paragraphId, UTF-16 sourceOffset)`. Rendering uses an ordered projection whose every displayed UTF-16 boundary maps monotonically to a canonical boundary:

- identity runs map one-to-one;
- a hidden running-footer run has no selectable displayed characters and maps restoration to the nearest visible canonical boundary;
- a verified line-break join can replace a source range such as a line-end hyphen plus inter-line whitespace with no displayed characters. The displayed word remains selectable, and the selection maps to the smallest canonical envelope containing it;
- heading, caption, and body blocks may be separate DOM elements but retain the same paragraph ID and canonical run metadata.

Selection handling must stop using raw DOM `textContent` length as if it were canonical text. It should map DOM range endpoints through the published run table, then send canonical offsets plus the presentation version. The API reconstructs and validates the display projection from trusted metadata; it does not trust client-provided transformed text. Existing clients and books without a manifest continue using exact stored-text validation.

Safe behavior by feature:

- Explain and new vocabulary anchors use canonical offsets. The validated displayed phrase can be saved for presentation, while source context and fingerprints retain canonical paragraph identity and the manifest version used to derive it.
- Existing vocabulary notes remain unchanged and readable because their paragraph IDs and source offsets do not move.
- Citations keep existing paragraph/page identity. Reviews continue to receive canonical stored text only.
- Reading progress stores canonical paragraph IDs and offsets. Capturing progress maps the visible DOM point back to a canonical offset. Restoring a position maps forward into the current projection without immediately saving a new position.
- If an old saved position targets a now-hidden footer, scroll to the closest visible boundary at the same or next reading order while retaining the saved canonical position until genuine user movement.
- The reading-place highlight maps the exact canonical occurrence back to display runs. It highlights only when that mapping is unique and contiguous.
- A selection spanning multiple canonical paragraphs, a non-monotonic mapping, an ambiguous repeated projection, or a transform that cannot produce one safe canonical envelope is rejected with a plain message and source-page action. Margin must never guess an occurrence.

Tests must explicitly cover Unicode surrogate pairs and combining marks so .NET and JavaScript agree on UTF-16 boundaries.

## Stage 4 - explicit, safe backfill

Backfill is a separate operator/user action, never an upload side effect for existing books and never an automatic application-start task.

1. Create a manifest attempt using a stable request ID and acquire a database-backed lease that permits only one book-wide scan at a time on the 0.5 CPU instance.
2. Recheck owner, immutable PDF fingerprint/size, canonical paragraph IDs/text fingerprint, scanner version, and current published version before every resumable chunk.
3. Download the private PDF once per attempt to a bounded temporary file when PdfPig needs seeking; do not buffer it in managed memory. Enforce the existing 50 MiB/800-page limits, delete the temporary file on success, cancellation, expiry, or failure, and never commit it.
4. Process bounded page chunks with persisted checkpoints. Repeated calls with the same attempt resume; a duplicate or stale worker cannot publish. Cap metadata rows per page/paragraph and fail safely when limits are exceeded.
5. Validate all page bounds, rotations, paragraph ownership, UTF-16 ranges, run ordering, coverage, anchors, and source fingerprints before publication.
6. Publish the complete manifest in one transaction and mark the prior version superseded. Draft rows are invisible to reader queries. Failure leaves the prior published manifest, current reader, and all book data untouched.

New uploads may use the same job after ordinary text ingestion, but readiness of the current reader must not depend on presentation metadata. Existing books require no deletion, re-upload, chapter regeneration, or progress migration.

## Stage 5 - reader rendering and bounded performance

Expose the published manifest through an owner-scoped reader endpoint or extend the existing reader DTO with a bounded per-section subset. The frontend should share one authenticated PDF.js `PDFDocumentLoadingTask` per open book/token generation; an inline visual must never create its own document download.

- Render only visuals near the viewport with `IntersectionObserver`; queue at most two renders and retain at most three live canvases.
- Reserve layout space from stored page/crop aspect ratio before rendering so lazy visuals do not shift the reading position.
- Cap canvas output to 2 megapixels, maximum dimension 2048 CSS-adjusted pixels, and effective device-pixel ratio 2. Release canvas width/height and cancel render tasks when far off-screen or on navigation.
- Render no inline PDF text or annotation layer. The extracted reader remains the selectable text surface.
- A crop is labelled with its source page and opens the existing authenticated full-page preview. A fallback says `Original PDF page N` so users know it is not an isolated figure. Controls need keyboard activation, focus visibility, descriptive accessible names, and a non-canvas source-page alternative.
- Phone, tablet, desktop, orientation changes, safe areas, larger text, and warm/light/dark themes must retain reserved space and reachable enlargement controls.

The 512 MB API gate is measured, not inferred from previous extraction runs. Under the representative corpus and the maximum accepted 50 MiB PDF:

- range proxying must show no allocation proportional to full file size and stay within 32 MiB additional API RSS for four concurrent 1 MiB ranges;
- a one-book manifest scan must keep peak API RSS at or below 384 MiB, leaving at least 128 MiB process/container headroom, and must recover to within 32 MiB of pre-scan RSS within 60 seconds;
- only one scan runs at once, page/chunk duration and row counts are logged without book text, and cancellation/checkpoint recovery is demonstrated;
- the client honors the two-render/three-canvas/2-megapixel limits and shows no cumulative canvas-memory growth across 30 visuals;
- a requested range begins returning bytes without first downloading the complete object. Hosted latency is recorded separately rather than hidden behind a local-only threshold.

If the corpus or maximum-size fixture misses any memory gate, do not enable backfill on the 0.5 CPU/512 MB service. Reduce work or require an explicitly approved compute change; prior extraction measurements are not proof that this workflow fits.

## Migration and security plan

The likely implementation needs one additive EF migration for the four presentation tables and their indexes. It must not alter or rewrite existing paragraph, chapter, review, vocabulary, or progress rows. Every new table must:

- have explicit foreign keys to the owner-scoped book/manifest and existing paragraphs where applicable;
- receive `REVOKE ALL` from `PUBLIC`, `anon`, `authenticated`, and `service_role`;
- have RLS enabled with no permissive browser policy;
- preserve CRUD for the actual Render PostgreSQL role/table owner;
- be added to the hardening audit and secure helper manifest, including migration history and default-privilege checks;
- avoid Supabase-managed schemas and functions. Any new `public` function must explicitly revoke execute privileges in the same migration.

Before a future Apply: run authoritative compiled EF discovery, generate/review SQL, execute every migration against isolated PostgreSQL, verify RLS/grants/backend-role access, create and verify a hosted backup, run read-only `Inspect` from the confirmed 18-migration baseline, and compare the new manifest/hash. No hosted migration currently exists or is authorized for this plan.

## Dependencies, licensing, and storage

- Expected implementation uses current PdfPig `1.7.0-custom-5`, React-PDF `11.0.0`, PDF.js `6.3.289`, ASP.NET, and `HttpClient`; no new runtime dependency is planned.
- Upstream PdfPig and PDF.js are Apache-2.0; React-PDF is MIT. The custom PdfPig package's provenance and license notice remain a release gate because its local package metadata does not declare a license.
- No derived visual object storage is planned initially. Database growth is bounded metadata only. Record actual row counts and bytes per 100 pages during corpus tests before setting retention limits.
- Temporary scanner files use ephemeral local disk, contain private PDFs, are owner/attempt scoped, never logged or committed, and are deleted deterministically. Do not place them on the Data Protection key disk.

## Acceptance matrix

Deterministic unit/integration tests:

- exact range parsing/headers/bytes, cancellation/disposal, no full-buffer allocation, ownership and auth outcomes;
- role classification and projection invariants for mixed-case headings, captions, alternating footers, Unicode line-break hyphens, genuine compounds, rotation, ambiguous regions, and metadata limits;
- bitmap crop confidence, vector/full-page fallback, multiple-figure fallback, stable anchors, stale attempts, idempotent resume, atomic publish, source-version mismatch, and failed backfill preserving the old reader;
- display/source mapping for identity, hidden, joined, surrogate-pair, combining-mark, cross-run, ambiguous, and invalid selections;
- unchanged paragraph IDs/text, chapters, reviews, vocabulary, and reading positions; account isolation and new-table hardening.

Actual-PDF inspection (multiple permitted PDFs, never committed):

- at least one bookmark-based book, one readable-contents book, one unnumbered-heading book, and one weak-layout/full-book fallback;
- bitmap figures, vector diagrams, mixed figures, captions, multiple figures, alternating margins, mixed-case headings, rotated pages, Unicode line-break hyphens, genuine compounds, and uncertain placement;
- include the already reproduced Learning SQL pages as one regression sample, not as a title-specific rule.

Browser verification:

- authenticated PDF.js initial/range traffic and refreshed-token behavior;
- Explain, vocabulary save/reopen, source links, reading-place highlight, progress restoration, Back/Forward, visual lazy loading, enlargement, failure fallback, and no scroll jump;
- 390 px phone, 768 px tablet portrait, 1024 px tablet landscape, and 1365 px desktop, including keyboard and screen-reader semantics. Capture and open screenshots; overflow assertions alone are insufficient.

Physical-device verification remains separate: iPhone Safari native selection menu, touch handles, browser chrome/safe-area changes, rotation, memory pressure, PDF canvas behavior, and last-line reachability must be checked on a real device. Emulation must not be reported as physical Safari verification.

## Rollout and rollback

1. Land range streaming and its tests first. Deploy API only after separate authorization and verify private PDF acceptance before any metadata rollout.
2. Land the additive schema and scanner behind disabled `PdfPresentation`/backfill flags. Apply the reviewed hosted migration before that API build. Keep reader metadata consumption disabled.
3. Run one explicit disposable-book scan, inspect metadata and resource measurements, then a small owner-approved canary. Do not scan all books automatically.
4. Deploy the frontend reader behind the presentation flag only after canary publication and browser checks. Expand one book at a time.
5. Stop rollout on incorrect role/offset mapping, ownership failure, memory gate failure, or PDF range regression.

Rollback disables reader metadata/backfill first, restores the prior frontend/API builds, cancels or expires active leases, and leaves additive metadata tables in place. The current reader immediately falls back to canonical paragraphs and the existing full-page PDF preview. Do not down-migrate or delete manifests during an incident. Range streaming can be rolled back independently, although the old full-buffer behavior should be treated as a temporary regression, not an acceptable steady state.

Known limitations: scanned/image-only books remain unsupported; PDF semantics can be absent or misleading; vector isolation and reading order can remain uncertain; caption association is conservative; no generated alt description is provided; a full-page fallback may include unrelated page content; and reviews remain text-only.

# Vocabulary-practice audit and staged work (21 December 2026)

The authoritative architecture and evidence record is `VOCABULARY_ARCHITECTURE_AUDIT.md`. This is documentation only and does not authorize a release.

## Release impact

- Hosted Supabase remains at the confirmed baseline of all 18 migrations applied and verified. This audit creates no migration and requires no hosted database operation.
- No Render environment variable, AI limit, Storage setting, Auth setting, RLS/grant rule, or Blueprint value changes for the audit itself.
- The current deployed Quick Quiz failure phase is unknown. Do not deploy a speculative provider or persistence fix until one failing request is classified.
- The proposed section-range first version is expected to be an additive frontend/API contract change with no schema migration. Reconfirm EF discovery only if implementation later adds persisted start/end section IDs.
- The AI daily call limit remains shared across the deployment rather than allocated per account. No proposed stage increases that limit.

## Smallest pre-implementation diagnostic

In browser DevTools **Network**, clear the list and perform the failing Quick Quiz action once. Record only the first failing vocabulary-practice request's method, path, and HTTP status. If it has a session response, record only:

- `id`
- `mode`
- `status`
- `eligibleCount`
- `quizGenerationStatus`
- `quizGenerationErrorCode`
- `quizGenerationError`

Do not capture Authorization, cookies, questions, choices, vocabulary, answers, or a full response body. A `failed` generation state requires the matching sanitized Render line for `operation=vocabulary_quiz_generation`; a `couldntSave` state is persistence recovery; `ready` with no rendered question is frontend loading/rendering; and a failing recognition PUT is answering/save behavior. A browser network error with no response is ambiguous and should be followed only by **Check saved session**, not a new generation request.

## Ordered implementation gates

1. **Written-assessment contract consistency - implemented locally, not deployed.** Prompt, strict schema descriptions, and validator now allow a correction only when writing is explicitly meaningful and usage or grammar is wrong, but not when both are correct and never for meaningless writing. Drafts, stable IDs, strict batch matching, explicit retry, atomic saving, and save-only recovery are unchanged. Focused tests passed 65/65, the full backend suite passed 308/308, and the Release API build succeeded. A future release needs an API rebuild only; no migration, setting, frontend deployment, or backfill is required for Stage 1.
2. **Quick Quiz diagnosis and recovery - recovery hardening implemented locally, historical cause unverified.** Temporary GET failures preserve resume pointers; ambiguous starts retain stable request/session IDs; stale Pending generation can be retried only explicitly and only after the server permits it. Use the diagnostic above if the hosted failure recurs. Never retry AI automatically.
3. **Inclusive section ranges - implemented locally.** Start/end section selection follows saved reading order through a backward-compatible API contract and shared eligibility resolver. Candidate selection remains owner/book/range scoped and reuses current deduplication, mistake prioritization, recency rotation, and persisted Resume snapshots.

Each stage requires backend/frontend tests appropriate to its touched layer, deterministic/mocked AI, and no paid provider call. Before any future release, run the production builds and an isolated authenticated browser journey; do not infer hosted behavior from deterministic tests.

## Approved decisions and remaining diagnostic

- `suggestedCorrection` is approved for incorrect usage **or** grammar; Stage 1 implements this locally.
- Range selectors will show all saved sections in order and label each section type, including introductions and part headings.
- An unsectioned note qualifies only when its stable paragraph anchor lies inside the inclusive selected boundaries; whole-book practice continues to include all owned Ready notes.
- Supply the minimal Quick Quiz phase evidence above if the hosted problem recurs. It remains necessary to identify the historical failure even though the independent recovery gaps are now fixed locally.
## Vocabulary scope and recovery update - 2026-12-23

- Ready locally: Notes and Practice share all-book, one-section, and inclusive range scopes; the API owns boundary/ownership validation and authoritative eligible expression/sense counting; saved sessions retain their original target snapshots and order.
- Ready locally: temporary resume failures preserve account/book-scoped references, interrupted starts can recover by their stable request/session ID, and learner actions distinguish provider generation/assessment retries from save-only retries. No background AI retry was added.
- Historical Quick Quiz report: still unverified in hosted evidence. Current deterministic generation/loading/answer/save paths pass, but that does not identify the earlier failure phase. Use the minimal structured Network diagnostic in `VOCABULARY_ARCHITECTURE_AUDIT.md` if it recurs.
- Release requirement: deploy both `margin-api` and `margin-web` together. There is no database migration, backfill, secret, or new Render variable for this change. The last confirmed hosted baseline remains all 18 migrations applied and verified.
- Acceptance after deployment: with an invited test account, verify Notes and Practice counts for one section and an inclusive range; verify a short range does not borrow targets; resume an existing session after changing the setup filters; exercise Quick Quiz generation failure versus save-only recovery; and confirm phone selectors fit without horizontal scrolling.
- Not yet verified: authenticated hosted journey, real-provider behavior, and physical iPhone Safari. No hosted operation was performed during local implementation.

### Final local release review

- Backend tests: 323/323 passed. Frontend tests: 120/120 passed. Release `Margin.slnx` build and frontend production build passed; EF reports no pending model changes.
- The former frontend failure was reproduced against unchanged `HEAD` and was an outdated source assertion, not a vocabulary regression. It now preserves meaningful coverage by checking the current strict missing/duplicate/unexpected review item-ID reasons.
- Rendered isolated Chromium screenshots were opened at 390, 768, and 1365 CSS px. The phone journey includes long titles, From/Through range selection, authoritative counts, empty and network-error recovery, reversed ranges, and Resume. Evidence is under `frontend/artifacts/browser/vocabulary-scope-review/`.
- **Migration:** none. Do not run the Supabase Apply helper for this release; hosted migration 18 remains the confirmed baseline.
- **Configuration:** none. No Render, Supabase Auth/Storage, database, CORS, AllowedHosts, AI-budget, or secret value changes.
- **Deployment order when separately authorized:** rebuild `margin-api` from this commit first; verify `/api/health` and an authenticated eligibility request; then rebuild `margin-web` from the same commit. This order keeps the old frontend compatible while the additive API contract arrives. No manual database step.
- **Rollback:** restore the prior `margin-web` build, then the prior `margin-api` build. Existing practice sessions and notes need no rollback or conversion because their persisted target snapshots and schema are unchanged.
- Still requires hosted acceptance: two-account ownership checks, Notes/Practice count parity, changed-filter Resume, the phase-specific Quick Quiz failure/recovery paths, and phone use. Physical iPhone Safari and real-provider quality remain unverified.
