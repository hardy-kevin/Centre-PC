using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CentrePC.Core;

namespace CentrePC;

/// <summary>
/// « Votre avis » : la fonction préférée, les améliorations prévues qui intéressent l'utilisateur (liste du catalogue
/// signé, en mots simples) et un lien vers le forum d'idées du projet. Seuls des identifiants fixes partent, avec
/// l'accord aux retours anonymes ; aucun texte libre n'est demandé dans l'application.
/// </summary>
public partial class MainWindow
{
    private void Opinions_Click(object sender, RoutedEventArgs e) => OpenOpinions();

    private void OpenOpinions()
    {
        CloseDeviceTest();
        _testKind = "opinions";
        DeviceTestHost.Children.Clear();
        DeviceTestTitle.Text = Loc.T("Opinions.Title");
        BuildOpinions();
        DeviceTestOverlay.Visibility = Visibility.Visible;
        Focus();
    }

    private void BuildOpinions()
    {
        var cfg = Settings.Current;
        DeviceTestHost.Children.Add(TestText(Loc.T("Opinions.Intro"), 13.5, subtle: false));

        // Sans accord aux retours : les choix restent sur le PC, et on dit comment les partager
        if (!Feedback.Enabled)
        {
            var note = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
            var text = TestText(Loc.T(Feedback.Available ? "Opinions.NotShared" : "Opinions.NotAvailable"), 12.5);
            text.Margin = new Thickness(0, 0, 12, 0);
            text.MaxWidth = 620;
            note.Children.Add(text);
            if (Feedback.Available)
                note.Children.Add(TestButton("\uE713", Loc.T("Opinions.OpenSettings"), () => { CloseDeviceTest(); NavSettings.IsChecked = true; }));
            DeviceTestHost.Children.Add(note);
        }

        // Fonction préférée : une seule, qu'on peut changer ou retirer
        DeviceTestHost.Children.Add(Section(Loc.T("Opinions.FavoriteTitle")));
        var items = Evolutions.Favorites.Select(f => (Loc.T(f.Key), (object)f.Id)).ToList();
        DeviceTestHost.Children.Add(Choices(items, cfg.OpinionFavorite, v =>
        {
            cfg.OpinionFavorite = (string)v;
            Settings.Save();
            Feedback.RecordFavorite(cfg.OpinionFavorite);
            ShowToast(Loc.T(Feedback.Enabled ? "Opinions.Thanks" : "Opinions.SavedHere"));
        }));

        // Améliorations prévues : cocher ce qui intéresse
        DeviceTestHost.Children.Add(Section(Loc.T("Opinions.NextTitle")));
        DeviceTestHost.Children.Add(TestText(Loc.T("Opinions.NextIntro"), 12.5));
        var list = Evolutions.Current;
        if (list.Count == 0) DeviceTestHost.Children.Add(TestText(Loc.T("Opinions.NextEmpty"), 12.5));
        foreach (var item in list) DeviceTestHost.Children.Add(EvolutionCard(item, cfg));

        // Idées libres : sur le forum public du projet, écrites par l'utilisateur lui-même
        DeviceTestHost.Children.Add(Section(Loc.T("Opinions.IdeaTitle")));
        DeviceTestHost.Children.Add(TestText(Loc.T("Opinions.IdeaIntro"), 12.5));
        DeviceTestHost.Children.Add(TestButton("\uE8A7", Loc.T("Opinions.IdeaButton"), () =>
        {
            try { Process.Start(new ProcessStartInfo(Evolutions.IdeasUrl) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Error("Votre avis : ouverture du forum", ex); }
        }));
    }

    private Border EvolutionCard(EvolutionItem item, Config cfg)
    {
        var interested = cfg.OpinionInterests?.Contains(item.Id) == true;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var text = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
        var head = new WrapPanel();
        head.Children.Add(new TextBlock { Text = Evolutions.Text(item.Titre), FontWeight = FontWeights.SemiBold, FontSize = 14, Margin = new Thickness(0, 0, 10, 2) });
        head.Children.Add(StateBadge(item));
        text.Children.Add(head);
        var detail = Evolutions.Text(item.Detail);
        if (detail.Length > 0)
            text.Children.Add(new TextBlock { Text = detail, Style = (Style)FindResource("Subtle"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap });
        grid.Children.Add(text);

        // Fait : rien à voter. Sinon une case « Ça m'intéresse », lue avec le titre par le lecteur d'écran.
        if (item.Etat != "fait")
        {
            var box = new CheckBox { Content = Loc.T("Opinions.Interested"), IsChecked = interested, VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(box, Loc.F("Opinions.InterestedName", Evolutions.Text(item.Titre)));
            void Set(bool on)
            {
                cfg.OpinionInterests ??= new();
                cfg.OpinionInterests.Remove(item.Id);
                if (on) cfg.OpinionInterests.Add(item.Id);
                Settings.Save();
                Feedback.RecordInterest(item.Id, on);
            }
            box.Checked += (_, _) => Set(true);
            box.Unchecked += (_, _) => Set(false);
            Grid.SetColumn(box, 1);
            grid.Children.Add(box);
        }
        return new Border
        {
            Background = (Brush)FindResource("Surface2"), CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 10, 14, 10),
            Margin = new Thickness(0, 0, 0, 8), MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left, Child = grid
        };
    }

    /// <summary>État écrit en toutes lettres (jamais la couleur seule).</summary>
    private Border StateBadge(EvolutionItem item)
    {
        var (label, color) = item.Etat switch
        {
            "en-cours" => (Loc.T("Opinions.State.InProgress"), "#3B82F6"),
            "fait" => (item.Version != null ? Loc.F("Opinions.State.DoneIn", item.Version) : Loc.T("Opinions.State.Done"), "#22C55E"),
            _ => (Loc.T("Opinions.State.Planned"), "#8B8B99"),
        };
        var brush = (Brush)new BrushConverter().ConvertFromString(color);
        return new Border
        {
            BorderBrush = brush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(7, 1, 7, 1),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 2),
            Child = new TextBlock { Text = label, FontSize = 11, Foreground = brush }
        };
    }
}
