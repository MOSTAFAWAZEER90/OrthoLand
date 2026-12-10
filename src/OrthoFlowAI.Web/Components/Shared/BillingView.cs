using OrthoFlowAI.Application.DTOs;
using OrthoFlowAI.Web.Localization;

namespace OrthoFlowAI.Web.Components.Shared;

/// <summary>How a clinic's payment state is worded and coloured on the site owner's pages.</summary>
public static class BillingView
{
    public static string Text(Lang l, string state) => state switch
    {
        BillingStates.Paid => l["Has paid"],
        BillingStates.Trial => l["Free trial"],
        BillingStates.Grace => l["Extra days"],
        BillingStates.Unpaid => l["Not paid"],
        _ => l["Stopped"],
    };

    /// <summary>The CSS class of the state's colour (see "bill-" in app.css).</summary>
    public static string Css(string state) => "bill-" + state.ToLowerInvariant();

    public static string Icon(string state) => state switch
    {
        BillingStates.Paid => MudBlazor.Icons.Material.Filled.CheckCircle,
        BillingStates.Trial => MudBlazor.Icons.Material.Filled.HourglassTop,
        BillingStates.Grace => MudBlazor.Icons.Material.Filled.MoreTime,
        BillingStates.Unpaid => MudBlazor.Icons.Material.Filled.Error,
        _ => MudBlazor.Icons.Material.Filled.Block,
    };

    /// <summary>"until 12/01/2027" while open, "ended 3 days ago" once closed.</summary>
    public static string Until(Lang l, ClinicBilling b)
    {
        if (b.EndsAt is not { } end) return "";
        var date = end.ToString("dd/MM/yyyy");
        return b.State switch
        {
            BillingStates.Unpaid => l.Format("ended {0}", date),
            BillingStates.Paid when b.DaysLeft < 0 => l.Format("ended {0}", date),
            _ => l.Format("until {0}", date),
        };
    }

    public static string PaidWith(Lang l, string? way) => way switch
    {
        "Cash" => l["Cash"],
        "InstaPay" => "InstaPay",
        "Wallet" or "wallet" => l["Mobile wallet"],
        "BankTransfer" => l["Bank transfer"],
        "card" => l["Card"],
        _ => way ?? "",
    };
}
