using Engine.LoadTests.Resources;

namespace Engine.LoadTests.Processes;

/// <summary>The two processes of the load test and every id and variable name they use: the seeder, the workload and the tests name them here.</summary>
internal static class LoadProcesses
{
    public const string MainKey = "load-main";
    public const string ParallelKey = "load-parallel";

    public const string Review = "review";
    public const string Approve = "approve";
    public const string Notify = "notify";
    public const string Wait = "wait";
    public const string Sla = "sla";

    /// <summary>The <c>ext:type</c> of the service tasks, which the load host's handler serves.</summary>
    public const string HandlerType = "load-service";

    public static string MainXml => EmbeddedFiles.ReadText(MainKey + ".bpmn");

    public static string ParallelXml => EmbeddedFiles.ReadText(ParallelKey + ".bpmn");

    /// <summary>The variable names the processes read.</summary>
    public static class Variables
    {
        public const string Owner = "owner";
        public const string Group = "group";
        public const string Route = "route";
        public const string SkipReview = "skipReview";
        public const string TimerDelay = "wait";
        public const string Payload = "payload";

        /// <summary>When a completion was sent (Unix milliseconds): the handler's lane delay is measured from it (J8).</summary>
        public const string DueMs = "dueMs";

        public const string Reviewed = "reviewed";
        public const string Touched = "touched";
    }

    /// <summary>The values of <see cref="Variables.Route"/>: what an instance does between <c>review</c> and <c>approve</c>.</summary>
    public static class Routes
    {
        public const string Service = "service";
        public const string Timer = "timer";
        public const string Direct = "direct";
    }
}
