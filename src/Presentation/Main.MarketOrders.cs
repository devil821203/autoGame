using System.Globalization;
using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class Main
{
    private Window? marketOrderWindow;
    private OptionButton marketItem = null!, marketOwner = null!, marketOpenOrder = null!;
    private LineEdit marketQuantity = null!, marketPrice = null!;
    private Button marketBuy = null!, marketSell = null!, marketCancel = null!;
    private RichTextLabel marketBook = null!;
    private string[] marketItems = [], marketOwners = [], marketOpenIds = [];

    private void CreateMarketOrderWorld()
    {
        CreateContentWorld();
        var world = engine.Snapshot();
        MarketOrders.EnableFresh(world);
        engine = new(world);
        pump = new(engine, TimeSpan.FromMilliseconds(250), autonomous: true);
        Render();
        notice.Text = "R5 區域訂單簿已啟用。請在本區城鎮查詢及操作。";
    }

    private void OpenMarketOrderWindow()
    {
        if (marketOrderWindow is null)
        {
            marketOrderWindow = new Window { Title = "區域訂單簿" };
            AddChild(marketOrderWindow);
            marketOrderWindow.CloseRequested += marketOrderWindow.Hide;
            PopupViewportLayout.LimitToViewport(marketOrderWindow);
            var panel = new VBoxContainer();
            marketOrderWindow.AddChild(panel);
            panel.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            var entry = new HBoxContainer();
            panel.AddChild(entry);
            marketItem = new OptionButton();
            marketOwner = new OptionButton();
            marketQuantity = new LineEdit { Text = "1", PlaceholderText = "數量", CustomMinimumSize = new Vector2(80, 0) };
            marketPrice = new LineEdit { PlaceholderText = "每件限價", CustomMinimumSize = new Vector2(110, 0) };
            entry.AddChild(marketItem);
            entry.AddChild(marketOwner);
            entry.AddChild(marketQuantity);
            entry.AddChild(marketPrice);
            marketBuy = new Button { Text = "掛買單" };
            marketSell = new Button { Text = "掛賣單" };
            entry.AddChild(marketBuy);
            entry.AddChild(marketSell);
            marketBuy.Pressed += () => PlaceMarketOrder(ActionKind.PlaceMarketBuy);
            marketSell.Pressed += () => PlaceMarketOrder(ActionKind.PlaceMarketSell);
            marketItem.ItemSelected += _ => ObserveSelectedMarketItem();
            marketOwner.ItemSelected += _ => RefreshMarketOrderWindow(engine.Snapshot());
            var cancellation = new HBoxContainer();
            panel.AddChild(cancellation);
            marketOpenOrder = new OptionButton { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            marketCancel = new Button { Text = "取消所選訂單" };
            cancellation.AddChild(marketOpenOrder);
            cancellation.AddChild(marketCancel);
            marketCancel.Pressed += CancelMarketOrder;
            marketBook = new RichTextLabel { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
            panel.AddChild(marketBook);
        }
        RefreshMarketOrderWindow(engine.Snapshot());
        ObserveSelectedMarketItem();
        if (DisplayServer.GetName() == "headless") marketOrderWindow.Show();
        else marketOrderWindow.PopupCentered(new Vector2I(760, 470));
    }

    private static MarketVenue? LocalMarket(WorldState world, CharacterState actor) =>
        world.Time?.MarketOrders?.Settings.Rules.Venues.FirstOrDefault(venue =>
            MarketOrders.IsAtVenue(world,actor,venue));

    private void ObserveSelectedMarketItem()
    {
        if (marketItem.Selected < 0) return;
        engine.ObserveLocalOrderBook(marketItems[marketItem.Selected]);
        RefreshMarketOrderWindow(engine.Snapshot());
    }

    private void RefreshMarketOrderWindow(WorldState world)
    {
        var actor = world.Characters.Single(a => a.Id == world.ControlledCharacterId);
        var state = world.Time?.MarketOrders;
        var venue = LocalMarket(world, actor);
        string[] items=world.Items.Select(item=>item.Id).Where(id=>MarketOrders.Tradable(world,id) &&
            id is not ("spirit-stone" or "contribution" or "pill")).Order(StringComparer.Ordinal).ToArray();
        string[] owners = world.Organizations.Where(o => o.Id == actor.OrganizationId && o.LeaderId == actor.Id)
            .Select(o => o.Id).Prepend(actor.Id).ToArray();
        UpdateMarketOptions(marketItem, ref marketItems, items, id => world.Items.Single(item => item.Id == id).Name);
        UpdateMarketOptions(marketOwner, ref marketOwners, owners,
            id => id == actor.Id ? "個人" : world.Organizations.Single(o => o.Id == id).Name);
        string? resource = marketItem.Selected >= 0 ? marketItems[marketItem.Selected] : null;
        string owner = marketOwner.Selected >= 0 ? marketOwners[marketOwner.Selected] : actor.Id;
        bool canOrder = venue is not null && resource is not null && !PlayerControl.NeedsSelection(world);
        var orders = venue is null || state is null ? [] : state.Orders.Values
            .Where(order => order.VenueId == venue.Id && order.OwnerId == owner)
            .OrderBy(order => order.Sequence).ToArray();
        UpdateMarketOptions(marketOpenOrder, ref marketOpenIds,
            orders.Where(order => order.Phase == MarketOrderPhase.Open).Select(order => order.Id).ToArray(),
            id => FormatOrder(state!.Orders[id]));
        marketBuy.Disabled = marketSell.Disabled = !canOrder;
        marketCancel.Disabled = !canOrder || marketOpenIds.Length == 0;
        if (resource is null || state is null)
        {
            marketBook.Text = state is null ? "此世界未啟用區域訂單簿。" : "抵達本區城鎮後可查詢及操作。";
            return;
        }
        var observedVenue = venue ?? state.Settings.Rules.Venues.FirstOrDefault(v => v.RegionId == actor.RegionId);
        var book = observedVenue is null ? null : MarketOrders.Observe(world,actor.Id,observedVenue.Id,resource);
        string personal = string.Join("\n",MarketOrders.RecentPersonalFills(world,actor.Id,resource).TakeLast(10)
            .Select(fill => $"親自成交｜{fill.VenueId}｜{fill.AtSeconds} 秒｜單價 {fill.UnitPrice}｜數量 {fill.Quantity}"));
        if (book is null)
        {
            marketBook.Text = "目前沒有有效行情。抵達本區城鎮後可查詢及操作。";
            if (personal.Length > 0) marketBook.Text += "\n" + personal;
            return;
        }
        string Levels(IEnumerable<PublicOrderQuote> quotes) =>
            string.Join("\n", quotes.Select(quote => $"單價 {quote.Price}｜數量 {quote.Quantity}").DefaultIfEmpty("無"));
        string reference = MarketReferenceText(world,resource,book.ReferencePrice);
        marketBook.Text = $"{book.RegionId}｜{reference}\n來源：城鎮訂單簿｜觀察 {book.ObservedAt} 秒｜到期 {book.ExpiresAt} 秒\n買單\n{Levels(book.Bids)}\n賣單\n{Levels(book.Asks)}";
        if (venue is null)
        {
            if (personal.Length > 0) marketBook.Text += "\n" + personal;
            return;
        }
        var fills = state.Fills.Where(fill => fill.VenueId == venue.Id && fill.ResourceId == resource).TakeLast(10).ToArray();
        marketBook.Text += "\n\n" +
            "所選帳戶訂單\n" + string.Join("\n", orders.Select(FormatOrder).DefaultIfEmpty("無")) + "\n\n最近成交\n" +
            FormatLocalMarketTrend(fills) +
            string.Join("\n", fills.Select(fill => $"{fill.AtSeconds} 秒｜單價 {fill.UnitPrice}｜數量 {fill.Quantity}").DefaultIfEmpty("無"));
    }

    private static string FormatLocalMarketTrend(MarketFill[] fills)
    {
        if (fills.Length == 0) return "";
        string summary = $"本地近 {fills.Length} 筆｜共 {fills.Sum(fill => (decimal)fill.Quantity):0} 件";
        if (fills.Length == 1) return summary + "\n";
        long previous = fills[^2].UnitPrice;
        long current = fills[^1].UnitPrice;
        string direction = current == previous ? "持平" : current > previous ? "上升" : "下降";
        return $"{summary}｜最低 {fills.Min(fill => fill.UnitPrice)}｜最高 {fills.Max(fill => fill.UnitPrice)}｜末筆較前筆{direction}\n";
    }

    private static string FormatOrder(MarketOrder order) =>
        $"{order.ResourceId}｜{order.Side} {order.Phase}｜限價 {order.LimitPrice}｜餘量 {order.Remaining}/{order.Quantity}｜到期 {order.ExpiresAt} 秒";

    private static void UpdateMarketOptions(OptionButton button, ref string[] previous, string[] ids, Func<string, string> display)
    {
        if (previous.SequenceEqual(ids) && ids.Select(display).SequenceEqual(
            Enumerable.Range(0, button.ItemCount).Select(button.GetItemText))) return;
        string? selected = button.Selected >= 0 ? previous[button.Selected] : null;
        button.Clear();
        previous = ids;
        foreach (string id in ids) button.AddItem(display(id));
        if (ids.Length > 0) button.Select(Math.Max(0, Array.IndexOf(ids, selected)));
    }

    private void PlaceMarketOrder(ActionKind kind)
    {
        var world = engine.Snapshot();
        RefreshMarketOrderWindow(world);
        var actor = world.Characters.Single(a => a.Id == world.ControlledCharacterId);
        if (marketBuy.Disabled || LocalMarket(world, actor) is not { } venue) return;
        if (!long.TryParse(marketQuantity.Text, NumberStyles.None, CultureInfo.InvariantCulture, out long quantity) ||
            !long.TryParse(marketPrice.Text, NumberStyles.None, CultureInfo.InvariantCulture, out long price) ||
            quantity <= 0 || price <= 0)
        {
            marketBook.Text = "數量與限價須為正整數。";
            return;
        }
        string owner = marketOwners[marketOwner.Selected];
        SubmitTracked(new("ui-market:" + world.NextSequence, actor.Id, venue.Id, marketItems[marketItem.Selected],
            quantity, 0, DecisionSource.Player, kind, OrganizationId: owner == actor.Id ? null : owner, LimitPrice: price));
        Render();
    }

    private void CancelMarketOrder()
    {
        var world = engine.Snapshot();
        RefreshMarketOrderWindow(world);
        if (marketCancel.Disabled || marketOpenOrder.Selected < 0) return;
        var order = world.Time!.MarketOrders!.Orders[marketOpenIds[marketOpenOrder.Selected]];
        string actor = world.ControlledCharacterId;
        SubmitTracked(new("ui-market:" + world.NextSequence, actor, order.Id, order.ResourceId, 1, 0,
            DecisionSource.Player, ActionKind.CancelMarketOrder, OrganizationId: order.OwnerId == actor ? null : order.OwnerId));
        Render();
    }

    private static string MarketReferenceText(WorldState world, string resource, decimal price)
    {
        var crystal = world.Currencies?.FirstOrDefault(c => c.Kind == CurrencyKind.SpiritStone && c.Enabled);
        if (crystal?.ResourceId == resource &&
            world.Currencies?.FirstOrDefault(c => c.Kind == CurrencyKind.Money && c.Enabled) is { } money)
            return price == 0 ? $"尚無本地成交，{crystal.Name}匯率未形成" :
                $"本地成交匯率：1 {crystal.Name} = {price} {money.Name}";
        return price == 0 ? "尚無本地成交" : $"參考價 {price}";
    }

    private void VerifyExchangeRateWindow()
    {
        var merchant = GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(r => r.Id == "merchant");
        var world = PlayableDemoScenario.Create("匯率驗證",73419,merchant);
        var region = world.HexMap!.Regional!.Regions[0];
        string crystal = world.Currencies!.Single(c => c.Kind == CurrencyKind.SpiritStone && c.Enabled).ResourceId!;
        string seller = world.ControlledCharacterId;
        string buyer = world.Characters.First(a => a.Id != seller && !a.Hostile && a.MonsterKind == MonsterKind.None &&
            Inventory.Balance(world,a.Id,"spirit-stone") >= 17).Id;
        world.Characters = world.Characters.Select(a => a.Id == seller || a.Id == buyer
            ? a with { RegionId = region.Id, HexPosition = region.Town, DemoLocationId = "town" } : a).ToList();
        var exchange = new SimulationEngine(world);
        RefreshMarketOrderWindow(world);
        marketItem.Select(Array.IndexOf(marketItems,crystal));
        RefreshMarketOrderWindow(world);
        if (!marketBook.Text.Contains("匯率未形成")) throw new InvalidOperationException("Untraded currency had an exchange rate");
        TradeCrystal(6, 8);
        RefreshMarketOrderWindow(exchange.Snapshot());
        if (!marketBook.Text.Contains("1 靈石 = 6 錢財") || !marketBook.Text.Contains("本地近 1 筆｜共 1 件") ||
            marketBook.Text.Contains("末筆較前筆")) throw new InvalidOperationException("First executed currency trade was displayed incorrectly");
        GD.Print("MARKET_EXCHANGE_RATE_UI_PASS");
        TradeCrystal(7, 9);
        var afterTrade = exchange.Snapshot();
        RefreshMarketOrderWindow(afterTrade);
        if (!marketBook.Text.Contains("本地近 2 筆｜共 2 件｜最低 6｜最高 7｜末筆較前筆上升"))
            throw new InvalidOperationException("The local trend did not use the two executed fills");
        int observer = afterTrade.Characters.FindIndex(actor => actor.Id == seller);
        afterTrade.Characters[observer] = afterTrade.Characters[observer] with
        {
            DemoLocationId = "grove", HexPosition = HexNavigation.Resolve(afterTrade.HexMap!, "grove")
        };
        RefreshMarketOrderWindow(afterTrade);
        if (!marketBook.Text.Contains("親自成交") || marketBook.Text.Contains("本地近") || !marketBuy.Disabled)
            throw new InvalidOperationException("Away UI hid a personal fill or exposed the current public trend");
        GD.Print("MARKET_LOCAL_PRICE_TREND_UI_PASS");

        void TradeCrystal(long ask, long bid)
        {
            foreach (var (actor, side, price) in new[] { (seller, ActionKind.PlaceMarketSell, ask), (buyer, ActionKind.PlaceMarketBuy, bid) })
            {
                exchange.Submit(new($"rate-test:{ask}:{actor}", actor, region.MarketOwner, crystal, 1, 0,
                    actor == seller ? DecisionSource.Player : DecisionSource.Npc, side, LimitPrice: price));
                exchange.AdvanceTo(exchange.WorldTimeSeconds!.Value + world.Time!.MarketOrders!.Settings.Rules.OperationMinutes * 60L);
            }
        }
    }

    private void MarketOrderSmokeTest()
    {
        try
        {
            CreateMarketOrderWorld();
            OpenMarketOrderWindow();
            marketItem.Select(Array.IndexOf(marketItems, "herb"));
            marketItem.EmitSignal(OptionButton.SignalName.ItemSelected,(long)marketItem.Selected);
            var observed = engine.Snapshot();
            var fact = observed.Time!.MarketOrders!.Knowledge[observed.ControlledCharacterId]["market:herb"];
            var away = WorldCodec.Clone(observed);
            int observer = away.Characters.FindIndex(actor => actor.Id == away.ControlledCharacterId);
            away.Characters[observer] = away.Characters[observer] with { DemoLocationId = "grove", HexPosition = HexNavigation.Resolve(away.HexMap!,"grove") };
            RefreshMarketOrderWindow(away);
            if (!marketBuy.Disabled || !marketBook.Text.Contains($"到期 {fact.ExpiresAt} 秒") || marketBook.Text.Contains("最近成交"))
                throw new InvalidOperationException("Remote order window did not respect the observed quote");
            away.Time!.DiscreteEvents!.WorldTime = fact.ExpiresAt;
            RefreshMarketOrderWindow(away);
            if (!marketBook.Text.Contains("目前沒有有效行情"))
                throw new InvalidOperationException("Expired order book still visible");
            RefreshMarketOrderWindow(observed);
            marketPrice.Text = "1";
            marketBuy.EmitSignal(Button.SignalName.Pressed);
            var order = engine.Snapshot().Time!.MarketOrders!.Orders.Values.Single();
            if (order.Phase != MarketOrderPhase.Open || marketOpenOrder.ItemCount != 1)
                throw new InvalidOperationException("Order failed to appear as open");
            marketCancel.EmitSignal(Button.SignalName.Pressed);
            if (engine.Snapshot().Time!.MarketOrders!.Orders[order.Id].Phase != MarketOrderPhase.Cancelled)
                throw new InvalidOperationException("UI cancellation did not settle");
            VerifyExchangeRateWindow();
            GD.Print("MARKET_ORDERS_UI_SMOKE_PASS");
            GetTree().Quit();
        }
        catch (Exception error) { GD.PrintErr(error); GetTree().Quit(1); }
    }
}
