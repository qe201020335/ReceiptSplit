# Design

## Context

See proposal.md for the motivation. What shapes the approach:

- `ILlamaClient.ExtractReceiptAsync` mixes the HTTP call with the receipt prompt, and its settings (`LlmOptions`) are
  for one server. `ReceiptExtractor` parses the output itself, then folds promotions, checks and saves.
- `ModelServerCheck` lists models under a 30 s limit and sorts the result; `ModelServerState` holds one result, which
  `ModelServerHealthCheck` reports. Startup seeds it, `ModelServerMonitor` updates it.
- Extraction can't reference Data or Receipts, so it can't run `ReceiptChecks`. It holds the parser.
- `ExtractionWorker` handles one receipt at a time. That stays.
- Cloudflare Workers AI, tested on 2026-10-18 and 2026-12-24 with `@cf/qwen/qwen3.8-27b`:
  - `POST https://api.cloudflare.com/client/v4/accounts/<id>/ai/v1/chat/completions` takes today's request unchanged,
    including `chat_template_kwargs` and the 4096-token image budget. Answers took 5–90 s.
  - `GET …/ai/v1/models` answers 405. `GET …/ai/models/search?search=<model>` costs no quota, took about 0.7 s, returns
    `{"result":[{"name":"@cf/…"}]}` with exactly the model for its full name, an empty list for an unknown one, and
    400 for a bad token.
  - A used-up daily quota answers 429 (error 3036), and so does lack of capacity (3040).

## Goals / Non-Goals

**Goals:**
- A client that knows nothing about receipts, so another API format is one more `ILlmClient`.
- All fallback decisions in one class that can be tested with fake clients.
- The rules that sort a check's result stay in one place, for every provider type.

**Non-Goals:**
- Remembering failures between receipts (circuit breaking, quota tracking).
- Per-provider prompts, image budgets or request options.
- Reading several receipts at once.

## Decisions

### A generic client and a receipt reader

```
 ReceiptExtractor   load photo, prepare image, fold promotions, check, save   (Receipts)
        |
 ReceiptReader      prompt, provider order, parse, fallback                   (Extraction)
        |
 ILlmClient         one per provider: OpenAiClient, CloudflareClient          (Extraction)
        ^
 ModelServerCheck   FindModelsAsync                                           (Extraction)
```

```csharp
public interface ILlmClient
{
    string Name { get; }
    string Model { get; }
    Task<LlmCompletion> CompleteAsync(LlmRequest request, CancellationToken cancellationToken);
    Task<IReadOnlyList<string>> FindModelsAsync(CancellationToken cancellationToken);
}

public sealed record LlmImage(byte[] Data, string MimeType);
public sealed record LlmRequest(
    string System, string User, LlmImage? Image, int MaxOutputTokens, double Temperature, bool Thinking);
```

- `Name` and `Model` come from the provider's entry in the settings. The model isn't in the request, since each
  provider has its own name for it.
- `FindModelsAsync` returns the names the provider offers that could be `Model`: everything for `OpenAiClient` (ids and
  aliases), the search result for `CloudflareClient`. The check looks for an exact match, so the "It offers: …" log
  line stays.
- `OpenAiClient` turns `Thinking: false` into `chat_template_kwargs.enable_thinking = false`. llama.cpp and Cloudflare
  accept it. A stricter service may reject the unknown field, and would then need a provider setting.
- `CloudflareClient` derives from `OpenAiClient` and overrides only `FindModelsAsync`; its base address is built from the
  account id. The alternative, a `Type` switch inside one client, grows with each provider.
- `ILlmClient` and its records are public, though only Extraction uses them, because `FakeLlmClient` in
  `ReceiptSplit.Testing` implements them and that project doesn't see internals.
- `ReceiptReader` replaces `ILlamaClient` in `ReceiptExtractor`. It takes a `PreparedImage` and returns the parsed
  receipt with its `LlmCompletion`.

### Settings

```jsonc
"Llm": {
  "MaxImageTokens": 4096, "MaxOutputTokens": 4096, "MonitorInterval": "00:00:30",
  "Providers": [
    { "Name": "cloudflare", "Type": "Cloudflare", "AccountId": "…", "ApiKey": "…",
      "Model": "@cf/qwen/qwen3.8-27b", "Timeout": "00:02:00" },
    { "Name": "home", "Type": "OpenAI", "BaseUrl": "http://…", "ApiKey": "…",
      "Model": "qwen3.8-27b-q4-mtp", "Timeout": "00:10:00" }
  ]
}
```

- `Type` is `enum LlmProviderType { OpenAI, Cloudflare }`, and picks the client. It is nullable in the options class, so
  a missing value is reported instead of becoming the enum's first value. `Name` is free text for the log.
- `Timeout` defaults to 10 minutes, as today, for a cold model load. `compose.yaml` gives Cloudflare 2 minutes.
- `appsettings.json` ships an **empty** list. .NET merges arrays by index, so a shipped entry 0 would mix its values
  into the `Llm__Providers__0__…` variables of a deployment. For the same reason README tells developers to use user
  secrets, not a provider in `appsettings.Development.json`.

### The list is validated before any client exists
`LlmSettingsCheck` returns every problem it finds, and `CheckModelServerAsync()` logs each as critical and returns
false. It looks for the removed keys in `IConfiguration` (only those with a value) and validates each entry of the
list: name, unique name, defined type, model, positive timeout, and what the type requires. The URL check moves there
from `ModelServerCheck`, for each provider.

It binds the entries one at a time instead of reading the bound `LlmOptions`. Found while implementing: when a list
entry holds a value that can't be converted, such as a misspelled type, .NET leaves the whole entry out of the list
without an error, so the provider would silently be missing. Binding that entry by itself throws, with a message that
names the setting. It also gives each problem the entry's real index when the list has gaps.

`IValidateOptions` with `ValidateOnStart` was considered. It runs when the host starts, after the startup checks that
read the options, and ends in an exception with a stack trace instead of the one plain line the other checks log. It would also see only the
bound list.

### One HttpClient per provider, over one shared handler
`AddExtraction()` registers `IReadOnlyList<ILlmClient>` as a singleton built from the validated options. The number of
providers is only known then, so the clients can't be typed clients. Each gets an `HttpClient` from
`IHttpClientFactory` under one name, `llm`, with its own base address, key and timeout. The named client uses
`SocketsHttpHandler` with:
- `ConnectTimeout` of 10 s, a constant. It doesn't cover a model load, which happens after connecting.
- `PooledConnectionLifetime` of 5 minutes and an infinite handler lifetime, the documented setup for clients that live
  as long as the app, so DNS changes are still noticed.

The log override in `appsettings.json` is renamed to `System.Net.Http.HttpClient.llm`; otherwise every monitor tick
would log four lines per provider.

### The fallback rules
`ReceiptReader` goes through the list for each receipt:

| Outcome | What happens |
|---|---|
| `HttpRequestException`, `JsonException`, or a cancellation the caller didn't ask for (timeouts) | log, next |
| No receipt lines | log, remember if first of its kind, next |
| Lines, but `FinishReason` is `length` | log, remember if first of its kind, next |
| Anything else | return it |

At the end it returns the first cut-off reading with lines, or else the first one without lines. `ReceiptExtractor`
handles both as it does today, including keeping the raw output on the receipt. When no provider answered it throws
`NoProviderAnsweredException`, which `ExtractionErrors` describes as "The receipt couldn't be read because no model
server is available right now. Try running extraction again later." The former messages with a status or a timeout go,
since they describe one server and there can be several.

- Any other exception is a bug, not a provider's failure, and isn't caught here. `ReceiptExtractor` still fails the
  receipt.
- 4xx answers move on too. A rejected key or a photo one provider refuses says nothing about the next one.
- The monitor's state isn't used to skip providers. It can be 30 s old, and trying costs at most the connect timeout.
  A used-up quota is a quick 429, so it needs no memory either.
- `DurationMs` stays the time of the request whose output was kept.

### Checks and state per provider
`ModelServerCheck` takes one `ILlmClient` and returns today's three-state result. Startup checks all providers at the
same time, so one that hangs doesn't hold up the start beyond the check's 30 s limit. The monitor watches each provider
on a timer of its own, so one that hangs doesn't delay the others' checks. A connection attempt that times out counts as unavailable.

`ModelServerState` keeps a result per provider name and logs changes per provider. Its combined status, used by
`/health`, is Available if any provider is, else Unavailable if any is, else Misconfigured: while one is only down,
waiting can still fix it. The log says whether another provider can still read receipts, since "receipts can't be read"
is no longer always true.

### What stops the start
Two kinds of problem are treated differently:
- Mistakes `LlmSettingsCheck` finds without contacting anyone always stop the start. Only whoever deploys can cause
  them, so they show up right at the deploy.
- A provider found misconfigured by its server stops the start only when every provider is, which is the combined
  status being Misconfigured. That can happen without anyone touching the app: a token expires, or Cloudflare retires
  the model. The next restart must not take down receipts and splits while another provider works or is only down.

At startup a misconfigured provider is logged as critical when the app stops and as an error when it starts, so all
results are collected before any is logged. Stopping for any misconfigured provider was considered. It would catch a
mistyped token at the deploy, but at the cost of the availability this change is for.

### Compose
`compose.yaml` lists both providers, with `.env` values `CLOUDFLARE_ACCOUNT_ID`, `CLOUDFLARE_AI_TOKEN`, `LLM_BASE_URL`
and `LLM_API_KEY`. The names, types, models and timeouts are written in the file. A comment says to delete the block
of a provider that isn't used; the binder accepts a list that starts at index 1.

## Risks / Trade-offs

- [`/health` says `Healthy` while Cloudflare's quota is used up and the other server is down] → The check can't see the
  quota without spending it. The receipts fail with the plain message and the log has the 429. HOSTING.md says so.
- [Photos of receipts go to Cloudflare] → Only when that provider is configured. HOSTING.md states it.
- [Weaker names from one provider aren't noticed: in the test one receipt got item codes as names and one lost its
  Chinese names] → Accepted. Editing by hand works, and choosing a provider for a re-read can be a later change.
- [A mistyped Cloudflare token doesn't stop a deploy, and `/health` stays `Healthy` while the other server is up] → It
  is logged as an error naming the provider at startup, and as a warning for every receipt that falls back. HOSTING.md
  says to check the log after changing a provider's settings.
- [A receipt can take the sum of all timeouts, 12 minutes with the compose values] → Only when providers accept the
  connection and then hang. The queue waits meanwhile, as it does today for 10 minutes.
- [Cloudflare's model search isn't part of its OpenAI-compatible API and may change] → A changed answer would show as
  a misconfigured provider in the log, and the other one takes over. The live check in the tasks covers today's behavior.

## Migration Plan

1. In `.env`, add `CLOUDFLARE_ACCOUNT_ID` and `CLOUDFLARE_AI_TOKEN`; keep `LLM_BASE_URL` and `LLM_API_KEY`.
2. Replace `compose.yaml` with the new one, or delete the Cloudflare block from it, then deploy the new image. With the
   old file the container logs which settings to replace and doesn't start.
3. Developers move `Llm:BaseUrl`, `Llm:ApiKey` and `Llm:Model` in their user secrets to `Llm:Providers:0:…`.

To roll back, restore the old `compose.yaml` and pin the previous image. There is no data change.
