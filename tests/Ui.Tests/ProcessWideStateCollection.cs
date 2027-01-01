using Xunit;

namespace CircuitRF.Ui.Tests;

/// <summary>
/// Test classes that reset, or depend on, state the whole process shares and that many other classes touch: the external device
/// workers (<c>ExternalDeviceRegistry.ResetResolved</c> ends a worker another test is evaluating on), the phased-array solve
/// counters and cache, and <c>Console.Out</c> with the command line's JSON switch.
///
/// <para>Each of these failed in a full run and passed by itself. They run alone for the reason
/// <see cref="Em3dProcessCountersCollection"/> gives: the readers can be listed, the writers cannot. About 21 s together.</para>
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessWideStateCollection
{
    public const string Name = "Process-wide state";
}
