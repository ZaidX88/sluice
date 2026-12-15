using Avalonia.Controls;
using Avalonia.Interactivity;
using Sluice.Core.Profiles;
using Sluice.Desktop.Controls;

namespace Sluice.Desktop.Views;

public partial class RuleDialog : SluiceWindow
{
    private sealed record ActionChoice(string Text, RuleAction Action)
    {
        public override string ToString() => Text;
    }

    private sealed record DnsChoice(string Text, NameResolver? Resolver)
    {
        public override string ToString() => Text;
    }

    private readonly bool _isDefault;

    public Rule? Result { get; private set; }

    public RuleDialog() : this(null, Profile.CreateDefault()) { }   // designer

    public RuleDialog(Rule? existing, Profile profile)
    {
        InitializeComponent();
        _isDefault = existing?.IsDefault == true;
        Heading.Text = existing is null ? "Add rule" : "Edit rule";

        var choices = new List<ActionChoice>
        {
            new("Direct — connect without a tunnel", RuleAction.Direct),
            new("Block — refuse the connection", RuleAction.Block),
        };
        choices.AddRange(profile.Tunnels.Select(p => new ActionChoice(
            $"Tunnel — {p.Type.DisplayName()} {p}", RuleAction.ViaTunnel(p.Id))));
        choices.AddRange(profile.Chains.Select(c => new ActionChoice($"Chain — {c.Name}", RuleAction.ViaChain(c.Id))));
        ActionBox.ItemsSource = choices;

        var current = existing?.Action ?? (profile.Tunnels.Count > 0 ? RuleAction.ViaTunnel(profile.Tunnels[0].Id) : RuleAction.Direct);
        ActionBox.SelectedItem = choices.FirstOrDefault(c => c.Action.Type == current.Type && c.Action.TargetId == current.TargetId)
                                 ?? choices[0];

        var app = profile.Options.Resolve.Resolver == NameResolver.TunnelServer ? "the tunnel's server" : "public DNS";
        var dns = new List<DnsChoice>
        {
            new($"As in Settings (now {app})", null),
            new("Public DNS: Cloudflare, then Google", NameResolver.PublicDns),
            new("Cloudflare only (1.1.1.1)", NameResolver.Cloudflare),
            new("Google only (8.8.8.8)", NameResolver.Google),
            new("The tunnel's server", NameResolver.TunnelServer),
            new("My own DNS-over-HTTPS server", NameResolver.Custom),
        };
        DnsBox.ItemsSource = dns;
        DnsBox.SelectedItem = dns.FirstOrDefault(d => d.Resolver == existing?.Resolver) ?? dns[0];
        DnsUrlBox.Text = existing?.ResolverUrl ?? "";
        ActionBox.SelectionChanged += (_, _) => ShowDnsChoice();
        DnsBox.SelectionChanged += (_, _) => ShowDnsChoice();
        ShowDnsChoice();

        NameBox.Text = existing?.Name ?? "";
        AppsBox.Text = existing?.Applications ?? "";
        TargetsBox.Text = existing?.Targets ?? "";
        PortsBox.Text = existing?.Ports ?? "";

        if (_isDefault)
        {
            NameBox.IsEnabled = false;
            Conditions.IsVisible = false;
            DefaultNote.IsVisible = true;
        }
        Opened += (_, _) => { if (_isDefault) ActionBox.Focus(); else NameBox.Focus(); };
    }

    private void OnSave(object? sender, RoutedEventArgs e)
    {
        var name = (NameBox.Text ?? "").Trim();
        if (!_isDefault && name.Length == 0) { ShowError("Give the rule a name."); return; }
        if (!_isDefault && name.Equals("Default", StringComparison.OrdinalIgnoreCase)) { ShowError("\"Default\" is reserved for the catch-all rule."); return; }

        var dnsChoice = (DnsChoice)DnsBox.SelectedItem!;
        var dnsUrl = Clean(DnsUrlBox.Text);
        if (DnsPanel.IsVisible && dnsChoice.Resolver == NameResolver.Custom && !ResolveOptions.IsValidResolverUrl(dnsUrl))
        {
            ShowError("Enter your DNS server's https:// address, such as https://dns.example/dns-query.");
            return;
        }

        Result = new Rule
        {
            Name = name,
            Applications = Clean(AppsBox.Text),
            Targets = Clean(TargetsBox.Text),
            Ports = Clean(PortsBox.Text),
            Action = ((ActionChoice)ActionBox.SelectedItem!).Action,
            Resolver = dnsChoice.Resolver,
            ResolverUrl = dnsChoice.Resolver == NameResolver.Custom ? dnsUrl : null,
        };
        Close(true);
    }

    /// <summary>The DNS choice only matters for tunnels and chains.</summary>
    private void ShowDnsChoice()
    {
        DnsPanel.IsVisible = ActionBox.SelectedItem is ActionChoice { Action.Type: RuleActionType.Tunnel or RuleActionType.Chain };
        DnsUrlBox.IsVisible = DnsBox.SelectedItem is DnsChoice { Resolver: NameResolver.Custom };
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private void ShowError(string text)
    {
        ErrorText.Text = text;
        ErrorText.IsVisible = true;
    }
}
