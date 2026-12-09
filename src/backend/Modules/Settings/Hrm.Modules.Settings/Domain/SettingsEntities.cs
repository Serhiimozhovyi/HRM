using Hrm.Platform.Domain;

namespace Hrm.Modules.Settings.Domain;

public sealed class FeatureToggle : Entity
{
    public string Key { get; private set; } = "";
    public string Ticket { get; private set; } = "";
    public string Title { get; private set; } = "";
    public string Purpose { get; private set; } = "";
    public bool Enabled { get; private set; }

    private FeatureToggle() { }

    public FeatureToggle(string key, string ticket, string title, string purpose, bool enabled)
    {
        Key = key;
        Ticket = ticket;
        Title = title;
        Purpose = purpose;
        Enabled = enabled;
    }

    public void SetEnabled(bool enabled) => Enabled = enabled;
}

public sealed class Setting : Entity
{
    public string Key { get; private set; } = "";
    public string Value { get; private set; } = "";

    private Setting() { }

    public Setting(string key, string value)
    {
        Key = key;
        Value = value;
    }

    public void Set(string value) => Value = value;
}
