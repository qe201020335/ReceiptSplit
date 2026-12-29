using Microsoft.Extensions.Configuration;

namespace ReceiptSplit.Extraction.Tests;

public class LlmSettingsCheckTests
{
    private const string First = "Llm:Providers:0:";

    private readonly Dictionary<string, string?> _settings = new()
    {
        [First + "Name"] = "home",
        [First + "Type"] = "OpenAI",
        [First + "BaseUrl"] = "http://llama.test:8000",
        [First + "Model"] = "model",
    };

    [Fact]
    public void Complete_settings_have_no_problems()
    {
        Assert.Empty(FindProblems());
    }

    [Fact]
    public void An_empty_list_is_a_problem()
    {
        _settings.Clear();

        Assert.Contains("Llm:Providers is empty", Assert.Single(FindProblems()));
    }

    [Theory]
    [InlineData("Name")]
    [InlineData("Type")]
    [InlineData("Model")]
    [InlineData("BaseUrl")]
    public void A_missing_or_empty_setting_is_a_problem(string setting)
    {
        _settings[First + setting] = "";
        Assert.Contains($"{First}{setting} is missing", Assert.Single(FindProblems()));

        _settings.Remove(First + setting);
        Assert.Contains($"{First}{setting} is missing", Assert.Single(FindProblems()));
    }

    [Theory]
    [InlineData("Type", "OpenIA")]
    [InlineData("Type", "7")]
    [InlineData("Timeout", "soon")]
    [InlineData("Timeout", "00:00:00")]
    [InlineData("Timeout", "20")]
    [InlineData("Timeout", "600")]
    [InlineData("BaseUrl", "not a url")]
    [InlineData("BaseUrl", "localhost:8000")]
    [InlineData("BaseUrl", "ftp://llama.test")]
    [InlineData("BaseUrl", "/v1")]
    public void An_invalid_value_is_a_problem_that_names_its_setting(string setting, string value)
    {
        _settings[First + setting] = value;

        Assert.Contains(First + setting, Assert.Single(FindProblems()));
    }

    [Theory]
    [InlineData("AccountId")]
    [InlineData("ApiKey")]
    public void Cloudflare_needs_an_account_and_a_key_but_no_base_url(string setting)
    {
        _settings.Remove(First + "BaseUrl");
        _settings[First + "Type"] = "Cloudflare";
        _settings[First + "AccountId"] = "account";
        _settings[First + "ApiKey"] = "key";
        Assert.Empty(FindProblems());

        _settings[First + setting] = "";
        Assert.Contains($"{First}{setting} is missing", Assert.Single(FindProblems()));
    }

    [Fact]
    public void Types_are_read_whatever_their_case()
    {
        _settings[First + "Type"] = "openai";

        Assert.Empty(FindProblems());
    }

    [Theory]
    [InlineData("secret\n")]
    [InlineData(" secret")]
    [InlineData("secrét")]
    public void A_key_that_cant_be_sent_is_a_problem_that_doesnt_show_it(string key)
    {
        _settings[First + "ApiKey"] = key;

        var problem = Assert.Single(FindProblems());
        Assert.Contains(First + "ApiKey", problem);
        Assert.DoesNotContain(key.Trim(), problem);
    }

    [Fact]
    public void Two_providers_cant_share_a_name()
    {
        AddProvider(1, "Home");

        var problem = Assert.Single(FindProblems());
        Assert.Contains("Llm:Providers:1:Name", problem);
        Assert.Contains("Home", problem);
    }

    [Fact]
    public void A_list_can_start_after_a_provider_that_was_taken_out()
    {
        _settings.Clear();
        AddProvider(1, "home");

        Assert.Empty(FindProblems());
    }

    [Fact]
    public void Every_problem_is_reported_at_once()
    {
        _settings.Remove(First + "Name");
        AddProvider(1, "other");
        _settings["Llm:Providers:1:Type"] = "OpenIA";

        Assert.Equal(2, FindProblems().Count);
    }

    [Theory]
    [InlineData("BaseUrl", "http://localhost:8000")]
    [InlineData("ApiKey", "secret-key")]
    [InlineData("Model", "model")]
    [InlineData("Timeout", "00:10:00")]
    public void A_setting_from_before_the_list_is_a_problem_unless_its_empty(string setting, string value)
    {
        _settings["Llm:" + setting] = value;

        var problem = Assert.Single(FindProblems());
        Assert.StartsWith($"Llm:{setting} is no longer used", problem);
        Assert.Contains("Llm:Providers", problem);
        Assert.DoesNotContain("secret-key", problem);

        _settings["Llm:" + setting] = "";
        Assert.Empty(FindProblems());
    }

    private void AddProvider(int index, string name)
    {
        foreach (var (setting, value) in new[]
            { ("Name", name), ("Type", "OpenAI"), ("BaseUrl", "https://other.test"), ("Model", "model") })
        {
            _settings[$"Llm:Providers:{index}:{setting}"] = value;
        }
    }

    private IReadOnlyList<string> FindProblems() =>
        new LlmSettingsCheck(new ConfigurationBuilder().AddInMemoryCollection(_settings).Build()).FindProblems();
}
