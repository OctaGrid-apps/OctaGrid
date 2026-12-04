using OctaGrid.Agent.Core.Extensions;
using OctaGrid.Client.Services;

namespace OctaGrid.Client.Desktop.Services;

/// <summary>In Local mode the agent runs in this app, so this app's Developer mode setting is the agent's.</summary>
public sealed class SettingsDeveloperModePolicy : IDeveloperModePolicy
{
    private readonly IAppSettingsStore _settings;

    public SettingsDeveloperModePolicy(IAppSettingsStore settings)
    {
        _settings = settings;
    }

    public bool IsDeveloperModeAllowed => _settings.ClientSettings.IsDeveloperMode;
}
