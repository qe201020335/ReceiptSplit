# Hosting ReceiptSplit

Deploying needs only `compose.yaml` and a `.env` file next to it: the image is built and published by CI, and the
compose file's comments list the other settings. The app runs behind Cloudflare Access.

## Cloudflare Access

The app doesn't sign people in itself. It runs behind a [Cloudflare Access][access] self-hosted application,
reached through `cloudflared`, and checks the signed token Access adds to every request, refusing any without
one. It won't start without these settings, set in the `.env` file next to `compose.yaml`:

| `.env` | Setting | What it is |
|---|---|---|
| `ACCESS_TEAM_DOMAIN` | `Auth:CloudflareAccess:TeamDomain` | The team domain, as `myteam.cloudflareaccess.com` |
| `ACCESS_AUD` | `Auth:CloudflareAccess:Audience` | The Access application's Audience (AUD) tag |
| `RECEIPTSPLIT_ADMIN` | `Auth:Admins:0` | The admin's email; add more in `compose.yaml` as `Auth__Admins__1` |

Zero Trust shows the team domain under Settings, and the AUD tag on the application's page under Access.

Everyone gets an account of their own on their first sign-in, and sees only their own receipts. Admins see every
receipt, including those uploaded before there were accounts. Accounts are linked to the Google account people
sign in with, personal or Workspace, so turn on Google as the Access application's login method; the app refuses
other methods with a page saying so.

**Keep the port off the network.** `compose.yaml` publishes the app on `127.0.0.1`, for `cloudflared` running on
the same host. Docker's published ports go around host firewalls such as ufw, so publishing on every interface
would let anything on the network reach the app directly. The token check still refuses such requests, but there
is no reason to offer them. If `cloudflared` runs elsewhere, set `RECEIPTSPLIT_BIND` to the address it reaches.

Optionally, `cloudflared` can check the token too, and drop requests without one before they reach the app:

```yaml
ingress:
  - hostname: receipts.example.com
    service: http://localhost:8080
    originRequest:
      access:
        required: true
        teamName: myteam
        audTag: [<AUD tag>]
```

**When someone's email belongs to another account.** If a person signs in with a Google account whose email
another account here already has (for example, a new Google account reusing an old address), the app refuses
them rather than hand them that account's receipts. An admin can release the email from the account holding it,
which keeps its receipts. Signed in as an admin, run this in the browser console on the app's page:

```js
await fetch('/api/users/release-email', {
  method: 'POST',
  headers: { 'Content-Type': 'application/json' },
  body: JSON.stringify({ email: 'person@example.com' }),
}).then((response) => response.status) // 204 released, 404 no account has that email
```

Within a minute the person can sign in again and gets a new account. To give them the old account's receipts,
open Manage receipts, filter by the old account, select its receipts and reassign them to the new one. If the only admin is the one refused, stop
the app and clear the email in the database by hand, then start it again:

```sh
sqlite3 data/receiptsplit.db "UPDATE Users SET Email = NULL WHERE Email = 'admin@example.com';"
```

## Model providers

Receipts are read by a vision model, which the app reaches through one or more providers. It asks them in the order
of their numbers in `compose.yaml`, and the next one takes over when one can't be reached, refuses the request, takes
too long or gives an answer without receipt lines. Totals that don't add up don't count as a failure: such a receipt
needs review, whoever read it.

`compose.yaml` lists two, set in the `.env` file:

| `.env` | Provider | What it is |
|---|---|---|
| `CLOUDFLARE_ACCOUNT_ID` | `cloudflare` | The Cloudflare account's id |
| `CLOUDFLARE_AI_TOKEN` | `cloudflare` | An API token for Workers AI |
| `LLM_BASE_URL` | `home` | Your own [llama.cpp][llama] server's URL, without `/v1` |
| `LLM_API_KEY` | `home` | Its API key, if it has one |

To use only one of them, delete the other's `Llm__Providers__…` lines from `compose.yaml`. Any other server with
OpenAI's API works like `home`, with its own number, a name nothing else has and `Type: OpenAI`.

**Cloudflare Workers AI.** The account id and the token both come from the Workers AI page of the Cloudflare
dashboard, under [Use REST API][workers-ai-rest]; a token made elsewhere needs the Workers AI Read and Edit
permissions. The [free plan][workers-ai-pricing] covers 10,000 neurons a day, about 30 receipts, and starts over at
00:00 UTC. When it's used up, Cloudflare refuses requests and the next provider reads the receipts. Everything on the
same account shares it, including a staging copy of the app.

With this provider, the photos of everyone's receipts are sent to Cloudflare. It [says][workers-ai-data] that Workers
AI keeps them only as long as it takes to answer, and doesn't train models on them.

**After changing a provider's settings**, read `docker compose logs`: a line per provider says whether it is
available. One that refuses its token doesn't stop the app while another can be used, so nothing else shows it.

**Updating from a version with one model server.** `Llm__BaseUrl`, `Llm__ApiKey`, `Llm__Model` and `Llm__Timeout` are
replaced by the list, and the app doesn't start while one of them is set. Take the new `compose.yaml`, then
either add `CLOUDFLARE_ACCOUNT_ID` and `CLOUDFLARE_AI_TOKEN` to `.env` or delete the `Llm__Providers__0__…` lines; with
neither, the app doesn't start. The `.env` values `LLM_BASE_URL` and `LLM_API_KEY` stay as they are.

## Health

The app checks every provider when it starts and every 30 seconds after (`Llm__MonitorInterval`), and the image's
health check asks the app for the result. `docker ps` shows the container as healthy while at least one provider is
available, and unhealthy while none is. Docker only marks the container: it doesn't restart it, and the app keeps
serving receipts, edits and splits.

To see why a container is unhealthy:

```sh
docker inspect --format '{{json .State.Health}}' <container>
```

Its log ends with what the app answered:

| Answer | Meaning | What to do |
|---|---|---|
| `Healthy` | At least one provider answers and offers its model | Nothing |
| `Degraded` | No provider is available, and at least one is down, restarting or not answering | Wait; the container turns healthy on its own once one answers |
| `Unhealthy` | Every provider's settings stopped working after a good start, such as an API key changed on the server | Read `docker compose logs`, which name each problem once, then fix the settings |

The checks can't see Cloudflare's daily quota. Once it is used up, the container still shows as healthy, and receipts
fail if the other provider is down too. The log then names each provider and why it failed.

**A container that keeps restarting** has provider settings that are wrong from the start: a setting is missing or
mistyped, or every provider rejects its API key, isn't a model server or doesn't offer its model. The app logs a fatal
line for each problem and exits, and `restart: unless-stopped` starts it again. `docker compose logs` shows the lines.
Providers that are only down don't stop the app.

Receipts uploaded while no provider can read them end as failed. Run extraction on them again later.

The app answers the health check at `/health` without a sign-in, so Docker's probe can reach it inside the
container. Through Cloudflare, Access still asks for a sign-in on that path like any other. An outside monitor would
need an Access bypass policy for `/health` or a service token. The answer is only the one word, with no URL or error
text.

[llama]: https://github.com/ggml-org/llama.cpp
[workers-ai-rest]: https://developers.cloudflare.com/workers-ai/get-started/rest-api/
[workers-ai-pricing]: https://developers.cloudflare.com/workers-ai/platform/pricing/
[workers-ai-data]: https://developers.cloudflare.com/workers-ai/platform/data-usage/
[access]: https://developers.cloudflare.com/cloudflare-one/applications/configure-apps/self-hosted-public-app/
