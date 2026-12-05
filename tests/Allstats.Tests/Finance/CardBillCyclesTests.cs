using Allstats.Core.Overview;
using Allstats.Data.Documents;
using Allstats.Data.Overview;

namespace Allstats.Tests.Finance;

public class CardBillCyclesTests
{
    private static FinanceBillDocument Bill(string id, string due, string? closing, FinanceBillStatus status = FinanceBillStatus.Closed, decimal total = 100m) => new()
    {
        ProviderId = id,
        AccountId = "card",
        DueDate = due,
        ClosingDate = closing,
        Total = total,
        Status = status,
    };

    private static FinanceTransactionDocument Tx(string date, decimal amount, FinanceTransactionDirection direction = FinanceTransactionDirection.Out, string? category = "Shopping") => new()
    {
        ProviderId = Guid.NewGuid().ToString("N"),
        AccountId = "card",
        Date = date,
        Amount = amount,
        Direction = direction,
        Category = category,
    };

    private static OpenCycle Cycle(params FinanceBillDocument[] bills) =>
        CardBillCycles.OpenCycleAfter(bills) ?? throw new InvalidOperationException("No cycle.");

    // ---- the cycle ----

    [Fact]
    public void The_open_cycle_starts_the_day_after_the_last_closing_and_closes_a_month_later()
    {
        OpenCycle cycle = Cycle(Bill("b1", "2026-03-10", "2026-03-03"));

        Assert.Equal(new OpenCycle(new DateOnly(2026, 3, 4), new DateOnly(2026, 4, 3), new DateOnly(2026, 4, 10)), cycle);
    }

    [Fact]
    public void The_last_bill_by_due_date_is_the_base_whatever_the_order_given()
    {
        OpenCycle cycle = Cycle(
            Bill("newest", "2026-03-10", "2026-03-03"),
            Bill("older", "2026-01-10", "2026-01-03"),
            Bill("middle", "2026-02-10", "2026-02-03"));

        Assert.Equal(new DateOnly(2026, 3, 4), cycle.Start);
    }

    [Fact]
    public void Without_a_closing_date_the_bill_closes_seven_days_before_it_is_due()
    {
        OpenCycle cycle = Cycle(Bill("b1", "2026-03-10", null));

        Assert.Equal(new DateOnly(2026, 3, 4), cycle.Start); // closed on the 3rd
        Assert.Equal(new DateOnly(2026, 4, 3), cycle.Closing);
        Assert.Equal(new DateOnly(2026, 3, 3), CardBillCycles.ClosingOf(Bill("b", "2026-03-10", null)));
        Assert.Equal(new DateOnly(2026, 2, 28), CardBillCycles.ClosingOf(Bill("b", "2026-03-07", "")));
    }

    [Theory]
    [InlineData("2026-02-10", "2026-01-31", "2026-02-01", "2026-02-28", "2026-03-10")] // 31 Jan + 1 month: the 28th
    [InlineData("2028-02-10", "2028-01-31", "2028-02-01", "2028-02-29", "2028-03-10")] // leap year
    [InlineData("2026-12-20", "2026-12-15", "2026-12-16", "2027-01-15", "2027-01-20")] // year turn
    [InlineData("2026-03-31", "2026-03-30", "2026-03-31", "2026-04-30", "2026-04-30")] // due date clamped too
    public void The_cycle_follows_calendar_months_and_clamps_at_the_end_of_a_short_month(string due, string closing, string start, string expectedClosing, string expectedDue)
    {
        OpenCycle cycle = Cycle(Bill("b1", due, closing));

        Assert.Equal(DateOnly.Parse(start, System.Globalization.CultureInfo.InvariantCulture), cycle.Start);
        Assert.Equal(DateOnly.Parse(expectedClosing, System.Globalization.CultureInfo.InvariantCulture), cycle.Closing);
        Assert.Equal(DateOnly.Parse(expectedDue, System.Globalization.CultureInfo.InvariantCulture), cycle.Due);
    }

    [Fact]
    public void A_closing_on_a_weekend_is_kept_as_the_bank_gave_it()
    {
        // 2026-03-07 is a Saturday: the cycle starts on the Sunday and the estimate lands on a Saturday, with no shifting.
        OpenCycle cycle = Cycle(Bill("b1", "2026-03-14", "2026-03-07"));

        Assert.Equal(DayOfWeek.Saturday, new DateOnly(2026, 3, 7).DayOfWeek);
        Assert.Equal(new DateOnly(2026, 3, 8), cycle.Start);
        Assert.Equal(new DateOnly(2026, 4, 7), cycle.Closing);
    }

    [Fact]
    public void Open_status_bills_are_not_closed_bills_and_do_not_set_the_cycle()
    {
        OpenCycle cycle = Cycle(
            Bill("closed", "2026-03-10", "2026-03-03"),
            Bill("open", "2026-04-10", "2026-04-03", FinanceBillStatus.Open));

        Assert.Equal(new DateOnly(2026, 3, 4), cycle.Start);
    }

    [Fact]
    public void Paid_bills_still_give_the_cycle_because_a_closing_is_a_closing()
    {
        OpenCycle cycle = Cycle(Bill("paid", "2026-03-10", "2026-03-03", FinanceBillStatus.Paid));

        Assert.Equal(new DateOnly(2026, 4, 3), cycle.Closing);
    }

    [Fact]
    public void A_card_without_a_closed_bill_has_no_cycle()
    {
        Assert.Null(CardBillCycles.OpenCycleAfter([]));
        Assert.Null(CardBillCycles.OpenCycleAfter([Bill("open", "2026-04-10", "2026-04-03", FinanceBillStatus.Open)]));
    }

    // ---- the open bill ----

    private static readonly OpenCycle March = new(new DateOnly(2026, 3, 4), new DateOnly(2026, 4, 3), new DateOnly(2026, 4, 10));

    [Fact]
    public void The_open_total_is_the_purchases_of_the_cycle_so_far()
    {
        OpenCardBill bill = CardBillCycles.BuildOpenBill(March,
        [
            Tx("2026-03-04", 100m), // first day of the cycle
            Tx("2026-03-20", 50.25m),
            Tx("2026-04-03", 10m), // closing day itself
        ]);

        Assert.Equal(new OpenCardBill("2026-03-04", "2026-04-03", "2026-04-10", 160.25m, 3), bill);
    }

    [Fact]
    public void The_borders_of_the_cycle_split_the_bills()
    {
        OpenCardBill bill = CardBillCycles.BuildOpenBill(March,
        [
            Tx("2026-03-03", 999m), // the day the previous bill closed: that bill's
            Tx("2026-03-04", 1m),
            Tx("2026-04-03", 2m),
            Tx("2026-04-04", 999m), // the day after closing: the next bill's
        ]);

        Assert.Equal(3m, bill.Total);
        Assert.Equal(2, bill.PurchaseCount);
    }

    [Fact]
    public void A_purchase_on_the_closing_saturday_belongs_to_that_cycle_and_the_sunday_one_to_the_next()
    {
        var cycle = new OpenCycle(new DateOnly(2026, 2, 8), new DateOnly(2026, 3, 7), new DateOnly(2026, 3, 14)); // closes on a Saturday

        OpenCardBill bill = CardBillCycles.BuildOpenBill(cycle, [Tx("2026-03-07", 20m), Tx("2026-03-08", 70m)]);

        Assert.Equal(20m, bill.Total);
    }

    [Fact]
    public void A_refund_lowers_the_open_bill()
    {
        OpenCardBill bill = CardBillCycles.BuildOpenBill(March,
        [
            Tx("2026-03-10", 300m),
            Tx("2026-03-12", 49.90m, FinanceTransactionDirection.In),
        ]);

        Assert.Equal(250.10m, bill.Total);
        Assert.Equal(2, bill.PurchaseCount);
    }

    [Fact]
    public void A_refund_larger_than_the_purchases_makes_the_open_bill_negative_like_the_wallet()
    {
        OpenCardBill bill = CardBillCycles.BuildOpenBill(March, [Tx("2026-03-10", 20m, FinanceTransactionDirection.In)]);

        Assert.Equal(-20m, bill.Total);
    }

    [Fact]
    public void Paying_the_previous_bill_shows_on_the_card_but_is_not_charged_by_the_open_one()
    {
        OpenCardBill bill = CardBillCycles.BuildOpenBill(March,
        [
            Tx("2026-03-10", 800m, FinanceTransactionDirection.In, "Credit card payment"),
            Tx("2026-03-10", 800m, FinanceTransactionDirection.Out, "credit card payment"),
            Tx("2026-03-11", 90m),
        ]);

        Assert.Equal(90m, bill.Total);
        Assert.Equal(1, bill.PurchaseCount);
    }

    [Fact]
    public void An_empty_cycle_is_an_open_bill_of_zero()
    {
        OpenCardBill bill = CardBillCycles.BuildOpenBill(March, [Tx("2026-02-20", 10m)]);

        Assert.Equal(new OpenCardBill("2026-03-04", "2026-04-03", "2026-04-10", 0m, 0), bill);
    }

    // ---- the next closed bill ----

    [Fact]
    public void The_next_bill_is_the_earliest_closed_or_overdue_one()
    {
        FinanceBillDocument? next = CardBillCycles.NextUnpaid(
        [
            Bill("paid", "2026-02-10", null, FinanceBillStatus.Paid),
            Bill("later", "2026-04-10", null, FinanceBillStatus.Closed),
            Bill("open", "2026-05-10", null, FinanceBillStatus.Open),
            Bill("soon", "2026-03-25", null, FinanceBillStatus.Closed),
        ]);

        Assert.Equal("soon", next?.ProviderId);
        Assert.Equal("late", CardBillCycles.NextUnpaid([Bill("late", "2026-03-01", null, FinanceBillStatus.Overdue), Bill("soon", "2026-03-25", null)])?.ProviderId);
    }

    [Fact]
    public void Without_a_closed_unpaid_bill_there_is_no_next_bill()
    {
        Assert.Null(CardBillCycles.NextUnpaid([Bill("paid", "2026-02-10", null, FinanceBillStatus.Paid), Bill("open", "2026-05-10", null, FinanceBillStatus.Open)]));
        Assert.Null(CardBillCycles.NextUnpaid([]));
    }
}
