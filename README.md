# Margin

Margin is a personal, mobile-first nonfiction PDF reader. Its current prototype provides local PDF upload and storage, page-linked text extraction, candidate-assisted contents, adjustable reading, an in-app original-page preview, saved reading position, and contextual vocabulary notes.

The full product agreement is in [PROJECT_SPEC.md](PROJECT_SPEC.md); implementation state and pinned versions are in [BUILD_PROGRESS.md](BUILD_PROGRESS.md).

## Prerequisites

- .NET SDK 10.0.400 or a compatible .NET 10 SDK.
- Node.js 22+ with npm.
- PostgreSQL 16 or newer installed locally. Docker is not required.

On Windows, PostgreSQL can be installed with the official installer or `winget install PostgreSQL.PostgreSQL.17`. Keep the password you choose outside this repository.

## One-time local setup

Create a database and role using pgAdmin or `psql` while connected as a PostgreSQL administrator:

```sql
CREATE ROLE margin WITH LOGIN PASSWORD '<choose-a-local-password>';
CREATE DATABASE margin OWNER margin;
```

Store the connection string in .NET user-secrets (replace the placeholder):

```powershell
dotnet user-secrets set "ConnectionStrings:Margin" "Host=localhost;Port=5432;Database=margin;Username=margin;Password=<your-local-password>" --project backend\Margin.Api
```

Install dependencies:

```powershell
dotnet restore Margin.slnx
Set-Location frontend
npm install
Set-Location ..
```

The API applies its committed EF Core migrations at startup. Original PDFs are stored under `backend/Margin.Api/App_Data/documents/`, which is ignored by Git.

## Run locally

Use two terminals from the repository root.

Terminal 1 — API:

```powershell
dotnet run --project backend\Margin.Api
```

Terminal 2 — frontend:

```powershell
Set-Location frontend
npm run dev
```

Open `http://localhost:5173`. The Vite server proxies API calls to `http://localhost:5080`.

## Development identity and security boundary

Milestone 1 uses one fixed local user ID from `appsettings.Development.json`. This is a deliberate Development-only shortcut, not production authentication. The API refuses to start outside Development (except its explicitly enabled isolated test environment) until Supabase token validation is implemented in Milestone 4. No AI provider or model is configured by default. A new explanation request returns an explicit unavailable response until all provider settings are supplied; already-saved notes and exact cached lookups remain readable.

Do not put provider credentials, hosted database strings, or other secrets in `appsettings*.json`, `.env`, frontend variables, logs, or committed files. The only allowed browser configuration is the non-secret API base URL.

## Private Supabase deployment (single configured owner)

The authoritative Render release runbook is [DEPLOYMENT_CHECKLIST.md](DEPLOYMENT_CHECKLIST.md). `render.yaml`, the root `Dockerfile`, and `.dockerignore` define the approved Render deployment. Azure files remain under `deploy/azure/` for historical reference, and their GitHub workflows are permanently skipped. `deploy/Build-Release.ps1` still creates tested, checksummed application and idempotent migration artifacts without deploying anything.

Production uses Supabase email/password sessions in the browser and validates the bearer JWT in the ASP.NET API. Public registration is not exposed by Margin; create invited accounts in the Supabase dashboard and explicitly add their UIDs to the API allowlist. `SupabaseAuth:AllowedUserId` remains the backwards-compatible owner setting, while `SupabaseAuth:AllowedUserIds` adds invited users. The API derives ownership only from the verified `sub` claim, so no request body or query parameter can choose an owner. Each allowed account has a separate library and can access only rows and private PDF objects owned by that UID.

Margin does not use Supabase's database REST or GraphQL Data API. The browser Supabase client is Auth-only; all application-table access goes from the ASP.NET API directly to PostgreSQL through EF Core/Npgsql. Private Storage uses the separate server-side Storage API. Keep the Supabase Data API disabled and do not grant `anon`, `authenticated`, or `service_role` direct privileges on Margin-owned tables. A future migration that creates a PostgreSQL function in `public` must explicitly revoke its privileges from browser/Data API roles; do not globally alter function defaults because that could affect Supabase-managed schemas.

Set production backend secrets with user-secrets locally or your host's secret store (never commit them):

```powershell
dotnet user-secrets set "ConnectionStrings:Margin" "<supabase-postgres-connection-string>" --project backend\Margin.Api
dotnet user-secrets set "SupabaseAuth:Issuer" "https://<project-ref>.supabase.co/auth/v1" --project backend\Margin.Api
dotnet user-secrets set "SupabaseAuth:Audience" "authenticated" --project backend\Margin.Api
dotnet user-secrets set "SupabaseAuth:JwtSecret" "<supabase-jwt-secret>" --project backend\Margin.Api
# For projects using asymmetric signing, use the project's OpenID Connect discovery URL instead of JwtSecret:
dotnet user-secrets set "SupabaseAuth:OpenIdConfigurationUrl" "https://<project-ref>.supabase.co/auth/v1/.well-known/openid-configuration" --project backend\Margin.Api
dotnet user-secrets set "SupabaseAuth:AllowedUserId" "<your-auth-user-uuid>" --project backend\Margin.Api
dotnet user-secrets set "SupabaseAuth:AllowedUserIds:0" "<friend-auth-user-uuid>" --project backend\Margin.Api
dotnet user-secrets set "DocumentStorage:Provider" "Supabase" --project backend\Margin.Api
dotnet user-secrets set "SupabaseStorage:Url" "https://<project-ref>.supabase.co" --project backend\Margin.Api
dotnet user-secrets set "SupabaseStorage:Bucket" "private-pdfs" --project backend\Margin.Api
dotnet user-secrets set "SupabaseStorage:ServiceRoleKey" "<server-only-service-role-key>" --project backend\Margin.Api
```

Create the `private-pdfs` bucket as private in Supabase Storage. The service-role key stays on the backend; PDF responses are authorized through Margin and support range processing for the in-app preview. Production refuses to start if auth, hosted-storage, PostgreSQL, or the absolute persistent `DataProtection__KeysPath` setting is missing. Hosted migrations are an explicit operator step and `Database__ApplyMigrationsOnStartup` remains `false`. Deterministic Testing identity/AI and the Development fixed identity are unavailable in production.

Configure the frontend at build time with the non-secret Supabase values:

```powershell
$env:VITE_AUTH_REQUIRED = "true"
$env:VITE_SUPABASE_URL = "https://<project-ref>.supabase.co"
$env:VITE_SUPABASE_ANON_KEY = "<publishable-anon-key>"
```

Run the reviewed EF migrations against the Supabase database before starting the API. A new hosted library does not require moving local data. If local books are migrated later, first export PostgreSQL and copy `backend/Margin.Api/App_Data/documents/` with hashes, transform a disposable database clone to the configured Supabase owner UUID, import the reviewed rows, and upload each original PDF directly to its matching private Storage key. Do not use the book-upload endpoint for an already imported book row because that would create a duplicate. Verify counts, IDs, object keys, PDF hashes, contents, notes, reviews, practice sessions, and reading positions before deleting any local copy.

## Configuration

Book limits are in `backend/Margin.Api/appsettings.json`:

- `PdfProcessing:MaxFileBytes`: 52,428,800 (50 MiB)
- `PdfProcessing:MaxPages`: 800
- selectable-text thresholds used to identify likely scanned documents
- `Ai:MaxInputCharacters`: 150,000 serialized characters for every AI operation
- `Ai:DailyCallLimit`: 100 provider-call attempts per UTC day, persisted in PostgreSQL

Override settings with user-secrets or environment variables (for example `PdfProcessing__MaxPages`).

Contextual vocabulary uses a backend-only OpenAI-compatible Chat Completions endpoint. Configure it later without committing values or exposing them to Vite:

```powershell
dotnet user-secrets set "Ai:ChatCompletionsEndpoint" "<provider-chat-completions-url>" --project backend\Margin.Api
dotnet user-secrets set "Ai:Model" "<provider-model-id>" --project backend\Margin.Api
dotnet user-secrets set "Ai:ApiKey" "<provider-api-key>" --project backend\Margin.Api
dotnet user-secrets set "Ai:ProviderLabel" "<provider-label>" --project backend\Margin.Api
# Optional for compatible reasoning models; omit for providers/models that do not support it.
dotnet user-secrets set "Ai:ReasoningEffort" "none" --project backend\Margin.Api
```

Margin does not infer the provider or model. New generations use validated structured JSON, a 25-second default timeout, bounded output, no automatic provider retry, and logs containing identifiers/timing/token counts rather than selected book text. The deterministic adapter is available only in an explicitly enabled `Testing` host and must never be represented as a real provider.

The daily cap applies before the provider request and can be overridden with `Ai__DailyCallLimit`. Reaching it does not block reading, drafts, or previously saved explanations, practice, and reviews. Apply the checked-in EF migrations before starting a build that includes the cap.

## Chapter mapping and source preview

“Read” always opens adjustable extracted text. Page markers and “Preview original PDF” open a lazy-loaded PDF.js modal for source checking; closing it restores the exact underlying reader scroll position.

The chapter editor uses top-level PDF bookmarks when available. For PDFs without bookmarks, it falls back to contents and conservative heading patterns. Suggested boundaries are compact cards with opening/ending previews and source-page preview controls. Manual selection searches or jumps to a PDF page and returns 20 paragraphs at a time instead of rendering the entire book.

If the first selected chapter starts after copyright, title, or contents pages, Margin creates a separate readable “Front matter” section. It is not numbered as a chapter and is marked so future learning-review logic can exclude it.

## Verify

```powershell
dotnet build Margin.slnx --no-restore
dotnet test Margin.slnx --no-build --no-restore --verbosity minimal
Set-Location frontend
npm run build
```

The automated PDF fixture is generated by the test project and contains selectable text; it is not a real book. Before judging extraction quality, upload a representative nonfiction book you are permitted to use and inspect headings, multi-column pages, footnotes, and chapter boundaries.

## Milestone 1 limits

- OCR is not included; image-only/scanned PDFs are rejected with an explanation.
- PDF layout is inherently variable. Extraction uses PdfPig letter coordinates plus conservative paragraph/header/footer/hyphen cleanup; complex multi-column layouts and unusual typography need real-book verification.
- The initial map is one “Full book” section until the candidate map is saved. Bookmark/heuristic suggestions are advisory and boundaries remain editable.
- Local filesystem PDFs are private only to the local machine. Supabase private storage, access tokens, and per-account authorization belong to Milestone 4.
- Reading position has browser-local fallback and server conflict detection, but complete cross-device draft recovery belongs to Milestone 4.
- Vocabulary exercises, comprehension review, feedback, and unlocking are not implemented. Contextual lookup and removable notes are implemented, but real generation remains unavailable until you configure a provider/model.
- Save-recovery payloads for validated explanations expire after 15 minutes by default. They depend on the ASP.NET Data Protection key ring; a host that loses or does not share that key ring invalidates outstanding recovery payloads. Refreshing the browser also loses the panel-only recovery action, though no untrusted result is accepted and no second AI call is made automatically.
