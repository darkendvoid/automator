using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace Automator.Core.GameData;

/// <summary>
/// The game's own Yes / No prompts Automator answers Yes to, read from the Addon sheet so they're in the client's
/// language. Anything else that pops up gets No.
/// </summary>
public sealed class GamePrompts
{
    public GamePrompts(IDataManager data)
    {
        var addon = data.GetExcelSheet<Addon>();
        string Text(uint row, string fallback)
            => addon.GetRowOrDefault(row)?.Text.ExtractText() is { Length: > 0 } t ? t : fallback;

        Logout =
        [
            Text(115, "Log out and return to the title screen?"),
            Text(17531, "Duty registrations are currently pending. Are you sure you wish to cancel registration and log out?"),
        ];
        AbandonNode = Text(12679, "Abandon the gathering node? Doing so will cause the node to dissipate.");
        SellWithMateria = Text(397, "This item has materia attached. Are you certain you wish to sell it?");
        SellAnyway =
        [
            Text(398, "Your spiritbond with this item is 100%. Are you certain you wish to sell it?"),
            Text(399, "This item is unique and untradable. Are you certain you wish to sell it?"),
            Text(4477, "Are you certain you wish to sell this item?"),
        ];
    }

    /// <summary>"/logout": "Log out and return to the title screen?", or with a duty queued.</summary>
    public IReadOnlyList<string> Logout { get; }

    /// <summary>Closing the gathering window mid-node: "Abandon the gathering node?"</summary>
    public string AbandonNode { get; }

    /// <summary>Selling an item with materia melded: answered No, as the materia would be lost.</summary>
    public string SellWithMateria { get; }

    /// <summary>Selling to a vendor: 100% spiritbond, unique and untradable, or a plain "are you certain?".</summary>
    public IReadOnlyList<string> SellAnyway { get; }

    /// <summary>Whether a prompt is one of these texts.</summary>
    public static bool IsOneOf(string prompt, IEnumerable<string> texts) => texts.Any(t => GameUi.SameText(prompt, t));
}
