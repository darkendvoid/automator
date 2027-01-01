using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;
using Automator.Integrations.Navigation;
using Xunit;

namespace Automator.Tests;

public class NavigationTests
{
    [Theory]
    [InlineData(1u, true, false, false, null)]
    [InlineData(1u, true, false, true, null)]   // walkable while the rest still builds
    [InlineData(1u, false, true, false, null)]
    [InlineData(1u, false, true, true, 0.5f)]
    [InlineData(1u, false, false, true, 0.5f)]
    [InlineData(2u, true, true, false, 0.5f)]   // still the last zone's mesh
    public void MeshIsReadyOnlyForThisZone(uint meshZone, bool ground, bool flight, bool building, float? expected)
        => Assert.Equal(expected, NavigationRules.MeshProgress(1, (meshZone, ground, flight, false, building, 0.5f)));

    [Fact]
    public void WalkTargetPrefersTheFloorWithinRange()
    {
        var asked = new Vector3();
        var target = NavigationRules.WalkTarget(new(0, 0, 0), 2, (p, _) => { asked = p; return new Vector3(1, 0, 0); },
            (_, _, _) => throw new InvalidOperationException());
        Assert.Equal(new Vector3(1, 0, 0), target);
        Assert.True(asked.Y > 0); // looked up from above, to find a floor over an NPC standing below it
    }

    [Fact]
    public void WalkTargetFallsBackToTheNearestPointThenTheDestination()
    {
        Vector3? far = new Vector3(0, 5, 0);
        Assert.Equal(new Vector3(0, 0, 1), NavigationRules.WalkTarget(default, 2, (_, _) => far, (_, _, _) => new Vector3(0, 0, 1)));
        Assert.Equal(default, NavigationRules.WalkTarget(default, 2, (_, _) => null, (_, _, _) => far));
    }

    private sealed class Routes
    {
        public readonly List<string> Failures = new();
        public readonly List<TaskCompletionSource> Begun = new();
        public TaskCompletionSource? Stopping;
        public readonly OwnRoute Own;

        public Routes() => Own = new OwnRoute(() => (Stopping = new()).Task, start => start(), Failures.Add);

        public void Start() => Own.Start(() =>
        {
            Begun.Add(new());
            return Begun[^1].Task;
        });
    }

    [Fact]
    public void AStartRunsAtOnceAndEndsWithItsRoute()
    {
        var r = new Routes();
        r.Start();
        Assert.Single(r.Begun);
        Assert.True(r.Own.Unfinished);
        r.Begun[0].SetResult();
        Assert.True(SpinFor(() => !r.Own.Unfinished));
        Assert.Null(r.Stopping);
    }

    [Fact]
    public void ASecondStartWaitsForTheFirstToStop()
    {
        var r = new Routes();
        r.Start();
        r.Start();
        Assert.Single(r.Begun);
        Assert.True(r.Own.Unfinished);
        r.Stopping!.SetResult();
        Assert.True(SpinFor(() => r.Begun.Count == 2));
    }

    [Fact]
    public void ADroppedOrReplacedStartNeverBegins()
    {
        var r = new Routes();
        r.Start();
        r.Start();
        r.Own.Drop();
        r.Stopping!.SetResult();
        Assert.True(SpinFor(() => !r.Own.Unfinished));
        Assert.Single(r.Begun);
    }

    [Fact]
    public void AFaultIsReportedAndACancellationIsNot()
    {
        var r = new Routes();
        r.Start();
        r.Begun[0].SetException(new InvalidOperationException("Busy"));
        Assert.True(SpinFor(() => !r.Own.Unfinished));
        r.Start();
        r.Begun[1].SetCanceled();
        Assert.True(SpinFor(() => !r.Own.Unfinished));
        Assert.Equal("Busy", Assert.Single(r.Failures));
    }

    [Fact]
    public void AMissingPluginIsNamedWithItsFeedWhileWaitingForTheMesh()
    {
        Assert.Contains("MappingTheRealm", NavigationRules.MeshWaitText(false, "this zone", -1));
        Assert.Contains(NavigationRules.Feed, NavigationRules.MeshWaitText(false, "this zone", -1));
        Assert.Contains(NavigationRules.Feed, NavigationRules.MeshFailText(false, "this zone"));
        Assert.Equal("Waiting for MappingTheRealm to map this zone", NavigationRules.MeshWaitText(true, "this zone", -1));
    }

    private static bool SpinFor(Func<bool> done) => System.Threading.SpinWait.SpinUntil(done, 2000);
}
