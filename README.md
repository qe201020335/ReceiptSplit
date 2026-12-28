# ReceiptSplit

> [!WARNING]
> This is completely vibe-coded. I (qe201020335) have not written a single line of code in this project.
>
> Use at your own risk!

A web app for splitting a shopping receipt between people. Upload a photo of the receipt, a vision model
reads the lines, and the app checks them against the receipt's own subtotal, tax and total. Anything misread can be
corrected by hand. Once the receipt checks out, give each item to whoever pays for it, by shares or by dollar
amounts, and copy a summary of who owes what.

It has been tuned on receipts from Costco and T&T but should work with any generic receipt.

## Stack

- ASP.NET Core 10 with EF Core and SQLite, logging to the console with Serilog
- React, TypeScript and Vite with Mantine
- An OpenAI-compatible [llama.cpp](https://github.com/ggml-org/llama.cpp) server with a vision model,
  Cloudflare Workers AI, or both, with one taking over when the other can't read a receipt

## Running it

With the .NET 10 SDK and Node.js installed, set the model server once, in your user secrets:

```sh
cd src/ReceiptSplit
dotnet user-secrets set Llm:Providers:0:Name home
dotnet user-secrets set Llm:Providers:0:Type OpenAI
dotnet user-secrets set Llm:Providers:0:BaseUrl http://localhost:8000
dotnet user-secrets set Llm:Providers:0:Model qwen3.8-27b-q4-mtp
dotnet user-secrets set Llm:Providers:0:ApiKey <key>   # only if the server wants one
```

Add another provider as `Llm:Providers:1:…`; it reads the receipts the first one can't. For
Cloudflare Workers AI, use `Type` `Cloudflare` with an `AccountId` instead of a `BaseUrl`. Then run the app from the
repository root:

```sh
dotnet run --project src/ReceiptSplit
```

Then open <http://localhost:5173>. In Development every request is signed in as `dev@example.com`, an admin
(`Auth:DevUser` and `Auth:Admins` in `appsettings.Development.json`). The app won't start when the provider
settings hold a mistake, or when every provider rejects its API key, isn't a model server or doesn't offer its model.
Providers that are only unreachable don't stop it, but receipts can't be read while none is available.

To host it, see [HOSTING.md](./HOSTING.md).
