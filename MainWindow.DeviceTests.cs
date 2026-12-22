using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using CentrePC.Core;

namespace CentrePC;

/// <summary>
/// Outils de test des périphériques (fenêtre par-dessus la page Périphériques) : clavier, souris, écran,
/// haut-parleurs, micro, manette, vitesse du disque, vitesse d'Internet.
/// </summary>
public partial class MainWindow
{
    private string _testKind;
    private Action _testCleanup;

    private static readonly (string key, string title, string glyph, string color, string text)[] TestTools =
    {
        ("checkup", Loc.T("DeviceTests.PcCheckup"), "\uE9D9", "#7C5CFF", Loc.T("DeviceTests.HealthPerformanceStabilityReport")),
        ("keyboard", Loc.T("DeviceTests.Keyboard"), "", "#64748B", Loc.T("DeviceTests.EveryKeySeveralOnce")),
        ("mouse", Loc.T("DeviceTests.Mouse"), "", "#64748B", Loc.T("DeviceTests.AllButtonsWheelUnintended")),
        ("screen", Loc.T("DeviceTests.Display"), "", "#8B5CF6", Loc.T("DeviceTests.DeadPixelsSmoothnessFull")),
        ("speakers", Loc.T("DeviceTests.Speakers"), "", "#EC4899", Loc.T("DeviceTests.LeftRightBassTreble")),
        ("mic", Loc.T("DeviceTests.Microphone"), "", "#EC4899", Loc.T("DeviceTests.LiveLevelRecordingPlayback")),
        ("gamepad", Loc.T("DeviceTests.Controller"), "", "#64748B", Loc.T("DeviceTests.ButtonsSticksTriggersVibration")),
        ("startup", Loc.T("DeviceTests.WindowsStartup"), "\uE7E8", "#F59E0B", Loc.T("DeviceTests.WhatStartsOwnWhen")),
        ("space", Loc.T("DeviceTests.DiskSpace"), "\uEDA2", "#10B981", Loc.T("DeviceTests.WhatTakesUpSpace")),
        ("usage", Loc.T("Usage.Title"), "\uE9D2", "#EF4444", Loc.T("Usage.TileText")),
        ("bench", Loc.T("DeviceTests.ProcessorMemoryGraphicsCard"), "\uE950", "#8B5CF6", Loc.T("DeviceTests.BenchmarkEnduranceStabilityTemperatures")),
        ("disk", Loc.T("DeviceTests.DiskSpeed"), "", "#10B981", Loc.T("DeviceTests.RealReadWriteSpeed")),
        ("net", Loc.T("DeviceTests.InternetSpeed"), "", "#3B82F6", Loc.T("DeviceTests.LatencyDownloadUpload")),
    };

    /// <summary>Tuiles « Outils de test » en tête de la page Périphériques.</summary>
    private readonly Dictionary<string, Button> _testTiles = new();

    private readonly List<(TextBlock label, WrapPanel panel)> _testGroups = new();

    private TextBlock _checkupTileText;

    /// <summary>
    /// Rappel discret sur la tuile du bilan (aucune notification) : date du dernier bilan, et invitation à en refaire un
    /// quand il a plus de trois mois — c'est ce qui donne son intérêt à la comparaison entre deux bilans.
    /// </summary>
    private async Task UpdateCheckupTileAsync()
    {
        try
        {
            var last = await Task.Run(() => MachineSnapshot.Latest(Environment.MachineName));
            if (_checkupTileText == null) return;
            var hint = CheckupReminder(last?.Date, DateTime.Now);
            if (hint != null) _checkupTileText.Text = hint;
        }
        catch (Exception ex) { Log.Error("Rappel de bilan", ex); }
    }

    /// <summary>Texte de la tuile selon la date du dernier bilan (null : texte habituel).</summary>
    internal static string CheckupReminder(DateTime? last, DateTime now)
    {
        if (last is not DateTime d) return Loc.T("DeviceTests.NeverDonePcHealth");
        int days = (int)(now.Date - d.Date).TotalDays;
        string when = days <= 0 ? Loc.T("DeviceTests.Today") : days == 1 ? Loc.T("Common.Yesterday") : days < 60 ? Loc.F("Common.DaysAgo", days) : Loc.F("Common.MonthsAgo", days / 30);
        return days >= 90 ? Loc.F("DeviceTests.LastCheckupTimeRun", when)
                          : Loc.F("DeviceTests.LastCheckupHealthPerformance", when);
    }

    private static string TestGroup(string key) => key switch
    {
        "keyboard" or "mouse" or "screen" or "gamepad" => Loc.T("DeviceTests.InputDisplay"),
        "speakers" or "mic" => Loc.T("DeviceTests.Sound"),
        _ => Loc.T("DeviceTests.Performance")
    };

    /// <summary>
    /// Tuiles adaptées à ce qui est branché : la manette n'apparaît que si une manette est détectée, le micro et les
    /// haut-parleurs que s'il y en a (tant que l'analyse n'est pas finie, tout reste affiché).
    /// </summary>
    private void UpdateTestTiles()
    {
        bool Has(string card, string what) => !_deviceCards.TryGetValue(card, out var c) || c.Present.Contains(what);
        if (_testTiles.TryGetValue("gamepad", out var g)) g.Visibility = Has("input", "gamepad") ? Visibility.Visible : Visibility.Collapsed;
        if (_testTiles.TryGetValue("mic", out var m)) m.Visibility = Has("audio", "mic") ? Visibility.Visible : Visibility.Collapsed;
        if (_testTiles.TryGetValue("speakers", out var sp)) sp.Visibility = Has("audio", "speakers") ? Visibility.Visible : Visibility.Collapsed;
        // Un groupe sans aucun test utile (pas de sortie son ni de micro, par exemple) disparaît avec son titre.
        foreach (var (label, panel) in _testGroups)
            label.Visibility = panel.Visibility = panel.Children.Cast<UIElement>().Any(c => c.Visibility == Visibility.Visible) ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Le bilan est l'entrée principale (une grande tuile) ; dessous, « Tester un élément » : les tests un par un,
    /// regroupés par besoin (saisie et affichage, son, performances).
    /// </summary>
    private void BuildTestTiles()
    {
        DeviceTestTiles.Children.Clear();
        _testTiles.Clear();
        _testGroups.Clear();
        Button Tile(string key, string title, string glyph, string color, string text, bool main)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.Children.Add(Glyph(glyph, color, main ? 40 : 30));
            var sp = new StackPanel { Margin = new Thickness(main ? 14 : 12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = main ? 16 : 13 });
            var sub = new TextBlock { Text = text, Style = (Style)FindResource("Subtle"), FontSize = main ? 12.5 : 11.5, TextWrapping = TextWrapping.Wrap };
            sp.Children.Add(sub);
            if (main) _checkupTileText = sub;
            Grid.SetColumn(sp, 1); g.Children.Add(sp);
            var b = new Button { Style = (Style)FindResource("BaseButton"), Content = g, Width = main ? 514 : 252, Height = main ? 76 : 66, Margin = new Thickness(0, 0, 10, 10),
                                 HorizontalAlignment = HorizontalAlignment.Left, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 8, 12, 8) };
            if (main) { b.BorderBrush = (Brush)FindResource("Accent"); b.BorderThickness = new Thickness(1.5); }
            b.Click += (_, _) => OpenDeviceTest(key);
            _testTiles[key] = b;
            return b;
        }
        foreach (var (key, title, glyph, color, text) in TestTools.Where(t => t.key == "checkup"))
            DeviceTestTiles.Children.Add(Tile(key, title, glyph, color, text, true));
        _ = UpdateCheckupTileAsync();
        DeviceTestTiles.Children.Add(new TextBlock { Text = Loc.T("DeviceTests.TestOneItem"), Style = (Style)FindResource("Subtle"), Margin = new Thickness(2, 4, 0, 8) });
        foreach (var group in TestTools.Where(t => t.key != "checkup").GroupBy(t => TestGroup(t.key)))
        {
            var label = new TextBlock { Text = group.Key, FontWeight = FontWeights.SemiBold, FontSize = 12.5, Margin = new Thickness(2, 2, 0, 6) };
            var panel = new WrapPanel();
            foreach (var (key, title, glyph, color, text) in group) panel.Children.Add(Tile(key, title, glyph, color, text, false));
            _testGroups.Add((label, panel));
            DeviceTestTiles.Children.Add(label);
            DeviceTestTiles.Children.Add(panel);
        }
    }

    private void OpenDeviceTest(string kind)
    {
        if (kind == "screen")
        {
            Accessibility.AnnounceInstructions(DeviceTestTiles, Loc.T("DeviceTests.DisplayTestVisualShows"));
            new ScreenTestWindow(this).Show();
            return;
        }
        CloseDeviceTest();
        _testKind = kind;
        DeviceTestHost.Children.Clear();
        var tool = TestTools.First(t => t.key == kind);
        DeviceTestTitle.Text = kind is "startup" or "space" or "usage" ? tool.title : Loc.F("DeviceTests.TitleTest", tool.title);
        switch (kind)
        {
            case "keyboard": BuildKeyboardTest(); break;
            case "mouse": BuildMouseTest(); break;
            case "speakers": BuildSpeakersTest(); break;
            case "mic": BuildMicTest(); break;
            case "gamepad": BuildGamepadTest(); break;
            case "disk": BuildDiskTest(); break;
            case "net": BuildNetTest(); break;
            case "bench": BuildBenchTest(); break;
            case "checkup": BuildCheckupTest(); break;
            case "startup": BuildStartupTool(); break;
            case "space": BuildDiskUsageTool(); break;
            case "usage": BuildUsageTool(); break;
        }
        DeviceTestOverlay.Visibility = Visibility.Visible;
        Focus();
        // Tests qui gardent toutes les touches pour eux : leurs consignes sont lues dès l'ouverture
        if (kind is "mouse" or "gamepad")
        {
            var first = DeviceTestHost.Children.OfType<TextBlock>().FirstOrDefault()?.Text;
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () =>
                Accessibility.AnnounceInstructions(DeviceTestHost, Loc.F("DeviceTests.EscapeExit", DeviceTestTitle.Text, first)));
        }
    }

    private void CloseDeviceTest()
    {
        // Consignes encore en cours de lecture : elles s'arrêtent avec l'écran
        if (_testKind != null) Accessibility.StopInstructions(DeviceTestHost, Loc.F("DeviceTests.Closed", DeviceTestTitle.Text));
        _testCleanup?.Invoke();
        _testCleanup = null;
        _testKind = null;
        DeviceTestOverlay.Visibility = Visibility.Collapsed;
    }

    private void DeviceTestClose_Click(object sender, RoutedEventArgs e) => CloseDeviceTest();

    /// <summary>Clavier : le test du clavier reçoit toutes les touches (Échap compris) ; ailleurs Échap ferme.</summary>
    private DateTime _lastEscape;

    private bool DeviceTestKey(KeyEventArgs e, bool down)
    {
        // Aperçu agrandi de « Libérer de l'espace » : Échap ou Espace le referme, sans fermer l'outil
        if (_storageZoom != null && down && e.Key is Key.Escape or Key.Space) { CloseStorageZoom(); return true; }
        if (_testKind == "keyboard")
        {
            // Échap est une touche à tester : deux appuis rapprochés ferment le test (sans souris)
            if (down && e.Key == Key.Escape && !e.IsRepeat)
            {
                if ((DateTime.Now - _lastEscape).TotalSeconds < 1.2) { CloseDeviceTest(); e.Handled = true; return true; }
                _lastEscape = DateTime.Now;
            }
            KeyboardTestKey(e, down); e.Handled = true; return true;
        }
        if (down && e.Key == Key.Escape) { CloseDeviceTest(); return true; }
        if (_testKind == "mouse" && down && _mouseKey != null) { _mouseKey(e); e.Handled = true; return true; }
        return false;
    }

    /// <summary>
    /// Texte d'un écran de test. Ce qui suit un retour à la ligne est un détail : il n'encombre pas l'écran et s'affiche au
    /// survol de la pastille « i » (lu aussi par le lecteur d'écran).
    /// </summary>
    private TextBlock TestText(string text, double size = 13, bool subtle = true)
    {
        var tb = new TextBlock { FontSize = size, TextWrapping = TextWrapping.Wrap, Style = subtle ? (Style)FindResource("Subtle") : null, Margin = new Thickness(0, 0, 0, 10) };
        int cut = text?.IndexOf('\n') ?? -1;
        if (cut < 0) { tb.Text = text; return tb; }
        tb.Inlines.Add(new System.Windows.Documents.Run(text[..cut]));
        tb.Inlines.Add(new System.Windows.Documents.InlineUIContainer(new InfoTip { Text = text[(cut + 1)..].Trim() }) { BaselineAlignment = BaselineAlignment.Center });
        return tb;
    }

    private Button TestButton(string glyph, string text, Action click, bool accent = false)
    {
        Button b;
        if (accent)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("Icons"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
            sp.Children.Add(new TextBlock { Text = text, Margin = new Thickness(8, 0, 0, 0) });
            b = new Button { Style = (Style)FindResource("AccentButton"), Content = sp, Padding = new Thickness(16, 8, 16, 8) };
        }
        else b = SmallButton(glyph, text, null);
        b.Margin = new Thickness(0, 0, 10, 10);
        b.Click += (_, _) => click();
        return b;
    }

    private static Border Bar(out Border fill, string color, double height = 14)
    {
        fill = new Border { Background = BrushOfStatic(color), CornerRadius = new CornerRadius(height / 2), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        return new Border { Background = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)), CornerRadius = new CornerRadius(height / 2), Height = height, Child = fill };
    }

    private static Brush BrushOfStatic(string hex) => (Brush)new BrushConverter().ConvertFromString(hex);

    // ================================================================== clavier
    private readonly Dictionary<int, Border> _keyViews = new();
    private readonly HashSet<int> _keysDown = new(), _keysSeen = new();
    private int _rollover;
    private TextBlock _keyStatus;

    // Disposition physique (codes de position des touches, valables pour tous les claviers : AZERTY, QWERTY…)
    private static readonly int[][] KeyRows =
    {
        new[] { 0x01, 0, 0x3B, 0x3C, 0x3D, 0x3E, 0, 0x3F, 0x40, 0x41, 0x42, 0, 0x43, 0x44, 0x57, 0x58 },
        new[] { 0x29, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E },
        new[] { 0x0F, 0x10, 0x11, 0x12, 0x13, 0x14, 0x15, 0x16, 0x17, 0x18, 0x19, 0x1A, 0x1B, 0x1C },
        new[] { 0x3A, 0x1E, 0x1F, 0x20, 0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2B },
        new[] { 0x2A, 0x56, 0x2C, 0x2D, 0x2E, 0x2F, 0x30, 0x31, 0x32, 0x33, 0x34, 0x35, 0x36 },
        new[] { 0x1D, 0xE05B, 0x38, 0x39, 0xE038, 0xE05D, 0xE01D, 0, 0xE04B, 0xE048, 0xE050, 0xE04D },
    };

    private static double KeyWidth(int scan) => scan switch
    {
        0x0E => 92, 0x0F => 66, 0x1C => 66, 0x3A => 78, 0x2A => 56, 0x36 => 118, 0x39 => 300, 0x1D or 0xE01D => 66, 0 => 22, _ => 44
    };

    private void BuildKeyboardTest()
    {
        _keyViews.Clear(); _keysDown.Clear(); _keysSeen.Clear(); _rollover = 0;
        DeviceTestHost.Children.Add(TestText(Loc.T("DeviceTests.PressEachKeyStays")
            + Loc.T("DeviceTests.PressSeveralKeysTogether")
            + Loc.T("DeviceTests.SomeKeysSuchWindows")));
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () =>
            Accessibility.AnnounceInstructions(DeviceTestHost, Loc.T("DeviceTests.KeyboardTestPressKey")
                + Loc.T("DeviceTests.ExitPressEscapeTwice")));
        var board = new StackPanel { Margin = new Thickness(0, 6, 0, 10) };
        foreach (var row in KeyRows)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            foreach (var scan in row)
            {
                if (scan == 0) { line.Children.Add(new Border { Width = KeyWidth(0) }); continue; }
                var label = KeyCapLabel(scan);
                var view = new Border
                {
                    Width = KeyWidth(scan), Height = 40, Margin = new Thickness(0, 0, 6, 0), CornerRadius = new CornerRadius(7),
                    Background = (Brush)FindResource("Surface2"), BorderBrush = (Brush)FindResource("Line"), BorderThickness = new Thickness(1, 1, 1, 3),
                    ToolTip = KeyName(scan),
                    Child = new TextBlock { Text = label, FontSize = label.Length > 6 ? 9 : 11, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                                            TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                                            Margin = new Thickness(2, 0, 2, 0) }
                };
                _keyViews[scan] = view;
                line.Children.Add(view);
            }
            board.Children.Add(line);
        }
        DeviceTestHost.Children.Add(new Viewbox { Child = board, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left });
        _keyStatus = TestText(Loc.T("DeviceTests.PressKey"), 14, subtle: false);
        DeviceTestHost.Children.Add(_keyStatus);
        DeviceTestHost.Children.Add(TestButton("", Loc.T("DeviceTests.StartOver"), () => OpenDeviceTest("keyboard")));
    }

    /// <summary>
    /// Libellé court d'une touche du clavier dessiné : symbole pour les flèches et touches système, caractère produit
    /// pour une touche morte (« ^ » plutôt que « Accent circonflexe »), sinon le nom donné par Windows.
    /// </summary>
    private static string KeyCapLabel(int scan)
    {
        switch (scan)
        {
            case 0xE04B: return "←";
            case 0xE04D: return "→";
            case 0xE048: return "↑";
            case 0xE050: return "↓";
            case 0xE05B: case 0xE05C: return "Win";
            case 0xE05D: return "☰";
            case 0x38: case 0xE038: return "Alt";
            case 0x1D: case 0xE01D: return "Ctrl";
        }
        var name = KeyName(scan);
        if (name.Length <= 6) return name;
        uint vk = MapVirtualKey((uint)scan, 3);              // MAPVK_VSC_TO_VK_EX (accepte le préfixe 0xE0)
        uint ch = MapVirtualKey(vk, 2) & 0x7FFFFFFF;         // MAPVK_VK_TO_CHAR (bit haut = touche morte)
        return ch > 32 && ch < 0xFFFF ? ((char)ch).ToString() : name;
    }


    private static string KeyName(int scan)
    {
        var sb = new System.Text.StringBuilder(32);
        int lParam = ((scan & 0xFF) << 16) | ((scan & 0xE000) != 0 ? 1 << 24 : 0);
        var name = GetKeyNameText(lParam, sb, 32) > 0 ? sb.ToString() : "?";
        return name.Length > 9 ? name[..1].ToUpperInvariant() + name[1..].ToLowerInvariant() : name;
    }

    private void KeyboardTestKey(KeyEventArgs e, bool down)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
        int vk = KeyInterop.VirtualKeyFromKey(key);
        if (vk == 0) return;
        int scan = (int)MapVirtualKey((uint)vk, 4);   // MAPVK_VK_TO_VSC_EX : préfixe E0 pour les touches étendues
        if ((scan & 0xFF00) == 0xE000) scan = 0xE000 | (scan & 0xFF);
        // Touches de droite que Windows confond avec celles de gauche
        if (key == Key.RightCtrl) scan = 0xE01D;
        if (key == Key.RightAlt) scan = 0xE038;
        if (key == Key.RightShift) scan = 0x36;
        if (down)
        {
            if (!_keysDown.Add(scan)) return;   // répétition automatique
            _keysSeen.Add(scan);
            _rollover = Math.Max(_rollover, _keysDown.Count);
        }
        else _keysDown.Remove(scan);
        if (_keyViews.TryGetValue(scan, out var view))
        {
            view.Background = down ? (Brush)FindResource("Accent") : BrushOfStatic("#2A10B981");
            view.BorderBrush = down ? (Brush)FindResource("Accent") : BrushOfStatic("#10B981");
        }
        if (down)
            Accessibility.Announce(_keyStatus, KeySpeech(key, scan) + ". " + Loc.Plural("DeviceTests.KeysTested", _keysSeen.Count)
                + (_keysDown.Count > 1 ? Loc.F("DeviceTests.KeysPressedTogether", _keysDown.Count) : ""));
        _keyStatus.Text = Loc.F("DeviceTests.LastKeyKeyTested", KeyName(scan), _keysSeen.Count, _rollover)
            + (_rollover >= 6 ? Loc.T("DeviceTests.VeryGoodGames") : _rollover >= 3 && _keysDown.Count == 0 ? "" : "");
    }

    /// <summary>Nom parlé d'une touche et sa fonction (« Retour arrière, efface le caractère précédent »).</summary>
    private static string KeySpeech(Key key, int scan)
    {
        string fn = key switch
        {
            Key.Space => Loc.T("DeviceTests.Space"),
            Key.Enter => (scan & 0xE000) != 0 ? Loc.T("DeviceTests.NumericKeypadEnterConfirms") : Loc.T("DeviceTests.EnterConfirms"),
            Key.Tab => Loc.T("DeviceTests.TabMovesNextItem"),
            Key.Back => Loc.T("DeviceTests.BackspaceDeletesPreviousCharacter"),
            Key.Delete => Loc.T("DeviceTests.DeleteDeletesNextCharacter"),
            Key.Insert => Loc.T("DeviceTests.InsertSwitchesBetweenInsert"),
            Key.Escape => Loc.T("DeviceTests.EscapeCancelsClosesTwice"),
            Key.LeftShift => Loc.T("DeviceTests.LeftShiftTypesCapitals"),
            Key.RightShift => Loc.T("DeviceTests.RightShiftTypesCapitals"),
            Key.CapsLock => Loc.T("DeviceTests.CapsLock"),
            Key.LeftCtrl => Loc.T("DeviceTests.LeftControlShortcuts"),
            Key.RightCtrl => Loc.T("DeviceTests.RightControlShortcuts"),
            Key.LeftAlt => Loc.T("DeviceTests.AltShortcutsMenus"),
            Key.RightAlt => Loc.T("DeviceTests.AltGrSpecialCharacters"),
            Key.LWin or Key.RWin => Loc.T("DeviceTests.WindowsKeyOpensStart"),
            Key.Apps => Loc.T("DeviceTests.MenuKeyOpensOptions"),
            Key.Home => Loc.T("DeviceTests.HomeGoesStartLine"),
            Key.End => Loc.T("DeviceTests.EndGoesEndLine"),
            Key.PageUp => Loc.T("DeviceTests.PageUp"),
            Key.PageDown => Loc.T("DeviceTests.PageDown"),
            Key.Up => Loc.T("DeviceTests.UpArrow"), Key.Down => Loc.T("DeviceTests.DownArrow"), Key.Left => Loc.T("DeviceTests.LeftArrow"), Key.Right => Loc.T("DeviceTests.RightArrow"),
            Key.NumLock => Loc.T("DeviceTests.NumLock"),
            Key.Scroll => Loc.T("DeviceTests.ScrollLock"),
            Key.Pause => Loc.T("DeviceTests.Pause"),
            Key.PrintScreen or Key.Snapshot => Loc.T("DeviceTests.PrintScreenCapture"),
            >= Key.F1 and <= Key.F24 => Loc.F("DeviceTests.FFunctionKey", key - Key.F1 + 1),
            >= Key.NumPad0 and <= Key.NumPad9 => Loc.F("DeviceTests.NumericKeypad", key - Key.NumPad0),
            Key.Add => Loc.T("DeviceTests.PlusNumericKeypad"), Key.Subtract => Loc.T("DeviceTests.MinusNumericKeypad"), Key.Multiply => Loc.T("DeviceTests.MultiplyNumericKeypad"),
            Key.Divide => Loc.T("DeviceTests.DivideNumericKeypad"), Key.Decimal => Loc.T("DeviceTests.PointNumericKeypad"),
            >= Key.A and <= Key.Z => Loc.F("Keys.Letter", (char)('A' + (key - Key.A))),
            >= Key.D0 and <= Key.D9 => Loc.F("DeviceTests.KeyNumberShift", KeyName(scan), key - Key.D0),
            Key.VolumeUp => Loc.T("DeviceTests.VolumeUp"), Key.VolumeDown => Loc.T("DeviceTests.VolumeDown"), Key.VolumeMute => Loc.T("DeviceTests.Mute"),
            Key.MediaPlayPause => Loc.T("DeviceTests.PlayPause"), Key.MediaNextTrack => Loc.T("DeviceTests.NextTrack"), Key.MediaPreviousTrack => Loc.T("DeviceTests.PreviousTrack"),
            _ => null
        };
        return fn ?? Loc.F("Keys.KeyCap", KeyName(scan));
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetKeyNameText(int lParam, System.Text.StringBuilder name, int size);
    [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint code, uint type);

    // ================================================================== souris
    /// <summary>Touche reçue pendant le test de la souris (boutons supplémentaires programmés comme raccourcis clavier).</summary>
    private Action<KeyEventArgs> _mouseKey;

    private void BuildMouseTest()
    {
        DeviceTestHost.Children.Add(TestText(Loc.T("DeviceTests.ClickEachButtonTurn")
            + Loc.T("DeviceTests.CirclesMeasureMousePolling")));
        var labels = new Dictionary<MouseButton, (string name, Border view, TextBlock count)>();
        var buttons = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        var counts = new Dictionary<MouseButton, int>();
        var last = new Dictionary<MouseButton, DateTime>();
        int bounces = 0, wheelUp = 0, wheelDown = 0;
        foreach (var (b, n) in new[] { (MouseButton.Left, Loc.T("DeviceTests.MouseLeft")), (MouseButton.Right, Loc.T("DeviceTests.MouseRight")), (MouseButton.Middle, Loc.T("DeviceTests.MouseMiddle")), (MouseButton.XButton1, Loc.T("DeviceTests.Back")), (MouseButton.XButton2, Loc.T("DeviceTests.Forward")) })
        {
            var count = new TextBlock { Text = Loc.T("DeviceTests.NotTested"), Style = (Style)FindResource("Subtle"), FontSize = 12 };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = n, FontWeight = FontWeights.SemiBold });
            sp.Children.Add(count);
            var v = new Border { Width = 150, Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 8, 8), CornerRadius = new CornerRadius(10),
                                 Background = (Brush)FindResource("Surface2"), BorderBrush = (Brush)FindResource("Line"), BorderThickness = new Thickness(1), Child = sp };
            labels[b] = (n, v, count);
            buttons.Children.Add(v);
        }
        // Molette inclinée (défilement horizontal), sur les souris qui l'ont
        var tilt = new Dictionary<int, (Border view, TextBlock count)>();
        var tiltCounts = new Dictionary<int, int>();
        foreach (var (dir, n) in new[] { (-1, Loc.T("DeviceTests.WheelLeft")), (1, Loc.T("DeviceTests.WheelRight")) })
        {
            var count = new TextBlock { Text = Loc.T("DeviceTests.IfMouseHas"), Style = (Style)FindResource("Subtle"), FontSize = 12 };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = n, FontWeight = FontWeights.SemiBold });
            sp.Children.Add(count);
            var v = new Border { Width = 150, Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 8, 8), CornerRadius = new CornerRadius(10),
                                 Background = (Brush)FindResource("Surface2"), BorderBrush = (Brush)FindResource("Line"), BorderThickness = new Thickness(1), Child = sp };
            tilt[dir] = (v, count);
            buttons.Children.Add(v);
        }
        DeviceTestHost.Children.Add(buttons);
        // Boutons au-delà de 5 : la souris (ou son logiciel) les transforme en touches du clavier ; on affiche ce qu'ils envoient
        var extra = new List<string>();
        var keysText = TestText(Loc.T("DeviceTests.OtherButtonsSideDpi")
            + Loc.T("DeviceTests.ButtonShowsNothingMay"), 12.5);
        _mouseKey = e =>
        {
            var k = e.Key == Key.System ? e.SystemKey : e.Key;
            if (k is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin) return;
            var mods = Keyboard.Modifiers;
            var name = (mods.HasFlag(ModifierKeys.Control) ? "Ctrl+" : "") + (mods.HasFlag(ModifierKeys.Alt) ? "Alt+" : "") + (mods.HasFlag(ModifierKeys.Shift) ? Loc.T("Keys.ShiftPlus") : "")
                     + (mods.HasFlag(ModifierKeys.Windows) ? "Windows+" : "") + KeyLabel(k);
            extra.Remove(name);
            extra.Insert(0, name);
            Accessibility.Announce(keysText, Loc.T("DeviceTests.Received") + extra.FirstOrDefault());
            keysText.Text = Loc.T("DeviceTests.ReceivedButtonKeyboard") + string.Join(" · ", extra.Take(8)) + Loc.T("DeviceTests.MostRecentFirst");
            keysText.Style = null;
        };
        var info = TestText(Loc.F("DeviceTests.WheelN", "—"), 13, subtle: false);
        var bounceText = TestText(Loc.T("DeviceTests.UnintendedDoubleClicksNone"), 13, subtle: false);
        var rateText = TestText(Loc.T("DeviceTests.PollingRateMoveMouse"), 13, subtle: false);
        // Pas de zone à viser : toute la fenêtre du test reçoit les clics, la molette et les mouvements (on ne voit pas
        // forcément où l'on clique). Seul le bouton « Terminer » garde son rôle.
        var zone = DeviceTestOverlay;
        MouseButtonEventHandler onDown = (_, e) =>
        {
            if (e.OriginalSource is DependencyObject src0 && FindParent<System.Windows.Controls.Primitives.ButtonBase>(src0) != null) return;   // « Terminer »
            e.Handled = true;
            if (!labels.TryGetValue(e.ChangedButton, out var l)) return;
            var now = DateTime.UtcNow;
            // Deux appuis à moins de 60 ms : impossible à la main, c'est le contact du bouton qui rebondit
            if (last.TryGetValue(e.ChangedButton, out var prev) && (now - prev).TotalMilliseconds < 60)
            {
                bounces++;
                bounceText.Text = Loc.F("DeviceTests.UnintendedDoubleClicksButton", bounces, l.name.ToLowerInvariant());
                Accessibility.Announce(zone, bounceText.Text, interrupt: false);
                bounceText.Foreground = BrushOfStatic("#F59E0B");
            }
            last[e.ChangedButton] = now;
            counts[e.ChangedButton] = counts.GetValueOrDefault(e.ChangedButton) + 1;
            l.count.Text = Loc.Plural("DeviceTests.Clicks", counts[e.ChangedButton]);
            Accessibility.Announce(zone, Loc.F("DeviceTests.ButtonDetected", l.name, Loc.Plural("DeviceTests.Clicks", counts[e.ChangedButton])));
            l.view.BorderBrush = BrushOfStatic("#10B981");
            l.view.Background = BrushOfStatic("#2A10B981");
        };
        MouseWheelEventHandler onWheel = (_, e) =>
        {
            e.Handled = true;
            if (e.Delta > 0) wheelUp++; else wheelDown++;
            info.Text = Loc.F("DeviceTests.WheelNotchEsUp", wheelUp, wheelDown) + (wheelUp > 0 && wheelDown > 0 ? " ✓" : "");
            Accessibility.Announce(zone, e.Delta > 0 ? Loc.F("DeviceTests.WheelUp", wheelUp) : Loc.F("DeviceTests.WheelDown", wheelDown));
        };
        ContextMenuEventHandler noMenu = (_, e) => e.Handled = true;
        zone.PreviewMouseDown += onDown;
        zone.PreviewMouseWheel += onWheel;
        zone.ContextMenuOpening += noMenu;
        DeviceTestHost.Children.Add(info);
        DeviceTestHost.Children.Add(bounceText);
        DeviceTestHost.Children.Add(rateText);
        DeviceTestHost.Children.Add(keysText);

        // Fréquence réelle : messages bruts de la souris par seconde (125, 500, 1000 Hz…)
        var src = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        int events = 0, best = 0;
        var dev = new RAWINPUTDEVICE[] { new() { UsagePage = 1, Usage = 2, Flags = 0, Target = src.Handle } };
        RegisterRawInputDevices(dev, 1, Marshal.SizeOf<RAWINPUTDEVICE>());
        HwndSourceHook hook = (IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
        {
            if (msg == 0x00FF) events++;
            else if (msg == 0x020E)   // WM_MOUSEHWHEEL : molette inclinée
            {
                int dir = (short)((w.ToInt64() >> 16) & 0xFFFF) > 0 ? 1 : -1;
                tiltCounts[dir] = tiltCounts.GetValueOrDefault(dir) + 1;
                var (view, count) = tilt[dir];
                count.Text = Loc.Plural("DeviceTests.Times", tiltCounts[dir]);
                Accessibility.Announce(view, Loc.F(dir < 0 ? "DeviceTests.TiltLeft" : "DeviceTests.TiltRight", tiltCounts[dir]));
                view.BorderBrush = BrushOfStatic("#10B981");
                view.Background = BrushOfStatic("#2A10B981");
                handled = true;
            }
            return IntPtr.Zero;
        };
        src.AddHook(hook);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        timer.Tick += (_, _) =>
        {
            int rate = events * 4;
            events = 0;
            if (rate < 40) return;
            best = Math.Max(best, rate);
            int nominal = new[] { 125, 250, 500, 1000, 2000, 4000, 8000 }.OrderBy(x => Math.Abs(x - best)).First();
            rateText.Text = Loc.F("DeviceTests.PollingRateHzNow", rate, best, nominal);
        };
        timer.Start();
        _testCleanup = () =>
        {
            timer.Stop();
            _mouseKey = null;
            zone.PreviewMouseDown -= onDown;
            zone.PreviewMouseWheel -= onWheel;
            zone.ContextMenuOpening -= noMenu;
            src.RemoveHook(hook);
            var off = new RAWINPUTDEVICE[] { new() { UsagePage = 1, Usage = 2, Flags = 0x1, Target = IntPtr.Zero } };   // RIDEV_REMOVE
            RegisterRawInputDevices(off, 1, Marshal.SizeOf<RAWINPUTDEVICE>());
        };
    }

    private static T FindParent<T>(DependencyObject d) where T : DependencyObject
    {
        for (var p = d; p != null; p = p is Visual || p is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(p) : LogicalTreeHelper.GetParent(p))
            if (p is T t) return t;
        return null;
    }

    /// <summary>Nom lisible d'une touche (« Précédent du navigateur », « F13 », « A »).</summary>
    private static string KeyLabel(Key k) => k switch
    {
        Key.BrowserBack => Loc.T("DeviceTests.BackBrowser"), Key.BrowserForward => Loc.T("DeviceTests.ForwardBrowser"), Key.VolumeUp => "Volume +", Key.VolumeDown => "Volume −",
        Key.VolumeMute => Loc.T("DeviceTests.Mute"), Key.MediaPlayPause => Loc.T("DeviceTests.PlayPauseKey"), Key.MediaNextTrack => Loc.T("DeviceTests.NextTrack"), Key.MediaPreviousTrack => Loc.T("DeviceTests.PreviousTrack"),
        Key.Space => Loc.T("Keys.Space"), Key.Enter => Loc.T("DeviceTests.Enter"), Key.Tab => "Tab", Key.Back => Loc.T("DeviceTests.Backspace"), Key.Delete => Loc.T("Keys.Delete"),
        >= Key.D0 and <= Key.D9 => ((int)(k - Key.D0)).ToString(),
        _ => k.ToString()
    };

    [StructLayout(LayoutKind.Sequential)] private struct RAWINPUTDEVICE { public ushort UsagePage, Usage; public uint Flags; public IntPtr Target; }
    [DllImport("user32.dll")] private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] devices, uint count, int size);

    // ================================================================== haut-parleurs
    /// <summary>Ligne d'un périphérique audio : nom, « utilisé actuellement », et boutons.</summary>
    private (Border row, StackPanel right, TextBlock state) AudioRow(AudioDevice d, UIElement extra = null)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(new TextBlock { Text = d.Render ? "" : "", Style = (Style)FindResource("Glyph"), FontSize = 16, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) });
        var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        mid.Children.Add(new TextBlock { Text = d.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        var state = new TextBlock { Text = d.IsDefault ? Loc.T("DeviceTests.CurrentlyUsedWindows") : "", Style = (Style)FindResource("Subtle"), FontSize = 12 };
        mid.Children.Add(state);
        if (extra != null) mid.Children.Add(extra);
        Grid.SetColumn(mid, 1); g.Children.Add(mid);
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        Grid.SetColumn(right, 2); g.Children.Add(right);
        var row = new Border
        {
            Padding = new Thickness(14, 10, 10, 2), Margin = new Thickness(0, 0, 0, 8), CornerRadius = new CornerRadius(12), Child = g,
            Background = (Brush)FindResource("Surface2"), BorderThickness = new Thickness(1),
            BorderBrush = d.IsDefault ? (Brush)FindResource("Accent") : (Brush)FindResource("Line")
        };
        return (row, right, state);
    }

    /// <summary>« Utiliser » : ce périphérique devient celui de Windows (son ou micro), puis le test est rafraîchi.</summary>
    private Button UseButton(AudioDevice d, string kind) => TestButton("", Loc.T("DeviceTests.Use"), () =>
    {
        if (AudioDevices.SetDefault(d))
        {
            ShowToast(Loc.F(d.Render ? "DeviceTests.NowOutput" : "DeviceTests.NowMic", d.Name));
            OpenDeviceTest(kind);
            _ = RescanDeviceAsync("audio");
        }
        else ShowToast(Loc.T("DeviceTests.WindowsRefusedChangeMake"));
    });

    private void BuildSpeakersTest()
    {
        DeviceTestHost.Children.Add(TestText(Loc.T("DeviceTests.TestPlaysSoundOutput")
            + Loc.T("DeviceTests.AllConnectedOutputsListed")));
        var outputs = AudioDevices.List(render: true);
        if (outputs.Count == 0)
        {
            DeviceTestHost.Children.Add(TestText(Loc.T("DeviceTests.NoActiveAudioOutput"), 14, subtle: false));
            DeviceTestHost.Children.Add(TestButton("", Loc.T("DeviceTests.SoundSettings"), () => OpenTarget("ms-settings:sound")));
            return;
        }
        var rows = new List<(AudioDevice d, TextBlock state)>();
        var list = new StackPanel { Margin = new Thickness(0, 4, 0, 6) };
        foreach (var d in outputs)
        {
            var (row, right, state) = AudioRow(d);
            Accessibility.Live(state);
            var dev = d;
            right.Children.Add(TestButton("", Loc.T("DeviceTests.Test"), async () =>
            {
                state.Text = Loc.T("DeviceTests.SoundPlayingOutput");
                await AudioDevices.PlayOnAsync(dev, DeviceTests.Tone(523, 1.2, true, true));
                state.Text = dev.IsDefault ? Loc.T("DeviceTests.CurrentlyUsedWindows") : "";
            }));
            if (!d.IsDefault) right.Children.Add(UseButton(d, "speakers"));
            rows.Add((d, state));
            list.Children.Add(row);
        }
        DeviceTestHost.Children.Add(list);
        Button all = null;
        all = TestButton("", Loc.T("DeviceTests.TestOneAnother"), async () =>
        {
            all.IsEnabled = false;
            foreach (var (d, state) in rows)
            {
                state.Text = Loc.T("DeviceTests.SoundPlayingOutputHear");
                state.Foreground = (Brush)FindResource("Accent");
                await AudioDevices.PlayOnAsync(d, DeviceTests.Tone(523, 1.5, true, true));
                await Task.Delay(500);
                state.Text = d.IsDefault ? Loc.T("DeviceTests.CurrentlyUsedWindows") : "";
                state.Foreground = (Brush)FindResource("Text2");
            }
            all.IsEnabled = true;
        }, accent: true);
        DeviceTestHost.Children.Add(all);

        // Sur la sortie actuelle : gauche / droite, graves / aigus
        DeviceTestHost.Children.Add(new TextBlock { Text = Loc.T("DeviceTests.CurrentOutput"), Foreground = (Brush)FindResource("Text2"), FontSize = 11, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 12, 0, 8) });
        DeviceTestHost.Children.Add(TestText(Loc.T("DeviceTests.CheckSoundComesAnnounced")));
        var row1 = new WrapPanel();
        row1.Children.Add(TestButton("", Loc.T("DeviceTests.MouseLeft"), () => _ = DeviceTests.PlayAsync(DeviceTests.Tone(440, 1.2, true, false))));
        row1.Children.Add(TestButton("", Loc.T("DeviceTests.Both"), () => _ = DeviceTests.PlayAsync(DeviceTests.Tone(440, 1.2, true, true))));
        row1.Children.Add(TestButton("", Loc.T("DeviceTests.Right"), () => _ = DeviceTests.PlayAsync(DeviceTests.Tone(440, 1.2, false, true))));
        row1.Children.Add(TestButton("", Loc.T("DeviceTests.Bass"), () => _ = DeviceTests.PlayAsync(DeviceTests.Tone(80, 1.5, true, true))));
        row1.Children.Add(TestButton("", Loc.T("DeviceTests.Treble"), () => _ = DeviceTests.PlayAsync(DeviceTests.Tone(8000, 1.2, true, true))));
        row1.Children.Add(TestButton("", Loc.T("DeviceTests.Sweep"), () => _ = Task.Run(async () =>
        {
            foreach (var hz in new[] { 60, 120, 250, 500, 1000, 2000, 4000, 8000, 12000 }) await DeviceTests.PlayAsync(DeviceTests.Tone(hz, 0.45, true, true));
        })));
        DeviceTestHost.Children.Add(row1);
    }

    // ================================================================== micro
    /// <summary>
    /// Tous les micros écoutés en même temps : celui dont la barre bouge quand on parle reçoit la voix.
    /// Centre PC le signale et propose de l'utiliser ; enregistrement et réécoute sur le micro actuel.
    /// </summary>
    private void BuildMicTest()
    {
        DeviceTestHost.Children.Add(TestText(Loc.T("DeviceTests.SpeakNormallyMicrophoneWhose")
            + Loc.T("DeviceTests.AllMicrophonesListenedSame")));
        var mics = AudioDevices.List(render: false);
        if (mics.Count == 0)
        {
            DeviceTestHost.Children.Add(TestText(Loc.T("DeviceTests.NoActiveMicrophonePlug"), 14, subtle: false));
            DeviceTestHost.Children.Add(TestButton("", Loc.T("DeviceTests.SoundSettings"), () => OpenTarget("ms-settings:sound")));
            return;
        }
        var detected = Accessibility.Live(TestText(Loc.T("DeviceTests.WaitingVoice"), 14, subtle: false));
        var useDetected = new WrapPanel();
        var captures = new List<MicCapture>();
        var peaks = new Dictionary<AudioDevice, float>();
        AudioDevice shown = null;
        var list = new StackPanel { Margin = new Thickness(0, 4, 0, 6) };
        foreach (var d in mics)
        {
            var bar = Bar(out var fill, "#EC4899", 10);
            bar.Margin = new Thickness(0, 6, 0, 8);
            bar.Width = 360;
            bar.HorizontalAlignment = HorizontalAlignment.Left;
            var (row, right, state) = AudioRow(d, bar);
            Accessibility.Live(state);
            if (!d.IsDefault) right.Children.Add(UseButton(d, "mic"));
            list.Children.Add(row);
            peaks[d] = 0;
            var cap = new MicCapture(d.WaveIndex);
            var dev = d;
            cap.Level += level => Dispatcher.InvokeAsync(() =>
            {
                fill.Width = 360 * Math.Min(1, level * 1.6);
                peaks[dev] = Math.Max(peaks[dev] * 0.97f, level);
                // Le micro qui capte nettement le plus fort est celui qui reçoit la voix
                var best = peaks.OrderByDescending(kv => kv.Value).First();
                if (best.Value < 0.06f || best.Key == shown) return;
                var others = peaks.Where(kv => kv.Key != best.Key).Select(kv => kv.Value).DefaultIfEmpty(0).Max();
                if (best.Value < others * 1.5f) return;
                shown = best.Key;
                detected.Text = best.Key.IsDefault ? Loc.F("DeviceTests.VoiceReachingMicrophoneUsed", best.Key.Name)
                                                   : Loc.F("DeviceTests.VoiceReachingButWindows", best.Key.Name);
                detected.Foreground = best.Key.IsDefault ? BrushOfStatic("#10B981") : BrushOfStatic("#F59E0B");
                useDetected.Children.Clear();
                if (!best.Key.IsDefault)
                {
                    var b = UseButton(best.Key, "mic");
                    ((StackPanel)b.Content).Children.OfType<TextBlock>().Last().Text = Loc.F("DeviceTests.UseN", best.Key.Name);
                    useDetected.Children.Add(b);
                }
            });
            if (d.WaveIndex < 0 || !cap.Start()) state.Text = Loc.T("DeviceTests.CouldnTListenMicrophone");
            else captures.Add(cap);
        }
        DeviceTestHost.Children.Add(detected);
        DeviceTestHost.Children.Add(useDetected);
        DeviceTestHost.Children.Add(list);

        // Réécoute sur le micro actuel
        var current = mics.FirstOrDefault(m => m.IsDefault) ?? mics[0];
        DeviceTestHost.Children.Add(new TextBlock { Text = Loc.T("DeviceTests.CheckQuality"), Foreground = (Brush)FindResource("Text2"), FontSize = 11, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 12, 0, 8) });
        DeviceTestHost.Children.Add(TestText(Loc.F("DeviceTests.Records5SecondsPlays", current.Name)));
        var mainCap = new MicCapture(current.WaveIndex);
        bool mainOk = current.WaveIndex >= 0 && mainCap.Start();
        var row2 = new WrapPanel();
        Button rec = null;
        rec = TestButton("", Loc.T("DeviceTests.Record5Seconds"), async () =>
        {
            if (!mainOk) { ShowToast(Loc.T("DeviceTests.MicrophoneTListenedNow")); return; }
            var label = ((StackPanel)rec.Content).Children.OfType<TextBlock>().Last();
            rec.IsEnabled = false;
            label.Text = Loc.T("DeviceTests.RecordingSpeak");
            var wav = await mainCap.RecordAsync(5);
            label.Text = Loc.T("DeviceTests.PlayingBack");
            await DeviceTests.PlayAsync(wav);
            label.Text = Loc.T("DeviceTests.Record5Seconds");
            rec.IsEnabled = true;
        }, accent: true);
        row2.Children.Add(rec);
        row2.Children.Add(TestButton("", Loc.T("DeviceTests.MicrophonePrivacy"), () => OpenTarget("ms-settings:privacy-microphone")));
        row2.Children.Add(TestButton("", Loc.T("DeviceTests.SoundSettings"), () => OpenTarget("ms-settings:sound")));
        DeviceTestHost.Children.Add(row2);
        _testCleanup = () => { foreach (var c in captures) c.Dispose(); mainCap.Dispose(); };
    }

    // ================================================================== manette
    private void BuildGamepadTest()
    {
        DeviceTestHost.Children.Add(TestText(Loc.T("DeviceTests.PressButtonsMoveSticks")
            + Loc.T("DeviceTests.XboxCompatibleControllersSticks")
            + Loc.T("DeviceTests.PlaystationOtherControllerUse")));
        var status = Accessibility.Live(TestText(Loc.T("DeviceTests.LookingController"), 14, subtle: false), minSeconds: 6);
        DeviceTestHost.Children.Add(status);
        var pad = new Grid { Margin = new Thickness(0, 6, 0, 10) };
        pad.ColumnDefinitions.Add(new ColumnDefinition());
        pad.ColumnDefinitions.Add(new ColumnDefinition());
        pad.ColumnDefinitions.Add(new ColumnDefinition());

        (Canvas canvas, Ellipse dot, TextBlock value) Stick(string name)
        {
            var c = new Canvas { Width = 120, Height = 120 };
            c.Children.Add(new Ellipse { Width = 120, Height = 120, Stroke = (Brush)FindResource("Line"), StrokeThickness = 2 });
            var d = new Ellipse { Width = 22, Height = 22, Fill = (Brush)FindResource("Accent") };
            Canvas.SetLeft(d, 49); Canvas.SetTop(d, 49);
            c.Children.Add(d);
            return (c, d, new TextBlock { Text = name, Style = (Style)FindResource("Subtle"), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) });
        }
        var left = Stick(Loc.T("DeviceTests.LeftStick"));
        var right = Stick(Loc.T("DeviceTests.RightStick"));
        StackPanel Col(params UIElement[] els) { var s = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center }; foreach (var e in els) s.Children.Add(e); return s; }
        var ltBar = Bar(out var ltFill, "#8B5CF6", 12); ltBar.Width = 140;
        var rtBar = Bar(out var rtFill, "#8B5CF6", 12); rtBar.Width = 140;
        var lc = Col(new TextBlock { Text = Loc.T("DeviceTests.LeftTriggerLt"), Style = (Style)FindResource("Subtle"), FontSize = 12, Margin = new Thickness(0, 0, 0, 4) }, ltBar, new Border { Height = 12 }, left.canvas, left.value);
        var rc = Col(new TextBlock { Text = Loc.T("DeviceTests.RightTriggerRt"), Style = (Style)FindResource("Subtle"), FontSize = 12, Margin = new Thickness(0, 0, 0, 4) }, rtBar, new Border { Height = 12 }, right.canvas, right.value);
        var names = new (ushort bit, string label)[] { (0x1000, "A"), (0x2000, "B"), (0x4000, "X"), (0x8000, "Y"), (0x0100, "LB"), (0x0200, "RB"), (0x0020, "Back"), (0x0010, "Start"),
                                                       (0x0040, "L3"), (0x0080, "R3"), (0x0001, "↑"), (0x0002, "↓"), (0x0004, "←"), (0x0008, "→") };
        var btnViews = new Dictionary<ushort, Border>();
        var btns = new WrapPanel { Width = 230, HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var (bit, label) in names)
        {
            var v = new Border { Width = 46, Height = 36, Margin = new Thickness(0, 0, 8, 8), CornerRadius = new CornerRadius(8), Background = (Brush)FindResource("Surface2"),
                                 BorderBrush = (Brush)FindResource("Line"), BorderThickness = new Thickness(1),
                                 Child = new TextBlock { Text = label, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold } };
            btnViews[bit] = v;
            btns.Children.Add(v);
        }
        Grid.SetColumn(btns, 1);
        pad.Children.Add(lc);
        pad.Children.Add(btns);
        Grid.SetColumn(rc, 2); pad.Children.Add(rc);
        DeviceTestHost.Children.Add(pad);
        int index = -1;
        var row = new WrapPanel();
        row.Children.Add(TestButton("", Loc.T("DeviceTests.Vibrate"), async () =>
        {
            if (index < 0) return;
            DeviceTests.Vibrate(index, 1, 0); await Task.Delay(500);
            DeviceTests.Vibrate(index, 0, 1); await Task.Delay(500);
            DeviceTests.Vibrate(index, 0, 0);
        }, accent: true));
        row.Children.Add(TestButton("", Loc.T("DeviceTests.WindowsGameControllers"), () => OpenTarget("joy.cpl")));
        DeviceTestHost.Children.Add(row);

        var seen = new HashSet<ushort>();
        static double Norm(short v) => Math.Max(-1, v / 32767.0);
        void Place(Ellipse dot, TextBlock text, string name, short x, short y)
        {
            double nx = Norm(x), ny = Norm(y);
            Canvas.SetLeft(dot, 49 + nx * 49); Canvas.SetTop(dot, 49 - ny * 49);
            double mag = Math.Sqrt(nx * nx + ny * ny);
            text.Text = $"{name} : {mag * 100:0} %";
        }
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        var wasOn = new HashSet<ushort>();
        timer.Tick += (_, _) =>
        {
            DeviceTests.Gamepad? s = null;
            if (index >= 0) s = DeviceTests.Pad(index);
            if (s == null) { index = -1; for (int i = 0; i < 4 && s == null; i++) { s = DeviceTests.Pad(i); if (s != null) index = i; } }
            if (s == null) { status.Text = Loc.T("DeviceTests.NoCompatibleControllerDetected"); return; }
            var p = s.Value;
            status.Text = Loc.F("DeviceTests.ControllerConnectedButtonsTested", index + 1, seen.Count, names.Length);
            foreach (var (bit, _) in names)
            {
                bool on = (p.Buttons & bit) != 0;
                if (on && !wasOn.Contains(bit)) Accessibility.Announce(status, Loc.F("DeviceTests.Detected", names.First(n => n.Item1 == bit).Item2));
                if (on) wasOn.Add(bit); else wasOn.Remove(bit);
                if (on) seen.Add(bit);
                btnViews[bit].Background = on ? (Brush)FindResource("Accent") : seen.Contains(bit) ? BrushOfStatic("#2A10B981") : (Brush)FindResource("Surface2");
                btnViews[bit].BorderBrush = seen.Contains(bit) ? BrushOfStatic("#10B981") : (Brush)FindResource("Line");
            }
            Place(left.dot, left.value, Loc.T("DeviceTests.LeftStick"), p.LX, p.LY);
            Place(right.dot, right.value, Loc.T("DeviceTests.RightStick"), p.RX, p.RY);
            ltFill.Width = 140 * p.LeftTrigger / 255.0;
            rtFill.Width = 140 * p.RightTrigger / 255.0;
        };
        timer.Start();
        _testCleanup = () => { timer.Stop(); if (index >= 0) DeviceTests.Vibrate(index, 0, 0); };
    }

    // ================================================================== vitesse du disque
    private void BuildDiskTest()
    {
        DeviceTestHost.Children.Add(TestText(Loc.T("DeviceTests.MeasuresRealSpeedChosen")
            + Loc.T("DeviceTests.SameTestsCdm") + " "
            + Loc.T("DeviceTests.1GbTemporaryFile")));
        var drives = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady && d.AvailableFreeSpace > 1L << 30).ToList();
        var pick = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        string chosen = drives.FirstOrDefault()?.Name;
        var chips = new List<RadioButton>();
        foreach (var d in drives)
        {
            var rb = new RadioButton { Style = (Style)FindResource("Chip"), GroupName = "BenchDrive", IsChecked = d.Name == chosen,
                                       Content = $"{d.Name.TrimEnd('\\')} {(string.IsNullOrWhiteSpace(d.VolumeLabel) ? "" : d.VolumeLabel)}".Trim() };
            var name = d.Name;
            rb.Checked += (_, _) => chosen = name;
            pick.Children.Add(rb);
        }
        DeviceTestHost.Children.Add(pick);
        var status = Accessibility.Live(TestText("", 13, subtle: false), minSeconds: 2);
        var results = new StackPanel();
        var cts = new CancellationTokenSource();
        Button go = null;
        go = TestButton("", Loc.T("DeviceTests.StartMeasurement"), async () =>
        {
            if (chosen == null) return;
            go.IsEnabled = false;
            results.Children.Clear();
            try
            {
                var r = await DiskMark.RunAsync(chosen, 1L << 30, 5, new Progress<string>(s => status.Text = s), cts.Token);
                status.Text = Loc.T("DeviceTests.MeasurementFinishedValuesMb");
                results.Children.Add(ResultLine(Loc.T("DeviceTests.SequentialReadSeq1mQ8t1"), $"{r.SeqReadMBs:0} {Loc.T("Unit.MBps")}", r.SeqReadMBs, 7000));
                results.Children.Add(ResultLine(Loc.T("DeviceTests.SequentialWriteSeq1mQ8t1"), $"{r.SeqWriteMBs:0} {Loc.T("Unit.MBps")}", r.SeqWriteMBs, 7000));
                results.Children.Add(ResultLine(Loc.T("DeviceTests.4kQ32ReadRnd4k"), $"{r.RndQ32ReadMBs:0} {Loc.T("Unit.MBps")} · {r.RndQ32ReadIops:0} IOPS", r.RndQ32ReadMBs, 800));
                results.Children.Add(ResultLine(Loc.T("DeviceTests.4kQ32WriteRnd4k"), $"{r.RndQ32WriteMBs:0} {Loc.T("Unit.MBps")}", r.RndQ32WriteMBs, 800));
                results.Children.Add(ResultLine(Loc.T("DeviceTests.4kQ1ReadRnd4k"), $"{r.RndQ1ReadMBs:0} {Loc.T("Unit.MBps")} · {r.RndQ1ReadIops:0} IOPS", r.RndQ1ReadMBs, 100));
                results.Children.Add(ResultLine(Loc.T("DeviceTests.4kQ1WriteRnd4k"), $"{r.RndQ1WriteMBs:0} {Loc.T("Unit.MBps")}", r.RndQ1WriteMBs, 300));
                var links = await Task.Run(DiskMark.PcieLinks);
                foreach (var l in links)
                    results.Children.Add(TestText($"{(l.Degraded ? "⚠ " : "✓ ")}{l.Disk} : {l.Text}" + (l.Degraded ? Loc.T("DeviceTests.SsdTReachSpeed") : ""), 12.5, subtle: !l.Degraded));
            }
            catch (OperationCanceledException) { status.Text = Loc.T("DeviceTests.MeasurementCanceled"); }
            catch (UnauthorizedAccessException) { status.Text = Loc.T("DeviceTests.DriveDoesnTAccept"); }
            catch (Exception ex) { status.Text = Loc.T("DeviceTests.MeasurementFailed") + ex.Message; }
            go.IsEnabled = true;
        }, accent: true);
        if (drives.Count == 0) status.Text = Loc.T("DeviceTests.NoDriveLeast1");
        DeviceTestHost.Children.Add(go);
        DeviceTestHost.Children.Add(status);
        DeviceTestHost.Children.Add(results);
        _testCleanup = () => cts.Cancel();
    }

    /// <summary>Ligne de résultat : libellé, valeur, barre proportionnelle à une valeur de référence élevée.</summary>
    private FrameworkElement ResultLine(string label, string value, double v, double max)
    {
        var g = new Grid { Margin = new Thickness(0, 4, 0, 6) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
        g.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        var bar = Bar(out var fill, "#10B981", 12);
        bar.VerticalAlignment = VerticalAlignment.Center;
        bar.Loaded += (_, _) => fill.Width = bar.ActualWidth * Math.Min(1, Math.Log10(1 + v) / Math.Log10(1 + max));   // échelle logarithmique : lisible de 1 à 10 000
        Grid.SetColumn(bar, 1); g.Children.Add(bar);
        var t = new TextBlock { Text = value, Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(t, 2); g.Children.Add(t);
        return g;
    }

    // ================================================================== vitesse d'Internet
    private void BuildNetTest()
    {
        DeviceTestHost.Children.Add(TestText(Loc.T("DeviceTests.MeasuresConnectionResponsivenessSpeeds")
            + Loc.T("DeviceTests.ResponsivenessLatencyMattersGames")));
        var status = Accessibility.Live(TestText("", 13, subtle: false), minSeconds: 2);
        var results = new StackPanel();
        var cts = new CancellationTokenSource();
        Button go = null;
        go = TestButton("", Loc.T("DeviceTests.StartMeasurement"), async () =>
        {
            go.IsEnabled = false;
            results.Children.Clear();
            try
            {
                var r = await DeviceTests.NetBenchAsync(new Progress<string>(s => status.Text = s), cts.Token);
                status.Text = (r.DownMbps < 8 ? Loc.T("DeviceTests.LowSpeedHdVideo") : r.DownMbps < 50 ? Loc.T("DeviceTests.SpeedFineEverydayUse") : Loc.T("DeviceTests.VeryGoodSpeed"))
                            + (r.PingMs > 80 ? Loc.T("DeviceTests.HighLatencyOnlineGames") : r.JitterMs > 20 ? Loc.T("DeviceTests.IrregularLatencyWiFi") : Loc.T("DeviceTests.LatencyGoodGamesCalls"));
                results.Children.Add(ResultLine(Loc.T("DeviceTests.Latency"), Loc.F("DeviceTests.MsVariationMs", r.PingMs, r.JitterMs), Math.Max(1, 200 - r.PingMs), 200));
                results.Children.Add(ResultLine(Loc.T("DeviceTests.Download"), $"{r.DownMbps:0.#} Mbit/s", r.DownMbps, 2000));
                results.Children.Add(ResultLine(Loc.T("DeviceTests.Upload"), $"{r.UpMbps:0.#} Mbit/s", r.UpMbps, 1000));
            }
            catch (OperationCanceledException) { status.Text = Loc.T("DeviceTests.MeasurementCanceled"); }
            catch (Exception ex) { status.Text = Loc.T("DeviceTests.MeasurementFailedNoConnection") + ex.Message; }
            go.IsEnabled = true;
        }, accent: true);
        DeviceTestHost.Children.Add(go);
        DeviceTestHost.Children.Add(status);
        DeviceTestHost.Children.Add(results);
        _testCleanup = () => cts.Cancel();
    }
}

/// <summary>
/// Test de l'écran en plein écran : couleurs unies pour repérer les pixels morts ou bloqués, puis un test de fluidité
/// (carré en mouvement, images par seconde et images sautées). Clic ou → : suivant · ← : précédent · Échap : quitter.
/// </summary>
public sealed class ScreenTestWindow : Window
{
    private static readonly (Color color, string name)[] Steps =
    {
        (Colors.Black, Loc.T("DeviceTests.BlackBrightDotStuck")), (Colors.White, Loc.T("DeviceTests.WhiteBlackDotDead")),
        (Color.FromRgb(255, 0, 0), Loc.T("DeviceTests.Red")), (Color.FromRgb(0, 255, 0), Loc.T("DeviceTests.Green")), (Color.FromRgb(0, 0, 255), Loc.T("DeviceTests.Blue")),
        (Color.FromRgb(128, 128, 128), Loc.T("DeviceTests.GraySpotsLighterAreas"))
    };
    private int _step;
    private readonly Grid _root = new();
    private readonly TextBlock _hint = new() { FontSize = 15, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 40) };
    private readonly Canvas _motion = new() { Visibility = Visibility.Collapsed };
    private readonly Rectangle _square = new() { Width = 120, Height = 120, Fill = Brushes.White };
    private readonly TextBlock _fps = new() { FontSize = 18, Foreground = Brushes.White, Margin = new Thickness(30) };
    private TimeSpan _lastFrame;
    private int _frames, _skipped;
    private DateTime _fpsAt = DateTime.UtcNow;
    private double _x, _rate;

    public ScreenTestWindow(Window owner)
    {
        Owner = owner;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = false;
        Cursor = Cursors.None;
        // Sur l'écran de Centre PC, puis plein écran
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = owner.Left + 20; Top = owner.Top + 20; Width = 400; Height = 300;
        Loaded += (_, _) => WindowState = WindowState.Maximized;
        _motion.Children.Add(_square);
        _motion.Children.Add(_fps);
        _root.Children.Add(_motion);
        _root.Children.Add(_hint);
        Content = _root;
        MouseLeftButtonUp += (_, _) => Move(1);
        MouseRightButtonUp += (_, _) => Move(-1);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Accessibility.StopInstructions(this, Loc.T("DeviceTests.DisplayTestClosed")); Close(); }
            else if (e.Key is Key.Left or Key.Back) Move(-1);
            else Move(1);
        };
        Closed += (_, _) => CompositionTarget.Rendering -= OnFrame;
        Show(0);
    }

    private void Move(int d)
    {
        int next = _step + d;
        if (next < 0) return;
        if (next > Steps.Length) { Close(); return; }
        Show(next);
    }

    private void Show(int step)
    {
        _step = step;
        CompositionTarget.Rendering -= OnFrame;
        if (step < Steps.Length)
        {
            var (c, name) = Steps[step];
            _motion.Visibility = Visibility.Collapsed;
            Background = new SolidColorBrush(c);
            _hint.Foreground = c.R + c.G + c.B > 380 ? Brushes.Black : Brushes.White;
            _hint.Text = Loc.F("DeviceTests.ClickNextPreviousEsc", step + 1, Steps.Length + 1, name);
        }
        else
        {
            Background = Brushes.Black;
            _motion.Visibility = Visibility.Visible;
            _hint.Foreground = Brushes.White;
            _hint.Text = Loc.T("DeviceTests.SmoothnessSquareShouldGlide");
            _frames = _skipped = 0;
            _lastFrame = TimeSpan.Zero;
            _fpsAt = DateTime.UtcNow;
            CompositionTarget.Rendering += OnFrame;
        }
    }

    private void OnFrame(object sender, EventArgs e)
    {
        var t = ((RenderingEventArgs)e).RenderingTime;
        if (t == _lastFrame) return;
        double dt = _lastFrame == TimeSpan.Zero ? 0 : (t - _lastFrame).TotalSeconds;
        _lastFrame = t;
        _frames++;
        if (dt > 0)
        {
            _x = (_x + dt * ActualWidth * 0.5) % Math.Max(1, ActualWidth - _square.Width);
            Canvas.SetLeft(_square, _x);
            Canvas.SetTop(_square, ActualHeight / 2 - _square.Height / 2);
        }
        var elapsed = (DateTime.UtcNow - _fpsAt).TotalSeconds;
        // Une image qui arrive bien plus tard que prévu = une saccade visible
        if (_rate > 0 && dt > 1.6 / _rate) _skipped++;
        if (elapsed >= 1)
        {
            _rate = _frames / elapsed;
            _fps.Text = Loc.F("DeviceTests.FramesPerSecondStutter", _rate, _skipped);
            _frames = 0;
            _fpsAt = DateTime.UtcNow;
        }
    }
}
