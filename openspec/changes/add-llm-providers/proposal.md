# Proposal

## Why

Receipts can only be read by one model server, the owner's own, and it isn't always available. While it is off,
every upload fails. Cloudflare Workers AI offers the same model family with a free daily quota: on 2026-12-24 it read
10 of 10 sample receipts with every amount right. Neither is always there, but one can stand in for the other.

## What Changes

- The model server settings become an ordered list, `Llm:Providers`. Each entry has a name, a type (`OpenAI` or
  `Cloudflare`), a model, a key and a timeout of its own. A receipt is sent to the first provider, and to the next
  one when that fails.
- A provider fails a receipt when its request fails (any error answer, a network error, a timeout, an unreadable
  response) or when its output is unusable (no receipt lines, or cut off at the output token limit). Totals that don't
  add up are not a failure: the receipt becomes `NeedsReview`, as today.
- When every request fails, the receipt becomes `Failed` with one plain message that doesn't name any provider.
- Connecting to a provider is given up after 10 seconds, so a machine that is switched off doesn't hold a receipt for
  the whole request timeout.
- The startup check, the monitor and the log cover each provider by name. Mistakes in the
  settings themselves stop the app from starting. A provider that rejects its key or doesn't offer its model stops it
  only when every provider does; otherwise the app logs an error and starts. `/health` answers `Healthy` while at least one provider is available.
- **BREAKING**: `Llm:BaseUrl`, `Llm:ApiKey`, `Llm:Model` and `Llm:Timeout` are gone. The app refuses to start while
  one of them is set, and says what replaces it. `compose.yaml` and the `.env` settings change with them.
- The model client becomes generic (`ILlmClient`, `OpenAiClient`, `CloudflareClient`), and the receipt prompt,
  parsing and provider order move to a class of their own.

Out of scope: trying another provider when totals don't add up or names look wrong, choosing a provider when
extracting again, retrying failed receipts by themselves, Cloudflare's AI Gateway, API formats other than OpenAI's,
and any change to the client or the database.

## Capabilities

### New Capabilities

- `receipt-extraction`: how an uploaded receipt photo gets read: which model providers are asked, in what order, what
  makes the next one take over, and what the receipt shows when none could read it.

### Modified Capabilities

- `service-health`: the startup check, the monitor, the state log and `/health` cover a list of providers instead of
  one model server, and the settings check covers the list itself.

## Impact

- `ReceiptSplit.Extraction`: `LlmOptions`, the client and its registration, `ModelServerCheck`, `ModelServerState`,
  `ModelServerMonitor`, `ModelServerHealthCheck`, and the new `ReceiptReader`.
- `ReceiptSplit.Receipts`: `ReceiptExtractor` calls `ReceiptReader`; `ExtractionErrors` gets the new message.
- `ReceiptSplit` host: `appsettings.json` ships no provider, and a log level override is renamed.
- Tests: `FakeLlamaClient` becomes `FakeLlmClient`; `ReceiptApiFactory` configures a provider.
- `compose.yaml`, README, HOSTING.md and AGENTS.md.
- Privacy: with Cloudflare in the list, receipt photos leave the local network. HOSTING.md says so.
- No new NuGet packages, no migration, no API change.
