using System.Numerics;
using Dalamud.Interface;
using Automator.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;

namespace Automator.Windows.Tabs;

/// <summary>What Automator is, how it works and how to set it up, plus its chat commands.</summary>
public sealed class AboutTab : ITab
{
    private readonly Plugin plugin;

    public AboutTab(Plugin plugin) => this.plugin = plugin;

    public string Title => "About";

    public void Draw()
    {
        Layout.Panes("about",
            new Pane("How it works", DrawGuide, 520f),
            new Pane("Automator", DrawSide, 280f));
    }

    // ---------------------------------------------------------------- the guide

    private static void DrawGuide()
    {
        Section("Overview", true, () =>
        {
            Para("Automator chains plugins and its own actions into one long-running routine: a sequence of steps, " +
                 "loops and If blocks that runs over and over until you stop it. Gathering and crafting are done by the plugins " +
                 "made for them; Automator tells them when to start, waits for them to finish, and handles what " +
                 "happens between them.");
            Para("Its own actions drive the game's windows themselves: selling and withdrawing gil at a summoning " +
                 "bell, NPC shops (gil, Grand Company seals, scrips), collectable appraisers and the market board.");
            Para("Required: Automator travels and walks to NPCs with these. While either is missing, a red \"Critical " +
                 "Plugins Are Missing\" bar shows under the header and everything but the Plugins and About tabs is locked.");
            Bullet("Lifestream: teleports, the aethernet, world changes, going to the FC house.");
            Bullet("MappingTheRealm: walking to vendors, appraisers, summoning bells and market boards. The obsolete " +
                   "vnavmesh is still accepted in its place.");
            Para("Needed only by the actions that use them (an action whose plugin is missing is greyed out, and " +
                 "hovering it says which):");
            Bullet("GatherBuddy Reborn: Gather, from its auto-gather lists.");
            Bullet("Artisan: Craft, from its crafting lists.");
            Bullet("AutoRetainer: Grand Company Turn-in, Entrust to Retainers, and the retainer/deployable hand-over (Settings).");
            Bullet("SomethingNeedDoing: Run SomethingNeedDoing Script, for plugins Automator doesn't work with.");
            Para("The Plugins tab installs them.");
        });

        Section("Getting started", true, () =>
        {
            Step(1, "Plugins tab: install Lifestream and MappingTheRealm, and the plugins of the actions you want.");
            Step(2, "Set up the lists your steps use: gather lists in GatherBuddy Reborn, crafting lists in Artisan, " +
                    "and Automator's own Buy and Sell lists on their tabs.");
            Step(3, "Automate tab: build a sequence out of actions and blocks, then Save it with a name.");
            Step(4, "Dashboard: pick the sequence and press Start. The Activity log says what it's doing, and " +
                    "This run counts sequence passes, gil and scrips spent and earned, NPC sales, withdrawals, listings, " +
                    "purchases and the lists and scripts finished.");
            Step(5, "Pause or Stop any time from the Dashboard, the floating window or /automator.");
        });

        Section("Sequences", false, () =>
        {
            Para("A sequence is a list of blocks run top to bottom. When it reaches the end it starts again from the " +
                 "top, over and over, until you stop it.");
            Bullet("Steps: drag an action from the Actions list on the right into the sequence, or double-click it to " +
                   "add it at the end. Most steps pick something from a dropdown (a list, a sequence, a macro).");
            Bullet("Repeat loop: runs the blocks inside it a set number of times.");
            Bullet("While loop: runs the blocks inside it again and again for as long as its condition holds: gil, " +
                   "Grand Company seals, Venture tokens, one kind of scrip, how many of an item are in your bags (\"While Condensed Solution < 4\"), " +
                   "or how many items on a gather list can be gathered right now (Gatherable Now: timed nodes and fish " +
                   "that are down don't count). It checks before each pass, so it may not run at all.");
            Bullet("If block: not a loop. Checks the same kind of condition once, when the sequence gets to it, and " +
                   "runs the blocks inside it once if it holds; otherwise it skips them (\"If Gil < 500,000\" around a " +
                   "Withdraw Gil step, say). \"+ Else\" adds blocks that run instead when the condition is false: " +
                   "\"If Gatherable Now > 0\" with a Gather step, and a Craft step in its Else, gathers when a timed " +
                   "node is up and crafts while they're all down.");
            Bullet("Drag a block by its header to move it, also into and out of loops; drop it back on the " +
                   "Actions list to remove it. The copy button duplicates a block; the X removes it. " +
                   "Ctrl+click Clear empties the sequence.");
            Bullet("New, Save, Save As, Duplicate and Delete manage saved sequences. The Dashboard's Sequence dropdown " +
                   "loads one; a sequence with unsaved changes asks first.");
            Para("While a run is going the sequence is locked: Stop to change it. The step being run is outlined, " +
                 "and each loop shows which pass it's on.");
            Para("A sequence whose top level is only loops and If blocks ends on its own, as Finished, once a whole " +
                 "round runs no step: every While false, every If false with no Else (\"While Gil < 10,000,000\" " +
                 "around everything, say).");
        });

        Section("Actions", false, () =>
        {
            Term("Gather", "Runs a GatherBuddy Reborn auto-gather list until it's done. When everything left is on a " +
                           "timed node, it waits for the node to come up (up to the Settings limit) instead of giving up. " +
                           "When it's done, it lets GatherBuddy Reborn finish the node and extract materia from gear " +
                           "at 100% spiritbond before switching auto-gather off.");
            Term("Craft", "Runs an Artisan crafting list until it's done (only your own lists are offered, not Artisan's " +
                          "premade ones), first travelling to the FC Workshop, FC House or a recorded Custom Location (flying " +
                          "there on your chosen mount when it can) with Teleport Prior To Crafting on. " +
                          "It isn't started when Artisan is set to use food, a potion or a manual you " +
                          "don't have (and isn't up), and it's cancelled with a warning when Artisan pauses it, or " +
                          "keeps it running without crafting, for a while; the sequence then moves on. A list that sat idle " +
                          "before crafting anything is reset and started again first, up to 2 times. When Artisan " +
                          "finishes, the items the list is for are counted: Artisan also finishes a list whose recipes it " +
                          "skipped for want of materials, so making none of one stops the run, and making only some is " +
                          "a warning.");
            Term("Turn In Gathered / Crafted Collectables", "Takes collectables to the collectable appraiser picked in " +
                 "Settings (the nearest one, unless you pick one) and " +
                 "trades them for scrips. Before a scrip would go over its cap, it spends some on the chosen Buy " +
                 "list's rows that are priced in that scrip; if that can't make room, it keeps those collectables and " +
                 "carries on (or stops, per Settings).");
            Term("Grand Company Turn-in", "AutoRetainer's Expert Delivery and its seal exchange plan.");
            Term("Start Workshop Project", "Starts the free company workshop project you pick at the fabrication station. " +
                 "A project already under way is never touched: the step ends with a warning instead. A finished " +
                 "product waiting at the station is collected first.");
            Term("Workshop Turn-in", "Hands in every material it can at the fabrication station, advances the phases, " +
                 "completes the construction and collects the finished product. When no stack holds a step's count but " +
                 "the bags do, it merges stacks, lowering high-quality items to normal quality only when it has to.");
            Term("Sell", "Sells a Sell list through your retainers: vendor items to the retainer's vendor, then market " +
                         "items put up for sale. Collectables and gear with materia melded are never sold.");
            Term("Buy", "Tops a Buy list up: NPC vendors first (gil, seals or scrips), then the market board. Submersible " +
                        "frames come from the housing Material Supplier, traded for the matching part.");
            Term("Withdraw Gil", "At a summoning bell of the Retainer Location For Buy/Sell, takes each retainer's gil above the " +
                                 "amount Settings say to leave on it. Put it before Buy in a loop so the gil keeps " +
                                 "coming back from your retainers' sales.");
            Term("Entrust to Retainers", "AutoRetainer's Quick Entrust, from a sequence: at a summoning bell of the " +
                                         "Retainer Location For Buy/Sell, each retainer is given what its entrust plan " +
                                         "takes from your bags. Set a plan for each retainer in AutoRetainer first. When " +
                                         "nothing in the bags matches a plan, the step ends without going to the bell. " +
                                         "Once a retainer has been done, it's called again only when the bags hold " +
                                         "something new since then (AutoRetainer can't tell otherwise for a duplicates " +
                                         "plan, or a retainer whose inventory is full).");
            Term("Run Sequence", "Loads another saved sequence and runs it from the top in place of this one, to chain " +
                                 "sequences together (or start this one over). Save a sequence before running it if it " +
                                 "has one of these: loading another would lose unsaved changes.");
            Term("Run SomethingNeedDoing Script", "Runs a SomethingNeedDoing macro, picked from a dropdown, as part of the " +
                                                  "sequence: support for plugins Automator doesn't work with itself. The " +
                                                  "sequence carries on once the macro ends. Pausing or stopping the run " +
                                                  "pauses or stops the macro too.");
            Warning("The macro needs its own exit conditions. Automator waits for it to end with no time limit, so a " +
                    "macro that never ends keeps the sequence on this step forever, until you press Stop.");
            Term("Wait", "Waits a set number of seconds, then carries on. Pausing the run pauses the countdown.");
            Term("Stop", "Ends the run there, like the Stop button.");
            Term("Log Out", "Ends the run and logs the character out.");
        });

        Section("Buy lists", false, () =>
        {
            Para("Each row tops an item up to its Amount: only what's missing from your bags is bought. Rows going to " +
                 "the same vendor are bought in one visit.");
            Term("Auto vendor", "For gil if an NPC sells it (the FC house's staff, a vendor in this zone, or the one " +
                                "nearest an attuned aetheryte), else for Grand Company seals, else for scrips, else on " +
                                "the market board. You can pin a row to a particular vendor instead.");
            Term("Market board", "Items no NPC sells start here. Price is the most to pay for one, tax included; 0 " +
                                 "means a multiple of the item's recent average on Universalis (Settings).");
            Term("Max stack", "Market rows only. 0 buys as few as possible: the listings that cover the amount for the " +
                              "least gil. Above 0, a listing of up to that many is bought instead when it's cheaper " +
                              "per item, for buying in bulk.");
            Term("HQ", "Market rows of items that come in high quality. Buys high-quality listings only, and only " +
                       "high-quality ones in the bags count towards the amount.");
            Para("Rows can be dragged to reorder, and there can be several named lists: New, Duplicate, Rename and " +
                 "Delete at the top. Each Buy or collectable step chooses which list it uses.");
        });

        Section("Sell lists", false, () =>
        {
            Para("Each row sells an item either to a vendor (every one in your bags) or on the market board (Amount " +
                 "at Price each, on the first retainer with a free slot). Like Buy, there can be several named lists.");
        });

        Section("Market board", false, () =>
        {
            Para("Market rows are bought at the market board of the city chosen in Settings: Limsa Lominsa, Gridania, " +
                 "Ul'dah, Ishgard, Kugane, the Crystarium, Old Sharlayan or Tuliyollal.");
            Bullet("Home world only: goes to that city's board and buys.");
            Bullet("Cheapest world in my data center: looks every market row up on Universalis first, plans which " +
                   "world to buy each item on, visits those worlds with Lifestream, and finishes at home buying " +
                   "anything still short. A world that saves less than the Settings minimum isn't visited, unless it has items the home world " +
                   "can't supply under their cap.");
            Para("At the board it searches each item, opens its listings and buys under the cap until it has the " +
                 "amount, re-reading the listings between purchases. A purchase is only confirmed when the game's " +
                 "prompt shows the expected total.");
        });

        Section("Settings", false, () =>
        {
            Term("General", "Chat messages, Clear Activity on Start, Log out on error, keeping collectables at the scrip cap, the collectable " +
                            "turn-in location (Nearest or a named appraiser; scrips are spent at the exchange " +
                            "beside it too), Debug Logging " +
                            "(the Activity log also goes to the Dalamud log), how long Gather waits for timed " +
                            "nodes, Teleport Prior To Crafting, and locking the floating window's position.");
            Term("Retainers", "The AutoRetainer integration (a run pauses when retainers are ready, lets AutoRetainer " +
                              "handle them, then carries on); the Retainer Location For Buy/Sell, where Sell, " +
                              "Withdraw Gil and Entrust to Retainers find a summoning bell (FC Workshop, FC House, or a bell in one of the major " +
                              "cities); and the " +
                              "gil to leave on each retainer.");
            Term("Market board", "The city, home world or cross-world, the minimum saving worth a trip, and the " +
                                 "average multiple for rows with no max price.");
        });

        Section("When something goes wrong", false, () =>
        {
            Para("Before a run starts, the required plugins and the whole sequence are checked (lists, sequences and " +
                 "macros chosen and not deleted, the plugins each step needs loaded); anything wrong is listed and the " +
                 "run doesn't start. A loop or round of the " +
                 "sequence that goes round 3 times in a row in under 30 seconds each is stopped as spinning: its " +
                 "steps are finishing without doing anything. A pass in which a step finished normally after 5 " +
                 "seconds or more (a Wait, a macro) isn't counted. A While loop whose value is the same after 2 " +
                 "passes in a row (Gatherable Now aside) is stopped too: the steps inside aren't changing it.");
            Para("A step that fails is stopped (and whatever it had going: an Artisan list, a trip, a macro), then " +
                 "the run stops and says why in the Activity log (with Log out on error, it also " +
                 "logs out). Steps that end short, such as an item that couldn't be bought, carry on with a warning. " +
                 "Pause keeps the run where it is, closing whatever the step left open (at a gathering node it lets " +
                 "GatherBuddy Reborn finish the node first; the crafting log once the craft going on ends; the " +
                 "retainer bell, a vendor or the market board) " +
                 "before it says Paused; Resume picks it up again and re-reads " +
                 "your bags. More detail goes " +
                 "to the Dalamud log (/xllog).");
        });
    }

    // ---------------------------------------------------------------- side pane

    private void DrawSide()
    {
        Widgets.KeyValue("Version", plugin.Version);
        Widgets.KeyValue("Author", "darkendvoid");
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
        ImGui.TextUnformatted("Commands");
        ImGui.Spacing();
        Command("/automator", "Open or close this window");
        Command("/automator start", "Start, or resume when paused");
        Command("/automator pause", "Pause, or resume when paused");
        Command("/automator stop", "Stop");
        Command("/automator on", "Enable Automator");
        Command("/automator off", "Disable Automator");
        ImGui.Spacing();
        ImGui.PushTextWrapPos(0);
        ImGui.TextDisabled("Other plugins can read Automator's state and current step, and start, pause, resume or stop it, "
                           + "through its IPC (names starting \"Automator.\"). The README lists them.");
        ImGui.PopTextWrapPos();

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
        using (ImRaii.PushFont(UiBuilder.IconFont))
            ImGui.TextColored(Theme.Warning, FontAwesomeIcon.MugHot.ToIconString());
        ImGui.SameLine();
        ImGui.TextUnformatted("Donate");
        ImGui.Spacing();
        ImGui.PushTextWrapPos(0);
        ImGui.TextDisabled("Donations are welcome but never expected.");
        ImGui.PopTextWrapPos();
        Link(DonateUrl);
    }

    private const string DonateUrl = "https://ko-fi.com/darkendvoid";

    /// <summary>A web link: underlined and a hand cursor on hover, opens in the browser on click.</summary>
    private static void Link(string url)
    {
        ImGui.TextColored(Theme.Accent, url);
        if (!ImGui.IsItemHovered()) return;
        ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        ImGui.GetWindowDrawList().AddLine(new Vector2(min.X, max.Y), max, ImGui.GetColorU32(Theme.Accent), 1f);
        ImGui.SetTooltip("Open in your browser");
        if (ImGui.IsItemClicked()) Dalamud.Utility.Util.OpenLink(url);
    }

    private static void Command(string cmd, string what)
    {
        ImGui.TextColored(Theme.Accent, cmd);
        ImGui.SameLine();
        ImGui.TextDisabled(what);
    }

    // ---------------------------------------------------------------- text helpers

    private static void Section(string title, bool open, System.Action body)
    {
        if (!ImGui.CollapsingHeader(title, open ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None)) return;
        using (ImRaii.PushIndent(8f))
        {
            ImGui.PushTextWrapPos(0);
            body();
            ImGui.PopTextWrapPos();
        }
        ImGui.Spacing();
    }

    private static void Para(string text)
    {
        ImGui.TextUnformatted(text);
        ImGui.Spacing();
    }

    private static void Bullet(string text)
    {
        ImGui.Bullet();
        ImGui.TextUnformatted(text);
    }

    private static void Step(int n, string text)
    {
        ImGui.TextColored(Theme.Accent, $"{n}.");
        ImGui.SameLine();
        ImGui.TextUnformatted(text);
    }

    /// <summary>An indented line in the warning colour, under the term it's about.</summary>
    private static void Warning(string text)
    {
        using (ImRaii.PushIndent(12f))
        using (ImRaii.PushColor(ImGuiCol.Text, Theme.Orange))
            ImGui.TextUnformatted(text);
        ImGui.Spacing();
    }

    private static void Term(string term, string text)
    {
        ImGui.TextColored(Theme.Accent, term);
        using (ImRaii.PushIndent(12f))
            ImGui.TextUnformatted(text);
        ImGui.Spacing();
    }
}
