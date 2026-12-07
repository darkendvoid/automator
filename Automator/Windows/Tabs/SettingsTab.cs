using Automator.Core.Buying;
using System.Linq;
using Automator.Core.GameData;
using System;
using Automator.Core.Market;
using Automator.Core.Sequencing.Run;
using Automator.Integrations.Lifestream;
using Automator.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace Automator.Windows.Tabs;

public sealed class SettingsTab : ITab
{
    private readonly Plugin plugin;

    public SettingsTab(Plugin plugin) => this.plugin = plugin;

    public string Title => "Settings";

    public void Draw()
    {
        Layout.Panes("settings",
            new Pane("General", DrawGeneral, 260f),
            new Pane("Retainers", DrawRetainers, 300f),
            new Pane("Market board", DrawMarket, 300f));
    }

    private void DrawMarket()
    {
        var cfg = plugin.Configuration;
        var scale = ImGuiHelpers.GlobalScale;
        ImGui.PushTextWrapPos(0);
        ImGui.TextDisabled("For Buy rows whose vendor is the market board.");
        ImGui.PopTextWrapPos();
        ImGui.Spacing();

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Market board in");
        Widgets.HelpMarker(
            "The city whose market board Buy uses. It teleports to the attuned aetheryte or aethernet shard nearest a " +
            "market board there and walks to it.\n" +
            "Cross-world, Limsa Lominsa, Gridania and Ul'dah change worlds at their own aetheryte, right by the boards; " +
            "from the other cities Lifestream changes worlds at its usual gateway, then Buy travels to the city.");
        ImGui.SetNextItemWidth(Math.Min(240f * scale, ImGui.GetContentRegionAvail().X));
        using (var combo = ImRaii.Combo("##marketCity", Cities.Name(cfg.MarketCity)))
        {
            if (combo)
            {
                foreach (var c in Cities.WithBoards)
                {
                    if (!ImGui.Selectable(Cities.Name(c), cfg.MarketCity == c)) continue;
                    cfg.MarketCity = c;
                    plugin.SaveConfig();
                }
            }
        }

        ImGui.Spacing();
        var cross = cfg.MarketCrossWorld ? 1 : 0;
        if (ImGui.RadioButton("Home world only", ref cross, 0) | ImGui.RadioButton("Cheapest world in my data center", ref cross, 1))
        {
            cfg.MarketCrossWorld = cross == 1;
            plugin.SaveConfig();
        }
        Widgets.HelpMarker(
            "Home world: buys on the home world's market board.\n" +
            "Cheapest world: first looks up every market row's listings across the data center on Universalis, and plans which " +
            "world to buy each item on (all of an item on one world, the cheapest that has enough under the item's max). Then it " +
            "visits those worlds one after another with Lifestream, buying everything planned for each, and finishes on the home " +
            "world, which buys anything still short. Universalis can be a little out of date, so the prices in game decide.");

        using (ImRaii.Disabled(!cfg.MarketCrossWorld))
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("Only travel to save at least");
            ImGui.SetNextItemWidth(140f * scale);
            var saving = cfg.MarketMinSaving;
            if (ImGui.InputInt("gil##marketSaving", ref saving, 500, 5000))
            {
                cfg.MarketMinSaving = Math.Clamp(saving, 0, 99_999_999);
                plugin.SaveConfigSoon();
            }
            Widgets.HelpMarker("A world is only visited when what's planned for it costs at least this much less than on the home world. " +
                               "A world with items the home world can't supply under their cap is always visited.");
        }

        ImGui.Spacing();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("No max price: pay up to");
        ImGui.SetNextItemWidth(140f * scale);
        var multiple = cfg.MarketAverageMultiple;
        if (ImGui.InputFloat("× average##marketMultiple", ref multiple, 0.1f, 0.5f, "%.2f"))
        {
            cfg.MarketAverageMultiple = Math.Clamp(multiple, 1f, 10f);
            plugin.SaveConfigSoon();
        }
        Widgets.HelpMarker(
            "Market rows with a max price of 0 pay at most this many times the item's recent average sale price on " +
            "Universalis. With no average there (rarely sold items), the row isn't bought: give it a max price.");
    }

    private void DrawRetainers()
    {
        var cfg = plugin.Configuration;
        var ar = plugin.AutoRetainer;

        var on = cfg.AutoRetainerIntegration;
        if (ImGui.Checkbox("Enable AutoRetainer integration", ref on))
        {
            cfg.AutoRetainerIntegration = on;
            plugin.SaveConfig();
            ar.Apply();
        }
        Widgets.HelpMarker(
            "While a run is going and AutoRetainer reports this character's retainers or deployables " +
            "(submarines, airships) ready: Automator pauses, waits until the character is free (out of combat, " +
            "not in a duty or cutscene, standing still), turns on AutoRetainer's single-character multi mode, " +
            "waits for AutoRetainer to finish everything, then resumes. Multi mode stays on this character: it " +
            "doesn't log in to other characters.");

        var loaded = ar.AutoRetainerLoaded;
        ImGui.TextColored(loaded ? Theme.Success : Theme.Orange, loaded ? "AutoRetainer is installed" : "AutoRetainer isn't installed or enabled");
        ImGui.PushTextWrapPos(0);
        ImGui.TextDisabled(ar.Status);
        ImGui.PopTextWrapPos();
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Retainer Location For Buy/Sell");
        Widgets.HelpMarker(
            "Where the Sell, Withdraw Gil and Entrust to Retainers steps go: they travel there with Lifestream, walk to the nearest " +
            "summoning bell with vnavmesh and work through your retainers.\n" +
            "FC Workshop: Lifestream's \"/li ws\" (the Free Company house, then into the workshop). Already inside " +
            "the house, it walks in through the entrance to additional chambers instead.\n" +
            "FC House: the house itself, not its workshop: \"/li ws\" to the workshop, then out through the " +
            "workshop exit into the house.\n" +
            "A city: one of the summoning bells there (by the market boards, in most), reached through the attuned " +
            "aetheryte or aethernet shard nearest it; the trip ends with the retainer list open.");
        ImGui.SetNextItemWidth(Math.Min(240f * ImGuiHelpers.GlobalScale, ImGui.GetContentRegionAvail().X));
        using (var combo = ImRaii.Combo("##retainerLocation", DestinationText.Name(cfg.RetainerLocation, cfg.RetainerCity)))
        {
            if (combo)
            {
                foreach (var d in DestinationText.FreeCompany)
                {
                    if (!ImGui.Selectable(DestinationText.Name(d), cfg.RetainerLocation == d)) continue;
                    cfg.RetainerLocation = d;
                    plugin.SaveConfig();
                }
                ImGui.Separator();
                foreach (var city in Cities.All)
                {
                    var chosen = cfg.RetainerLocation == Destination.City && cfg.RetainerCity == city;
                    if (!ImGui.Selectable(Cities.Name(city), chosen)) continue;
                    cfg.RetainerLocation = Destination.City;
                    cfg.RetainerCity = city;
                    plugin.SaveConfig();
                }
            }
        }

        ImGui.Spacing();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Gil to leave on each retainer");
        Widgets.HelpMarker(
            "The Withdraw Gil step goes to a summoning bell at the Retainer Location For Buy/Sell and takes each retainer's gil " +
            "above this amount, so a long-running sequence has gil for Buy and the market board. Retainers with this " +
            "much or less aren't touched. 0 takes all of it. It never takes you past the 999,999,999 gil cap.");
        ImGui.SetNextItemWidth(Math.Min(160f * ImGuiHelpers.GlobalScale, ImGui.GetContentRegionAvail().X));
        var leave = cfg.RetainerGilToLeave;
        if (ImGui.InputInt("##retainerGilToLeave", ref leave, 0, 0))
        {
            cfg.RetainerGilToLeave = Math.Clamp(leave, 0, 999_999_999);
            plugin.SaveConfigSoon();
        }
        ImGui.SameLine();
        ImGui.TextDisabled("gil");
    }

    private void DrawAppraiserCombo(Configuration cfg)
    {
        var appraisers = plugin.Vendors.Appraisers;
        var current = cfg.CollectableAppraiser.Length == 0 ? null : appraisers.FirstOrDefault(a => a.Spot.Key == cfg.CollectableAppraiser);
        var label = cfg.CollectableAppraiser.Length == 0 ? "Nearest" : current?.Spot.Zone ?? "(not found: Nearest is used)";
        ImGui.SetNextItemWidth(Math.Min(240f * ImGuiHelpers.GlobalScale, ImGui.GetContentRegionAvail().X));
        using var combo = ImRaii.Combo("##collectableAppraiser", label);
        if (!combo) return;
        if (ImGui.Selectable("Nearest", cfg.CollectableAppraiser.Length == 0))
        {
            cfg.CollectableAppraiser = "";
            plugin.SaveConfig();
        }
        if (appraisers.Count == 0) ImGui.TextDisabled("Reading game data...");
        else ImGui.Separator();
        foreach (var a in appraisers.OrderBy(a => a.Spot.Zone, StringComparer.CurrentCulture))
        {
            var unlocked = Appraisers.Unlocked(a);
            var reachable = Appraisers.Reachable(a);
            var name = a.Spot.Zone + (unlocked ? reachable ? "" : " (no attuned aetheryte)" : " (not unlocked)");
            if (ImGui.Selectable($"{name}##{a.Spot.Key}", cfg.CollectableAppraiser == a.Spot.Key))
            {
                cfg.CollectableAppraiser = a.Spot.Key;
                plugin.SaveConfig();
            }
            if (!unlocked && ImGui.IsItemHovered() && Appraisers.QuestName(a) is { Length: > 0 } quest)
                ImGui.SetTooltip($"Unlocked by the quest \"{quest}\".");
        }
    }

    private void DrawFloating()
    {
        var cfg = plugin.Configuration;

        var show = cfg.ShowFloatingWindow;
        if (ImGui.Checkbox("Show floating window", ref show))
            plugin.SetFloatingWindowVisible(show);
        Widgets.HelpMarker("The small Start / Pause / Stop window. Its close button unticks this.");

        var locked = cfg.LockFloatingWindow;
        if (ImGui.Checkbox("Lock position", ref locked))
        {
            cfg.LockFloatingWindow = locked;
            plugin.SaveConfig();
        }
        Widgets.HelpMarker("Stops the floating window from being dragged.");
    }

    private void DrawGeneral()
    {
        var cfg = plugin.Configuration;

        var chat = cfg.ChatNotifications;
        if (ImGui.Checkbox("Chat messages on start, pause and stop", ref chat))
        {
            cfg.ChatNotifications = chat;
            plugin.SaveConfig();
        }

        var clearActivity = cfg.ClearActivityOnStart;
        if (ImGui.Checkbox("Clear Activity on Start", ref clearActivity))
        {
            cfg.ClearActivityOnStart = clearActivity;
            plugin.SaveConfig();
        }
        Widgets.HelpMarker("Empty the Dashboard's Activity log when you press Start (or use /automator start), so it " +
                           "shows only the run you started. Not when a sequence hands over with Run Sequence, and " +
                           "not for the Sell / Buy tabs' one-off runs.");

        var logout = cfg.LogoutOnError;
        if (ImGui.Checkbox("Log out on error", ref logout))
        {
            cfg.LogoutOnError = logout;
            plugin.SaveConfig();
        }
        Widgets.HelpMarker(
            "When a run stops because of an error (a step that can't go on, a teleport that failed " +
            $"{TravelStepRun.MaxTries} times, a loop spinning without doing anything), stop moving, close " +
            "crafting and gathering windows and log out to the title screen. Not when you stop it yourself, " +
            "and not when it refuses to start.");

        var skipCap = cfg.CollectablesSkipAtCap;
        if (ImGui.Checkbox("At the scrip cap, keep collectables and carry on", ref skipCap))
        {
            cfg.CollectablesSkipAtCap = skipCap;
            plugin.SaveConfig();
        }
        Widgets.HelpMarker(
            "Collectable turn-in, when a hand-in would take a scrip over its cap: it first buys the step's Buy list rows " +
            "priced in that scrip (up to their amounts). If that doesn't make room, or there are no such rows:\n" +
            "On: those collectables stay in the bags, the rest are still turned in, and the step ends with a warning so " +
            "the sequence goes on.\nOff: the run stops with an error. Either way, no scrips are lost.");

        ImGui.Spacing();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Collectable turn-in location");
        Widgets.HelpMarker(
            "Which collectable appraiser the Turn In Gathered / Crafted Collectables steps go to, and the scrip exchange beside it for " +
            "Buy rows bought with scrips (on Auto or the nearest scrip exchange; a row pinned to a named exchange keeps " +
            "it, and an item that exchange doesn't trade is bought at the nearest one).\n" +
            "Nearest: the one this character has unlocked that's closest to an attuned aetheryte, or the one in the zone " +
            "you're in.\nA named one: always that one. If the character hasn't unlocked it (its quest isn't done) or " +
            "can't reach it, the step says so and goes to the nearest instead.");
        DrawAppraiserCombo(cfg);

        var debug = cfg.DebugLogging;
        if (ImGui.Checkbox("Debug Logging", ref debug))
        {
            cfg.DebugLogging = debug;
            plugin.SaveConfig();
        }
        Widgets.HelpMarker(
            "Also write everything in the Dashboard's Activity stream to the Dalamud log (/xllog, and dalamud.log on " +
            "disk), marked [Activity]. The Activity stream itself only lasts until the plugin unloads; the log keeps " +
            "it, for looking at a run afterwards.\n" +
            "It also adds detail marked [Debug]: at each start, the Automator and game versions, your other plugins and " +
            "these settings; each step's result and how long it took; each change of status; problems talking to other " +
            "plugins. Turn it on when reporting a problem, and send dalamud.log (it's in the XIVLauncher folder, under logs).");

        var contextMenu = cfg.ItemContextMenu;
        if (ImGui.Checkbox("Add to Sell / Buy list in item right-click menus", ref contextMenu))
        {
            cfg.ItemContextMenu = contextMenu;
            plugin.SaveConfig();
        }
        Widgets.HelpMarker(
            "Right-clicking an item in the game (your bags, armoury, saddlebags or a retainer's, a link in chat, the " +
            "crafting or gathering log, a recipe tree, the market board search and other item lists) shows " +
            "\"Add to Sell list\" and \"Add to Buy list\", marked with a boxed A. The item goes on the list chosen on the " +
            "Sell or Buy tab, with the usual defaults (Sell: to an NPC vendor; Buy: from an NPC when one sells it, else " +
            "the market board), which you can change there. It works while a run is going: the list is used the next time " +
            "its step starts.\nSell is offered for items a vendor buys or the market board takes; Buy only for items an NPC " +
            "sells or the market board has.");

        ImGui.Spacing();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Wait for timed nodes up to");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(90f * ImGuiHelpers.GlobalScale);
        var wait = cfg.MaxTimedWaitMinutes;
        if (ImGui.InputInt("min##timedWait", ref wait, 15, 60))
        {
            cfg.MaxTimedWaitMinutes = Math.Clamp(wait, 0, 24 * 60);
            plugin.SaveConfigSoon();
        }
        Widgets.HelpMarker(
            "Gather: when everything still needed on the list is on timed nodes or fish that are down, GatherBuddy " +
            "Reborn waits. Automator asks it when the next of them comes up and waits for that, as long as it's no " +
            "further off than this; otherwise the step ends with a warning and the sequence goes on. An Eorzean day " +
            "is 70 minutes, so 90 covers any timed mining or botany node; rare fish can be hours away.\n" +
            "If nothing still needed is timed (GatherBuddy Reborn is waiting for some other reason), the step " +
            "moves on after 15 minutes. Retainers still get sent out while it waits, with the AutoRetainer option on.");

        ImGui.Spacing();
        var teleport = cfg.TeleportBeforeCrafting;
        if (ImGui.Checkbox("Teleport Prior To Crafting", ref teleport))
        {
            cfg.TeleportBeforeCrafting = teleport;
            plugin.SaveConfig();
        }
        Widgets.HelpMarker(
            "Before each Craft step, travel there with Lifestream and wait until the character has arrived, " +
            "then start the Artisan list. Nothing happens if the character is already there.\n" +
            "Before each try, crafting and gathering windows are closed and movement is stopped. If it fails " +
            $"{TravelStepRun.MaxTries} times the run stops with an error.\n" +
            "FC Workshop: Lifestream's \"/li ws\" (the Free Company house, then into the workshop). Already inside " +
            "the house, it walks in through the entrance to additional chambers instead.\n" +
            "FC House: the house itself, not its workshop: \"/li ws\" to the workshop, then out through the " +
            "workshop exit into the house.\n" +
            "Custom Location: a spot you record. Teleports to the attuned aetheryte or aethernet shard nearest it " +
            "(unless already in its zone and closer), then gets on the chosen mount and flies there with vnavmesh " +
            "when this character can fly in the zone, else rides or walks, and gets off.");

        using (ImRaii.Disabled(!cfg.TeleportBeforeCrafting))
        {
            ImGui.SetNextItemWidth(Math.Min(220f * ImGuiHelpers.GlobalScale, ImGui.GetContentRegionAvail().X));
            using (var combo = ImRaii.Combo("##teleportTo", DestinationText.Name(cfg.TeleportBeforeCraftingTo)))
            {
                if (combo)
                {
                    foreach (var t in DestinationText.ForCrafting)
                    {
                        if (!ImGui.Selectable(DestinationText.Name(t), cfg.TeleportBeforeCraftingTo == t)) continue;
                        cfg.TeleportBeforeCraftingTo = t;
                        plugin.SaveConfig();
                    }
                }
            }
            if (cfg.TeleportBeforeCraftingTo == Destination.Custom) DrawCustomLocation();
        }


        ImGui.Spacing();
        ImGui.Spacing();
        Widgets.SectionHeader("Floating window");
        DrawFloating();
    }
    /// <summary>The recorded Custom Location with Record and Clear, and the mount to get there on.</summary>
    private void DrawCustomLocation()
    {
        var cfg = plugin.Configuration;
        using var indent = ImRaii.PushIndent();

        var loc = cfg.CustomLocation;
        if (loc == null)
        {
            ImGui.TextDisabled("No location recorded yet.");
        }
        else
        {
            ImGui.TextUnformatted(loc.Describe(Plugin.DataManager));
            if (plugin.Vendors.IsReady
                && VendorRoutes.Best(plugin.Vendors.PointsIn(loc.Territory), loc.Position, out _) == null)
            {
                ImGui.TextColored(Theme.Warning, "No attuned aetheryte in this zone: it can only be reached from inside it.");
            }
        }

        var why = WhyCantRecord();
        using (ImRaii.Disabled(why != null))
        {
            if (ImGui.Button("Record current location")) Record();
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(why ?? "Save where the character is standing now as the Custom Location.");
        if (loc != null)
        {
            ImGui.SameLine();
            if (ImGui.Button("Clear##customLocation"))
            {
                cfg.CustomLocation = null;
                plugin.SaveConfig();
            }
        }

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Mount");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(Math.Min(220f * ImGuiHelpers.GlobalScale, ImGui.GetContentRegionAvail().X));
        using (var combo = ImRaii.Combo("##travelMount", Riding.Name(Plugin.DataManager, cfg.TravelMount)))
        {
            if (combo)
            {
                if (ImGui.Selectable("Mount Roulette", cfg.TravelMount == 0))
                {
                    cfg.TravelMount = 0;
                    plugin.SaveConfig();
                }
                ImGui.Separator();
                foreach (var (id, name) in Riding.Owned(Plugin.DataManager))
                {
                    if (!ImGui.Selectable($"{name}##mount{id}", cfg.TravelMount == id)) continue;
                    cfg.TravelMount = id;
                    plugin.SaveConfig();
                }
            }
        }
        Widgets.HelpMarker(
            "What to ride to the Custom Location when it's more than 30 yalms off and the zone allows mounts: " +
            "Mount Roulette, or one of this character's mounts. If it can't be summoned, the character walks.");
    }

    /// <summary>Why the current spot can't be recorded, or null when it can.</summary>
    private unsafe string? WhyCantRecord()
    {
        if (Plugin.ObjectTable.LocalPlayer == null) return "Not logged in.";
        if (Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.BoundByDuty]) return "Can't record a spot inside a duty.";
        var housing = FFXIVClientStructs.FFXIV.Client.Game.HousingManager.Instance();
        if (housing != null && (housing->IsInside() || housing->IsInWorkshop()))
            return "Can't record a spot inside a house; use FC Workshop or FC House for those.";
        if (Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().TryGetRow(Plugin.ClientState.TerritoryType, out var tt)
            && tt.TerritoryIntendedUse.RowId == 13)
            return "Can't record a spot in a housing district: which ward to go to isn't known.";
        if (!plugin.Vendors.IsReady) return "Still reading the game data.";
        if (plugin.Vendors.PointsIn(Plugin.ClientState.TerritoryType).Count == 0)
            return "This zone has no aetheryte to teleport to, so it can't be a Custom Location.";
        return null;
    }

    private void Record()
    {
        var me = Plugin.ObjectTable.LocalPlayer;
        if (me == null) return;
        var territory = Plugin.ClientState.TerritoryType;
        var zone = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().TryGetRow(territory, out var tt)
            ? tt.PlaceName.ValueNullable?.Name.ExtractText() ?? ""
            : "";
        plugin.Configuration.CustomLocation = new CustomLocation
        {
            Territory = territory,
            X = me.Position.X,
            Y = me.Position.Y,
            Z = me.Position.Z,
            Zone = zone.Length > 0 ? zone : $"zone {territory}",
        };
        plugin.SaveConfig();
    }
}
