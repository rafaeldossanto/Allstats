using System.Globalization;
using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Core.Overview;

namespace Allstats.Core.Alerts;

/// <summary>What the alert rules look at: what the overview queries returned and how the sources are doing.</summary>
/// <param name="Finance">The latest finance overview, or <c>null</c> when it was not read yet.</param>
/// <param name="Ai">The latest AI overview, or <c>null</c>.</param>
/// <param name="Sites">The latest sites overview, or <c>null</c>.</param>
/// <param name="Statuses">The latest status of every source that reported (its last success comes from <c>sync_runs</c>).</param>
/// <param name="Intervals">The effective interval of every registered source, by source id.</param>
public sealed record AlertInput(
    FinanceOverview? Finance,
    AiOverview? Ai,
    SitesOverview? Sites,
    IReadOnlyDictionary<string, SourceStatus> Statuses,
    IReadOnlyDictionary<string, TimeSpan> Intervals);

/// <summary>
/// The alert rules, as pure functions: data and statuses in, alerts out. No UI, no database, no clock of its own
/// (the local day and "now" come from the <see cref="TimeProvider"/>). A source that is off or not configured raises no alert;
/// in demonstration mode every collector is off, so the rules read the synthetic data and the "stale" and "sign in" rules, which
/// are about collectors, stay quiet.
/// </summary>
public static class AlertEvaluator
{
    /// <summary>Evaluates every rule, most urgent first.</summary>
    public static IReadOnlyList<AppAlert> Evaluate(AlertInput input, AllstatsSettings settings, TimeProvider time)
    {
        var alerts = new List<AppAlert>();
        string today = DayKey.Today(time);
        DateTimeOffset now = time.GetUtcNow();
        AlertSettings rules = settings.Alerts;

        if (input.Finance is not null && IsActive(SourceIds.Finance, input, settings))
        {
            AddBills(alerts, input.Finance, today, rules);
        }

        if (input.Ai is not null && IsActive(SourceIds.Ai, input, settings))
        {
            AddAiLimits(alerts, input.Ai, rules);
        }

        if (input.Sites is not null && IsActive(SourceIds.SitesUptime, input, settings))
        {
            AddSites(alerts, input.Sites, rules);
        }

        if (!settings.DemoMode)
        {
            AddGoogleSignIn(alerts, input, settings);
            AddStravaSignIn(alerts, input, settings);
            AddStale(alerts, input, settings, rules, now);
        }

        return alerts
            .OrderByDescending(a => a.Severity)
            .ThenBy(a => a.Kind)
            .ThenBy(a => a.Key, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>The name of an area, as the alert texts say it.</summary>
    public static string AreaName(AlertArea area) => area switch
    {
        AlertArea.Finance => "Finanças",
        AlertArea.Ai => "IA",
        AlertArea.Sites => "Sites",
        _ => "Saúde",
    };

    private static bool IsActive(string sourceId, AlertInput input, AllstatsSettings settings)
    {
        if (settings.DemoMode)
        {
            return true;
        }

        if (!settings.GetSource(sourceId).Enabled)
        {
            return false;
        }

        return input.Statuses.TryGetValue(sourceId, out SourceStatus? status)
            && status.State is not (SourceState.Disabled or SourceState.NotConfigured);
    }

    private static void AddBills(List<AppAlert> alerts, FinanceOverview finance, string today, AlertSettings rules)
    {
        DateOnly todayDate = DayKey.Parse(today);
        foreach (UpcomingBill bill in finance.UpcomingBills)
        {
            int daysLeft = DayKey.Parse(bill.DueDate).DayNumber - todayDate.DayNumber;
            if (daysLeft < 0 || daysLeft > rules.BillDueDays)
            {
                continue;
            }

            string when = daysLeft switch
            {
                0 => "vence hoje",
                1 => "vence amanhã",
                _ => $"vence em {daysLeft} dias",
            };
            string card = string.IsNullOrWhiteSpace(bill.Institution) ? "Cartão" : bill.Institution;
            alerts.Add(new AppAlert(
                $"bill:{bill.ProviderId}:{bill.DueDate}",
                AlertKind.BillDue,
                AlertArea.Finance,
                daysLeft <= 1 ? AlertSeverity.Critical : AlertSeverity.Warning,
                "Fatura vencendo",
                $"{card}: {when}.",
                "Uma fatura vence em breve.")
            {
                Explanation =
                    $"Por que o aviso: a fatura do cartão {card} {when} ({PtDate(bill.DueDate)}) e ainda não aparece como paga. "
                    + $"O Allstats avisa quando faltam {rules.BillDueDays} dias ou menos para o vencimento de uma fatura em aberto. "
                    + "O que fazer: pague a fatura ou confira em Finanças. O aviso some quando o banco informar o pagamento ou quando a data passar.",
            });
        }
    }

    private static void AddAiLimits(List<AppAlert> alerts, AiOverview ai, AlertSettings rules)
    {
        foreach (AiProviderOverview provider in ai.Providers)
        {
            AddLimit(alerts, provider, "5h", "limite de 5 horas", provider.FiveHourPercent, rules);
            AddLimit(alerts, provider, "week", "limite da semana", provider.WeeklyPercent, rules);
        }
    }

    private static void AddLimit(List<AppAlert> alerts, AiProviderOverview provider, string window, string label, double? percent, AlertSettings rules)
    {
        if (percent is not { } used || used <= rules.AiLimitPercent)
        {
            return;
        }

        string text = Math.Round(used, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);
        alerts.Add(new AppAlert(
            $"ai:{provider.Provider}:{window}",
            AlertKind.AiLimit,
            AlertArea.Ai,
            used >= 100 ? AlertSeverity.Critical : AlertSeverity.Warning,
            "Limite de IA quase no fim",
            $"{provider.Provider}: {text}% do {label}.",
            "Um limite de IA está quase no fim.")
        {
            Explanation =
                $"Por que o aviso: o uso de {provider.Provider} chegou a {text}% do {label}, acima dos {rules.AiLimitPercent.ToString("0", CultureInfo.InvariantCulture)}% que disparam o alerta. "
                + "Ao chegar a 100%, o serviço bloqueia novas mensagens até a janela do limite reiniciar. "
                + "O que fazer: espere a janela reiniciar ou reduza o uso. A aba IA mostra quando cada limite reinicia; o aviso some quando o uso volta a ficar abaixo do limite.",
        });
    }

    private static void AddSites(List<AppAlert> alerts, SitesOverview sites, AlertSettings rules)
    {
        foreach (SiteOverview site in sites.Sites)
        {
            if (site.LastCheck is { IsUp: false })
            {
                alerts.Add(new AppAlert(
                    $"site-down:{site.SiteId}",
                    AlertKind.SiteDown,
                    AlertArea.Sites,
                    AlertSeverity.Critical,
                    "Site fora do ar",
                    $"{site.Name} não respondeu à última verificação.",
                    "Um site está fora do ar.")
                {
                    Explanation =
                        $"Por que o aviso: a última verificação de disponibilidade de {site.Name} não teve resposta válida (erro, tempo esgotado ou falha de conexão). "
                        + "O Allstats testa o endereço do site de tempos em tempos e avisa na primeira falha. "
                        + "O que fazer: abra o site para confirmar e confira a hospedagem. O aviso some na próxima verificação que responder.",
                });
            }

            if (site.CertificateDaysLeft is { } days && days < rules.CertificateDays)
            {
                string when = days switch
                {
                    < 0 => "venceu",
                    0 => "vence hoje",
                    1 => "vence amanhã",
                    _ => $"vence em {days} dias",
                };
                alerts.Add(new AppAlert(
                    $"cert:{site.SiteId}",
                    AlertKind.CertificateExpiring,
                    AlertArea.Sites,
                    days <= 3 ? AlertSeverity.Critical : AlertSeverity.Warning,
                    "Certificado vencendo",
                    $"{site.Name}: o certificado {when}.",
                    "Um certificado está perto de vencer.")
                {
                    Explanation =
                        $"Por que o aviso: o certificado HTTPS de {site.Name} {when}, e o Allstats avisa com menos de {rules.CertificateDays} dias. "
                        + "Com o certificado vencido, os navegadores mostram um erro de segurança e muitos visitantes desistem do site. "
                        + "O que fazer: renove o certificado ou confira se a renovação automática está funcionando. O aviso some quando o site passar a mostrar o certificado novo.",
                });
            }
        }
    }

    private static void AddGoogleSignIn(List<AppAlert> alerts, AlertInput input, AllstatsSettings settings)
    {
        if (settings.GetSource(SourceIds.Health).Enabled
            && input.Statuses.TryGetValue(SourceIds.Health, out SourceStatus? status)
            && status is { State: SourceState.Error, LastErrorKind: CollectorErrorKind.Unauthorized })
        {
            alerts.Add(new AppAlert(
                "google-signin",
                AlertKind.GoogleSignIn,
                AlertArea.Health,
                AlertSeverity.Critical,
                "Entre de novo no Google",
                "O login do Google expirou: a saúde não atualiza até você entrar de novo, em Configurações.",
                "É preciso entrar de novo no Google.")
            {
                Explanation =
                    "Por que o aviso: o Google recusou o login guardado, que expirou ou foi revogado (no modo Teste da tela de consentimento ele vence a cada 7 dias). "
                    + "Os dados de saúde já guardados continuam aparecendo, mas nada novo chega. "
                    + "O que fazer: em Configurações → Saúde (Google), clique em Entrar com Google e deixe todas as permissões marcadas. O aviso some na primeira coleta depois do login.",
            });
        }
    }

    private static void AddStravaSignIn(List<AppAlert> alerts, AlertInput input, AllstatsSettings settings)
    {
        if (settings.GetSource(SourceIds.Strava).Enabled
            && input.Statuses.TryGetValue(SourceIds.Strava, out SourceStatus? status)
            && status is { State: SourceState.Error, LastErrorKind: CollectorErrorKind.Unauthorized })
        {
            alerts.Add(new AppAlert(
                "strava-signin",
                AlertKind.StravaSignIn,
                AlertArea.Health,
                AlertSeverity.Warning,
                "Entre de novo no Strava",
                "O login do Strava expirou: os treinos não atualizam até você entrar de novo, em Configurações.",
                "É preciso entrar de novo no Strava.")
            {
                Explanation =
                    "Por que o aviso: o Strava recusou o login guardado, que foi revogado (por exemplo em Configurações → Meus apps no site do Strava) ou deixou de valer. "
                    + "Os treinos já guardados continuam aparecendo na aba Saúde, mas nada novo chega. "
                    + "O que fazer: em Configurações → Treinos (Strava), clique em Entrar com Strava e deixe marcada a leitura de todas as atividades. O aviso some na primeira coleta depois do login.",
            });
        }
    }

    private static void AddStale(List<AppAlert> alerts, AlertInput input, AllstatsSettings settings, AlertSettings rules, DateTimeOffset now)
    {
        foreach (string sourceId in SourceIds.All)
        {
            if (!settings.GetSource(sourceId).Enabled
                || !input.Statuses.TryGetValue(sourceId, out SourceStatus? status)
                || status.State is SourceState.Disabled or SourceState.NotConfigured
                || status is { State: SourceState.Error, LastErrorKind: CollectorErrorKind.Unauthorized }
                || status.LastSuccessAt is not { } last
                || !input.Intervals.TryGetValue(sourceId, out TimeSpan interval))
            {
                continue;
            }

            TimeSpan limit = interval * rules.StaleIntervalMultiplier;
            TimeSpan silence = now - last;
            if (silence <= limit)
            {
                continue;
            }

            (AlertArea area, string name) = Describe(sourceId);
            alerts.Add(new AppAlert(
                $"stale:{sourceId}",
                AlertKind.StaleCollection,
                area,
                AlertSeverity.Warning,
                "Coleta atrasada",
                $"{name} não atualiza {Elapsed(silence)}.",
                "Uma fonte está sem atualizar.")
            {
                Explanation =
                    $"Por que o aviso: a última coleta bem-sucedida de {name} foi {Elapsed(silence)}, e o normal é a cada {Every(interval)}. "
                    + $"O Allstats avisa depois de {rules.StaleIntervalMultiplier.ToString("0.#", CultureInfo.InvariantCulture)} intervalos sem sucesso, então os números dessa área podem estar desatualizados. "
                    + "O que fazer: veja o estado da fonte em Configurações (pode ser a internet, um login ou o serviço fora do ar) e use Atualizar agora na aba. O aviso some na próxima coleta que der certo.",
            });
        }
    }

    private static (AlertArea Area, string Name) Describe(string sourceId) => sourceId switch
    {
        SourceIds.Ai => (AlertArea.Ai, "Uso de IA"),
        SourceIds.Finance => (AlertArea.Finance, "Finanças"),
        SourceIds.SitesAnalytics => (AlertArea.Sites, "Acessos dos sites"),
        SourceIds.SitesUptime => (AlertArea.Sites, "Disponibilidade dos sites"),
        SourceIds.Strava => (AlertArea.Health, "Treinos (Strava)"),
        _ => (AlertArea.Health, "Saúde"),
    };

    private static string PtDate(string day) => DayKey.Parse(day).ToString("dd/MM", CultureInfo.InvariantCulture);

    private static string Every(TimeSpan interval)
    {
        if (interval < TimeSpan.FromHours(1))
        {
            return $"{(int)Math.Round(interval.TotalMinutes)} min";
        }

        if (interval < TimeSpan.FromDays(1))
        {
            int hours = (int)Math.Round(interval.TotalHours);
            return hours == 1 ? "1 hora" : $"{hours} horas";
        }

        int days = (int)Math.Round(interval.TotalDays);
        return days == 1 ? "1 dia" : $"{days} dias";
    }

    private static string Elapsed(TimeSpan span)
    {
        if (span < TimeSpan.FromHours(1))
        {
            return $"há {(int)span.TotalMinutes} min";
        }

        if (span < TimeSpan.FromDays(1))
        {
            return $"há {(int)span.TotalHours} h";
        }

        int days = (int)span.TotalDays;
        return days == 1 ? "há 1 dia" : $"há {days} dias";
    }
}
