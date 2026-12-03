namespace Engine.Integration.Tests.Infrastructure;

/// <summary>The comparison alone: these need no Docker daemon of their own.</summary>
public class DockerApiVersionTests
{
    [Theory]
    [InlineData("1.43")]
    [InlineData("1.41")]
    // Lower than 1.44 as a version, higher as text or as a decimal number.
    [InlineData("1.9")]
    public void A_daemon_older_than_the_client_is_asked_for_in_its_own_version(string daemon) =>
        Assert.Equal(daemon, DockerApiVersion.VersionToRequest(daemon));

    [Theory]
    [InlineData("1.44")]
    [InlineData("1.51")]
    [InlineData("1.100")]
    [InlineData("2.0")]
    public void A_daemon_that_knows_the_client_version_needs_no_request(string daemon) =>
        Assert.Null(DockerApiVersion.VersionToRequest(daemon));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1")]
    [InlineData("v1.43")]
    [InlineData("latest")]
    public void An_unreadable_version_is_not_requested(string? daemon) =>
        Assert.Null(DockerApiVersion.VersionToRequest(daemon));
}

/// <summary>When the Testcontainers settings file points at a daemon of its own.</summary>
public class DockerHostSettingTests
{
    [Theory]
    [InlineData("docker.host=tcp://10.0.0.1:2375")]
    [InlineData("  docker.host = unix:///run/x.sock")]
    public void A_docker_host_property_is_found(string line) =>
        Assert.True(DockerApiVersion.SetsDockerHost(["ryuk.disabled=true", line]));

    [Theory]
    [InlineData("# docker.host=tcp://10.0.0.1:2375")]
    [InlineData("docker.hostname=x")]
    [InlineData("docker.host=")]
    [InlineData("ryuk.disabled=true")]
    public void Other_lines_are_not_a_docker_host_property(string line) =>
        Assert.False(DockerApiVersion.SetsDockerHost([line]));
}
