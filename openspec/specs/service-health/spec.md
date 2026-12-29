# service-health Specification

## Purpose

Tells the people running the app whether it can do its work. It decides which model server problems stop the app
from starting, watches the model server while the app runs, and reports the result to Docker and other monitors.

## Requirements

### Requirement: Mistakes in the provider list stop the app from starting
At startup the app SHALL check the provider list before contacting any provider. When the list is empty, or an entry
lacks a setting it needs or has an invalid one, the app SHALL log a fatal line for each problem, naming the setting,
and exit with code 1. Every entry needs a unique name, a known type and a model. An `OpenAI` provider also needs a
valid http or https base URL, and a `Cloudflare` provider an account id and an API key.

#### Scenario: No providers
- **WHEN** the app starts without any provider configured
- **THEN** it logs that the provider list is empty and exits with code 1

#### Scenario: Missing or duplicate name
- **WHEN** the app starts and an entry has no name, or two entries have the same name ignoring case
- **THEN** it logs which entries and exits with code 1

#### Scenario: Unknown type
- **WHEN** the app starts and an entry's type is missing or isn't one the app knows
- **THEN** it logs the setting and exits with code 1, without an unhandled exception

#### Scenario: Cloudflare provider without an account
- **WHEN** the app starts and a `Cloudflare` entry has no account id or no API key
- **THEN** it logs the missing setting and exits with code 1

### Requirement: Settings from before the provider list stop the app from starting
When a setting for the former single model server (`Llm:BaseUrl`, `Llm:ApiKey`, `Llm:Model` or `Llm:Timeout`) has a
value at startup, the app SHALL log a fatal line naming it and the provider list that replaces it, and exit with
code 1.

#### Scenario: Deployment not updated
- **WHEN** the app starts with `Llm:BaseUrl` set as before
- **THEN** it logs that `Llm:Providers` replaces it and exits with code 1

### Requirement: Wrong model server settings stop the app from starting
At startup the app SHALL check every provider's model server. A provider is misconfigured when its API key is
rejected, when its URL answers with something other than a model server, or when its model isn't offered by id or
alias. When every provider is misconfigured, the app SHALL log one fatal line for each, naming it and saying why, and
exit with code 1 before serving any request. Otherwise it SHALL log an error for each misconfigured one and start.

#### Scenario: API key rejected
- **WHEN** the app starts with one provider and its model server answers its model list with 401 or 403
- **THEN** it logs that the model server rejected the request and exits with code 1

#### Scenario: Model not offered
- **WHEN** the app starts with one provider and its model server's list names neither an id nor an alias equal to the
  configured model
- **THEN** it logs the models the server offers and exits with code 1

#### Scenario: Base URL isn't a model server
- **WHEN** the app starts with one provider and its base URL answers with another 4xx status other than 408 or 429,
  with a body that isn't a model list, with something that isn't HTTP, or fails its TLS handshake
- **THEN** it logs why and exits with code 1

#### Scenario: Malformed base URL
- **WHEN** the app starts with a base URL that isn't an absolute http or https URL, a mistake in the provider list
  that counts even when another provider is available
- **THEN** it logs that the base URL is invalid and exits with code 1, without an unhandled exception

#### Scenario: One provider misconfigured, another available
- **WHEN** the app starts, the first provider no longer offers its model and the second is available
- **THEN** it logs one error naming the first provider and why, and starts

#### Scenario: One provider misconfigured, another down
- **WHEN** the app starts, the first provider rejects its API key and the second refuses the connection
- **THEN** it logs an error for the first and a warning for the second, and starts

#### Scenario: Every provider misconfigured
- **WHEN** the app starts and every provider rejects its API key
- **THEN** it logs one fatal line for each and exits with code 1

### Requirement: An unavailable model server doesn't stop the app from starting
When the startup check shows only that providers are unavailable, one or all of them, the app SHALL log a warning for
each saying why, and start. A provider is unavailable when the connection fails or drops, when its name doesn't
resolve, when it gives no answer within 30 seconds, when it answers 408, 429 or any 5xx status, or when the failure
is a network error of no known kind.

#### Scenario: Server down
- **WHEN** the app starts and the model server refuses the connection
- **THEN** it logs a warning and starts, and receipts can be listed, opened, edited and split

#### Scenario: Server loading a model
- **WHEN** the app starts and the model server answers its model list with 503
- **THEN** it logs a warning and starts

#### Scenario: No answer
- **WHEN** the app starts and the model server doesn't answer within 30 seconds
- **THEN** it logs a warning and starts

#### Scenario: All providers down
- **WHEN** the app starts and no provider can be reached
- **THEN** it logs a warning for each and starts

### Requirement: The model server is watched while the app runs
While the app runs it SHALL check every provider at a configurable interval, 30 seconds by default, and sort each
result into available, unavailable or misconfigured by the same rules as the startup check. The startup check's
results SHALL be the first states, so they are known from the first request. The app SHALL NOT exit because of a
result after startup. The checks SHALL NOT run a model or use up a provider's quota.

#### Scenario: Server goes down
- **WHEN** the model server stops answering after the app started with it available
- **THEN** the state becomes unavailable at the next check, and the app keeps running

#### Scenario: Server comes back
- **WHEN** the app started while the model server was down, and the server then answers with the model offered
- **THEN** the state becomes available at the next check

#### Scenario: Settings break after a good start
- **WHEN** the model server starts rejecting the API key after the app started with it available
- **THEN** the state becomes misconfigured at the next check, and the app keeps running

#### Scenario: One provider slow to answer
- **WHEN** one provider doesn't answer its check and another does
- **THEN** the answer of the second is not held up by the first

### Requirement: Model server state changes are logged once
The app SHALL log when a provider's state changes, and SHALL NOT log a check whose result matches that provider's
current state. A change to unavailable SHALL be a warning, a change to misconfigured an error, and a change back
to available an information line. Each log line SHALL name the provider and say why it can't be used.

#### Scenario: Ongoing outage
- **WHEN** the model server stays down across several checks
- **THEN** one warning is logged when it went down, and none for the checks after it

#### Scenario: Recovery
- **WHEN** the model server becomes available after being unavailable
- **THEN** one information line is logged

#### Scenario: One of two providers goes down
- **WHEN** one provider goes down while another stays available
- **THEN** one warning naming the first is logged, and nothing about the other

### Requirement: The health endpoint reports the model server state
`GET /health` SHALL answer `200` with the body `Healthy` when at least one provider is available. Otherwise it SHALL
answer `503`, with `Degraded` when at least one is unavailable and `Unhealthy` when all are misconfigured. The body
SHALL be only that word, with no URL, provider or model name or error text. Answering SHALL NOT contact a provider.

#### Scenario: Available
- **WHEN** the model server is available and `/health` is requested
- **THEN** the response is 200 with the body `Healthy`

#### Scenario: Unavailable
- **WHEN** the model server is unavailable and `/health` is requested
- **THEN** the response is 503 with the body `Degraded`

#### Scenario: Misconfigured after start
- **WHEN** the model server became misconfigured after the app started and `/health` is requested
- **THEN** the response is 503 with the body `Unhealthy`

#### Scenario: Requests don't reach the model server
- **WHEN** `/health` is requested many times between two checks
- **THEN** the model server receives no requests from them

#### Scenario: One provider left
- **WHEN** one provider is unavailable or misconfigured, another is available and `/health` is requested
- **THEN** the response is 200 with the body `Healthy`

#### Scenario: One unavailable, one misconfigured
- **WHEN** one provider is unavailable, the only other one is misconfigured and `/health` is requested
- **THEN** the response is 503 with the body `Degraded`

### Requirement: The health endpoint needs no sign-in
`/health` SHALL answer requests without an Access token or an account, so a probe on the same host can reach it.

#### Scenario: Request without a token
- **WHEN** `/health` is requested without an Access token
- **THEN** it answers with the model server state, not 401

### Requirement: The container reports the app's health
The container image SHALL declare a health check that requests `/health` on the app's own port, and counts the
container as healthy only when the answer is 200. The probe's output SHALL include the response body, so the
container's health log shows whether the state is degraded or unhealthy.

#### Scenario: Model server down
- **WHEN** the container runs and `/health` answers 503 `Degraded` for longer than the health check's retries
- **THEN** Docker reports the container as unhealthy, and its health log shows `Degraded`

#### Scenario: Model server back
- **WHEN** `/health` answers 200 again
- **THEN** Docker reports the container as healthy at its next probe
