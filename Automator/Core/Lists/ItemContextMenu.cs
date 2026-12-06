using System;
using System.Linq;
using Automator.Core.Buying;
using Automator.Core.Selling;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Game.Text;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Item = Lumina.Excel.Sheets.Item;

namespace Automator.Core.Lists;

/// <summary>
/// "Add to Sell list" and "Add to Buy list" in the game's right-click menus for items, when Settings turns it on: the
/// inventories (bags, armoury, saddlebags, retainers), chat item links, the crafting and gathering logs, recipe trees,
/// the market board search, and other item lists. The item goes on the list chosen on the Sell or Buy tab.
/// </summary>
/// <remarks>
/// The game only says which item a menu is for in the inventories; elsewhere it's read from the window's agent, and
/// failing that from the item the mouse was over when the menu opened (the game's item tooltip).
/// </remarks>
public sealed unsafe class ItemContextMenu : ISwitchable
{
    /// <summary>The tooltip goes as the menu opens: an item hovered until this long before still counts.</summary>
    private static readonly TimeSpan HoverGrace = TimeSpan.FromMilliseconds(300);

    private const int ListNameShown = 24;

    private readonly Plugin plugin;
    private readonly IContextMenu menu;
    private readonly IGameGui gui;
    private readonly IDataManager data;
    private readonly IChatGui chat;
    private readonly IPluginLog log;

    /// <summary>Menus Automator opens itself (the Sell step's item menus) get no entries and no log line.</summary>
    private static readonly TimeSpan OwnMenuWindow = TimeSpan.FromSeconds(1);
    private static DateTime ownMenuAt = DateTime.MinValue;

    private ulong lastHovered;
    private DateTime hoverEndedAt = DateTime.MinValue;

    public ItemContextMenu(Plugin plugin, IContextMenu menu, IGameGui gui, IDataManager data, IChatGui chat, IPluginLog log)
    {
        this.plugin = plugin;
        this.menu = menu;
        this.gui = gui;
        this.data = data;
        this.chat = chat;
        this.log = log;
    }

    public bool IsEnabled { get; private set; }

    /// <summary>Call just before Automator opens an item menu itself, so it's left as the game made it.</summary>
    public static void OpeningOwnMenu() => ownMenuAt = DateTime.UtcNow;

    public void Enable()
    {
        if (IsEnabled) return;
        menu.OnMenuOpened += OnMenuOpened;
        gui.HoveredItemChanged += OnHoveredItemChanged;
        IsEnabled = true;
    }

    public void Disable()
    {
        if (!IsEnabled) return;
        menu.OnMenuOpened -= OnMenuOpened;
        gui.HoveredItemChanged -= OnHoveredItemChanged;
        IsEnabled = false;
    }

    private void OnHoveredItemChanged(object? sender, ulong item)
    {
        if (item != 0) lastHovered = item;
        else hoverEndedAt = DateTime.UtcNow;
    }

    private void OnMenuOpened(IMenuOpenedArgs args)
    {
        if (!plugin.Configuration.ItemContextMenu) return;
        if (DateTime.UtcNow - ownMenuAt < OwnMenuWindow) return;
        try
        {
            var (raw, source) = ItemFor(args);
            var id = BaseItem(raw);
            DebugLog.Write("Right-click menu ({Type}) from {Addon}: item {Raw} → {Item}, read from {Source}",
                args.MenuType, args.AddonName ?? "?", raw, id, source);
            if (id == 0 || !data.GetExcelSheet<Item>().TryGetRow(id, out var item) || item.Name.IsEmpty) return;
            var name = item.Name.ExtractText();

            var marketable = item.ItemSearchCategory.RowId != 0;
            if (item.PriceLow > 0 || marketable)
            {
                var sell = plugin.SellLists.Active;
                var onIt = sell.Items.Any(e => e.ItemId == id);
                args.AddMenuItem(Entry(onIt ? $"On Sell list \"{Short(sell.Name)}\"" : $"Add to Sell list \"{Short(sell.Name)}\"", !onIt,
                    () => AddToSell(id, name, npc: item.PriceLow > 0)));
            }

            if (plugin.Vendors.IsReady && plugin.Vendors.Get(id) is { } buyable)
            {
                var buy = plugin.BuyLists.Active;
                var onIt = buy.Items.Any(e => e.ItemId == id);
                args.AddMenuItem(Entry(onIt ? $"On Buy list \"{Short(buy.Name)}\"" : $"Add to Buy list \"{Short(buy.Name)}\"", !onIt,
                    () => AddToBuy(id, name, buyable)));
            }
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Adding Automator's entries to a right-click menu ({Addon}) failed", args.AddonName ?? "?");
        }
    }

    /// <summary>The item the menu is for, as the game numbers it (HQ and collectables offset), and where it came from.</summary>
    private (ulong Item, string Source) ItemFor(IMenuOpenedArgs args)
    {
        if (args.MenuType == ContextMenuType.Inventory)
            return args.Target is MenuTargetInventory { TargetItem: { } slot }
                ? ((ulong)slot.ItemId, "the inventory slot")
                : (0UL, "an empty inventory slot");

        // A menu for a character (a name in chat, the party list) is about them, not an item, whatever a window last right-clicked.
        if (args.Target is MenuTargetDefault target && (target.TargetContentId != 0 || !string.IsNullOrEmpty(target.TargetName)))
            return (0, "a character");

        var addon = args.AddonName ?? "";
        var fromAgent = addon switch
        {
            _ when addon.StartsWith("ChatLog", StringComparison.Ordinal) => ChatLink(),
            "RecipeNote" => RecipeLog(),
            "RecipeTree" or "RecipeMaterialList" or "RecipeProductList" => RecipeItem(),
            "GatheringNote" => GatheringLog(),
            "ItemSearch" => MarketSearchItem(),
            "ItemSearchResult" => MarketResultItem(),
            "ContentsInfoDetail" => TimersItem(),
            "DailyQuestSupply" => SupplyItem(),
            _ => 0u,
        };
        if (fromAgent != 0) return (fromAgent, $"the {addon} window");

        var hovered = gui.HoveredItem;
        if (hovered != 0) return (hovered, "the hovered item");
        if (lastHovered != 0 && DateTime.UtcNow - hoverEndedAt <= HoverGrace) return (lastHovered, "the item hovered just before");
        return (0, "nothing (no item found for this window)");
    }

    private static uint ChatLink()
    {
        var a = AgentChatLog.Instance();
        return a == null ? 0 : a->ContextItemId;
    }

    private static uint RecipeLog()
    {
        var a = AgentRecipeNote.Instance();
        return a == null ? 0 : a->ContextMenuResultItemId;
    }

    private static uint RecipeItem()
    {
        var a = AgentRecipeItemContext.Instance();
        return a == null ? 0 : a->ResultItemId;
    }

    private static uint GatheringLog()
    {
        var a = AgentGatheringNote.Instance();
        return a == null ? 0 : a->ContextMenuItemId;
    }

    private static uint MarketResultItem()
    {
        var a = AgentItemSearch.Instance();
        return a == null ? 0 : a->ResultItemId;
    }

    private static uint TimersItem()
    {
        var a = AgentContentsTimer.Instance();
        return a == null ? 0 : a->ContextMenuItemId;
    }

    private static uint SupplyItem()
    {
        var a = AgentDailyQuestSupply.Instance();
        return a == null ? 0 : a->ContextMenuItemId;
    }

    /// <summary>The market board's search list: the row right-clicked.</summary>
    private static uint MarketSearchItem()
    {
        var agent = AgentItemSearch.Instance();
        if (agent == null) return 0;
        var index = agent->ContextItemIndex;
        var ids = agent->ListingPageItemIds;
        return index < agent->ListingPageItemCount && index < ids.Length ? ids[index] : 0;
    }

    /// <summary>The plain item: HQ and collectable ids mapped back; event items (key items) left out, as they can't be bought or sold.</summary>
    private static uint BaseItem(ulong raw)
    {
        if (raw is 0 or >= 2_000_000) return 0;
        var id = (uint)raw;
        if (id >= 1_000_000) return id - 1_000_000;
        if (id >= 500_000) return id - 500_000;
        return id;
    }

    private static MenuItem Entry(string text, bool enabled, Action onClick) => new()
    {
        Name = text,
        Prefix = SeIconChar.BoxedLetterA,
        PrefixColor = IMenuItem.DalamudDefaultPrefixColor,
        IsEnabled = enabled,
        OnClicked = _ => onClick(),
    };

    private void AddToSell(uint id, string name, bool npc)
    {
        try
        {
            // The list in use when clicked: the menu can stay open while the Sell tab changes it.
            var list = plugin.SellLists.Active;
            if (list.Items.Any(e => e.ItemId == id))
            {
                Say($"{name} is already on the Sell list \"{list.Name}\".");
                return;
            }
            var entry = new SellEntry { ItemId = id, ItemName = name, Target = npc ? SellTarget.Npc : SellTarget.Market };
            list.Items.Add(entry);
            plugin.SaveConfig();
            var how = npc ? "sold to an NPC vendor" : "listed on the market board (it has no vendor price), 1 at 1,000 gil";
            Say($"Added {name} to the Sell list \"{list.Name}\": {how}. Change it on the Sell tab.");
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Adding {Item} to the Sell list failed", id);
        }
    }

    private void AddToBuy(uint id, string name, BuyableItem buyable)
    {
        try
        {
            var list = plugin.BuyLists.Active;
            if (list.Items.Any(e => e.ItemId == id))
            {
                Say($"{name} is already on the Buy list \"{list.Name}\".");
                return;
            }
            // As the Buy tab's picker does: NPCs first when any sells it, otherwise the market board.
            var market = buyable is { FromNpc: false, Marketable: true };
            var entry = new BuyEntry { ItemId = id, ItemName = name, Vendor = market ? BuyEntry.MarketVendor : BuyEntry.AutoVendor };
            list.Items.Add(entry);
            plugin.SaveConfig();
            Say($"Added {name} to the Buy list \"{list.Name}\": topped up to {entry.Amount} from {(market ? "the market board" : "an NPC vendor")}. Change it on the Buy tab.");
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Adding {Item} to the Buy list failed", id);
        }
    }

    private void Say(string message)
    {
        chat.Print(message, "Automator");
        plugin.Controller.Activity.Add(LogLevel.Info, message);
    }

    private static string Short(string name) => name.Length <= ListNameShown ? name : name[..(ListNameShown - 1)] + "…";
}
