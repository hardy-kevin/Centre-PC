using System.Globalization;
using System.Net;
using System.Text;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CentrePC.Core;

namespace CentrePC;

/// <summary>
/// Photographie de tous les écrans (outil de développement, lancé par Outils\capture-ecrans.ps1 depuis l'Atelier) :
/// si le fichier « capture-ecrans » existe dans le cache, Centre PC parcourt chaque page (en défilant jusqu'en bas),
/// chaque fenêtre superposée, chaque test et le lanceur, à deux tailles d'écran, et relève les textes coupés.
/// Mode « complet » : lance aussi la recherche des mises à jour (sans rien installer), les mesures du disque et
/// d'Internet et un bilan Express, pour photographier les écrans de progression et de résultat.
/// Aucun réglage n'est enregistré ; Centre PC se ferme à la fin (le script le relance s'il était ouvert).
/// Images, galerie (index.html) et relevé (ecrans.txt) : %LOCALAPPDATA%\CentrePC\Cache\CapturesEcrans.
/// </summary>
public partial class MainWindow
{
    private static readonly (int Width, int Height, string Label)[] TourSizes =
    {
        (1366, 728, "portable 1366 × 768"),
        (1920, 1040, "écran 1920 × 1080"),
    };

    private string _tourDir;
    private string _tourSize;
    private int _tourIndex;
    private readonly StringBuilder _tourReport = new();
    private readonly List<(string Size, string File, string Title)> _tourShots = new();
    private readonly HashSet<string> _tourClipped = new();

    private async void CaptureScreensIfRequested()
    {
        var flag = Path.Combine(DataLocation.CacheDir, "capture-ecrans");
        if (!File.Exists(flag)) return;
        string mode;
        try { mode = File.ReadAllText(flag).Trim(); File.Delete(flag); } catch { return; }
        bool full = mode.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Equals("complet", StringComparison.OrdinalIgnoreCase) == true;
        _tourDir = Path.Combine(DataLocation.CacheDir, "CapturesEcrans");
        _appUpdating = true;   // pas de mise à jour de Centre PC pendant la photographie
        var started = DateTime.Now;
        try
        {
            Directory.CreateDirectory(_tourDir);
            foreach (var old in Directory.GetFiles(_tourDir)) File.Delete(old);
            Log.Info("Photographie de tous les écrans (" + (full ? "complet" : "rapide") + ", langue " + Loc.Language + ")");
            _tourReport.AppendLine("Langue : " + Loc.Language);
            await Task.Delay(5000);   // fin du chargement
            WindowState = WindowState.Normal;
            for (int i = 0; i < TourSizes.Length; i++)
            {
                var (w, h, label) = TourSizes[i];
                Width = Math.Max(w, MinWidth);
                Height = Math.Max(h, MinHeight);
                _tourSize = $"{w}x{h}";
                _tourClipped.Clear();
                _tourReport.AppendLine($"== {w} × {h} ({label})");
                await TourScreensAsync(withLauncher: i == 0);
            }
            if (full)
            {
                var (w, h, _) = TourSizes[0];
                Width = Math.Max(w, MinWidth);
                Height = Math.Max(h, MinHeight);
                _tourSize = $"{w}x{h}";
                _tourClipped.Clear();
                _tourReport.AppendLine($"== Actions lancées automatiquement ({w} × {h})");
                await TourActionsAsync();
            }
        }
        catch (Exception ex)
        {
            _tourReport.AppendLine("Erreur : " + ex.GetType().Name + " " + ex.Message);
            Log.Error("Photographie des écrans", ex);
        }
        _tourReport.AppendLine($"== {_tourShots.Count} images en {(DateTime.Now - started).TotalMinutes:0.0} min");
        try { WriteTourGallery(); } catch (Exception ex) { _tourReport.AppendLine("Galerie : " + ex.Message); }
        // Écrit en dernier : le script attend ce fichier
        try { File.WriteAllText(Path.Combine(_tourDir, "ecrans.txt"), _tourReport.ToString()); } catch { }
        // Séance de photographie terminée : Centre PC se ferme sans rien enregistrer de plus
        try { CloseTourOverlays(); } catch { }
        App.ReleaseInstanceLock();
        _quitting = true;
        Application.Current.Shutdown();
    }

    // ------------------------------------------------------------------ écrans (sans rien lancer)
    private async Task TourScreensAsync(bool withLauncher)
    {
        // Pages du menu
        var navs = new (System.Windows.Controls.Primitives.ToggleButton Nav, string Name)[]
        {
            (NavApps, "Applications"), (NavDesktop, "Bureau"), (NavDocuments, "Documents"),
            (NavUpdates, "Mises à jour"), (NavDevices, "Périphériques"), (NavSettings, "Réglages")
        };
        var pages = Pages;
        for (int i = 0; i < navs.Length; i++)
        {
            await TourStepAsync("Page " + navs[i].Name, async () =>
            {
                navs[i].Nav.IsChecked = true;
                await TourSettleAsync(2000);   // fin de l'animation d'apparition de la page
                await TourShotScrolledAsync(pages[i], "Page " + navs[i].Name);
            });
        }

        // Accueil : présentation, conditions (première fois et mise à jour), réglages recommandés
        await TourStepAsync("Accueil", async () =>
        {
            OpenWelcome(update: false, replay: true);
            await TourSettleAsync(600);
            await TourShotAsync("Accueil · présentation");
            ShowTerms(update: false);
            await TourSettleAsync(600);
            await TourShotScrolledAsync(WelcomeTermsPanel, "Accueil · conditions");
            ShowTerms(update: true);
            await TourSettleAsync(600);
            await TourShotAsync("Accueil · conditions modifiées");
            WelcomeIntroPanel.Visibility = Visibility.Collapsed;
            WelcomeTermsPanel.Visibility = Visibility.Collapsed;
            WelcomeSetupPanel.Visibility = Visibility.Visible;
            RefreshSetupKeys();
            UpdateSetupDone();
            await TourSettleAsync(600);
            await TourShotScrolledAsync(WelcomeSetupPanel, "Accueil · réglages recommandés");
        });

        // Lecture des conditions depuis les Réglages
        foreach (var (anchor, name) in new[] { ((string)null, "conditions"), ("confidentialite", "confidentialité"), ("pro", "usage professionnel") })
            await TourStepAsync("Lecture des conditions · " + name, async () =>
            {
                OpenTermsViewer(anchor);
                await TourSettleAsync(800);
                await TourShotAsync("Lecture des conditions · " + name);
            });

        // Proposition d'accès rapide (textes seulement : aucun raccourci n'est choisi ni enregistré)
        foreach (var startupOnly in new[] { false, true })
            await TourStepAsync("Accès rapide", async () =>
            {
                _offerStartupOnly = startupOnly;
                FillQuickOffer();
                QuickOfferOverlay.Visibility = Visibility.Visible;
                await TourSettleAsync(600);
                await TourShotAsync(startupOnly ? "Proposition · démarrer avec Windows" : "Proposition · accès rapide");
            });

        // Nouvelle version de Centre PC (version fictive, rien n'est téléchargé)
        await TourStepAsync("Nouvelle version", async () =>
        {
            var saved = _latest;
            var cur = AppUpdater.Current;
            _latest = new ReleaseInfo
            {
                Version = new Version(cur.Major, cur.Minor, Math.Max(cur.Build, 0) + 1),
                Notes = Loc.Language == "en"
                    ? "- Sample new feature, for the screenshot\n- Second new feature, a bit longer to check that the text wraps"
                    : "- Exemple de nouveauté, pour la photographie de l'écran\n- Deuxième nouveauté, un peu plus longue pour vérifier le retour à la ligne du texte"
            };
            try
            {
                ShowAppUpdateOverlay();
                await TourSettleAsync(600);
                await TourShotAsync("Nouvelle version de Centre PC");
            }
            finally { _latest = saved; }
        });

        // Catégories
        await TourStepAsync("Catégorie", async () =>
        {
            OpenThemeEditor(null);
            await TourSettleAsync(600);
            await TourShotAsync("Nouvelle catégorie");
            var first = Settings.Current.Categories?.FirstOrDefault()?.Name;
            if (first != null)
            {
                OpenThemeEditor(first);
                await TourSettleAsync(600);
                await TourShotAsync("Modifier une catégorie");
            }
        });

        // Saisie d'un nom
        await TourStepAsync("Saisie", async () =>
        {
            _ = PromptAsync(Loc.T("Common.Rename"), Loc.T("Common.NewName"), Loc.Language == "en" ? "Example" : "Exemple", null);
            await TourSettleAsync(500);
            await TourShotAsync("Saisie d'un nom");
            PromptCancel_Click(this, null);
        });

        // Tri des applications, gestion des applications
        await TourStepAsync("Tri des applications", async () =>
        {
            OpenSorter(includeSkipped: true);
            await TourSettleAsync(800);
            if (SorterOverlay.Visibility == Visibility.Visible) await TourShotAsync("Tri des applications");
            else _tourReport.AppendLine("  Tri des applications : aucune application à trier, écran non affiché");
        });
        await TourStepAsync("Vérifier les catégories", async () =>
        {
            OpenSorter(includeSkipped: false, review: true);
            await TourSettleAsync(800);
            if (SorterOverlay.Visibility == Visibility.Visible) await TourShotAsync("Vérifier les catégories");
        });
        foreach (var obsolete in new[] { false, true })
            await TourStepAsync("Gérer les applications", async () =>
            {
                OpenManager(null, obsolete);
                await TourSettleAsync(1500);
                if (obsolete && !_managerObsolete) { _tourReport.AppendLine("  Gérer les applications · obsolètes : aucune application obsolète, écran identique non photographié"); return; }
                await TourShotScrolledAsync(ManagerOverlay, obsolete ? "Gérer les applications · obsolètes" : "Gérer les applications");
            });

        // Documents : plan de rangement, rangé récemment, tri un par un
        await TourStepAsync("Plan de rangement", async () =>
        {
            ShowPlanOverlay();
            await TourSettleAsync(1500);
            await TourShotAsync("Plan de rangement");
        });
        await TourStepAsync("Rangé récemment", async () =>
        {
            ShowReviewOverlay();
            await TourSettleAsync(1000);
            await TourShotScrolledAsync(DocPlanOverlay, "Rangé récemment");
        });
        await TourStepAsync("Ranger les fichiers", async () =>
        {
            var pending = await Task.Run(() => DocumentLibrary.Pending());
            if (pending.Count == 0) { _tourReport.AppendLine("  Ranger les fichiers : aucun fichier à ranger, écran non affiché"); return; }
            OpenDocSorter(pending);
            await TourSettleAsync(1200);
            await TourShotAsync("Ranger les fichiers");
        });

        // Tests et outils (état de départ : rien n'est lancé ; le test de l'écran, plein écran, n'est pas photographié)
        foreach (var (key, title, _, _, _) in TestTools.Where(t => t.key != "screen"))
            await TourStepAsync("Test " + title, async () =>
            {
                OpenDeviceTest(key);
                await TourSettleAsync(1500);
                await TourShotScrolledAsync(DeviceTestOverlay, "Outil · " + title);
                CloseDeviceTest();
            });

        await TourStepAsync("Votre avis", async () =>
        {
            OpenOpinions();
            await TourSettleAsync(1200);
            await TourShotScrolledAsync(DeviceTestOverlay, "Votre avis");
            CloseDeviceTest();
        });

        // Lanceur (fenêtre à part)
        if (withLauncher)
            await TourStepAsync("Lanceur", async () =>
            {
                var launcher = _launcher ?? new LauncherWindow(() => _apps.Where(a => !Settings.IsHidden(a.Name)), Launch, ShowMainWindow) { Capture = CaptureFromLauncher, RunAction = RunLauncherAction };
                try
                {
                    launcher.ShowLauncher(nearTray: false);
                    await TourSettleAsync(1000);
                    if (launcher.Content is FrameworkElement root) TourSave(root, "Lanceur");
                    launcher.HideLauncher();
                }
                finally { if (!ReferenceEquals(launcher, _launcher)) launcher.Close(); }
                Activate();
            });
    }

    // ------------------------------------------------------------------ actions lancées automatiquement (mode complet)
    private async Task TourActionsAsync()
    {
        // Recherche des mises à jour : rien n'est installé
        await TourStepAsync("Recherche des mises à jour", async () =>
        {
            NavUpdates.IsChecked = true;
            await TourSettleAsync(800);
            Scan_Click(this, null);
            await TourSettleAsync(3000);
            if (!ScanButton.IsEnabled) await TourShotAsync("Mises à jour · recherche en cours");
            await TourWaitAsync(() => ScanButton.IsEnabled, TimeSpan.FromMinutes(6));
            await TourSettleAsync(1500);
            await TourShotScrolledAsync(PageUpdates, "Mises à jour · après la recherche");
        });

        // Mesures du disque et d'Internet
        foreach (var (key, name) in new[] { ("disk", "Vitesse du disque"), ("net", "Vitesse d'Internet") })
            await TourStepAsync(name, async () =>
            {
                OpenDeviceTest(key);
                await TourSettleAsync(1200);
                var go = TourFindButton(DeviceTestHost, "Lancer la mesure");
                if (go == null) { _tourReport.AppendLine($"  {name} : bouton « Lancer la mesure » introuvable"); CloseDeviceTest(); return; }
                TourPress(go);
                await TourSettleAsync(5000);
                await TourShotScrolledAsync(DeviceTestOverlay, name + " · en cours");
                await TourWaitAsync(() => TourFindButton(DeviceTestHost, "Lancer la mesure") is { IsEnabled: true }, TimeSpan.FromMinutes(4));
                await TourSettleAsync(1500);
                await TourShotScrolledAsync(DeviceTestOverlay, name + " · résultat");
                CloseDeviceTest();
            });

        // Bilan Express, sans outil de mesure tiers
        await TourStepAsync("Bilan Express", async () =>
        {
            _ckPlan = CkPlan.For("Express");
            _benchManaged = false;
            OpenDeviceTest("checkup");
            await TourSettleAsync(1200);
            StartCheckup();
            await TourSettleAsync(20000);
            await TourShotScrolledAsync(DeviceTestOverlay, "Bilan · en cours");
            bool done = await TourWaitAsync(() => TourFindButton(DeviceTestHost, "Nouveau bilan") != null, TimeSpan.FromMinutes(30));
            await TourSettleAsync(2000);
            await TourShotScrolledAsync(DeviceTestOverlay, done ? "Bilan · résultat" : "Bilan · toujours en cours après 30 minutes");
            if (done) _tourReport.AppendLine("  Bilan Express : ni rapport ni instantané gardés (PC occupé par la visite)");
            CloseDeviceTest();
        });
    }

    // ------------------------------------------------------------------ outils
    /// <summary>Une étape : fenêtres superposées fermées avant et après ; une erreur est notée et n'arrête pas la suite.</summary>
    private async Task TourStepAsync(string name, Func<Task> step)
    {
        try
        {
            CloseTourOverlays();
            await step();
        }
        catch (Exception ex) { _tourReport.AppendLine($"  {name} : non photographié ({ex.GetType().Name} : {ex.Message})"); }
        try { CloseTourOverlays(); } catch { }
    }

    private void CloseTourOverlays()
    {
        foreach (var o in Overlays)
        {
            if (o.Visibility != Visibility.Visible) continue;
            if (o == DeviceTestOverlay) CloseDeviceTest();
            else if (o == PromptOverlay) PromptCancel_Click(this, null);
            else o.Visibility = Visibility.Collapsed;
        }
    }

    private async Task TourSettleAsync(int ms)
    {
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await Task.Delay(ms);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        UpdateLayout();
    }

    private static async Task<bool> TourWaitAsync(Func<bool> ready, TimeSpan max)
    {
        var end = DateTime.Now + max;
        while (DateTime.Now < end)
        {
            if (ready()) return true;
            await Task.Delay(2000);
        }
        return ready();
    }

    private Task TourShotAsync(string title)
    {
        TourSave((FrameworkElement)Content, title);
        return Task.CompletedTask;
    }

    /// <summary>Photographie la fenêtre, puis défile la plus grande zone de défilement de « area » jusqu'en bas (10 vues au plus).</summary>
    private async Task TourShotScrolledAsync(FrameworkElement area, string title)
    {
        // Zone de défilement dans l'élément, sinon celle qui le contient (les pages défilent dans un conteneur commun)
        var sv = TourDescendants<ScrollViewer>(area).Where(s => s.IsVisible && s.ScrollableHeight > 1)
                                                    .OrderByDescending(s => s.ExtentHeight).FirstOrDefault()
                 ?? TourAncestors(area).OfType<ScrollViewer>().FirstOrDefault(s => s.ScrollableHeight > 1);
        if (sv == null) { await TourShotAsync(title); return; }
        sv.ScrollToTop();
        for (int part = 1; part <= 10; part++)
        {
            await TourSettleAsync(400);
            await TourShotAsync(part == 1 && sv.ScrollableHeight <= 1 ? title : $"{title} ({part})");
            if (sv.VerticalOffset >= sv.ScrollableHeight - 1) break;
            sv.ScrollToVerticalOffset(sv.VerticalOffset + sv.ViewportHeight * 0.9);
        }
        sv.ScrollToTop();
    }

    private void TourSave(FrameworkElement root, string title)
    {
        UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(root);
        int w = (int)Math.Ceiling(root.ActualWidth * dpi.DpiScaleX), h = (int)Math.Ceiling(root.ActualHeight * dpi.DpiScaleY);
        if (w <= 0 || h <= 0) { _tourReport.AppendLine($"  {title} : rien à photographier"); return; }
        var bmp = new RenderTargetBitmap(w, h, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        // Le fond est porté par la fenêtre, pas par son contenu : sans lui, la capture est transparente et les textes
        // clairs du thème sombre paraissent invisibles. On peint d'abord ce fond, puis le contenu par-dessus.
        var back = TourBackground(root);
        if (back != null)
        {
            var under = new DrawingVisual();
            using (var dc = under.RenderOpen()) dc.DrawRectangle(back, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
            bmp.Render(under);
        }
        bmp.Render(root);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        var file = $"{++_tourIndex:000}-{_tourSize}.png";
        using (var fs = File.Create(Path.Combine(_tourDir, file))) enc.Save(fs);
        _tourShots.Add((_tourSize, file, title));
        _tourReport.AppendLine($"  {file}  {title}");
        TourReportClipped(root, title);
    }

    /// <summary>Fond visible derrière le contenu : celui de la fenêtre, sinon le premier fond opaque trouvé, sinon la couleur du thème.</summary>
    private Brush TourBackground(FrameworkElement root)
    {
        static bool Opaque(Brush b) => b != null && b.Opacity >= 1 && (b is not SolidColorBrush s || s.Color.A == 255);
        if (Window.GetWindow(root)?.Background is Brush wb && Opaque(wb)) return wb;
        for (DependencyObject d = root; d != null; d = VisualTreeHelper.GetChildrenCount(d) > 0 ? VisualTreeHelper.GetChild(d, 0) : null)
            if (d is Border { Background: Brush bb } && Opaque(bb) || d is Panel { Background: Brush pb } && Opaque(pb))
                return d is Border bd ? bd.Background : ((Panel)d).Background;
        return TryFindResource("Bg") as Brush;
    }

    /// <summary>Textes sur une ligne plus larges que leur place (coupés ou à points de suspension) : utile surtout après traduction.</summary>
    private void TourReportClipped(FrameworkElement root, string title)
    {
        foreach (var t in TourDescendants<TextBlock>(root))
        {
            if (!t.IsVisible || t.ActualWidth <= 0 || t.TextWrapping != TextWrapping.NoWrap) continue;
            var text = t.Text;
            if (string.IsNullOrWhiteSpace(text) || text.Length < 2) continue;
            if (t.Inlines.OfType<InlineUIContainer>().Any()) continue;   // pastille « i » dans le texte : mesure non fiable
            var ft = new FormattedText(text, CultureInfo.CurrentUICulture, t.FlowDirection,
                                       new Typeface(t.FontFamily, t.FontStyle, t.FontWeight, t.FontStretch), t.FontSize, Brushes.Black,
                                       VisualTreeHelper.GetDpi(t).PixelsPerDip);
            if (ft.WidthIncludingTrailingWhitespace <= t.ActualWidth + 2) continue;
            if (!_tourClipped.Add(text)) continue;
            _tourReport.AppendLine($"      texte coupé ({title}) : « {text} » ({ft.WidthIncludingTrailingWhitespace:0} px pour {t.ActualWidth:0} px)");
        }
    }

    private void WriteTourGallery()
    {
        var html = new StringBuilder();
        html.AppendLine("<!DOCTYPE html><html lang=\"fr\"><head><meta charset=\"utf-8\"><title>Centre PC · écrans</title><style>");
        html.AppendLine("body{font-family:Segoe UI,sans-serif;background:#111;color:#eee;margin:24px}h2{margin-top:40px}figure{margin:0 0 28px}");
        html.AppendLine("img{max-width:100%;border:1px solid #444}figcaption{margin:6px 0;color:#bbb}a{color:#9cf}</style></head><body>");
        html.AppendLine($"<h1>Centre PC {WebUtility.HtmlEncode(AppUpdater.Current.ToString())} · langue {Loc.Language} · {_tourShots.Count} écrans</h1><p><a href=\"ecrans.txt\">Relevé (textes coupés, écrans non affichés)</a></p>");
        foreach (var group in _tourShots.GroupBy(s => s.Size))
        {
            html.AppendLine($"<h2>{WebUtility.HtmlEncode(group.Key.Replace("x", " × "))}</h2>");
            foreach (var s in group)
                html.AppendLine($"<figure><figcaption>{WebUtility.HtmlEncode(s.File)} · {WebUtility.HtmlEncode(s.Title)}</figcaption><img loading=\"lazy\" src=\"{s.File}\" alt=\"{WebUtility.HtmlEncode(s.Title)}\"></figure>");
        }
        html.AppendLine("</body></html>");
        File.WriteAllText(Path.Combine(_tourDir, "index.html"), html.ToString());
    }

    private static IEnumerable<T> TourDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root == null) yield break;
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is T t) yield return t;
            foreach (var d in TourDescendants<T>(c)) yield return d;
        }
    }

    private static IEnumerable<DependencyObject> TourAncestors(DependencyObject d)
    {
        for (var p = d == null ? null : VisualTreeHelper.GetParent(d); p != null; p = VisualTreeHelper.GetParent(p)) yield return p;
    }

    /// <summary>Bouton visible dont le texte est exactement « label ».</summary>
    private static Button TourFindButton(DependencyObject root, string label) =>
        TourDescendants<Button>(root).FirstOrDefault(b => b.IsVisible
            && ((b.Content is string s && s == label) || TourDescendants<TextBlock>(b).Any(t => t.Text == label)));

    private static void TourPress(Button b)
    {
        if (new ButtonAutomationPeer(b).GetPattern(PatternInterface.Invoke) is IInvokeProvider p) p.Invoke();
    }
}
