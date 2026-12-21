using FesticalDoomsday.Client.Models;

namespace FesticalDoomsday.Client.Views;

/// <summary>Compatibility alias for existing integrations; new UI uses AutoFarmSettingsWindow.</summary>
public sealed class AutoFarmWindow : AutoFarmSettingsWindow
{
    public AutoFarmWindow() : this(null)
    {
    }

    public AutoFarmWindow(AccountSession? account) : base(account)
    {
    }
}
