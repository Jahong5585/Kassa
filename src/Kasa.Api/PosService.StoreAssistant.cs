using System.Globalization;
using Npgsql;

namespace Kasa.Api;

internal sealed partial class PosService
{
    public async Task<StoreAssistantReply> AskAssistant(HttpContext context, Guid store, AskStoreAssistant request,
        StoreAssistant assistant, CancellationToken ct)
    {
        if (!IsText(request.Question, 1000) || request.Language is not (null or "ru" or "uz"))
            throw new PosError(400, "invalid_store_assistant_question");
        var uz = request.Language == "uz";
        string T(string ru, string uzbek) => uz ? uzbek : ru;
        var locale = CultureInfo.GetCultureInfo(uz ? "uz-Latn-UZ" : "ru-RU");
        string Currency(decimal? value) => value.HasValue ? value.Value.ToString("N2", locale) + T(" сум", " so‘m")
            : T("Нет данных", "Ma’lumot yo‘q");
        string Units(decimal value, string unit) => value.ToString("#,0.###", locale)
            + (unit == "kg" ? " kg" : T(" шт.", " dona"));
        string Day(DateOnly? value) => value?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) ?? "—";

        StoreScope scope;
        DateOnly today;
        await using (var db = await source.OpenConnectionAsync(ct))
        await using (var tx = await db.BeginTransactionAsync(ct))
        {
            scope = await Access.RequireStore(db, tx, context, configuration, store, true, ct);
            today = await StoreDate(db, tx, scope, ct);
            await tx.CommitAsync(ct);
        }

        var plan = await assistant.Interpret(request.Question.Trim(), uz, today, ct);
        var from = plan.From ?? today;
        var to = plan.To ?? from;
        var question = T("Уточните товар, поставщика или период. Можно спросить о продажах, прибыли, остатках и сменах.",
            "Tovarni, yetkazib beruvchini yoki davrni aniqlashtiring. Savdo, foyda, qoldiq va smenalar haqida so‘rashingiz mumkin.");
        StoreAssistantReply Clarify(string? message = null) => new("clarify", message ?? question, null, null, []);
        if (plan.Topic == "clarify")
            return Clarify(plan.Clarification is { Length: > 0 and <= 300 } ? plan.Clarification : null);
        if (!IsValidReportPeriod(from, to) || from > today)
            return Clarify(T("Выберите период до 366 дней. Дата начала должна быть не позднее сегодняшнего дня.",
                "366 kungacha davr tanlang. Boshlanish sanasi bugundan keyin bo‘lmasligi kerak."));
        if (to > today) to = today;

        await using var scopedDb = await source.OpenConnectionAsync(ct);
        await using var scopedTx = await scopedDb.BeginTransactionAsync(ct);
        var current = await Access.RequireStore(scopedDb, scopedTx, context, configuration, store, true, ct);
        await scopedTx.CommitAsync(ct);
        if (current != scope)
            throw new PosError(403, "active_role_denied");

        async Task<(Guid? Id, bool Valid)> Resolve(string? text, string type)
        {
            if (string.IsNullOrWhiteSpace(text)) return (null, true);
            if (text.Length > 120) return (null, false);
            var term = text.Trim();
            var sql = type == "register"
                ? "SELECT id FROM registers WHERE (org_id, store_id) = ($1,$2) AND strpos(lower(name),lower($3))>0 LIMIT 2"
                : """
                  SELECT a.id FROM staff a JOIN staff_stores ss ON (ss.org_id, ss.staff_id) = (a.org_id,a.id)
                  WHERE (ss.org_id,ss.store_id) = ($1,$2)
                      AND strpos(lower(coalesce(a.display_name,'')),lower($3))>0 LIMIT 2
                  """;
            await using var cmd = scopedDb.Sql(null!, sql, scope.Organization, scope.Store, term);
            await using var rows = await cmd.ExecuteReaderAsync(ct);
            if (!await rows.ReadAsync(ct)) return (null, false);
            var id = rows.GetGuid(0);
            return await rows.ReadAsync(ct) ? (null, false) : (id, true);
        }

        switch (plan.Topic)
        {
            case "sales":
            case "shifts":
            {
                var register = await Resolve(plan.Register, "register");
                var cashier = await Resolve(plan.Cashier, "cashier");
                if (!register.Valid || !cashier.Valid)
                    return Clarify(T("Уточните название кассы или имя кассира в этом магазине.",
                        "Shu do‘kondagi kassa nomi yoki kassir ismini aniqlashtiring."));
                if (plan.Topic == "sales")
                {
                    if (plan.GroupBy is "register" or "cashier")
                    {
                        var groups = await ReadAssistantSalesGroups(scopedDb, scope, from, to, register.Id,
                            cashier.Id, plan.GroupBy == "register", ct);
                        return new("sales",
                            plan.GroupBy == "register" ? T("Итоги продаж по кассам.", "Kassalar bo‘yicha savdo yakuni.")
                                : T("Итоги продаж по кассирам.", "Kassirlar bo‘yicha savdo yakuni."),
                            from, to, groups.Take(12).Select(row => new AssistantFact(row.Name,
                                Currency(row.NetSales) + " · " + row.Receipts.ToString(locale) + T(" чеков", " ta chek"))).ToArray(),
                            groups.Count > 12, "sales", register.Id, cashier.Id);
                    }
                    var result = await GetSalesPeriod(context, store, from, to, register.Id, cashier.Id, ct);
                    var data = result.Total;
                    var facts = new AssistantFact[]
                    {
                        new(T("Продажи за вычетом возвратов", "Qaytarishlar chegirilgan savdo"), Currency(data.NetSales)),
                        new(T("Чеков", "Cheklar"), data.SaleCount.ToString(locale)),
                        new(T("Наличные продажи", "Naqd savdo"), Currency(data.CashSales)),
                        new(T("Безналичные продажи", "Naqdsiz savdo"), Currency(data.ManualCashlessSales)),
                        new(T("Возвраты", "Qaytarishlar"), Currency(data.Refunds))
                    };
                    return new("sales", T("Итоги продаж за выбранный период.", "Tanlangan davr uchun savdo yakuni."),
                        from, to, facts, Report: "sales", RegisterId: register.Id, CashierId: cashier.Id);
                }
                var shifts = await GetStoreShiftReport(context, store, from, to, register.Id, cashier.Id, 0, "closed", "all", ct);
                var shiftFacts = shifts.Items.OrderByDescending(row => row.RefundCount).ThenByDescending(row => Math.Abs(row.CashDifference ?? 0))
                    .Take(12).Select(row => new AssistantFact($"{row.RegisterName} · {row.CashierSubject}",
                        $"{row.RefundCount} {T("возвр.", "qaytarish")} · {T("расхождение", "tafovut")} {Currency(row.CashDifference)}")).ToArray();
                return new("shifts", T("Последние закрытые смены и их расхождения.", "Oxirgi yopilgan smenalar va tafovutlar."),
                    from, to, shiftFacts, shifts.NextOffset != null || shifts.Items.Count > 12, "shifts", register.Id, cashier.Id);
            }
            case "finance":
            {
                var result = await GetFinancialSummary(context, store, from, to, ct);
                var answer = result.NetProfit.HasValue
                    ? T("Чистая прибыль учитывает себестоимость, складские потери и операционные расходы.",
                        "Sof foyda tannarx, ombor yo‘qotishlari va operatsion xarajatlarni hisobga oladi.")
                    : T("Для расчёта чистой прибыли не хватает данных о себестоимости или потерях.",
                        "Sof foydani hisoblash uchun tannarx yoki yo‘qotishlar bo‘yicha ma’lumot yetishmaydi.");
                List<AssistantFact> facts =
                [
                    new(T("Чистая выручка", "Sof tushum"), Currency(result.Profit.NetRevenue)),
                    new(T("Себестоимость", "Tannarx"), Currency(result.Profit.CostOfGoodsSold)),
                    new(T("Складские потери", "Ombor yo‘qotishlari"), Currency(result.Profit.InventoryExpenses)),
                    new(T("Операционные расходы", "Operatsion xarajatlar"), Currency(result.OperatingExpenses)),
                    new(T("Чистая прибыль", "Sof foyda"), Currency(result.NetProfit))
                ];
                var periodLength = to.DayNumber - from.DayNumber + 1;
                var baseFrom = from.AddDays(-periodLength);
                var baseTo = from.AddDays(-1);
                if (plan.Compare is true && IsValidReportPeriod(baseFrom, baseTo))
                {
                    var previous = await GetFinancialSummary(context, store, baseFrom, baseTo, ct);
                    var delta = result.NetProfit - previous.NetProfit;
                    facts.Add(new(T("Предыдущий период", "Oldingi davr"), Day(baseFrom) + " — " + Day(baseTo)));
                    facts.Add(new(T("Чистая прибыль за предыдущий период", "Oldingi davrdagi sof foyda"), Currency(previous.NetProfit)));
                    facts.Add(new(T("Изменение чистой прибыли", "Sof foydaning o‘zgarishi"), Currency(delta)));
                    if (delta is not null)
                    {
                        var drivers = new (string Name, decimal? Impact)[]
                        {
                            (T("Выручка", "Tushum"), result.Profit.NetRevenue - previous.Profit.NetRevenue),
                            (T("Себестоимость", "Tannarx"), previous.Profit.CostOfGoodsSold - result.Profit.CostOfGoodsSold),
                            (T("Складские потери", "Ombor yo‘qotishlari"), previous.Profit.InventoryExpenses - result.Profit.InventoryExpenses),
                            (T("Операционные расходы", "Operatsion xarajatlar"), previous.OperatingExpenses - result.OperatingExpenses)
                        };
                        foreach (var driver in drivers.Where(item => item.Impact is not (null or 0))
                            .OrderByDescending(item => Math.Abs(item.Impact!.Value)).Take(2))
                            facts.Add(new(T("Вклад в изменение прибыли", "Foyda o‘zgarishiga ta’siri") + " · " + driver.Name,
                                Currency(driver.Impact)));
                    }
                }
                return new("finance", answer, from, to, facts, Report: "finance");
            }
            case "expiry":
            {
                var result = await GetStockExpiryReport(context, store, "within7", null, 0, ct);
                var facts = result.Items.Take(12).Select(row => new AssistantFact(row.ProductName,
                    Day(row.ExpiryDate) + " · " + Units(row.StockQuantity, row.Unit))).ToArray();
                return new("expiry", T("Партии со сроком годности в ближайшие семь дней.", "Yaroqlilik muddati yaqin yetti kundagi partiyalar."),
                    today, today.AddDays(7), facts, facts.Length < result.Items.Count || result.NextOffset != null, "stock-expiry");
            }
            case "debt":
            {
                string? code = null;
                if (!string.IsNullOrWhiteSpace(plan.Supplier))
                {
                    if (plan.Supplier.Length > 120) return Clarify();
                    await using var cmd = scopedDb.Sql(null!, """
                        SELECT code FROM suppliers WHERE (org_id, store_id) = ($1,$2)
                        AND (lower(code)=lower($3) OR strpos(lower(name),lower($3))>0) LIMIT 2
                        """, scope.Organization, scope.Store, plan.Supplier.Trim());
                    await using var rows = await cmd.ExecuteReaderAsync(ct);
                    if (!await rows.ReadAsync(ct)) return Clarify(T("Уточните название поставщика.", "Yetkazib beruvchi nomini aniqlashtiring."));
                    code = rows.GetString(0);
                    if (await rows.ReadAsync(ct)) return Clarify(T("Найдено несколько поставщиков. Уточните название.",
                        "Bir nechta yetkazib beruvchi topildi. Nomini aniqlashtiring."));
                }
                var data = await GetSupplierSettlementReport(context, store, code, 0, ct);
                var facts = data.Items.Take(12).Select(row => new AssistantFact(row.SupplierName,
                    row.OutstandingAmount.HasValue ? Currency(row.OutstandingAmount)
                        : T("Известная часть: ", "Ma’lum qismi: ") + Currency(row.KnownOutstandingAmount))).ToArray();
                return new("debt", T("Задолженность поставщикам на текущую дату.", "Yetkazib beruvchilarga bugungi qarz."),
                    null, today, facts, data.NextOffset != null || data.Items.Count > 12, "supplier-settlements", SupplierCode: code);
            }
            case "stock":
            case "replenishment":
            {
                var term = plan.Product?.Trim() ?? "";
                if (term.Length > 120) return Clarify();
                var procurement = plan.Topic == "replenishment";
                var candidates = await AssistantStock(scopedDb, scope, term, today, procurement, ct);
                return new(plan.Topic, procurement
                    ? T("Оценка закупки на семь дней по продажам за 28 завершённых дней и годному остатку.",
                        "28 yakunlangan kun savdosi va yaroqli qoldiq bo‘yicha yetti kunlik xarid hisobi.")
                    : T("Остатки товаров, доступные к продаже.", "Sotuvga yaroqli tovar qoldiqlari."),
                    null, today, candidates.Take(12).Select(row => new AssistantFact(row.Name, Units(row.Quantity, row.Unit))).ToArray(),
                    candidates.Count > 12, procurement ? null : "stock");
            }
            default:
                return Clarify();
        }
    }

    private static async Task<List<(string Name, decimal NetSales, long Receipts)>> ReadAssistantSalesGroups(
        NpgsqlConnection db, StoreScope scope, DateOnly from, DateOnly to, Guid? register, Guid? cashier,
        bool byRegister, CancellationToken ct)
    {
        await using var command = db.Sql(null!, """
            WITH bounds AS (
                SELECT ($4::timestamp AT TIME ZONE $3) AS start_at, (($5::date+1)::timestamp AT TIME ZONE $3) AS end_at
            ), activity AS (
                SELECT CASE WHEN $6 THEN register_id ELSE cashier_id END AS key,total AS amount,1 AS receipts
                FROM sales CROSS JOIN bounds WHERE (org_id,store_id)=($1,$2)
                  AND created_at>=start_at AND created_at<end_at
                  AND ($7 OR register_id=$8) AND ($9 OR cashier_id=$10)
                UNION ALL
                SELECT CASE WHEN $6 THEN register_id ELSE cashier_id END AS key,-total AS amount,0 AS receipts
                FROM refunds CROSS JOIN bounds WHERE (org_id,store_id)=($1,$2)
                  AND created_at>=start_at AND created_at<end_at
                  AND ($7 OR register_id=$8) AND ($9 OR cashier_id=$10)
            ), results AS (
                SELECT key, sum(amount) AS amount, sum(receipts) AS receipts FROM activity GROUP BY key
            )
            SELECT coalesce(r.name,nullif(s.display_name,''),CASE WHEN $6 THEN 'Касса' ELSE 'Кассир' END),
                results.amount,results.receipts
            FROM results
            LEFT JOIN registers r ON $6 AND (r.org_id,r.store_id,r.id)=($1,$2,results.key)
            LEFT JOIN staff s ON NOT $6 AND (s.org_id,s.id)=($1,results.key)
            ORDER BY results.amount DESC,results.key LIMIT 13
            """, scope.Organization, scope.Store, scope.TimeZone, from, to, byRegister,
            register is null, register ?? Guid.Empty, cashier is null, cashier ?? Guid.Empty);
        await using var rows = await command.ExecuteReaderAsync(ct);
        List<(string, decimal, long)> items = [];
        while (await rows.ReadAsync(ct)) items.Add((rows.GetString(0), rows.GetDecimal(1), rows.GetInt64(2)));
        return items;
    }

    private static async Task<List<(string Name, string Unit, decimal Quantity)>> AssistantStock(NpgsqlConnection db,
        StoreScope scope, string term, DateOnly today, bool procurement, CancellationToken ct)
    {
        await using var command = db.Sql(null!, """
            WITH products_for_store AS (
                SELECT p.id, p.name, p.unit, p.requires_expiry
                FROM store_prices sp JOIN products p ON (p.org_id,p.id)=(sp.org_id,sp.product_id)
                WHERE (sp.org_id,sp.store_id)=($1,$2) AND sp.active AND sp.unit_price IS NOT NULL
                  AND ($3='' OR strpos(lower(p.name),lower($3))>0 OR p.barcode=$3)
            ), sold AS (
                SELECT l.product_id, sum(l.quantity) AS demand
                FROM sales s JOIN sale_lines l ON (l.org_id,l.store_id,l.register_id,l.sale_id)=(s.org_id,s.store_id,s.register_id,s.id)
                WHERE $6 AND (s.org_id,s.store_id)=($1,$2)
                  AND s.created_at >= (($5::date-28)::timestamp AT TIME ZONE $4)
                  AND s.created_at < ($5::timestamp AT TIME ZONE $4)
                GROUP BY l.product_id
            ), available AS (
                SELECT p.id, p.name, p.unit, coalesce(sum(l.quantity) FILTER (WHERE NOT l.quarantined
                    AND (l.expiry_date >= $5::date + CASE WHEN $6 THEN 6 ELSE 0 END OR
                         (NOT p.requires_expiry AND l.expiry_date IS NULL))),0) AS quantity
                FROM products_for_store p LEFT JOIN stock_lots l
                    ON (l.org_id,l.store_id,l.product_id)=($1,$2,p.id)
                GROUP BY p.id,p.name,p.unit
            ), recommended AS (
                SELECT a.name,a.unit, CASE WHEN NOT $6 THEN a.quantity WHEN a.unit='piece'
                    THEN ceil(greatest(coalesce(s.demand,0)/4-a.quantity,0))
                    ELSE round(greatest(coalesce(s.demand,0)/4-a.quantity,0),3) END AS quantity
                FROM available a LEFT JOIN sold s ON s.product_id=a.id
            )
            SELECT name,unit,quantity FROM recommended WHERE quantity>0 OR (NOT $6 AND $3<>'')
            ORDER BY CASE WHEN $6 THEN quantity ELSE 0 END DESC,name LIMIT 13
            """, scope.Organization, scope.Store, term, scope.TimeZone, today, procurement);
        List<(string, string, decimal)> items = [];
        await using var rows = await command.ExecuteReaderAsync(ct);
        while (await rows.ReadAsync(ct)) items.Add((rows.GetString(0), rows.GetString(1), rows.GetDecimal(2)));
        return items;
    }
}
