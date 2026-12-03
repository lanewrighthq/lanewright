using System.Runtime.CompilerServices;
using Engine.Host;
using Engine.Integration.Tests.Api.Infrastructure;
using Engine.Integration.Tests.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Engine.Integration.Tests.Host;

/// <summary>The daily rolling log file the host configures (Q9): every entry reaches it in full.</summary>
public sealed partial class LogFileTests : IDisposable
{
    private const string Category = "Test.Category";
    private const string Setting = "LogFile:Path";

    // Under the test's own output folder, and removed again.
    private readonly string _directory = Path.Combine(AppContext.BaseDirectory, "log-file-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [LoggerMessage(EventId = 9001, Level = LogLevel.Information, Message = "The probe says {Word}")]
    private static partial void Said(ILogger logger, string word);

    [LoggerMessage(EventId = 9002, Level = LogLevel.Error, Message = "The probe failed")]
    private static partial void Failed(ILogger logger, Exception exception);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowProbe() => throw new InvalidOperationException("probe went wrong");

    // The host as configured in appsettings.json, with the file where the test says; it is built and never started, so
    // it needs no database. Disposing it flushes and closes the file. The settings every test host starts with switch the
    // file off (an empty path); the later ones switch it on again.
    private static WebApplication Build(
        string path, RecordingLoggerProvider? recorder = null, params (string Key, string? Value)[] settings)
    {
        var all = EngineApiFactory.HostSettings("Host=127.0.0.1;Database=unused", "api")
            .Append(new KeyValuePair<string, string?>(Setting, path))
            .Concat(settings.Select(setting => new KeyValuePair<string, string?>(setting.Key, setting.Value)));
        return EngineHostBuilder.Build(
            EngineApiFactory.ToArguments(all),
            builder =>
            {
                if (recorder is not null)
                {
                    builder.Logging.AddProvider(recorder);
                }
            });
    }

    private async Task<string> LoggedAsync(Action<ILogger> log)
    {
        await using (var host = Build(Path.Combine(_directory, "engine-.log")))
        {
            log(host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(Category));
        }

        return await ReadAsync(_directory);
    }

    private static async Task<string> ReadAsync(string directory) =>
        await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(directory, "engine-*.log")), TestContext.Current.CancellationToken);

    [Fact]
    public async Task The_file_has_the_entry_with_its_level_and_category()
    {
        var text = await LoggedAsync(logger => Said(logger, "hello"));

        Assert.Contains($"[INF] {Category}: The probe says hello", text, StringComparison.Ordinal);
        Assert.Matches(@"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3} [+-]\d\d:\d\d \[INF\]", text);
    }

    [Fact]
    public async Task A_logged_exception_reaches_the_file_with_its_type_message_and_stack_trace()
    {
        var text = await LoggedAsync(logger =>
        {
            try
            {
                ThrowProbe();
            }
            catch (InvalidOperationException failure)
            {
                Failed(logger, failure);
            }
        });

        Assert.Contains($"[ERR] {Category}: The probe failed", text, StringComparison.Ordinal);
        Assert.Contains("System.InvalidOperationException: probe went wrong", text, StringComparison.Ordinal);
        Assert.Contains($"{nameof(LogFileTests)}.{nameof(ThrowProbe)}", text, StringComparison.Ordinal);
    }

    // The service manager may start the process anywhere (System32, for a Windows service): a relative path is the
    // application's folder, by a fixed rule.
    [Fact]
    public async Task A_relative_path_is_the_application_folder_not_the_working_directory()
    {
        var relative = Path.Combine(Path.GetFileName(_directory), "relative", "engine-.log");

        await using (var host = Build(relative))
        {
            var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(Category);
            Said(logger, "anchored");
        }

        var written = await ReadAsync(Path.Combine(_directory, "relative"));
        Assert.Contains("The probe says anchored", written, StringComparison.Ordinal);
    }

    // The test process's working directory is its output folder, which is the base directory too, so the rule is checked
    // with a base directory of its own.
    [Theory]
    [InlineData("logs/engine-.log", "engine-.log")]
    [InlineData("engine-.log", "engine-.log")]
    public void A_relative_path_is_anchored_to_the_base_directory_and_an_absolute_one_is_not(string relative, string name)
    {
        var baseDirectory = Path.Combine(Path.GetTempPath(), "base");
        var absolute = Path.Combine(Path.GetTempPath(), "elsewhere", name);

        Assert.Equal(Path.GetFullPath(Path.Combine(baseDirectory, relative)), new LogFileOptions { Path = relative }.FileIn(baseDirectory));
        Assert.Equal(absolute, new LogFileOptions { Path = absolute }.FileIn(baseDirectory));
    }

    [Fact]
    public async Task An_empty_path_writes_no_file()
    {
        await using (var host = Build(string.Empty))
        {
            var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(Category);
            Said(logger, "silent");
        }

        Assert.False(Directory.Exists(_directory));
    }

    // Every provider keeps the Logging filters of its own: the file does not get what the filters keep from the others
    // (the Event Log, the console and OpenTelemetry are the same case).
    [Fact]
    public async Task The_file_and_another_provider_keep_the_logging_filters()
    {
        var recorder = new RecordingLoggerProvider();
        const string Filtered = "Probe.Filtered";

        await using (var host = Build(
            Path.Combine(_directory, "engine-.log"), recorder, ($"Logging:LogLevel:{Filtered}", "Warning")))
        {
            var factory = host.Services.GetRequiredService<ILoggerFactory>();
            var filtered = factory.CreateLogger(Filtered);
            var other = factory.CreateLogger(Category);
            Said(filtered, "below the filter");
            Failed(filtered, new InvalidOperationException("at the filter"));
            Said(other, "unfiltered");
        }

        var text = await ReadAsync(_directory);
        Assert.DoesNotContain("below the filter", text, StringComparison.Ordinal);
        Assert.Contains("The probe failed", text, StringComparison.Ordinal);
        Assert.Contains("unfiltered", text, StringComparison.Ordinal);
        Assert.DoesNotContain(recorder.Entries, entry => entry.Message.Contains("below the filter", StringComparison.Ordinal));
        Assert.Contains(recorder.Entries, entry => entry.Category == Filtered && entry.Level == LogLevel.Error);
        Assert.Contains(recorder.Entries, entry => entry.Message.Contains("unfiltered", StringComparison.Ordinal));
    }
}
