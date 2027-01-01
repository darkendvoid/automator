using System;
using System.Threading.Tasks;

namespace Automator.Integrations.Navigation;

/// <summary>
/// The one MappingTheRealm route that's ours. A route there is a task, and a second one started while the first is
/// still going fails as busy, so a new one waits for the old one to stop. Call from the game thread only.
/// </summary>
/// <param name="stop">Stops our routes; done once they have ended.</param>
/// <param name="onGameThread">Runs a start on the game thread (at once when already on it).</param>
/// <param name="failed">Told why a route failed. Cancelling one isn't a failure.</param>
public sealed class OwnRoute(Func<Task> stop, Func<Func<Task>, Task> onGameThread, Action<string> failed)
{
    private Task? task;
    private volatile int latest;

    /// <summary>A start is waiting its turn, or the route hasn't ended.</summary>
    public bool Unfinished => task is { IsCompleted: false };

    /// <summary>Starts a route in place of whatever we started before.</summary>
    public void Start(Func<Task> begin)
    {
        var replacing = Unfinished;
        var mine = ++latest;
        task = Run(mine, replacing, begin);
    }

    /// <summary>A start still waiting its turn never happens.</summary>
    public void Drop() => latest++;

    private async Task Run(int mine, bool replacing, Func<Task> begin)
    {
        try
        {
            if (replacing) await stop().ConfigureAwait(false);
            await onGameThread(() =>
            {
                if (mine != latest) return Task.CompletedTask;
                return begin();
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            failed(ex.GetBaseException().Message);
        }
    }
}
