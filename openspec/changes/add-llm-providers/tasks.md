# Tasks

Each numbered group is one commit on the branch `add-llm-providers`. Every commit builds and passes `dotnet test`, and
`CI=true dotnet build ReceiptSplit.slnx` stays free of warnings. The React client doesn't change.

## 1. Separate the model client from reading receipts (no change in behavior)

- [x] 1.1 Replace `ILlamaClient`/`LlamaClient` with `ILlmClient`/`OpenAiClient` and the `LlmRequest` and `LlmImage`
  records from the design, still set up from today's `LlmOptions`. Rename `FakeLlamaClient` to `FakeLlmClient`, and the
  log level override in `appsettings.json` with the client. Verify with a new `OpenAiClientTests` that the request body
  has the same model, temperature, token limit, `chat_template_kwargs`, prompt and image data URL as before, and that
  the existing `ModelServerCheckTests` pass.
- [x] 1.2 Add `ReceiptReader` in Extraction, holding the prompt and the parsing, and use it in `ReceiptExtractor`. Verify
  that `ReceiptExtractorTests` and `ReceiptsApiTests` pass with only renames.
- [x] 1.3 Update AGENTS.md's Layout, extraction and test helper descriptions to the new names. Verify that
  `grep -rn "LlamaClient" --include=*.cs --include=*.md src tests AGENTS.md` finds nothing.

## 2. Fall back to the next client

- [x] 2.1 Make `ReceiptReader` take `IReadOnlyList<ILlmClient>` and apply the design's fallback table, with
  `NoProviderAnsweredException` when none answered. Give `FakeLlmClient` a settable name and finish reason. Verify with
  new `ReceiptReaderTests`, using two fakes:
  - usable output from the first: the second gets no request
  - 400, 401, 429, 500, a connection error, a timeout and a `JsonException` each move on, with one warning naming the
    first client
  - no lines and cut-off output move on
  - complete output whose totals don't add up doesn't
  - cut off then failing returns the cut-off reading; no lines then failing returns the one without lines; no lines
    then cut off returns the cut-off one
  - both failing throws, and a second call asks the first client again
  - cancelling the caller's token throws and doesn't ask the second client
- [x] 2.2 Describe `NoProviderAnsweredException` in `ExtractionErrors` with the design's message, and remove the messages
  that can no longer occur. Verify with `ReceiptsApiTests`: a failing model server gives `Failed` with that message, no
  raw error text, and extracting again works; cut-off output still gives `NeedsReview`.

## 3. Configure a list of providers

- [x] 3.1 Add `Llm:Providers` (`LlmProviderOptions`, `LlmProviderType`) and remove the single server's settings. Register
  the clients as a singleton list over the named `llm` HttpClient, with the 10 s connect timeout. Ship an empty list in
  `appsettings.json`, and configure one provider in `ReceiptApiFactory`. Verify with a registration test that two
  providers give two clients in order, each with its own base address, key, model and timeout, and that the connect
  timeout is set on the handler.
- [x] 3.2 Add `LlmSettingsCheck` and run it first in `CheckModelServerAsync()`. Verify with `LlmSettingsCheckTests`, one
  test per problem: empty list; missing and duplicate name; missing, misspelled and numeric undefined type; missing
  model; zero timeout; `OpenAI` without a base URL and with `not a url`, `localhost:8000` and `ftp://host`; each removed
  setting with a value; and removed settings that are empty being ignored. Add `StartupTests` for an empty list, a
  misspelled type and `Llm:BaseUrl`.
- [x] 3.3 Check every provider at the same time at startup and on each monitor tick, and keep a state per provider with
  the design's combined status. Verify with:
  - `ModelServerStateTests`: changes are logged per provider with its name, and the combined status for each mix of two
    states
  - `ModelServerMonitorTests`: a provider that hangs doesn't hold up the other's result
  - `StartupTests`: both misconfigured stop the start; one misconfigured with the other available or unavailable
    doesn't, and is logged as an error; one or both unavailable don't
  - `HealthTests`: one of two available is `Healthy`; unavailable plus misconfigured is `Degraded`; the body never holds
    a provider name
- [x] 3.4 Update `compose.yaml` for the list with only the `OpenAI` provider, README's setup (user secrets commands), and
  AGENTS.md's startup check, health and settings text. Verify that `docker compose config` shows the provider's
  variables, and that the README commands start the app in Development with a scratch user secrets id or environment.

## 4. Add the Cloudflare provider

- [x] 4.1 Add `CloudflareClient` and the `Cloudflare` type's settings and validation (account id, API key). Verify with
  `CloudflareClientTests` against a stub handler: the chat URL holds the account id, the model search URL escapes the
  model name, an exact match is available, an empty result misconfigured, 400 misconfigured, and 429 unavailable. Add
  `LlmSettingsCheckTests` for a missing account id and API key.
- [x] 4.2 Add Cloudflare as the first provider in `compose.yaml`, and to HOSTING.md: creating the token, the `.env`
  values, using only one provider, the free quota, that photos are sent to Cloudflare, moving from the old settings,
  checking the log after changing a provider's settings, and what `/health` and the container's state mean with several providers. Mention the provider in README and AGENTS.md.
  Verify with `docker compose config`, with both blocks and with either one removed.

## 5. Check it end to end

- [ ] 5.1 Run a scratch backend on another port with a copy of `data/`, Cloudflare first and a stub OpenAI server second.
  Keep it to at most 3 Cloudflare extractions, for the free quota. Verify that:
  - `/health` is `Healthy`, and still is with the stub stopped
  - a receipt is read by Cloudflare, and its model shows on the receipt
  - with Cloudflare's timeout set to 1 second, the stub's answer is used and the log names Cloudflare
  - with the first provider at a non-routable address, the second is asked after about 10 seconds
  - with both failing, the receipt shows the plain message
  - the old settings stop the start with one clear line for each
  - a wrong Cloudflare token starts with an error naming the provider while the stub runs, and stops the start when
    Cloudflare is the only provider

  Stop what was started, and report the neurons used.
- [ ] 5.2 Update the opt-in `LiveExtractionTests` to read through each configured provider, and run them if the owner
  agrees and `samples/` is available. Verify that they are skipped without `RECEIPTSPLIT_LIVE_TESTS=1`.

## Workflow follow-up

- Move the owner's development user secrets to the new settings with them; don't change them unasked.
- Open a pull request when asked, and archive the change after it merges.
