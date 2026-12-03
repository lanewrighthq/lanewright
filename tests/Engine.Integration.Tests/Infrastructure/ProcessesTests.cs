namespace Engine.Integration.Tests.Infrastructure;

public class ProcessesTests
{
    public static TheoryData<string> Bodies() => new(
        Processes.StraightThrough,
        Processes.UserTask,
        Processes.GroupTask,
        Processes.TwoTasks,
        Processes.Timer,
        Processes.TwoBranches,
        Processes.NoMatch,
        Processes.BoundaryTask,
        Processes.ServiceThenTask(),
        Processes.ServiceThenTask(retries: 1, type: "other"),
        Processes.Parallel(2),
        Processes.Parallel(10),
        Processes.TimerStart("<timeCycle>R/PT1H</timeCycle>"));

    // So that a mistake in a body shows here and not as a puzzle in a test that uses it.
    [Theory]
    [MemberData(nameof(Bodies), DisableDiscoveryEnumeration = true)]
    public void Every_body_is_a_valid_process(string body) => Assert.NotNull(CoreRun.Parse(body).Definition);
}
