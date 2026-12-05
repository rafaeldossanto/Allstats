using Allstats.App.Formatting;
using Allstats.App.ViewModels;
using Allstats.Core.Overview;

namespace Allstats.Tests.App;

public class AgendaViewModelTests
{
    private sealed class Rig
    {
        public Rig(FinanceOverview? finance = null, AiOverview? ai = null, SitesOverview? sites = null)
        {
            H = new Harness();
            Finance = new FinanceViewModel(new FakeQuery<FinanceOverview>(finance ?? Samples.Finance()), H.Context);
            Ai = new AiViewModel(new FakeQuery<AiOverview>(ai ?? Samples.Ai()), H.Context);
            Sites = new SitesViewModel(new FakeQuery<SitesOverview>(sites ?? Samples.Sites()), H.Context);
            Agenda = new AgendaViewModel(Finance, Ai, Sites, H.Display, H.Time);
        }

        public Harness H { get; }

        public FinanceViewModel Finance { get; }

        public AiViewModel Ai { get; }

        public SitesViewModel Sites { get; }

        public AgendaViewModel Agenda { get; }

        public Task ReadAll() => Task.WhenAll(Finance.RefreshAsync(), Ai.RefreshAsync(), Sites.RefreshAsync());
    }

    [Fact]
    public async Task It_lists_what_comes_after_the_areas_are_read()
    {
        var rig = new Rig();
        Assert.False(rig.Agenda.HasItems);

        await rig.ReadAll();

        Assert.True(rig.Agenda.HasItems);
        Assert.Equal([AppPage.Ai, AppPage.Finance, AppPage.Sites, AppPage.Sites], rig.Agenda.Items.Select(i => i.Page));

        AgendaRow reset = rig.Agenda.Items[0];
        Assert.Equal("Limite semanal do Claude reinicia", reset.Title);
        Assert.Equal("às 12:00", reset.Detail);
        Assert.Equal("em 3 dias", reset.WhenText);
        Assert.Equal("sáb 05/12", reset.DateText);

        AgendaRow bill = rig.Agenda.Items[1];
        Assert.Equal("Fatura · Banco Exemplo · Cartão", bill.Title);
        Assert.Contains("R$", bill.Detail, StringComparison.Ordinal);
        Assert.Contains("450", bill.Detail, StringComparison.Ordinal);

        Assert.Equal("Certificado de Site A vence", rig.Agenda.Items[2].Title);
    }

    [Fact]
    public async Task Hidden_values_mask_the_bill_amounts()
    {
        var rig = new Rig();
        await rig.ReadAll();

        rig.H.Display.HideValues = true;

        AgendaRow bill = Assert.Single(rig.Agenda.Items, i => i.Page == AppPage.Finance);
        Assert.DoesNotContain("450", bill.Detail, StringComparison.Ordinal);
        Assert.Contains(PtBr.Mask, bill.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nothing_coming_leaves_the_card_empty()
    {
        var rig = new Rig(Samples.EmptyFinance(), new AiOverview(null, new AiTotalOverview(0, [], null, null), []), new SitesOverview(null, null, []));

        await rig.ReadAll();

        Assert.False(rig.Agenda.HasItems);
    }

    [Fact]
    public async Task Today_and_tomorrow_are_named()
    {
        var rig = new Rig(new FinanceOverview(
            null, null, null, null, null, null, [], new SpendingComparison(0, 0), [],
            [new UpcomingBill("b1", "Banco Exemplo", null, "2026-12-02", null, 10m, null), new UpcomingBill("b2", null, "Cartão", "2026-12-03", null, 20m, null)],
            []), new AiOverview(null, new AiTotalOverview(0, [], null, null), []), new SitesOverview(null, null, []));

        await rig.ReadAll();

        Assert.Equal(["hoje", "amanhã"], rig.Agenda.Items.Select(i => i.WhenText));
        Assert.Equal(["Fatura · Banco Exemplo", "Fatura · Cartão"], rig.Agenda.Items.Select(i => i.Title));
    }
}
