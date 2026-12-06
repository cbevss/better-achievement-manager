using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using SAMRemake.Services;
using SAMRemake.ViewModels;
using SAMRemake.Worker;

namespace SAMRemake
{
    public partial class MainWindow : Window
    {
        private readonly SteamLibrary _library = new();
        private readonly UpdateService _updates = new();
        private readonly DispatcherTimer _callbackTimer;
        private readonly DispatcherTimer _toastTimer;
        private readonly List<GameItem> _games = new();
        private ICollectionView _gameView;

        private GameSession _session;
        private GameItem _currentGame;
        private List<AchievementItem> _achievements = new();
        private List<StatItem> _stats = new();
        private ICollectionView _achievementView;
        private bool _hasLoadedData;
        private bool _busy;
        private bool _suppressSelection;
        private bool _closeConfirmed;
        private bool _saveBarShown;
        private TaskCompletionSource<bool> _modal;

        private static bool Animate => SystemParameters.ClientAreaAnimation;

        public MainWindow()
        {
            InitializeComponent();

            _callbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            _callbackTimer.Tick += (_, _) => _library.RunCallbacks();

            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            _toastTimer.Tick += (_, _) => HideToast();

            _library.AppNameChanged += (id, name) =>
            {
                var game = _games.FirstOrDefault(g => g.Id == id);
                if (game != null)
                {
                    game.Name = name;
                }
            };

            var version = typeof(MainWindow).Assembly.GetName().Version;
            VersionLabel.Text = $"v{version.Major}.{version.Minor}.{version.Build}";

            SourceInitialized += (_, _) => ApplyDarkTitleBar();
            Loaded += async (_, _) => await StartAsync();
            PreviewKeyDown += OnWindowKeyDown;
        }

        // ───────────────────────── Startup ─────────────────────────

        private async Task StartAsync()
        {
            StartupOverlay.Visibility = Visibility.Visible;
            StartupRetry.Visibility = Visibility.Collapsed;
            StartupProgress.Visibility = Visibility.Visible;
            StartupText.Text = "Connecting to Steam…";
            StartSweep(StartupSweep);

            await Task.Yield();
            try
            {
                _library.Connect();
            }
            catch (SAM.API.ClientInitializeException e)
            {
                StartupProgress.Visibility = Visibility.Collapsed;
                StartupRetry.Visibility = Visibility.Visible;
                StartupText.Text = e.Failure == SAM.API.ClientInitializeFailure.GetInstallPath
                    ? "Steam doesn't seem to be installed on this PC. Install Steam, sign in, then select Try again."
                    : "Steam isn't running. Start Steam and sign in, then select Try again.";
                return;
            }
            catch (Exception e)
            {
                StartupProgress.Visibility = Visibility.Collapsed;
                StartupRetry.Visibility = Visibility.Visible;
                StartupText.Text = $"Couldn't connect to Steam ({e.Message}). Make sure Steam is running, then select Try again.";
                return;
            }

            _callbackTimer.Start();
            await LoadLibraryAsync(new Progress<string>(text => StartupText.Text = text));

            if (Animate)
            {
                var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(220));
                fade.Completed += (_, _) => StartupOverlay.Visibility = Visibility.Collapsed;
                StartupOverlay.BeginAnimation(OpacityProperty, fade);
            }
            else
            {
                StartupOverlay.Visibility = Visibility.Collapsed;
            }
            GameSearch.Focus();
            _ = CheckForUpdateAsync();
        }

        // ───────────────────────── Updates ─────────────────────────

        private bool _updateChecked;

        private async Task CheckForUpdateAsync()
        {
            if (_updateChecked || _updates.IsInstalled == false)
            {
                return;
            }
            _updateChecked = true;

            var version = await _updates.CheckAndDownloadAsync();
            if (version == null)
            {
                return;
            }

            UpdateTitle.Text = $"Version {version} is ready";
            UpdateBanner.Visibility = Visibility.Visible;
            if (Animate)
            {
                UpdateBanner.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)));
            }
        }

        private async void OnRestartToUpdate(object sender, RoutedEventArgs e)
        {
            if (PendingCount > 0)
            {
                var restart = await ConfirmAsync(
                    "Restart without saving?",
                    $"You have {Plural(PendingCount, "unsaved change")} in {_currentGame?.Name}. Restarting throws them away.",
                    "Restart without saving",
                    "Keep editing");
                if (restart == false)
                {
                    return;
                }
            }

            UpdateButton.IsEnabled = false;
            _restartingForUpdate = true;
            _callbackTimer.Stop();
            CloseSession();
            _library.Dispose();
            _updates.RestartIntoUpdate();
        }

        private bool _restartingForUpdate;

        private async void OnStartupRetry(object sender, RoutedEventArgs e) => await StartAsync();

        private async Task LoadLibraryAsync(IProgress<string> progress)
        {
            RefreshButton.IsEnabled = false;
            var (games, warning) = await _library.LoadOwnedGamesAsync(progress);
            var selectedId = _currentGame?.Id;

            _games.Clear();
            _games.AddRange(games.Select(g => new GameItem(g)));
            _gameView = CollectionViewSource.GetDefaultView(_games);
            _gameView.Filter = FilterGame;
            _suppressSelection = true;
            GameList.ItemsSource = _gameView;
            if (selectedId != null)
            {
                GameList.SelectedItem = _games.FirstOrDefault(g => g.Id == selectedId);
            }
            _suppressSelection = false;

            SetLibraryStatus(warning);
            UpdateLibraryCount();
            RefreshButton.IsEnabled = true;
        }

        private void SetLibraryStatus(string text)
        {
            LibraryStatus.Text = text ?? "";
            LibraryStatus.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        private void UpdateLibraryCount()
        {
            var shown = _gameView?.Cast<object>().Count() ?? 0;
            LibraryCount.Text = shown == _games.Count
                ? $"{_games.Count} games with achievements"
                : $"Showing {shown} of {_games.Count} games";
            GameListEmpty.Visibility = shown == 0 && _games.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // ───────────────────────── Library ─────────────────────────

        private bool FilterGame(object o)
        {
            var game = (GameItem)o;
            var search = GameSearch.Text.Trim();
            if (search.Length > 0 &&
                game.Name.IndexOf(search, StringComparison.CurrentCultureIgnoreCase) < 0 &&
                game.Id.ToString() != search)
            {
                return false;
            }
            return game.Type switch
            {
                "normal" => ShowGames.IsChecked == true,
                "demo" => ShowDemos.IsChecked == true,
                "mod" => ShowMods.IsChecked == true,
                "junk" => ShowJunk.IsChecked == true,
                _ => true,
            };
        }

        private void OnGameSearchChanged(object sender, TextChangedEventArgs e) => RefreshGameFilter();

        private void OnTypeFilterChanged(object sender, RoutedEventArgs e) => RefreshGameFilter();

        private void RefreshGameFilter()
        {
            if (_gameView == null)
            {
                return;
            }
            _suppressSelection = true;
            _gameView.Refresh();
            if (_currentGame != null && GameList.SelectedItem == null && _gameView.Contains(_currentGame))
            {
                GameList.SelectedItem = _currentGame;
            }
            _suppressSelection = false;
            UpdateLibraryCount();
        }

        private async void OnRefreshLibrary(object sender, RoutedEventArgs e)
        {
            SetLibraryStatus("Refreshing your library…");
            await LoadLibraryAsync(new Progress<string>(SetLibraryStatus));
        }

        private void OnAddIdKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                OnAddGame(sender, e);
                e.Handled = true;
            }
        }

        private void OnAddGame(object sender, RoutedEventArgs e)
        {
            if (uint.TryParse(AddIdBox.Text.Trim(), out var id) == false || id == 0)
            {
                SetLibraryStatus("Enter a game's app ID, like 620. You can find it in the game's Steam store link.");
                return;
            }
            var existing = _games.FirstOrDefault(g => g.Id == id);
            if (existing == null)
            {
                if (_library.Owns(id) == false)
                {
                    SetLibraryStatus($"App {id} isn't in your Steam library.");
                    return;
                }
                existing = new GameItem(_library.CreateEntry(id, "normal"));
                _games.Add(existing);
                _games.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
            }
            AddIdBox.Text = "";
            GameSearch.Text = "";
            ShowGames.IsChecked = true;
            SetLibraryStatus(null);
            RefreshGameFilter();
            GameList.SelectedItem = existing;
            GameList.ScrollIntoView(existing);
        }

        private async void OnGameSelected(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressSelection || GameList.SelectedItem is not GameItem game || game == _currentGame)
            {
                return;
            }

            if (PendingCount > 0)
            {
                var discard = await ConfirmAsync(
                    $"Discard changes to {_currentGame.Name}?",
                    $"You have {Plural(PendingCount, "unsaved change")}. Switching games throws them away.",
                    "Discard and switch",
                    "Keep editing");
                if (discard == false)
                {
                    _suppressSelection = true;
                    GameList.SelectedItem = _currentGame;
                    _suppressSelection = false;
                    return;
                }
            }

            OpenGame(game);
        }

        // ───────────────────────── Game session ─────────────────────────

        private void OpenGame(GameItem game)
        {
            CloseSession();
            _currentGame = game;
            _hasLoadedData = false;
            _achievements = new();
            _stats = new();
            AchievementList.ItemsSource = null;
            StatList.ItemsSource = null;
            Rail.SetItems(null);
            AchievementSearch.Text = "";
            FilterAll.IsChecked = true;
            AllowStatEdits.IsChecked = false;
            AchievementsTab.IsChecked = true;

            EmptyState.Visibility = Visibility.Collapsed;
            GameView.Visibility = Visibility.Visible;
            GameTitle.Text = game.Name;
            UnlockedCount.Text = "";
            UnlockedOf.Text = "";
            AchievementsTabCount.Text = "";
            StatsTabCount.Text = "";
            _ = LoadHeroAsync(game);
            UpdatePending();
            ShowGameLoading($"Loading {game.Name}…");

            try
            {
                _session = GameSession.Start(game.Id, Dispatcher);
            }
            catch (Exception ex)
            {
                ShowGameError("Couldn't open this game", ex.Message);
                return;
            }
            _session.MessageReceived += OnWorkerMessage;
            _session.Exited += OnWorkerExited;
        }

        private async Task LoadHeroAsync(GameItem game)
        {
            HeroImage.Source = null;
            var image = await ImageCache.GetAsync(SteamLibrary.GetHeroUrl(game.Id), 1600)
                        ?? await ImageCache.GetAsync(SteamLibrary.GetHeaderUrl(game.Id));
            if (_currentGame == game)
            {
                HeroImage.Source = image;
                if (image != null && Animate)
                {
                    HeroImage.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 0.5, TimeSpan.FromMilliseconds(400)));
                }
            }
        }

        private void CloseSession()
        {
            if (_session == null)
            {
                return;
            }
            _session.MessageReceived -= OnWorkerMessage;
            _session.Exited -= OnWorkerExited;
            _session.Dispose();
            _session = null;
        }

        private void OnWorkerExited()
        {
            CloseSession();
            SetBusy(false);
            ShowGameError("This game stopped responding",
                "The connection to Steam for this game closed unexpectedly. Select Try again to reconnect.");
        }

        private void OnWorkerMessage(WorkerMessage message)
        {
            switch (message.Type)
            {
                case "ready":
                    if (string.IsNullOrWhiteSpace(message.GameName) == false && _currentGame != null)
                    {
                        _currentGame.Name = message.GameName;
                        GameTitle.Text = message.GameName;
                    }
                    _session.Send(new WorkerCommand { Cmd = "load" });
                    break;

                case "loaded":
                    ShowData(message.Achievements ?? new(), message.Stats ?? new());
                    SetBusy(false);
                    break;

                case "stored":
                    ShowToast($"Saved to Steam: {Plural(message.AchievementCount, "achievement")} and {Plural(message.StatCount, "stat")}.");
                    _session.Send(new WorkerCommand { Cmd = "load" });
                    break;

                case "reset":
                    ShowToast("Stats reset on Steam.");
                    _session.Send(new WorkerCommand { Cmd = "load" });
                    break;

                case "error":
                    SetBusy(false);
                    if (_hasLoadedData)
                    {
                        ShowToast(message.Message, isError: true);
                        _session.Send(new WorkerCommand { Cmd = "load" });
                    }
                    else
                    {
                        ShowGameError("Couldn't load this game", message.Message);
                    }
                    break;

                case "fatal":
                    CloseSession();
                    SetBusy(false);
                    ShowGameError("Couldn't open this game", message.Message);
                    break;
            }
        }

        private void ShowData(List<AchievementData> achievements, List<StatData> stats)
        {
            var appId = _currentGame.Id;
            _achievements = achievements.Select(a => new AchievementItem(appId, a)).ToList();
            foreach (var a in _achievements)
            {
                a.Changed += OnItemChanged;
            }
            _stats = stats.Select(s => new StatItem(s)).ToList();
            foreach (var s in _stats)
            {
                s.Changed += OnItemChanged;
                s.Editable = AllowStatEdits.IsChecked == true;
            }

            _achievementView = CollectionViewSource.GetDefaultView(_achievements);
            _achievementView.Filter = FilterAchievement;
            AchievementList.ItemsSource = _achievementView;
            StatList.ItemsSource = _stats;
            Rail.SetItems(_achievements);

            AchievementsTabCount.Text = $"  {_achievements.Count}";
            StatsTabCount.Text = $"  {_stats.Count}";
            _hasLoadedData = true;

            GameLoading.Visibility = Visibility.Collapsed;
            GameError.Visibility = Visibility.Collapsed;
            StopSweep(GameLoadingSweep);
            UpdateProgress();
            UpdatePending();
            UpdateListEmpty();
            UpdateBulkLabels();
        }

        private void OnItemChanged()
        {
            UpdateProgress();
            UpdatePending();
            Rail.InvalidateVisual();
        }

        private void UpdateProgress()
        {
            var unlocked = _achievements.Count(a => a.IsUnlocked);
            UnlockedCount.Text = unlocked.ToString();
            UnlockedOf.Text = _achievements.Count == 0
                ? "achievements"
                : $"of {_achievements.Count} unlocked";
        }

        // ───────────────────────── Achievements ─────────────────────────

        private bool FilterAchievement(object o)
        {
            var a = (AchievementItem)o;
            if (FilterLocked.IsChecked == true && a.IsUnlocked)
            {
                return false;
            }
            if (FilterUnlocked.IsChecked == true && a.IsUnlocked == false)
            {
                return false;
            }
            var search = AchievementSearch.Text.Trim();
            return search.Length == 0 ||
                   (a.Name?.IndexOf(search, StringComparison.CurrentCultureIgnoreCase) ?? -1) >= 0 ||
                   (a.Description?.IndexOf(search, StringComparison.CurrentCultureIgnoreCase) ?? -1) >= 0 ||
                   a.Id.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void OnAchievementFilterChanged(object sender, RoutedEventArgs e)
        {
            if (_achievementView == null)
            {
                return;
            }
            _achievementView.Refresh();
            UpdateListEmpty();
            UpdateBulkLabels();
        }

        private bool IsFiltered => AchievementSearch.Text.Trim().Length > 0 || FilterAll.IsChecked != true;

        private void UpdateBulkLabels()
        {
            var filtered = IsFiltered;
            UnlockAllButton.Content = filtered ? "Unlock shown" : "Unlock all";
            LockAllButton.Content = filtered ? "Lock shown" : "Lock all";
            var any = VisibleAchievements().Any(a => a.CanChange);
            UnlockAllButton.IsEnabled = any;
            LockAllButton.IsEnabled = any;
            InvertButton.IsEnabled = any;
        }

        private IEnumerable<AchievementItem> VisibleAchievements() =>
            _achievementView?.Cast<AchievementItem>() ?? Enumerable.Empty<AchievementItem>();

        private void SetVisible(Func<AchievementItem, bool> state)
        {
            // Snapshot first: with a Locked/Unlocked filter, changing items would reshuffle the view mid-loop.
            foreach (var a in VisibleAchievements().Where(a => a.CanChange).ToList())
            {
                a.IsUnlocked = state(a);
            }
        }

        private void OnUnlockAll(object sender, RoutedEventArgs e) => SetVisible(_ => true);

        private void OnLockAll(object sender, RoutedEventArgs e) => SetVisible(_ => false);

        private void OnInvert(object sender, RoutedEventArgs e) => SetVisible(a => !a.IsUnlocked);

        private void OnAchievementRowClick(object sender, MouseButtonEventArgs e)
        {
            // The switch handles its own clicks; the rest of the row toggles too.
            if (e.OriginalSource is DependencyObject source && FindParent<CheckBox>(source) != null)
            {
                return;
            }
            if ((sender as FrameworkElement)?.DataContext is AchievementItem item && item.CanChange)
            {
                item.IsUnlocked = !item.IsUnlocked;
            }
        }

        private void UpdateListEmpty()
        {
            if (StatsTab.IsChecked == true)
            {
                ListEmpty.Text = "This game doesn't have any stats.";
                ListEmpty.Visibility = _stats.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                return;
            }
            if (_achievements.Count == 0)
            {
                ListEmpty.Text = "This game doesn't have any achievements.";
                ListEmpty.Visibility = Visibility.Visible;
            }
            else if (VisibleAchievements().Any() == false)
            {
                ListEmpty.Text = AchievementSearch.Text.Trim().Length > 0
                    ? $"No achievements match “{AchievementSearch.Text.Trim()}”."
                    : FilterLocked.IsChecked == true
                        ? "Every achievement is unlocked."
                        : "No achievements are unlocked yet.";
                ListEmpty.Visibility = Visibility.Visible;
            }
            else
            {
                ListEmpty.Visibility = Visibility.Collapsed;
            }
        }

        // ───────────────────────── Tabs & stats ─────────────────────────

        private void OnTabChanged(object sender, RoutedEventArgs e)
        {
            if (AchievementList == null)
            {
                return; // during InitializeComponent
            }
            var stats = StatsTab.IsChecked == true;
            AchievementList.Visibility = stats ? Visibility.Collapsed : Visibility.Visible;
            AchievementTools.Visibility = stats ? Visibility.Collapsed : Visibility.Visible;
            StatList.Visibility = stats ? Visibility.Visible : Visibility.Collapsed;
            StatTools.Visibility = stats ? Visibility.Visible : Visibility.Collapsed;
            UpdateListEmpty();
        }

        private void OnAllowStatEditsChanged(object sender, RoutedEventArgs e)
        {
            var allow = AllowStatEdits.IsChecked == true;
            foreach (var s in _stats)
            {
                s.Editable = allow;
            }
        }

        // ───────────────────────── Saving ─────────────────────────

        private int PendingCount =>
            _achievements.Count(a => a.IsChanged) + _stats.Count(s => s.IsChanged);

        private void UpdatePending()
        {
            var count = PendingCount;
            var hasErrors = _stats.Any(s => s.HasError);
            SaveBarText.Text = hasErrors
                ? "Fix the highlighted stats before saving."
                : Plural(count, "unsaved change");
            SaveButton.IsEnabled = hasErrors == false && _busy == false;
            ShowSaveBar(count > 0 || hasErrors);
        }

        private void ShowSaveBar(bool show)
        {
            if (show == _saveBarShown)
            {
                return;
            }
            _saveBarShown = show;
            if (show)
            {
                SaveBar.Visibility = Visibility.Visible;
                if (Animate)
                {
                    SaveBarShift.BeginAnimation(TranslateTransform.YProperty,
                        new DoubleAnimation(90, 0, TimeSpan.FromMilliseconds(200)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                }
            }
            else if (Animate)
            {
                var slide = new DoubleAnimation(0, 90, TimeSpan.FromMilliseconds(160)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
                slide.Completed += (_, _) =>
                {
                    if (_saveBarShown == false)
                    {
                        SaveBar.Visibility = Visibility.Collapsed;
                    }
                };
                SaveBarShift.BeginAnimation(TranslateTransform.YProperty, slide);
            }
            else
            {
                SaveBar.Visibility = Visibility.Collapsed;
            }
        }

        private void OnSave(object sender, RoutedEventArgs e) => Save();

        private void Save()
        {
            if (_session == null || _busy || PendingCount == 0 || _stats.Any(s => s.HasError))
            {
                return;
            }
            SetBusy(true);
            _session.Send(new WorkerCommand
            {
                Cmd = "store",
                Achievements = _achievements.Where(a => a.IsChanged)
                    .Select(a => new AchievementChange { Id = a.Id, Unlocked = a.IsUnlocked }).ToList(),
                Stats = _stats.Where(s => s.IsChanged).Select(s => s.ToChange()).ToList(),
            });
        }

        private void OnDiscard(object sender, RoutedEventArgs e)
        {
            foreach (var a in _achievements.Where(a => a.IsChanged))
            {
                a.Revert();
            }
            foreach (var s in _stats.Where(s => s.IsChanged || s.HasError))
            {
                s.Revert();
            }
            _achievementView?.Refresh();
            UpdateListEmpty();
        }

        private async void OnReloadGame(object sender, RoutedEventArgs e)
        {
            if (_currentGame == null)
            {
                return;
            }
            if (PendingCount > 0)
            {
                var discard = await ConfirmAsync(
                    "Reload and discard changes?",
                    $"You have {Plural(PendingCount, "unsaved change")}. Reloading gets fresh data from Steam and throws them away.",
                    "Discard and reload",
                    "Keep editing");
                if (discard == false)
                {
                    return;
                }
            }
            if (_session == null)
            {
                OpenGame(_currentGame);
                return;
            }
            ShowGameLoading($"Loading {_currentGame.Name}…");
            _session.Send(new WorkerCommand { Cmd = "load" });
        }

        private async void OnResetStats(object sender, RoutedEventArgs e)
        {
            if (_session == null || _currentGame == null)
            {
                return;
            }
            var confirmed = await ConfirmAsync(
                $"Reset all stats for {_currentGame.Name}?",
                "Every stat for this game goes back to its starting value on Steam. This can't be undone.",
                "Reset stats",
                "Cancel",
                danger: true,
                option: "Also lock every achievement");
            if (confirmed == false)
            {
                return;
            }
            SetBusy(true);
            _session.Send(new WorkerCommand { Cmd = "reset", AchievementsToo = ModalOption.IsChecked == true });
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            ReloadButton.IsEnabled = !busy;
            ResetButton.IsEnabled = !busy;
            SaveButton.IsEnabled = !busy && _stats.Any(s => s.HasError) == false;
            SaveButton.Content = busy ? "Saving…" : "Save to Steam";
        }

        // ───────────────────────── States ─────────────────────────

        private void ShowGameLoading(string text)
        {
            GameLoadingText.Text = text;
            GameError.Visibility = Visibility.Collapsed;
            GameLoading.Visibility = Visibility.Visible;
            StartSweep(GameLoadingSweep);
        }

        private void ShowGameError(string title, string text)
        {
            StopSweep(GameLoadingSweep);
            GameLoading.Visibility = Visibility.Collapsed;
            GameErrorTitle.Text = title;
            GameErrorText.Text = text;
            GameError.Visibility = Visibility.Visible;
            ShowSaveBar(false);
        }

        private void ShowToast(string text, bool isError = false)
        {
            ToastText.Text = text;
            ToastGlyph.Text = isError ? "" : "";
            ToastGlyph.Foreground = (Brush)FindResource(isError ? "Brick" : "Brass");
            // Sit above the save bar when it's showing.
            Toast.Margin = new Thickness(0, 0, 0, _saveBarShown ? 96 : 26);
            Toast.Visibility = Visibility.Visible;
            if (Animate)
            {
                Toast.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));
            }
            _toastTimer.Stop();
            _toastTimer.Interval = TimeSpan.FromSeconds(isError ? 7 : 4);
            _toastTimer.Start();
        }

        private void HideToast()
        {
            _toastTimer.Stop();
            Toast.Visibility = Visibility.Collapsed;
        }

        private static void StartSweep(TranslateTransform sweep)
        {
            if (Animate == false)
            {
                sweep.X = 60;
                return;
            }
            sweep.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-60, 180, TimeSpan.FromMilliseconds(1100))
            {
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            });
        }

        private static void StopSweep(TranslateTransform sweep) =>
            sweep.BeginAnimation(TranslateTransform.XProperty, null);

        // ───────────────────────── Dialog ─────────────────────────

        private Task<bool> ConfirmAsync(string title, string body, string confirm, string cancel, bool danger = false, string option = null)
        {
            _modal?.TrySetResult(false);
            _modal = new TaskCompletionSource<bool>();
            ModalTitle.Text = title;
            ModalBody.Text = body;
            ModalConfirm.Content = confirm;
            ModalCancel.Content = cancel;
            ModalConfirm.Style = (Style)FindResource(danger ? "DangerSolidButton" : "PrimaryButton");
            ModalOption.IsChecked = false;
            ModalOption.Content = option;
            ModalOption.Visibility = option == null ? Visibility.Collapsed : Visibility.Visible;
            ModalLayer.Visibility = Visibility.Visible;
            if (Animate)
            {
                ModalLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
            }
            // Focus the safe choice.
            ModalCancel.Focus();
            return _modal.Task;
        }

        private void CloseModal(bool result)
        {
            ModalLayer.Visibility = Visibility.Collapsed;
            var modal = _modal;
            _modal = null;
            modal?.TrySetResult(result);
        }

        private void OnModalConfirm(object sender, RoutedEventArgs e) => CloseModal(true);

        private void OnModalCancel(object sender, RoutedEventArgs e) => CloseModal(false);

        // ───────────────────────── Keyboard ─────────────────────────

        private void OnWindowKeyDown(object sender, KeyEventArgs e)
        {
            if (ModalLayer.Visibility == Visibility.Visible)
            {
                if (e.Key == Key.Escape)
                {
                    CloseModal(false);
                    e.Handled = true;
                }
                return;
            }

            var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            if (ctrl && e.Key == Key.S)
            {
                Save();
                e.Handled = true;
            }
            else if (ctrl && e.Key == Key.F)
            {
                if (GameView.Visibility == Visibility.Visible && AchievementTools.Visibility == Visibility.Visible)
                {
                    AchievementSearch.Focus();
                    AchievementSearch.SelectAll();
                }
                else
                {
                    GameSearch.Focus();
                    GameSearch.SelectAll();
                }
                e.Handled = true;
            }
            else if (ctrl && e.Key == Key.L)
            {
                GameSearch.Focus();
                GameSearch.SelectAll();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && Keyboard.FocusedElement is TextBox box && box.Text.Length > 0 &&
                     (box == GameSearch || box == AchievementSearch))
            {
                box.Text = "";
                e.Handled = true;
            }
        }

        // ───────────────────────── Window lifetime ─────────────────────────

        protected override async void OnClosing(CancelEventArgs e)
        {
            if (_closeConfirmed == false && PendingCount > 0)
            {
                e.Cancel = true;
                var close = await ConfirmAsync(
                    "Close without saving?",
                    $"You have {Plural(PendingCount, "unsaved change")} in {_currentGame?.Name}. Closing throws them away.",
                    "Close without saving",
                    "Keep editing");
                if (close)
                {
                    _closeConfirmed = true;
                    Close();
                }
                return;
            }
            base.OnClosing(e);
        }

        protected override void OnClosed(EventArgs e)
        {
            _callbackTimer.Stop();
            CloseSession();
            _library.Dispose();
            if (_restartingForUpdate == false)
            {
                _updates.ApplyOnExit();
            }
            base.OnClosed(e);
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        private void ApplyDarkTitleBar()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int on = 1;
            DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int));          // immersive dark mode
            int caption = 0x00281D22;                                     // Panel #221D28 as COLORREF (0x00BBGGRR)
            DwmSetWindowAttribute(hwnd, 35, ref caption, sizeof(int));     // caption color (Windows 11)
            int text = 0x00D8E5ED;                                        // Bone
            DwmSetWindowAttribute(hwnd, 36, ref text, sizeof(int));
        }

        // ───────────────────────── Helpers ─────────────────────────

        private static string Plural(int n, string noun) => n == 1 ? $"1 {noun}" : $"{n} {noun}s";

        private static T FindParent<T>(DependencyObject child) where T : DependencyObject
        {
            while (child != null)
            {
                if (child is T match)
                {
                    return match;
                }
                child = child is Visual or System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(child)
                    : LogicalTreeHelper.GetParent(child);
            }
            return null;
        }
    }
}
