using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.SpecialIcons;
using DesktopIconGrid.Core.Sync;
using DesktopIconGrid.Core.Voice;

namespace DesktopIconGrid.Core.Tests;

/// <summary>0.18.0 plan 42 WP3: what a Computer icon keeps of its PC, read as a card is, and how it follows the card.</summary>
public class ComputerIconsTests
{
    private static readonly string Id = new('a', 32);

    private static readonly DateTimeOffset When = new(2026, 12, 4, 6, 0, 0, TimeSpan.Zero);

    private static NeighborCard Card(string name = "Desk", DateTimeOffset? updated = null, params string[] addresses) =>
        new(Id, name, addresses.Length > 0 ? addresses : ["10.0.0.2", "fd00::2"], updated ?? When);

    /// <summary>A card's fields, its addresses as one text: a record or a tuple compares a list by reference.</summary>
    private static (string, string, string, DateTimeOffset?) Fields(NeighborCard? card) =>
        card is null ? default : (card.Id, card.Name, string.Join(' ', card.Addresses), card.Updated);

    [Fact]
    public void A_new_icon_is_named_as_the_PC_with_the_glyph_and_keeps_its_id_name_addresses_and_time()
    {
        var icon = ComputerIcons.Make(Card() with { Id = Id.ToUpperInvariant() });

        Assert.Equal((SpecialIconKinds.Computer, "Desk", BuiltInTextIcons.Computer), (icon.Kind, icon.Name, icon.TextIcon));
        Assert.Equal(Id, ComputerIcons.IdOf(icon));
        Assert.Equal("10.0.0.2 fd00::2", icon.GetSetting(ComputerIcons.AddressesKey));
        Assert.Equal("2026-12-04T06:00:00.0000000+00:00", icon.GetSetting(ComputerIcons.UpdatedKey));
        Assert.Equal(Fields(Card()), Fields(ComputerIcons.LastSeen(icon)));
        Assert.Equal(SymbolCatalog.Icon(SymbolCatalog.Find("")!), BuiltInTextIcons.Computer);
        Assert.Equal(BuiltInTextIcons.Computer, BuiltInTextIcons.For(SpecialIconKinds.Computer));
    }

    [Fact]
    public void What_arrives_with_a_synced_bar_is_read_by_the_cards_rules()
    {
        var icon = new SpecialIconItem { Kind = SpecialIconKinds.Computer, Name = "Desk" };
        Assert.Null(ComputerIcons.IdOf(icon));
        Assert.Null(ComputerIcons.LastSeen(icon));
        icon.SetSetting(ComputerIcons.DeviceIdKey, "not-an-id");
        Assert.Null(ComputerIcons.IdOf(icon));

        icon.SetSetting(ComputerIcons.DeviceIdKey, Id);
        icon.SetSetting(ComputerIcons.NameKey, "Bad‮name");
        icon.SetSetting(ComputerIcons.AddressesKey, "10.0.0.2 127.0.0.1 192.168.001.020 fe80::1 10.0.0.2 junk fd00::9");
        icon.SetSetting(ComputerIcons.UpdatedKey, "yesterday");
        Assert.Equal(Fields(new NeighborCard(Id, Id[..8], ["10.0.0.2", "fd00::9"], null)), Fields(ComputerIcons.LastSeen(icon)));

        var other = new SpecialIconItem { Kind = SpecialIconKinds.SendToDevice, Name = "Send" };
        other.SetSetting(ComputerIcons.DeviceIdKey, Id);
        Assert.Null(ComputerIcons.IdOf(other)); // only a Computer icon stands for a PC here
    }

    [Fact]
    public void The_icon_follows_its_PCs_card_but_not_another_and_keeps_a_caption_the_user_gave()
    {
        var icon = ComputerIcons.Make(Card());
        icon.Name = "My desk";

        Assert.False(ComputerIcons.Follow(icon, Card())); // nothing new
        Assert.False(ComputerIcons.Follow(icon, Card("Other") with { Id = new string('b', 32) }));

        Assert.True(ComputerIcons.Follow(icon, Card("Study", When.AddHours(1), "10.0.0.9")));
        Assert.Equal(Fields(Card("Study", When.AddHours(1), "10.0.0.9")), Fields(ComputerIcons.LastSeen(icon)));
        Assert.Equal("My desk", icon.Name);

        Assert.True(ComputerIcons.Follow(icon, Card("Study", When.AddHours(2), "10.0.0.9"))); // only the time
        Assert.True(ComputerIcons.Follow(icon, new NeighborCard(Id, "Study", [], null)));
        Assert.Null(icon.GetSetting(ComputerIcons.AddressesKey));
        Assert.Null(icon.GetSetting(ComputerIcons.UpdatedKey));
    }

    [Fact]
    public void The_caption_follows_a_renamed_PC_while_it_is_the_PCs_old_name()
    {
        // Review 57 Q2: one name for each PC, as a Send to PC icon's caption (0.14.0 A3); a caption the user gave stays.
        var icon = ComputerIcons.Make(Card());
        Assert.True(ComputerIcons.Follow(icon, Card("Study")));
        Assert.Equal("Study", icon.Name);
        Assert.True(ComputerIcons.Follow(icon, Card("Study", When.AddHours(1), "10.0.0.9"))); // not renamed: the caption stays as it is
        Assert.Equal("Study", icon.Name);

        icon.Name = "Upstairs";
        Assert.True(ComputerIcons.Follow(icon, Card("Den")));
        Assert.Equal(("Upstairs", "Den"), (icon.Name, ComputerIcons.LastSeen(icon)!.Name));
    }

    [Fact]
    public void Its_name_is_a_phrase_for_the_voice()
    {
        var layout = new LauncherLayout { Items = [ComputerIcons.Make(Card())] };
        var vocabulary = VoiceVocabulary.Build(LauncherModel.FromLayout(layout), ["顯示列"], ["隱藏列"]);
        Assert.Contains("Desk", vocabulary.Phrases);
    }
}
