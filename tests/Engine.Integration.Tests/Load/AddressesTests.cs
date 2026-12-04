using Engine.LoadTests.Commands;
using Engine.LoadTests.Hosting;

namespace Engine.Integration.Tests.Load;

public sealed class AddressesTests
{
    [Fact]
    public void An_address_list_is_split_at_commas_and_semicolons()
    {
        Assert.Equal(["http://a:1", "http://b:2", "http://c:3"], Addresses.Split(" http://a:1, http://b:2;http://c:3 ;"));
        Assert.Empty(Addresses.Split(null));
    }

    [Theory]
    [InlineData("http://127.0.0.1:5080", true)]
    [InlineData("http://localhost:5080/x", true)]
    [InlineData("http://[::1]:5080", true)]
    [InlineData("http://10.1.2.3:5080", false)]
    [InlineData("http://*:5080", false)]
    [InlineData("http://example.test:5080", false)]
    [InlineData("http://127.0.0.1:80@example.test", false)]
    public void The_host_of_an_address_is_loopback_or_not(string url, bool loopback)
    {
        Assert.Equal(loopback, Addresses.IsLoopback(url));
    }

    [Fact]
    public async Task A_run_refuses_nodes_that_are_not_on_loopback_before_it_does_anything()
    {
        var failure = await Assert.ThrowsAsync<ArgumentException>(() => RunCommand.RunAsync(
            ["baseline", "--Load:ApiUrls=http://127.0.0.1:5080,http://10.1.2.3:5081"], TestContext.Current.CancellationToken));

        Assert.Contains("loopback", failure.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<ArgumentException>(() => RunCommand.RunAsync(
            ["baseline", "--Load:ApiUrls=ftp://127.0.0.1:5080"], TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_run_from_the_command_line_cannot_say_its_server_is_a_throw_away_one()
    {
        var failure = await Assert.ThrowsAsync<ArgumentException>(() => RunCommand.RunAsync(
            ["baseline", "--Load:ApiUrls=http://127.0.0.1:5080", $"--Load:Server={Engine.LoadTests.Results.Validity.ThrowAwayServer}"], TestContext.Current.CancellationToken));

        Assert.Contains("K108", failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://127.0.0.1:80@example.test")]
    [InlineData("http://user@127.0.0.1:5080")]
    public void A_run_reads_the_host_a_request_goes_to_and_refuses_user_info(string url)
    {
        // Uri.Host of the first is example.test: the tokens of the run would go there.
        Assert.Throws<ArgumentException>(() => RunCommand.Urls(url));
        Assert.Equal(["http://127.0.0.1:5080/"], RunCommand.Urls("http://127.0.0.1:5080").Select(uri => uri.ToString()));
    }
}
