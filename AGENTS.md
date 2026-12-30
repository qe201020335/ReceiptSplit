# AGENTS.md

What a coding agent can't easily learn from the code. [README.md](README.md) covers what the app does and how to run
it, [HOSTING.md](HOSTING.md) deploying it, and `openspec/specs/` how sign-in, receipt access, extraction, health and
loading states behave in detail. Read the matching spec before changing one of those.

Keep this file short: rules and lessons belong here, while how a class works belongs in its doc comment, and behavior
in a spec.

## Layout

```
src/ReceiptSplit/                  ASP.NET Core 10 host: Program.cs, controllers and DTOs only
src/ReceiptSplit.Receipts/         Receipt operations, extraction queue and worker, images, totals checks
src/ReceiptSplit.Extraction/       Model clients, prompt, output parser, provider checks and monitor
src/ReceiptSplit.Accounts/         Users, admins, the account middleware, Actor, development sign-in
src/ReceiptSplit.Accounts.CloudflareAccess/   Token checks and identity lookup for Cloudflare Access
src/ReceiptSplit.Data/             Entities, AppDbContext, migrations, Precision
tests/<library>.Tests/             One xUnit v3 project per library; ReceiptSplit.Tests has the API and live model tests
tests/ReceiptSplit.Testing/        Fakes and helpers that several test projects share
receiptsplit.client/               React 19, TypeScript, Vite 8 and Mantine 9
samples/                           Real photos and model outputs; gitignored, and tests skip without it
```

## Commands

```sh
dotnet build ReceiptSplit.slnx
dotnet test                                                   # all backend tests
dotnet test --project tests/ReceiptSplit.Receipts.Tests --filter-class ReceiptSplit.Receipts.Tests.ReceiptChecksTests
cd receiptsplit.client && npm run build && npm run lint       # type check, build, oxlint
dotnet tool restore                                           # once, for dotnet ef
dotnet ef migrations add <Name> --project src/ReceiptSplit.Data --startup-project src/ReceiptSplit
```

A class filter needs `--project`: run from the root, it fails in the projects without that class.

## Backend

### Architecture

- Dependencies go host → Receipts → Accounts → Data, and Receipts → Extraction. Data and Extraction reference no other
  library, Accounts never references Receipts, and Receipts uses Accounts only for `Actor`.
- Business logic lives in `ReceiptService` or a domain library, never in a controller, so other entry points can use it.
- Only `ReceiptSplit.Accounts.CloudflareAccess` names Cloudflare Access or references the JWT bearer package. Another
  proxy would be another library implementing `IIdentityLookup`.
- Each library registers itself with an `Add…` extension on `IHostApplicationBuilder`, which first calls those of the
  libraries it depends on (this puts migrations before the extraction worker) and does nothing when called again.
  Middleware gets a `Use…` extension.
- Library types are `internal` unless another production project uses them; each project's own `.Tests` project sees
  its internals.
- A new library goes in `src/` with an entry in `ReceiptSplit.slnx`. For ASP.NET Core's abstractions it takes
  `<FrameworkReference Include="Microsoft.AspNetCore.App" />`, not packages.
- Package versions live in `Directory.Packages.props`; `PackageReference` items carry no `Version`.

### Rules

- **Extraction.** The receipt's status in the database is the source of truth; the queue is only in memory. The next
  provider is asked when a request fails or its output is unusable, never because the totals don't add up. Never store
  raw exception text on a receipt; failures get a plain message from `ExtractionErrors`.
- **Provider settings.** Keep `Llm:Providers` empty in `appsettings.json`: .NET merges lists by index, so an entry
  there would mix with a deployment's first one.
- **Ownership.** Every `ReceiptService` method takes the `Actor` it acts for, and every lookup goes through its one
  visibility rule. A receipt someone can't reach is `NotFound`, never 403. Admin-only endpoints use the `Admin` policy.
- **Bulk operations are all or nothing.** They succeed for every receipt or change none, and the problem response
  lists the receipts that stopped it in an `ids` extension.
- **Accounts** are matched by the identity provider's stable account id, never by email alone. Never trust Access's
  plain email header, only its signed token.
- **Logging** is Serilog to the console only. Levels are set in the `Serilog` section; nothing reads `Logging`.

### Money

- Money is `decimal` in C# and integer cents in the database; tax rates are stored as thousandths of a percent.
- Round with `Precision.Cents` / `Precision.Rate` **before** running checks, so a status never disagrees with the
  values read back from the database.
- `ReceiptLine.Amount` is the price paid, with any promotion already deducted. `Discount` is the negative promotion
  amount, so the printed price is `Amount - Discount`.
- A storewide discount is `Receipt.DiscountPercent`, not a line. It is rounded per line (`ReceiptDiscount`), as
  receipts print it.
- `Receipt.TaxIncluded` marks prices that already include the tax; the tax is then ignored everywhere. Like the tax
  rate it is entered at upload, not extracted, and survives re-extraction.

### Images

- Never let ImageMagick guess a format: only formats `ImagePreparer.DetectFormat` recognises reach it, and every read
  names the format.
- The accepted formats are listed in both `ImagePreparer.SupportedFormats` and `receiptsplit.client/src/uploadTypes.ts`;
  change them together.

### The model

Receipts are read by Qwen3.8 27B, on a shared llama.cpp server on the LAN or on Cloudflare Workers AI, whose free daily
quota covers about 30 receipts. Keep tests against either small; live tests are opt-in (`RECEIPTSPLIT_LIVE_TESTS=1`).

- `ExtractionPrompt` was validated on real receipts. Change it only with evidence from sample outputs.
- Don't use `response_format` / JSON schema: grammar-constrained output flipped the sign of every amount.
- Output isn't fully deterministic, even at temperature 0 with thinking off.
- The model gets values right but slips on structure, so keep `ReceiptOutputParser` tolerant; the totals checks catch
  real misreads.

### Migrations

The app is in use, and its data must be preserved. Migrations are applied at startup.

- Add a migration for every model change. Never edit, replace or collapse one that has been merged.
- Fill in values for existing rows within the migration (`migrationBuilder.Sql`), not in app code.
- Read the SQL it runs (`dotnet ef migrations script <previous> <new>` with the projects above). EF works around SQLite
  by copying whole tables; prefer an in-place `ALTER TABLE` where SQLite supports one, as `AddUsers` does.
- Check it on a copy of the dev database (`data/` in the repository root): start a scratch backend on the copy and
  confirm that the existing receipts still load.

### Conventions

- File-scoped namespaces, primary constructors, `sealed` where possible. CI turns warnings into errors.
- DTOs are positional records. Put DataAnnotations on the constructor parameters, not with `[property: ...]`: MVC
  throws at runtime for validation attributes on record properties.
- Doc comments explain why, not what. Keep lines around 120 characters.
- Tests are named as sentences (`Hand_corrections_are_checked_at_the_precision_they_are_stored`). API tests use
  `ReceiptApiFactory`, which runs the real token checks, with `FakeLlmClient` as the model.

## Frontend

- TypeScript without semicolons, single quotes, two-space indent, lines up to 120 characters. Don't run Prettier: there
  is no config for it, and it reformats whole files.
- Use Mantine components instead of hand-rolled ones, including `@mantine/modals` for confirmations and
  `@mantine/notifications` for results and errors. Component styles go in a `*.module.css` next to the component.
- Colors come from `theme.ts` tokens and CSS variables. Keep the original palette: primary `#2f6fed` in light mode and
  `#6b9bff` in dark mode, with dark text on filled primary buttons.
- Every layout must work at phone width (390px) without sideways page scroll.
- `api.ts` types mirror the DTOs in `Contracts/`; update both together. Split math stays in integer cents in
  `splits.ts`. Routes live in `useRoute.ts`.
- Leave no oxlint warnings, though they don't fail `npm run lint`. The usual one is `setState` directly in an effect:
  load data with a `current` flag, as `ReceiptDetail` does.
- First loads show a skeleton shaped like the content, or a `Loader` inside a control that's already drawn
  (`components/Placeholder.tsx`). Reloads and polling keep the content on screen.
- Choose libraries on fit, not bundle size; don't report bundle size.

## Verifying changes

- Backend: `dotnet test`. Add or update tests with the change.
- Client: there is no test runner. Run `npm run build` and `npm run lint`, then check the change in a real browser
  (headless Chromium over the DevTools protocol works) at desktop and phone widths, in light and dark mode.
- The owner often has the dev stack running on ports 5015 (backend) and 5173 (Vite). Don't use those ports or that
  database: run a scratch backend on another port with `Storage__Root` pointing at a copy of the data, and Vite on
  another port with `ASPNETCORE_URLS` set to that backend. Stop what you started when done.
- CI's `backend` and `client` jobs are required to merge. Don't add path filters to its `pull_request` trigger: a
  skipped workflow never reports them, which blocks the merge. Image tags and pruning are explained in the workflows.

## OpenSpec

Plan larger changes with the `openspec-*` skills. Archiving a change merges its delta specs into `openspec/specs/`,
which describe what the app does now.

When a change being explored or proposed grows large and has parts that could ship on their own, say so and suggest a
split, then let the owner decide; don't split unasked. Signs of a seam are "while we're at it" fixes, a schema change
that can land first unused, groundwork that is useful without the feature, and the visible change itself, which is
easiest to review last.

Each part is its own change and PR, archived when it merges. Merge one before branching the next: squash merges leave a
stacked branch to rebase with `git rebase --onto`.

## Git

- Work on a branch. When implementing a plan, including an OpenSpec change's tasks, make one commit per step, and
  make sure every commit builds.
- Don't push unless asked.
- Commit messages are a single short line, with no body and no AI attribution. PRs are squash-merged with their
  description as the message, so explain why there.
