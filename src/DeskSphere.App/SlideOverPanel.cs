using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using DeskSphere.Core;
using DeskSphere.Core.Localization;
using DeskSphere.App.Localization;

namespace DeskSphere.App
{
    public class SlideOverPanel : Window
    {
        private readonly DesktopProfile? _profile;
        private readonly bool _isSettingsMode;
        private readonly Grid _rootGrid;
        private readonly TranslateTransform _slideTransform;
        private readonly Border _mainCard;
        private readonly Border _backdrop;

        // Contrôles d'affichage de l'état
        private TextBlock? _stateInfo;
        private ListBox? _featuresList;
        private TextBox? _logBox;
        private WrapPanel? _stateActionPanel;

        // Références visuelles à rafraîchir après changement de thème
        private TextBlock? _headerText;
        private Button? _closeButton;

        private MainWindow? _mainWindow;

        public SlideOverPanel(DesktopProfile? profile, bool isSettingsMode = false)
        {
            _profile = profile;
            _isSettingsMode = isSettingsMode;

            const double panelWidth = 500.0;

            // Configurer la fenêtre
            this.ResizeMode = ResizeMode.NoResize;
            this.ShowInTaskbar = false;
            this.Topmost = true;
            this.WindowStyle = WindowStyle.None;
            this.AllowsTransparency = true;
            this.Background = new SolidColorBrush(Colors.Transparent);

            // Dimensionner la fenêtre dès le constructeur sur la fenêtre principale
            // (OnLoaded seul est trop tard : le Window se taille d'abord sur son contenu par défaut)
            if (Application.Current.MainWindow is MainWindow mw)
            {
                this.Left = mw.Left;
                this.Top = mw.Top;
                this.Width = mw.ActualWidth;
                this.Height = mw.ActualHeight;
            }

            // Racine : transforme pour l'animation de glissement
            _rootGrid = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch
            };
            _slideTransform = new TranslateTransform();
            _rootGrid.RenderTransform = _slideTransform;

            // Arrière-plan sombre semi-transparent (couvre tout sauf la sidebar de 280px)
            _backdrop = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(140, 0, 0, 0)),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                Margin = new Thickness(280, 0, 0, 0)
            };
            _backdrop.MouseLeftButtonDown += (s, e) => Close();

            // Panneau principal (carte) contre le bord droit
            _mainCard = new Border
            {
                Width = panelWidth,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Stretch,
                Background = GetResource<Brush>("DsPanel") ?? Brushes.White,
                BorderBrush = GetResource<Brush>("DsBorder") ?? Brushes.Gray,
                BorderThickness = new Thickness(1, 1, 0, 1),
                CornerRadius = new CornerRadius(16, 0, 0, 16),
                Effect = new DropShadowEffect
                {
                    BlurRadius = 24,
                    ShadowDepth = 0,
                    Opacity = 0.3,
                    Color = Colors.Black
                }
            };

            var contentGrid = new Grid();
            contentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Header
            contentGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Content
            contentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Footer

            // --- Header ---
            var headerGrid = new Grid();
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.Margin = new Thickness(20, 20, 20, 16);

            var headerText = new TextBlock
            {
                Text = _isSettingsMode ? Loc.Get("Panel_Settings") : Loc.Get("Panel_State"),
                FontSize = 18,
                FontWeight = FontWeights.SemiBold,
                Foreground = GetResource<Brush>("DsForeground") ?? Brushes.Black,
                VerticalAlignment = VerticalAlignment.Center
            };
            _headerText = headerText;
            Grid.SetColumn(headerText, 0);

            var closeButton = new Button
            {
                Content = "✕",
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Width = 32,
                Height = 32,
                Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                Foreground = GetResource<Brush>("DsMuted") ?? Brushes.Gray,
                Cursor = Cursors.Hand,
                ToolTip = Loc.Get("Common_Close")
            };
            _closeButton = closeButton;
            closeButton.Click += (s, e) => Close();
            closeButton.MouseEnter += (s, e) => closeButton.Foreground = GetResource<Brush>("DsForeground") ?? Brushes.Black;
            closeButton.MouseLeave += (s, e) => closeButton.Foreground = GetResource<Brush>("DsMuted") ?? Brushes.Gray;
            Grid.SetColumn(closeButton, 1);

            headerGrid.Children.Add(headerText);
            headerGrid.Children.Add(closeButton);
            Grid.SetRow(headerGrid, 0);
            contentGrid.Children.Add(headerGrid);

            // --- Content (scrollable) ---
            var scrollViewer = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(20, 0, 20, 20),
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent
            };

            var contentStack = new StackPanel();
            if (_isSettingsMode)
                BuildSettingsContent(contentStack);
            else
                BuildProfileContent(contentStack);

            scrollViewer.Content = contentStack;
            Grid.SetRow(scrollViewer, 1);
            contentGrid.Children.Add(scrollViewer);

            // --- Footer ---
            var footerGrid = new Grid { Margin = new Thickness(20, 0, 20, 20) };
            Grid.SetRow(footerGrid, 2);
            contentGrid.Children.Add(footerGrid);

            _mainCard.Child = contentGrid;

            _rootGrid.Children.Add(_backdrop);
            _rootGrid.Children.Add(_mainCard);

            Content = _rootGrid;

            // Animation d'entrée : chargée à l'ouverture
            this.Loaded += OnLoaded;
        }

        private static T? GetResource<T>(string key) where T : class
        {
            if (Application.Current != null && Application.Current.Resources.Contains(key))
                return Application.Current.Resources[key] as T;
            if (Application.Current != null && Application.Current.MainWindow is MainWindow mw && mw.Resources.Contains(key))
                return mw.Resources[key] as T;
            return null;
        }

        private void BuildProfileContent(StackPanel stack)
        {
            if (_profile == null)
            {
                stack.Children.Add(BuildEmptyText(Loc.Get("Panel_NoProfile")));
                return;
            }

            // Carte d'informations du profil
            var infoCard = new Border
            {
                Style = GetResource<Style>("Ds.Card"),
                Margin = new Thickness(0, 0, 0, 16)
            };
            var infoStack = new StackPanel();
            infoCard.Child = infoStack;

            infoStack.Children.Add(new TextBlock
            {
                Text = _profile.Name,
                FontSize = 20,
                FontWeight = FontWeights.Bold,
                Foreground = GetResource<Brush>("DsForeground") ?? Brushes.Black,
                Margin = new Thickness(0, 0, 0, 8),
                TextWrapping = TextWrapping.Wrap
            });

            infoStack.Children.Add(new TextBlock
            {
                Text = _profile.Slug,
                FontSize = 13,
                Foreground = GetResource<Brush>("DsMuted") ?? Brushes.Gray,
                Margin = new Thickness(0, 0, 0, 16),
                TextWrapping = TextWrapping.Wrap
            });

            // État
            infoStack.Children.Add(SectionTitle(Loc.Get("Panel_StateProfile")));
            var statusPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
            statusPanel.Children.Add(new Border
            {
                Width = 8,
                Height = 8,
                CornerRadius = new CornerRadius(4),
                Background = GetResource<Brush>("DsSuccess") ?? Brushes.Green,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            });
            statusPanel.Children.Add(new TextBlock
            {
                Text = Loc.Get("Panel_Active"),
                FontSize = 13,
                Foreground = GetResource<Brush>("DsForeground") ?? Brushes.Black,
                VerticalAlignment = VerticalAlignment.Center
            });
            infoStack.Children.Add(statusPanel);

            // Dossier Bureau
            infoStack.Children.Add(SectionTitle(Loc.Get("Panel_DesktopFolder")));
            infoStack.Children.Add(new TextBlock
            {
                Text = _profile.DesktopFolderPath ?? Loc.Get("Common_NotSet"),
                FontSize = 12,
                Foreground = GetResource<Brush>("DsTextLight") ?? Brushes.LightGray,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 16)
            });

            // Fond d'écran
            if (!string.IsNullOrEmpty(_profile.WallpaperPath))
            {
                infoStack.Children.Add(SectionTitle(Loc.Get("Panel_Wallpaper")));
                infoStack.Children.Add(new TextBlock
                {
                    Text = System.IO.Path.GetFileName(_profile.WallpaperPath),
                    FontSize = 12,
                    Foreground = GetResource<Brush>("DsTextLight") ?? Brushes.LightGray,
                    TextWrapping = TextWrapping.Wrap
                });
            }

            // Bureau virtuel lié
            if (_profile.VirtualDesktopGuid.HasValue)
            {
                infoStack.Children.Add(SectionTitle(Loc.Get("Panel_VirtualDesktop"), topMargin: 16));
                infoStack.Children.Add(new TextBlock
                {
                    Text = _profile.VirtualDesktopGuid.Value.ToString(),
                    FontSize = 11,
                    Foreground = GetResource<Brush>("DsMuted") ?? Brushes.Gray,
                    FontFamily = new FontFamily("Consolas, monospace")
                });
            }

            // Paramètres du profil (theme, couleur, bundle)
            if (!string.IsNullOrEmpty(_profile.SettingsJson))
            {
                try
                {
                    var settings = JsonSerializer.Deserialize<Dictionary<string, string>>(_profile.SettingsJson);
                    if (settings != null && settings.Count > 0)
                    {
                        infoStack.Children.Add(SectionTitle(Loc.Get("Panel_ProfileSettings"), topMargin: 16));

                        if (settings.TryGetValue("theme", out var theme))
                        {
                            infoStack.Children.Add(new TextBlock
                            {
                                Text = $"{Loc.Get("Panel_Theme")}: {theme}",
                                FontSize = 12,
                                Foreground = GetResource<Brush>("DsTextLight") ?? Brushes.LightGray,
                                TextWrapping = TextWrapping.Wrap,
                                Margin = new Thickness(0, 0, 0, 4)
                            });
                        }

                        if (settings.TryGetValue("accent", out var accent))
                        {
                            infoStack.Children.Add(new TextBlock
                            {
                                Text = $"{Loc.Get("Panel_Accent")}: {accent}",
                                FontSize = 12,
                                Foreground = GetResource<Brush>("DsTextLight") ?? Brushes.LightGray,
                                TextWrapping = TextWrapping.Wrap,
                                Margin = new Thickness(0, 0, 0, 4)
                            });
                        }

                        if (settings.TryGetValue("bundle", out var bundle))
                        {
                            infoStack.Children.Add(new TextBlock
                            {
                                Text = $"{Loc.Get("Panel_Bundle")}: {bundle}",
                                FontSize = 12,
                                Foreground = GetResource<Brush>("DsTextLight") ?? Brushes.LightGray,
                                TextWrapping = TextWrapping.Wrap
                            });
                        }
                    }
                }
                catch { /* ignore JSON parse errors */ }
            }

            stack.Children.Add(infoCard);

            // ===== Carte : État du système (même contenu que l'onglet État) ====
            var stateCard = new Border
            {
                Style = GetResource<Style>("Ds.Card"),
                Margin = new Thickness(0, 0, 0, 0)
            };
            var stateStack = new StackPanel();
            stateCard.Child = stateStack;

            // Intro
            stateStack.Children.Add(new TextBlock
            {
                Text = Loc.Get("Panel_StateIntro"),
                FontSize = 12,
                Foreground = GetResource<Brush>("DsTextLight") ?? Brushes.LightGray,
                Margin = new Thickness(0, 0, 0, 16),
                TextWrapping = TextWrapping.Wrap
            });

            // Boutons d'action
            var actionsWrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
            _stateActionPanel = actionsWrap;

            var btnRefresh = new Button
            {
                Content = Loc.Get("State_Refresh"),
                Style = GetResource<Style>("Ds.Button.Secondary"),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 10, 0),
                Cursor = Cursors.Hand
            };
            btnRefresh.Click += (s, e) =>
            {
                if (_mainWindow != null)
                {
                    _mainWindow.RefreshStatePublic();
                    RefreshPanelState();
                }
            };
            actionsWrap.Children.Add(btnRefresh);

            var btnRestore = new Button
            {
                Content = Loc.Get("State_RestoreFolder"),
                Style = GetResource<Style>("Ds.Button.Secondary"),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 10, 0),
                Cursor = Cursors.Hand
            };
            btnRestore.Click += (s, e) =>
            {
                if (_mainWindow != null)
                    _mainWindow.RestoreOriginalFolderPublic();
            };
            actionsWrap.Children.Add(btnRestore);

            var btnBackup = new Button
            {
                Content = Loc.Get("State_BackupDb"),
                Style = GetResource<Style>("Ds.Button.Secondary"),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 0),
                Cursor = Cursors.Hand
            };
            btnBackup.Click += (s, e) =>
            {
                if (_mainWindow != null)
                    _mainWindow.BackupPublic();
            };
            actionsWrap.Children.Add(btnBackup);

            stateStack.Children.Add(actionsWrap);

            // State Info
            _stateInfo = new TextBlock
            {
                FontSize = 11.5,
                Foreground = GetResource<Brush>("DsMuted") ?? Brushes.Gray,
                Margin = new Thickness(0, 0, 0, 14),
                TextWrapping = TextWrapping.Wrap
            };
            stateStack.Children.Add(_stateInfo);

            // Features heading
            stateStack.Children.Add(new TextBlock
            {
                Text = Loc.Get("State_FeaturesHeading"),
                FontSize = 11.5,
                FontWeight = FontWeights.Medium,
                Foreground = GetResource<Brush>("DsMuted") ?? Brushes.Gray,
                Margin = new Thickness(0, 0, 0, 8)
            });

            // Features list
            _featuresList = new ListBox
            {
                Height = 110,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = GetResource<Brush>("DsForeground") ?? Brushes.Black,
                Margin = new Thickness(0, 0, 0, 14)
            };
            ScrollViewer.SetVerticalScrollBarVisibility(_featuresList, ScrollBarVisibility.Hidden);
            stateStack.Children.Add(_featuresList);

            // Log heading
            stateStack.Children.Add(new TextBlock
            {
                Text = Loc.Get("State_LogToday"),
                FontSize = 11.5,
                FontWeight = FontWeights.Medium,
                Foreground = GetResource<Brush>("DsMuted") ?? Brushes.Gray,
                Margin = new Thickness(0, 0, 0, 6)
            });

            // Log box
            _logBox = new TextBox
            {
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                AcceptsReturn = true,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Background = GetResource<Brush>("DsSurface") ?? Brushes.White,
                BorderBrush = GetResource<Brush>("DsBorder") ?? Brushes.Gray,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 0),
                MinHeight = 120
            };
            stateStack.Children.Add(_logBox);

            stack.Children.Add(stateCard);
        }

        private TextBlock SectionTitle(string text, double topMargin = 0)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 12,
                FontWeight = FontWeights.Medium,
                Foreground = GetResource<Brush>("DsMuted") ?? Brushes.Gray,
                Margin = new Thickness(0, topMargin, 0, 6)
            };
        }

        private TextBlock BuildEmptyText(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 14,
                Foreground = GetResource<Brush>("DsMuted") ?? Brushes.Gray,
                Margin = new Thickness(0, 20, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            };
        }

        private void BuildSettingsContent(StackPanel stack)
        {
            if (_profile == null)
            {
                stack.Children.Add(BuildEmptyText(Loc.Get("Panel_NoProfile")));
                return;
            }

            // Parser les réglages actuels du profil
            string currentTheme = "Dark";
            string currentAccent = "#6366F1";
            string currentBundle = "Classique";

            if (!string.IsNullOrEmpty(_profile.SettingsJson))
            {
                try
                {
                    var settings = JsonSerializer.Deserialize<Dictionary<string, string>>(_profile.SettingsJson);
                    if (settings != null)
                    {
                        if (settings.TryGetValue("theme", out var t)) currentTheme = t;
                        if (settings.TryGetValue("accent", out var a)) currentAccent = a;
                        if (settings.TryGetValue("bundle", out var b)) currentBundle = b;
                    }
                }
                catch { /* ignore */ }
            }

            // ===== Intro =====
            stack.Children.Add(new TextBlock
            {
                Text = Loc.Get("Settings_Intro"),
                Style = GetResource<Style>("Ds.Text.Subheading"),
                FontSize = 15,
                Margin = new Thickness(0, 0, 0, 22),
                TextWrapping = TextWrapping.Wrap
            });

            // Helper: créer une carte de réglage
            Border MakeCard(string heading, string description, UIElement content)
            {
                var card = new Border
                {
                    Style = GetResource<Style>("Ds.Card"),
                    Margin = new Thickness(0, 0, 0, 16),
                    Child = new StackPanel
                    {
                        Children =
                        {
                            new TextBlock
                            {
                                Text = heading,
                                Style = GetResource<Style>("Ds.Text.Heading"),
                                FontSize = 16,
                                Margin = new Thickness(0, 0, 0, 4)
                            },
                            new TextBlock
                            {
                                Text = description,
                                Style = GetResource<Style>("Ds.Text.Subheading"),
                                Margin = new Thickness(0, 0, 0, 14),
                                TextWrapping = TextWrapping.Wrap
                            },
                            content
                        }
                    }
                };
                return card;
            }

            // ===== Carte : Thème =====
            var themePanel = new WrapPanel { Margin = new Thickness(0, 0, 0, 0) };
            var themes = new[] { ("Dark", Loc.Get("Theme_Dark")), ("Light", Loc.Get("Theme_Light")), ("System", Loc.Get("Theme_System")) };
            foreach (var (themeId, themeLabel) in themes)
            {
                var btn = new Button
                {
                    Content = themeLabel,
                    Style = GetResource<Style>("Ds.Button.Ghost"),
                    Padding = new Thickness(10, 6, 10, 6),
                    Margin = new Thickness(0, 0, 6, 6),
                    IsEnabled = currentTheme != themeId
                };
                if (currentTheme == themeId)
                {
                    btn.Background = GetResource<Brush>("DsAccent") ?? Brushes.DarkBlue;
                    btn.Foreground = Brushes.White;
                }
                var localTheme = themeId;
                btn.Click += (s, e) =>
                {
                    currentTheme = localTheme;
                    if (_mainWindow != null)
                        _mainWindow.ApplyThemePublic(localTheme);
                    ApplyPanelTheme();
                    UpdateThemeButtonVisuals(themePanel, themeLabel, localTheme);
                };
                themePanel.Children.Add(btn);
            }
            stack.Children.Add(MakeCard(Loc.Get("Theme_Heading"), Loc.Get("Theme_Description"), themePanel));

            // ===== Carte : Couleur d'accent =====
            var colorPanel = new WrapPanel { Margin = new Thickness(0, 0, 0, 0) };
            var colors = new[]
            {
                ("#6366F1", Loc.Get("Accent_Indigo")), ("#3B82F6", Loc.Get("Accent_Blue")), ("#10B981", Loc.Get("Accent_Emerald")),
                ("#EC4899", Loc.Get("Accent_Pink")), ("#F59E0B", Loc.Get("Accent_Orange")), ("#A855F7", Loc.Get("Accent_Violet"))
            };
            foreach (var (colorHex, colorLabel) in colors)
            {
                var btn = new Button
                {
                    Content = "",
                    Style = GetResource<Style>("Ds.AccentButton"),
                    Width = 28,
                    Height = 28,
                    Margin = new Thickness(0, 0, 6, 6),
                    IsEnabled = currentAccent != colorHex,
                    ToolTip = colorLabel
                };
                if (currentAccent == colorHex)
                {
                    btn.BorderBrush = Brushes.White;
                    btn.BorderThickness = new Thickness(2);
                }
                else
                {
                    btn.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colorHex));
                }
                var localColor = colorHex;
                btn.Click += (s, e) =>
                {
                    currentAccent = localColor;
                    if (_mainWindow != null)
                        _mainWindow.ApplyAccentColorPublic(localColor);
                    ApplyPanelTheme();
                    UpdateAccentButtonVisuals(colorPanel, colorStr => colorStr, localColor);
                };
                colorPanel.Children.Add(btn);
            }
            stack.Children.Add(MakeCard(Loc.Get("Accent_Heading"), Loc.Get("Accent_Description"), colorPanel));

            // ===== Carte : Bundle de couleurs =====
            var bundlePanel = new WrapPanel { Margin = new Thickness(0, 0, 0, 0) };
            var bundles = new[] { "Classique", "Sunrise", "Forest", "Ocean", "Midnight", "Aurora" };
            foreach (var bundle in bundles)
            {
                var btn = new Button
                {
                    Content = bundle,
                    Style = GetResource<Style>("Ds.Button.Ghost"),
                    Padding = new Thickness(10, 6, 10, 6),
                    Margin = new Thickness(0, 0, 6, 6),
                    IsEnabled = currentBundle != bundle
                };
                if (currentBundle == bundle)
                {
                    btn.Background = GetResource<Brush>("DsAccent") ?? Brushes.DarkBlue;
                    btn.Foreground = Brushes.White;
                }
                var localBundle = bundle;
                btn.Click += (s, e) =>
                {
                    currentBundle = localBundle;
                    if (_mainWindow != null)
                        _mainWindow.ApplyBundlePublic(localBundle);
                    ApplyPanelTheme();
                    UpdateBundleButtonVisuals(bundlePanel, bundle, localBundle);
                };
                bundlePanel.Children.Add(btn);
            }
            var bundleNote = new TextBlock
            {
                Text = Loc.Get("Bundles_Note"),
                Style = GetResource<Style>("Ds.Text.Body"),
                Margin = new Thickness(0, 10, 0, 0),
                Foreground = GetResource<Brush>("DsMuted") ?? Brushes.Gray,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap
            };
            var bundleStack = new StackPanel();
            bundleStack.Children.Add(bundlePanel);
            bundleStack.Children.Add(bundleNote);
            stack.Children.Add(MakeCard(Loc.Get("Bundles_Heading"), Loc.Get("Bundles_Description"), bundleStack));

            // ===== Carte : Langue =====
            var languagePanel = new WrapPanel { Margin = new Thickness(0, 0, 0, 0) };
            foreach (var (code, nativeName) in AppCulture.Supported)
            {
                var btn = new RadioButton
                {
                    Content = nativeName,
                    GroupName = "LanguageGroup",
                    IsChecked = string.Equals(Loc.Current, code, StringComparison.Ordinal),
                    Margin = new Thickness(0, 0, 12, 6)
                };
                if (TryFindResource("Ds.LanguageButton") is Style langStyle)
                    btn.Style = langStyle;

                btn.Checked += (s, e) =>
                {
                    Loc.SetLanguage(code);
                    if (_mainWindow != null)
                        _mainWindow.SetLanguageMeta(code);
                    // Mettre à jour les textes du panel après changement de langue
                    RefreshSettingsTexts();
                };
                languagePanel.Children.Add(btn);
            }
            stack.Children.Add(MakeCard(Loc.Get("Language_Heading"), Loc.Get("Language_Description"), languagePanel));

            // ===== Carte : Intégrations Windows =====
            var integrationPanel = new StackPanel();
            var titleBarCheck = new CheckBox
            {
                Content = Loc.Get("Integration_TitleBarLabel"),
                Style = GetResource<Style>("Ds.Input.Check"),
                Margin = new Thickness(0, 0, 0, 10),
                IsChecked = GetTitleBarMoverMeta()
            };
            titleBarCheck.Checked += (s, e) =>
            {
                if (_mainWindow != null)
                {
                    _mainWindow.SetTitleBarMoverMeta(true);
                    _mainWindow.StartTitleBarMoverPublic();
                }
            };
            titleBarCheck.Unchecked += (s, e) =>
            {
                if (_mainWindow != null)
                {
                    _mainWindow.SetTitleBarMoverMeta(false);
                    _mainWindow.StopTitleBarMoverPublic();
                }
            };
            integrationPanel.Children.Add(new TextBlock
            {
                Text = Loc.Get("Integration_TitleBarNote"),
                Style = GetResource<Style>("Ds.Text.Body"),
                FontSize = 11.5,
                Margin = new Thickness(0, 2, 0, 0),
                TextWrapping = TextWrapping.Wrap
            });
            integrationPanel.Children.Add(titleBarCheck);
            stack.Children.Add(MakeCard(Loc.Get("Integration_Heading"), Loc.Get("Integration_Description"), integrationPanel));

            // ===== Actions =====
            var actionsPanel = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };

            var saveButton = new Button
            {
                Content = Loc.Get("Common_Save"),
                Style = GetResource<Style>("Ds.Button.Primary"),
                Padding = new Thickness(16, 8, 16, 8),
                Margin = new Thickness(0, 0, 8, 0)
            };
            saveButton.Click += (s, e) =>
            {
                var settings = new Dictionary<string, string>
                {
                    {"theme", currentTheme},
                    {"accent", currentAccent},
                    {"bundle", currentBundle}
                };
                _profile.SettingsJson = JsonSerializer.Serialize(settings);

                if (_mainWindow != null)
                {
                    var mi = _mainWindow.GetType().GetMethod("TrySaveProfile",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                    if (mi != null)
                    {
                        var result = mi.Invoke(_mainWindow, null);
                        if (result is bool ok && ok)
                            Close();
                    }
                }
            };
            actionsPanel.Children.Add(saveButton);

            var cancelButton = new Button
            {
                Content = Loc.Get("Common_Cancel"),
                Style = GetResource<Style>("Ds.Button.Ghost"),
                Padding = new Thickness(16, 8, 16, 8)
            };
            cancelButton.Click += (s, e) => Close();
            actionsPanel.Children.Add(cancelButton);

            stack.Children.Add(actionsPanel);
        }

        private void UpdateThemeButtonVisuals(WrapPanel panel, string selectedLabel, string selectedThemeId)
        {
            foreach (var child in panel.Children)
            {
                if (child is Button b)
                {
                    if (b.Content.ToString() == selectedLabel)
                    {
                        b.Background = GetResource<Brush>("DsAccent") ?? Brushes.DarkBlue;
                        b.Foreground = Brushes.White;
                    }
                    else
                    {
                        b.Background = Brushes.Transparent;
                        b.Foreground = GetResource<Brush>("DsForeground") ?? Brushes.Black;
                    }
                }
            }
        }

        private void UpdateAccentButtonVisuals(WrapPanel panel, Func<string, string> _unused, string selectedColorHex)
        {
            foreach (var child in panel.Children)
            {
                if (child is Button b)
                {
                    var colorStr = b.ToolTip?.ToString();
                    if (colorStr != null)
                    {
                        // Trouver la couleur par son label (ToolTip)
                        var match = GetColorHexFromLabel(colorStr);
                        if (match == selectedColorHex)
                        {
                            b.BorderBrush = Brushes.White;
                            b.BorderThickness = new Thickness(2);
                        }
                        else
                        {
                            b.BorderThickness = new Thickness(0);
                        }
                    }
                }
            }
        }

        private string? GetColorHexFromLabel(string label)
        {
            var colors = new[]
            {
                ("#6366F1", Loc.Get("Accent_Indigo")), ("#3B82F6", Loc.Get("Accent_Blue")), ("#10B981", Loc.Get("Accent_Emerald")),
                ("#EC4899", Loc.Get("Accent_Pink")), ("#F59E0B", Loc.Get("Accent_Orange")), ("#A855F7", Loc.Get("Accent_Violet"))
            };
            foreach (var (hex, lbl) in colors)
                if (lbl == label) return hex;
            return null;
        }

        private void UpdateBundleButtonVisuals(WrapPanel panel, string selectedBundleName, string selectedBundleId)
        {
            foreach (var child in panel.Children)
            {
                if (child is Button b)
                {
                    if (b.Content.ToString() == selectedBundleName)
                    {
                        b.Background = GetResource<Brush>("DsAccent") ?? Brushes.DarkBlue;
                        b.Foreground = Brushes.White;
                    }
                    else
                    {
                        b.Background = Brushes.Transparent;
                        b.Foreground = GetResource<Brush>("DsForeground") ?? Brushes.Black;
                    }
                }
            }
        }

        private void RefreshSettingsTexts()
        {
            // Reconstruire le contenu des réglages pour appliquer la nouvelle langue
            var contentGrid = _mainCard.Child as Grid;
            if (contentGrid == null) return;

            // Row 1 est le ScrollViewer
            var scrollViewer = contentGrid.Children.OfType<ScrollViewer>().FirstOrDefault();
            if (scrollViewer == null) return;

            var contentStack = scrollViewer.Content as StackPanel;
            if (contentStack == null) return;

            contentStack.Children.Clear();
            BuildSettingsContent(contentStack);
        }

        private void RefreshPanelState()
        {
            if (_mainWindow == null) return;

            if (_stateInfo != null)
                _stateInfo.Text = _mainWindow.GetStateInfoText();

            if (_featuresList != null)
            {
                _featuresList.Items.Clear();
                foreach (var item in _mainWindow.GetFeaturesListItems())
                    _featuresList.Items.Add(item);
            }

            if (_logBox != null)
                _logBox.Text = _mainWindow.GetLogBoxText();
        }

        /// <summary>
        /// Ré-applique les ressources du thème courant au panel (fond de carte, bordures, textes).
        /// Appelé après chaque changement de thème depuis le bouton thème.
        /// </summary>
        private void ApplyPanelTheme()
        {
            if (_mainCard != null)
            {
                _mainCard.Background = GetResource<Brush>("DsPanel") ?? Brushes.White;
                _mainCard.BorderBrush = GetResource<Brush>("DsBorder") ?? Brushes.Gray;
            }
            if (_headerText != null)
                _headerText.Foreground = GetResource<Brush>("DsForeground") ?? Brushes.Black;
            if (_closeButton != null)
                _closeButton.Foreground = GetResource<Brush>("DsMuted") ?? Brushes.Gray;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            _mainWindow = Application.Current.MainWindow as MainWindow;
            if (_mainWindow == null) return;

            // Positionner la fenêtre : alignée avec la fenêtre principale
            this.Left = _mainWindow.Left;
            this.Top = _mainWindow.Top;
            this.Width = _mainWindow.ActualWidth;
            this.Height = _mainWindow.ActualHeight;

            // Attacher les événements pour rester arrimé à la fenêtre principale
            _mainWindow.SizeChanged += MainWindow_SizeChanged;
            _mainWindow.LocationChanged += MainWindow_LocationChanged;
            _mainWindow.StateChanged += MainWindow_StateChanged;

            // Masquer le panel si la fenêtre principale est déjà minimisée
            if (_mainWindow.WindowState == WindowState.Minimized)
                this.Hide();

            // Positionner le panneau : démarrer hors écran à gauche, puis glisser vers la droite
            _slideTransform.X = -500;

            var animation = new DoubleAnimation
            {
                From = -500,
                To = 0,
                Duration = TimeSpan.FromMilliseconds(300),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            _slideTransform.BeginAnimation(TranslateTransform.XProperty, animation);

            // Initialiser l'état si on est en mode profil
            if (!_isSettingsMode)
            {
                RefreshPanelState();
            }
        }

        private void MainWindow_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_mainWindow == null) return;
            this.Width = _mainWindow.ActualWidth;
            this.Height = _mainWindow.ActualHeight;
        }

        private void MainWindow_LocationChanged(object sender, EventArgs e)
        {
            if (_mainWindow == null) return;
            this.Left = _mainWindow.Left;
            this.Top = _mainWindow.Top;
        }

        private void MainWindow_StateChanged(object sender, EventArgs e)
        {
            if (_mainWindow == null) return;
            if (_mainWindow.WindowState == WindowState.Minimized)
                this.Hide();
            else
                this.Show();
        }

        protected override void OnClosed(EventArgs e)
        {
            if (_mainWindow != null)
            {
                _mainWindow.SizeChanged -= MainWindow_SizeChanged;
                _mainWindow.LocationChanged -= MainWindow_LocationChanged;
                _mainWindow.StateChanged -= MainWindow_StateChanged;
            }
            base.OnClosed(e);
        }

        private bool GetTitleBarMoverMeta()
        {
            if (_mainWindow != null)
                return _mainWindow.GetTitleBarMoverMeta();
            return true;
        }
    }
}
