namespace Lumen.Models;

public sealed class AppSettings
{
    public string SelectedStrategy { get; set; } = "general (ALT11)";
    public bool RunAtStartup { get; set; }
    public bool AutoConnect { get; set; } = true;
    public bool MinimizeToTray { get; set; } = true;
}
