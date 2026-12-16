using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class SettlementActions
{
    internal const string BarterPaymentReason = "SettlementBarterPayment";
    internal const string BarterGoodsReason = "SettlementBarterGoods";
    internal static bool Handles(ActionKind k) => k is ActionKind.SetSettlementEmployees or
        ActionKind.SettlementBuy or ActionKind.SettlementSell or ActionKind.SettlementBarter or ActionKind.SupportSettlement or ActionKind.UpgradeSettlement or ActionKind.BuildSettlement or ActionKind.CreateOrganizationSite or ActionKind.UpgradeOrganizationSite or ActionKind.UpgradeSettlementBuilding;

    internal static string? Validate(WorldState w, ActionIntent i, CharacterState? personalReserves = null)
    {
        if (w.SettlementRules is not { } r || w.Time is null || i.DurationTicks != 0)
            return "Settlement economy unavailable or invalid duration";
        var s = w.Settlements.SingleOrDefault(s => s.Id == i.TargetId);
        if (s is null) return "Unknown settlement";
        var actor = w.Characters.Single(c => c.Id == i.ActorId);
        var anchor = w.HexMap!.Sites.Single(t => t.Id == s.SiteId).Anchor;
        if (!SceneSites.IsAt(w.HexMap,actor,anchor))
            return "Must arrive at settlement";
        bool manager = w.Organizations.Any(o => o.Id == s.OrganizationId && o.LeaderId == actor.Id);
        bool ownedBuildings = w.SettlementOperationRules is not null || w.SettlementTaxRules is not null;
        if ((i.Kind==ActionKind.UpgradeSettlement||i.Kind==ActionKind.SetSettlementEmployees&&!ownedBuildings) && !manager)
            return "Settlement management permission required";
        if (i.Kind == ActionKind.BuildSettlement) return SettlementConstruction.Validate(w, s, i);
        if (OrganizationSiteActions.Handles(i.Kind)) return OrganizationSiteActions.Validate(w,s,i);
        if(i.Kind==ActionKind.UpgradeSettlementBuilding)return SettlementOperations.ValidateUpgrade(w,s,i);
        if (i.Kind != ActionKind.SupportSettlement && i.OrganizationId is not null) return "Unexpected donor";
        if (i.Kind == ActionKind.SetSettlementEmployees)
        {
            var b = s.Buildings.SingleOrDefault(b => b.Id == i.ResourceId);
            if(b is not null&&SettlementOperations.Automatic(w,s,b))return "Public building operates automatically without employees";
            if(b is not null&&ownedBuildings&&!w.Organizations.Any(o=>o.Id==SettlementOperations.Owner(w,s,b)&&o.LeaderId==actor.Id))return "Building owner permission required";
            if (b is null || !w.SettlementBuildingRules!.Single(d => d.Kind == b.Kind).RequiresEmployees ||
                b.Kind is SettlementBuildingKind.Smithy or SettlementBuildingKind.Pharmacy || b.OreRemaining == 0 && i.Quantity > 0)
                return "Building operation not enabled";
            if (i.Quantity < 0 || i.Quantity+b.LaborCount > b.EmployeeLimit ||
                s.Buildings.Sum(b => (long)b.EmployeeCount) - b.EmployeeCount + i.Quantity > s.WorkingPopulation)
                return "Employee limit or available residents exceeded";
            return null;
        }
        if (i.Quantity <= 0) return "Quantity must be positive";
        if (i.Kind == ActionKind.UpgradeSettlement)
        {
            var level = r.Levels.SingleOrDefault(l => l.Level == s.Level + 1);
            return i.Quantity != 1 || i.ResourceId != "upgrade" || level is null ? "No upgrade available" :
                s.Population < level.RequiredPopulation ? "Population requirement unmet" :
                Inventory.Balance(w, s.OrganizationId, "spirit-stone") < level.Stones ||
                Inventory.Balance(w, s.OrganizationId, "wood") < level.Wood ? "Insufficient settlement upgrade assets" :
                SettlementRankProgression.Eligibility(w, s);
        }
        if (i.Kind == ActionKind.SupportSettlement)
        {
            if (i.OrganizationId is null || i.OrganizationId == s.OrganizationId ||
                !w.Organizations.Any(o => o.Id == i.OrganizationId && o.LeaderId == actor.Id) ||
                i.ResourceId is not ("wood" or "mineral" or "spirit-stone")) return "Invalid organization support";
            if (i.ResourceId != "spirit-stone" && r.MaterialInfluence > 0 &&
                (i.Quantity > long.MaxValue / r.MaterialInfluence ||
                 s.Influence.GetValueOrDefault(i.OrganizationId!) > long.MaxValue - i.Quantity*r.MaterialInfluence))
                return "Influence overflow";
            return Inventory.Balance(w, i.OrganizationId, i.ResourceId) < i.Quantity ? "Insufficient donor assets" : null;
        }
        var price = r.Prices.SingleOrDefault(p => p.Item == i.ResourceId);
        var shop=SettlementOperations.Shop(w,s,i);
        if (price is null || shop is null || !SettlementOperations.Automatic(w,s,shop)&&shop.EmployeeCount<=0)
            return "Shop needs employees and a supported item";
        string shopOwner=SettlementOperations.Owner(w,s,shop);
        long wages = SettlementOperations.Automatic(w,s,shop)?0:checked(shop.EmployeeCount*r.DailyWage);
        if (Inventory.Balance(w, shopOwner, "spirit-stone") < wages) return "Shop unable to pay wages";
        if (i.Kind == ActionKind.SettlementBarter) return ValidateBarter(w, s, i, price, shopOwner);
        bool buy = i.Kind == ActionKind.SettlementBuy;
        long unit = buy ? price.Sell : price.Buy;
        if (i.LimitPrice is long limit && (limit <= 0 || (buy ? unit > limit : unit < limit)))
            return "商鋪報價超出指定的單價限制。";
        if (i.Quantity > long.MaxValue / unit) return "Trade quantity overflow";
        var seller = buy ? shopOwner : actor.Id;
        var buyer = buy ? actor.Id : shopOwner;
        long subtotal = i.Quantity * unit;
        long tax = SettlementShopTaxes.TradeQuote(w, i)?.Tax ?? 0;
        if (buy && subtotal > long.MaxValue - tax) return "Trade quantity overflow";
        if (tax > 0 && (buy || shopOwner != s.OrganizationId) &&
            !InventoryCapacity.CanReceive(w, s.OrganizationId, "spirit-stone", tax + (buy && shopOwner == s.OrganizationId ? subtotal : 0)))
            return "Settlement treasury capacity exceeded";
        if (!buy && tax > 0 && !InventoryCapacity.CanReceive(w, seller, "spirit-stone", subtotal))
            return "Seller currency capacity exceeded";
        if (SettlementDailyEconomy.Available(w, s, seller, i.ResourceId) < i.Quantity) return "Insufficient shop or seller stock";
        long total = subtotal + (buy ? tax : 0);
        long spendable = SettlementDailyEconomy.Available(w, s, buyer, "spirit-stone");
        if (spendable < total) return "Insufficient buyer funds";
        return buy && ActionValidator.WouldSpendPersonalSavings(personalReserves, spendable, total)
            ? ActionValidator.PersonalSavingsError : null;
    }

    private static string? ValidateBarter(WorldState w, SettlementState s, ActionIntent intent, SettlementShopPrice requested, string shop)
    {
        if (w.SettlementRules is not { BarterEnabled: true } rules || intent.BarterPayment is not { Quantity: > 0 } payment ||
            intent.MissionId is not null || intent.LimitPrice is not null || intent.ResourceId == payment.Item ||
            w.Currencies?.Any(currency => currency.ResourceId == intent.ResourceId || currency.ResourceId == payment.Item) == true ||
            rules.Prices.SingleOrDefault(price => price.Item == payment.Item) is not { } offered)
            return "此存檔或商鋪不支援這組易物品項。";
        if ((Int128)payment.Quantity * offered.Buy < (Int128)intent.Quantity * requested.Sell)
            return "交付品的商鋪收購價未達換入品的售價。";
        if (SettlementDailyEconomy.Available(w, s, intent.ActorId, payment.Item) < payment.Quantity ||
            SettlementDailyEconomy.Available(w, s, shop, intent.ResourceId) < intent.Quantity)
            return "角色或商鋪的易物庫存不足。";
        return InventoryCapacity.CanReceive(w, shop, payment.Item, payment.Quantity) &&
            InventoryCapacity.CanReceive(w, intent.ActorId, intent.ResourceId, intent.Quantity)
            ? null : "易物超過可用容量。";
    }

    internal static void ValidateBarterReceipt(WorldState world, IEnumerable<LedgerEntry> rows)
    {
        var entries = rows.ToArray();
        if (entries.Length != 2 || world.SettlementRules is not { BarterEnabled: true } rules)
            throw new InvalidDataException("Incomplete settlement barter receipt.");
        var payment = entries.FirstOrDefault(row => row.Reason == BarterPaymentReason);
        var goods = entries.FirstOrDefault(row => row.Reason == BarterGoodsReason);
        if (payment is null || goods is null || payment.Tick != goods.Tick || payment.From != goods.To ||
            payment.To != goods.From || payment.ResourceId == goods.ResourceId ||
            !world.Characters.Any(actor => actor.Id == payment.From) ||
            !world.Organizations.Any(organization => organization.Id == payment.To) ||
            world.Currencies?.Any(currency => currency.ResourceId == payment.ResourceId || currency.ResourceId == goods.ResourceId) == true ||
            rules.Prices.SingleOrDefault(price => price.Item == payment.ResourceId) is not { } selling ||
            rules.Prices.SingleOrDefault(price => price.Item == goods.ResourceId) is not { } buying ||
            (Int128)payment.Quantity * selling.Buy < (Int128)goods.Quantity * buying.Sell)
            throw new InvalidDataException("Invalid settlement barter receipt.");
    }

    private static void Move(WorldState w, string id, string from, string to, string item, long quantity, string reason)
    {
        if (quantity > 0) {
            w.Ledger.Add(new(w.NextSequence++, w.Clock.Tick, id, from, to, item, quantity, reason));
            if(from!=to){EventDecisions.OrganizationChanged(w,from);EventDecisions.OrganizationChanged(w,to);}
        }
    }

    internal static void Execute(WorldState w, ActionIntent i)
    {
        var s = w.Settlements.Single(s => s.Id == i.TargetId); var r = w.SettlementRules!;
        if (i.Kind == ActionKind.BuildSettlement) SettlementConstruction.Execute(w,s,i);
        else if (OrganizationSiteActions.Handles(i.Kind)) OrganizationSiteActions.Execute(w,s,i);
        else if(i.Kind==ActionKind.UpgradeSettlementBuilding)SettlementOperations.Upgrade(w,s,i);
        else if (i.Kind == ActionKind.SetSettlementEmployees)
        {
            int n = s.Buildings.FindIndex(b => b.Id == i.ResourceId);
            bool changed=s.Buildings[n].EmployeeCount!=i.Quantity;
            s.Buildings[n] = s.Buildings[n] with { EmployeeCount = checked((int)i.Quantity), PaidThroughTick = w.Clock.Tick };
            if(changed)EventDecisions.SettlementPlanningChanged(w,s);
        }
        else if (i.Kind == ActionKind.UpgradeSettlement)
        {
            var level = r.Levels.Single(l => l.Level == s.Level + 1);
            SettlementRankProgression.Upgrade(w, s, level, i.Id);
        }
        else if (i.Kind == ActionKind.SupportSettlement)
        {
            Move(w, i.Id, i.OrganizationId!, s.OrganizationId, i.ResourceId, i.Quantity, "SettlementSupport");
            if (i.ResourceId != "spirit-stone")
            {
                long points = checked(i.Quantity * r.MaterialInfluence);
                s.Influence[i.OrganizationId!] = checked(s.Influence.GetValueOrDefault(i.OrganizationId!) + points);
                w.SettlementInfluence.Add(new(i.Id, s.Id, i.OrganizationId!, i.ResourceId, i.Quantity, points));
            }
        }
        else if (i.Kind == ActionKind.SettlementBarter)
        {
            string shop = SettlementOperations.Owner(w, s, SettlementOperations.Shop(w, s, i)!);
            var payment = i.BarterPayment!;
            Move(w, i.Id, i.ActorId, shop, payment.Item, payment.Quantity, BarterPaymentReason);
            Move(w, i.Id, shop, i.ActorId, i.ResourceId, i.Quantity, BarterGoodsReason);
            EventDecisions.Request(w, i.ActorId, DecisionTrigger.StateChanged);
        }
        else
        {
            var price = r.Prices.Single(p => p.Item == i.ResourceId);
            bool buy = i.Kind == ActionKind.SettlementBuy;
            var shop=SettlementOperations.Shop(w,s,i)!;string shopOwner=SettlementOperations.Owner(w,s,shop);
            string seller = buy ? shopOwner : i.ActorId, buyer = buy ? i.ActorId : shopOwner;
            long subtotal = checked(i.Quantity * (buy ? price.Sell : price.Buy));
            Move(w, i.Id, seller, buyer, i.ResourceId, i.Quantity, "SettlementShopGoods");
            Move(w, i.Id, buyer, seller, "spirit-stone", subtotal, "SettlementShopPayment");
            if (SettlementShopTaxes.Record(w, s, w.Characters.Single(actor => actor.Id == i.ActorId), shopOwner,
                i.Id, subtotal, isSale: !buy) is { Tax: > 0 } receipt)
                Move(w, i.Id, i.ActorId, s.OrganizationId, "spirit-stone", receipt.Tax, SettlementShopTaxes.PaymentReason);
        }
        ActionExecutor.Emit(w, i.Id, "SettlementActionCompleted", $"{s.Id}:{i.Kind}:{i.ResourceId}:{i.Quantity}");
    }

    internal static void Advance(WorldState w)
    {
        if(w.SettlementOperationRules is not null){SettlementOperations.Advance(w);return;}
        if (w.SettlementRules is not { } r || w.Time is null || w.Clock.Tick == 0) return;
        int? shift=w.SettlementDailyEconomy?.Ages?.HoursPerShift;
        if (shift.HasValue && w.Clock.Tick % w.Time.Rules.TicksPerDay != 0) return;
        if (w.OrganizationLaborRules?.RecruitFromDemographics == true) OrganizationLaborActions.PayDaily(w);
        bool advanced = false;
        foreach (var s in w.Settlements.OrderBy(s => s.Id, StringComparer.Ordinal))
        {
            if (s.LastPayrollTick >= w.Clock.Tick) continue;
            foreach (var b in s.Buildings.OrderBy(b => b.Id, StringComparer.Ordinal))
            {
                string owner = SettlementOperations.Owner(w, s, b);
                bool organizationWork = owner != s.OrganizationId;
                int laborers = organizationWork && b.LaborCount > 0 && OrganizationLaborActions.PaidToday(w, owner) ? b.LaborCount : 0;
                int employees = checked(b.EmployeeCount + laborers);
                if (employees == 0 || b.Kind is SettlementBuildingKind.Smithy or SettlementBuildingKind.Pharmacy ||
                    b.OreRemaining == 0 || !SettlementMaintenance.IsUsable(w, b)) continue;
                if (w.Clock.Tick - b.PaidThroughTick < w.Time.Rules.TicksPerDay) continue;
                int index = s.Buildings.FindIndex(item => item.Id == b.Id);
                s.Buildings[index] = b with { PaidThroughTick = w.Clock.Tick };
                string id = $"settlement-day:{s.Id}:{b.Id}:{w.Clock.Tick}";
                long wages = checked(b.EmployeeCount * r.DailyWage);
                if (Inventory.Balance(w, owner, "spirit-stone") < wages)
                { ActionExecutor.Emit(w, id, "SettlementStopped", "Insufficient wages: " + b.Id); EventDecisions.OrganizationChanged(w,owner); continue; }
                if (wages > 0) Move(w, id, owner, s.ResidentsAccountId, "spirit-stone", wages, "SettlementWages");
                string? output = r.Outputs.GetValueOrDefault(b.Kind);
                long quantity = output is null ? 0 : checked(employees * r.DailyOutput(b.Kind));
                if (b.OreRemaining is long ore)
                {
                    quantity = Math.Min(quantity, ore);
                    s.Buildings[index] = s.Buildings[index] with { OreRemaining = ore - quantity,
                        LaborCount = quantity == ore ? 0 : b.LaborCount,
                        EmployeeCount = quantity == ore ? 0 : b.EmployeeCount };
                    if (quantity == ore) EventDecisions.SettlementPlanningChanged(w, s);
                }
                FreshWaterLevel? water = null;
                if (output is not null && b.Kind == SettlementBuildingKind.Farm &&
                    w.SettlementDailyEconomy?.FarmWater is { } farmRules)
                {
                    water = FreshWater.At(w.HexMap!, b.Position);
                    quantity = farmRules.Yield(quantity, water.Value);
                }
                long tax = 0;
                decimal remainder = 0;
                if (organizationWork && output is not null)
                {
                    decimal exact = quantity * w.SettlementTaxRules!.ProductionRate + b.TaxRemainder;
                    tax = (long)decimal.Floor(exact);
                    remainder = exact - tax;
                    s.Buildings[index] = s.Buildings[index] with { TaxRemainder = remainder };
                }
                long net = quantity - tax;
                Move(w, id, "$settlement-production", owner, output ?? "", net, "SettlementProduced");
                if (tax > 0) Move(w, id, "$settlement-production", s.OrganizationId, output!, tax, "SettlementProductionTax");
                w.SettlementDays.Add(new(id, s.Id, b.Id, w.Clock.Tick, employees, wages, output, net)
                {
                    WorkerHours = (long?)shift * b.EmployeeCount, FarmWater = water, OreBefore = b.OreRemaining,
                    OwnerId = organizationWork ? owner : null, Laborers = laborers,
                    GrossQuantity = organizationWork ? quantity : 0, TaxQuantity = tax, TaxRemainder = remainder
                });
                ActionExecutor.Emit(w, id, "SettlementDayCompleted", $"{b.Id}:wages={wages}:{output}={net}");
            }
            if (w.Clock.Tick % w.Time.Rules.TicksPerDay == 0) SettlementDailyEconomy.Advance(w,s);
            s.LastPayrollTick = w.Clock.Tick;
            advanced = true;
        }
        if (advanced) SettlementMigrationActions.Advance(w);
    }
}
