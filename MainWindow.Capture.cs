using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CentrePC.Core;

namespace CentrePC;

/// <summary>
/// Contrôle visuel de l'écran des réglages de l'accueil (outil de développement, comme le relevé d'accessibilité) :
/// si le fichier « capture-accueil » existe dans le cache, cet écran est photographié à plusieurs tailles d'écran,
/// sans rien modifier ni enregistrer, puis la fenêtre est remise comme avant. Images et relevé :
/// %LOCALAPPDATA%\CentrePC\Cache\Captures (Outils\capture-accueil.ps1 les recopie dans Retours\Captures).
/// </summary>
public partial class MainWindow
{
    private static readonly (int Width, int Height, string Label)[] CaptureSizes =
    {
        (1366, 728, "portable 1366 × 768 à 100 %"),
        (1280, 680, "écran 1920 × 1080 à 150 %"),
        (1024, 720, "fenêtre réduite"),
        (1920, 1040, "écran 1920 × 1080 à 100 %"),
    };

    private async void CaptureWelcomeIfRequested()
    {
        var flag = Path.Combine(DataLocation.CacheDir, "capture-accueil");
        if (!File.Exists(flag)) return;
        try { File.Delete(flag); } catch { return; }

        var outDir = Path.Combine(DataLocation.CacheDir, "Captures");
        var report = new System.Text.StringBuilder();
        var saved = (State: WindowState, Width, Height, Left, Top,
                     Overlay: WelcomeOverlay.Visibility, Intro: WelcomeIntroPanel.Visibility, Terms: WelcomeTermsPanel.Visibility, Setup: WelcomeSetupPanel.Visibility);
        try
        {
            Directory.CreateDirectory(outDir);
            foreach (var old in Directory.GetFiles(outDir)) File.Delete(old);
            await Task.Delay(3000);   // fin du chargement
            WelcomeOverlay.Visibility = Visibility.Visible;
            WelcomeIntroPanel.Visibility = Visibility.Collapsed;
            WelcomeTermsPanel.Visibility = Visibility.Collapsed;
            WelcomeSetupPanel.Visibility = Visibility.Visible;
            RefreshSetupKeys();   // touches du raccourci (lecture seule)
            UpdateSetupDone();
            WindowState = WindowState.Normal;
            var setup = WelcomeSetupScroll;
            foreach (var (w, h, label) in CaptureSizes)
            {
                Width = Math.Max(w, MinWidth);
                Height = Math.Max(h, MinHeight);
                setup.ScrollToTop();
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                await Task.Delay(600);
                UpdateLayout();
                var root = (FrameworkElement)Content;
                var dpi = VisualTreeHelper.GetDpi(this);
                var bmp = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(root.ActualHeight * dpi.DpiScaleY),
                                                 dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                bmp.Render(root);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(bmp));
                using (var fs = File.Create(Path.Combine(outDir, $"accueil-{w}x{h}.png"))) enc.Save(fs);
                // Bouton « Terminer » visible sans défiler ?
                bool doneVisible;
                try
                {
                    var pos = SetupDoneButton.TransformToAncestor(this).Transform(new Point(0, SetupDoneButton.ActualHeight));
                    doneVisible = pos.Y <= ActualHeight + 1;
                }
                catch { doneVisible = false; }
                report.AppendLine($"{w} × {h} ({label}) : fenêtre {ActualWidth:0} × {ActualHeight:0}, réglages {setup.ViewportHeight:0} px visibles sur {setup.ExtentHeight:0}, "
                                  + $"défilement {(setup.ScrollableHeight > 0 ? "oui" : "non")}, bouton Terminer {(doneVisible ? "visible" : "à atteindre en défilant")}");
            }
        }
        catch (Exception ex) { report.AppendLine("Erreur : " + ex.GetType().Name + " " + ex.Message); }
        finally
        {
            WelcomeOverlay.Visibility = saved.Overlay;
            WelcomeIntroPanel.Visibility = saved.Intro;
            WelcomeTermsPanel.Visibility = saved.Terms;
            WelcomeSetupPanel.Visibility = saved.Setup;
            Width = saved.Width; Height = saved.Height; Left = saved.Left; Top = saved.Top;
            WindowState = saved.State;
        }
        try { File.WriteAllText(Path.Combine(outDir, "accueil.txt"), report.ToString()); } catch { }
        Log.Info("Capture de l'accueil : " + report.ToString().Replace(Environment.NewLine, " | "));
    }
}
