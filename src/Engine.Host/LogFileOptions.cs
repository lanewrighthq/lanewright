using Engine.Runtime;

namespace Engine.Host;

/// <summary>The daily rolling log file of the host (Q9). An empty <see cref="Path"/> means no file.</summary>
internal sealed class LogFileOptions
{
    public const string Section = "LogFile";

    /// <summary>
    /// The file, with the date added before its extension (<c>engine-20261202.log</c>). A relative path is relative to the
    /// application's folder, not to the working directory a service manager may have chosen; empty switches the file off.
    /// </summary>
    public string? Path { get; set; } = "logs/engine-.log";

    /// <summary>How many files are kept: the newest ones, one a day.</summary>
    public int RetainedFileCountLimit { get; set; } = 31;

    /// <summary>The size a file rolls on at, in bytes (it continues in a numbered file, it is never cut off).</summary>
    public long FileSizeLimitBytes { get; set; } = 104_857_600;

    /// <summary>
    /// <see cref="Path"/> as the file the sink writes: a relative path is anchored to <paramref name="baseDirectory"/>,
    /// whatever the working directory is, and an absolute one is used as it is.
    /// </summary>
    internal string FileIn(string baseDirectory) => System.IO.Path.GetFullPath(Path ?? string.Empty, baseDirectory);

    /// <summary>These options, if every one is in range.</summary>
    /// <exception cref="ArgumentException">An option is out of range; the message names it.</exception>
    internal LogFileOptions Validated()
    {
        const string owner = "log file";
        OptionChecks.Require(RetainedFileCountLimit >= 1, owner, $"RetainedFileCountLimit ({RetainedFileCountLimit}) must be at least 1.");
        OptionChecks.Require(FileSizeLimitBytes >= 1, owner, $"FileSizeLimitBytes ({FileSizeLimitBytes}) must be at least 1.");
        return this;
    }
}
