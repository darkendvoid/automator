using System;
using System.Linq;
using System.Text.RegularExpressions;
using Dalamud.Plugin.Services;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using Lumina.Text.ReadOnly;

namespace Automator.Core.Workshop;

/// <summary>
/// The fabrication station's menu entries and prompts, read from the game data in the client's language so they
/// work on any client. Placeholders (item names, numbers) become "(.*)".
/// </summary>
public sealed class WorkshopStrings
{
    /// <summary>Dialogue sheet of the fabrication station (the Lua script CmnDefCompanyManufactory).</summary>
    private const string StationSheet = "custom/001/CmnDefCompanyManufactory_00150";

    /// <summary>LogMessage row of "Unable to execute command while project is being progressed."</summary>
    public const uint ProjectBusyLogMessage = 4178;

    public WorkshopStrings(IDataManager data, IPluginLog log)
    {
        var sheet = data.GetExcelSheet<RawRow>(name: StationSheet)
                    ?? throw new InvalidOperationException($"Sheet {StationSheet} not found");

        Regex Station(string key)
        {
            var fullKey = "TEXT_CMNDEFCOMPANYMANUFACTORY_00150_" + key;
            foreach (var row in sheet)
            {
                if (row.ReadStringColumn(0).ExtractText() == fullKey)
                    return ToRegex(row.ReadStringColumn(1), fullKey, log);
            }
            throw new InvalidOperationException($"{fullKey} not found in {StationSheet}");
        }

        Regex AddonText(uint rowId) => ToRegex(data.GetExcelSheet<Addon>().GetRow(rowId).Text, $"Addon#{rowId}", log);

        MenuContribute = Station("MENU_CC_SUPPLY");
        MenuAdvancePhase = Station("MENU_CC_PROGRESS");
        MenuCompleteConstruction = Station("MENU_CC_LAST_PROGRESS");
        MenuCollect = Station("MENU_CC_GET_ITEM");
        MenuCraftingLog = Station("MENU_CC_NOTE");
        MenuDiscontinue = Station("MENU_CC_BREAK");
        MenuNothing = Station("MENU_EXIT");
        ConfirmCollect = Station("FINISH_CONF");
        ConfirmDiscontinue = Station("SUBMENU_CC_BREAK_ALL_CONF");
        ConfirmHighQuality = AddonText(102434);
        ConfirmContribute = AddonText(6652);
        ConfirmCraft = AddonText(6701);
        ProjectBusy = ToRegex(data.GetExcelSheet<LogMessage>().GetRow(ProjectBusyLogMessage).Text,
                              $"LogMessage#{ProjectBusyLogMessage}", log);
    }

    /// <summary>"Contribute materials. (Quality: n/100)"</summary>
    public Regex MenuContribute { get; }

    /// <summary>"Advance to the next phase of production. (Quality: n/100)"</summary>
    public Regex MenuAdvancePhase { get; }

    /// <summary>"Complete the construction of &lt;item&gt;. (Quality: n/100)"</summary>
    public Regex MenuCompleteConstruction { get; }

    /// <summary>"Collect finished product."</summary>
    public Regex MenuCollect { get; }

    /// <summary>"View company crafting log."</summary>
    public Regex MenuCraftingLog { get; }

    /// <summary>"Discontinue project." Never picked: <see cref="Automator.Core.Sequencing.Run.WorkshopStationRun"/> refuses it.</summary>
    public Regex MenuDiscontinue { get; }

    /// <summary>"Nothing." Closes the menu.</summary>
    public Regex MenuNothing { get; }

    /// <summary>"Retrieve &lt;item&gt; from the company workshop?"</summary>
    public Regex ConfirmCollect { get; }

    /// <summary>"Are you certain you wish to discontinue the construction of &lt;item&gt;?" Always answered No.</summary>
    public Regex ConfirmDiscontinue { get; }

    /// <summary>"Do you really want to trade a high-quality item?"</summary>
    public Regex ConfirmHighQuality { get; }

    /// <summary>"Contribute &lt;n&gt; &lt;items&gt; to the company project?"</summary>
    public Regex ConfirmContribute { get; }

    /// <summary>"Craft &lt;item&gt;?", asked after picking a project in the company crafting log.</summary>
    public Regex ConfirmCraft { get; }

    /// <summary>"Unable to execute command while project is being progressed."</summary>
    public Regex ProjectBusy { get; }

    /// <summary>Whether a station menu is one of the station's own (it offers one of its entries).</summary>
    public bool IsStationMenu(System.Collections.Generic.IReadOnlyList<string> entries)
        => entries.Any(e => MenuContribute.IsMatch(e) || MenuAdvancePhase.IsMatch(e) || MenuCompleteConstruction.IsMatch(e)
                            || MenuCollect.IsMatch(e) || MenuCraftingLog.IsMatch(e) || MenuDiscontinue.IsMatch(e));

    private static Regex ToRegex(ReadOnlySeString text, string name, IPluginLog log)
    {
        var pattern = "^" + string.Concat(text.Select(p => p.Type == ReadOnlySePayloadType.Text
                                                                ? Regex.Escape(p.ToString())
                                                                : "(.*)"));
        log.Debug($"{name} => /{pattern}/");
        return new Regex(pattern, RegexOptions.Singleline | RegexOptions.CultureInvariant);
    }

    /// <summary>Displayed text with line breaks removed, the form the regexes are matched against.</summary>
    public static string Normalize(string s) => s.Replace("\r", "", StringComparison.Ordinal)
                                                 .Replace("\n", "", StringComparison.Ordinal);
}
