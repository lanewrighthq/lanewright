using System.Diagnostics.CodeAnalysis;
using Engine.Host;

EngineHostBuilder.Build(args).Run();

// Public so that the test project's WebApplicationFactory can name it.
[SuppressMessage(
    "Design",
    "CA1515:Consider making public types internal",
    Justification = "WebApplicationFactory<TEntryPoint> needs the entry point's type to be public.")]
public partial class Program;
