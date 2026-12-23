// SPDX-License-Identifier: GPL-2.0-only
using System.Windows;
using System.Windows.Controls;

namespace AmericasLauncher;

/// <summary>
/// Favourites on the Larp Based page: a star on each version card, and starred cards go to the top, as on the Launch
/// list. The ids are the Launch list's (AppConfig.FavoriteRunnerIds), so Vodka and Vodka-RDNA are starred on both pages.
/// </summary>
public partial class MainWindow
{
    private readonly Dictionary<string, Button> _cnfStars = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The version cards in their page order, with the id each one is starred under.</summary>
    private (Button Card, string Id)[] CnfFavoriteCards() =>
    [
        (CnfCardVodka, "vodka"),
        (CnfCardVodkaRdna, "vodka-rdna"),
        (CnfCardCommunity, "cnf:community"),
        (CnfCardAmd, "cnf:amd"),
        (CnfCardBogdy, "victory-bogdy"),
        (CnfCardLmb, "cnf:lmb"),
    ];

    private bool IsCnfFavorite(string id) => _config.FavoriteRunnerIds.Contains(id, StringComparer.OrdinalIgnoreCase);

    /// <summary>Adds the stars once, then shows each star's state and puts the starred cards first.</summary>
    private void ApplyCnfFavorites()
    {
        if (_config == null || CnfCardRow == null) return;
        var cards = CnfFavoriteCards().Where(c => c.Card != null).ToArray();
        if (_cnfStars.Count == 0)
        {
            foreach (var (card, id) in cards)
            {
                if (card.Content is not Grid grid) continue;
                var glyph = new TextBlock { FontSize = 14 };
                glyph.SetResourceReference(TextBlock.FontFamilyProperty, "Font.Icon");
                var star = new Button
                {
                    Style = CnfStarStyle(card), Tag = id, Width = 24, Height = 24,
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 6, 0), Content = glyph,
                };
                System.Windows.Automation.AutomationProperties.SetName(star, "Favourite");
                star.SetResourceReference(Control.FontFamilyProperty, "Font.Icon");
                star.Click += CnfStar_Click;
                Grid.SetColumnSpan(star, Math.Max(1, grid.ColumnDefinitions.Count));
                grid.Children.Add(star);
                _cnfStars[id] = star;
            }
        }
        foreach (var (_, id) in cards)
        {
            if (!_cnfStars.TryGetValue(id, out var star)) continue;
            var fav = IsCnfFavorite(id);
            if (star.Content is TextBlock glyph) glyph.Text = fav ? "\uE735" : "\uE734";
            star.DataContext = fav;   // the style makes a favourite star gold and always shown
            star.ToolTip = fav ? "Remove from favourites" : "Add to favourites";
        }
        ReorderCnfCards(cards);
    }

    /// <summary>Starred cards first, each group in its page order. Only when the row holds just these cards.</summary>
    private void ReorderCnfCards((Button Card, string Id)[] cards)
    {
        if (CnfCardRow.Children.Count != cards.Length) return;
        var order = cards.Where(c => IsCnfFavorite(c.Id)).Concat(cards.Where(c => !IsCnfFavorite(c.Id)))
            .Select(c => c.Card).ToList();
        for (var i = 0; i < order.Count; i++)
        {
            if (ReferenceEquals(CnfCardRow.Children[i], order[i])) continue;
            CnfCardRow.Children.Remove(order[i]);
            CnfCardRow.Children.Insert(i, order[i]);
        }
    }

    /// <summary>
    /// The Launch list's star, for a Larp Based card: hidden until the card is hovered, selected or focused, and always
    /// shown (gold) while the runner is a favourite. The card is the one the star sits in.
    /// </summary>
    private Style CnfStarStyle(Button card)
    {
        var style = new Style(typeof(Button), (Style)FindResource("CardStarButton"));
        var hover = new System.Windows.DataTrigger { Binding = new System.Windows.Data.Binding("IsMouseOver") { Source = card }, Value = true };
        hover.Setters.Add(new System.Windows.Setter(System.Windows.UIElement.OpacityProperty, 1.0));
        var focus = new System.Windows.DataTrigger { Binding = new System.Windows.Data.Binding("IsKeyboardFocusWithin") { Source = card }, Value = true };
        focus.Setters.Add(new System.Windows.Setter(System.Windows.UIElement.OpacityProperty, 1.0));
        var selected = new System.Windows.DataTrigger { Binding = new System.Windows.Data.Binding("Tag") { Source = card }, Value = "Selected" };
        selected.Setters.Add(new System.Windows.Setter(System.Windows.UIElement.OpacityProperty, 1.0));
        var favourite = new System.Windows.DataTrigger { Binding = new System.Windows.Data.Binding("."), Value = true };
        favourite.Setters.Add(new System.Windows.Setter(System.Windows.UIElement.OpacityProperty, 1.0));
        favourite.Setters.Add(new System.Windows.Setter(System.Windows.Controls.Control.ForegroundProperty, new System.Windows.DynamicResourceExtension("Accent.Gold")));
        style.Triggers.Add(hover);
        style.Triggers.Add(focus);
        style.Triggers.Add(selected);
        style.Triggers.Add(favourite);
        return style;
    }

    private void CnfStar_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;   // not a click on the card
        if (sender is not Button { Tag: string id }) return;

        var now = !IsCnfFavorite(id);
        _config.FavoriteRunnerIds.RemoveAll(x => SameId(x, id));
        if (now) _config.FavoriteRunnerIds.Add(id);
        _configService.Save(_config);

        // Vodka and Vodka-RDNA are Launch runners too: their star and place follow there as well.
        if (_profiles?.FirstOrDefault(p => SameId(p.Id, id)) is { } profile) profile.IsFavorite = now;
        RebuildLaunchList();
        ApplyCnfFavorites();
    }
}
