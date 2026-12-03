using System;
using System.Collections.Generic;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Automator.Core.Buying;

public enum ScripSearchState { Searching, Found, NotFound }

/// <summary>
/// Finds an item in a scrip exchange window as this character sees it. The window only lists the categories and
/// shops the character has unlocked, so positions from the game data can be off: the category and shop are found
/// by name, and when the item isn't there every shop of that category, then of the others, is looked through.
/// Where it was found is remembered for the session. One instance per item; call <see cref="Tick"/> when due.
/// </summary>
public sealed unsafe class ScripSearch
{
    private const int SelectWait = 700;
    private const int CheckWait = 400;
    private const int Checks = 3;

    private static readonly Dictionary<(uint Shop, uint Item), (string Category, string List)> Known = new();

    private enum Step { Category, List, Check, ScanCategory, ScanLists, ScanNextList }

    private readonly uint shop;
    private readonly uint item;
    private readonly string categoryName;
    private readonly string listName;
    private readonly int dataPage;

    private Step step = Step.Category;
    private int category = -1;
    private int list = -1;
    private int checks;
    private bool scanning;
    private readonly List<int> scanOrder = new();
    private int scanAt = -1;
    private int listCount;
    private int listAt;
    private readonly HashSet<(int, int)> looked = new();

    /// <summary>Lists that trade the item for a different scrip: found there, it's passed over.</summary>
    private readonly IReadOnlySet<string> avoid;

    public ScripSearch(uint shop, uint item, ScripRoute route, IReadOnlySet<string> avoid)
    {
        this.avoid = avoid;
        this.shop = shop;
        this.item = item;
        (categoryName, listName) = Known.TryGetValue((shop, item), out var known) ? known : (route.CategoryName, route.ListName);
        dataPage = route.Page;
    }

    /// <summary>Where it's looking, for the status line.</summary>
    public string Where { get; private set; } = "";

    /// <summary>One move. Found: <paramref name="row"/> is the item's row. Searching: call again after <paramref name="waitMs"/>.</summary>
    public ScripSearchState Tick(AtkUnitBase* addon, out int row, out int waitMs)
    {
        row = -1;
        waitMs = 0;
        var categories = ShopScreens.ScripCategories(addon);
        switch (step)
        {
            case Step.Category:
            {
                category = IndexOf(categories, categoryName, 0);
                if (category < 0 && dataPage < categories.Count) category = dataPage;
                if (category < 0) return StartScan(out waitMs);
                Where = categories[category];
                ShopScreens.ScripPage(addon, category);
                step = Step.List;
                waitMs = SelectWait;
                return ScripSearchState.Searching;
            }
            case Step.List:
            {
                list = IndexOf(ShopScreens.ScripLists(addon), listName, 1);
                if (list < 0) return StartScan(out waitMs);
                return SelectList(addon, list, out waitMs);
            }
            case Step.Check:
            {
                row = ShopScreens.ScripRows(addon).IndexOf(item);
                var shown = ShopScreens.ScripLists(addon);
                if (row >= 0 && list >= 0 && list < shown.Count && avoid.Contains(shown[list]))
                {
                    // Here for a different scrip: keep looking.
                    row = -1;
                    checks = Checks;
                }
                if (row >= 0)
                {
                    var lists = shown;
                    if (category >= 0 && category < categories.Count && list > 0 && list < lists.Count)
                        Known[(shop, item)] = (categories[category], lists[list]);
                    return ScripSearchState.Found;
                }
                if (++checks < Checks)
                {
                    waitMs = CheckWait;
                    return ScripSearchState.Searching;
                }
                if (!scanning) return StartScan(out waitMs);
                step = Step.ScanNextList;
                return ScripSearchState.Searching;
            }
            case Step.ScanCategory:
            {
                if (++scanAt >= scanOrder.Count) return ScripSearchState.NotFound;
                category = scanOrder[scanAt];
                if (category >= categories.Count) return ScripSearchState.Searching;
                Where = categories[category];
                ShopScreens.ScripPage(addon, category);
                step = Step.ScanLists;
                waitMs = SelectWait;
                return ScripSearchState.Searching;
            }
            case Step.ScanLists:
            {
                listCount = ShopScreens.ScripLists(addon).Count;
                listAt = 0;
                step = Step.ScanNextList;
                return ScripSearchState.Searching;
            }
            default: // ScanNextList
            {
                while (++listAt < listCount && looked.Contains((category, listAt))) { }
                if (listAt >= listCount)
                {
                    step = Step.ScanCategory;
                    return ScripSearchState.Searching;
                }
                return SelectList(addon, listAt, out waitMs);
            }
        }
    }

    private ScripSearchState SelectList(AtkUnitBase* addon, int index, out int waitMs)
    {
        list = index;
        looked.Add((category, index));
        var lists = ShopScreens.ScripLists(addon);
        if (index < lists.Count) Where = lists[index];
        ShopScreens.ScripSubPage(addon, index);
        checks = 0;
        step = Step.Check;
        waitMs = SelectWait;
        return ScripSearchState.Searching;
    }

    /// <summary>Not where expected: look through the current category's shops first, then every other category.</summary>
    private ScripSearchState StartScan(out int waitMs)
    {
        waitMs = 0;
        scanning = true;
        scanOrder.Clear();
        if (category >= 0) scanOrder.Add(category);
        for (var i = 0; i < 32; i++)
            if (i != category) scanOrder.Add(i);
        scanAt = -1;
        step = Step.ScanCategory;
        return ScripSearchState.Searching;
    }

    private static int IndexOf(List<string> names, string name, int from)
    {
        if (name.Length == 0) return -1;
        for (var i = from; i < names.Count; i++)
            if (string.Equals(names[i], name, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }
}
