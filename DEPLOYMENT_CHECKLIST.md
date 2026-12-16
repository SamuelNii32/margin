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
