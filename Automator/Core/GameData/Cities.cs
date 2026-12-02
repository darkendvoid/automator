using System.Linq;

namespace Automator.Core.GameData;

/// <summary>
/// The major cities, for their market boards and summoning bells. The numbers are kept as they are (saved
/// settings hold them): Limsa, Gridania and Ul'dah were the first three.
/// </summary>
public enum City { Limsa, Gridania, Uldah, Ishgard, Kugane, Crystarium, OldSharlayan, RadzAtHan, Tuliyollal, SolutionNine }

public static class Cities
{
    public static readonly City[] All =
    [
        City.Limsa, City.Gridania, City.Uldah, City.Ishgard, City.Kugane, City.Crystarium, City.OldSharlayan,
        City.RadzAtHan, City.Tuliyollal, City.SolutionNine,
    ];

    /// <summary>The cities with a market board in their layout (Radz-at-Han's and Solution Nine's aren't there).</summary>
    public static readonly City[] WithBoards = All.Where(HasBoard).ToArray();

    /// <summary>The zone holding the city's market boards and summoning bells.</summary>
    public static uint Zone(City c) => c switch
    {
        City.Gridania => 133,     // Old Gridania
        City.Uldah => 131,        // Ul'dah - Steps of Thal
        City.Ishgard => 419,      // The Pillars (the Jeweled Crozier)
        City.Kugane => 628,
        City.Crystarium => 819,
        City.OldSharlayan => 962,
        City.RadzAtHan => 963,
        City.Tuliyollal => 1185,
        City.SolutionNine => 1186,
        _ => 129,                 // Limsa Lominsa Lower Decks
    };

    public static bool HasBoard(City c) => c is not (City.RadzAtHan or City.SolutionNine);

    /// <summary>
    /// Where Lifestream changes worlds for this city's board: the city-state's own aetheryte (Aetheryte row), or
    /// null for the others, where Lifestream uses its own gateway and the trip to the board follows.
    /// </summary>
    public static uint? Gateway(City c) => c switch
    {
        City.Limsa => 8,
        City.Gridania => 2,
        City.Uldah => 9,
        _ => null,
    };

    public static string Name(City c) => c switch
    {
        City.Gridania => "Gridania (Old Gridania)",
        City.Uldah => "Ul'dah (Steps of Thal)",
        City.Ishgard => "Ishgard (The Pillars)",
        City.Kugane => "Kugane",
        City.Crystarium => "The Crystarium",
        City.OldSharlayan => "Old Sharlayan",
        City.RadzAtHan => "Radz-at-Han",
        City.Tuliyollal => "Tuliyollal",
        City.SolutionNine => "Solution Nine",
        _ => "Limsa Lominsa (Lower Decks)",
    };
}
