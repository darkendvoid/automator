using System.Numerics;
using Automator.Core.GameData;
using Xunit;

namespace Automator.Tests;

public class SpotRangeTests
{
    [Theory]
    [InlineData(0f, 0f, 0f, true)]
    [InlineData(3.5f, 0f, 0f, true)]
    [InlineData(0f, -8f, 0f, true)]
    [InlineData(5f, 0f, 0f, false)]
    [InlineData(0f, 0f, 5f, false)]
    [InlineData(0f, 15f, 0f, false)]
    public void ToleratesDriftAndTheDropOffAMount(float x, float y, float z, bool there)
    {
        var spot = new Vector3(100f, 20f, -50f);
        Assert.Equal(there, SpotRange.IsAt(spot + new Vector3(x, y, z), spot, 3f));
    }
}
