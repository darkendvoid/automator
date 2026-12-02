namespace Automator.Core.Market;

/// <summary>
/// The cities Buy uses the market board in: the three where Lifestream changes worlds (at the main aetheryte),
/// so cross-world trips arrive right there.
/// </summary>
public enum MarketCity { Limsa, Gridania, Uldah }

public static class MarketCities
{
    /// <summary>The main aetheryte (Aetheryte sheet row), also Lifestream's world-change gateway number.</summary>
    public static uint Aetheryte(MarketCity c) => c switch
    {
        MarketCity.Gridania => 2,
        MarketCity.Uldah => 9,
        _ => 8,
    };

    /// <summary>The zone the market boards are in.</summary>
    public static uint BoardZone(MarketCity c) => c switch
    {
        MarketCity.Gridania => 133, // Old Gridania
        MarketCity.Uldah => 131,    // Ul'dah - Steps of Thal
        _ => 129,                   // Limsa Lominsa Lower Decks
    };

    public static string Name(MarketCity c) => c switch
    {
        MarketCity.Gridania => "Gridania (Old Gridania)",
        MarketCity.Uldah => "Ul'dah (Steps of Thal)",
        _ => "Limsa Lominsa (Lower Decks)",
    };
}
