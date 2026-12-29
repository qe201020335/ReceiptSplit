using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using ReceiptSplit.Accounts;
using ReceiptSplit.Extraction;
using ReceiptSplit.Testing;

namespace ReceiptSplit.Tests.Support;

/// <summary>
/// Runs the app against a throwaway storage directory, with a fake model unless told otherwise. Requests are signed
/// in with Access tokens made by <see cref="AccessTokens"/>, checked by the app's real token handler; clients from
/// <see cref="WebApplicationFactory{TEntryPoint}.CreateClient()"/> carry one for <see cref="MemberEmail"/>. The
/// identity behind a token comes from <see cref="Identities"/>.
/// </summary>
public sealed class ReceiptApiFactory(bool useFakeLlm = true) : WebApplicationFactory<Program>
{
    public const string MemberEmail = "member@example.com";

    public const string AdminEmail = "admin@example.com";

    public string StorageRoot { get; } = Path.Combine(Path.GetTempPath(), "receiptsplit-tests", Guid.NewGuid().ToString("N"));

    public FakeLlmClient Llm { get; } = new();

    /// <summary>A second provider, asked after <see cref="Llm"/>. None unless set before the app starts.</summary>
    public FakeLlmClient? SecondLlm { get; set; }

    public FakeIdentityLookup Identities { get; } = new();

    /// <summary>The clock the account cache's lifetimes are measured on.</summary>
    public ManualTimeProvider Clock { get; } = new();

    /// <summary>The default member's Access session, the same for every client, as in one browser.</summary>
    private readonly string _memberNonce = Guid.NewGuid().ToString("N");

    /// <summary>A client signed in as <paramref name="email"/>, in a new Access session unless one is given.</summary>
    public HttpClient CreateClientFor(string email, string? nonce = null) =>
        CreateClientWithToken(AccessTokens.Create(email, nonce));

    /// <summary>A client sending <paramref name="token"/> as its Access token, or none when null.</summary>
    public HttpClient CreateClientWithToken(string? token)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Remove(AccessTokens.Header);
        if (token is not null)
        {
            client.DefaultRequestHeaders.Add(AccessTokens.Header, token);
        }

        return client;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Storage:Root", StorageRoot);
        // appsettings.Development.json signs every request in as a development user, which would skip the tokens.
        builder.UseSetting("Auth:DevUser", "");
        builder.UseSetting("Auth:CloudflareAccess:TeamDomain", AccessTokens.TeamDomain);
        builder.UseSetting("Auth:CloudflareAccess:Audience", AccessTokens.Audience);
        builder.UseSetting("Auth:Admins:0", AdminEmail);
        builder.ConfigureTestServices(services =>
        {
            // The test key in place of the keys Access publishes, which the startup check also reads.
            services.PostConfigureAll<JwtBearerOptions>(options => options.ConfigurationManager =
                new StaticConfigurationManager<OpenIdConnectConfiguration>(AccessTokens.Configuration));
            services.RemoveAll<IIdentityLookup>();
            services.AddSingleton<IIdentityLookup>(Identities);
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);
        });

        if (useFakeLlm)
        {
            // The app loads the developer's user secrets in Development, and the tests shouldn't depend on them.
            builder.ConfigureAppConfiguration(configuration =>
            {
                foreach (var secrets in configuration.Sources.OfType<JsonConfigurationSource>()
                    .Where(source => source.Path == "secrets.json").ToList())
                {
                    configuration.Sources.Remove(secrets);
                }
            });
            // For the settings check; the fakes below take the place of the client made from it.
            builder.UseSetting("Llm:Providers:0:Name", Llm.Name);
            builder.UseSetting("Llm:Providers:0:Type", "OpenAI");
            builder.UseSetting("Llm:Providers:0:BaseUrl", "http://llm.test");
            builder.UseSetting("Llm:Providers:0:Model", Llm.Model);
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IReadOnlyList<ILlmClient>>();
                services.AddSingleton<IReadOnlyList<ILlmClient>>(SecondLlm is null ? [Llm] : [Llm, SecondLlm]);
            });
        }
    }

    protected override void ConfigureClient(HttpClient client)
    {
        base.ConfigureClient(client);
        client.DefaultRequestHeaders.Add(AccessTokens.Header, AccessTokens.Create(MemberEmail, _memberNonce));
    }

    public override async ValueTask DisposeAsync()
    {
        Llm.Release();
        await base.DisposeAsync();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(StorageRoot))
        {
            Directory.Delete(StorageRoot, recursive: true);
        }
    }
}
