namespace Engine.Integration.Tests.Infrastructure;

/// <summary>Process bodies, to be wrapped with <c>BpmnXml.Wrap</c>.</summary>
public static class Processes
{
    public const string StraightThrough =
        """<startEvent id="s"/><sequenceFlow id="f" sourceRef="s" targetRef="e"/><endEvent id="e"/>""";

    public const string UserTask = """
        <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="t"/>
        <userTask id="t" ext:assignee="${initiator}" ext:candidateGroups="hr,it" ext:formKey="leave-form"/>
        <sequenceFlow id="f2" sourceRef="t" targetRef="e"/><endEvent id="e"/>
        """;

    /// <summary>s → the user task <c>t</c>, which no one is assigned to (candidates <c>hr</c>) → e.</summary>
    public const string GroupTask = """
        <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="t"/>
        <userTask id="t" ext:candidateGroups="hr" ext:formKey="review-form"/>
        <sequenceFlow id="f2" sourceRef="t" targetRef="e"/><endEvent id="e"/>
        """;

    public const string TwoTasks = """
        <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="t1"/><userTask id="t1"/>
        <sequenceFlow id="f2" sourceRef="t1" targetRef="t2"/><userTask id="t2"/>
        <sequenceFlow id="f3" sourceRef="t2" targetRef="e"/><endEvent id="e"/>
        """;

    public const string Timer = """
        <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="wait"/>
        <intermediateCatchEvent id="wait"><timerEventDefinition><timeDuration>PT5M</timeDuration></timerEventDefinition></intermediateCatchEvent>
        <sequenceFlow id="f2" sourceRef="wait" targetRef="e"/><endEvent id="e"/>
        """;

    public const string TwoBranches = """
        <startEvent id="s"/><sequenceFlow id="f0" sourceRef="s" targetRef="fork"/><parallelGateway id="fork"/>
        <sequenceFlow id="fa" sourceRef="fork" targetRef="a"/><userTask id="a"/><sequenceFlow id="fa2" sourceRef="a" targetRef="a2"/><userTask id="a2"/>
        <sequenceFlow id="fa3" sourceRef="a2" targetRef="ea"/><endEvent id="ea"/>
        <sequenceFlow id="fb" sourceRef="fork" targetRef="b"/><userTask id="b"/><sequenceFlow id="fb2" sourceRef="b" targetRef="b2"/><userTask id="b2"/>
        <sequenceFlow id="fb3" sourceRef="b2" targetRef="eb"/><endEvent id="eb"/>
        """;

    public const string NoMatch = """
        <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="x"/><exclusiveGateway id="x"/>
        <sequenceFlow id="f2" sourceRef="x" targetRef="high"><conditionExpression>${amount > 1000}</conditionExpression></sequenceFlow>
        <userTask id="high"/><sequenceFlow id="f3" sourceRef="high" targetRef="e"/><endEvent id="e"/>
        """;

    public const string BoundaryTask = """
        <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="t"/><userTask id="t"/>
        <boundaryEvent id="b" attachedToRef="t"><timerEventDefinition><timeDuration>PT1H</timeDuration></timerEventDefinition></boundaryEvent>
        <sequenceFlow id="f2" sourceRef="t" targetRef="e"/><endEvent id="e"/>
        <sequenceFlow id="f3" sourceRef="b" targetRef="escalate"/><userTask id="escalate"/>
        <sequenceFlow id="f4" sourceRef="escalate" targetRef="e2"/><endEvent id="e2"/>
        """;

    /// <summary>s → the service task <c>svc</c> → the user task <c>after</c> → e.</summary>
    public static string ServiceThenTask(int retries = 3, string type = "send-email") => $"""
        <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="svc"/>
        <serviceTask id="svc" ext:type="{type}" ext:retries="{retries}"/>
        <sequenceFlow id="f2" sourceRef="svc" targetRef="after"/><userTask id="after"/>
        <sequenceFlow id="f3" sourceRef="after" targetRef="e"/><endEvent id="e"/>
        """;

    /// <summary>s → fork → the user tasks <c>a1 … aN</c> → join → the user task <c>after</c> → e.</summary>
    public static string Parallel(int branches) => $"""
        <startEvent id="s"/><sequenceFlow id="f0" sourceRef="s" targetRef="fork"/><parallelGateway id="fork"/>
        <parallelGateway id="join"/><sequenceFlow id="fj" sourceRef="join" targetRef="after"/><userTask id="after"/>
        <sequenceFlow id="fe" sourceRef="after" targetRef="e"/><endEvent id="e"/>
        """ + string.Concat(Enumerable.Range(1, branches).Select(i => $"""
        <sequenceFlow id="fork_a{i}" sourceRef="fork" targetRef="a{i}"/><userTask id="a{i}"/>
        <sequenceFlow id="a{i}_join" sourceRef="a{i}" targetRef="join"/>
        """));

    /// <summary>A process only a timer starts: <c>ts</c> → the user task <c>t</c> → e.</summary>
    /// <param name="timerXml">The content of the timer definition, such as a <c>timeCycle</c> element.</param>
    public static string TimerStart(string timerXml) => $"""
        <startEvent id="ts"><timerEventDefinition>{timerXml}</timerEventDefinition></startEvent>
        <sequenceFlow id="f1" sourceRef="ts" targetRef="t"/><userTask id="t"/>
        <sequenceFlow id="f2" sourceRef="t" targetRef="e"/><endEvent id="e"/>
        """;
}
