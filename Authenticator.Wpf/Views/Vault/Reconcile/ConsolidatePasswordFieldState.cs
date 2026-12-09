namespace Authenticator;

/// <summary>Tag on consolidate password TextBoxes so Reveal can toggle masked ↔ plain.</summary>
internal sealed class ConsolidatePasswordFieldState
{
    public string Plain { get; set; } = "";
}
